using System;
using System.Collections.Generic;
using System.IO;

namespace AudioDrive {
    // Sharing violations are not corrupt maps. Re-importing the same map while
    // another process owns the index would also prevent publishing the result.
    sealed class CacheBusyException : Exception {
        internal CacheBusyException(Exception inner) : base(GameLanguage.Text(
            "Файл кеша карты занят. Попробуйте открыть карты ещё раз через несколько секунд.",
            "A map cache file is in use. Try opening the maps again in a few seconds."),inner) {}
        internal static bool Locked(Exception error) => error is IOException && (error.HResult & 0xffff) is 32 or 33;
    }

    // A block can fail long after loading. Corrupt data needs rebuilding,
    // a sharing violation only needs a later retry.
    sealed class CacheReadGuard {
        static int revision;
        internal static int Revision => System.Threading.Volatile.Read(ref revision);
        long retryAfter;
        internal bool Unavailable => Environment.TickCount64<System.Threading.Volatile.Read(ref retryAfter);
        internal static bool ReadError(Exception error) => error is IOException or UnauthorizedAccessException
            or InvalidDataException or FormatException or ArgumentException or OverflowException;
        internal static bool Invalid(string path) => File.Exists(path+".invalid");
        internal static void MarkInvalid(string path) {
            try { using var marker=File.Open(path+".invalid",FileMode.CreateNew,FileAccess.Write); }
            catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        internal static void Replaced(string path) {
            if(Invalid(path)) File.Delete(path+".invalid");
        }
        internal void Failed(string path,Exception error) {
            bool damaged=error is InvalidDataException or EndOfStreamException or FormatException or ArgumentException or OverflowException;
            bool missing=error is FileNotFoundException or DirectoryNotFoundException;
            if(Unavailable) return;
            System.Threading.Volatile.Write(ref retryAfter,damaged || missing ? long.MaxValue : Environment.TickCount64+2500);
            if(damaged || missing) System.Threading.Interlocked.Increment(ref revision);
            if(damaged) MarkInvalid(path);
            Diagnostics.Record(AppContext.BaseDirectory,damaged ? "cache.corrupt" : "cache.read",error);
        }
    }

    // Disk-backed immutable spatial cells. Only the small offset directory and a
    // bounded set of recently used cells live in memory during the drive.
    sealed class SpatialCellStore<T> {
        const int Magic=0x41444331, SharedMagic=0x41444332;
        bool shared;
        volatile bool ready;
        readonly CacheReadGuard guard=new();
        long end;
        readonly Dictionary<long,T> recentObjects=new Dictionary<long,T>();
        readonly Queue<long> objectOrder=new Queue<long>();
        readonly string path;
        readonly Func<BinaryReader,T> read;
        readonly Dictionary<long,long> offsets=new Dictionary<long,long>(World.GridComparer);
        readonly Dictionary<long,List<T>> recent=new Dictionary<long,List<T>>(World.GridComparer);
        readonly Queue<long> order=new Queue<long>();
        internal bool Empty { get { return ready && offsets.Count==0; } }
        internal SpatialCellStore(string path,Func<BinaryReader,T> read,bool optional=false) {
            if(CacheReadGuard.Invalid(path)) throw new InvalidDataException("Invalid spatial cache");
            this.path=path; this.read=read;
            MapMemory.Track(recent,TrimRecent);
            try { OpenDirectory(); }
            catch(IOException error) when(CacheBusyException.Locked(error)) {
                if(!optional) throw new CacheBusyException(error);
                guard.Failed(path,error);
            }
        }
        void TrimRecent() {
            while(recentObjects.Count>512) recentObjects.Remove(objectOrder.Dequeue());
            while(recent.Count>64) recent.Remove(order.Dequeue());
        }
        void OpenDirectory() {
            offsets.Clear();
            using(var input=new BinaryReader(PackedCache.Open(path))) {
                int magic=input.ReadInt32();
                if(magic!=Magic && magic!=SharedMagic) throw new InvalidDataException("Spatial cache version");
                shared=magic==SharedMagic;
                end=input.ReadInt64();
                IndexDirectory.ReadCells(input.BaseStream,end,12,offsets);
                ready=true;
            }
        }
        internal static void Save(string path,Dictionary<long,List<T>> cells,Action<BinaryWriter,T> write) {
            string temporary=GameData.CacheTemporary(path);
            try {
                using(var output=new BinaryWriter(PackedCache.Create(temporary))) {
                    bool shared=!typeof(T).IsValueType;
                    output.Write(shared ? SharedMagic : Magic); output.Write(0L);
                    var references=shared ? new Dictionary<T,long>() : null;
                    if(shared) foreach(var cell in cells.Values) foreach(var item in cell) {
                        if(references.TryAdd(item,output.BaseStream.Position)) write(output,item);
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
                CacheReadGuard.Replaced(path);
            } finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        internal bool TryGet(long key,out List<T> group,bool optional=false) {
            if(optional && guard.Unavailable) { group=null; return false; }
            try { return ReadCell(key,out group); }
            catch(Exception error) when(CacheReadGuard.ReadError(error)) {
                guard.Failed(path,error);
                if(!optional) throw;
                group=null;
                return false;
            }
        }
        internal void InvalidReference() => guard.Failed(path,new InvalidDataException("Road cell ordinal"));
        bool ReadCell(long key,out List<T> group) {
            lock(recent) {
                if(!ready) OpenDirectory();
                if(recent.TryGetValue(key,out group)) return true;
                long offset;
                if(!offsets.TryGetValue(key,out offset)) return false;
                using(var input=new BinaryReader(PackedCache.OpenSpatial(path))) {
                    input.BaseStream.Position=offset;
                    int count=input.ReadInt32();
                    if(count<0 || count>10000000 || (long)count*(shared ? 8 : 4)>end-offset-4) throw new InvalidDataException("Spatial cache count");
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
                                if(MapMemory.Enabled && recentObjects.Count>=512) recentObjects.Remove(objectOrder.Dequeue());
                                recentObjects.Add(reference,item); objectOrder.Enqueue(reference);
                            }
                            group.Add(item);
                        }
                    }
                }
                recent.Add(key,group); order.Enqueue(key);
                if(MapMemory.Enabled) TrimRecent();
                return true;
            }
        }
    }
}
