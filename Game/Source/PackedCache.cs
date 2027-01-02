using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace AudioDrive {
    // All stored offsets refer to the uncompressed stream. The first 24 bytes
    // can be patched on completion, even after earlier blocks have been emitted.
    internal static class PackedCache {
        const long Magic=unchecked((long)0xD5A0445041434B01), RegionMagic=Magic+1;
        const int Block=16384, Large=1048576, Prefix=24, Header=16+Prefix+32, Entry=12+32;
        internal static Stream Create(string path) => new Writer(path,Block);
        internal static Stream CreateRegion(string path) => new Writer(path,Large);
        internal static Stream Open(string path) => Open(path,false);
        internal static Stream OpenRegion(string path) => Open(path,true);

        internal static Stream OpenSpatial(string path) => Open(path,false,true);
        static Stream Open(string path,bool region,bool spatial=false) {
            var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,region?65536:4096);
            try {
                Span<byte> start=stackalloc byte[8];
                int n=file.ReadAtLeast(start,8,false);
                file.Position=0;
                if(region && n>=2 && start[0]==31 && start[1]==139)
                    return new GZipStream(file,CompressionMode.Decompress);
                if(n<8 || BinaryPrimitives.ReadInt64LittleEndian(start)!=(region?RegionMagic:Magic))
                    return file; // Existing caches and small uncompressed files.
                return new Reader(file,region?Large:Block,spatial);
            } catch { file.Dispose(); throw; }
        }

        abstract class CacheStream : Stream {
            protected long length,position;
            protected bool closed;
            public override long Length => length;
            public override bool CanSeek => !closed;
            public override long Position {
                get => position;
                set {
                    ObjectDisposedException.ThrowIf(closed,this);
                    if(value<0) throw new ArgumentOutOfRangeException(nameof(value));
                    if(CanWrite && value!=length && value>Math.Min(length,Prefix))
                        throw new NotSupportedException();
                    position=value;
                }
            }
            public override long Seek(long offset,SeekOrigin origin) {
                Position=origin switch {
                    SeekOrigin.Begin=>offset, SeekOrigin.Current=>checked(position+offset),
                    SeekOrigin.End=>checked(length+offset), _=>throw new ArgumentOutOfRangeException(nameof(origin))
                };
                return position;
            }
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        sealed class Writer : CacheStream {
            readonly int size;
            readonly FileStream file;
            readonly byte[] header=new byte[Header];
            readonly MemoryStream block, directory=new();
            internal Writer(string path,int size) {
                this.size=size;
                block=new MemoryStream(size);
                file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536);
            }
            public override bool CanRead => false;
            public override bool CanWrite => !closed;
            public override int Read(byte[] data,int offset,int count) => throw new NotSupportedException();
            public override void Flush() => file.Flush();
            public override void WriteByte(byte value) {
                if(position>=Prefix && position==length && block.Length<size && !closed) {
                    block.WriteByte(value);
                    position=++length;
                } else Write(stackalloc byte[]{value});
            }
            public override void Write(byte[] data,int offset,int count) => Write(data.AsSpan(offset,count));
            public override void Write(ReadOnlySpan<byte> data) {
                ObjectDisposedException.ThrowIf(closed,this);
                if(position<Prefix) {
                    int n=Math.Min(Prefix-(int)position,data.Length);
                    data[..n].CopyTo(header.AsSpan(16+(int)position));
                    position+=n;
                    length=Math.Max(length,position);
                    data=data[n..];
                }
                if(data.IsEmpty) return;
                if(position!=length) throw new NotSupportedException();
                while(!data.IsEmpty) {
                    if(block.Length==size) Emit();
                    int n=Math.Min(size-(int)block.Length,data.Length);
                    block.Write(data[..n]);
                    data=data[n..];
                    length+=n;
                    position=length;
                }
            }
            void Emit() {
                if(directory.Length==0) file.Position=Header;
                var packed=RoadCompression.Pack(block);
                Span<byte> entry=stackalloc byte[Entry];
                BinaryPrimitives.WriteInt64LittleEndian(entry,file.Position);
                BinaryPrimitives.WriteInt32LittleEndian(entry[8..],packed.Length);
                SHA256.HashData(packed,entry[12..]);
                directory.Write(entry);
                file.Write(packed);
                block.SetLength(0);
            }
            void Finish() {
                if(length<=Prefix+Block) {
                    file.Write(header,16,(int)Math.Min(length,Prefix));
                    block.WriteTo(file);
                    return;
                }
                Emit();
                directory.WriteTo(file);
                file.Position=0;
                BinaryPrimitives.WriteInt64LittleEndian(header,size==Large?RegionMagic:Magic);
                BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(8),length);
                SHA256.HashData(header.AsSpan(0,Header-32),header.AsSpan(Header-32));
                file.Write(header);
            }
            protected override void Dispose(bool disposing) {
                if(disposing && !closed) {
                    closed=true;
                    try { Finish(); } finally { file.Dispose(); }
                }
                base.Dispose(disposing);
            }
        }

        // Spatial cells reopen a file for each miss, but neighbouring cells
        // frequently share a compressed block. Share up to 2 MiB across maps.
        // Match the verified payload digest and length, never a path or timestamp.
        static class SpatialBlocks {
            static readonly (byte[] key,byte[] data,int length)[] slots=new (byte[],byte[],int)[128];
            internal static bool TryCopy(ReadOnlySpan<byte> key,Span<byte> destination) {
                lock(slots) {
                    ref var slot=ref slots[key[0]%slots.Length];
                    if(slot.length!=destination.Length || !key.SequenceEqual(slot.key)) return false;
                    slot.data.AsSpan(0,slot.length).CopyTo(destination);
                    return true;
                }
            }
            internal static void Save(ReadOnlySpan<byte> key,ReadOnlySpan<byte> data) {
                lock(slots) {
                    ref var slot=ref slots[key[0]%slots.Length];
                    key.CopyTo(slot.key??=new byte[32]);
                    data.CopyTo(slot.data??=new byte[Block]);
                    slot.length=data.Length;
                }
            }
        }

        sealed class Reader : CacheStream {
            readonly FileStream file;
            readonly int size;
            readonly long directory;
            readonly byte[] header=new byte[Header],page=new byte[64*Entry];
            long pageStart=-1;
            // Keep memory independent of map size. Regional nodes are replayed sequentially.
            readonly (long number,byte[] bytes)[] slots;
            readonly bool spatial;
            internal Reader(FileStream file,int size,bool spatial) {
                this.spatial=spatial;
                this.file=file;
                this.size=size;
                slots=new (long,byte[])[size==Large?1:8];
                file.ReadExactly(header);
                Verify(header.AsSpan(0,Header-32),header.AsSpan(Header-32));
                length=BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8));
                if(length<=Prefix+Block) throw new InvalidDataException("Invalid cache length");
                directory=file.Length-((length-Prefix-1)/size+1)*Entry;
                if(directory<=Header) throw new InvalidDataException("Truncated cache directory");
            }
            static void Verify(ReadOnlySpan<byte> data,ReadOnlySpan<byte> expected) {
                Span<byte> digest=stackalloc byte[32];
                SHA256.HashData(data,digest);
                if(!digest.SequenceEqual(expected)) throw new InvalidDataException("Invalid cache checksum");
            }
            public override bool CanRead => !closed;
            public override bool CanWrite => false;
            public override void Write(byte[] data,int offset,int count) => throw new NotSupportedException();
            public override void Flush() {}
            public override int ReadByte() {
                Span<byte> data=stackalloc byte[1];
                return Read(data)==0?-1:data[0];
            }
            public override int Read(byte[] data,int offset,int count) => Read(data.AsSpan(offset,count));
            public override int Read(Span<byte> data) {
                ObjectDisposedException.ThrowIf(closed,this);
                int total=0;
                while(position<length && !data.IsEmpty) {
                    long offset=position-Prefix;
                    var src=offset<0 ? header.AsSpan(16+(int)position,Prefix-(int)position)
                        : GetBlock(offset/size).AsSpan(0,size)[(int)(offset%size)..];
                    int n=(int)Math.Min(Math.Min(src.Length,data.Length),length-position);
                    src[..n].CopyTo(data);
                    data=data[n..];
                    position+=n;
                    total+=n;
                }
                return total;
            }
            byte[] GetBlock(long number) {
                ref var slot=ref slots[number%slots.Length];
                if(slot.bytes!=null && slot.number==number) return slot.bytes;
                slot.number=-1;
                slot.bytes??=ArrayPool<byte>.Shared.Rent(size);
                try { Decode(number,slot.bytes); }
                catch(Exception error) when(error is InvalidDataException or EndOfStreamException) {
                    if(size!=Large) CacheReadGuard.MarkInvalid(file.Name);
                    throw;
                }
                slot.number=number;
                return slot.bytes;
            }
            void Decode(long number,byte[] output) {
                long start=directory+number/64*page.Length;
                if(pageStart!=start) {
                    pageStart=-1;
                    file.Position=start;
                    file.ReadExactly(page.AsSpan(0,(int)Math.Min(page.Length,file.Length-start)));
                    pageStart=start;
                }
                var entry=page.AsSpan((int)(number%64)*Entry,Entry);
                long offset=BinaryPrimitives.ReadInt64LittleEndian(entry);
                int count=BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
                if(count<8 || count>size*2 || offset<Header || offset>directory-count)
                    throw new InvalidDataException("Invalid cache block");
                int expected=(int)Math.Min(size,length-Prefix-number*size);
                var packed=ArrayPool<byte>.Shared.Rent(count);
                byte[] scratch=null;
                try {
                    file.Position=offset;
                    file.ReadExactly(packed.AsSpan(0,count));
                    var key=entry[12..];
                    var decoded=output.AsSpan(0,expected);
                    Verify(packed.AsSpan(0,count),key);
                    if(spatial && SpatialBlocks.TryCopy(key,decoded)) return;
                    using var stream=RoadCompression.Open(packed,0,count,out scratch);
                    stream.ReadExactly(decoded);
                    if(stream.ReadByte()!=-1) throw new InvalidDataException("Invalid cache block length");
                    if(spatial) SpatialBlocks.Save(key,decoded);
                } finally {
                    if(scratch!=null) ArrayPool<byte>.Shared.Return(scratch);
                    ArrayPool<byte>.Shared.Return(packed);
                }
            }
            protected override void Dispose(bool disposing) {
                if(disposing && !closed) {
                    closed=true;
                    foreach(var slot in slots) if(slot.bytes!=null) ArrayPool<byte>.Shared.Return(slot.bytes);
                    file.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
