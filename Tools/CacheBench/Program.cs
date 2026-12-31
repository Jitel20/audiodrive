using System.Diagnostics;
using System.IO.Compression;
using ZstdSharp;

// Only use local test fixtures. Read the compressed payload, excluding per-map references.
var tiles=new List<byte[]>();
using var d=new Decompressor();
foreach(string folder in args)
foreach(string path in Directory.EnumerateFiles(folder,"*.gz").Order()) {
    using var r=new BinaryReader(File.OpenRead(path));
    if(r.ReadInt32() is not (0x4144574C or 0x4144574D)) continue;
    r.BaseStream.Position=r.ReadInt64();
    int count=r.ReadInt32();
    if(count<1 || count>1000000) throw new InvalidDataException(path);
    long[] offsets=Enumerable.Range(0,count).Select(_=>r.ReadInt64()).ToArray();
    for(int i=0;i<count-1;i++) {
        r.BaseStream.Position=offsets[i];
        int size=r.ReadInt32();
        if(size<=0 || size>offsets[i+1]-offsets[i]-4) throw new InvalidDataException(path);
        byte[] data=r.ReadBytes(size);
        if(data.Length>=8 && BitConverter.ToUInt32(data)==0x315A4441) {
            int length=BitConverter.ToInt32(data,4);
            if(length<16384 || length>4194304) throw new InvalidDataException(path);
            var decoded=new byte[length];
            if(d.Unwrap(data.AsSpan(8),decoded)!=length) throw new InvalidDataException(path);
            tiles.Add(decoded);
            continue;
        }
        using var gzip=new GZipStream(new MemoryStream(data),CompressionMode.Decompress);
        using var raw=new MemoryStream();
        try { gzip.CopyTo(raw); }
        catch(InvalidDataException) {
            Console.Error.WriteLine($"Excluded damaged block {i} in {Path.GetFileName(path)}");
            continue;
        }
        tiles.Add(raw.ToArray());
    }
}
if(tiles.Count==0) throw new ArgumentException("Pass a test directory containing road network snapshots (*.world-v35.gz).");
using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
foreach(var tile in tiles) {
    hash.AppendData(BitConverter.GetBytes(tile.Length));
    hash.AppendData(tile);
}
Console.WriteLine("Raw tile SHA256 "+Convert.ToHexString(hash.GetHashAndReset()));
int bytes=tiles.Sum(b=>b.Length);
int rounds=Math.Clamp(32000000/bytes,1,100);
Console.WriteLine($"{tiles.Count} tiles, {bytes} raw bytes, {rounds} rounds");
using var c=new Compressor(1);
byte[] scratch=new byte[tiles.Max(t=>t.Length)];
byte[] packedBuffer=new byte[Compressor.GetCompressBound(scratch.Length)];
byte[] Pack(int codec,byte[] input) {
    if(codec==1) return packedBuffer.AsSpan(0,c.Wrap(input,packedBuffer)).ToArray();
    using var m=new MemoryStream();
    using(Stream s=codec==0 ? new GZipStream(m,CompressionLevel.Fastest,true) : new BrotliStream(m,CompressionLevel.Fastest,true)) s.Write(input);
    return m.ToArray();
}
void Read(int codec,byte[] input,int length) {
    if(codec==1) {
        if(d.Unwrap(input,scratch)!=length) throw new InvalidDataException();
        return;
    }
    using var m=new MemoryStream(input);
    using Stream s=codec==0 ? new GZipStream(m,CompressionMode.Decompress) : new BrotliStream(m,CompressionMode.Decompress);
    s.ReadExactly(scratch.AsSpan(0,length));
    if(s.ReadByte()!=-1) throw new InvalidDataException();
}
string Measure(Action action) {
    long before=GC.GetAllocatedBytesForCurrentThread();
    long start=Stopwatch.GetTimestamp();
    for(int i=0;i<rounds;i++) action();
    var ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    long alloc=GC.GetAllocatedBytesForCurrentThread()-before;
    return $"{ms:F1}ms {alloc/rounds}B/pass";
}
for(int pass=0;pass<10;pass++)
for(int j=0;j<3;j++) {
    int codec=(pass+j)%3;
    string name=new[]{"gzip","zstd","brotli"}[codec];
    var packed=tiles.Select(t=>Pack(codec,t)).ToArray();
    for(int i=0;i<tiles.Count;i++) {
        Read(codec,packed[i],tiles[i].Length);
        if(!tiles[i].AsSpan().SequenceEqual(scratch.AsSpan(0,tiles[i].Length))) throw new InvalidDataException(name);
    }
    string write=Measure(()=>{foreach(var t in tiles) Pack(codec,t);});
    string read=Measure(()=>{for(int i=0;i<packed.Length;i++) Read(codec,packed[i],tiles[i].Length);});
    Console.WriteLine($"{pass} {name} {packed.Sum(t=>t.Length)} write {write} read {read}");
}
