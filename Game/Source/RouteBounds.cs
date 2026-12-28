using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace AudioDrive {
    // Reverse edges without turn restrictions or delays give admissible lower
    // bounds. Only the full forward search may decide whether a turn is legal.
    internal sealed class RouteBounds {
        struct Arc { internal int From; internal float Meters,Seconds; }
        readonly int[] start;
        readonly Arc[] arcs;
        internal static void Write(BinaryWriter output,List<Spot> nodes) {
            int count=0;
            foreach(var p in nodes) foreach(var link in p.Roads) if(link.Back.Allowed) count++;
            output.Write(count); output.Write(nodes.Count);
            foreach(var p in nodes) {
                int degree=0;
                foreach(var link in p.Roads) if(link.Back.Allowed) degree++;
                output.Write(degree);
                foreach(var link in p.Roads) {
                    var r=link.Back;
                    if(!r.Allowed) continue;
                    output.Write(link.To.Ordinal);
                    // Round down even after conversion to single precision.
                    output.Write((float)((r.Ferry==null?r.Length:r.Ferry.Meters)*0.9999999));
                    output.Write((float)(r.Length/RoutePlan.TravelSpeed(r,double.MaxValue)*0.9999999));
                }
            }
        }
        internal RouteBounds(BinaryReader input,int n,CancellationToken cancel) {
            int count=input.ReadInt32();
            if(input.ReadInt32()!=n || count<0 || count*12L+n*4L>input.BaseStream.Length-input.BaseStream.Position)
                throw new InvalidDataException("Routing index size");
            arcs=new Arc[count]; start=new int[n+1];
            for(int i=0;i<n;i++) {
                if((i&4095)==0) cancel.ThrowIfCancellationRequested();
                int degree=input.ReadInt32();
                if(degree<0 || degree>count-start[i]) throw new InvalidDataException("Routing degree");
                start[i+1]=start[i]+degree;
                for(int j=start[i];j<start[i+1];j++) {
                    int from=input.ReadInt32();
                    if(from<0 || from>=n) throw new InvalidDataException("Routing node");
                    arcs[j]=new Arc {From=from,Meters=input.ReadSingle(),Seconds=input.ReadSingle()};
                }
            }
            if(start[n]!=count) throw new InvalidDataException("Routing arc count");
        }
        internal double[] Calculate(IEnumerable<int> goals,bool fastest,CancellationToken cancel) {
            int n=start.Length-1;
            var cost=new double[n];
            for(int i=0;i<n;i++) cost[i]=double.PositiveInfinity;
            // Indexed binary heap. Each junction occupies at most one slot.
            var heap=new int[n+1]; var position=new int[n]; int size=0;
            foreach(int goal in goals) if(position[goal]==0) {
                cost[goal]=0; heap[++size]=goal; position[goal]=size;
            }
            int visits=0;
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
                for(int j=start[v];j<start[v+1];j++) {
                    var arc=arcs[j]; int u=arc.From;
                    double next=cost[v]+(fastest?arc.Seconds:arc.Meters);
                    if(next>=cost[u]) continue;
                    cost[u]=next;
                    k=position[u];
                    if(k==0) k=++size;
                    while(k>1 && cost[heap[k/2]]>next) {
                        heap[k]=heap[k/2]; position[heap[k]]=k; k/=2;
                    }
                    heap[k]=u; position[u]=k;
                }
            }
            return cost;
        }
    }
}
