using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace AudioDrive {
    // A reverse search over directed road segments. Each transition retains
    // the incoming direction so a blocked turn cannot look like a shortcut.
    // Multi-way restrictions and driver-specific rules remain in forward A*.
    internal sealed class RouteBounds {
        const byte Toll=64, Ferry=128;
        struct Segment { internal int Start; internal float Meters,Seconds; }
        readonly Segment[] roads;
        readonly int[] incoming;
        readonly byte[] flags;
        internal static void Write(BinaryWriter output,List<Spot> nodes,int count) {
            long header=output.BaseStream.Position;
            output.Write(0L); output.Write(count);
            int total=0;
            var turns=new List<int>();
            var info=new List<byte>();
            foreach(var p in nodes) foreach(var r in p.Roads) {
                turns.Clear(); info.Clear();
                if(r.Allowed) foreach(var link in p.Roads) {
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
                output.Write((float)(meters*0.9999999));
                output.Write((float)(seconds*0.9999999));
                output.Write(turns.Count);
                for(int i=0;i<turns.Count;i++) { output.Write(turns[i]); output.Write(info[i]); }
                total=checked(total+turns.Count);
            }
            long end=output.BaseStream.Position;
            output.BaseStream.Position=header;
            output.Write(end-header-8);
            output.BaseStream.Position=end;
        }
        internal RouteBounds(BinaryReader input,CancellationToken cancel) {
            long size=input.ReadInt64();
            int count=input.ReadInt32();
            long bytes=size-4-count*12L;
            if(count<0 || count>int.MaxValue-2 || bytes<0 || bytes%5!=0 || bytes/5>int.MaxValue ||
                size>input.BaseStream.Length-input.BaseStream.Position+4)
                throw new InvalidDataException("Routing index size");
            roads=new Segment[count+2];
            incoming=new int[bytes/5]; flags=new byte[incoming.Length];
            int pos=0;
            for(int i=1;i<=count;i++) {
                if((i&4095)==0) cancel.ThrowIfCancellationRequested();
                roads[i]=new Segment {Start=pos,Meters=input.ReadSingle(),Seconds=input.ReadSingle()};
                int degree=input.ReadInt32();
                if(degree<0 || degree>incoming.Length-pos) throw new InvalidDataException("Routing degree");
                for(int j=0;j<degree;j++,pos++) {
                    int from=input.ReadInt32();
                    if(from<1 || from>count) throw new InvalidDataException("Routing segment");
                    incoming[pos]=from; flags[pos]=input.ReadByte();
                }
            }
            if(pos!=incoming.Length) throw new InvalidDataException("Routing arc count");
            roads[count+1].Start=pos;
        }
        internal double[] Calculate(Dictionary<int,double> goals,bool fastest,bool avoidTolls,bool avoidFerries,CancellationToken cancel) {
            int n=roads.Length;
            var cost=new double[n];
            for(int i=0;i<n;i++) cost[i]=double.PositiveInfinity;
            var heap=new int[Math.Min(n,Math.Max(4096,goals.Count+1))];
            var position=new int[n]; int size=0;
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
                int v=heap[1],last=heap[size--],k=1;
                while(k*2<=size) {
                    int child=k*2;
                    if(child<size && cost[heap[child+1]]<cost[heap[child]]) child++;
                    if(cost[last]<=cost[heap[child]]) break;
                    heap[k]=heap[child]; position[heap[k]]=k; k=child;
                }
                heap[k]=last; position[last]=k; position[v]=0;
                for(int j=roads[v].Start;j<roads[v+1].Start;j++) {
                    if((flags[j]&exclude)!=0) continue;
                    int u=incoming[j];
                    double next=cost[v]+(fastest?roads[u].Seconds+(flags[j]&63):roads[u].Meters);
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
            // A* already paid for the incoming segment.
            for(int i=1;i<n-1;i++) {
                if((i&16383)==0) cancel.ThrowIfCancellationRequested();
                cost[i]=Math.Max(0,cost[i]-(fastest?roads[i].Seconds:roads[i].Meters));
            }
            return cost;
        }
    }
}
