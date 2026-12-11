using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace AudioDrive {
    sealed class PreparedMapException : Exception {
        public PreparedMapException(Exception cause) : base(cause.Message,cause) {}
    }
    sealed partial class MapImport {
        internal const string PreparedMapSuffix=".map-v5.gz";
        BinaryWriter prepared;
        enum Record : byte { End, File, Node, Way, Relation, Restriction }
        static readonly Dictionary<string,string> NoPreparedTags=new Dictionary<string,string>();

        void Import(string[] files,Dictionary<string,string> sides,Action<string> progress,string path) {
            if(path==null) { ReadSources(files,sides,progress); return; }
            if(File.Exists(path)) {
                progress("Читаю подготовленные данные карт…");
                try { ReadPrepared(path,files,sides); return; }
                catch(InvalidDataException error) { TryDeleteIndex(path); throw new PreparedMapException(error); }
                catch(ArgumentException error) { TryDeleteIndex(path); throw new PreparedMapException(error); }
                catch(IOException error) { TryDeleteIndex(path); throw new PreparedMapException(error); }
                catch(UnauthorizedAccessException error) { throw new PreparedMapException(error); }
            }
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536))
                using(var compressed=new GZipStream(stream,CompressionLevel.Fastest))
                using(var writer=new BinaryWriter(new BufferedStream(compressed,65536))) {
                    prepared=writer;
                    writer.Write(1);
                    ReadSources(files,sides,progress);
                    writer.Write((byte)Record.End);
                }
                try { File.Move(temporary,path); }
                catch(IOException) { if(!File.Exists(path)) throw; }
            } catch(MapFileException error) {
                if(!(error.InnerException is IOException)) throw;
                throw new PreparedMapException(error);
            } catch(IOException error) { throw new PreparedMapException(error); }
              catch(UnauthorizedAccessException error) { throw new PreparedMapException(error); }
            finally { prepared=null; TryDeleteIndex(temporary); }
        }
        static void TryDeleteIndex(string file) {
            try { File.Delete(file); }
            catch(IOException) {}
            catch(UnauthorizedAccessException) {}
        }

        void RecordHeader(Record kind,long id) { prepared.Write((byte)kind); prepared.Write(id); }
        void RecordTags(Dictionary<string,string> tags) {
            prepared.Write(tags==null ? 0 : tags.Count);
            if(tags!=null) foreach(var tag in tags) { prepared.Write(tag.Key); prepared.Write(tag.Value); }
        }
        void RecordNode(long id,double lat,double lon,Dictionary<string,string> tags) {
            if(prepared==null) return;
            RecordHeader(Record.Node,id);
            prepared.Write(lat); prepared.Write(lon); RecordTags(tags);
        }
        void RecordWay(long id,long[] refs,Dictionary<string,string> tags) {
            if(prepared==null) return;
            RecordHeader(Record.Way,id);
            prepared.Write(refs.Length);
            foreach(long reference in refs) prepared.Write(reference);
            RecordTags(tags);
        }
        void RecordRelation(Record kind,long id,OsmMember[] members,Dictionary<string,string> tags) {
            if(prepared==null) return;
            RecordHeader(kind,id);
            prepared.Write(members.Length);
            foreach(var member in members) {
                prepared.Write(member.Id); prepared.Write((byte)member.Type); prepared.Write(member.Role??"");
            }
            RecordTags(tags);
        }
        static int ReadCount(BinaryReader reader,int limit) {
            int count=reader.ReadInt32();
            if(count<0 || count>limit) throw new InvalidDataException("Некорректный индекс карты.");
            return count;
        }
        static Dictionary<string,string> ReadTags(BinaryReader reader) {
            int count=ReadCount(reader,65536);
            if(count==0) return NoPreparedTags;
            var result=new Dictionary<string,string>(count);
            for(int i=0;i<count;i++) result.Add(reader.ReadString(),reader.ReadString());
            return result;
        }
        void SelectFile(string[] files,int index,Dictionary<string,string> sides) {
            if(index<0 || index>=files.Length) throw new InvalidDataException("Некорректный номер карты в индексе.");
            fileIndex=index;
            if(prepared!=null) { prepared.Write((byte)Record.File); prepared.Write(index); }
            drivingSide=null;
            if(sides!=null) sides.TryGetValue(files[index],out drivingSide);
        }
        void ReadPrepared(string path,string[] files,Dictionary<string,string> sides) {
            using(var stream=File.OpenRead(path))
            using(var compressed=new GZipStream(stream,CompressionMode.Decompress))
            using(var reader=new BinaryReader(new BufferedStream(compressed,65536))) {
                if(reader.ReadInt32()!=1) throw new InvalidDataException("Версия индекса карты не поддерживается.");
                while(true) {
                    var kind=(Record)reader.ReadByte();
                    if(kind==Record.End) {
                        if(reader.BaseStream.ReadByte()!=-1) throw new InvalidDataException("Лишние данные в индексе карты.");
                        return;
                    }
                    if(kind==Record.File) { SelectFile(files,reader.ReadInt32(),sides); continue; }
                    long id=reader.ReadInt64();
                    switch(kind) {
                        case Record.Node: Node(id,reader.ReadDouble(),reader.ReadDouble(),ReadTags(reader)); break;
                        case Record.Way:
                            var refs=new long[ReadCount(reader,10000000)];
                            for(int i=0;i<refs.Length;i++) refs[i]=reader.ReadInt64();
                            AddWay(id,refs,ReadTags(reader));
                            break;
                        case Record.Relation: case Record.Restriction:
                            var members=new OsmMember[ReadCount(reader,10000000)];
                            for(int i=0;i<members.Length;i++)
                                members[i]=new OsmMember {Id=reader.ReadInt64(),Type=reader.ReadByte(),Role=reader.ReadString()};
                            var tags=ReadTags(reader);
                            if(kind==Record.Relation) MapRelation(id,members,tags); else AddRestriction(id,members,tags);
                            break;
                        default: throw new InvalidDataException("Неизвестная запись в индексе карты.");
                    }
                }
            }
        }
    }
}
