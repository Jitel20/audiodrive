using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AudioDrive {
    // A selection holds a short ordered list of immutable regional files. Node, way and
    // relation output is separate because these passes see the regions in the same order.
    // Hash the actual output, not just the PBF: overlapping extracts, clipped geometry
    // and a different projection can change which records a region contributes.
    sealed partial class AddressStore {
        const long Manifest=-0x41445001;
        const int DigestBytes=32;
        internal List<AddressStore> Parts { get; private set; }
        // Nodes, outlines and relations may have separate files even for one
        // region. Report a single scan weighted by the logical record bytes.
        internal T[] IndexParts<T>(Func<AddressStore,Action<int>,T> open,Action<int> progress) {
            if(progress==null || Parts.Count<2) return Parts.Select(p=>open(p,progress)).ToArray();
            double total=Parts.Sum(p=>Math.Max(1d,p.end-HeaderSize)),before=0;
            int last=-1;
            var result=new T[Parts.Count];
            for(int i=0;i<Parts.Count;i++) {
                var part=Parts[i];
                double size=Math.Max(1d,part.end-HeaderSize);
                result[i]=open(part,percent=>{
                    int current=percent==100 && i==Parts.Count-1 ? 100 :
                        Math.Min(99,(int)((before*100+size*percent)/total));
                    if(current>last) { last=current; progress(current); }
                });
                before+=size;
            }
            return result;
        }
        internal string FilePath => path;
        AddressStore current;
        sealed class StreetBounds {
            internal double MinX=double.PositiveInfinity,MaxX=double.NegativeInfinity;
            internal double MinY=double.PositiveInfinity,MaxY=double.NegativeInfinity;
            internal void Add(Spot p) {
                MinX=Math.Min(MinX,p.X); MaxX=Math.Max(MaxX,p.X);
                MinY=Math.Min(MinY,p.Y); MaxY=Math.Max(MaxY,p.Y);
            }
        }
        Dictionary<string,StreetBounds> streets;
        int left=int.MaxValue,right=int.MinValue,bottom=int.MaxValue,top=int.MinValue;

        internal bool Intersects(double x,double y,double radius) {
            if(double.IsPositiveInfinity(radius)) return true;
            Region?.Local(ref x,ref y,ref radius);
            return Cell(x+radius)>=left && Cell(x-radius)<=right && Cell(y+radius)>=bottom && Cell(y-radius)<=top;
        }
        internal bool Near(StreetNames street) {
            if(cells.Count==0) return false;
            double lo=Region.X(left*250.0),hi=Region.X((right+1.0)*250);
            // Do not exclude a region straddling the date line.
            return hi<lo || (right+1.0-left)*250*Region.Scale>=Region.WorldWidth ||
                street.Near(lo,Region.Y(bottom*250.0),hi,Region.Y((top+1.0)*250));
        }
        void Bounds() {
            foreach(long key in cells.Keys) {
                int x=(int)(key>>32),y=unchecked((int)key);
                left=Math.Min(left,x); right=Math.Max(right,x);
                bottom=Math.Min(bottom,y); top=Math.Max(top,y);
            }
        }
        internal static bool MayOverlap(AddressStore first,AddressStore second) {
            foreach(var a in first.Parts) foreach(var b in second.Parts)
                if(CellsMayOverlap(a,b)) return true;
            return false;
        }
        // Enclose every cell centre and the full lookup radius used by Overlap.
        // Compare longitudes modulo the world width, including at the date line.
        static bool CellsMayOverlap(AddressStore a,AddressStore b) {
            if(a.cells.Count==0 || b.cells.Count==0) return false;
            var (small,big)=a.cells.Count<=b.cells.Count ? (a,b) : (b,a);
            double radius=130*Math.Max(1,small.Region.Scale)/Math.Min(1,big.Region.Scale);
            double y=small.Region.Y((small.bottom+0.5)*250);
            if(y-radius>big.Region.Y((big.top+1.0)*250)+1 ||
               small.Region.Y((small.top+0.5)*250)+radius<big.Region.Y(big.bottom*250.0)-1) return false;
            double x1=small.Region.X((small.left+1.0+small.right)*125);
            double x2=big.Region.X((big.left+1.0+big.right)*125);
            double span=(small.right-(double)small.left)*125*small.Region.Scale+
                ((big.right+1.0-big.left)*125+radius)*big.Region.Scale;
            return small.Region.LongitudeDistance(x1,x2)<=span+1;
        }
        // Probe only overlapping occupied cells, not every record in either
        // extract. Compare OSM identity, never names or rounded coordinates.
        internal static HashSet<(string,long)> Overlap(AddressStore first,AddressStore second) {
            var duplicates=new HashSet<(string,long)>();
            foreach(var a in first.Parts) foreach(var b in second.Parts) {
                if(!CellsMayOverlap(a,b)) continue;
                var (small,big)=a.cells.Count<=b.cells.Count ? (a,b) : (b,a);
                var nearby=new HashSet<long>();
                var selected=new List<long>();
                foreach(var pair in small.cells) {
                    double x=small.Region.X(((int)(pair.Key>>32)+0.5)*250);
                    double y=small.Region.Y((unchecked((int)pair.Key)+0.5)*250);
                    double radius=130*Math.Max(1,small.Region.Scale);
                    big.Region.Local(ref x,ref y,ref radius);
                    bool found=false;
                    for(int i=Cell(x-radius);i<=Cell(x+radius);i++)
                        for(int j=Cell(y-radius);j<=Cell(y+radius);j++)
                            if(big.cells.TryGetValue(World.GridKey(i,j),out var offset)) {
                                nearby.Add(offset);
                                found=true;
                            }
                    if(found) selected.Add(pair.Value);
                }
                if(selected.Count==0) continue;
                using var left=Open(small.path);
                using var right=Open(big.path);
                var ids=new HashSet<(string,long)>();
                foreach(var offset in selected.Order())
                    foreach(var p in small.ReadCell(left,offset,true))
                        if(p.OsmId>0) ids.Add((p.OsmType,p.OsmId));
                foreach(var offset in nearby.Order())
                    foreach(var p in big.ReadCell(right,offset,true))
                        if(ids.Contains((p.OsmType,p.OsmId))) duplicates.Add((p.OsmType,p.OsmId));
            }
            return duplicates;
        }

        // Draw from the whole selection. A village with one address must not be
        // as likely as an entire city merely because it occupies a separate file.
        internal static IEnumerable<T> ShuffleParts<T>(List<(int Count,IEnumerable<T> Items)> groups,Random random) {
            var active=new List<(int Remaining,IEnumerator<T> Reader)>();
            long total=0;
            try {
                foreach(var group in groups) if(group.Count>0) {
                    total+=group.Count;
                    active.Add((group.Count,group.Items.GetEnumerator()));
                }
                while(total>0) {
                    long pick=active.Count==1 ? 0 : random.NextInt64(total);
                    int i=0;
                    while(pick>=active[i].Remaining) pick-=active[i++].Remaining;
                    var (remaining,reader)=active[i];
                    if(!reader.MoveNext()) throw new InvalidDataException("Regional index count");
                    yield return reader.Current;
                    total--;
                    if(remaining==1) {
                        reader.Dispose();
                        active.RemoveAt(i);
                    } else active[i]=(remaining-1,reader);
                }
            } finally { foreach(var group in active) group.Reader.Dispose(); }
        }

        internal void EndRegion(double latitude,double longitude) {
            if(current==null) return;
            current.Complete(latitude,longitude);
            current.Bounds();
            current=null;
        }
        string PartPath(byte[] key) => Path.Combine(Path.GetDirectoryName(path),"points-v1-"+Convert.ToHexString(key)+".bin");

        internal static void CollectReferences(string file,HashSet<string> live) {
            using var input=Open(file);
            if(input.ReadInt64()!=Manifest) return;
            input.BaseStream.Position=HeaderSize;
            int count=ValidateDirectory(input);
            for(int i=0;i<count;i++) {
                live.Add("points-v1-"+Convert.ToHexString(input.ReadBytes(DigestBytes)));
                input.ReadInt64();
            }
        }
        static int ValidateDirectory(BinaryReader input) {
            int count=input.ReadInt32();
            if(count<0 || count>100000 || input.BaseStream.Length!=HeaderSize+4L+count*(DigestBytes+8)+DigestBytes)
                throw new InvalidDataException("Regional point directory");
            input.BaseStream.Position=0;
            byte[] directory=input.ReadBytes((int)input.BaseStream.Length-DigestBytes);
            if(!SHA256.HashData(directory).AsSpan().SequenceEqual(input.ReadBytes(DigestBytes)))
                throw new InvalidDataException("Regional point directory checksum");
            input.BaseStream.Position=HeaderSize+4;
            return count;
        }
        void ReadParts(BinaryReader input) {
            int count=ValidateDirectory(input);
            var parts=new List<AddressStore>(count);
            for(int i=0;i<count;i++) {
                string file=PartPath(input.ReadBytes(DigestBytes));
                if(new FileInfo(file).Length!=input.ReadInt64()) throw new InvalidDataException("Regional point file size");
                var part=new AddressStore(file,readOnly:true);
                if(part.Latitude!=Latitude || part.Longitude!=Longitude) throw new InvalidDataException("Regional point origin");
                part.Bounds();
                parts.Add(part);
            }
            Parts=parts;
        }

        // Text search also indexes street aliases from other regions. Only aliases
        // for streets present in this part can change its search results.
        byte[] ContentKey(World world,bool addresses,out byte[] content) {
            using var metadata=new MemoryStream();
            using var output=new BinaryWriter(metadata,Encoding.UTF8,true);
            using(var file=File.OpenRead(path)) content=SHA256.HashData(file);
            output.Write(content);
            output.Write(MapNames.CacheKey);
            output.Write(addresses);
            foreach(string street in streets.Keys.Order(StringComparer.Ordinal)) {
                if(!world.StreetAliases.TryGetValue(RoutePlan.StreetKey(street),out var aliases)) continue;
                var area=streets[street];
                var relevant=aliases.Where(s=>s.Near(area.MinX,area.MinY,area.MaxX,area.MaxY))
                    .SelectMany(s=>s.Names).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
                bool any=false;
                foreach(var name in relevant) {
                    if(!any) { output.Write(street); any=true; }
                    output.Write(name);
                }
                if(any) output.Write("");
            }
            return SHA256.HashData(metadata.GetBuffer().AsSpan(0,(int)metadata.Length));
        }
        void PublishParts(World world) {
            using var directory=new MemoryStream();
            using var output=new BinaryWriter(directory,Encoding.UTF8,true);
            output.Write(Manifest); output.Write(Latitude); output.Write(Longitude); output.Write(Parts.Count);
            foreach(var part in Parts) {
                byte[] key=part.ContentKey(world,this==world.DiskAddresses,out var content);
                var target=PartPath(key);
                long length=new FileInfo(part.path).Length;
                bool reuse=false;
                if(File.Exists(target) && new FileInfo(target).Length==length) {
                    using var old=File.OpenRead(target);
                    reuse=SHA256.HashData(old).AsSpan().SequenceEqual(content);
                }
                if(reuse) File.Delete(part.path);
                else File.Move(part.path,target,true);
                part.streets=null;
                CacheReadGuard.Replaced(target);
                part.path=target;
                output.Write(key); output.Write(length);
            }
            writer.BaseStream.Position=0;
            directory.WriteTo(writer.BaseStream);
            writer.Write(SHA256.HashData(directory.GetBuffer().AsSpan(0,(int)directory.Length)));
        }
    }
}
