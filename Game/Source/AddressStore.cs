using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AudioDrive {
    sealed class AddressIndexException : Exception {
        public AddressIndexException(Exception cause) : base(cause.Message,cause) {}
    }
    // Records are sequential for text search, with a backwards chain per spatial cell.
    sealed partial class AddressStore : IDisposable {
        string path;
        readonly string temporary;
        readonly Dictionary<long,long> cells=new Dictionary<long,long>(World.GridComparer);
        BinaryWriter writer;
        long end;
        const int HeaderSize=24;
        internal double Latitude { get; private set; }
        internal double Longitude { get; private set; }
        internal bool IsBuilding { get { return writer!=null; } }
        static int Cell(double value) { return (int)Math.Floor(value/250); }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct FileBasicInfo {
            internal long Creation,Access,Write,Change;
            internal uint Attributes;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            int kind,out FileBasicInfo info,int bytes);
        // LastWriteTime alone can survive a replacement. NTFS records changes to
        // the file separately. Hash small maps directly because timestamp updates
        // may be coalesced on fast successive writes. Fall back to hashing on other volumes.
        internal static string SourceVersion(string path) {
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536)) {
                FileBasicInfo info;
                string token;
                if(file.Length>1048576 && GetFileInformationByHandleEx(file.SafeFileHandle,0,out info,
                    System.Runtime.InteropServices.Marshal.SizeOf(typeof(FileBasicInfo))) && info.Change>0)
                    token=info.Creation+"|"+info.Change;
                else using(var sha=SHA256.Create()) token=BitConverter.ToString(sha.ComputeHash(file));
                return path+"|"+file.Length+"|"+File.GetLastWriteTimeUtc(path).Ticks+"|"+token;
            }
        }
        const string CachePrefix="addresses-v10-";
        internal static bool IsManaged(string path) => path!=null &&
            Path.GetFileName(path).StartsWith(CachePrefix,StringComparison.OrdinalIgnoreCase);
        internal static string CachePath(string root,string[] files,Dictionary<string,string> labels,Dictionary<string,string> sides=null,IDictionary<string,string> stamps=null) {
            string folder=Path.Combine(root,"MapCache");
            Directory.CreateDirectory(folder);
            using(var sha=SHA256.Create()) {
                var versions=files.Select(path=>{
                    string label;
                    label=null; if(labels!=null) labels.TryGetValue(path,out label);
                    string side=null; if(sides!=null) sides.TryGetValue(path,out side);
                    string stamp;
                    return (stamps!=null && stamps.TryGetValue(path,out stamp) ? stamp : SourceVersion(path))+"|"+label+"|"+side;
                });
                string key=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(MapNames.CacheKey+"\n"+string.Join("\n",versions)))).Replace("-","");
                return Path.Combine(folder,CachePrefix+key.Substring(0,32)+".bin");
            }
        }

        public AddressStore(string path,bool regional=false,bool readOnly=false) {
            this.path=path;
            MapMemory.Track(recent,TrimRecent);
            if(File.Exists(path) && !CacheReadGuard.Invalid(path)) {
                try {
                    using(var input=Open(path)) {
                        end=input.ReadInt64();
                        Latitude=input.ReadDouble(); Longitude=input.ReadDouble();
                        if(!(Math.Abs(Latitude)<=90) || !(Math.Abs(Longitude)<=180)) throw new InvalidDataException();
                        if(end==Manifest && !readOnly) ReadParts(input);
                        else IndexDirectory.ReadCells(input.BaseStream,end,HeaderSize,cells);
                    }
                    return;
                } catch(InvalidDataException) { cells.Clear(); }
                  catch(IOException error) when(CacheBusyException.Locked(error)) { throw new CacheBusyException(error); }
                  catch(IOException) { cells.Clear(); }
            }
            if(readOnly) throw new InvalidDataException("Invalid regional point file");
            if(regional) Parts=new List<AddressStore>();
            temporary=GameData.CacheTemporary(path);
            writer=new BinaryWriter(regional ? new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536) : PackedCache.Create(temporary));
            writer.Write(0L);
            writer.Write(0d); writer.Write(0d);
        }
        static BinaryReader Open(string path) {
            return new BinaryReader(PackedCache.Open(path));
        }
        public void Add(Spot spot) {
            if(writer==null) return;
            try {
                if(Parts==null) Write(spot);
                else {
                    if(current==null) {
                        current=new AddressStore(GameData.CacheTemporary(path));
                        current.streets=new Dictionary<string,StreetBounds>(StringComparer.Ordinal);
                        Parts.Add(current);
                    }
                    if(spot.Street!="") {
                        if(!current.streets.TryGetValue(spot.Street,out var area))
                            current.streets.Add(spot.Street,area=new StreetBounds());
                        area.Add(spot);
                    }
                    current.Write(spot);
                }
            }
            catch(IOException error) { throw new AddressIndexException(error); }
        }
        void Write(Spot spot) {
            long key=World.GridKey(Cell(spot.X),Cell(spot.Y)), previous;
            cells.TryGetValue(key,out previous);
            cells[key]=writer.BaseStream.Position;
            writer.Write(previous);
            writer.Write(spot.X); writer.Write(spot.Y);
            writer.Write(spot.Name); writer.Write(spot.Address); writer.Write(spot.Street);
            writer.Write(spot.Level); writer.Write(spot.HasLevel);
            writer.Write(spot.IndexKinds); writer.Write((int)spot.Voice); writer.Write(spot.VoiceRadius); writer.Write(spot.Entrance);
            writer.Write(spot.OsmId); writer.Write(spot.OsmType??""); writer.Write(spot.MapSource??"");
            writer.Write(spot.Tags==null ? 0 : spot.Tags.Count);
            if(spot.Tags!=null) foreach(var tag in spot.Tags) { writer.Write(tag.Key); writer.Write(tag.Value); }
        }
        internal RegionalMap Region;
        internal readonly HashSet<(string,long)> Omitted=new();
        bool Visible(Spot p) => Omitted.Count==0 || !Omitted.Contains((p.OsmType,p.OsmId));
        AddressStore() {}
        internal static AddressStore Join(RegionalMap[] regions,Func<World,AddressStore> get) {
            var first=get(regions[0].Map);
            var view=new AddressStore {Latitude=first.Latitude,Longitude=first.Longitude,Parts=new()};
            foreach(var region in regions) foreach(var part in get(region.Map).Parts) {
                part.Region=region;
                view.Parts.Add(part);
            }
            return view;
        }
        Spot Read(BinaryReader input,Spot reuse=null,Dictionary<string,string> tags=null) {
            var spot=reuse??new Spot();
            spot.X=input.ReadDouble(); spot.Y=input.ReadDouble();
            spot.Name=input.ReadString(); spot.Address=input.ReadString(); spot.Street=input.ReadString();
            spot.Level=input.ReadInt32(); spot.HasLevel=input.ReadBoolean();
            spot.IndexKinds=input.ReadByte(); spot.Voice=(PlaceVoice)input.ReadInt32();
            spot.VoiceRadius=input.ReadDouble(); spot.Entrance=input.ReadBoolean();
            spot.OsmId=input.ReadInt64(); spot.OsmType=input.ReadString(); spot.MapSource=input.ReadString();
            int count=input.ReadInt32();
            if(count<0 || count>65536) throw new InvalidDataException("Map cache tag count");
            if(count>0) {
                tags??=new Dictionary<string,string>(count);
                tags.Clear();
                for(int i=0;i<count;i++) tags.Add(input.ReadString(),input.ReadString());
                spot.Tags=tags;
            } else spot.Tags=null;
            if(Region!=null) {
                Region.Project(spot);
                spot.OsmId=Region.Scope(spot.OsmId);
            }
            return spot;
        }
        public void Complete(double latitude,double longitude,World world=null) {
            if(writer==null) return;
            Latitude=latitude; Longitude=longitude;
            if(Parts!=null) {
                EndRegion(latitude,longitude);
                PublishParts(world);
            }
            end=writer.BaseStream.Position;
            foreach(var cell in cells) { writer.Write(cell.Key); writer.Write(cell.Value); }
            writer.BaseStream.Position=0;
            writer.Write(Parts==null ? end : Manifest);
            writer.Write(latitude); writer.Write(longitude);
            writer.Dispose(); writer=null;
            try { File.Move(temporary,path); }
            catch(IOException) { if(!File.Exists(path)) throw; File.Replace(temporary,path,null); }
            CacheReadGuard.Replaced(path);
        }
        // A regional scan sees the same UTF-8 keys and values many times.
        // Match the exact bytes before decoding. The fixed slots belong to
        // this scan only and never grow with the number of unique addresses.
        sealed class IndexReader : BinaryReader {
            const int Slots=2048,Width=64;
            readonly byte[] data=new byte[Slots*Width];
            readonly byte[] lengths=new byte[Slots];
            readonly string[] strings=new string[Slots];
            readonly byte[] window=new byte[65536];
            readonly long end;
            int cursor,filled;
            long start=HeaderSize;
            internal long Position => start+cursor;
            internal IndexReader(string path,long end) : base(PackedCache.Open(path)) {
                this.end=end;
                BaseStream.Position=HeaderSize;
            }
            // Keep the same record decoder as random reads. Only the sequential
            // scan may look ahead, and never into the spatial cell directory.
            void Refill(int size) {
                start+=cursor;
                filled-=cursor;
                window.AsSpan(cursor,filled).CopyTo(window);
                cursor=0;
                int wanted=(int)Math.Min(window.Length,end-start);
                if(size>wanted) throw new InvalidDataException("Map cache record size");
                BaseStream.ReadExactly(window,filled,wanted-filled);
                filled=wanted;
            }
            ReadOnlySpan<byte> Take(int size) {
                if(size>filled-cursor) Refill(size);
                int offset=cursor;
                cursor+=size;
                return window.AsSpan(offset,size);
            }
            public override long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));
            public override int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
            public override double ReadDouble() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));
            public override bool ReadBoolean() => ReadByte()!=0;
            public override byte ReadByte() {
                if(cursor==filled) Refill(1);
                return window[cursor++];
            }
            public override string ReadString() {
                long before=Position;
                int size=Read7BitEncodedInt();
                if(size==0) return "";
                if(size<0 || size>end-Position) throw new InvalidDataException("Map cache string length");
                if(size>window.Length) {
                    // BinaryReader decodes exceptional strings incrementally.
                    BaseStream.Position=before;
                    using var large=new BinaryReader(BaseStream,Encoding.UTF8,true);
                    string text=large.ReadString();
                    start=BaseStream.Position;
                    filled=cursor=0;
                    return text;
                }
                var value=Take(size);
                if(size>Width) return Encoding.UTF8.GetString(value);
                var hash=new HashCode();
                hash.AddBytes(value);
                int slot=hash.ToHashCode()&(Slots-1);
                var previous=data.AsSpan(slot*Width,size);
                if(lengths[slot]==size && value.SequenceEqual(previous)) return strings[slot];
                value.CopyTo(previous);
                lengths[slot]=(byte)size;
                return strings[slot]=Encoding.UTF8.GetString(value);
            }
        }
        // Only index builders may borrow this point. Neither the point nor
        // its tag dictionary may escape the synchronous callback.
        internal void ScanForIndex(Action<long,Spot> append,Action<int> progress=null) {
            using var input=new IndexReader(path,end);
            long step=Math.Max(1,(end-HeaderSize)/100),next=HeaderSize+step;
            progress?.Invoke(0);
            var point=new Spot();
            var tags=new Dictionary<string,string>();
            while(input.Position<end) {
                long offset=input.Position;
                input.ReadInt64();
                Read(input,point,tags);
                append(offset,point);
                if(progress!=null && input.Position>=next && input.Position<end) {
                    progress((int)((input.Position-HeaderSize)*100/(end-HeaderSize)));
                    next=input.Position+step;
                }
            }
            progress?.Invoke(100);
        }
        internal IEnumerable<Spot> ReadAt(IEnumerable<long> offsets,bool preserveCount=false) {
            using(var input=Open(path)) {
                foreach(long offset in offsets) {
                    if(offset<HeaderSize || offset>=end) throw new InvalidDataException("Place index address");
                    input.BaseStream.Position=offset; input.ReadInt64();
                    var p=Read(input);
                    if(Visible(p)) yield return p;
                    else if(preserveCount) yield return null;
                }
            }
        }
        public IEnumerable<Spot> All() {
            if(Parts!=null) {
                foreach(var part in Parts) foreach(var item in part.All()) yield return item;
                yield break;
            }
            using(var input=Open(path)) {
                input.BaseStream.Position=HeaderSize;
                while(input.BaseStream.Position<end) {
                    input.ReadInt64();
                    var p=Read(input);
                    if(Visible(p)) yield return p;
                }
            }
        }
        IEnumerable<Spot> ReadCell(BinaryReader input,long offset,bool all=false) {
            while(offset!=0) {
                Spot p;
                try {
                    input.BaseStream.Position=offset;
                    long previous=input.ReadInt64();
                    if(previous!=0 && (previous<HeaderSize || previous>=offset)) throw new InvalidDataException("Address cell chain");
                    offset=previous;
                    p=Read(input);
                } catch(Exception error) when(CacheReadGuard.ReadError(error)) {
                    guard.Failed(path,error);
                    throw;
                }
                if(all || Visible(p)) yield return p;
            }
        }
        public IEnumerable<Spot> Around(double x,double y,double radius) {
            if(Parts!=null) {
                foreach(var part in Parts) if(part.Intersects(x,y,radius))
                    foreach(var item in part.Around(x,y,radius)) yield return item;
                yield break;
            }
            Region?.Local(ref x,ref y,ref radius);
            BinaryReader input=null;
            try {
                for(int i=Cell(x-radius);i<=Cell(x+radius);i++)
                    for(int j=Cell(y-radius);j<=Cell(y+radius);j++) {
                        long offset;
                        if(!cells.TryGetValue(World.GridKey(i,j),out offset)) continue;
                        if(input==null) input=Open(path);
                        foreach(var point in ReadCell(input,offset)) yield return point;
                    }
            } finally { if(input!=null) input.Dispose(); }
        }
        internal IEnumerable<Spot> RandomAddresses(Random random,double? x=null,double? y=null,double radius=0) {
            var groups=new List<(int,IEnumerable<List<Spot>>)>();
            if(Parts==null) AddCells(this);
            else foreach(var part in Parts)
                if(!x.HasValue || !y.HasValue || part.Intersects(x.Value,y.Value,radius)) AddCells(part);
            foreach(var cell in ShuffleParts(groups,random)) {
                for(int j=0;j<cell.Count;j++) {
                    int pick=random.Next(j,cell.Count);
                    var point=cell[pick]; cell[pick]=cell[j];
                    yield return point;
                }
            }
            void AddCells(AddressStore part) {
                var offsets=part.CellOffsets(x,y,radius);
                groups.Add((offsets?.Count??part.cells.Count,part.RandomCells(offsets,random)));
            }
        }
        List<long> CellOffsets(double? x,double? y,double radius) {
            List<long> offsets=null;
            if(x.HasValue && y.HasValue) {
                double cx=x.Value,cy=y.Value;
                Region?.Local(ref cx,ref cy,ref radius);
                x=cx; y=cy;
                offsets=new List<long>();
                for(int i=Cell(x.Value-radius);i<=Cell(x.Value+radius);i++)
                    for(int j=Cell(y.Value-radius);j<=Cell(y.Value+radius);j++) {
                        long offset;
                        if(cells.TryGetValue(World.GridKey(i,j),out offset)) offsets.Add(offset);
                    }
            }
            return offsets;
        }
        IEnumerable<List<Spot>> RandomCells(List<long> offsets,Random random) {
            using var input=Open(path);
            foreach(long offset in RandomCellOffsets(offsets,random))
                yield return ReadCell(input,offset).ToList();
        }
        IEnumerable<long> RandomCellOffsets(List<long> offsets,Random random) {
            if(offsets!=null || cells.Count<=4096) {
                offsets??=new List<long>(cells.Values);
                for(int i=0;i<offsets.Count;i++) {
                    int pick=random.Next(i,offsets.Count);
                    long offset=offsets[pick];
                    offsets[pick]=offsets[i];
                    yield return offset;
                }
                yield break;
            }
            // The immutable directory already stores each cell head exactly once.
            // A country-wide suggestion needs only a small sample of these offsets.
            using var directory=new BinaryReader(PackedCache.Open(path));
            foreach(int index in RandomSequence.Indices(cells.Count,random)) {
                directory.BaseStream.Position=end+16L*index+8;
                long offset=directory.ReadInt64();
                if(offset<HeaderSize || offset>=end) throw new InvalidDataException("Address cell offset");
                yield return offset;
            }
        }
        readonly CacheReadGuard guard=new();
        readonly Dictionary<long,Spot[]> recent=new Dictionary<long,Spot[]>(World.GridComparer);
        readonly Queue<long> recentOrder=new Queue<long>();
        internal IEnumerable<Spot> AroundCached(double x,double y,double radius) {
            // Small, repeatedly queried neighbourhoods keep stable Spot references for audio.
            // Large order searches stream directly from disk and do not evict the driving neighbourhood.
            if(radius>1000) return Around(x,y,radius);
            if(Parts!=null) return Parts.Where(p=>p.Intersects(x,y,radius)).SelectMany(p=>p.AroundCached(x,y,radius));
            if(guard.Unavailable) return Array.Empty<Spot>();
            try { return ReadNearby(x,y,radius); }
            catch(Exception error) when(CacheReadGuard.ReadError(error)) {
                guard.Failed(path,error);
                return Array.Empty<Spot>();
            }
        }
        void TrimRecent() {
            while(recent.Count>256) recent.Remove(recentOrder.Dequeue());
        }
        List<Spot> ReadNearby(double x,double y,double radius) {
            Region?.Local(ref x,ref y,ref radius);
            lock(recent) {
                var result=new List<Spot>();
                BinaryReader input=null;
                try {
                    for(int i=Cell(x-radius);i<=Cell(x+radius);i++) for(int j=Cell(y-radius);j<=Cell(y+radius);j++) {
                        long key=World.GridKey(i,j),offset;
                        Spot[] group;
                        if(!recent.TryGetValue(key,out group)) {
                            if(!cells.TryGetValue(key,out offset)) continue;
                            if(input==null) input=Open(path);
                            group=ReadCell(input,offset).ToArray();
                            recent.Add(key,group); recentOrder.Enqueue(key);
                            if(MapMemory.Enabled) TrimRecent();
                        }
                        result.AddRange(group);
                    }
                } finally { if(input!=null) input.Dispose(); }
                return result;
            }
        }
        public void Dispose() {
            if(Parts!=null) foreach(var part in Parts) {
                part.Dispose();
                if(part.streets!=null && File.Exists(part.path)) File.Delete(part.path);
            }
            if(writer!=null) { writer.Dispose(); writer=null; }
            if(temporary!=null && File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
