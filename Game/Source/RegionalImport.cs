using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AudioDrive {
    sealed partial class MapImport {
        BinaryWriter linkRecords;
        bool transitGaps;
        readonly List<(long Node,long Way,int Layer)> cutNodes=new();

        static World JoinRegions(string[] files,Action<string> progress,Dictionary<string,string> sides,
            Dictionary<string,string> labels,string index,long threshold) {
            var root=Path.GetDirectoryName(Path.GetDirectoryName(index));
            var parts=new RegionalMap[files.Length];
            var maps=new World[files.Length];
            var stamps=files.ToDictionary(file=>file,AddressStore.SourceVersion,StringComparer.OrdinalIgnoreCase);
            int offset=0;
            bool opening=false;
            var merge=new MapImport {nodes=new ImportNodes(),regionFolder=Path.GetDirectoryName(index),
                mapNames=files.Select(file=>labels!=null && labels.TryGetValue(file,out var name) ? name : Path.GetFileName(file)).ToArray()};
            var view=merge.world;
            var transport=WorldCache.ReadTransport(index+".transit-v1.bin");
            using var storage=merge.nodes;
            for(int i=0;i<files.Length;i++) {
                string file=files[i];
                var path=AddressStore.CachePath(root,new[]{file},labels,sides,stamps);
                World map;
                void Report(string message) {
                    if(message=="Открываю готовую дорожную сеть…") {
                        if(opening) return;
                        opening=true;
                    }
                    progress(message);
                }
                try {
                    map=LoadFlat(new[]{file},double.NaN,0,Report,sides,labels,path,threshold);
                    // Reconstructing a damaged cell index may have decoded pages
                    // with local IDs. Reopen after repair before assigning offsets.
                    if(map.Junctions.FirstOrDefault()?.Pages?.Resident>0)
                        map=LoadFlat(new[]{file},double.NaN,0,Report,sides,labels,path,threshold);
                }
                catch(InvalidDataException) { return null; } // A data-only extract may need its neighbour.
                if(map.LinkData==null || map.LinkData.Length==0 || map.Junctions.Count==0 ||
                    map.Junctions[0].Pages==null || map.DiskAddresses?.Parts==null || map.DiskPlaces?.Parts==null) return null;
                maps[i]=map;
                if(File.GetLastWriteTimeUtc(path)<DateTime.UtcNow.AddDays(-1)) File.SetLastWriteTimeUtc(path,DateTime.UtcNow);
            }
            // Keep the first map's origin for saved coordinates. Choose a stable
            // east-west metric so simply reordering the same maps cannot change
            // route lengths, costs or the selected ferry.
            double scale=maps.OrderByDescending(m=>m.Junctions.Count).ThenBy(m=>m.Location.Scale).First().Location.Scale;
            view.Location=new MapLocation(maps[0].DiskAddresses.Latitude,maps[0].DiskAddresses.Longitude,scale);
            for(int i=0;i<files.Length;i++) {
                var region=parts[i]=new RegionalMap(maps[i],view.Location,i,offset);
                offset=checked(offset+RouteBounds.Aligned(region.Count));
                region.Include(view);
                merge.SelectFile(files,i,sides);
                merge.ReadLinks(region,transport!=null);
            }
            view.Regions=parts;
            view.Acoustics.Regions=view.Barriers.Regions=view.Tracks.Regions=parts;
            view.DiskAddresses=AddressStore.Join(parts,m=>m.DiskAddresses);
            view.DiskPlaces=AddressStore.Join(parts,m=>m.DiskPlaces);
            view.PlaceSearch=PlaceSearchIndex.Join(parts);
            var aliases=TextSearchIndex.Aliases(view);
            view.AddressSearch=TextSearchIndex.Join(parts,m=>m.AddressSearch,aliases);
            view.NameSearch=TextSearchIndex.Join(parts,m=>m.NameSearch,aliases);
            view.Index();
            var network=new RegionalNetwork(parts);
            network.Connect(view,(a,b)=>AddressStore.CachePath(root,new[]{files[a],files[b]},labels,sides,stamps));
            Realism.Building=true;
            try { merge.ConnectJunctions(network); }
            finally { Realism.Building=false; }
            try { view.Transit=transport??merge.JoinTransport(files,sides,index,progress); }
            catch(PreparedMapException) { return null; }
            foreach(var part in parts) part.Map.Transit=null;
            return view;
        }

        // These records are part of the checksummed regional header. Only rules
        // involving a join need to be reconsidered when the selection changes.
        void SaveRelation(long id,OsmMember[] members,Dictionary<string,string> tags,bool restriction) {
            linkRecords.Write((byte)(restriction ? Record.Restriction : Record.Relation));
            linkRecords.Write(id); linkRecords.Write(members.Length);
            foreach(var m in members) {
                linkRecords.Write(m.Id); linkRecords.Write((byte)m.Type); linkRecords.Write(m.Role??"");
            }
            WriteTags(linkRecords,tags);
        }
        void RecordTransitGaps() {
            if(linkRecords==null) return;
            linkRecords.Write((byte)Record.End);
            linkRecords.Write(transit.HasGaps(world.Transit));
        }
        void SaveLinkData() {
            if(linkRecords==null) return;
            using var output=linkRecords;
            output.Write(cutNodes.Count);
            foreach(var cut in cutNodes) { output.Write(cut.Node); output.Write(cut.Way); output.Write(cut.Layer); }
            output.Write(ferryParts.Count);
            foreach(var part in ferryParts) {
                output.Write(part.Id); output.Write(part.Group); WriteTags(output,part.Tags);
                output.Write(part.Nodes.Length);
                foreach(var id in part.Nodes) {
                    output.Write(id);
                    var p=nodes[id] as Spot;
                    output.Write(p?.X??double.NaN); output.Write(p?.Y??double.NaN);
                }
            }
            world.LinkData=((MemoryStream)output.BaseStream).ToArray();
            linkRecords=null;
        }
        void ReadLinks(RegionalMap region,bool transportReady) {
            using var reader=new BinaryReader(new MemoryStream(region.Map.LinkData));
            while(true) {
                var kind=(Record)reader.ReadByte();
                if(kind==Record.End) break;
                long id=reader.ReadInt64();
                var members=new OsmMember[ReadCount(reader,10000000)];
                for(int i=0;i<members.Length;i++) members[i]=new OsmMember {
                    Id=region.Scope(reader.ReadInt64()),Type=reader.ReadByte(),Role=reader.ReadString()};
                var tags=ReadTags(reader);
                if(kind==Record.Restriction) AddRestriction(id,members,tags);
                else if(!transportReady || Get(tags,"type")=="connectivity") MapRelation(id,members,tags);
            }
            transitGaps|=reader.ReadBoolean();
            int cuts=ReadCount(reader,10000000);
            var ids=new Dictionary<long,(long,int)>();
            for(int i=0;i<cuts;i++) ids[reader.ReadInt64()]=(reader.ReadInt64(),reader.ReadInt32());
            if(cuts!=0) foreach(var spot in region.Map.Junctions) {
                if(spot.NetworkId>=0 || !ids.TryGetValue(spot.NetworkId,out var key)) continue;
                if(!region.Cuts.TryGetValue(key,out var list)) region.Cuts.Add(key,list=new());
                list.Add(spot);
            }
            int ferries=ReadCount(reader,1000000);
            for(int i=0;i<ferries;i++) {
                var part=new FerryPart {Id=region.Scope(reader.ReadInt64()),Group=region.Scope(reader.ReadInt64()),
                    Tags=ReadTags(reader),File=region.Number,Source=mapNames[region.Number],Nodes=new long[ReadCount(reader,10000000)]};
                for(int j=0;j<part.Nodes.Length;j++) {
                    long id=part.Nodes[j]=region.Scope(reader.ReadInt64());
                    double x=reader.ReadDouble(),y=reader.ReadDouble();
                    if(double.IsFinite(x) && double.IsFinite(y)) nodes[id]=new Spot {X=region.X(x),Y=region.Y(y)};
                    else if(!nodes.ContainsKey(id)) nodes[id]=null;
                }
                ferryParts.Add(part);
            }
            region.Map.LinkData=null;
        }
        void ConnectJunctions(RegionalNetwork network) {
            var docks=new HashSet<Spot>();
            if(ferryParts.Count>0) {
                foreach(var p in world.Junctions) {
                    long id=p.Pages.Region.Scope(p.NetworkId);
                    if(!nodes.ContainsKey(id)) continue;
                    nodes[id]=p;
                    docks.Add(p);
                    // Ferry insertion must survive eviction of this regional tile.
                    p.Restore(p.Roads);
                }
                BuildFerries();
            }
            var candidates=new HashSet<Spot>(network.Joints.Keys);
            foreach(var p in candidates) nodes[p.Pages.Region.Scope(p.NetworkId)]=p;
            var vias=restrictions.Values.SelectMany(g=>g).SelectMany(rule=>rule.Via).ToHashSet();
            if(vias.Count>0) {
                var queue=new Queue<Spot>(candidates);
                while(queue.TryDequeue(out var p))
                    foreach(var road in p.Roads)
                        if(vias.Contains(road.WayId) && candidates.Add(road.To)) queue.Enqueue(road.To);
            }
            ConnectRestrictions(candidates);
            ConnectLaneRelations();
            network.Finish(docks);
        }
        void ReplayTransport(BinaryReader reader,Record kind,long id,bool clipped) {
            if(kind==Record.Node) {
                if(clipped) id=Scope(id,fileIndex,30000000000L);
                double lat=reader.ReadDouble(),lon=reader.ReadDouble();
                if(transit.UsesNode(id)) transit.Node(id,lat,lon,ReadTags(reader)); else SkipTags(reader);
            } else if(kind==Record.Way) {
                if(clipped) id=Scope(id,fileIndex,3000000000L);
                int count=ReadCount(reader,10000000);
                long[] refs=transit.UsesWay(id) ? new long[count] : null;
                long last=0;
                for(int i=0;i<count;i++) {
                    last=Delta(reader,last);
                    if(refs!=null) refs[i]=clipped ? Scope(last,fileIndex,30000000000L) : last;
                }
                if(refs!=null) transit.Way(id,refs,ReadTags(reader)); else SkipTags(reader);
            } else if(kind==Record.Restriction || kind==Record.Relation) {
                // XML includes relation records in the way pass as well.
                int count=ReadCount(reader,10000000);
                for(int i=0;i<count;i++) { reader.ReadInt64(); reader.ReadByte(); reader.ReadString(); }
                SkipTags(reader);
            } else throw new InvalidDataException("Invalid transport record");
        }
        TransitIndex JoinTransport(string[] files,Dictionary<string,string> sides,string index,Action<string> progress) {
            if(!transitGaps) {
                var result=new TransitIndex();
                foreach(var r in world.Regions) {
                    foreach(var pair in r.Map.Transit.Geometry) result.Geometry.TryAdd(r.Scope(pair.Key),pair.Value);
                    foreach(var pair in r.Map.Transit.Sections) result.Sections.TryAdd(r.Scope(pair.Key),pair.Value);
                    foreach(var line in r.Map.Transit.Lines)
                        for(int i=0;i<line.Ways.Length;i++) line.Ways[i]=r.Scope(line.Ways[i]);
                }
                result.Lines=world.Regions.SelectMany(r=>r.Map.Transit.Lines).DistinctBy(l=>l.Id).OrderBy(l=>l.Id).ToArray();
                return result;
            }
            // Relations can refer to stops and even non-driving ways available
            // only in another extract. Replay only transport records in that case.
            string path=index+".transit-v1.bin";
            progress(GameLanguage.Text("Соединяю маршруты общественного транспорта…","Linking public transport routes…"));
            for(int pass=0;pass<2;pass++) for(int i=0;i<files.Length;i++) {
                SelectFile(files,i,sides);
                bool clipped=files[i].EndsWith(".pbf",StringComparison.OrdinalIgnoreCase) && Pbf.IsClipped(files[i]);
                if(!ReadRegion(RegionPath(files[i],pass),clipped,true)) throw new PreparedMapException(new FileNotFoundException());
            }
            var merged=transit.Finish();
            WorldCache.WriteTransport(path,merged);
            return merged;
        }
    }
}
