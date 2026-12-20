using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AudioDrive {
    // A compact secondary index contains only coordinates and record offsets. The actual
    // tags stay in the shared place file and are read only for matching points.
    sealed class PlaceSearchIndex {
        internal const string Suffix=".types-v7.bin";
        const int Magic=0x41545031, EntrySize=24;
        readonly string path;
        readonly AddressStore places;
        readonly Dictionary<string,Tuple<long,int>> groups=new Dictionary<string,Tuple<long,int>>(StringComparer.Ordinal);
        struct Entry {
            internal double X,Y;
            internal long Offset;
        }
        PlaceSearchIndex(string path,AddressStore places) { this.path=path; this.places=places; }
        internal static PlaceSearchIndex Open(string path,AddressStore places) {
            var result=new PlaceSearchIndex(path,places);
            try { result.ReadHeader(); return result; }
            catch(InvalidDataException) { result.groups.Clear(); }
            catch(IOException) { result.groups.Clear(); }
            catch(ArgumentException) { result.groups.Clear(); }
            result.Build();
            result.ReadHeader();
            return result;
        }
        void ReadHeader() {
            using(var reader=new BinaryReader(File.OpenRead(path))) {
                if(reader.ReadInt32()!=Magic) throw new InvalidDataException("Place index version");
                int count=reader.ReadInt32();
                if(count<0 || count>10000000) throw new InvalidDataException("Place index count");
                for(int i=0;i<count;i++) {
                    string key=reader.ReadString();
                    long offset=reader.ReadInt64(); int length=reader.ReadInt32();
                    if(offset<8 || length<0 || offset>reader.BaseStream.Length-(long)length*EntrySize)
                        throw new InvalidDataException("Place index bounds");
                    groups.Add(key,Tuple.Create(offset,length));
                }
            }
        }
        static IEnumerable<string> Keys(Spot point) {
            if((point.IndexKinds&4)!=0) yield return "entrance";
            if((point.IndexKinds&3)!=0 && point.Name!="") {
                var categories=LandmarkCatalog.Categories(point).DefaultIfEmpty(new KeyValuePair<string,string>("",""));
                foreach(var osmCategory in categories) {
                    yield return "osm:"+osmCategory.Key+"\t"+osmCategory.Value;
                    yield return "osm-group:"+osmCategory.Key;
                }
            }
            if((point.IndexKinds&1)==0) yield break;
            var category=FoodService.Category(point);
            if(category.HasValue) yield return "food:"+category.Value;
            foreach(var service in PointInteraction.Services) if(service.Matches(point)) yield return "service:"+service.Label;
            string id=MapLocation.Tag(point.Tags,"brand:wikidata"),brand=MapLocation.Tag(point.Tags,"brand");
            if(id!="") yield return "brand-id:"+id;
            if(brand=="") brand=MapLocation.Tag(point.Tags,"name");
            if(brand!="") {
                string alias=GroceryBrand.Normalize(brand);
                if(id!="" || MapLocation.Tag(point.Tags,"brand")!="" || GroceryBrand.IsKnownAlias(alias)) yield return "brand-name:"+alias;
            }
            string tourism=MapLocation.Tag(point.Tags,"tourism"),rail=MapLocation.Tag(point.Tags,"railway"),
                amenity=MapLocation.Tag(point.Tags,"amenity"),aeroway=MapLocation.Tag(point.Tags,"aeroway");
            if(tourism=="hotel" || rail=="station" || amenity=="bus_station" || aeroway=="terminal" ||
                aeroway=="aerodrome" || MapLocation.Tag(point.Tags,"building")=="train_station" ||
                MapLocation.Tag(point.Tags,"public_transport")=="station") yield return "transfer";
            if(rail=="station" || rail=="subway_entrance" || MapLocation.Tag(point.Tags,"station")=="subway" ||
                MapLocation.Tag(point.Tags,"public_transport")=="station") yield return "metro";
        }
        void Build() {
            var entries=new Dictionary<string,List<Entry>>(StringComparer.Ordinal);
            foreach(var record in places.Records()) {
                var point=record.Item2;
                foreach(string key in Keys(point).Distinct()) {
                    List<Entry> group;
                    if(!entries.TryGetValue(key,out group)) entries.Add(key,group=new List<Entry>());
                    group.Add(new Entry {X=point.X,Y=point.Y,Offset=record.Item1});
                }
            }
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var writer=new BinaryWriter(new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,1048576))) {
                    writer.Write(Magic); writer.Write(entries.Count);
                    var positions=new List<long>();
                    foreach(var group in entries) {
                        writer.Write(group.Key); positions.Add(writer.BaseStream.Position);
                        writer.Write(0L); writer.Write(group.Value.Count);
                    }
                    var offsets=new List<long>();
                    foreach(var group in entries) {
                        offsets.Add(writer.BaseStream.Position);
                        foreach(var entry in group.Value.OrderBy(e=>e.X)) {
                            writer.Write(entry.X); writer.Write(entry.Y); writer.Write(entry.Offset);
                        }
                    }
                    for(int i=0;i<positions.Count;i++) { writer.BaseStream.Position=positions[i]; writer.Write(offsets[i]); }
                }
                if(File.Exists(path)) File.Replace(temporary,path,null); else File.Move(temporary,path);
            } finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        internal IEnumerable<KeyValuePair<string,string>> LandmarkCategories() {
            foreach(string key in groups.Keys.Where(key=>key.StartsWith("osm:",StringComparison.Ordinal))) {
                int separator=key.IndexOf('\t',4);
                if(separator>=4) yield return new KeyValuePair<string,string>(key.Substring(4,separator-4),key.Substring(separator+1));
            }
        }
        internal IEnumerable<Spot> Near(IEnumerable<string> keys,double x,double y,double radius) {
            var offsets=new HashSet<long>();
            using(var input=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536))) {
                foreach(string key in keys.Distinct()) {
                    Tuple<long,int> group;
                    if(!groups.TryGetValue(key,out group)) continue;
                    int low=0,high=group.Item2;
                    while(low<high) {
                        int mid=low+(high-low)/2;
                        input.BaseStream.Position=group.Item1+(long)mid*EntrySize;
                        if(input.ReadDouble()<x-radius) low=mid+1; else high=mid;
                    }
                    input.BaseStream.Position=group.Item1+(long)low*EntrySize;
                    for(int i=low;i<group.Item2;i++) {
                        double px=input.ReadDouble(),py=input.ReadDouble();
                        long offset=input.ReadInt64();
                        if(px>x+radius) break;
                        if((px-x)*(px-x)+(py-y)*(py-y)<=radius*radius) offsets.Add(offset);
                    }
                }
            }
            return places.ReadAt(offsets.OrderBy(offset=>offset));
        }
    }
}
