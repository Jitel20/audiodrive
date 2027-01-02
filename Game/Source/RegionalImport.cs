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
            var paths=files.Select(file=>AddressStore.CachePath(root,new[]{file},labels,sides,stamps)).ToArray();
            if(MapPreparation.Current is MapPreparation preparation) {
                // Prepare new regions before opening the old ones. Otherwise the
                // order of the list determines how much memory a new map can use.
                for(int i=0;i<files.Length;i++) {
                    if(File.Exists(paths[i]+PreparedMapSuffix+WorldCache.Suffix)) continue;
                    try { preparation.Build(new[]{files[i]},paths[i],progress); }
                    catch(InvalidDataException) { return null; }
                }
            }
            int offset=0;
            bool opening=false;
            using var coordinates=new ImportNodes(files.Where(File.Exists).Sum(file=>new FileInfo(file).Length)>=threshold);
            var merge=new MapImport {nodes=new ImportNodes(),transit=new TransitBuilder(coordinates),regionFolder=Path.GetDirectoryName(index),
                mapNames=files.Select(file=>labels!=null && labels.TryGetValue(file,out var name) ? name : Path.GetFileName(file)).ToArray()};
            var view=merge.world;
            var transport=WorldCache.ReadTransport(index+".transit-v1.bin");
            using var storage=merge.nodes;
            for(int i=0;i<files.Length;i++) {
                MapPreparation.Current?.Check();
                string file=files[i];
                var path=paths[i];
                World map;
                void Report(string message) {
                    if(message=="Открываю готовую дорожную сеть…") {
                        if(opening) return;
                        opening=true;
                    }
                    progress(message);
                }
                try {
                    map=LoadFlat(new[]{file},double.NaN,0,Report,sides,labels,path,threshold,transport!=null);
                    // Reconstructing a damaged cell index may have decoded pages
                    // with local IDs. Reopen after repair before assigning offsets.
                    if(map.Junctions.FirstOrDefault()?.Pages?.Resident>0)
                        map=LoadFlat(new[]{file},double.NaN,0,Report,sides,labels,path,threshold,transport!=null);
                }
                catch(InvalidDataException) { return null; } // A data-only extract may need its neighbour.
                if((map.LinkData is not {Length:>0} && map.LinkStream==null) || map.Junctions.Count==0 ||
                    map.Junctions[0].Pages==null || map.DiskAddresses?.Parts==null || map.DiskPlaces?.Parts==null) return null;
                if(transport!=null) map.Transit=null;
                maps[i]=map;
                if(File.GetLastWriteTimeUtc(path)<DateTime.UtcNow.AddDays(-1)) File.SetLastWriteTimeUtc(path,DateTime.UtcNow);
            }
            // Keep the first map's origin for saved coordinates. Choose a stable
            // east-west metric so simply reordering the same maps cannot change
            // route lengths, costs or the selected ferry.
            double scale=maps.OrderByDescending(m=>m.Junctions.Count).ThenBy(m=>m.Location.Scale).First().Location.Scale;
            view.Location=new MapLocation(maps[0].DiskAddresses.Latitude,maps[0].DiskAddresses.Longitude,scale);
            var aliases=TextSearchIndex.Aliases(maps);
            for(int i=0;i<files.Length;i++) {
                var region=parts[i]=new RegionalMap(maps[i],view.Location,i,offset);
                offset=checked(offset+RouteBounds.Aligned(region.Count));
                MapPreparation.Current?.Check();
                region.Include(view);
                merge.SelectFile(files,i,sides);
                merge.ReadLinks(region,transport!=null);
            }
            view.Regions=parts;
            view.Acoustics.Regions=view.Barriers.Regions=view.Tracks.Regions=parts;
            view.DiskAddresses=AddressStore.Join(parts,m=>m.DiskAddresses);
            view.DiskPlaces=AddressStore.Join(parts,m=>m.DiskPlaces);
            view.PlaceSearch=PlaceSearchIndex.Join(parts);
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
            if(output.BaseStream is MemoryStream buffer) world.LinkData=buffer.ToArray();
            linkRecords=null;
        }
        void ReadLinks(RegionalMap region,bool transportReady) {
            using var reader=new BinaryReader(region.Map.LinkStream??new MemoryStream(region.Map.LinkData));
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
            for(int i=0;i<cuts;i++) {
                if((i&65535)==0) MapPreparation.Current?.Check();
                ids[reader.ReadInt64()]=(reader.ReadInt64(),reader.ReadInt32());
            }
            if(cuts!=0) foreach(var entry in region.Entries(negativeOnly:true)
                .Where(e=>e.NetworkId<0 && ids.ContainsKey(e.NetworkId)).OrderBy(e=>e.Ordinal)) {
                var key=ids[entry.NetworkId];
                if(!region.Cuts.TryGetValue(key,out var list)) region.Cuts.Add(key,list=new());
                list.Add(region.Map.Junctions[entry.Ordinal]);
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
            region.Map.LinkStream=null;
        }
        void ConnectJunctions(RegionalNetwork network) {
            var docks=new HashSet<Spot>();
            if(ferryParts.Count>0) {
                foreach(var region in world.Regions) foreach(var entry in region.Entries()
                    .Where(e=>nodes.ContainsKey(region.Scope(e.NetworkId)) && !region.Aliases.ContainsKey(e.Ordinal))
                    .OrderBy(e=>e.Ordinal)) {
                    var p=region.Map.Junctions[entry.Ordinal];
                    long id=region.Scope(entry.NetworkId);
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
        void ReplayTransportNode(BinaryReader reader,long raw,bool clipped,TransportProjection projection,double lat,double lon) {
            long id=clipped?Scope(raw,fileIndex,30000000000L):raw;
            if(!transit.UsesNode(id)) { projection?.Skip(raw); SkipTags(reader); return; }
            var tags=ReadTags(reader);
            projection?.Keep(raw,tags,null,lat,lon);
            transit.Node(id,lat,lon,tags);
        }
        void ReplayTransport(BinaryReader reader,Record kind,long id,bool clipped,TransportProjection projection=null) {
            long raw=id;
            if(kind==Record.Node) {
                ReplayTransportNode(reader,id,clipped,projection,reader.ReadDouble(),reader.ReadDouble());
            } else if(kind==Record.Way) {
                if(clipped) id=Scope(id,fileIndex,3000000000L);
                int count=ReadCount(reader,10000000);
                long[] refs=transit.UsesWay(id) ? new long[count] : null;
                long last=0;
                for(int i=0;i<count;i++) {
                    last=Delta(reader,last);
                    if(refs!=null) refs[i]=last;
                }
                if(refs==null) { projection?.Skip(raw); SkipTags(reader); return; }
                var tags=ReadTags(reader);
                projection?.Keep(raw,tags,refs,0,0);
                if(clipped) for(int i=0;i<refs.Length;i++) refs[i]=Scope(refs[i],fileIndex,30000000000L);
                transit.Way(id,refs,tags);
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
                var lines=new Dictionary<long,TransitLine>();
                foreach(var r in world.Regions) {
                    foreach(var pair in r.Map.Transit.Geometry) result.Geometry.TryAdd(r.Scope(pair.Key),pair.Value);
                    foreach(var pair in r.Map.Transit.Sections) result.Sections.TryAdd(r.Scope(pair.Key),pair.Value);
                    foreach(var line in r.Map.Transit.Lines) if(lines.TryAdd(line.Id,line))
                        for(int i=0;i<line.Ways.Length;i++) line.Ways[i]=r.Scope(line.Ways[i]);
                    r.Map.Transit=null;
                }
                result.Lines=lines.Values.OrderBy(l=>l.Id).ToArray();
                return result;
            }
            // Relations can refer to stops and even non-driving ways available
            // only in another extract. Replay only transport records in that case.
            foreach(var r in world.Regions) r.Map.Transit=null;
            string path=index+".transit-v1.bin";
            progress(GameLanguage.Text("Соединяю маршруты общественного транспорта…","Linking public transport routes…"));
            for(int pass=0;pass<2;pass++) for(int i=0;i<files.Length;i++) {
                SelectFile(files,i,sides);
                bool clipped=files[i].EndsWith(".pbf",StringComparison.OrdinalIgnoreCase) && Pbf.IsClipped(files[i]);
                ReadTransportRegion(files[i],pass,clipped);
            }
            var merged=transit.Finish();
            WorldCache.WriteTransport(path,merged);
            return merged;
        }
    }
}
