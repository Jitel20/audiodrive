using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;

namespace AudioDrive {
    // This cache has a closed schema derived from World. No type names are loaded from disk.
    // References are read and written in breadth-first order, so large cyclic road graphs
    // do not recurse through the connected road network.
    sealed class WorldCache {
        internal const string Suffix=".world-v35.gz";
        const int Magic=0x4144574D;
        sealed class Shape {
            public Type Type;
            public FieldInfo[] Fields;
            public Type[] Arguments;
            public MethodInfo Add;
            public Action<WorldCache,object> WriteFields,ReadFields;
            public Func<object> Create;
            public Func<int,object> CreateCollection;
        }
        static readonly Shape[] shapes=Schema();
        static readonly Dictionary<Type,int> ids=shapes.Select((shape,i)=>new {shape.Type,Index=i})
            .ToDictionary(item=>item.Type,item=>item.Index);
        static Shape[] Schema() {
            var types=new Dictionary<Type,Shape>();
            Action<Type> add=null;
            add=type=>{
                var nullable=Nullable.GetUnderlyingType(type);
                if(nullable!=null) { add(nullable); return; }
                if(type.IsPrimitive || type.IsEnum || type==typeof(string) || types.ContainsKey(type)) return;
                var shape=new Shape {Type=type};
                types.Add(type,shape);
                if(type.IsArray) { shape.Arguments=new[]{type.GetElementType()}; add(shape.Arguments[0]); return; }
                if(type.IsGenericType) {
                    var generic=type.GetGenericTypeDefinition();
                    if(generic==typeof(List<>) || generic==typeof(Dictionary<,>) || generic==typeof(HashSet<>)) {
                        shape.Arguments=type.GetGenericArguments();
                        foreach(var argument in shape.Arguments) add(argument);
                        if(generic==typeof(HashSet<>)) { shape.Add=type.GetMethod("Add"); shape.Create=Constructor(type); }
                        else shape.CreateCollection=CollectionConstructor(type,shape.Arguments[0]==typeof(long) && generic==typeof(Dictionary<,>));
                        return;
                    }
                    if(generic!=typeof(Tuple<,>)) throw new InvalidOperationException("Unsupported map cache collection "+type.Name);
                } else if(type.Assembly!=typeof(World).Assembly) throw new InvalidOperationException("Unsupported map cache type "+type.Name);
                var fields=new List<FieldInfo>();
                for(var current=type;current!=null && current!=typeof(object);current=current.BaseType)
                    fields.AddRange(current.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly)
                        .Where(field=>!field.IsDefined(typeof(NonSerializedAttribute),false) && field.FieldType!=typeof(RoadTagStore) && field.FieldType!=typeof(AddressStore) && field.FieldType!=typeof(PlaceSearchIndex) && field.FieldType!=typeof(TextSearchIndex) && !(field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition()==typeof(SpatialCellStore<>))).OrderBy(field=>field.Name,StringComparer.Ordinal));
                shape.Fields=fields.ToArray();
                if(!type.IsValueType) { CompileFields(shape); shape.Create=Constructor(type); }
                foreach(var field in shape.Fields) add(field.FieldType);
            };
            add(typeof(World)); add(typeof(Spot)); add(typeof(Spot[])); add(typeof(List<Road>)); add(typeof(MapImport.Way));
            return types.Values.OrderBy(shape=>shape.Type.FullName,StringComparer.Ordinal).ToArray();
        }
        static Func<object> Constructor(Type type) {
            var ctor=type.GetConstructor(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,Type.EmptyTypes,null);
            return ctor==null ? (Func<object>)(()=>RuntimeHelpers.GetUninitializedObject(type)) :
                Expression.Lambda<Func<object>>(Expression.Convert(Expression.New(ctor),typeof(object))).Compile();
        }
        static Func<int,object> CollectionConstructor(Type type,bool grid) {
            var count=Expression.Parameter(typeof(int),"count");
            Expression create=grid ? (Expression)Expression.New(type.GetConstructor(new[]{typeof(int),typeof(IEqualityComparer<long>)}),
                count,Expression.Constant(World.GridComparer,typeof(IEqualityComparer<long>))) :
                Expression.New(type.GetConstructor(new[]{typeof(int)}),count);
            return Expression.Lambda<Func<int,object>>(Expression.Convert(create,typeof(object)),count).Compile();
        }
        // Compile the common field accesses once. Primitive fields bypass boxing and
        // reflection; the closed schema still handles private readonly state.
        static void CompileFields(Shape shape) {
            var codec=Expression.Parameter(typeof(WorldCache),"codec");
            var value=Expression.Parameter(typeof(object),"value");
            var target=Expression.Convert(value,shape.Type);
            var output=Expression.Field(codec,"writer");
            var input=Expression.Field(codec,"reader");
            var writes=new List<Expression>();
            var reads=new List<Expression>();
            foreach(var field in shape.Fields) {
                var member=Expression.Field(target,field);
                var type=field.FieldType;
                var primitive=type.IsEnum ? typeof(int) : type;
                var write=typeof(BinaryWriter).GetMethod("Write",new[]{primitive});
                string method=primitive==typeof(int) ? "ReadInt32" : primitive==typeof(long) ? "ReadInt64" :
                    primitive==typeof(double) ? "ReadDouble" : primitive==typeof(float) ? "ReadSingle" :
                    primitive==typeof(bool) ? "ReadBoolean" : primitive==typeof(byte) ? "ReadByte" : null;
                Expression read;
                if(write!=null && method!=null) {
                    writes.Add(Expression.Call(output,write,Expression.Convert(member,primitive)));
                    read=Expression.Convert(Expression.Call(input,method,Type.EmptyTypes),type);
                } else if(type==typeof(string)) {
                    writes.Add(Expression.Call(codec,"WriteString",Type.EmptyTypes,member));
                    read=Expression.Call(codec,"ReadString",Type.EmptyTypes);
                } else {
                    // Reference fields never need the nullable/primitive dispatch.
                    string writeMethod=type.IsValueType ? "Write" : "WriteReference";
                    string readMethod=type.IsValueType ? "Read" : "ReadReference";
                    writes.Add(Expression.Call(codec,writeMethod,Type.EmptyTypes,Expression.Constant(type,typeof(Type)),Expression.Convert(member,typeof(object))));
                    read=Expression.Convert(Expression.Call(codec,readMethod,Type.EmptyTypes,Expression.Constant(type,typeof(Type))),type);
                }
                reads.Add(field.IsInitOnly ? (Expression)Expression.Call(Expression.Constant(field),"SetValue",Type.EmptyTypes,
                    value,Expression.Convert(read,typeof(object))) : Expression.Assign(member,read));
            }
            writes.Add(Expression.Empty()); reads.Add(Expression.Empty());
            shape.WriteFields=Expression.Lambda<Action<WorldCache,object>>(Expression.Block(writes),codec,value).Compile();
            shape.ReadFields=Expression.Lambda<Action<WorldCache,object>>(Expression.Block(reads),codec,value).Compile();
        }
        readonly BinaryWriter writer;
        readonly BinaryReader reader;
        readonly Dictionary<object,int> written;
        int writtenCount;
        List<Spot> junctions;
        JunctionTable directoryNodes;
        readonly Queue<object> pending;
        readonly ObjectTable objects;
        readonly Dictionary<string,int> stringIds;
        readonly List<string> strings;
        List<Action> deferred;
        WorldCache(BinaryWriter writer) {
            this.writer=writer;
            written=new Dictionary<object,int>(ReferenceEqualityComparer.Instance);
            pending=new();
            stringIds=new(StringComparer.Ordinal);
        }
        WorldCache(BinaryReader reader,ObjectTable table) {
            this.reader=reader;
            objects=table;
            strings=new();
        }
        // IDs are sequential. Growing one contiguous list would copy every
        // reference and briefly retain two map-sized arrays during loading.
        sealed class ObjectTable : IDisposable {
            const int Shift=10, Width=1<<Shift;
            readonly List<object[]> blocks=new();
            internal int Count { get; private set; }
            internal object this[int i] => blocks[i>>Shift][i&(Width-1)];
            internal void Add(object value) {
                int slot=Count&(Width-1);
                if(slot==0) blocks.Add(ArrayPool<object>.Shared.Rent(Width));
                blocks[^1][slot]=value;
                Count++;
            }
            public void Dispose() {
                foreach(var block in blocks) ArrayPool<object>.Shared.Return(block,clearArray:true);
                blocks.Clear();
                Count=0;
            }
        }

