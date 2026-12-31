using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace AudioDrive {
    // All persistent ordinals and coordinates are local to one extract. The
    // projection, page offsets and canonical junctions belong to one open game.
    internal sealed class RegionalMap {
        internal readonly World Map;
        internal readonly WorldCache.Pages Pages;
        internal readonly int Number,Offset,Count;
        internal readonly double Scale;
        bool Identity => dx==0 && dy==0 && Scale==1;
        readonly double dx,dy,wrap;
        internal readonly Dictionary<int,Spot> Aliases=new();
        double minX=double.PositiveInfinity,minY=double.PositiveInfinity;
        double maxX=double.NegativeInfinity,maxY=double.NegativeInfinity;
        internal void Measure() {
            if(double.IsFinite(minX)) return;
            foreach(var p in Map.Junctions) {
                minX=Math.Min(minX,p.X); maxX=Math.Max(maxX,p.X);
                minY=Math.Min(minY,p.Y); maxY=Math.Max(maxY,p.Y);
            }
        }
        internal bool Near(Spot p) => p.X>=minX-5*Scale && p.X<=maxX+5*Scale && p.Y>=minY-5 && p.Y<=maxY+5;
        internal readonly Dictionary<(long Way,int Layer),List<Spot>> Cuts=new();
        internal RegionalNetwork Network;
        internal RegionalMap(World map,MapLocation origin,int number,int offset) {
            Map=map; Number=number; Offset=offset;
            Pages=map.Junctions[0].Pages;
            Count=Pages.RoadCount;
            if(Count<1 || Pages.Resident!=0) throw new InvalidDataException("Regional road directory");
            Pages.Region=this;
            Scale=origin.Scale/map.Location.Scale;
            wrap=360*origin.Scale;
            var center=origin.Point(map.DiskAddresses.Latitude,map.DiskAddresses.Longitude);
            dx=center.X; dy=center.Y;
        }
        double Wrap(double x) => x-wrap*Math.Floor(x/wrap+0.5);
        internal double X(double x) => Wrap(x*Scale+dx);
        internal double Y(double y) => y+dy;
        internal double LocalX(double x) => Wrap(x-dx)/Scale;
        internal double LocalY(double y) => y-dy;
        internal void Local(ref double x,ref double y,ref double radius) {
            x=LocalX(x); y=LocalY(y); radius/=Math.Min(1,Scale);
        }
        internal void Project(GeoPoint p) {
            if(Identity) return;
            p.X=X(p.X); p.Y=Y(p.Y);
        }
        internal Spot Canonical(int ordinal) => Aliases.TryGetValue(ordinal,out var node) ? node : Map.Junctions[ordinal];
        internal IEnumerable<Spot> RoadsNear(double x,double y,double radius) {
            Local(ref x,ref y,ref radius);
            foreach(var spot in Map.RoadsNear(x,y,radius,this)) yield return Canonical(spot.Ordinal);
        }
        internal long Scope(long id) => id<=-100000000000L ? checked(id-Number*100000000000L) : id;
        internal Dictionary<string,string> Tags(long id) {
            if(id<=-100000000000L) {
                id=checked(id+Number*100000000000L);
                if(id> -100000000000L) return null;
            }
            return Map.RoadTags(id);
        }
        internal void Prepare(Road edge) {
            edge.WayId=Scope(edge.WayId);
            if(Identity) return;
            double x=edge.To.X-edge.Back.To.X,y=edge.To.Y-edge.Back.To.Y;
            edge.Angle=Math.Atan2(x,y);
            edge.Length=Math.Sqrt(x*x+y*y);
            var ferry=edge.Ferry;
            if(ferry!=null && !ferry.Projected) {
                ferry.Projected=true;
                for(int i=0;i<ferry.Path.Length;i++) {
                    var p=ferry.Path[i];
                    Project(p);
                    if(i==0) continue;
                    var prev=ferry.Path[i-1];
                    ferry.Distances[i]=ferry.Distances[i-1]+Math.Sqrt((p.X-prev.X)*(p.X-prev.X)+(p.Y-prev.Y)*(p.Y-prev.Y));
                }
                ferry.Meters=ferry.Distances[^1];
            }
        }
        internal void Include(World view) {
            // Copy polygons first: their rings can refer to actual junctions.
            foreach(var area in Map.Administration) view.Administration.Add(Identity ? area : area.Project(this));
            foreach(var spot in Map.Localities) {
                if(spot.Pages==null) Project(spot);
                view.Localities.Add(spot);
            }
            if(!Identity) foreach(var names in Map.StreetAliases.Values.SelectMany(s=>s).Distinct())
                names.Project(this);
            foreach(var pair in Map.StreetAliases) {
                if(!view.StreetAliases.TryGetValue(pair.Key,out var list)) view.StreetAliases.Add(pair.Key,pair.Value);
                else list.AddRange(pair.Value);
            }
            if(!Identity) foreach(var spot in Map.Junctions) Project(spot);
            view.HasTolls|=Map.HasTolls;
            view.HasAdvisories|=Map.HasAdvisories;
            view.LongDistanceStops.UnionWith(Map.LongDistanceStops);
        }
    }

    internal sealed class RegionalNetwork {
        internal readonly RegionalMap[] Regions;
        internal readonly int End;
        internal readonly List<Road> Extra=new();
        internal readonly Dictionary<int,int[]> Incoming=new();
        internal readonly Dictionary<int,Road> Weights=new();
        internal readonly Dictionary<Spot,List<Spot>> Joints=new();
        // Via-way restrictions can start several tiles before a join. Keep the
        // new path on its original incoming road across tile eviction.
        readonly HashSet<Road> joinedRules=new();
        internal void KeepRestriction(Road incoming) => joinedRules.Add(incoming);
        RouteBounds bounds;
        internal RegionalNetwork(RegionalMap[] regions) {
            Regions=regions;
            foreach(var r in regions) r.Network=this;
            End=checked(regions[^1].Offset+RouteBounds.Aligned(regions[^1].Count));
        }
        sealed class Scope : IDisposable {
            readonly IDisposable[] locals;
            internal Scope(RegionalMap[] regions) => locals=regions.Select(r=>r.Pages.LocalSearch()).ToArray();
            public void Dispose() { foreach(var scope in locals) scope.Dispose(); }
        }
        internal IDisposable Search() => new Scope(Regions);
        internal RouteBounds Bounds(CancellationToken cancel) {
            cancel.ThrowIfCancellationRequested();
            return bounds;
        }
        void Link(Spot a,Spot b) {
            var root=a.Pages.Region.Canonical(a.Ordinal);
            var other=b.Pages.Region.Canonical(b.Ordinal);
            if(root==other) return;
            if(root.Pages.Region.Number>other.Pages.Region.Number) (root,other)=(other,root);
            if(!Joints.TryGetValue(root,out var group)) Joints.Add(root,group=new(){root});
            if(Joints.Remove(other,out var members)) foreach(var node in members) Add(node);
            else Add(other);
            void Add(Spot node) {
                node.Pages.Region.Aliases[node.Ordinal]=root;
                group.Add(node);
            }
        }
        internal void Connect(World view,Func<int,int,string> pairPath) {
            for(int i=1;i<Regions.Length;i++) for(int j=0;j<i;j++)
                JoinPair(Regions[j],Regions[i],pairPath(j,i)+".links-v2.bin");
            var cuts=new Dictionary<(long,int),List<Spot>>();
            foreach(var r in Regions) foreach(var pair in r.Cuts) {
                if(!cuts.TryGetValue(pair.Key,out var previous)) cuts.Add(pair.Key,previous=new());
                foreach(var node in pair.Value) {
                    var nearest=previous.Where(p=>p.Pages!=node.Pages && MapLocation.Distance(p,node.X,node.Y)<1.5)
                        .MinBy(p=>MapLocation.Distance(p,node.X,node.Y));
                    if(nearest!=null) Link(nearest,node);
                    previous.Add(node);
                }
            }
            foreach(var region in Regions) {
                if(region.Aliases.Count==0) view.Junctions.AddRange(region.Map.Junctions);
                else foreach(var p in region.Map.Junctions)
                    if(!region.Aliases.ContainsKey(p.Ordinal)) view.Junctions.Add(p);
                region.Cuts.Clear();
            }
            // All aliases must be known before even the first tile is decoded.
            foreach(var pair in Joints) {
                var outgoing=new List<Road>();
                foreach(var point in pair.Value.OrderBy(p=>p.Pages.Region.Number))
                    foreach(var road in point.Pages.At(point))
                        if(road.To!=pair.Key && !outgoing.Any(e=>e.To==road.To && e.WayId==road.WayId && e.Layer==road.Layer))
                            outgoing.Add(road);
                pair.Key.Restore(outgoing);
                foreach(var road in outgoing) RoadLinks.ApplyLevel(road.Back);
            }
            view.Start=Regions.Select(r=>r.Map.Start).FirstOrDefault(p=>p!=null);
            if(view.Start!=null) view.Start=view.Start.Pages.Region.Canonical(view.Start.Ordinal);
        }
        internal void Finish(IEnumerable<Spot> docks) {
            var shared=Joints.Keys.Concat(docks).Distinct().ToList();
            foreach(var point in shared) {
                // A conservative reverse graph includes every incoming direction.
                // The exact forward search checks gates, lanes, turns and costs.
                var adjacent=point.Roads;
                foreach(var road in adjacent) if(road.CacheId==0) {
                    Extra.Add(road);
                    road.CacheId=checked(End+Extra.Count);
                }
            }
            foreach(var point in shared) {
                var incoming=point.Roads.Select(e=>e.Back.CacheId).ToArray();
                foreach(var e in point.Roads) {
                    Incoming[e.CacheId]=incoming;
                    Weights[e.CacheId]=e;
                    Weights[e.Back.CacheId]=e.Back;
                }
            }
            bounds=new RouteBounds(this);
            Joints.Clear();
        }

        // A+B remains valid after adding C. A pair references local ordinals,
        // never the current ordering of the whole selection or its projection.
        void JoinPair(RegionalMap a,RegionalMap b,string file) {
            var left=a.Map.Junctions;
            var right=b.Map.Junctions;
            if(TryRead()) {
                if(File.GetLastWriteTimeUtc(file)<DateTime.UtcNow.AddDays(-1)) File.SetLastWriteTimeUtc(file,DateTime.UtcNow);
                return;
            }
            var matches=new List<(int,int)>();
            var (small,big)=left.Count<=right.Count ? (a,b) : (b,a);
            a.Measure(); b.Measure();
            var ids=new Dictionary<long,Spot>();
            foreach(var p in small.Map.Junctions) if(p.NetworkId>0 && big.Near(p)) ids.TryAdd(p.NetworkId,p);
            if(ids.Count!=0) foreach(var p in big.Map.Junctions) {
                if(p.NetworkId<=0 || !small.Near(p) || !ids.TryGetValue(p.NetworkId,out var match) || !Same(p,match)) continue;
                matches.Add(small==a ? (match.Ordinal,p.Ordinal) : (p.Ordinal,match.Ordinal));
                Link(match,p);
            }
            ids.Clear();
            using var buffer=new MemoryStream();
            using var output=new BinaryWriter(buffer);
            output.Write(left.Count); output.Write(right.Count);
            output.Write(matches.Count);
            foreach(var pair in matches) { output.Write(pair.Item1); output.Write(pair.Item2); }
            SaveOverlap(a.Map.DiskAddresses,b.Map.DiskAddresses);
            SaveOverlap(a.Map.DiskPlaces,b.Map.DiskPlaces);
            var temp=GameData.CacheTemporary(file);
            try {
                output.Write(SHA256.HashData(buffer.GetBuffer().AsSpan(0,(int)buffer.Length)));
                using(var stream=File.Create(temp)) buffer.WriteTo(stream);
                File.Move(temp,file,true);
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
            finally { if(File.Exists(temp)) File.Delete(temp); }

            static bool Same(Spot p,Spot q) {
                // Check in the two original extracts' metric, independent of
                // which third map happens to be the current projection origin.
                double scale=Math.Min(p.Pages.Region.Scale,q.Pages.Region.Scale);
                double x=(p.X-q.X)/scale,y=p.Y-q.Y;
                return p.NetworkId>0 && p.NetworkId==q.NetworkId && x*x+y*y<=25;
            }
            void SaveOverlap(AddressStore one,AddressStore two) {
                var ids=AddressStore.Overlap(one,two);
                output.Write(ids.Count);
                foreach(var (type,id) in ids) { output.Write(type); output.Write(id); }
                foreach(var part in two.Parts) part.Omitted.UnionWith(ids);
            }
            bool TryRead() {
                if(!File.Exists(file)) return false;
                var size=new FileInfo(file).Length;
                if(size<52 || size>int.MaxValue) return false;
                using var input=File.OpenRead(file);
                Span<byte> expected=stackalloc byte[32];
                input.Position=size-32;
                input.ReadExactly(expected);
                input.Position=0;
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var scratch=new byte[(int)Math.Min(size,65536)];
                while(input.Position<size-32) {
                    int take=(int)Math.Min(size-32-input.Position,scratch.Length);
                    input.ReadExactly(scratch.AsSpan(0,take));
                    hash.AppendData(scratch,0,take);
                }
                if(!hash.GetHashAndReset().AsSpan().SequenceEqual(expected)) return false;
                input.Position=0;
                using var reader=new BinaryReader(input);
                if(reader.ReadInt32()!=left.Count || reader.ReadInt32()!=right.Count) return false;
                int count=reader.ReadInt32();
                if(count<0 || count>Math.Min(left.Count,right.Count) || 52L+8L*count>size) return false;
                for(int i=0;i<count;i++) {
                    int x=reader.ReadInt32(),y=reader.ReadInt32();
                    if((uint)x>=(uint)left.Count || (uint)y>=(uint)right.Count || !Same(left[x],right[y])) return false;
                }
                var address=ReadOverlap();
                var places=ReadOverlap();
                if(address==null || places==null || input.Position!=size-32) return false;
                foreach(var part in b.Map.DiskAddresses.Parts) part.Omitted.UnionWith(address);
                foreach(var part in b.Map.DiskPlaces.Parts) part.Omitted.UnionWith(places);
                input.Position=12;
                for(int i=0;i<count;i++) Link(left[reader.ReadInt32()],right[reader.ReadInt32()]);
                return true;
                HashSet<(string,long)> ReadOverlap() {
                    int amount=reader.ReadInt32();
                    if(amount<0 || amount*9L>size-input.Position-32) return null;
                    var records=new HashSet<(string,long)>();
                    for(int i=0;i<amount;i++) records.Add((reader.ReadString(),reader.ReadInt64()));
                    return records;
                }
            }
        }
    }
}
