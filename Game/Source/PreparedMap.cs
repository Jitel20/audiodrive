using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace AudioDrive {
    sealed class PreparedMapException : Exception {
        public PreparedMapException(Exception cause) : base(cause.Message,cause) {}
    }
    sealed partial class MapImport {
        internal const string PreparedMapSuffix=".map-v11.gz";
        BinaryWriter prepared,regionWriter;
        string regionFolder;
        enum Record : byte { End, File, Node, Way, Relation, Restriction }
        static readonly Dictionary<string,string> NoPreparedTags=new Dictionary<string,string>();

        void Import(string[] files,Dictionary<string,string> sides,Action<string> progress,string path) {
            if(path==null) { ReadSources(files,sides,progress); return; }
            regionFolder=Path.GetDirectoryName(path);
            string previous=Path.Combine(Path.GetDirectoryName(path),Path.GetFileName(path).Replace("addresses-v4-","addresses-v3-"));
            string available=File.Exists(path) ? path : File.Exists(previous) ? previous : null;
            if(available!=null) {
                progress("Читаю подготовленные данные карт…");
                try { ReadPrepared(available,files,sides); return; }
                catch(InvalidDataException error) { TryDeleteIndex(available); throw new PreparedMapException(error); }
                catch(ArgumentException error) { TryDeleteIndex(available); throw new PreparedMapException(error); }
                catch(IOException error) { TryDeleteIndex(available); throw new PreparedMapException(error); }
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
        void RecordTags(Dictionary<string,string> tags) { WriteTags(prepared,tags); }
        static void WriteTags(BinaryWriter output,Dictionary<string,string> tags) {
            output.Write(tags==null ? 0 : tags.Count);
            if(tags!=null) foreach(var tag in tags) { output.Write(tag.Key); output.Write(tag.Value); }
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
        string RegionPath(string file,int pass) {
            var info=new FileInfo(file);
            using(var sha=System.Security.Cryptography.SHA256.Create()) {
                string key=BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                    file+"|"+info.Length+"|"+info.LastWriteTimeUtc.Ticks))).Replace("-","");
                return Path.Combine(regionFolder,"region-v4-"+key+"-"+(pass+1)+".bin.gz");
            }
        }
        // Independent source streams keep original OSM identifiers. Scope is applied only
        // when replaying a region in the current selection, after all region relations are read.
        void RegionRecord(Record kind,long id,Dictionary<string,string> tags,long[] refs=null,OsmMember[] members=null,double lat=0,double lon=0) {
            if(regionWriter==null) return;
            regionWriter.Write((byte)kind); regionWriter.Write(id);
            if(kind==Record.Node) { regionWriter.Write(lat); regionWriter.Write(lon); }
            else if(kind==Record.Way) {
                regionWriter.Write(refs.Length);
                foreach(var reference in refs) regionWriter.Write(reference);
            } else {
                regionWriter.Write(members.Length);
                foreach(var member in members) { regionWriter.Write(member.Id); regionWriter.Write((byte)member.Type); regionWriter.Write(member.Role??""); }
            }
            WriteTags(regionWriter,tags);
        }
        void RegionNode(long id,double lat,double lon,Dictionary<string,string> tags,bool clipped) {
            RegionRecord(Record.Node,id,tags,lat:lat,lon:lon);
            Node(clipped ? Scope(id,fileIndex,30000000000L) : id,lat,lon,tags);
        }
        void RegionWay(long id,long[] refs,Dictionary<string,string> tags,bool clipped) {
            RegionRecord(Record.Way,id,tags,refs:refs);
            if(clipped) {
                id=Scope(id,fileIndex,3000000000L);
                for(int j=0;j<refs.Length;j++) refs[j]=Scope(refs[j],fileIndex,30000000000L);
            }
            AddWay(id,refs,tags);
        }
        void RegionRelation(long id,OsmMember[] members,Dictionary<string,string> tags,bool clipped,bool restriction) {
            RegionRecord(restriction ? Record.Restriction : Record.Relation,id,tags,members:members);
            if(clipped) for(int j=0;j<members.Length;j++) {
                var member=members[j];
                member.Id=Scope(member.Id,fileIndex,member.Type==0 ? 30000000000L : 3000000000L);
                members[j]=member;
            }
            if(restriction) AddRestriction(id,members,tags); else MapRelation(id,members,tags);
        }
        bool ReadRegion(string path,bool clipped) {
            if(!File.Exists(path)) return false;
            try {
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1048576))
                using(var compressed=new GZipStream(stream,CompressionMode.Decompress))
                using(var reader=new BinaryReader(new BufferedStream(compressed,1048576))) {
                    if(reader.ReadInt32()!=0x41524431 || reader.ReadBoolean()!=clipped) throw new InvalidDataException("Region cache version");
                    while(true) {
                        var kind=(Record)reader.ReadByte();
                        if(kind==Record.End) {
                            if(reader.BaseStream.ReadByte()!=-1) throw new InvalidDataException("Region cache length");
                            return true;
                        }
                        long id=reader.ReadInt64();
                        if(kind==Record.Node) RegionNode(id,reader.ReadDouble(),reader.ReadDouble(),ReadTags(reader),clipped);
                        else if(kind==Record.Way) {
                            var refs=new long[ReadCount(reader,10000000)];
                            for(int i=0;i<refs.Length;i++) refs[i]=reader.ReadInt64();
                            RegionWay(id,refs,ReadTags(reader),clipped);
                        } else if(kind==Record.Restriction || kind==Record.Relation) {
                            var members=new OsmMember[ReadCount(reader,10000000)];
                            for(int i=0;i<members.Length;i++) members[i]=new OsmMember {Id=reader.ReadInt64(),Type=reader.ReadByte(),Role=reader.ReadString()};
                            RegionRelation(id,members,ReadTags(reader),clipped,kind==Record.Restriction);
                        } else throw new InvalidDataException("Region cache record");
                    }
                }
            } catch(InvalidDataException error) { TryDeleteIndex(path); throw new PreparedMapException(error); }
              catch(IOException error) { TryDeleteIndex(path); throw new PreparedMapException(error); }
              catch(ArgumentException error) { TryDeleteIndex(path); throw new PreparedMapException(error); }
        }
        void ImportRegion(string file,int pass,bool clipped,Action parse,Action<string> progress) {
            if(regionFolder==null) { parse(); return; }
            string path=RegionPath(file,pass);
            if(ReadRegion(path,clipped)) { progress("Использую кеш региона: "+Path.GetFileName(file)); return; }
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,1048576))
                using(var compressed=new GZipStream(stream,CompressionLevel.Fastest))
                using(var output=new BinaryWriter(new BufferedStream(compressed,1048576))) {
                    regionWriter=output; output.Write(0x41524431); output.Write(clipped);
                    parse();
                    output.Write((byte)Record.End);
                }
                try { File.Move(temporary,path); } catch(IOException) { if(!File.Exists(path)) throw; }
            } finally { regionWriter=null; TryDeleteIndex(temporary); }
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