        // The root contains the junction directory and map-wide metadata. Road lists
        // are independently compressed. A road may also occur in the adjacent tile
        // through Back, a lane connection or a turn restriction.
        bool page,externalTransit;
        const int TransitMagic=0x31525441;
        // Snapshot-specific references are consumed in the same traversal order
        // as the portable road objects. Delta coding keeps adjacent ids small.
        BinaryWriter referencesOut;
        BinaryReader referencesIn;
        int lastNode,lastRoad;
        void WriteRef(int value,ref int last) {
            MapImport.Delta(referencesOut,value,last);
            last=value;
        }
        int ReadRef(ref int last) {
            long value=MapImport.Delta(referencesIn,last);
            if(value<0 || value>int.MaxValue) throw new InvalidDataException("Tile reference");
            return last=(int)value;
        }
        Pages pages;
        Dictionary<int,object> aliases;
        void FlushObjects() {
            while(pending.TryDequeue(out var value)) WriteBody(value);
            writer.Write(Magic);
        }
        void FinishObjects(bool requireEnd=true) {
            for(int i=0;i<objects.Count;i++) ReadBody(objects[i]);
            if(reader.ReadInt32()!=Magic || (requireEnd && reader.BaseStream.ReadByte()!=-1))
                throw new InvalidDataException("Map cache truncated");
            if(deferred!=null) foreach(var finish in deferred) finish();
        }
        // Only the regional way layer uses variable-length node IDs. The other
        // serializers and legacy layers retain their original array layout.
        bool deltaNodes;
        internal static void WriteWays(BinaryWriter writer,List<MapImport.Way> batch) {
            var codec=new WorldCache(writer) {deltaNodes=true};
            writer.Write(batch.Count);
            foreach(var way in batch) codec.Write(typeof(MapImport.Way),way);
            codec.FlushObjects();
        }
        internal static MapImport.Way[] ReadWays(BinaryReader reader,int count,bool delta) {
            if(count<1 || count>512) throw new InvalidDataException("Regional batch size");
            using var table=new ObjectTable();
            var codec=new WorldCache(reader,table) {deltaNodes=delta};
            var result=new MapImport.Way[count];
            for(int i=0;i<count;i++) result[i]=(MapImport.Way)codec.Read(typeof(MapImport.Way));
            codec.FinishObjects(false);
            return result;
        }
        internal sealed class Pages {
            int Limit=48;
            // Pathfinding may alternate between many dense tiles. Retain its current
            // frontier only for the lifetime of the search, not for the entire trip.
            int SearchLimit=320;
            int searches;
            FileStream searchFile;
            sealed class SearchScope : IDisposable {
                readonly Pages owner;
                internal SearchScope(Pages owner) {
                    this.owner=owner;
                    lock(owner.recent) {
                        if(owner.searches++==0 && owner.Nodes is JunctionTable table) table.Searching(true);
                    }
                }
                public void Dispose() {
                    lock(owner.recent) {
                        if(--owner.searches==0) {
                            if(owner.Nodes is JunctionTable table) table.Searching(false);
                            owner.activeBounds=null;
                            owner.searchFile?.Dispose();
                            owner.searchFile=null;
                        }
                        owner.Trim();
                    }
                }
            }
            internal RegionalMap Region;
            internal IDisposable LocalSearch() => new SearchScope(this);
            internal IDisposable Search() => Region==null ? LocalSearch() : Region.Network.Search();
            internal int RoadCount {
                get {
                    using var file=File.OpenRead(path);
                    file.Position=52;
                    return new BinaryReader(file).ReadInt32();
                }
            }
            void UpdateLimits() {
                ulong free=AvailableMiB();
                Limit=free<512 ? 12 : free<1024 ? 24 : 48;
                SearchLimit=free<512 ? 48 : free<1024 ? 96 : free<2048 ? 160 : 320;
            }
            void Trim() {
                if(!MapMemory.Enabled) return;
                while(recent.Count>(searches==0 ? Limit : SearchLimit)) {
                    resident.Remove(recent.Last.Value.Id);
                    recent.RemoveLast();
                }
            }
            readonly string path;
            internal readonly IReadOnlyList<Spot> Nodes;
            readonly long[] offsets;
            readonly byte[] checks;
            readonly Dictionary<int,WeakReference> roads=new Dictionary<int,WeakReference>();
            sealed class Block {
                internal int Id;
                internal Dictionary<int,List<Road>> Lists=new Dictionary<int,List<Road>>();
            }
            readonly Dictionary<int,LinkedListNode<Block>> resident=new Dictionary<int,LinkedListNode<Block>>();
            readonly LinkedList<Block> recent=new LinkedList<Block>();
            int misses, lastCollection=GC.CollectionCount(0), sweepAt=128;
            void SweepRoads() {
                // Weak references can only expire during GC. Amortize a full
                // scan over the number of entries still alive on a long trip.
                int generation=GC.CollectionCount(0);
                if(generation==lastCollection || misses<sweepAt) return;
                lastCollection=generation;
                foreach(var pair in roads)
                    if(!pair.Value.IsAlive) roads.Remove(pair.Key);
                sweepAt=misses+Math.Clamp(roads.Count/512,128,2048);
            }
            internal int Resident { get { return resident.Count; } }
            internal readonly (double MinX,double MaxX,double MinY,double MaxY) Extent;
            internal Pages(string path,IReadOnlyList<Spot> nodes,long[] offsets,byte[] checks) {
                this.checks=checks;
                this.path=path; Nodes=nodes; this.offsets=offsets;
                MapMemory.Track(recent,()=>{ UpdateLimits(); Trim(); });
                if(nodes is JunctionTable table) {
                    Extent=table.Extent;
                    table.Attach(this);
                    return;
                }
                double x0=double.PositiveInfinity,y0=x0,x1=double.NegativeInfinity,y1=x1;
                for(int i=0;i<nodes.Count;i++) {
                    var point=nodes[i];
                    if(point.Page<1 || point.Page>=offsets.Length) throw new InvalidDataException("Road page index");
                    x0=Math.Min(x0,point.X); x1=Math.Max(x1,point.X);
                    y0=Math.Min(y0,point.Y); y1=Math.Max(y1,point.Y);
                    point.Attach(this,i);
                }
                Extent=(x0,x1,y0,y1);
            }
            WeakReference<RouteBounds> bounds;
            RouteBounds activeBounds;
            internal bool HoldingBounds { get { lock(recent) return activeBounds!=null; } }
            internal RouteBounds Bounds(System.Threading.CancellationToken cancel) =>
                Region==null ? LocalBounds(cancel) : Region.Network.Bounds(cancel);
            internal RouteBounds LocalBounds(System.Threading.CancellationToken cancel) {
                cancel.ThrowIfCancellationRequested();
                lock(recent) {
                    if(activeBounds!=null) return activeBounds;
                    if(bounds==null || !bounds.TryGetTarget(out var result)) {
                        result=ReadBounds(cancel);
                        bounds=new WeakReference<RouteBounds>(result);
                    }
                    if(searches>0) activeBounds=result;
                    return result;
                }
            }
            RouteBounds ReadBounds(System.Threading.CancellationToken cancel) {
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,262144))
                using(var input=new BinaryReader(stream)) {
                    stream.Position=44;
                    return new RouteBounds(path,input,cancel,region:Region);
                }
            }
            internal Road Existing(int id) {
                WeakReference weak;
                return roads.TryGetValue(id,out weak) ? weak.Target as Road : null;
            }
            internal List<Road> At(Spot point) {
                lock(recent) {
                    LinkedListNode<Block> node;
                    if(resident.TryGetValue(point.Page,out node)) recent.Remove(node);
                    else {
                        if((misses&63)==0 && MapMemory.Enabled) UpdateLimits();
                        var data=LoadBlock(point.Page);
                        node=new LinkedListNode<Block>(data);
                        resident.Add(data.Id,node);
                        if(++misses%128==0) SweepRoads();
                    }
                    recent.AddFirst(node);
                    Trim();
                    return node.Value.Lists[point.Ordinal];
                }
            }
            Block LoadBlock(int id) {
                long size=offsets[id]-offsets[id-1];
                if(size<=4 || size>67108864) throw new InvalidDataException("Road block length");
                // At() serializes page misses. A nested search shares one handle until the last scope ends.
                byte[] buffer=System.Buffers.ArrayPool<byte>.Shared.Rent((int)size);
                try { return DecodeBlock(id,buffer,(int)size); }
                finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
            }
            Block DecodeBlock(int id,byte[] bytes,int size) {
                if(searches>0) {
                    searchFile??=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.RandomAccess);
                    searchFile.Position=offsets[id-1];
                    ReadPage(path,searchFile,bytes.AsSpan(0,size));
                } else {
                    using var file=File.OpenRead(path);
                    file.Position=offsets[id-1];
                    ReadPage(path,file,bytes.AsSpan(0,size));
                }
                Span<byte> digest=stackalloc byte[32];
                SHA256.HashData(bytes.AsSpan(0,size),digest);
                if(!digest.SequenceEqual(checks.AsSpan((id-1)*32,32))) throw DamagedPage(path);
                int packed=BitConverter.ToInt32(bytes,0);
                if(packed<=0 || packed>size-4) throw new InvalidDataException("Tile data length");
                var stream=RoadCompression.Open(bytes,4,packed,out var scratch);
                try {
                    using var input=new BinaryReader(stream);
                    using var refs=new BinaryReader(new MemoryStream(bytes,4+packed,size-4-packed,false));
                    using var table=new ObjectTable();
                    var codec=new WorldCache(input,table) {page=true,pages=this,referencesIn=refs};
                    var block=new Block {Id=id};
                    int count=codec.Count();
                    if(count<1 || count>512) throw new InvalidDataException("Road page");
                    for(int i=0;i<count;i++) {
                        int ordinal=codec.ReadRef(ref codec.lastNode);
                        if(ordinal<0 || ordinal>=Nodes.Count || Nodes[ordinal].Page!=id) throw new InvalidDataException("Road node");
                        block.Lists.Add(ordinal,(List<Road>)codec.Read(typeof(List<Road>)));
                    }
                    codec.FinishObjects();
                    if(refs.BaseStream.Position!=refs.BaseStream.Length) throw new InvalidDataException("Unused tile references");
                    // Never replace a road still held by a drive, route, or another tile.
                    for(int i=0;i<table.Count;i++)
                        if(table[i] is Road edge && Existing(edge.CacheId)==null) {
                            Region?.Prepare(edge);
                            roads[edge.CacheId]=new WeakReference(edge);
                        }
                    return block;
                } finally { if(scratch!=null) ArrayPool<byte>.Shared.Return(scratch); }
            }
        }
        static ulong AvailableMiB() => MapMemory.AvailableMiB();
        internal static bool CanBuildLayersInParallel() => AvailableMiB()>=4096;
        internal static int Workers(int processors,ulong available) {
            return Math.Max(1,Math.Min(processors-1,available<1024 ? 1 : available<4096 ? 2 : 4));
        }
        sealed class PreviousTiles : IDisposable {
            readonly Dictionary<string,int> entries=new Dictionary<string,int>(StringComparer.Ordinal);
            BinaryReader source;
            internal int Reused;
            internal PreviousTiles(string path) {
                if(!path.EndsWith(Suffix,StringComparison.OrdinalIgnoreCase)) return;
                try {
                    var previous=new DirectoryInfo(Path.GetDirectoryName(path)).GetFiles("*"+Suffix)
                        .Where(f=>!string.Equals(f.FullName,path,StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(f=>f.LastWriteTimeUtc).FirstOrDefault();
                    if(previous==null) return;
                    source=new BinaryReader(previous.OpenRead());
                    var stream=source.BaseStream;
                    if(source.ReadInt32()!=Magic) return;
                    long directory=source.ReadInt64();
                    if(directory<44 || directory>=stream.Length) return;
                    stream.Position=44;
                    long routing=source.ReadInt64();
                    if(routing<4 || routing>directory-52) return;
                    stream.Position=directory;
                    int count=source.ReadInt32();
                    if(count<2 || count*72L-64>stream.Length-stream.Position ||
                        count>Math.Min(1000000L,(long)AvailableMiB()*512)) return;
                    var positions=new long[count];
                    for(int i=0;i<count;i++) {
                        positions[i]=source.ReadInt64();
                        if(positions[i]>directory || (i==0 ? positions[i]!=52+routing : positions[i]<=positions[i-1])) return;
                    }
                    if(positions[count-1]>directory) return;
                    // Each payload is independently verified before copying.
                    checks=new byte[count-1][];
                    for(int i=0;i<count-1;i++) {
                        string key=Convert.ToBase64String(source.ReadBytes(32));
                        entries[key]=i;
                        checks[i]=source.ReadBytes(32);
                    }
                    offsets=positions;
                } catch(IOException) { entries.Clear(); }
                  catch(UnauthorizedAccessException) { entries.Clear(); }
            }
            byte[][] checks;
            long[] offsets;
            internal byte[] Find(byte[] key) {
                int index;
                if(offsets==null || !entries.TryGetValue(Convert.ToBase64String(key),out index)) return null;
                lock(source) {
                    try {
                        byte[] check=checks[index];
                        source.BaseStream.Position=offsets[index];
                        int length=source.ReadInt32();
                        if(length<=0 || length>67108864 || length>offsets[index+1]-offsets[index]-4) return null;
                        byte[] data=source.ReadBytes(length);
                        if(data.Length!=length || !Digest(key,data).SequenceEqual(check)) return null;
                        Reused++;
                        return data;
                    } catch(IOException) { return null; }
                }
            }
            public void Dispose() { if(source!=null) source.Dispose(); }
        }
        static byte[] Digest(byte[] key,byte[] packed) {
            using(var hash=System.Security.Cryptography.SHA256.Create()) {
                hash.TransformBlock(key,0,key.Length,null,0);
                hash.TransformBlock(packed,0,packed.Length,null,0);
                hash.TransformFinalBlock(packed,0,0);
                return hash.Hash;
            }
        }
        sealed class Tile {
            internal List<int> Cell;
            internal int Start;
            internal byte[] Key,Packed,Refs;
            internal RouteBounds.TransitionData Turns;
        }
        // One private encoder per parallel lane. No page-local object ids,
        // stream cursors or reference deltas may cross a page boundary.
        sealed class TileEncoder {
            readonly MemoryStream raw=new(),refs=new();
            readonly ImportRoadStore.EdgeBuffer edges=new();
            readonly WorldCache codec;
            internal TileEncoder() {
                codec=new WorldCache(new BinaryWriter(raw)) {page=true,referencesOut=new BinaryWriter(refs)};
            }
            internal bool TooLarge => raw.Capacity>1048576 || refs.Capacity>262144 ||
                codec.written.Count>16384 || codec.stringIds.Count>8192 || edges.Pairs.Count>4096;
            internal void Encode(Tile tile,List<Spot> nodes,PreviousTiles prior) {
                raw.SetLength(0);
                refs.SetLength(0);
                codec.lastNode=codec.lastRoad=codec.writtenCount=0;
                codec.written.Clear();
                codec.stringIds.Clear();
                edges.Clear();
                tile.Turns?.Reset();
                int count=Math.Min(512,tile.Cell.Count-tile.Start);
                codec.WriteCount(count);
                for(int i=tile.Start;i<tile.Start+count;i++) {
                    int ordinal=tile.Cell[i];
                    var node=nodes[ordinal];
                    codec.WriteRef(ordinal,ref codec.lastNode);
                    var outgoing=node.Link is {} link ? link.ReadEdges(edges) : node.Roads;
                    tile.Turns?.Add(outgoing);
                    codec.Write(typeof(List<Road>),outgoing);
                }
                codec.FlushObjects();
                tile.Refs=refs.ToArray();
                tile.Key=SHA256.HashData(raw.GetBuffer().AsSpan(0,(int)raw.Length));
                tile.Packed=prior.Find(tile.Key)??RoadCompression.Pack(raw);
            }
        }
        static void FlushTiles(List<Tile> batch,List<Spot> nodes,List<long> offsets,BinaryWriter output,int workers,
            PreviousTiles prior,MemoryStream hashes,MemoryStream checks,TileEncoder[] encoders,Action<RouteBounds.TransitionData> append) {
            if(batch.Count==0) return;
            int lanes=Math.Min(workers,batch.Count);
            void EncodeLane(int lane) {
                bool previous=Realism.Building;
                try {
                    if(append!=null) Realism.Building=true;
                    for(int i=lane;i<batch.Count;i+=lanes) {
                        var encoder=encoders[lane]??=new TileEncoder();
                        encoder.Encode(batch[i],nodes,prior);
                        if(encoder.TooLarge && MapMemory.Enabled) encoders[lane]=null;
                    }
                } finally { Realism.Building=previous; }
            }
            if(lanes==1) EncodeLane(0);
            else {
                try {
                    System.Threading.Tasks.Parallel.For(0,lanes,EncodeLane);
                } catch(AggregateException error) {
                    var causes=error.Flatten().InnerExceptions;
                    if(causes.All(e=>e is IOException || e is InvalidDataException))
                        throw new InvalidDataException("Ошибка записи блока карты.",error);
                    throw;
                }
            }
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> length=stackalloc byte[4];
            foreach(var tile in batch) {
                append?.Invoke(tile.Turns);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length,tile.Packed.Length);
                hash.AppendData(length);
                hash.AppendData(tile.Packed);
                hash.AppendData(tile.Refs);
                checks.Write(hash.GetHashAndReset());
                offsets.Add(output.BaseStream.Position);
                output.Write(tile.Packed.Length); output.Write(tile.Packed); output.Write(tile.Refs);
                hashes.Write(tile.Key,0,32);
                hashes.Write(Digest(tile.Key,tile.Packed),0,32);
                // Transitions for this tile are complete and every worker has finished.
                // Other tiles reference endpoints by ordinal, never via their lists.
                int end=Math.Min(tile.Start+512,tile.Cell.Count);
                for(int i=tile.Start;i<end;i++) nodes[tile.Cell[i]].ReleaseImportedRoads(offsets.Count);
            }
            batch.Clear();
        }
        // Sort once per occupied cell. Keep the original node order inside each
        // cell so routing IDs and reusable tile contents remain deterministic.
        static List<int>[] GroupCells(List<Spot> nodes) {
            var cells=new Dictionary<long,List<int>>(World.GridComparer);
            long previous=0;
            List<int> list=null;
            for(int i=0;i<nodes.Count;i++) {
                var p=nodes[i];
                if(p.Pages!=null) throw new InvalidDataException("Already paged");
                p.Ordinal=i;
                long key=((long)Math.Floor(p.X/2000)<<32) | (uint)(int)Math.Floor(p.Y/2000);
                if(list==null || key!=previous) {
                    if(!cells.TryGetValue(key,out list)) cells.Add(key,list=new List<int>());
                    previous=key;
                }
                list.Add(i);
            }
            var keys=cells.Keys.ToArray();
            Array.Sort(keys);
            var ordered=new List<int>[keys.Length];
            for(int i=0;i<keys.Length;i++) ordered[i]=cells[keys[i]];
            return ordered;
        }
        // The extra stream is optional. Leave room for both the compressed
        // tiles and the final snapshot if the cache shares the temporary drive.
        static FileStream TryStageTiles(int roads) {
            try {
                var volume=new DriveInfo(Path.GetPathRoot(Path.GetTempPath()));
                if(volume.AvailableFreeSpace<192L*roads+64*MapMemory.MiB) return null;
                return MapImport.OpenWaySpool();
            } catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException) {
                return null;
            }
        }
        internal static void Save(string path,World world,Action<string> progress=null,int workerCap=4,Stream links=null,
            ImportRoadStore roadStore=null,bool stageTiles=true) {
            string temporary=GameData.CacheTemporary(path);
            if(world.JoinedJunctions!=null) throw new InvalidOperationException("Save individual regions only");
            var nodes=world.JunctionData;
            int serial=0;
            var cells=GroupCells(nodes);
            // Adjacent roads share routing pages even when OSM node ids are unrelated.
            var assign=new NodeProgress(progress,nodes.Count,
                GameLanguage.Text("Нумерую участки дорог","Assigning road segment IDs"));
            int assigned=0;
            foreach(var cell in cells) foreach(int ordinal in cell) {
                assign.Update(assigned++);
                if(nodes[ordinal].Link is {} link) serial=link.Assign(serial);
                else foreach(var edge in nodes[ordinal].Roads) edge.CacheId=checked(++serial);
            }
            var offsets=new List<long>();
            using var checks=new MemoryStream();
            try {
                using(var prior=new PreviousTiles(path))
                using(var hashes=new MemoryStream())
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1048576))
                using(var output=new BinaryWriter(stream)) {
                    output.Write(Magic); output.Write(0L); output.Write(new byte[32]);
                    if(progress!=null) progress("Рассчитываю разрешённые переходы между дорогами…");
                    int workers=Math.Max(1,Math.Min(workerCap,Workers(Environment.ProcessorCount,AvailableMiB()))),done=0,last=-1;
                    using var staged=roadStore!=null && stageTiles ? TryStageTiles(serial) : null;
                    if(staged==null) {
                        RouteBounds.Write(output,cells.SelectMany(cell=>cell).Select(i=>nodes[i]),serial,workers);
                        WriteTiles(output,null);
                        roadStore?.Dispose();
                    } else {
                        // The routing index must precede the compressed tiles. Stage
                        // only compressed data and release the import store before
                        // copying it, keeping the on-disk layout byte compatible.
                        using var tiles=new BinaryWriter(staged);
                        RouteBounds.Write(output,serial,append=>WriteTiles(tiles,append));
                        roadStore.Dispose();
                        tiles.Flush();
                        for(int i=0;i<offsets.Count;i++) offsets[i]+=stream.Position;
                        staged.Position=0;
                        staged.CopyTo(stream,262144);
                    }
                    void WriteTiles(BinaryWriter tiles,Action<RouteBounds.TransitionData> append) {
                        var batch=new List<Tile>();
                        var encoders=new TileEncoder[4];
                        var transitions=append==null ? null : new RouteBounds.TransitionData[8];
                        foreach(var cell in cells) for(int start=0;start<cell.Count;start+=512) {
                            int count=Math.Min(512,cell.Count-start);
                            var turns=transitions==null ? null : (transitions[batch.Count]??=new());
                            batch.Add(new Tile {Cell=cell,Start=start,Turns=turns});
                            done+=count;
                            if(batch.Count<workers*2 && done<nodes.Count) continue;
                            FlushTiles(batch,nodes,offsets,tiles,workers,prior,hashes,checks,encoders,append);
                            int percent=(int)(100L*done/nodes.Count);
                            if(percent!=last) {
                                if(progress!=null) progress("Запись дорожных блоков. "+percent+" процентов.");
                                workers=Math.Max(1,Math.Min(workerCap,Workers(Environment.ProcessorCount,AvailableMiB())));
                                Array.Clear(encoders,workers,encoders.Length-workers);
                                last=percent;
                            }
                        }
                    }
                    if(progress!=null) progress("Записываю указатель дорожных блоков и проверяю кеш…");
                    offsets.Add(stream.Position);
                    var writeJunctionDirectory=nodes.Count==0 ? null : JunctionTable.Write(output,nodes,cells);
                    long directory=stream.Position;
                    output.Write(offsets.Count);
                    foreach(long offset in offsets) output.Write(offset);
                    hashes.WriteTo(stream);
                    checks.WriteTo(stream);
                    writeJunctionDirectory?.Invoke();
                    if(progress!=null && prior.Reused>0) progress("Повторно использовано дорожных блоков: "+prior.Reused+".");
                    Array.Clear(cells,0,cells.Length);
                    // A separate frame keeps transit and roads atomic and under
                    // the same metadata checksum. Older headers begin with gzip.
                    bool separate=world.Transit is {} transit &&
                        (transit.Lines.Length!=0 || transit.Geometry.Count!=0 || transit.Sections.Count!=0);
                    if(separate) {
                        output.Write(TransitMagic);
                        long field=stream.Position;
                        output.Write(0L);
                        EncodeTransport(stream,world.Transit);
                        long boundary=stream.Position;
                        output.Write(TransitMagic); // separates the two gzip members
                        stream.Position=field;
                        output.Write(boundary);
                        stream.Position=boundary+sizeof(int);
                    }
                    using(var compressed=new GZipStream(stream,CompressionLevel.Fastest,true))
                    using(var header=new BinaryWriter(new BufferedStream(compressed,1048576))) {
                        var codec=new WorldCache(header) {junctions=nodes.Count==0 ? null : nodes,externalTransit=separate};
                        codec.Write(typeof(World),world);
                        codec.FlushObjects();
                        long bytes=links?.Length??world.LinkData?.Length??0;
                        if(bytes>MaxLinkBytes) throw new InvalidDataException("Regional junction data");
                        header.Write((int)bytes);
                        if(links!=null) {
                            links.Position=0;
                            links.CopyTo(header.BaseStream);
                        } else if(world.LinkData!=null) header.Write(world.LinkData);
                    }
                    stream.Position=4;
                    output.Write(directory);
                    var digest=MetadataDigest(stream,directory,serial);
                    stream.Position=12;
                    output.Write(digest);
                }
                if(File.Exists(path)) File.Replace(temporary,path,null); else File.Move(temporary,path);
                File.Delete(path+".invalid");
                new Pages(path,nodes,offsets.ToArray(),checks.GetBuffer());
            } finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        // Directories, per-page digests and the world header are checked up front.
        // The two large payload ranges are checked only when their pages are read.
        static byte[] MetadataDigest(Stream stream,long directory,int roads) {
            long end=44+RouteBounds.HeaderSize(roads);
            if(roads<0 || end>directory) throw new InvalidDataException("Routing header");
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=ArrayPool<byte>.Shared.Rent(262144);
            try {
                Append(0,12);
                Append(44,end);
                Append(directory,stream.Length);
                return hash.GetHashAndReset();
            } finally { ArrayPool<byte>.Shared.Return(buffer); }
            void Append(long start,long finish) {
                stream.Position=start;
                while(start<finish) {
                    int length=(int)Math.Min(buffer.Length,finish-start);
                    stream.ReadExactly(buffer.AsSpan(0,length));
                    hash.AppendData(buffer,0,length);
                    start+=length;
                }
            }
        }
        internal static void ReadPage(string path,Stream file,Span<byte> buffer) {
            try { file.ReadExactly(buffer); }
            catch(EndOfStreamException) { throw DamagedPage(path); }
        }
        internal static InvalidDataException DamagedPage(string path) {
            if(path.EndsWith(Suffix,StringComparison.OrdinalIgnoreCase)) {
                try { using var marker=File.Open(path+".invalid",FileMode.CreateNew,FileAccess.Write); }
                catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
            var error=new InvalidDataException("Повреждён блок карты. При следующем открытии карты игра восстановит кеш.");
            error.Data[typeof(WorldCache)]=true;
            return error;
        }
        internal static TransitIndex ReadTransport(string path) {
            if(!File.Exists(path)) return null;
            try {
                using var file=File.OpenRead(path);
                Span<byte> digest=stackalloc byte[32];
                file.ReadExactly(digest);
                if(!SHA256.HashData(file).AsSpan().SequenceEqual(digest)) return null;
                file.Position=32;
                return DecodeTransport(file);
            } catch(Exception error) when(error is IOException or InvalidDataException or ArgumentException) { return null; }
        }
        static TransitIndex DecodeTransport(Stream file) {
            using var gzip=new GZipStream(file,CompressionMode.Decompress,true);
            using var reader=new BinaryReader(new BufferedStream(gzip,262144));
            using var table=new ObjectTable();
            var codec=new WorldCache(reader,table);
            var index=(TransitIndex)codec.Read(typeof(TransitIndex));
            codec.FinishObjects();
            return index??throw new InvalidDataException("Missing transport data");
        }
        static void EncodeTransport(Stream file,TransitIndex index) {
            using var gzip=new GZipStream(file,CompressionLevel.Fastest,true);
            using var writer=new BinaryWriter(new BufferedStream(gzip,262144));
            var codec=new WorldCache(writer);
            codec.Write(typeof(TransitIndex),index);
            codec.FlushObjects();
        }
        internal static void WriteTransport(string path,TransitIndex index) {
            string temp=GameData.CacheTemporary(path);
            try {
                using(var file=File.Create(temp)) {
                    file.Position=32;
                    EncodeTransport(file,index);
                    file.Position=32;
                    var digest=SHA256.HashData(file);
                    file.Position=0;
                    file.Write(digest);
                }
                File.Move(temp,path,true);
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }
        const int MaxLinkBytes=256*1024*1024;
        internal static World Load(string path,bool skipTransport=false) {
            if(File.Exists(path+".invalid")) throw new InvalidDataException("Повреждён кеш карты.");
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1048576))
            using(var input=new BinaryReader(stream)) {
                if(input.ReadInt32()!=Magic) throw new InvalidDataException("Map cache version");
                long directory=input.ReadInt64();
                if(directory<44 || directory>=stream.Length) throw new InvalidDataException("Road directory");
                var expected=input.ReadBytes(32);
                long routingSize=input.ReadInt64();
                if(!MetadataDigest(stream,directory,input.ReadInt32()).SequenceEqual(expected))
                    throw new InvalidDataException("Road cache checksum");
                if(routingSize<4 || routingSize>directory-52) throw new InvalidDataException("Routing index");
                stream.Position=directory;
                int count=input.ReadInt32();
                if(count<1 || count>10000000 || count*104L-96>stream.Length-stream.Position) throw new InvalidDataException("Page count");
                var offsets=new long[count];
                long previous=0;
                for(int i=0;i<count;i++) {
                    long next=input.ReadInt64();
                    if(next<=previous || next>directory) throw new InvalidDataException("Road offset");
                    offsets[i]=previous=next;
                }
                if(offsets[0]!=52+routingSize) throw new InvalidDataException("Road extent");
                stream.Position+=64L*(count-1);
                var checks=new byte[32*(count-1)];
                stream.ReadExactly(checks);
                // Old snapshots put the directory immediately after the final road tile.
                var tableNodes=previous==directory ? null : new JunctionTable(path,input,previous,directory,count-1);
                TransitIndex transport=null;
                bool separate=input.ReadInt32()==TransitMagic;
                if(separate) {
                    long boundary=input.ReadInt64();
                    if(boundary<=stream.Position || boundary>stream.Length-6) throw new InvalidDataException("Transport frame size");
                    if(!skipTransport) transport=DecodeTransport(stream);
                    stream.Position=boundary;
                    if(input.ReadInt32()!=TransitMagic) throw new InvalidDataException("Transport frame boundary");
                } else stream.Position-=sizeof(int);
                using(var compressed=new GZipStream(stream,CompressionMode.Decompress))
                using(var reader=new BinaryReader(new BufferedStream(compressed,1048576))) {
                    using var table=new ObjectTable();
                    var codec=new WorldCache(reader,table) {directoryNodes=tableNodes};
                    var world=(World)codec.Read(typeof(World));
                    codec.FinishObjects(false);
                    if(separate) world.Transit=transport;
                    int bytes=reader.ReadInt32();
                    if(bytes<0 || bytes>MaxLinkBytes) throw new InvalidDataException("Regional junction data");
                    if(MapPreparation.Current?.SingleRegion==true) {
                        // Cross-region links are unused for a single-map trip.
                        // Still validate the entire compressed stream.
                        Span<byte> skip=stackalloc byte[4096];
                        for(int left=bytes;left>0;left-=skip.Length)
                            reader.BaseStream.ReadExactly(skip[..Math.Min(left,skip.Length)]);
                    } else if(bytes>=4*MapMemory.MiB && MapPreparation.Current is MapPreparation preparation) {
                        world.LinkStream=preparation.SpoolLinks(reader.BaseStream,bytes);
                    } else {
                        MapPreparation.Current?.Check(bytes);
                        world.LinkData=reader.ReadBytes(bytes);
                        if(world.LinkData.Length!=bytes) throw new InvalidDataException("Truncated junction data");
                    }
                    if(reader.BaseStream.ReadByte()!=-1) throw new InvalidDataException("Unexpected junction data");
                    world.JoinedJunctions=tableNodes;
                    new Pages(path,world.Junctions,offsets,checks);
                    return world;
                }
            }
        }
        void WriteString(string value) {
            if(value==null) { writer.Write(0); return; }
            int id;
            if(stringIds.TryGetValue(value,out id)) { writer.Write(id); return; }
            id=stringIds.Count+1; stringIds.Add(value,id);
            writer.Write(-id); writer.Write(value);
        }
        string ReadString() {
            int id=reader.ReadInt32();
            if(id==0) return null;
            if(id>0) {
                if(id>strings.Count) throw new InvalidDataException("Map cache string reference");
                return strings[id-1];
            }
            if(id!=-(strings.Count+1)) throw new InvalidDataException("Map cache string order");
            string value=reader.ReadString(); strings.Add(value); return value;
        }
        void Write(Type type,object value) {
            var nullable=Nullable.GetUnderlyingType(type);
            if(nullable!=null) { writer.Write(value!=null); if(value!=null) Write(nullable,value); return; }
            if(type==typeof(string)) { WriteString((string)value); return; }
            if(type.IsEnum) { writer.Write(Convert.ToInt32(value)); return; }
            if(type==typeof(int)) { writer.Write((int)value); return; }
            if(type==typeof(long)) { writer.Write((long)value); return; }
            if(type==typeof(double)) { writer.Write((double)value); return; }
            if(type==typeof(float)) { writer.Write((float)value); return; }
            if(type==typeof(bool)) { writer.Write((bool)value); return; }
            if(type==typeof(byte)) { writer.Write((byte)value); return; }
            if(type.IsValueType) { WriteBody(value); return; }
            WriteReference(type,value);
        }
        void WriteReference(Type type,object value) {
            if(value==null) { writer.Write(0); return; }
            int id;
            if(!page && (type==typeof(List<Road>) || externalTransit && type==typeof(TransitIndex))) { writer.Write(0); return; }
            if(page && type==typeof(Spot)) { writer.Write(1); WriteRef(((Spot)value).Ordinal,ref lastNode); return; }
            // Only exceptions and nodes referenced elsewhere (start, polygons,
            // long segments, etc.) need full objects at open time.
            if(junctions!=null && ReferenceEquals(value,junctions))
                value=junctions.Where(p=>p.HasJunctionDetails).ToList();
            if(written.TryGetValue(value,out id)) { writer.Write(id); return; }
            id=checked(++writtenCount);
            written.Add(value,id);
            pending.Enqueue(value);
            writer.Write(-id);
            int shapeId; if(!ids.TryGetValue(value.GetType(),out shapeId)) throw new InvalidDataException("Unsupported cached object: "+value.GetType());
            writer.Write(shapeId);
            if(page && value is Road) WriteRef(((Road)value).CacheId,ref lastRoad);
            var array=value as Array;
            if(array!=null) WriteCount(array.Length);
            else if(value is ICollection) WriteCount(((ICollection)value).Count);
        }
        object Read(Type type) {
            var nullable=Nullable.GetUnderlyingType(type);
            if(nullable!=null) return reader.ReadBoolean() ? Read(nullable) : null;
            if(type==typeof(string)) return ReadString();
            if(type.IsEnum) return Enum.ToObject(type,reader.ReadInt32());
            if(type==typeof(int)) return reader.ReadInt32();
            if(type==typeof(long)) return reader.ReadInt64();
            if(type==typeof(double)) return reader.ReadDouble();
            if(type==typeof(float)) return reader.ReadSingle();
            if(type==typeof(bool)) return reader.ReadBoolean();
            if(type==typeof(byte)) return reader.ReadByte();
            if(type.IsValueType) { var value=Activator.CreateInstance(type); ReadBody(value); return value; }
            return ReadReference(type);
        }
        object ReadReference(Type type) {
            int id=reader.ReadInt32();
            if(id==0) return null;
            if(page && type==typeof(Spot)) {
                int ordinal=ReadRef(ref lastNode);
                if(id!=1 || ordinal>=pages.Nodes.Count) throw new InvalidDataException("Road endpoint");
                return pages.Region?.Canonical(ordinal) ?? pages.Nodes[ordinal];
            }
            if(id>0) {
                object canonical;
                if(aliases!=null && aliases.TryGetValue(id,out canonical)) return canonical;
                if(id>objects.Count) throw new InvalidDataException("Map cache reference");
                return objects[id-1];
            }
            if(!page && (objects.Count & 16383)==0) MapPreparation.Current?.Check();
            int shapeId=reader.ReadInt32();
            if(id!=-(objects.Count+1) || shapeId<0 || shapeId>=shapes.Length || (type!=shapes[shapeId].Type && !type.IsAssignableFrom(shapes[shapeId].Type)))
                throw new InvalidDataException("Map cache object");
            var shape=shapes[shapeId];
            object result;
            if(shape.Type.IsArray) {
                int length=Count();
                if(length>16000000) throw new InvalidDataException("Map cache array too large");
                if(!page && length>=65536) MapPreparation.Current?.Check(length*8L);
                result=shape.Type==typeof(long[]) ? new long[length] : Array.CreateInstance(shape.Arguments[0],length);
            }
            else if(shape.CreateCollection!=null) {
                int count=Count();
                if(!page && count>=65536) MapPreparation.Current?.Check(count*8L);
                result=shape.CreateCollection(count);
            }
            else result=shape.Create();
            objects.Add(result);
            if(page && result is Road) {
                var edge=(Road)result;
                edge.CacheId=ReadRef(ref lastRoad);
                if(edge.CacheId<=0) throw new InvalidDataException("Invalid road identifier");
                if(pages.Region!=null) edge.CacheId=checked(edge.CacheId+pages.Region.Offset);
                var existing=pages.Existing(edge.CacheId);
                if(existing!=null) { (aliases??=new()).Add(-id,existing); return existing; }
            }
            return result;
        }
        // Validate the length before allocating, even if gzip corruption is detected only at EOF.
        void WriteCount(int count) { writer.Write(count); writer.Write(~count); }
        int Count() {
            int count=reader.ReadInt32();
            if(reader.ReadInt32()!=~count || count<0 || count>100000000)
                throw new InvalidDataException("Map cache collection length");
            return count;
        }
        void WriteBody(object value) {
            if(junctions!=null && value is Spot point)
                writer.Write((uint)point.Ordinal<(uint)junctions.Count && ReferenceEquals(junctions[point.Ordinal],point)
                    ? point.Ordinal : -1);
            if(deltaNodes && value is long[] nodeIds) {
                long previous=0;
                foreach(long id in nodeIds) {
                    MapImport.Delta(writer,id,previous);
                    previous=id;
                }
                return;
            }
            if(value is long[] ids64 && BitConverter.IsLittleEndian) {
                writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(ids64.AsSpan()));
                return;
            }
            var shape=shapes[ids[value.GetType()]];
            if(shape.Fields!=null) {
                if(shape.WriteFields!=null) shape.WriteFields(this,value);
                else foreach(var field in shape.Fields) Write(field.FieldType,field.GetValue(value));
            } else if(value is Array) {
                foreach(var item in (Array)value) Write(shape.Arguments[0],item);
            } else if(value is Dictionary<string,string> tags) {
                // Same field order and shared string table as the generic
                // dictionary path, without boxing every OSM tag.
                WriteCount(tags.Count);
                foreach(var tag in tags) { WriteString(tag.Key); WriteString(tag.Value); }
            } else if(value is IDictionary) {
                var dictionary=(IDictionary)value;
                WriteCount(dictionary.Count);
                foreach(DictionaryEntry item in dictionary) { Write(shape.Arguments[0],item.Key); Write(shape.Arguments[1],item.Value); }
            } else {
                var list=value as IList;
                int count=list!=null ? list.Count : (int)shape.Type.GetProperty("Count").GetValue(value,null);
                WriteCount(count);
                foreach(var item in (IEnumerable)value) Write(shape.Arguments[0],item);
            }
        }
        void ReadBody(object value) {
            int ordinal=directoryNodes!=null && value is Spot ? reader.ReadInt32() : -1;
            if(deltaNodes && value is long[] nodeIds) {
                long previous=0;
                for(int i=0;i<nodeIds.Length;i++) nodeIds[i]=previous=MapImport.Delta(reader,previous);
                return;
            }
            if(value is long[] ids64 && BitConverter.IsLittleEndian) {
                reader.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(ids64.AsSpan()));
                return;
            }
            var shape=shapes[ids[value.GetType()]];
            if(shape.Fields!=null) {
                if(shape.ReadFields!=null) shape.ReadFields(this,value);
                else foreach(var field in shape.Fields) field.SetValue(value,Read(field.FieldType));
                if(ordinal!=-1) directoryNodes.Pin(ordinal,(Spot)value);
            } else if(value is Array) {
                var array=(Array)value;
                for(int i=0;i<array.Length;i++) array.SetValue(Read(shape.Arguments[0]),i);
            } else if(value is Dictionary<string,string> tags) {
                int count=Count();
                for(int i=0;i<count;i++) tags.Add(ReadString(),ReadString());
            } else if(value is IDictionary) {
                var dictionary=(IDictionary)value;
                int count=Count();
                for(int i=0;i<count;i++) dictionary.Add(Read(shape.Arguments[0]),Read(shape.Arguments[1]));
            } else if(value is IList) {
                var list=(IList)value;
                int count=Count();
                for(int i=0;i<count;i++) list.Add(Read(shape.Arguments[0]));
            } else {
                int count=Count();
                for(int i=0;i<count;i++) {
                    var item=Read(shape.Arguments[0]);
                    (deferred??=new()).Add(()=>shape.Add.Invoke(value,new[]{item}));
                }
            }
        }
    }
}
