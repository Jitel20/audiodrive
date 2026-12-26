using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;

namespace AudioDrive {
    // This cache has a closed schema derived from World. No type names are loaded from disk.
    // References are read and written in breadth-first order, so large cyclic road graphs
    // do not recurse through the connected road network.
    sealed class WorldCache {
        internal const string Suffix=".world-v12.gz";
        const int Magic=0x41445741;
        sealed class Identity : IEqualityComparer<object> {
            public new bool Equals(object a,object b) { return ReferenceEquals(a,b); }
            public int GetHashCode(object value) { return RuntimeHelpers.GetHashCode(value); }
        }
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
                        .Where(field=>field.FieldType!=typeof(RoadTagStore) && field.FieldType!=typeof(AddressStore) && field.FieldType!=typeof(PlaceSearchIndex) && field.FieldType!=typeof(TextSearchIndex) && !(field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition()==typeof(SpatialCellStore<>))).OrderBy(field=>field.Name,StringComparer.Ordinal));
                shape.Fields=fields.ToArray();
                if(!type.IsValueType) { CompileFields(shape); shape.Create=Constructor(type); }
                foreach(var field in shape.Fields) add(field.FieldType);
            };
            add(typeof(World)); add(typeof(Spot)); add(typeof(Spot[]));
            return types.Values.OrderBy(shape=>shape.Type.FullName,StringComparer.Ordinal).ToArray();
        }
        static Func<object> Constructor(Type type) {
            var ctor=type.GetConstructor(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,Type.EmptyTypes,null);
            return ctor==null ? (Func<object>)(()=>FormatterServices.GetUninitializedObject(type)) :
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
                } else {
                    writes.Add(Expression.Call(codec,"Write",Type.EmptyTypes,Expression.Constant(type,typeof(Type)),Expression.Convert(member,typeof(object))));
                    read=Expression.Convert(Expression.Call(codec,"Read",Type.EmptyTypes,Expression.Constant(type,typeof(Type))),type);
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
        readonly Queue<object> pending=new Queue<object>();
        readonly List<object> objects=new List<object>();
        readonly Dictionary<string,int> stringIds=new Dictionary<string,int>(StringComparer.Ordinal);
        readonly List<string> strings=new List<string>();
        readonly List<Action> deferred=new List<Action>();
        WorldCache(BinaryWriter writer) { this.writer=writer; written=new Dictionary<object,int>(new Identity()); }
        WorldCache(BinaryReader reader) { this.reader=reader; }

        internal static void Save(string path,World world) {
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,1048576))
                using(var compressed=new GZipStream(stream,CompressionLevel.Fastest))
                using(var writer=new BinaryWriter(new BufferedStream(compressed,1048576))) {
                    writer.Write(Magic);
                    var codec=new WorldCache(writer);
                    codec.Write(typeof(World),world);
                    while(codec.pending.Count!=0) codec.WriteBody(codec.pending.Dequeue());
                    writer.Write(Magic);
                }
                if(File.Exists(path)) File.Replace(temporary,path,null); else File.Move(temporary,path);
            } finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        internal static World Load(string path) {
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1048576))
            using(var compressed=new GZipStream(stream,CompressionMode.Decompress))
            using(var reader=new BinaryReader(new BufferedStream(compressed,1048576))) {
                if(reader.ReadInt32()!=Magic) throw new InvalidDataException("Map cache version");
                var codec=new WorldCache(reader);
                var world=(World)codec.Read(typeof(World));
                for(int i=0;i<codec.objects.Count;i++) codec.ReadBody(codec.objects[i]);
                if(reader.ReadInt32()!=Magic || reader.BaseStream.ReadByte()!=-1)
                    throw new InvalidDataException("Map cache truncated");
                foreach(var finish in codec.deferred) finish();
                return world;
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
            if(value==null) { writer.Write(0); return; }
            int id;
            if(written.TryGetValue(value,out id)) { writer.Write(id); return; }
            id=written.Count+1;
            written.Add(value,id); pending.Enqueue(value);
            writer.Write(-id);
            int shapeId; if(!ids.TryGetValue(value.GetType(),out shapeId)) throw new InvalidDataException("Unsupported cached object: "+value.GetType());
            writer.Write(shapeId);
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
            int id=reader.ReadInt32();
            if(id==0) return null;
            if(id>0) {
                if(id>objects.Count) throw new InvalidDataException("Map cache reference");
                return objects[id-1];
            }
            int shapeId=reader.ReadInt32();
            if(id!=-(objects.Count+1) || shapeId<0 || shapeId>=shapes.Length || (type!=shapes[shapeId].Type && !type.IsAssignableFrom(shapes[shapeId].Type)))
                throw new InvalidDataException("Map cache object");
            var shape=shapes[shapeId];
            object result;
            if(shape.Type.IsArray) {
                int length=Count();
                if(length>16000000) throw new InvalidDataException("Map cache array too large");
                result=Array.CreateInstance(shape.Arguments[0],length);
            }
            else if(shape.CreateCollection!=null) result=shape.CreateCollection(Count());
            else result=shape.Create();
            objects.Add(result);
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
            var shape=shapes[ids[value.GetType()]];
            if(shape.Fields!=null) {
                if(shape.WriteFields!=null) shape.WriteFields(this,value);
                else foreach(var field in shape.Fields) Write(field.FieldType,field.GetValue(value));
            } else if(value is Array) {
                foreach(var item in (Array)value) Write(shape.Arguments[0],item);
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
            var shape=shapes[ids[value.GetType()]];
            if(shape.Fields!=null) {
                if(shape.ReadFields!=null) shape.ReadFields(this,value);
                else foreach(var field in shape.Fields) field.SetValue(value,Read(field.FieldType));
            } else if(value is Array) {
                var array=(Array)value;
                for(int i=0;i<array.Length;i++) array.SetValue(Read(shape.Arguments[0]),i);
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
                    deferred.Add(()=>shape.Add.Invoke(value,new[]{item}));
                }
            }
        }
    }
}
