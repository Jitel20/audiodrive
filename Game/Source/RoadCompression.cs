using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using ZstdSharp;

namespace AudioDrive {
    internal static class RoadCompression {
        const int Threshold=16384, Maximum=4*1024*1024;
        // The 4-byte length is outside the frame. Never size an allocation from
        // an unbounded size field in a compressed stream.
        const uint Marker=0x315A4441;
        static readonly Stack<Compressor> writers=new();
        static readonly Stack<Decompressor> readers=new();
        static T Take<T>(Stack<T> pool,Func<T> create) {
            lock(pool) if(pool.TryPop(out var item)) return item;
            return create();
        }
        static void Return<T>(Stack<T> pool,T item) where T:IDisposable {
            lock(pool) {
                if(pool.Count<4) { pool.Push(item); return; }
            }
            item.Dispose();
        }
        internal static bool UsesZstd(long length) => length>=Threshold && length<=Maximum;
        internal static byte[] Pack(MemoryStream source) {
            if(!UsesZstd(source.Length)) {
                using var data=new MemoryStream();
                using(var gzip=new GZipStream(data,CompressionLevel.Fastest,true)) source.WriteTo(gzip);
                return data.ToArray();
            }
            int length=(int)source.Length;
            var buffer=ArrayPool<byte>.Shared.Rent(Compressor.GetCompressBound(length)+8);
            try {
                BinaryPrimitives.WriteUInt32LittleEndian(buffer,Marker);
                BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4),length);
                var compressor=Take(writers,static ()=>new Compressor(1));
                try {
                    int size=compressor.Wrap(source.GetBuffer().AsSpan(0,length),buffer.AsSpan(8));
                    return buffer.AsSpan(0,size+8).ToArray();
                } finally { Return(writers,compressor); }
            } finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        // Caller owns the returned scratch buffer until the stream has been consumed.
        internal static Stream Open(byte[] data,int start,int size,out byte[] scratch) {
            scratch=null;
            var payload=data.AsSpan(start,size);
            if(size<8) throw new InvalidDataException("Truncated road block");
            if(BinaryPrimitives.ReadUInt32LittleEndian(payload)!=Marker) {
                if(payload[0]!=31 || payload[1]!=139) throw new InvalidDataException("Unknown road compression");
                return new BufferedStream(new GZipStream(new MemoryStream(data,start,size,false),CompressionMode.Decompress),
                    Math.Clamp(size*3,4096,32768));
            }
            int length=BinaryPrimitives.ReadInt32LittleEndian(payload[4..]);
            if(length<Threshold || length>Maximum || size>8+Compressor.GetCompressBound(length))
                throw new InvalidDataException("Road block size");
            var buffer=ArrayPool<byte>.Shared.Rent(length);
            try {
                var decoder=Take(readers,static ()=>new Decompressor());
                try {
                    if(decoder.Unwrap(payload[8..],buffer.AsSpan(0,length))!=length)
                        throw new InvalidDataException("Road block length mismatch");
                } catch(ZstdException ex) {
                    throw new InvalidDataException("Invalid road block",ex);
                } finally { Return(readers,decoder); }
                var stream=new MemoryStream(buffer,0,length,false);
                scratch=buffer;
                return stream;
            } catch { ArrayPool<byte>.Shared.Return(buffer); throw; }
        }
    }
}
