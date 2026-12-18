using System;
using System.Collections.Generic;
using System.IO;

namespace AudioDrive {
    // Disk-backed immutable spatial cells. Only the small offset directory and a
    // bounded set of recently used cells live in memory during the drive.
    sealed class SpatialCellStore<T> {
        const int Magic=0x41444331, SharedMagic=0x41444332;
        readonly bool shared;
        readonly Dictionary<long,T> recentObjects=new Dictionary<long,T>();
        readonly Queue<long> objectOrder=new Queue<long>();
        readonly string path;
        readonly Func<BinaryReader,T> read;
        readonly Dictionary<long,long> offsets=new Dictionary<long,long>(World.GridComparer);
        readonly Dictionary<long,List<T>> recent=new Dictionary<long,List<T>>(World.GridComparer);
        readonly Queue<long> order=new Queue<long>();
        internal bool Empty { get { return offsets.Count==0; } }
        internal SpatialCellStore(string path,Func<BinaryReader,T> read) {
            this.path=path; this.read=read;
            using(var input=new BinaryReader(File.OpenRead(path))) {
                int magic=input.ReadInt32();
                if(magic!=Magic && magic!=SharedMagic) throw new InvalidDataException("Spatial cache version");
                shared=magic==SharedMagic;
                long end=input.ReadInt64();
                if(end<12 || end>input.BaseStream.Length || (input.BaseStream.Length-end)%16!=0)
                    throw new InvalidDataException("Spatial cache bounds");
                input.BaseStream.Position=end;
                while(input.BaseStream.Position<input.BaseStream.Length) {
                    long key=input.ReadInt64(),offset=input.ReadInt64();
                    if(offset<12 || offset>=end) throw new InvalidDataException("Spatial cache offset");
                    offsets.Add(key,offset);
                }
            }
        }
        internal static void Save(string path,Dictionary<long,List<T>> cells,Action<BinaryWriter,T> write) {
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var output=new BinaryWriter(new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,1048576))) {
                    bool shared=!typeof(T).IsValueType;
                    output.Write(shared ? SharedMagic : Magic); output.Write(0L);
                    var references=shared ? new Dictionary<T,long>() : null;
                    if(shared) foreach(var cell in cells.Values) foreach(var item in cell) {
                        if(references.ContainsKey(item)) continue;
                        references.Add(item,output.BaseStream.Position); write(output,item);
                    }
                    var index=new Dictionary<long,long>(World.GridComparer);
                    foreach(var cell in cells) {
                        index.Add(cell.Key,output.BaseStream.Position);
                        output.Write(cell.Value.Count);
                        foreach(var item in cell.Value) { if(shared) output.Write(references[item]); else write(output,item); }
                    }
                    long end=output.BaseStream.Position;
                    foreach(var item in index) { output.Write(item.Key); output.Write(item.Value); }
                    output.BaseStream.Position=4; output.Write(end);
                }
                if(File.Exists(path)) File.Replace(temporary,path,null); else File.Move(temporary,path);
            } finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        internal bool TryGet(long key,out List<T> group) {
            lock(recent) {
                if(recent.TryGetValue(key,out group)) return true;
                long offset;
                if(!offsets.TryGetValue(key,out offset)) return false;
                using(var input=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096))) {
                    input.BaseStream.Position=offset;
                    int count=input.ReadInt32();
                    if(count<0 || count>10000000) throw new InvalidDataException("Spatial cache count");
                    group=new List<T>(count);
                    if(!shared) { for(int i=0;i<count;i++) group.Add(read(input)); }
                    else {
                        var references=new long[count];
                        for(int i=0;i<count;i++) references[i]=input.ReadInt64();
                        foreach(long reference in references) {
                            if(reference<12 || reference>=offset) throw new InvalidDataException("Spatial cache reference");
                            T item;
                            if(!recentObjects.TryGetValue(reference,out item)) {
                                input.BaseStream.Position=reference; item=read(input);
                                if(recentObjects.Count>=512) recentObjects.Remove(objectOrder.Dequeue());
                                recentObjects.Add(reference,item); objectOrder.Enqueue(reference);
                            }
                            group.Add(item);
                        }
                    }
                }
                if(recent.Count>=64) recent.Remove(order.Dequeue());
                recent.Add(key,group); order.Enqueue(key);
                return true;
            }
        }
    }
}
