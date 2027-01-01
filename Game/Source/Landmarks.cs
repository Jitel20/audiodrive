using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AudioDrive {
    sealed class LandmarkSettings {
        static readonly int[] Ranges={15,25,32,50,75,100,150};
        readonly HashSet<string> hidden=new HashSet<string>(StringComparer.Ordinal);
        public bool Automatic=true, Category=false, Distance=true, Direction=true, Signal=true, Address=false;
        public LandmarkSettings() { hidden.Add("Address"); }
        public int Range=32;
        public bool Includes(string category) { return !hidden.Contains(category); }
        public void Toggle(string category) { if(!hidden.Add(category)) hidden.Remove(category); }
        static readonly Dictionary<string,string> Additional=new Dictionary<string,string> {
            {"Parking","Парковки"},{"Tourism","Туристические места"},{"Historic","Исторические места"},
            {"Nature","Природные объекты"},{"Locality","Населённые пункты и районы"},{"Office","Офисы"},
            {"Address","Адресные точки"},{"Building","Именованные здания"},{"PublicService","Прочие учреждения и услуги"},{"None","Другие ориентиры"}
        };
        public static string Label(string category) {
            string label;
            return Additional.TryGetValue(category,out label) ? label : EnvironmentTags.Label((PlaceVoice)Enum.Parse(typeof(PlaceVoice),category));
        }
        public static string CategoryFor(Spot spot) {
            if(spot.Voice!=PlaceVoice.None) return spot.Voice.ToString();
            var tags=spot.Tags;
            if(MapLocation.Tag(tags,"amenity")=="parking") return "Parking";
            if(MapLocation.Tag(tags,"historic")!="") return "Historic";
            if(MapLocation.Tag(tags,"tourism")!="") return "Tourism";
            if(MapLocation.Tag(tags,"natural")!="") return "Nature";
            if(MapLocation.Tag(tags,"place")!="") return "Locality";
            if(MapLocation.Tag(tags,"office")!="") return "Office";
            if(MapLocation.Tag(tags,"amenity")!="") return "PublicService";
            if(spot.Address!="" && (spot.Name=="" || spot.Name==spot.Address)) return "Address";
            if(MapLocation.Tag(tags,"building")!="") return "Building";
            return "None";
        }
        static readonly string[] categoryKeys=Enum.GetNames(typeof(PlaceVoice)).Where(v=>v!="None")
            .Concat(Additional.Keys).ToArray();
        public static string[] Categories => categoryKeys.OrderBy(v=>v=="None" ? 1 : 0)
            .ThenBy(v=>InterfaceText.Translate(Label(v)),GameLanguage.Alphabetical).ToArray();
        public static int[] AvailableRanges { get { return Ranges; } }
        public static LandmarkSettings Load(string path) {
            var settings=new LandmarkSettings();
            try {
                foreach(string line in File.ReadAllLines(path)) {
                    var pair=line.Split(new[] {'='},2);
                    if(pair.Length!=2) continue;
                    bool on;
                    int range;
                    if(pair[0]=="Range" && int.TryParse(pair[1],out range) && Ranges.Contains(range)) settings.Range=range;
                    if(pair[0]=="Hidden") {
                        foreach(string token in pair[1].Split(',')) if(categoryKeys.Contains(token)) settings.hidden.Add(token);
                    }
                    if(!bool.TryParse(pair[1],out on)) continue;
                    switch(pair[0]) {
                        case "Automatic": settings.Automatic=on; break;
                        case "Category": settings.Category=on; break;
                        case "Address": settings.Address=on; break;
                        case "AddressPoints": if(on) settings.hidden.Remove("Address"); break;
                        case "Distance": settings.Distance=on; break;
                        case "Direction": settings.Direction=on; break;
                        case "Signal": settings.Signal=on; break;
                    }
                }
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
            return settings;
        }
        public void Save(string path) {
            string temporary=path+".tmp";
            File.WriteAllLines(temporary,new[] {"Automatic="+Automatic,"Category="+Category,"Distance="+Distance,
                "Direction="+Direction,"Signal="+Signal,"Address="+Address,"Range="+Range,"AddressPoints="+Includes("Address"),
                "Hidden="+string.Join(",",hidden.Where(v=>v!="Address").OrderBy(v=>v))});
            if(File.Exists(path)) File.Replace(temporary,path,null); else File.Move(temporary,path);
        }
    }

    sealed class AdministrativeArea {
        public readonly string Name;
        public readonly int Level;
        public readonly string CountryCode;
        public readonly bool GameCountryOverride;
        readonly GeoPoint[][] outer,inner;
        readonly double left,right,bottom,top;
        internal double Left { get { return left; } }
        internal double Right { get { return right; } }
        internal double Bottom { get { return bottom; } }
        internal double Top { get { return top; } }
        public AdministrativeArea(string name,int level,GeoPoint[][] outer,GeoPoint[][] inner,string countryCode="",bool gameCountryOverride=false) {
            Name=name; Level=level; CountryCode=countryCode; GameCountryOverride=gameCountryOverride; this.outer=outer; this.inner=inner;
            var points=outer.SelectMany(r=>r).ToArray();
            left=points.Min(p=>p.X); right=points.Max(p=>p.X);
            bottom=points.Min(p=>p.Y); top=points.Max(p=>p.Y);
        }
        internal AdministrativeArea Project(RegionalMap region) {
            GeoPoint[][] Rings(GeoPoint[][] source) => source.Select(r=>r.Select(p=>
                new GeoPoint {X=region.X(p.X),Y=region.Y(p.Y)}).ToArray()).ToArray();
            return new AdministrativeArea(Name,Level,Rings(outer),Rings(inner),CountryCode,GameCountryOverride);
        }
        public bool Contains(double x,double y) {
            return x>=left && x<=right && y>=bottom && y<=top &&
                outer.Any(r=>Inside(r,x,y)) && !inner.Any(r=>Inside(r,x,y));
        }
        static bool Inside(GeoPoint[] ring,double x,double y) {
            bool inside=false;
            for(int i=1;i<ring.Length;i++) {
                var a=ring[i-1]; var b=ring[i];
                if((a.Y>y)!=(b.Y>y) && x<(b.X-a.X)*(y-a.Y)/(b.Y-a.Y)+a.X) inside=!inside;
            }
            return inside;
        }
    }

    sealed class MapLocation {
        readonly double latitude,longitude,scale;
        internal double Scale => scale;
        public MapLocation(double latitude,double longitude,double scale) {
            this.latitude=latitude; this.longitude=longitude; this.scale=scale;
        }
        public Spot Point(double lat,double lon) {
            double delta=lon-longitude;
            delta-=360*Math.Floor((delta+180)/360);
            return new Spot { X=delta*scale,Y=(lat-latitude)*111195,Name="Точка по координатам" };
        }
        public string Coordinates(double x,double y) {
            var point=Geographic(x,y);
            return point.Item1.ToString("F6",CultureInfo.InvariantCulture)+", "+point.Item2.ToString("F6",CultureInfo.InvariantCulture);
        }
        internal Tuple<double,double> Geographic(double x,double y) {
            double lon=longitude+x/scale;
            lon-=360*Math.Floor((lon+180)/360);
            return Tuple.Create(latitude+y/111195,lon);
        }
        public static string Tag(Dictionary<string,string> tags,string key) {
            string value;
            return tags!=null && tags.TryGetValue(key,out value) ? value : "";
        }
        public static bool IsLocality(Dictionary<string,string> tags) {
            switch(Tag(tags,"place")) {
                case "city": case "town": case "village": case "hamlet": case "isolated_dwelling":
                case "suburb": case "quarter": case "neighbourhood": return MapNames.First(tags)!="";
                default: return false;
            }
        }
        internal static string TaggedLocality(Dictionary<string,string> tags) {
            foreach(string key in new[]{"addr:city","addr:town","addr:village","addr:hamlet"}) {
                string name=MapNames.Preferred(tags,key);
                if(name!="") return name;
            }
            return "";
        }
        internal static string AddressLocality(World world,Spot point) {
            string tagged=TaggedLocality(point.Tags);
            if(tagged!="") return tagged;
            Spot nearest=null;
            double best=5000d*5000;
            foreach(var candidate in world.NearbyLocalities(point.X,point.Y)) {
                double dx=candidate.X-point.X,dy=candidate.Y-point.Y;
                double distance=dx*dx+dy*dy;
                if(distance>best || distance==best && nearest!=null) continue;
                best=distance;
                nearest=candidate;
            }
            return nearest?.Name??"";
        }
        internal static string DisplayAddress(World world,Spot point) {
            string address=point.Address;
            string locality=AddressLocality(world,point);
            if(locality!="" && address.IndexOf(locality,StringComparison.CurrentCultureIgnoreCase)<0)
                address+=(address=="" ? "" : ", ")+locality;
            return address;
        }
        internal static string PlaceAddress(World world,Spot point,Spot entrance=null) {
            if(point.Address!="") return point.Address;
            string tagged=MapImport.Address(point.Tags);
            if(tagged!="") return tagged;
            if(entrance!=null && entrance.Address!="") return entrance.Address;
            if(point.Name=="" && point.OsmId==0) return "";
            const int radius=100;
            var addresses=world.Around(point.X,point.Y,radius,false)
                .Where(address=>address.Address!="" && Distance(address,point.X,point.Y)<=radius &&
                    (address.OsmId>0 && address.OsmId==point.OsmId && address.OsmType==point.OsmType ||
                    address.Name!="" && string.Equals(address.Name,point.Name,StringComparison.CurrentCultureIgnoreCase) ||
                    Distance(address,point.X,point.Y)<=5))
                .Select(address=>address.Address).Distinct(StringComparer.CurrentCultureIgnoreCase).Take(2).ToArray();
            if(addresses.Length==1) return addresses[0];
            var nearby=world.Around(point.X,point.Y,radius,false).Where(a=>a.Address!="" && Distance(a,point.X,point.Y)<=radius && a.Level==point.Level)
                .OrderBy(a=>Distance(a,point.X,point.Y)).FirstOrDefault();
            return nearby==null ? "" : GameLanguage.Text("рядом с адресом ","near address ")+nearby.Address;
        }
        public static double Distance(Spot spot,double x,double y) {
            double dx=spot.X-x,dy=spot.Y-y;
            return Math.Sqrt(dx*dx+dy*dy);
        }
        public static string[] Describe(World world,Drive car,bool includeCoordinates=true) {
            double x=car.X,y=car.Y;
            bool atSea=car.RidingFerry!=null && world.Location!=null && CountryAccess.At(world,x,y)==null;
            if(atSea && !includeCoordinates) return new[]{"Нейтральные воды"};
            int level=RoadLinks.Level(car.Lane);
            var rows=new List<string>();
            if(includeCoordinates) {
                if(world.Location!=null) rows.Add(GameLanguage.Text("Координаты WGS 84, широта и долгота: ","WGS 84 coordinates, latitude and longitude: ")+world.Location.Coordinates(x,y));
                else rows.Add("У этой учебной карты нет географических координат.");
            }
            rows.Add(car.RidingFerry!=null ? GameLanguage.Text("На пароме: ","On ferry: ")+car.RidingFerry.Name+
                GameLanguage.Text(". До прибытия ",". Time to arrival: ")+Math.Ceiling(car.FerryRemaining/60)+GameLanguage.Text(" мин."," min.") : GameLanguage.Text("Текущая дорога: ","Current road: ")+InterfaceText.Translate(car.Lane.Name));
            if(atSea) { rows.Add("Нейтральные воды"); return rows.ToArray(); }
            if(level!=0 && car.RidingFerry==null) rows.Add(GameLanguage.Text("Уровень дороги по карте: ","Mapped road level: ")+level);
            var areas=world.AreasAt(x,y).OrderBy(a=>a.Level).ToArray();
            foreach(var area in areas.GroupBy(a=>a.Name,StringComparer.CurrentCultureIgnoreCase).Select(g=>g.First()))
                rows.Add((area.Level==2 ? GameLanguage.Text("Страна: ","Country: ") : GameLanguage.Text("Административная территория: ","Administrative area: "))+area.Name);
            var address=world.Around(x,y,200,false).Where(s=>!string.IsNullOrEmpty(s.Address) && (!s.HasLevel || s.Level==level))
                .Select(s=>new { Spot=s, Meters=Distance(s,x,y) }).Where(a=>a.Meters<=200)
                .OrderBy(a=>a.Meters).FirstOrDefault();
            if(address==null) rows.Add("В пределах 200 м на загруженной карте нет номера дома.");
            else {
                rows.Add(GameLanguage.Text("Ближайший адрес: ","Nearest address: ")+address.Spot.Address+GameLanguage.Text(", примерно ",", approximately ")+Math.Round(address.Meters)+GameLanguage.Text(" м"," m"));
                string[] keys={"addr:country","addr:state","addr:province","addr:region","addr:district","addr:county",
                    "addr:city","addr:town","addr:village","addr:suburb","addr:hamlet","addr:postcode","addr:unit"};
                string[] labels={"Страна","Субъект","Провинция","Регион","Район","Округ","Город","Город","Село",
                    "Микрорайон","Посёлок","Почтовый индекс","Помещение"};
                for(int i=0;i<keys.Length;i++) {
                    string value=Tag(address.Spot.Tags,keys[i]);
                    if(value!="") rows.Add(GameLanguage.Code==GameLanguage.Polish ?
                        InterfaceText.Translate(labels[i])+" najbliższego adresu: "+InterfaceText.Translate(value) :
                        GameLanguage.Code==GameLanguage.English ?
                        InterfaceText.Translate(labels[i])+" of nearest address: "+InterfaceText.Translate(value) :
                        labels[i]+" ближайшего адреса: "+value);
                }
            }
            var locality=world.Localities.OrderBy(p=>Distance(p,x,y)).FirstOrDefault();
            if(locality!=null && Distance(locality,x,y)<=5000) rows.Add(GameLanguage.Text("Ближайшая отметка населённого пункта или района: ","Nearest mapped locality or district: ")+
                locality.Name+GameLanguage.Text(", примерно ",", approximately ")+Math.Round(Distance(locality,x,y))+GameLanguage.Text(" м"," m"));
            return rows.ToArray();
        }
    }

    sealed partial class MapImport {
        sealed class MapFeature {
            public long Id;
            public int File,Level;
            public bool IsWay;
            public long[] Outer,Inner;
            public Dictionary<string,string> Tags;
        }
        readonly List<MapFeature> geography=new List<MapFeature>();
        readonly Dictionary<(int,long),long[]> geometry=new Dictionary<(int,long),long[]>();
        static int AdminLevel(Dictionary<string,string> tags) {
            int level;
            return Get(tags,"boundary")=="administrative" && Name(tags)!="" &&
                int.TryParse(Get(tags,"admin_level"),out level) && level>=2 && level<=12 ? level : 0;
        }
        readonly List<Tuple<string,long>[]> railStopAreas=new List<Tuple<string,long>[]>();
        readonly List<Tuple<OsmMember[],LaneConnections>> laneRelations=new List<Tuple<OsmMember[],LaneConnections>>();
        void ConnectLaneRelations() {
            foreach(var relation in laneRelations) {
                var from=relation.Item1.FirstOrDefault(member=>member.Role=="from" && member.Type==1);
                var via=relation.Item1.FirstOrDefault(member=>member.Role=="via" && member.Type==0);
                var to=relation.Item1.FirstOrDefault(member=>member.Role=="to" && member.Type==1);
                GeoPoint node;
                if(from==null || via==null || to==null || !nodes.TryGetValue(via.Id,out node)) continue;
                var point=node as Spot;
                if(point==null) continue;
                foreach(var back in point.Roads.Where(road=>road.WayId==from.Id && road.Back.Allowed))
                    foreach(var next in point.Roads.Where(road=>road.WayId==to.Id && road!=back && RoadLinks.Legal(back.Back,road))) {
                        if(back.Back.Connections==null) back.Back.Connections=new Dictionary<Road,LaneConnections>();
                        back.Back.Connections[next]=relation.Item2;
                    }
            }
            laneRelations.Clear();
        }
        static Tuple<string,long> StopKey(OsmMember member) {
            return Tuple.Create(member.Type==0 ? "node" : member.Type==1 ? "way" : "relation",member.Id);
        }
        bool ReadRailStops(long id,OsmMember[] members,Dictionary<string,string> tags) {
            if(Get(tags,"type")=="route" && Get(tags,"route")=="train") {
                string service=Get(tags,"service");
                if(service!="long_distance" && service!="high_speed" && service!="night") return true;
                var stops=members.Where(member=>member.Role=="stop" || member.Role=="stop_entry_only" ||
                    member.Role=="stop_exit_only" || member.Role=="platform" || member.Role=="platform_entry_only" ||
                    member.Role=="platform_exit_only").ToArray();
                if(stops.Length>0) {
                    RecordRelation(Record.Relation,id,stops,tags);
                    world.LongDistanceStops.UnionWith(stops.Select(StopKey));
                }
                return true;
            }
            if(Get(tags,"public_transport")!="stop_area") return false;
            RecordRelation(Record.Relation,id,members,tags);
            if(Get(tags,"train")=="no" || Get(tags,"train")!="yes" &&
                (Get(tags,"subway")=="yes" || Get(tags,"tram")=="yes" || Get(tags,"bus")=="yes")) return true;
            railStopAreas.Add(members.Select(StopKey).ToArray());
            return true;
        }
        void MapRelation(long id,OsmMember[] members,Dictionary<string,string> tags) {
            if(transit.Relation(id,members,tags,mapNames==null?null:mapNames[fileIndex],drivingSide=="left")) { RecordRelation(Record.Relation,id,members,tags); return; }
            if(Get(tags,"type")=="connectivity") {
                var connections=LaneConnections.Parse(Get(tags,"connectivity"));
                if(connections!=null && members.Any(member=>member.Role=="via" && member.Type==0)) {
                    RecordRelation(Record.Relation,id,members,tags);
                    laneRelations.Add(Tuple.Create(members,connections));
                }
                return;
            }
            if(ReadFerryRelation(id,members,tags) || ReadCameraRelation(id,members,tags) || ReadRailStops(id,members,tags)) return;
            string type=Get(tags,"type");
            if(type!="boundary" && type!="multipolygon") return;
            int level=AdminLevel(tags);
            if(level==0 && Place(tags,EnvironmentTags.Voice(tags))=="" && MapNames.First(tags)=="" &&
                Address(tags)=="" && LandmarkCatalog.Unnamed(tags)=="") return;
            var outer=members.Where(m=>m.Type==1 && (m.Role=="outer" || m.Role=="")).Select(m=>m.Id).ToArray();
            if(outer.Length==0) return;
            RecordRelation(Record.Relation,id,members,tags);
            var inner=members.Where(m=>m.Type==1 && m.Role=="inner").Select(m=>m.Id).ToArray();
            geography.Add(new MapFeature { Id=id,File=fileIndex,Level=level,Outer=outer,Inner=inner,Tags=tags });
            foreach(long way in outer.Concat(inner)) geometry[(fileIndex,way)]=null;
        }
        void CaptureGeometry(long id,long[] refs,Dictionary<string,string> tags) {
            var key=(fileIndex,id);
            int level=AdminLevel(tags);
            if(level>0 && refs.Length>=4 && refs[0]==refs[refs.Length-1])
                geography.Add(new MapFeature { Id=id,File=fileIndex,Level=level,IsWay=true,Outer=new[] {id},Inner=new long[0],Tags=tags });
            else if(!geometry.ContainsKey(key)) return;
            geometry[key]=refs;
            foreach(long node in refs) if(!nodes.ContainsKey(node)) nodes.Add(node,null);
        }
        GeoPoint[][] Rings(int file,long[] members) {
            var links=new Dictionary<long,List<int>>();
            var parts=new long[members.Length][];
            for(int i=0;i<members.Length;i++) {
                long[] part;
                if(!geometry.TryGetValue((file,members[i]),out part) || part==null || part.Length<2) return null;
                parts[i]=part;
                foreach(long end in new[] {part[0],part[part.Length-1]}.Distinct()) {
                    List<int> joined;
                    if(!links.TryGetValue(end,out joined)) links.Add(end,joined=new List<int>());
                    joined.Add(i);
                }
            }
            var used=new bool[parts.Length];
            var rings=new List<GeoPoint[]>();
            for(int i=0;i<parts.Length;i++) {
                if(used[i]) continue;
                var ring=new List<long>(parts[i]);
                used[i]=true;
                while(ring[0]!=ring[ring.Count-1]) {
                    long end=ring[ring.Count-1];
                    int next=links[end].FindIndex(j=>!used[j]);
                    if(next<0) return null;
                    int index=links[end][next];
                    var part=parts[index];
                    used[index]=true;
                    ring.AddRange((part[0]==end ? part : part.Reverse()).Skip(1));
                }
                var points=ring.Select(n=>nodes[n]).ToArray();
                if(points.Length<4 || points.Any(p=>p==null || p==RoadPending)) return null;
                rings.Add(points);
            }
            return rings.ToArray();
        }
        void BuildGeography() {
            var seen=new HashSet<Tuple<string,long>>();
            int previousFile=-1;
            foreach(var feature in geography) {
                if(previousFile!=feature.File) { EndRegion(); previousFile=feature.File; }
                string type=feature.IsWay ? "way" : "relation";
                var key=Tuple.Create(type,feature.Id);
                if(seen.Contains(key)) continue;
                var outer=Rings(feature.File,feature.Outer);
                var inner=Rings(feature.File,feature.Inner);
                if(outer==null || inner==null) continue;
                seen.Add(key);
                if(feature.Level>0) {
                    string code=Get(feature.Tags,"ISO3166-1:alpha2");
                    if(code=="") code=Get(feature.Tags,"ISO3166-1");
                    if(code=="") code=Get(feature.Tags,"ISO3166-2").Split('-')[0];
                    bool gameOverride=CountryAccess.GameRussianRegion(Get(feature.Tags,"ISO3166-2"));
                    world.Administration.Add(new AdministrativeArea(Name(feature.Tags),feature.Level,outer,inner,gameOverride ? "RU" : code.Length==2 ? code : "",gameOverride));
                    continue;
                }
                var ring=outer.OrderByDescending(p=>p.Length).First();
                var voice=EnvironmentTags.Voice(feature.Tags);
                string place=Place(feature.Tags,voice),address=Address(feature.Tags),searchName=MapNames.First(feature.Tags);
                if(searchName=="" && place=="") searchName=LandmarkCatalog.Unnamed(feature.Tags);
                var spot=new Spot { X=ring.Take(ring.Length-1).Average(p=>p.X),Y=ring.Take(ring.Length-1).Average(p=>p.Y),
                    Name=searchName=="" ? place : searchName,Voice=voice,Address=address,Street=Street(feature.Tags),Tags=feature.Tags,
                    OsmId=feature.Id,OsmType=type,MapSource=mapNames[feature.File],Level=RoadTags.Layer(feature.Tags),HasLevel=Get(feature.Tags,"layer")!="" };
                world.ImportPlace(spot,place!="",searchName!="");
                if(address!="") world.AddAddress(spot);
            }
        }
    }
}
