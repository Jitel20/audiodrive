using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace AudioDrive {
    // Temporary, file-backed adjacency lists for a single import. A signed
    // segment number selects its direction. Zero terminates a list. We append
    // in OSM order because both tie breaking and the persistent cache use it.
    sealed class ImportRoadStore : IDisposable {
        [StructLayout(LayoutKind.Sequential)]
        struct Segment {
            internal int From,To,NextForward,NextBackward,ForwardId,BackwardId,Style;
            internal RoadContext Context;
            internal int Flags;
            internal int Next(int arc) => arc>0 ? NextForward : NextBackward;
        }
        // Keep only the shared driving attributes, never the way's OSM nodes,
        // tags, POIs or geometry. Changes of context are per segment.
        sealed class Style {
            readonly string name,surface;
            internal readonly long WayId;
            readonly int direction,trafficSide,layer;
            readonly double width;
            readonly bool motorway,residential,hasLayer,reference;
            readonly WayTraffic traffic;
            readonly RoadFeatures forward,backward;
            readonly RoadAccess forwardAccess,backwardAccess;
            internal Style(MapImport.Way way) {
                name=way.Name; surface=way.Surface; WayId=way.Id;
                direction=way.Direction; trafficSide=way.TrafficSide; layer=way.Layer;
                width=way.HalfWidth; motorway=way.Motorway; residential=way.ResidentialStreet;
                hasLayer=way.HasLayer; reference=way.NameIsReference;
                traffic=way.Traffic; forward=way.Forward; backward=way.Backward;
                forwardAccess=way.ForwardAccess; backwardAccess=way.BackwardAccess;
            }
            internal Road Restore(Spot a,Spot b,Segment segment,Road reusable) {
                var road=MapImport.Connect(a,b,name,surface,direction,width,WayId,segment.Context,
                    RoadImpact.None,RoadImpact.None,motorway,residential,traffic,forward,backward,trafficSide,layer,attach:false,reusable:reusable);
                road.AtWayStart=road.Back.WayEnd=(segment.Flags&1)!=0;
                road.WayEnd=road.Back.AtWayStart=(segment.Flags&2)!=0;
                road.HasLayer=road.Back.HasLayer=hasLayer;
                road.NameIsReference=road.Back.NameIsReference=reference;
                road.Access=forwardAccess; road.Back.Access=backwardAccess;
                road.CacheId=segment.ForwardId; road.Back.CacheId=segment.BackwardId;
                return road;
            }
        }
        const int Shift=18,Mask=(1<<Shift)-1;
        static readonly int Stride=Marshal.SizeOf<Segment>();
        readonly List<MemoryMappedViewAccessor> blocks=new();
        readonly List<Style> styles=new();
        // Fixed-size arrays avoid one heap object per junction and resizing a
        // map-sized List. These slots are private to the import.
        const int PointShift=14,PointMask=(1<<PointShift)-1;
        struct Junction {
            internal Spot Point;
            internal int First,Last;
        }
        // Two bools in Junction would pad each entry from 16 to 24 bytes on x64.
        const byte HasExitFlag=1,RulesFlag=2;
        readonly List<(Junction[] Nodes,byte[] Flags)> points=new();
        ref byte Flags(int index) => ref points[index>>PointShift].Flags[index&PointMask];
        int pointCount;
        ref Junction AtIndex(int index) => ref points[index>>PointShift].Nodes[index&PointMask];
        readonly List<Road> pinned=new();
        int count;
        internal int Count => count;

        void AddBlock() {
            long length=(long)Stride<<Shift;
            var file=MapImport.OpenWaySpool();
            try {
                file.SetLength(length);
                using var map=MemoryMappedFile.CreateFromFile(file,null,length,MemoryMappedFileAccess.ReadWrite,
                    System.IO.HandleInheritability.None,true);
                blocks.Add(map.CreateViewAccessor(0,length,MemoryMappedFileAccess.ReadWrite));
            } finally { file.Dispose(); }
        }
        Segment Read(int arc) {
            int index=Math.Abs(arc)-1;
            blocks[index>>Shift].Read((index&Mask)*Stride,out Segment segment);
            return segment;
        }
        void Write(int arc,Segment segment) {
            int index=Math.Abs(arc)-1;
            blocks[index>>Shift].Write((index&Mask)*Stride,ref segment);
        }
        // A batch can see a segment from either endpoint. Return the same
        // pair within it, and only recycle after all references are consumed.
        // Pinned roads and mutable reads never enter the scratch pool.
        internal sealed class EdgeBuffer {
            internal readonly Dictionary<int,Road> Pairs=new();
            readonly List<Road> roads=new();
            readonly List<List<Road>> lists=new();
            int used;
            internal Road NextPair => Pairs.Count<roads.Count ? roads[Pairs.Count] : null;
            internal void Add(int id,Road road) {
                if(Pairs.Count==roads.Count && roads.Count<1024) roads.Add(road);
                Pairs.Add(id,road);
            }
            internal List<Road> NextList() {
                if(used==lists.Count) lists.Add(new List<Road>(2));
                return lists[used++];
            }
            internal void Clear() {
                Pairs.Clear();
                for(int i=0;i<used;i++) lists[i].Clear();
                used=0;
            }
        }

        internal readonly struct Links {
            readonly ImportRoadStore Store;
            internal readonly int Point;
            internal int First => Store.AtIndex(Point).First;
            internal bool HasExit => (Store.Flags(Point)&HasExitFlag)!=0;
            internal Links(ImportRoadStore store,int point) { Store=store; Point=point; }
            internal bool Contains(Spot end,long way) {
                for(int arc=First;arc!=0;) {
                    var item=Store.Read(arc);
                    if(Store.End(item,arc)==end && Store.WayId(item)==way) return true;
                    arc=item.Next(arc);
                }
                return false;
            }
            internal bool RequiresRules(HashSet<long> via) {
                if((Store.Flags(Point)&RulesFlag)!=0) return true;
                if(via.Count!=0) for(int arc=First;arc!=0;) {
                    var item=Store.Read(arc);
                    if(via.Contains(Store.WayId(item))) return true;
                    arc=item.Next(arc);
                }
                return false;
            }
            internal Spot NextPoint(ref int arc) {
                var item=Store.Read(arc);
                var target=Store.End(item,arc);
                arc=item.Next(arc);
                return target;
            }
            internal int Assign(int serial) {
                for(int arc=First;arc!=0;) {
                    var item=Store.Read(arc);
                    serial=checked(serial+1);
                    if(arc>0) item.ForwardId=serial; else item.BackwardId=serial;
                    if(item.Style<0) {
                        var pair=Store.pinned[~item.Style];
                        (arc>0 ? pair : pair.Back).CacheId=serial;
                    }
                    Store.Write(arc,item);
                    arc=item.Next(arc);
                }
                return serial;
            }
            // Only writable junctions need persistent pairs. During encoding,
            // each tile has its own pair table and reads immutable records.
            internal List<Road> ReadEdges(EdgeBuffer buffer=null,List<Road> scratch=null) {
                var result=scratch??buffer?.NextList()??new List<Road>(2);
                result.Clear();
                for(int arc=First;arc!=0;) {
                    var item=Store.Read(arc);
                    Road road;
                    if(item.Style<0) road=Store.pinned[~item.Style];
                    else if(buffer==null || !buffer.Pairs.TryGetValue(item.ForwardId,out road)) {
                        road=Store.styles[item.Style].Restore(Store.AtIndex(item.From).Point,Store.AtIndex(item.To).Point,item,buffer?.NextPair);
                        if(buffer==null) {
                            item.Style=~Store.pinned.Count;
                            Store.pinned.Add(road);
                            Store.Write(arc,item);
                        } else buffer.Add(item.ForwardId,road);
                    }
                    result.Add(arc>0 ? road : road.Back);
                    arc=item.Next(arc);
                }
                return result;
            }
        }
        Spot End(Segment item,int arc) => AtIndex(arc>0 ? item.To : item.From).Point;
        long WayId(Segment item) => item.Style<0 ? pinned[~item.Style].WayId : styles[item.Style].WayId;
        Links At(Spot p) {
            if(p.Link is {} existing) return existing;
            if(p.HasRoads) throw new InvalidOperationException("Unexpected materialized junction during import");
            int index=pointCount++;
            if((index&PointMask)==0) points.Add((new Junction[PointMask+1],new byte[PointMask+1]));
            AtIndex(index).Point=p;
            p.Compact(this,index);
            return new Links(this,index);
        }
        void Append(Links links,int arc,bool allowed,bool special) {
            ref var list=ref AtIndex(links.Point);
            if(list.Last==0) list.First=arc;
            else {
                var previous=Read(list.Last);
                if(list.Last>0) previous.NextForward=arc; else previous.NextBackward=arc;
                Write(list.Last,previous);
            }
            list.Last=arc;
            ref byte flags=ref Flags(links.Point);
            if(allowed) flags|=HasExitFlag;
            if(special) flags|=RulesFlag;
        }
        internal void Add(Road edge,MapImport.Way way,ref int style) {
            bool special=!edge.PlainSegment || !edge.Back.PlainSegment;
            int key;
            if(special) {
                key=~pinned.Count;
                pinned.Add(edge);
            } else {
                if(style<0) { style=styles.Count; styles.Add(new Style(way)); }
                key=style;
            }
            AppendSegment(edge.Back.To,edge.To,key,edge.Context,edge.AtWayStart,edge.WayEnd,edge.Allowed,edge.Back.Allowed);
        }
        // The first plain segment established the style and the way-wide
        // advisory flags. Only endpoints and position change along this way.
        internal void ContinuePlain(Spot from,Spot to,MapImport.Way way,int style,int index) {
            double dx=to.X-from.X,dy=to.Y-from.Y;
            if(Math.Sqrt(dx*dx+dy*dy)<0.05) return;
            AppendSegment(from,to,style,way.Context,index==1,index==way.Nodes.Length-1,way.Direction>=0,way.Direction<=0);
        }
        void AppendSegment(Spot from,Spot to,int key,RoadContext context,bool start,bool end,bool forward,bool backward) {
            var a=At(from);
            var b=At(to);
            if((count&Mask)==0) AddBlock();
            count=checked(count+1);
            Write(count,new Segment {From=a.Point,To=b.Point,Style=key,Context=context,
                Flags=(start ? 1 : 0)|(end ? 2 : 0)});
            Append(a,count,forward,key<0);
            Append(b,-count,backward,key<0);
        }
        public void Dispose() {
            foreach(var block in blocks) block.Dispose();
            blocks.Clear();
            styles.Clear(); styles.TrimExcess();
            points.Clear();
            pinned.Clear(); pinned.TrimExcess();
        }
    }
}
