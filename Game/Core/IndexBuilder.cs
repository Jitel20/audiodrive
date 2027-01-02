using System;
using System.Collections.Generic;
using System.IO;

namespace AudioDrive {
    // Prefix postings arrive in record order. Spatial postings are sorted by X,
    // then by record offset. Both retain the existing on-disk layout.
    sealed class IndexBuilder<T> : IDisposable where T:struct {
        sealed class Group {
            internal List<T> Items;
            internal List<Run> Runs;
            internal int Count,Order;
        }
        sealed class Run {
            internal long Position;
            internal int Left,Part;
            internal T[] Buffer;
            internal int Index,Size;
            internal bool Advance(BinaryReader input,Func<BinaryReader,T> read) {
                if(++Index<Size) return true;
                if(Left==0) return false;
                input.BaseStream.Position=Position;
                if(Buffer==null) Buffer=new T[Math.Min(Left,512)];
                Size=Math.Min(Buffer.Length,Left);
                for(int i=0;i<Size;i++) Buffer[i]=read(input);
                Position=input.BaseStream.Position;
                Index=0; Left-=Size;
                return true;
            }
        }
        readonly Dictionary<string,Group> groups;
        readonly Action<BinaryWriter,T> write;
        readonly Func<BinaryReader,T> read;
        readonly Comparison<T> compare;
        readonly int limit;
        readonly string path;
        FileStream scratch;
        readonly List<Group> pending=new();
        int buffered,parts;
        internal IndexBuilder(string path,StringComparer keys,Action<BinaryWriter,T> write,
            Func<BinaryReader,T> read,Comparison<T> compare,int limit) {
            this.path=path; this.write=write; this.read=read; this.compare=compare;
            this.limit=limit;
            groups=new Dictionary<string,Group>(keys);
        }
        internal void Add(string key,T item) {
            Group group;
            if(!groups.TryGetValue(key,out group)) groups.Add(key,group=new Group {Order=groups.Count});
            if(group.Items==null) {
                group.Items=new List<T>();
                pending.Add(group);
            }
            group.Items.Add(item);
            group.Count=checked(group.Count+1);
            if(++buffered>=limit) Spill();
        }
        void Spill() {
            if(scratch==null) scratch=new FileStream(IndexDirectory.Temporary(path),FileMode.CreateNew,
                FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose);
            // Emit text runs in final directory order. During merge the cursor
            // in each spill then moves forward, even for thousands of rare keys.
            if(compare==null && parts!=0) pending.Sort(static (a,b)=>a.Order.CompareTo(b.Order));
            using(var writer=new BinaryWriter(scratch,System.Text.Encoding.UTF8,true)) {
                foreach(var g in pending) {
                    if(compare!=null) g.Items.Sort(compare);
                    (g.Runs??=new List<Run>()).Add(new Run {Position=scratch.Position,Left=g.Items.Count,Part=parts});
                    foreach(var item in g.Items) write(writer,item);
                    g.Items=null;
                }
            }
            parts++;
            pending.Clear();
            buffered=0;
        }
        // Each spill gets a read-ahead slot. Cap the total at 4 MiB even
        // for tiny spill limits. A slot collision merely causes a refill.
        sealed class MergeReader {
            const int Width=65536;
            readonly byte[][] buffers;
            readonly long[] starts;
            readonly FileStream file;
            readonly long length;
            internal MergeReader(FileStream file,int count) {
                this.file=file;
                length=file.Length;
                buffers=new byte[length<=Width ? 1 : Math.Min(count,64)][];
                starts=new long[buffers.Length];
                Array.Fill(starts,-1);
            }
            internal void Copy(BinaryWriter output,Run run,int itemSize) {
                long position=run.Position,remaining=(long)run.Left*itemSize;
                if(remaining>length-position) throw new InvalidDataException("Index run size");
                int slot=run.Part%buffers.Length;
                var buffer=buffers[slot]??=new byte[Width];
                while(remaining>0) {
                    if(starts[slot]<0 || position<starts[slot] || position-starts[slot]>=Width) {
                        if(file.Position!=position) file.Position=position;
                        file.ReadExactly(buffer,0,(int)Math.Min(length-position,Width));
                        starts[slot]=position;
                    }
                    int offset=(int)(position-starts[slot]);
                    int take=(int)Math.Min(remaining,Width-offset);
                    output.Write(buffer,offset,take);
                    position+=take;
                    remaining-=take;
                }
            }
        }
        void Merge(Group group,BinaryWriter output,BinaryReader input,int itemSize,MergeReader reader) {
            if(compare==null || group.Runs.Count==1) {
                // Stored runs already use the final fixed-width encoding.
                // Only overlapping spatial runs require decoding and sorting.
                foreach(var run in group.Runs) reader.Copy(output,run,itemSize);
            } else {
                var queue=new PriorityQueue<Run,Run>(group.Runs.Count,Comparer<Run>.Create((a,b)=>{
                    int order=compare(a.Buffer[a.Index],b.Buffer[b.Index]);
                    return order!=0 ? order : a.Position.CompareTo(b.Position);
                }));
                foreach(var run in group.Runs) if(run.Advance(input,read)) queue.Enqueue(run,run);
                while(queue.Count>0) {
                    var run=queue.Dequeue();
                    write(output,run.Buffer[run.Index]);
                    if(run.Advance(input,read)) queue.Enqueue(run,run);
                    else run.Buffer=null;
                }
            }
        }
        internal void Save(int magic,int itemSize,Func<string,Stream> create=null) {
            // The final text postings are already in order in memory.
            if(compare!=null && scratch!=null && buffered>0) Spill();
            string temporary=IndexDirectory.Temporary(path);
            try {
                using(var input=scratch==null ? null : new BinaryReader(scratch,System.Text.Encoding.UTF8,true))
                using(var output=new BinaryWriter(create?.Invoke(temporary)??new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,1048576))) {
                    output.Write(magic); output.Write(groups.Count);
                    long offset=8;
                    foreach(var key in groups.Keys) {
                        int bytes=System.Text.Encoding.UTF8.GetByteCount(key);
                        offset+=12L+bytes+1;
                        while(bytes>=128) { offset++; bytes>>=7; }
                    }
                    foreach(var pair in groups) {
                        output.Write(pair.Key); output.Write(offset); output.Write(pair.Value.Count);
                        offset+=(long)itemSize*pair.Value.Count;
                    }
                    var reader=input==null ? null : new MergeReader(scratch,compare==null ? parts : 1);
                    foreach(var g in groups.Values) {
                        if(g.Runs!=null) Merge(g,output,input,itemSize,reader);
                        if(g.Items!=null) {
                            if(compare!=null) g.Items.Sort(compare);
                            foreach(var item in g.Items) write(output,item);
                        }
                    }
                    if(output.BaseStream.Position!=offset) throw new InvalidDataException("Index size");
                }
                if(File.Exists(path)) File.Replace(temporary,path,null); else File.Move(temporary,path);
            } finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        public void Dispose() { if(scratch!=null) scratch.Dispose(); }
    }
}
