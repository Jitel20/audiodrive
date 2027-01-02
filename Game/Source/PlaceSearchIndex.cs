using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AudioDrive {
    // A compact secondary index contains only coordinates and record offsets. The actual
    // tags stay in the shared place file and are read only for matching points.
    sealed class PlaceSearchIndex {
        internal const string Suffix=".types-v9.bin";
        const int Magic=0x41545031, EntrySize=24;
        readonly string path;
        readonly AddressStore places;
        readonly Dictionary<string,IndexRange> groups=new Dictionary<string,IndexRange>(StringComparer.Ordinal);
        struct Entry {
            internal double X,Y;
            internal long Offset;
        }
        PlaceSearchIndex(string path,AddressStore places) { this.path=path; this.places=places; }
        PlaceSearchIndex[] parts;
        internal static PlaceSearchIndex Join(RegionalMap[] regions) =>
            regions.Any(r=>r.Map.PlaceSearch==null) ? null :
            new PlaceSearchIndex(null,null) {parts=regions.SelectMany(r=>r.Map.PlaceSearch.parts).ToArray()};
        internal static PlaceSearchIndex Open(string path,AddressStore places,World world=null,Action<int> progress=null) {
            var result=new PlaceSearchIndex(path,places);
            if(places.Parts!=null) {
                result.parts=places.IndexParts((p,report)=>Open(p.FilePath+Suffix,p,world,report),progress);
                return result;
            }
            if(!CacheReadGuard.Invalid(path)) try { result.ReadHeader(); return result; }
            catch(InvalidDataException) { result.groups.Clear(); }
            catch(IOException error) when(CacheBusyException.Locked(error)) { throw new CacheBusyException(error); }
            catch(IOException) { result.groups.Clear(); }
            catch(ArgumentException) { result.groups.Clear(); }
            catch(FormatException) { result.groups.Clear(); }
            MapPreparation.Current?.MissingIndex(path);
            result.Build(world,progress);
            result.ReadHeader();
            CacheReadGuard.Replaced(path);
            return result;
        }
        void ReadHeader() => IndexDirectory.Read(path,Magic,EntrySize,groups,PackedCache.Open);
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
            if(Government.Tasks(point).Length!=0) yield return "government-job";
            if(MapLocation.Tag(point.Tags,"aeroway")=="aerodrome") yield return "aerodrome";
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
        void Build(World world,Action<int> progress) {
            // Share the scan only for missing indexes. Repairing a category
            // file must never replace a valid text index, or vice versa.
            string textPath=places.FilePath+TextSearchIndex.NameSuffix;
            using var names=world!=null && !File.Exists(textPath)
                ? new TextSearchIndex.Builder(textPath,world,false,393216) : null;
            using(var entries=new IndexBuilder<Entry>(path,StringComparer.Ordinal,
                (writer,e)=>{ writer.Write(e.X); writer.Write(e.Y); writer.Write(e.Offset); },
                reader=>new Entry {X=reader.ReadDouble(),Y=reader.ReadDouble(),Offset=reader.ReadInt64()},
                (a,b)=>a.X!=b.X ? a.X.CompareTo(b.X) : a.Offset.CompareTo(b.Offset),names==null ? 524288 : 393216)) {
                var seen=new HashSet<string>(StringComparer.Ordinal);
                places.ScanForIndex((offset,point)=>{
                    seen.Clear();
                    foreach(string key in Keys(point)) if(seen.Add(key))
                        entries.Add(key,new Entry {X=point.X,Y=point.Y,Offset=offset});
                    names?.Append(offset,point);
                },progress);
                entries.Save(Magic,EntrySize,PackedCache.Create);
                names?.Save();
            }
        }
        internal IEnumerable<KeyValuePair<string,string>> LandmarkCategories() {
            if(parts!=null) {
                foreach(var category in parts.SelectMany(p=>p.LandmarkCategories()).Distinct()) yield return category;
                yield break;
            }
            foreach(string key in groups.Keys.Where(key=>key.StartsWith("osm:",StringComparison.Ordinal))) {
                int separator=key.IndexOf('\t',4);
                if(separator>=4) yield return new KeyValuePair<string,string>(key.Substring(4,separator-4),key.Substring(separator+1));
            }
        }
        internal IEnumerable<Spot> Near(IEnumerable<string> keys,double x,double y,double radius,System.Threading.CancellationToken cancel=default) {
            cancel.ThrowIfCancellationRequested();
            if(parts!=null) {
                var wanted=keys.Distinct().ToArray();
                foreach(var part in parts) {
                    cancel.ThrowIfCancellationRequested();
                    if(part.places.Intersects(x,y,radius))
                        foreach(var point in part.Near(wanted,x,y,radius,cancel)) yield return point;
                }
                yield break;
            }
            double centerX=x,centerY=y,range=radius;
            places.Region?.Local(ref x,ref y,ref radius);
            var offsets=new HashSet<long>();
            using(var input=new BinaryReader(PackedCache.Open(path))) {
                foreach(string key in keys.Distinct()) {
                    IndexRange group;
                    if(!groups.TryGetValue(key,out group)) continue;
                    int low=0,high=group.Count;
                    while(low<high) {
                        int mid=low+(high-low)/2;
                        input.BaseStream.Position=group.Offset+(long)mid*EntrySize;
                        if(input.ReadDouble()<x-radius) low=mid+1; else high=mid;
                    }
                    input.BaseStream.Position=group.Offset+(long)low*EntrySize;
                    for(int i=low;i<group.Count;i++) {
                        if((i&1023)==0) cancel.ThrowIfCancellationRequested();
                        double px=input.ReadDouble(),py=input.ReadDouble();
                        long offset=input.ReadInt64();
                        if(px>x+radius) break;
                        if((px-x)*(px-x)+(py-y)*(py-y)<=radius*radius) offsets.Add(offset);
                    }
                }
            }
            if(offsets.Count==0) yield break;
            foreach(var point in places.ReadAt(offsets.Order())) {
                cancel.ThrowIfCancellationRequested();
                if(places.Region==null || MapLocation.Distance(point,centerX,centerY)<=range) yield return point;
            }
        }
    }
}
