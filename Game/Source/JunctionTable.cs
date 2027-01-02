using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace AudioDrive {
    // The persistent ordinal is used by the road tiles and spatial indexes.
    // Store records in tile order, so loading a street touches neighbouring
    // records even when its OSM IDs were assigned years apart.
    internal sealed class JunctionTable : IReadOnlyList<Spot> {
        const int Magic=0x314E4A41,Shift=10,Width=1<<Shift,Mask=Width-1;
        [StructLayout(LayoutKind.Sequential)]
        internal struct Entry {
            internal double X,Y;
            internal long NetworkId;
            internal int Ordinal,Page;
            internal Entry(Spot p) {
                X=p.X; Y=p.Y; NetworkId=p.NetworkId; Ordinal=p.Ordinal; Page=p.Page;
            }
        }
        sealed class Part {
            internal long Offset;
            internal int Size;
            internal byte[] Hash;
            internal bool Negative;
            internal double Left=double.PositiveInfinity,Right=double.NegativeInfinity;
            internal double Bottom=double.PositiveInfinity,Top=double.NegativeInfinity;
            internal Entry[] Data;
            internal LinkedListNode<Part> Node;
        }
        readonly int[] slots;
        readonly Part[] parts;
        readonly string path;
        readonly int pageCount;
        WorldCache.Pages owner;
        RegionalMap projection;
        readonly Dictionary<int,Spot> pinned=new();
        readonly Dictionary<int,WeakReference<Spot>> live=new();
        readonly LinkedList<Part> recent=new();
        int sweepAt=4096,generation;
        bool searching;
        FileStream searchFile;
        // The road cache counts nested and concurrent searches. Open lazily
        // since a route may visit only a few of the enabled regions.
        internal void Searching(bool enabled) {
            lock(recent) {
                searching=enabled;
                if(!enabled) {
                    searchFile?.Dispose();
                    searchFile=null;
                    Trim();
                    Sweep();
                }
            }
        }
        void Trim() {
            if(!MapMemory.Enabled) return;
            while(recent.Count>(searching ? 96 : 32)) {
                var old=recent.Last.Value;
                recent.RemoveLast();
                old.Data=null; old.Node=null;
            }
        }
        void Sweep() {
            int current=GC.CollectionCount(0);
            if(generation==current) return;
            generation=current;
            foreach(var pair in live) if(!pair.Value.TryGetTarget(out _)) live.Remove(pair.Key);
            sweepAt=live.Count+Math.Max(4096,live.Count/2);
        }
        public int Count => slots.Length;
        internal int Resident { get { lock(recent) return recent.Count; } }
        internal int Pinned => pinned.Count;
        internal readonly (double MinX,double MaxX,double MinY,double MaxY) Extent;
        internal static Action Write(BinaryWriter output,List<Spot> nodes,List<int>[] cells) {
            var slots=new int[nodes.Count];
            var parts=new List<Part>();
            using var raw=new MemoryStream(Width*32);
            var records=new Entry[Width];
            int pos=0;
            var part=new Part();
            foreach(var cell in cells) foreach(int ordinal in cell) {
                var point=nodes[ordinal];
                if(point.Ordinal!=ordinal) throw new InvalidDataException("Junction order");
                slots[ordinal]=pos;
                records[pos&Mask]=new Entry(point);
                part.Negative|=point.NetworkId<0;
                part.Left=Math.Min(part.Left,point.X); part.Right=Math.Max(part.Right,point.X);
                part.Bottom=Math.Min(part.Bottom,point.Y); part.Top=Math.Max(part.Top,point.Y);
                int length=(pos&Mask)+1;
                if(++pos<nodes.Count && length<Width) continue;
                raw.SetLength(0);
                raw.Write(MemoryMarshal.AsBytes(records.AsSpan(0,length)));
                var data=RoadCompression.Pack(raw);
                output.Write(data);
                part.Size=data.Length;
                part.Hash=SHA256.HashData(data);
                parts.Add(part);
                part=new Part();
            }
            if(pos!=nodes.Count) throw new InvalidDataException("Junction count");
            // Directory follows the road checks, which are written by the caller.
            return ()=>WriteDirectory(output,slots,parts);
        }
        static void WriteDirectory(BinaryWriter output,int[] slots,List<Part> parts) {
            output.Write(Magic);
            output.Write(slots.Length);
            output.Write(MemoryMarshal.AsBytes(slots.AsSpan()));
            foreach(var p in parts) {
                output.Write(p.Size); output.Write(p.Hash); output.Write(p.Negative);
                output.Write(p.Left); output.Write(p.Right); output.Write(p.Bottom); output.Write(p.Top);
            }
        }
        internal JunctionTable(string path,BinaryReader reader,long offset,long end,int pages) {
            this.path=path;
            pageCount=pages;
            if(reader.ReadInt32()!=Magic) throw new InvalidDataException("Junction directory");
            int count=reader.ReadInt32();
            if(count<=0 || count>512L*pages || count<pages ||
                4L*count>reader.BaseStream.Length-reader.BaseStream.Position)
                throw new InvalidDataException("Junction count");
            MapPreparation.Current?.Check(4L*count);
            slots=new int[count];
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(slots.AsSpan()));
            foreach(int slot in slots) if((uint)slot>=(uint)count) throw new InvalidDataException("Junction slot");
            parts=new Part[((count-1)>>Shift)+1];
            double x0=double.PositiveInfinity,y0=x0,x1=double.NegativeInfinity,y1=x1;
            for(int i=0;i<parts.Length;i++) {
                var p=parts[i]=new Part {Offset=offset,Size=reader.ReadInt32(),Hash=reader.ReadBytes(32),
                    Negative=reader.ReadBoolean(),Left=reader.ReadDouble(),Right=reader.ReadDouble(),
                    Bottom=reader.ReadDouble(),Top=reader.ReadDouble()};
                if(p.Size<8 || p.Size>Width*64 || p.Size>end-offset || !(p.Left<=p.Right && p.Bottom<=p.Top))
                    throw new InvalidDataException("Junction block");
                x0=Math.Min(x0,p.Left); x1=Math.Max(x1,p.Right);
                y0=Math.Min(y0,p.Bottom); y1=Math.Max(y1,p.Top);
                offset+=p.Size;
            }
            if(offset!=end) throw new InvalidDataException("Junction extent");
            Extent=(x0,x1,y0,y1);
            MapMemory.Track(recent,Trim);
        }
        internal void Pin(int ordinal,Spot point) {
            if(ordinal==-1) return;
            if((uint)ordinal>=(uint)Count || point.Page<=0 || point.Page>pageCount || !pinned.TryAdd(ordinal,point))
                throw new InvalidDataException("Header junction");
        }
        internal void Attach(WorldCache.Pages pages) {
            owner=pages;
            foreach(var pair in pinned) pair.Value.Attach(owner,pair.Key);
        }
        internal void Project(RegionalMap region) {
            // Called exactly once, after copying shared polygon rings.
            projection=region;
            foreach(var point in pinned.Values) region.Project(point);
            foreach(var weak in live.Values) if(weak.TryGetTarget(out var point)) region.Project(point);
        }
        Entry[] Block(int index,FileStream input=null) {
            lock(recent) {
                var part=parts[index];
                if(part.Data==null) {
                    var bytes=ArrayPool<byte>.Shared.Rent(part.Size);
                    try {
                        if(input==null && searching)
                            input=searchFile??=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.RandomAccess);
                        using var temporary=input==null ? File.OpenRead(path) : null;
                        var file=input??temporary;
                        file.Position=part.Offset;
                        WorldCache.ReadPage(path,file,bytes.AsSpan(0,part.Size));
                        Span<byte> digest=stackalloc byte[32];
                        SHA256.HashData(bytes.AsSpan(0,part.Size),digest);
                        if(!digest.SequenceEqual(part.Hash)) throw WorldCache.DamagedPage(path);
                        using var data=RoadCompression.Open(bytes,0,part.Size,out var scratch);
                        try {
                            var entries=new Entry[Math.Min(Width,Count-(index<<Shift))];
                            data.ReadExactly(MemoryMarshal.AsBytes(entries.AsSpan()));
                            if(data.ReadByte()!=-1) throw WorldCache.DamagedPage(path);
                            for(int i=0;i<entries.Length;i++) {
                                ref var e=ref entries[i];
                                if((uint)e.Ordinal>=(uint)Count || slots[e.Ordinal]!=(index<<Shift)+i ||
                                    e.Page<=0 || e.Page>pageCount) throw WorldCache.DamagedPage(path);
                            }
                            part.Data=entries;
                        } finally { if(scratch!=null) ArrayPool<byte>.Shared.Return(scratch); }
                    } finally { ArrayPool<byte>.Shared.Return(bytes); }
                    part.Node=recent.AddFirst(part);
                    Trim();
                } else if(recent.First!=part.Node) {
                    recent.Remove(part.Node);
                    recent.AddFirst(part.Node);
                }
                return part.Data;
            }
        }
        public Spot this[int ordinal] {
            get {
                if((uint)ordinal>=(uint)Count) throw new ArgumentOutOfRangeException(nameof(ordinal));
                if(pinned.TryGetValue(ordinal,out var point)) return point;
                lock(recent) {
                    if(live.TryGetValue(ordinal,out var weak) && weak.TryGetTarget(out point)) return point;
                    int slot=slots[ordinal];
                    var e=Block(slot>>Shift)[slot&Mask];
                    if(e.Ordinal!=ordinal) throw WorldCache.DamagedPage(path);
                    point=new Spot {X=e.X,Y=e.Y,NetworkId=e.NetworkId,Page=e.Page};
                    projection?.Project(point);
                    point.Attach(owner,ordinal);
                    if(weak==null) live.Add(ordinal,new WeakReference<Spot>(point));
                    else weak.SetTarget(point);
                    if(live.Count>=sweepAt) Sweep();
                    return point;
                }
            }
        }
        internal IEnumerable<Entry> Scan(bool negativeOnly,RegionalMap near) {
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072);
            for(int i=0;i<parts.Length;i++) {
                var p=parts[i];
                if(negativeOnly && !p.Negative) continue;
                if(near!=null && !owner.Region.MayReach(near,p.Left,p.Right,p.Bottom,p.Top)) continue;
                if((i&63)==0) MapPreparation.Current?.Check();
                foreach(var e in Block(i,file)) {
                    var item=e;
                    if(projection!=null) {
                        item.X=projection.X(item.X);
                        item.Y=projection.Y(item.Y);
                    }
                    yield return item;
                }
            }
        }
        public IEnumerator<Spot> GetEnumerator() {
            for(int i=0;i<Count;i++) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
