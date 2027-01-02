using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace AudioDrive {
    sealed partial class MapImport {
        // Only incomplete route relations need a second pass over the source regions.
        // Save raw matching records in source order. The other IDs are enough to
        // detect dependencies introduced by a different combination of regions.
        const int ProjectionMagic=0x31505441;
        static bool ProjectionIO(Exception error) => error is IOException or UnauthorizedAccessException;
        sealed class TransportProjection : IDisposable {
            readonly string path,temp;
            FileStream file,records;
            BinaryWriter skipped,kept;
            long previous,count,matches,header;
            bool failed;
            static BinaryWriter Compress(Stream output) => new(new BufferedStream(
                new GZipStream(output,CompressionLevel.Fastest,true),131072));
            internal TransportProjection(string path,bool clipped) {
                this.path=path;
                temp=GameData.CacheTemporary(path);
                try {
                    file=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,131072);
                    file.Position=32;
                    using var writer=new BinaryWriter(file,System.Text.Encoding.UTF8,true);
                    writer.Write(ProjectionMagic);
                    writer.Write(Path.GetFileName(path));
                    writer.Write(clipped);
                    header=file.Position;
                    writer.Write(0L);
                    writer.Write(0L);
                    writer.Write(0L);
                    records=OpenWaySpool();
                    kept=Compress(records);
                    skipped=Compress(file);
                } catch(Exception error) when(ProjectionIO(error)) { failed=true; }
            }
            // Optional cache writes must never turn a valid regional read into a
            // corrupt-source error, even if a temporary volume fills up.
            internal void Skip(long id) {
                if(failed) return;
                try { Delta(skipped,id,previous); previous=id; count++; }
                catch(Exception error) when(ProjectionIO(error)) { failed=true; }
            }
            internal void Keep(long id,Dictionary<string,string> tags,long[] refs,double lat,double lon) {
                if(failed) return;
                try {
                    matches++;
                    kept.Write(id);
                    if(refs==null) { kept.Write(lat); kept.Write(lon); }
                    else {
                        kept.Write(refs.Length);
                        long last=0;
                        foreach(long node in refs) { Delta(kept,node,last); last=node; }
                    }
                    WriteTags(kept,tags);
                } catch(Exception error) when(ProjectionIO(error)) { failed=true; }
            }
            internal void Commit() {
                if(failed) return;
                try {
                    skipped.Dispose();
                    kept.Dispose();
                    long boundary=file.Position;
                    using(var writer=new BinaryWriter(file,System.Text.Encoding.UTF8,true)) {
                        writer.Write(ProjectionMagic);
                        records.Position=0;
                        records.CopyTo(file);
                        file.Position=header;
                        writer.Write(count);
                        writer.Write(matches);
                        writer.Write(boundary);
                    }
                    file.Position=32;
                    byte[] digest=SHA256.HashData(file);
                    file.Position=0;
                    file.Write(digest);
                    file.Dispose();
                    File.Move(temp,path,true);
                } catch(Exception error) when(ProjectionIO(error)) { failed=true; }
            }
            public void Dispose() {
                foreach(IDisposable item in new IDisposable[]{skipped,kept,records,file})
                    try { item?.Dispose(); } catch(Exception error) when(ProjectionIO(error)) {}
                if(file!=null) TryDeleteIndex(temp);
            }
        }

        static BinaryReader ProjectionReader(Stream source) => new(new BufferedStream(
            new GZipStream(source,CompressionMode.Decompress,true),131072));
        bool ReadProjection(string path,bool ways,bool clipped) {
            if(!File.Exists(path)) return false;
            bool applying=false;
            try {
                using var file=File.OpenRead(path);
                using var input=new BinaryReader(file);
                Span<byte> expected=stackalloc byte[32];
                file.ReadExactly(expected);
                if(!SHA256.HashData(file).AsSpan().SequenceEqual(expected)) return false;
                file.Position=32;
                if(input.ReadInt32()!=ProjectionMagic || input.ReadString()!=Path.GetFileName(path) ||
                   input.ReadBoolean()!=clipped) return false;
                long count=input.ReadInt64(),matches=input.ReadInt64(),boundary=input.ReadInt64();
                if(count<0 || matches<0 || boundary<file.Position || boundary>file.Length-sizeof(int)) return false;
                // Check the whole dependency set before changing the builder. All
                // way passes must finish before the first node lookup freezes it.
                using(var ids=ProjectionReader(file)) {
                    long raw=0;
                    for(long i=0;i<count;i++) {
                        if((i&65535)==0) MapPreparation.Current?.Check();
                        raw=Delta(ids,raw);
                        long id=clipped ? Scope(raw,fileIndex,ways ? 3000000000L : 30000000000L) : raw;
                        if(ways ? transit.UsesWay(id) : transit.UsesNode(id)) return false;
                    }
                    if(ids.BaseStream.ReadByte()!=-1) return false;
                }
                file.Position=boundary;
                if(input.ReadInt32()!=ProjectionMagic) return false;
                using var records=ProjectionReader(file);
                var kind=ways ? Record.Way : Record.Node;
                for(long i=0;i<matches;i++) {
                    if((i&65535)==0) MapPreparation.Current?.Check();
                    applying=true;
                    ReplayTransport(records,kind,records.ReadInt64(),clipped);
                }
                if(records.BaseStream.ReadByte()!=-1) throw new InvalidDataException("Transport record length");
                return true;
            } catch(Exception error) when(ProjectionIO(error) || error is InvalidDataException or FormatException or ArgumentException) {
                if(!applying) return false;
                TryDeleteIndex(path);
                throw new PreparedMapException(error);
            }
        }
        void ReadTransportRegion(string file,int pass,bool clipped) {
            string source=RegionPath(file,pass);
            string path=Path.Combine(regionFolder,"transport-v1-"+regionKeys[file]+"-"+(pass+1)+".bin");
            if(ReadProjection(path,pass==0,clipped)) return;
            using var projection=new TransportProjection(path,clipped);
            if(!ReadRegion(source,clipped,projection)) throw new PreparedMapException(new FileNotFoundException());
            projection.Commit();
        }
    }
}
