using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed class PreparedMapException : Exception {
        public PreparedMapException(Exception cause) : base(cause.Message,cause) {}
    }
    sealed partial class MapImport {
        internal const string PreparedMapSuffix=".map-v12.gz";
        BinaryWriter prepared,regionWriter;
        string regionFolder;
        enum Record : byte { End, File, Node, Way, Relation, Restriction }
        static readonly Dictionary<string,string> NoPreparedTags=new Dictionary<string,string>();

        void Import(string[] files,Dictionary<string,string> sides,Action<string> progress,string path) {
            if(path==null) { ReadSources(files,sides,progress); return; }
            regionFolder=Path.GetDirectoryName(path);
            // The managed cache already holds all three source passes, even for
            // a single region. Keep reading existing standalone recovery archives.
            if(files.Length>1 || (AddressStore.IsManaged(path) && !File.Exists(path))) {
                try { ReadSources(files,sides,progress); }
                catch(MapFileException error) {
                    if(!(error.InnerException is IOException)) throw;
                    throw new PreparedMapException(error);
                }
                return;
            }
            string available=File.Exists(path) ? path : null;
            if(available!=null) {
                progress("Читаю подготовленные данные карт…");
                try { ReadPrepared(available,files,sides,progress); return; }
                catch(InvalidDataException error) { TryDeleteIndex(available); throw new PreparedMapException(error); }
                catch(ArgumentException error) { TryDeleteIndex(available); throw new PreparedMapException(error); }
                catch(IOException error) { TryDeleteIndex(available); throw new PreparedMapException(error); }
                catch(UnauthorizedAccessException error) { throw new PreparedMapException(error); }
            }
            string temporary=GameData.CacheTemporary(path);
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
        static Dictionary<string,string> ReadTags(BinaryReader reader,Dictionary<string,string> buffer=null) {
            int count=ReadCount(reader,65536);
            if(count==0) return NoPreparedTags;
            var result=buffer!=null && count<=64 ? buffer : new Dictionary<string,string>(count);
            result.Clear();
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
        // A layer contains directed way definitions in OSM node space. Shared
        // nodes, clipping seams and turn relations are resolved for the active set.
        string[] layers;
        BinaryWriter layerOutput,seamOutput;
        static string SeamPath(string layer) {
            return Path.Combine(Path.GetDirectoryName(layer),Path.GetFileName(layer).Replace("ways-v3-","seams-v3-"));
        }
        // Barrier geometry needs all vertices. For connections across clipped
        // extracts only the synthetic vertices of the same OSM way can match.
        void StoreSeam(Way way) {
            bool clipped=way.HasClippedNodes && way.Id>0;
            if(!way.Barrier && !clipped) return;
            seamOutput.Write((byte)((way.Barrier ? 1 : 0) | (way.BarrierKerb ? 2 : 0) | (clipped ? 4 : 0)));
            seamOutput.Write(way.Id);
            seamOutput.Write(way.Layer);
            int count=way.Nodes.Length;
            if(!way.Barrier) {
                count=0;
                foreach(long id in way.Nodes) if(id<0) count++;
            }
            seamOutput.Write(count);
            long last=0;
            foreach(long id in way.Nodes) if(way.Barrier || id<0) {
                Delta(seamOutput,id,last); last=id;
            }
        }
        static IEnumerable<Way> ReadSeams(string path,int region) {
            bool invalid=false;
            try {
                using(var file=File.OpenRead(path))
                using(var gz=new GZipStream(file,CompressionMode.Decompress))
                using(var input=new BinaryReader(new BufferedStream(gz,65536))) {
                    bool first=true,scoped=false;
                    int original=0;
                    while(true) {
                        Way way;
                        try {
                            if(first) {
                                if(input.ReadInt32()!=0x41534D31) throw new InvalidDataException("Seam version");
                                scoped=input.ReadBoolean(); original=input.ReadInt32(); first=false;
                                if(original<0) throw new InvalidDataException("Seam region");
                            }
                            int flags=input.ReadByte();
                            if(flags==0) {
                                if(input.BaseStream.ReadByte()!=-1) throw new InvalidDataException("Seam extent");
                                break;
                            }
                            if(flags>7 || (flags&5)==0) throw new InvalidDataException("Seam flags");
                            way=new Way {Id=input.ReadInt64(),Layer=input.ReadInt32(),File=region,
                                Barrier=(flags&1)!=0,BarrierKerb=(flags&2)!=0,HasClippedNodes=(flags&4)!=0,
                                Nodes=new long[ReadCount(input,10000000)]};
                            long last=0;
                            for(int j=0;j<way.Nodes.Length;j++) {
                                last=Delta(input,last);
                                way.Nodes[j]=scoped ? Rebase(last,original,region) : last;
                            }
                        } catch(Exception error) {
                            if(!(error is IOException || error is InvalidDataException || error is OverflowException)) throw;
                            invalid=true;
                            throw new PreparedMapException(error);
                        }
                        yield return way;
                    }
                }
            } finally { if(invalid) TryDeleteIndex(path); }
        }
        readonly List<Way> layerBatch=new List<Way>(512);
        int layerNodes;
        void StoreLayerWay(Way way) {
            StoreSeam(way);
            layerBatch.Add(way);
            layerNodes+=way.Nodes.Length;
            if(layerBatch.Count>=512 || layerNodes>=32768) FlushLayer();
        }
        void FlushLayer() {
            if(layerBatch.Count==0) return;
            WorldCache.WriteWays(layerOutput,layerBatch);
            layerBatch.Clear(); layerNodes=0;
        }
        // Classification belongs to the source, not to the selection. Relations and
        // identifiers are still resolved for the current set on every replay.
        enum WayUse : byte { Full, Ignore, Geometry, Road }
        WayUse classified;
        byte[] wayUses;
        int useIndex;
        MemoryStream recordingUses;
        static byte[] UseDigest(string layer,ReadOnlySpan<byte> uses) {
            using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(layer)));
            hash.AppendData(uses);
            return hash.GetHashAndReset();
        }
        void WithWayUses(string layer,bool reuse,Action read) {
            string file=Path.Combine(regionFolder,Path.GetFileName(layer).Replace("ways-v3-","use-v1-").Replace(".gz",""));
            const int limit=128*1024*1024;
            if(reuse && File.Exists(file)) try {
                using var input=File.OpenRead(file);
                if(input.Length>=32 && input.Length<=limit+32) {
                    var bytes=new byte[(int)input.Length];
                    input.ReadExactly(bytes);
                    if(UseDigest(layer,bytes.AsSpan(32)).AsSpan().SequenceEqual(bytes.AsSpan(0,32)))
                        wayUses=bytes;
                }
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
            useIndex=32;
            try {
                if(wayUses==null) recordingUses=new MemoryStream();
                read();
                if(wayUses!=null) {
                    if(useIndex!=wayUses.Length) {
                        TryDeleteIndex(file);
                        throw new PreparedMapException(new InvalidDataException("Regional way count"));
                    }
                    return;
                }
                if(recordingUses==null) return;
                string pending=GameData.CacheTemporary(file);
                try {
                    using(var output=File.Create(pending)) {
                        output.Write(UseDigest(layer,recordingUses.GetBuffer().AsSpan(0,(int)recordingUses.Length)));
                        recordingUses.WriteTo(output);
                    }
                    File.Move(pending,file,true);
                } catch(IOException) {} catch(UnauthorizedAccessException) {}
                finally { TryDeleteIndex(pending); }
            } finally { wayUses=null; recordingUses?.Dispose(); recordingUses=null; }
        }
        static bool ParallelCompression(string file) =>
            Environment.ProcessorCount>=4 && File.Exists(file) && new FileInfo(file).Length>=1048576 &&
            MapMemory.AvailableMiB()>=1024;

        // Only the compressor touches the destination. Waiting for it before
        // returning also prevents publishing a partial file after an I/O error.
        internal static void WriteCompressed(Stream target,int bufferSize,bool parallel,Action<BinaryWriter> write) {
            if(!parallel) {
                using var output=new BinaryWriter(new BufferedStream(target,bufferSize));
                write(output);
                return;
            }
            var pipe=new Pipe(new PipeOptions(pauseWriterThreshold:2L*bufferSize,
                resumeWriterThreshold:bufferSize,minimumSegmentSize:bufferSize,useSynchronizationContext:false));
            var consumer=Task.Run(async ()=>{
                Exception failure=null;
                try {
                    while(true) {
                        var result=await pipe.Reader.ReadAsync().ConfigureAwait(false);
                        foreach(var segment in result.Buffer) target.Write(segment.Span);
                        pipe.Reader.AdvanceTo(result.Buffer.End);
                        if(result.IsCompleted) break;
                    }
                    target.Flush();
                } catch(Exception error) {
                    failure=error;
                    throw;
                } finally { pipe.Reader.Complete(failure); }
            });
            try {
                using var output=new BinaryWriter(new BufferedStream(pipe.Writer.AsStream(leaveOpen:true),bufferSize));
                write(output);
            } finally {
                pipe.Writer.Complete();
                consumer.GetAwaiter().GetResult();
            }
        }

        void ImportLayer(string file,int region,bool clipped,Action read,Action<string> progress) {
            // The layer header identifies the node encoding. Keep the same key
            // so existing regional layers remain usable without a rebuild.
            const string waySchema=".world-v30.gz";
            string key=waySchema+Path.GetFileName(RegionPath(file,0))+"\n"+MapNames.CacheKey+"\n"+drivingSide+"\n"+mapNames[region];
            using(var sha=System.Security.Cryptography.SHA256.Create())
                layers[region]=Path.Combine(regionFolder,"ways-v3-"+BitConverter.ToString(
                    sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key))).Replace("-","").Substring(0,32)+".bin.gz");
            string path=layers[region],seams=SeamPath(layers[region]);
            if(File.Exists(path) && File.Exists(seams)) {
                progress("Использую дорожный слой: "+Path.GetFileName(file));
                WithWayUses(path,true,read);
                return;
            }
            string temporary=GameData.CacheTemporary(path),side=GameData.CacheTemporary(seams);
            try {
                using(var sf=new FileStream(side,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536))
                using(var sg=new GZipStream(sf,CompressionLevel.Fastest))
                using(var sw=new BinaryWriter(new BufferedStream(sg,65536)))
                using(var stream=PackedCache.CreateRegion(temporary))
                WriteCompressed(stream,262144,ParallelCompression(file),writer=>{
                    seamOutput=sw;
                    sw.Write(0x41534D31); sw.Write(clipped); sw.Write(region);
                    layerOutput=writer;
                    writer.Write(0x41574C32); writer.Write(clipped); writer.Write(region);
                    WithWayUses(path,false,read); FlushLayer(); writer.Write(0); sw.Write((byte)0);
                });
                if(!File.Exists(path)) File.Move(temporary,path);
                if(!File.Exists(seams)) File.Move(side,seams);
            } catch(MapFileException) { throw; }
              catch(IOException error) { throw new PreparedMapException(error); }
              catch(UnauthorizedAccessException error) { throw new PreparedMapException(error); }
            finally { layerOutput=null; seamOutput=null; TryDeleteIndex(temporary); TryDeleteIndex(side); }
        }
        static long Rebase(long id,int original,int region) {
            if(id>=0 || original==region) return id;
            return checked(id+((long)original-region)*100000000000L);
        }
        readonly record struct LayerBatch(Way[] Ways,int Percent);
        int layerNumber,layerRead=-1;
        IEnumerable<Way> LayerWays(string path,int region) {
            layerNumber=region+1;
            // Decoding works on private batches. Graph mutation and the order of
            // cross-region references stay on the import thread.
            if(Environment.ProcessorCount<2 || new FileInfo(path).Length<1048576) {
                foreach(var batch in LayerBatches(path,region)) {
                    layerRead=batch.Percent;
                    foreach(var way in batch.Ways) yield return way;
                }
                yield break;
            }
            using var queue=new BlockingCollection<LayerBatch>(2);
            using var stop=new CancellationTokenSource();
            var reader=Task.Run(()=>{
                try {
                    foreach(var batch in LayerBatches(path,region)) queue.Add(batch,stop.Token);
                } catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
                finally { queue.CompleteAdding(); }
            });
            try {
                foreach(var batch in queue.GetConsumingEnumerable()) {
                    layerRead=batch.Percent;
                    foreach(var way in batch.Ways) yield return way;
                }
            } finally {
                stop.Cancel();
                reader.GetAwaiter().GetResult();
            }
        }
        IEnumerable<LayerBatch> LayerBatches(string path,int region) {
            bool invalid=false;
            try {
                Stream stream;
                try { stream=PackedCache.OpenRegion(path); }
                catch(IOException error) when(CacheBusyException.Locked(error)) { throw new CacheBusyException(error); }
                catch(Exception error) when(error is InvalidDataException or EndOfStreamException) {
                    invalid=true;
                    throw new PreparedMapException(error);
                }
                using(var input=new BinaryReader(new BufferedStream(stream,262144))) {
                    int original=0;
                    bool clipped=false,first=true,delta=false;
                    while(true) {
                        Way[] batch;
                        try {
                            if(first) {
                                int format=input.ReadInt32();
                                if(format is not (0x41574C31 or 0x41574C32)) throw new InvalidDataException("Road layer version");
                                delta=format==0x41574C32;
                                clipped=input.ReadBoolean(); original=input.ReadInt32(); first=false;
                                if(original<0) throw new InvalidDataException("Road layer source");
                            }
                            int count=input.ReadInt32();
                            if(count==0) {
                                if(input.BaseStream.ReadByte()!=-1) throw new InvalidDataException("Road layer extent");
                                break;
                            }
                            batch=WorldCache.ReadWays(input,count,delta);
                            foreach(var way in batch) {
                                if(way==null || way.File!=original || way.Nodes==null || way.Nodes.Length==0)
                                    throw new InvalidDataException("Road layer record");
                                way.File=region;
                                if(clipped && original!=region) {
                                    way.Id=Rebase(way.Id,original,region);
                                    for(int i=0;i<way.Nodes.Length;i++) way.Nodes[i]=Rebase(way.Nodes[i],original,region);
                                }
                            }
                        } catch(Exception error) {
                            if(error is OutOfMemoryException) throw;
                            invalid=true;
                            throw new PreparedMapException(error);
                        }
                        // Report bytes for this batch, not the producer's position
                        // after read-ahead. Older gzip layers have no logical length.
                        var source=input.BaseStream;
                        int percent=source.CanSeek && source.Length>0 ? (int)(source.Position*100L/source.Length) : -1;
                        yield return new LayerBatch(batch,percent);
                    }
                }
            } finally { if(invalid) TryDeleteIndex(path); }
        }
        readonly Dictionary<string,string> regionKeys=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        string RegionPath(string file,int pass) {
            string key;
            if(!regionKeys.TryGetValue(file,out key)) {
                using(var sha=System.Security.Cryptography.SHA256.Create())
                    key=BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                        AddressStore.SourceVersion(file)))).Replace("-","").Substring(0,32);
                regionKeys.Add(file,key);
            }
            return Path.Combine(regionFolder,"region-v6-"+key+"-"+(pass+1)+".bin.gz");
        }
        // Independent source streams keep original OSM identifiers. Scope is applied only
        // when replaying a region in the current selection, after all region relations are read.
        long lastRegionId;
        CoordinateDelta regionCoordinates;
        // PBF normally uses 100 nanodegree units. Only use the compact form if
        // replay produces exactly the same double, including the sign of zero.
        internal struct CoordinateDelta {
            long x,y;
            static double Degrees(long value) => (value*100)*1e-9;
            static bool Exact(double value,long limit,out long units) {
                units=(long)Math.Round(value*1e7);
                return units>=-limit && units<=limit &&
                    BitConverter.DoubleToInt64Bits(Degrees(units))==BitConverter.DoubleToInt64Bits(value);
            }
            internal void Write(BinaryWriter output,double lat,double lon) {
                if(Exact(lat,900000000,out long a) && Exact(lon,1800000000,out long b)) {
                    output.Write((byte)1);
                    Delta(output,a,x); Delta(output,b,y);
                    x=a; y=b;
                } else {
                    output.Write((byte)0); output.Write(lat); output.Write(lon);
                }
            }
            internal (double,double) Read(BinaryReader reader) {
                byte encoding=reader.ReadByte();
                if(encoding==0) return (reader.ReadDouble(),reader.ReadDouble());
                if(encoding!=1) throw new InvalidDataException("Region coordinate encoding");
                x=Delta(reader,x); y=Delta(reader,y);
                if(x is <-900000000 or >900000000 || y is <-1800000000 or >1800000000)
                    throw new InvalidDataException("Region coordinates");
                return (Degrees(x),Degrees(y));
            }
        }
        internal static void Delta(BinaryWriter output,long value,long previous) {
            long difference=unchecked(value-previous);
            ulong bits=unchecked((ulong)((difference<<1)^(difference>>63)));
            while(bits>=128) { output.Write((byte)((bits&127)|128)); bits>>=7; }
            output.Write((byte)bits);
        }
        internal static long Delta(BinaryReader input,long previous) {
            ulong bits=0;
            for(int shift=0;shift<=63;shift+=7) {
                byte b=input.ReadByte();
                if(shift==63 && b>1) throw new InvalidDataException("Region identifier");
                bits|=(ulong)(b&127)<<shift;
                if(b<128) return unchecked(previous+((long)(bits>>1)^-(long)(bits&1)));
            }
            throw new InvalidDataException("Region identifier");
        }
        void RegionRecord(Record kind,long id,Dictionary<string,string> tags,long[] refs=null,OsmMember[] members=null,double lat=0,double lon=0) {
            if(regionWriter==null) return;
            regionWriter.Write((byte)kind); Delta(regionWriter,id,lastRegionId); lastRegionId=id;
            if(kind==Record.Node) regionCoordinates.Write(regionWriter,lat,lon);
            else if(kind==Record.Way) {
                regionWriter.Write(refs.Length);
                long previous=0;
                foreach(var reference in refs) { Delta(regionWriter,reference,previous); previous=reference; }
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
            var usage=wayUses!=null && useIndex<wayUses.Length ? (WayUse)wayUses[useIndex] : WayUse.Full;
            useIndex++;
            classified=WayUse.Full;
            AddWay(id,refs,tags,usage);
            if(recordingUses!=null) {
                if(recordingUses.Length>=128*1024*1024) { recordingUses.Dispose(); recordingUses=null; }
                else recordingUses.WriteByte((byte)classified);
            }
        }
        void RegionRelation(long id,OsmMember[] members,Dictionary<string,string> tags,bool clipped,bool restriction) {
            RegionRecord(restriction ? Record.Restriction : Record.Relation,id,tags,members:members);
            if(clipped) for(int j=0;j<members.Length;j++) {
                var member=members[j];
                member.Id=Scope(member.Id,fileIndex,member.Type==0 ? 30000000000L : 3000000000L);
                members[j]=member;
            }
            if(linkRecords!=null && (restriction || Get(tags,"type")=="connectivity" ||
                TransitBuilder.Mode(Get(tags,"route"))!="" || TransitBuilder.Mode(Get(tags,"route_master"))!="" ||
                Get(tags,"public_transport") is "stop_area" or "stop_area_group"))
                SaveRelation(id,members,tags,restriction);
            if(restriction) AddRestriction(id,members,tags); else MapRelation(id,members,tags);
        }
        // The typed way layer already owns the full record. Ordinary polygons
        // only need to register their vertices here. New transport and boundary
        // relations can still promote an old way to a full replay.
        bool ReplayLightWay(BinaryReader reader,long id,bool clipped) {
            if(wayUses==null || useIndex>=wayUses.Length || prepared!=null) return false;
            var usage=(WayUse)wayUses[useIndex];
            if(usage!=WayUse.Ignore && usage!=WayUse.Geometry) return false;
            if(clipped) id=Scope(id,fileIndex,3000000000L);
            if(transit.UsesWay(id) || geometry.ContainsKey((fileIndex,id)) || ferryRelations.ContainsKey((fileIndex,id))) return false;
            useIndex++;
            int count=ReadCount(reader,10000000);
            long previous=0;
            for(int i=0;i<count;i++) {
                previous=Delta(reader,previous);
                if(usage==WayUse.Geometry) nodes.AddGeometry(clipped ? Scope(previous,fileIndex,30000000000L) : previous);
            }
            SkipTags(reader);
            return true;
        }
        static void SkipTags(BinaryReader reader) {
            int strings=2*ReadCount(reader,65536);
            Span<byte> scratch=stackalloc byte[512];
            for(int i=0;i<strings;i++) {
                int length=reader.Read7BitEncodedInt();
                if(length<0) throw new InvalidDataException("Regional tag size");
                while(length>0) {
                    int take=Math.Min(length,scratch.Length);
                    reader.BaseStream.ReadExactly(scratch[..take]);
                    length-=take;
                }
            }
        }
        bool ReadRegion(string path,bool clipped,TransportProjection projection=null,Action<long> report=null) {
            if(!File.Exists(path)) return false;
            bool reporting=false;
            try {
                using(var compressed=PackedCache.OpenRegion(path)) {
                    if(Environment.ProcessorCount<2 || new FileInfo(path).Length<1048576) return Replay(compressed);
                    // Inflate ahead of parsing, with backpressure even for very large maps.
                    var pipe=new Pipe(new PipeOptions(pauseWriterThreshold:1048576,resumeWriterThreshold:524288,
                        minimumSegmentSize:65536,useSynchronizationContext:false));
                    var producer=Task.Run(async ()=>{
                        try {
                            while(true) {
                                int n=compressed.ReadAtLeast(pipe.Writer.GetSpan(65536),65536,false);
                                if(n==0) break;
                                pipe.Writer.Advance(n);
                                if((await pipe.Writer.FlushAsync()).IsCompleted) break;
                            }
                        } finally { pipe.Writer.Complete(); }
                    });
                    try { return Replay(pipe.Reader.AsStream(leaveOpen:true)); }
                    finally {
                        pipe.Reader.Complete();
                        producer.GetAwaiter().GetResult();
                    }
                }
                bool Replay(Stream source) {
                    using var reader=new BinaryReader(new BufferedStream(source,262144));
                    var coords=new CoordinateDelta();
                    int version=reader.ReadInt32();
                    if(version is not (0x41524432 or 0x41524433) || reader.ReadBoolean()!=clipped) throw new InvalidDataException("Region cache version");
                    long lastId=0;
                    long processed=0;
                    while(true) {
                        if((processed & 65535)==0) {
                            if(projection!=null) MapPreparation.Current?.Check();
                            if(report!=null && processed>0 && (processed & 1048575)==0) {
                                // A closed progress pipe is not evidence of a corrupt region.
                                reporting=true;
                                report(processed);
                                reporting=false;
                            }
                        }
                        processed++;
                        var kind=(Record)reader.ReadByte();
                        if(kind==Record.End) {
                            if(reader.BaseStream.ReadByte()!=-1) throw new InvalidDataException("Region cache length");
                            return true;
                        }
                        long id=lastId=Delta(reader,lastId);
                        if(kind==Record.Node) {
                            var (lat,lon)=version==0x41524433?coords.Read(reader):(reader.ReadDouble(),reader.ReadDouble());
                            if(projection!=null) ReplayTransportNode(reader,id,clipped,projection,lat,lon);
                            else RegionNode(id,lat,lon,ReadTags(reader),clipped);
                            continue;
                        }
                        if(projection!=null) {
                            ReplayTransport(reader,kind,id,clipped,projection);
                            continue;
                        }
                        if(kind==Record.Way) {
                            if(ReplayLightWay(reader,id,clipped)) continue;
                            var refs=new long[ReadCount(reader,10000000)];
                            for(int i=0;i<refs.Length;i++) refs[i]=Delta(reader,i==0 ? 0 : refs[i-1]);
                            RegionWay(id,refs,ReadTags(reader,wayBuffer),clipped);
                        } else if(kind==Record.Restriction || kind==Record.Relation) {
                            var members=new OsmMember[ReadCount(reader,10000000)];
                            for(int i=0;i<members.Length;i++) members[i]=new OsmMember {Id=reader.ReadInt64(),Type=reader.ReadByte(),Role=reader.ReadString()};
                            RegionRelation(id,members,ReadTags(reader),clipped,kind==Record.Restriction);
                        } else throw new InvalidDataException("Region cache record");
                    }
                }
            } catch(IOException error) when(!reporting && CacheBusyException.Locked(error)) { throw new CacheBusyException(error); }
              catch(Exception error) when(!reporting && error is (FormatException or InvalidDataException or IOException or ArgumentException)) {
                TryDeleteIndex(path);
                throw new PreparedMapException(error);
            }
        }
        void ImportRegion(string file,int pass,bool clipped,Action parse,Action<string> progress) {
            if(regionFolder==null) { parse(); return; }
            string path=RegionPath(file,pass);
            string name=Path.GetFileName(file);
            if(ReadRegion(path,clipped,report:n=>progress(GameLanguage.Text(
                $"Читаю кеш региона {name}. Обработано записей: {n}.",
                $"Reading cached data for {name}. {n} records processed.")))) {
                progress("Использую кеш региона: "+name);
                return;
            }
            string temporary=GameData.CacheTemporary(path);
            try {
                using(var stream=PackedCache.CreateRegion(temporary))
                WriteCompressed(stream,262144,ParallelCompression(file),output=>{
                    lastRegionId=0; regionCoordinates=default; regionWriter=output;
                    output.Write(pass==1?0x41524433:0x41524432); output.Write(clipped);
                    parse();
                    output.Write((byte)Record.End);
                });
                try { File.Move(temporary,path); } catch(IOException) { if(!File.Exists(path)) throw; }
            } finally { regionWriter=null; TryDeleteIndex(temporary); }
        }
        void ReadPrepared(string path,string[] files,Dictionary<string,string> sides,Action<string> progress) {
            bool started=false;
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
                        case Record.Node:
                            if(!started) { nodes.Freeze(progress); started=true; }
                            Node(id,reader.ReadDouble(),reader.ReadDouble(),ReadTags(reader)); break;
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
