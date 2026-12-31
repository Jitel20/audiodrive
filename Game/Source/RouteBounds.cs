using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Buffers;
using System.Threading;

namespace AudioDrive {
    // A reverse search over directed road segments. Each transition retains
    // the incoming direction so a blocked turn cannot look like a shortcut.
    // Multi-way restrictions and driver-specific rules remain in forward A*.
    internal sealed class RouteBounds {
        const byte Toll=64, Ferry=128;
        struct Segment { internal int Start; internal float Meters,Seconds; }
        const int Shift=11,Width=1<<Shift,Mask=Width-1;
        readonly int count;
        readonly RegionalMap region;
        readonly RegionalMap[] owners;
        readonly RegionalNetwork network;
        internal static int Aligned(int count) => checked(BlockCount(count)*Width);
        // Keep each regional routing directory and its LRU independent. Only the
        // small page-owner table and transitions at shared nodes span regions.
        internal RouteBounds(RegionalNetwork network) {
            this.network=network;
            count=checked(network.End+network.Extra.Count);
            owners=new RegionalMap[BlockCount(count)];
            foreach(var r in network.Regions)
                Array.Fill(owners,r,r.Offset>>Shift,BlockCount(r.Count));
        }
        readonly string path;
        readonly long[] offsets;
        readonly byte[] checks;
        internal static long HeaderSize(int count) => 20L+40L*BlockCount(count);
        static int BlockCount(int n) { return n==0 ? 0 : ((n-1)>>Shift)+1; }
        internal static void Write(BinaryWriter output,IEnumerable<Spot> nodes,int count) {
            long header=output.BaseStream.Position;
            output.Write(0L); output.Write(count);
            var directory=new long[BlockCount(count)+1];
            foreach(long value in directory) output.Write(value);
            var hashes=new byte[32*(directory.Length-1)];
            output.Write(hashes);
            using var data=new MemoryStream();
            using var page=new BinaryWriter(data);
            int index=0;
            void FlushPage() {
                if(data.Length==0) return;
                SHA256.HashData(data.GetBuffer().AsSpan(0,(int)data.Length),hashes.AsSpan(((index-1)>>Shift)*32,32));
                data.WriteTo(output.BaseStream);
                data.SetLength(0);
            }
            var turns=new List<int>();
            var info=new List<byte>();
            foreach(var p in nodes) {
                var outgoing=p.ImportEdges(null);
                foreach(var r in outgoing) {
                    if((index&Mask)==0) { FlushPage(); directory[index>>Shift]=output.BaseStream.Position; }
                    if(++index!=r.CacheId) throw new InvalidDataException("Routing id order");
                    turns.Clear(); info.Clear();
                    if(r.Allowed) foreach(var link in outgoing) {
                        var from=link.Back;
                        if(from.Back==r || !RoadLinks.Legal(from,r) || !RoutePlan.ConnectedLanes(from,r)) continue;
                        if(from.Turns!=null && from.Turns.TrueForAll(t=>t.Exits.Length==1) &&
                            TurnState.Empty.Advance(from,r)==null) continue;
                        int delay=(int)RoutePlan.TransitionSeconds(from,r);
                        if(RoadToll.At(from,r)!=null || r.Toll!=null && from.Toll==null) delay|=Toll;
                        if(r.Ferry!=null) delay|=Ferry;
                        turns.Add(from.CacheId); info.Add((byte)delay);
                    }
                    double meters=r.Ferry==null?r.Length:r.Ferry.Meters;
                    double seconds=r.Allowed?r.Length/RoutePlan.TravelSpeed(r,double.MaxValue):0;
                    // Round down, preserving a lower bound after conversion to float.
                    page.Write((float)(meters*0.9999999));
                    page.Write((float)(seconds*0.9999999));
                    page.Write(turns.Count);
                    for(int i=0;i<turns.Count;i++) { page.Write(turns[i]); page.Write(info[i]); }
                }
            }
            FlushPage();
            long end=output.BaseStream.Position;
            output.BaseStream.Position=header;
            output.Write(end-header-8);
            directory[directory.Length-1]=end;
            output.Write(count);
            foreach(long value in directory) output.Write(value);
            output.Write(hashes);
            output.BaseStream.Position=end;
        }
        internal RouteBounds(string path,BinaryReader input,CancellationToken cancel,int pageLimit=2048,RegionalMap region=null) {
            this.region=region;
            cancel.ThrowIfCancellationRequested();
            this.path=path;
            long size=input.ReadInt64(),start=input.BaseStream.Position;
            count=input.ReadInt32();
            if(count<0 || count>int.MaxValue-2 || size>input.BaseStream.Length-start ||
                size<HeaderSize(count)-8+count*12L)
                throw new InvalidDataException("Routing index size");
            offsets=new long[BlockCount(count)+1];
            long expected=start-8+HeaderSize(count);
            for(int i=0;i<offsets.Length;i++) {
                long pos=input.ReadInt64();
                if((i==0 ? pos!=expected : pos<=offsets[i-1]) || pos>start+size)
                    throw new InvalidDataException("Routing directory");
                offsets[i]=pos;
            }
            if(offsets[offsets.Length-1]!=start+size) throw new InvalidDataException("Routing extent");
            checks=new byte[(offsets.Length-1)*32];
            input.BaseStream.ReadExactly(checks);
            blocks=new Block[offsets.Length-1];
            limit=Math.Max(1,pageLimit);
        }
        sealed class Block {
            internal Segment[] Roads;
            internal int[] Incoming;
            internal byte[] Flags;
            internal LinkedListNode<int> Node;
        }
        readonly Block[] blocks;
        readonly LinkedList<int> recent=new LinkedList<int>();
        readonly int limit;
        internal int Resident { get { lock(recent) return recent.Count; } }
        // A search owns its cursor. A warm search needs no file handle.
        sealed class Cursor(RouteBounds index,CancellationToken cancel) : IDisposable {
            BinaryReader reader;
            int page=-1;
            Block current;
            internal BinaryReader Reader => reader??=new BinaryReader(new FileStream(index.path,FileMode.Open,FileAccess.Read,FileShare.Read,32768));
            Dictionary<RegionalMap,Cursor> children;
            internal Block Get(int id) {
                if(page!=id) {
                    if(index.owners==null) current=index.Load(id,this);
                    else if(index.owners[id] is RegionalMap owner) {
                        children??=new();
                        if(!children.TryGetValue(owner,out var child)) {
                            child=new Cursor(owner.Pages.LocalBounds(cancel),cancel);
                            children.Add(owner,child);
                        }
                        current=child.Get(id-(owner.Offset>>Shift));
                    } else current=index.ExtraBlock(id);
                    page=id;
                }
                return current;
            }
            public void Dispose() {
                reader?.Dispose();
                if(children!=null) foreach(var child in children.Values) child.Dispose();
            }
        }
        Block ExtraBlock(int id) {
            int start=(id<<Shift)-network.End;
            int length=Math.Min(Width,network.Extra.Count-start);
            var result=new Block {Roads=new Segment[length+1],Incoming=Array.Empty<int>(),Flags=Array.Empty<byte>()};
            for(int i=0;i<length;i++) {
                var road=network.Extra[start+i];
                result.Roads[i]=Weight(road);
            }
            return result;
        }
        static Segment Weight(Road road) => new Segment {
            Meters=(float)((road.Ferry?.Meters??road.Length)*0.9999999),
            Seconds=(float)(road.Length/RoutePlan.TravelSpeed(road,double.MaxValue)*0.9999999)
        };
        Block Load(int id,Cursor cursor) {
            lock(recent) {
                var block=blocks[id];
                if(block!=null) {
                    if(recent.First!=block.Node) { recent.Remove(block.Node); recent.AddFirst(block.Node); }
                    return block;
                }
                int length=Math.Min(Width,count-(id<<Shift));
                long bytes=offsets[id+1]-offsets[id]-length*12L;
                if(bytes<0 || bytes%5!=0 || bytes>64L*1024*1024) throw new InvalidDataException("Routing page");
                int size=(int)(offsets[id+1]-offsets[id]);
                var buffer=ArrayPool<byte>.Shared.Rent(size);
                try {
                    var file=cursor.Reader.BaseStream;
                    file.Position=offsets[id];
                    WorldCache.ReadPage(path,file,buffer.AsSpan(0,size));
                    Span<byte> hash=stackalloc byte[32];
                    SHA256.HashData(buffer.AsSpan(0,size),hash);
                    if(!hash.SequenceEqual(checks.AsSpan(id*32,32))) throw WorldCache.DamagedPage(path);
                    using var input=new BinaryReader(new MemoryStream(buffer,0,size,false));
                    return Decode(id,length,bytes,input);
                } finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
        }
        Block Decode(int id,int length,long bytes,BinaryReader input) {
            var block=new Block {Roads=new Segment[length+1],Incoming=new int[bytes/5],Flags=new byte[bytes/5]};
            int pos=0;
            for(int i=0;i<length;i++) {
                block.Roads[i]=new Segment {Start=pos,Meters=input.ReadSingle(),Seconds=input.ReadSingle()};
                var segment=block.Roads[i];
                if(!float.IsFinite(segment.Meters) || !float.IsFinite(segment.Seconds) ||
                    segment.Meters<0 || segment.Seconds<0) throw new InvalidDataException("Routing weight");
                if(region!=null) {
                    // A change of projection can shorten a segment. Preserve
                    // admissibility, including endpoints snapped at a cut.
                    int global=region.Offset+(id<<Shift)+i+1;
                    if(region.Network.Weights.TryGetValue(global,out var edge)) {
                        block.Roads[i]=Weight(edge);
                        block.Roads[i].Start=pos;
                    } else if(region.Scale<1) {
                        block.Roads[i].Meters=(float)(segment.Meters*region.Scale);
                        block.Roads[i].Seconds=(float)(segment.Seconds*region.Scale);
                    }
                }
                int degree=input.ReadInt32();
                if(degree<0 || degree>block.Incoming.Length-pos) throw new InvalidDataException("Routing degree");
                for(int j=0;j<degree;j++,pos++) {
                    int from=input.ReadInt32();
                    if(from<1 || from>count) throw new InvalidDataException("Routing segment");
                    block.Incoming[pos]=from+(region?.Offset??0);
                    byte flags=input.ReadByte();
                    // Turn angles can change under reprojection. Forward A* still
                    // charges the exact delay and enforces all access restrictions.
                    block.Flags[pos]=region!=null && region.Scale!=1 ? (byte)(flags&(Toll|Ferry)) : flags;
                }
            }
            if(pos!=block.Incoming.Length) throw new InvalidDataException("Routing arc count");
            block.Roads[length].Start=pos;
            block.Node=recent.AddFirst(id);
            blocks[id]=block;
            if(recent.Count>limit) { blocks[recent.Last.Value]=null; recent.RemoveLast(); }
            return block;
        }
        // Allocate labels only for touched tiles, without a graph-sized array.
        internal sealed class Estimate {
            readonly double[][] costs;
            readonly bool fastest;
            internal double Frontier=double.PositiveInfinity;
            internal int Visits;
            internal Estimate(int count,bool fastest) {
                costs=new double[BlockCount(count)][];
                this.fastest=fastest;
            }
            internal double this[int id] {
                get {
                    var page=costs[(id-1)>>Shift];
                    return page==null ? double.PositiveInfinity : page[(id-1)&Mask];
                }
                set {
                    int key=(id-1)>>Shift;
                    var page=costs[key];
                    if(page==null) {
                        costs[key]=page=new double[Width];
                        for(int i=0;i<Width;i++) page[i]=double.PositiveInfinity;
                    }
                    page[(id-1)&Mask]=value;
                }
            }
            internal double Remaining(Road edge) {
                // No unsettled label is final. Use the settled frontier as a lower
                // bound even on detours rejected by the simplified reverse graph.
                double total=Math.Min(this[edge.CacheId],Frontier);
                double weight=fastest ? edge.Length/RoutePlan.TravelSpeed(edge,double.MaxValue)
                    : edge.Ferry==null ? edge.Length : edge.Ferry.Meters;
                return Math.Max(0,total-(float)(weight*0.9999999));
            }
        }
        sealed class Positions {
            readonly int[][] pages;
            internal Positions(int count) { pages=new int[BlockCount(count)][]; }
            internal int this[int id] {
                get { var page=pages[(id-1)>>Shift]; return page==null ? 0 : page[(id-1)&Mask]; }
                set {
                    int key=(id-1)>>Shift;
                    var page=pages[key]??(pages[key]=new int[Width]);
                    page[(id-1)&Mask]=value;
                }
            }
        }
        internal Estimate Calculate(Dictionary<int,double> goals,bool fastest,bool avoidTolls,bool avoidFerries,
            CancellationToken cancel,int start=0,int reverse=0) {
            cancel.ThrowIfCancellationRequested();
            using(var input=new Cursor(this,cancel))
                return Search(input,goals,fastest,avoidTolls,avoidFerries,cancel,start,reverse);
        }
        Estimate Search(Cursor input,Dictionary<int,double> goals,bool fastest,bool avoidTolls,bool avoidFerries,
            CancellationToken cancel,int start,int reverse) {
            int n=count+2;
            var cost=new Estimate(count,fastest);
            var heap=new int[Math.Min(n,Math.Max(4096,goals.Count+1))];
            var position=new Positions(count); int size=0;
            foreach(var goal in goals) {
                int k=++size;
                cost[goal.Key]=goal.Value;
                while(k>1 && cost[heap[k/2]]>goal.Value) {
                    heap[k]=heap[k/2]; position[heap[k]]=k; k/=2;
                }
                heap[k]=goal.Key; position[goal.Key]=k;
            }
            int visits=0,exclude=(avoidTolls?Toll:0)|(avoidFerries?Ferry:0);
            while(size>0) {
                if((++visits&1023)==0) cancel.ThrowIfCancellationRequested();
                int v=heap[1];
                if(v==start || v==reverse) {
                    cost.Frontier=cost[v];
                    break;
                }
                int last=heap[size--],k=1;
                while(k*2<=size) {
                    int child=k*2;
                    if(child<size && cost[heap[child+1]]<cost[heap[child]]) child++;
                    if(cost[last]<=cost[heap[child]]) break;
                    heap[k]=heap[child]; position[heap[k]]=k; k=child;
                }
                heap[k]=last; position[last]=k; position[v]=0;
                int page=(v-1)>>Shift,local=(v-1)&Mask;
                var block=input.Get(page);
                int[] links=null;
                network?.Incoming.TryGetValue(v,out links);
                if(links!=null && avoidFerries && network.Weights[v].Ferry!=null) continue;
                int first=links==null ? block.Roads[local].Start : 0;
                int end=links?.Length??block.Roads[local+1].Start;
                for(int j=first;j<end;j++) {
                    int flags=links==null ? block.Flags[j] : 0;
                    if((flags&exclude)!=0) continue;
                    int u=links==null ? block.Incoming[j] : links[j],other=(u-1)>>Shift;
                    var road=(other==page ? block : input.Get(other)).Roads[(u-1)&Mask];
                    double next=cost[v]+(fastest?road.Seconds+(flags&63):road.Meters);
                    if(next>=cost[u]) continue;
                    cost[u]=next;
                    k=position[u];
                    if(k==0) {
                        k=++size;
                        if(k==heap.Length) Array.Resize(ref heap,Math.Min(n,heap.Length*2));
                    }
                    while(k>1 && cost[heap[k/2]]>next) {
                        heap[k]=heap[k/2]; position[heap[k]]=k; k/=2;
                    }
                    heap[k]=u; position[u]=k;
                }
            }
            cost.Visits=visits;
            return cost;
        }
    }
}
