using System;
using System.Collections.Generic;
using System.IO;
using System.Buffers;
using System.Buffers.Binary;

namespace AudioDrive;

internal readonly record struct IndexRange(long Offset,int Count);

internal static class IndexDirectory {
    internal static string Temporary(string target) =>
        Path.Combine(Path.GetDirectoryName(target),"ad-cache-"+Guid.NewGuid().ToString("N")+".tmp");

    // Address cells and spatial data share the same little-endian footer format.
    internal static void ReadCells(Stream stream,long start,int headerSize,Dictionary<long,long> cells) {
        long bytes=stream.Length-start;
        if(start<headerSize || bytes<0 || bytes%16!=0 || bytes/16>int.MaxValue)
            throw new InvalidDataException("Cell directory bounds");
        if(bytes==0) return;
        stream.Position=start;
        cells.EnsureCapacity((int)Math.Min(bytes/16,1048576));
        byte[] buffer=ArrayPool<byte>.Shared.Rent(65536);
        try {
            while(bytes>0) {
                int length=(int)Math.Min(bytes,65536);
                stream.ReadExactly(buffer.AsSpan(0,length));
                for(int i=0;i<length;i+=16) {
                    long key=BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(i,8));
                    long offset=BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(i+8,8));
                    if(offset<headerSize || offset>=start || !cells.TryAdd(key,offset))
                        throw new InvalidDataException("Invalid or duplicate cell entry");
                }
                bytes-=length;
            }
        } finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    // Both index types use the same directory. Read it completely before exposing
    // any postings. Avoid reserving memory based solely on an untrusted count.
    internal static void Read(string path,int magic,int itemSize,Dictionary<string,IndexRange> groups,Func<string,Stream> open=null) {
        using var reader=new BinaryReader(open?.Invoke(path)??new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536));
        long size=reader.BaseStream.Length;
        if(reader.ReadInt32()!=magic) throw new InvalidDataException("Index version");
        int count=reader.ReadInt32();
        if(count<0 || count>10000000 || count>(size-8)/13) throw new InvalidDataException("Index count");
        long first=size,next=size;
        for(int i=0;i<count;i++) {
            string key=reader.ReadString();
            long offset=reader.ReadInt64();
            int length=reader.ReadInt32();
            if(i==0) first=offset;
            if(offset<8 || length<0 || offset>size-(long)length*itemSize || (i>0 && offset!=next))
                throw new InvalidDataException("Index bounds");
            if(!groups.TryAdd(key,new IndexRange(offset,length))) throw new InvalidDataException("Duplicate index key");
            next=offset+(long)length*itemSize;
        }
        if(first!=reader.BaseStream.Position || next!=size) throw new InvalidDataException("Incomplete index directory");
    }
}
