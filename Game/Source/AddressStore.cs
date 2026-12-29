using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AudioDrive {
    sealed class AddressIndexException : Exception {
        public AddressIndexException(Exception cause) : base(cause.Message,cause) {}
    }
    // Records are sequential for text search, with a backwards chain per spatial cell.
    sealed class AddressStore : IDisposable {
        readonly string path,temporary;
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
                return Path.Combine(folder,"addresses-v10-"+key.Substring(0,32)+".bin");
            }
        }

        public AddressStore(string path) {
            this.path=path;
            if(File.Exists(path)) {
                try {
                    using(var input=Open(path)) {
                        end=input.ReadInt64();
                        Latitude=input.ReadDouble(); Longitude=input.ReadDouble();
                        if(!(Math.Abs(Latitude)<=90) || !(Math.Abs(Longitude)<=180)) throw new InvalidDataException();
                        IndexDirectory.ReadCells(input.BaseStream,end,HeaderSize,cells);
                    }
                    return;
                } catch(InvalidDataException) { cells.Clear(); }
                  catch(IOException) { cells.Clear(); }
            }
            temporary=GameData.CacheTemporary(path);
            writer=new BinaryWriter(new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536));
            writer.Write(0L);
            writer.Write(0d); writer.Write(0d);
        }
        static BinaryReader Open(string path) {
            return new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536));
        }
        public void Add(Spot spot) {
            if(writer==null) return;
            try { Write(spot); }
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
        static Spot Read(BinaryReader input) {
            var spot=new Spot {X=input.ReadDouble(),Y=input.ReadDouble(),Name=input.ReadString(),
                Address=input.ReadString(),Street=input.ReadString(),Level=input.ReadInt32(),HasLevel=input.ReadBoolean(),
                IndexKinds=input.ReadByte(),Voice=(PlaceVoice)input.ReadInt32(),VoiceRadius=input.ReadDouble(),Entrance=input.ReadBoolean(),
                OsmId=input.ReadInt64(),OsmType=input.ReadString(),MapSource=input.ReadString()};
            int count=input.ReadInt32();
            if(count<0 || count>65536) throw new InvalidDataException("Map cache tag count");
            if(count>0) {
                spot.Tags=new Dictionary<string,string>(count);
                for(int i=0;i<count;i++) spot.Tags.Add(input.ReadString(),input.ReadString());
            }
            return spot;
        }
        public void Complete(double latitude,double longitude) {
            if(writer==null) return;
            Latitude=latitude; Longitude=longitude;
            end=writer.BaseStream.Position;
            foreach(var cell in cells) { writer.Write(cell.Key); writer.Write(cell.Value); }
            writer.BaseStream.Position=0;
            writer.Write(end);
            writer.Write(latitude); writer.Write(longitude);
            writer.Dispose(); writer=null;
            try { File.Move(temporary,path); }
            catch(IOException) { if(!File.Exists(path)) throw; File.Replace(temporary,path,null); }
        }
        internal IEnumerable<(long Offset,Spot Point)> Records() {
            using(var input=Open(path)) {
                input.BaseStream.Position=HeaderSize;
                while(input.BaseStream.Position<end) {
                    long offset=input.BaseStream.Position;
                    input.ReadInt64();
                    yield return (offset,Read(input));
                }
            }
        }
        internal IEnumerable<Spot> ReadAt(IEnumerable<long> offsets) {
            using(var input=Open(path)) {
                foreach(long offset in offsets) {
                    if(offset<HeaderSize || offset>=end) throw new InvalidDataException("Place index address");
                    input.BaseStream.Position=offset; input.ReadInt64();
                    yield return Read(input);
                }
            }
        }
        public IEnumerable<Spot> All() {
            using(var input=Open(path)) {
                input.BaseStream.Position=HeaderSize;
                while(input.BaseStream.Position<end) { input.ReadInt64(); yield return Read(input); }
            }
        }
        static IEnumerable<Spot> ReadCell(BinaryReader input,long offset) {
            while(offset!=0) {
                input.BaseStream.Position=offset;
                long previous=input.ReadInt64();
                if(previous!=0 && (previous<HeaderSize || previous>=offset)) throw new InvalidDataException("Address cell chain");
                offset=previous;
                yield return Read(input);
            }
        }
        public IEnumerable<Spot> Around(double x,double y,double radius) {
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
            List<long> offsets=null;
            if(x.HasValue && y.HasValue) {
                offsets=new List<long>();
                for(int i=Cell(x.Value-radius);i<=Cell(x.Value+radius);i++)
                    for(int j=Cell(y.Value-radius);j<=Cell(y.Value+radius);j++) {
                        long offset;
                        if(cells.TryGetValue(World.GridKey(i,j),out offset)) offsets.Add(offset);
                    }
            }
            using(var input=Open(path)) {
                foreach(long offset in RandomCellOffsets(offsets,random)) {
                    var cell=ReadCell(input,offset).ToList();
                    for(int j=0;j<cell.Count;j++) {
                        int pick=random.Next(j,cell.Count);
                        var point=cell[pick]; cell[pick]=cell[j];
                        yield return point;
                    }
                }
            }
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
            using var directory=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,
                FileShare.Read|FileShare.Delete,1,FileOptions.RandomAccess));
            foreach(int index in RandomSequence.Indices(cells.Count,random)) {
                directory.BaseStream.Position=end+16L*index+8;
                long offset=directory.ReadInt64();
                if(offset<HeaderSize || offset>=end) throw new InvalidDataException("Address cell offset");
                yield return offset;
            }
        }
        readonly Dictionary<long,Spot[]> recent=new Dictionary<long,Spot[]>(World.GridComparer);
        readonly Queue<long> recentOrder=new Queue<long>();
        internal IEnumerable<Spot> AroundCached(double x,double y,double radius) {
            // Small, repeatedly queried neighbourhoods keep stable Spot references for audio.
            // Large order searches stream directly from disk and do not evict the driving neighbourhood.
            if(radius>1000) return Around(x,y,radius);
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
                            if(recent.Count>=256) recent.Remove(recentOrder.Dequeue());
                            recent.Add(key,group); recentOrder.Enqueue(key);
                        }
                        result.AddRange(group);
                    }
                } finally { if(input!=null) input.Dispose(); }
                return result;
            }
        }
        public void Dispose() {
            if(writer!=null) { writer.Dispose(); writer=null; }
            if(temporary!=null && File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
