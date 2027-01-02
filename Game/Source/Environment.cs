using System;
using System.Collections.Generic;
using System.Linq;

namespace AudioDrive {
    enum Surrounding { Countryside, Village, Residential, Urban, Motorway, Woodland, Industrial, Waterfront }
    enum PlaceVoice { None, Church, School, Bank, Atm, Factory, Shop, Market, Cafe, Station, Fuel, Park, Farm, Water, Works, Sport, Clinic, Airport }

    static class EnvironmentTags {
        static string Get(Dictionary<string,string> tags,string key) {
            string value;
            return tags!=null && tags.TryGetValue(key,out value) ? value : "";
        }
        public static bool IsMotorway(Dictionary<string,string> tags) {
            string highway=Get(tags,"highway");
            return highway=="motorway" || highway=="motorway_link" || highway=="trunk" || highway=="trunk_link";
        }
        public static bool IsResidentialStreet(Dictionary<string,string> tags) {
            string highway=Get(tags,"highway");
            return highway=="residential" || highway=="living_street";
        }
        public static PlaceVoice Voice(Dictionary<string,string> tags) {
            if(tags==null || Get(tags,"disused")=="yes" || Get(tags,"abandoned")=="yes" || Get(tags,"indoor")=="yes") return PlaceVoice.None;
            string amenity=Get(tags,"amenity"), building=Get(tags,"building"), leisure=Get(tags,"leisure");
            string land=Get(tags,"landuse"), natural=Get(tags,"natural"), manMade=Get(tags,"man_made");
            if(Get(tags,"aeroway")=="terminal") return PlaceVoice.Airport;
            if(building=="church" || building=="cathedral" || building=="chapel" ||
                (amenity=="place_of_worship" && Get(tags,"religion")=="christian")) return PlaceVoice.Church;
            switch(amenity) {
                case "school": case "kindergarten": case "college": case "university": return PlaceVoice.School;
                case "bank": case "bank;atm": return PlaceVoice.Bank;
                case "atm": return PlaceVoice.Atm;
                case "marketplace": return PlaceVoice.Market;
                case "cafe": case "restaurant": case "fast_food": case "food_court": case "pub": return PlaceVoice.Cafe;
                case "bus_station": case "ferry_terminal": return PlaceVoice.Station;
                case "fuel": return PlaceVoice.Fuel;
                case "hospital": case "clinic": return PlaceVoice.Clinic;
                case "fountain": return PlaceVoice.Water;
            }
            string shop=Get(tags,"shop");
            if(shop!="" && shop!="no" && shop!="vacant" && shop!="closed") return PlaceVoice.Shop;
            if(building=="school" || building=="kindergarten" || leisure=="playground") return PlaceVoice.School;
            if(manMade=="works" || building=="industrial" || Get(tags,"power")=="plant") return PlaceVoice.Factory;
            if(Get(tags,"railway")=="station" || Get(tags,"railway")=="halt" || Get(tags,"public_transport")=="station") return PlaceVoice.Station;
            switch(leisure) {
                case "park": case "garden": case "nature_reserve": return PlaceVoice.Park;
                case "pitch": case "stadium": case "sports_centre": return PlaceVoice.Sport;
            }
            if(land=="farmyard" || building=="barn" || building=="cowshed" || building=="stable") return PlaceVoice.Farm;
            if(land=="construction" || building=="construction" || Get(tags,"highway")=="construction" || Get(tags,"roadworks")=="yes") return PlaceVoice.Works;
            if(natural=="spring" || natural=="hot_spring" || Get(tags,"waterway")=="waterfall") return PlaceVoice.Water;
            return PlaceVoice.None;
        }
        public static string Label(Surrounding zone) {
            switch(zone) {
                case Surrounding.Village: return GameLanguage.Text("Посёлок","Village");
                case Surrounding.Residential: return GameLanguage.Text("Жилой квартал","Residential area");
                case Surrounding.Urban: return GameLanguage.Text("Городская улица","City street");
                case Surrounding.Motorway: return GameLanguage.Text("Автомагистраль","Motorway");
                case Surrounding.Woodland: return GameLanguage.Text("Лес или парк","Woodland or park");
                case Surrounding.Industrial: return GameLanguage.Text("Промышленная зона","Industrial area");
                case Surrounding.Waterfront: return GameLanguage.Text("У воды","Waterfront");
                default: return GameLanguage.Text("Загородная местность","Countryside");
            }
        }
        public static string Label(PlaceVoice voice) {
            switch(voice) {
                case PlaceVoice.Church: return "Церковь";
                case PlaceVoice.School: return "Учебное заведение";
                case PlaceVoice.Bank: return "Банк";
                case PlaceVoice.Atm: return "Банкомат";
                case PlaceVoice.Factory: return "Промышленное предприятие";
                case PlaceVoice.Shop: return "Магазин";
                case PlaceVoice.Market: return "Рынок";
                case PlaceVoice.Cafe: return "Кафе или ресторан";
                case PlaceVoice.Station: return "Станция";
                case PlaceVoice.Fuel: return "Заправка";
                case PlaceVoice.Park: return "Парк";
                case PlaceVoice.Farm: return "Ферма";
                case PlaceVoice.Water: return "Вода";
                case PlaceVoice.Works: return "Стройка";
                case PlaceVoice.Sport: return "Спортивная площадка";
                case PlaceVoice.Clinic: return "Медицинское учреждение";
                case PlaceVoice.Airport: return "Терминал аэропорта";
                default: return "";
            }
        }
        public static Surrounding? Zone(Dictionary<string,string> tags,out bool linear) {
            linear=false;
            string use=Get(tags,"landuse"), natural=Get(tags,"natural"), water=Get(tags,"waterway");
            if(natural=="water" || use=="reservoir" || natural=="coastline" || water=="river" || water=="canal" || water=="riverbank") {
                linear=natural=="coastline" || water=="river" || water=="canal";
                return Surrounding.Waterfront;
            }
            if(use=="forest" || natural=="wood" || Get(tags,"leisure")=="park") return Surrounding.Woodland;
            if(use=="industrial" || use=="quarry" || use=="construction") return Surrounding.Industrial;
            if(use=="commercial" || use=="retail") return Surrounding.Urban;
            if(use=="residential") return Surrounding.Residential;
            if(use=="farmland" || use=="meadow" || use=="farmyard" || use=="orchard") return Surrounding.Countryside;
            return null;
        }
        public static double Settlement(Dictionary<string,string> tags,out Surrounding zone) {
            zone=Surrounding.Village;
            switch(Get(tags,"place")) {
                case "hamlet": return 210;
                case "village": return 440;
                case "town": zone=Surrounding.Residential; return 850;
                case "suburb": zone=Surrounding.Residential; return 550;
                case "city": zone=Surrounding.Urban; return 1500;
                default: return 0;
            }
        }
    }

    sealed class AcousticMap {
        sealed class Area {
            public GeoPoint[] Points;
            // Small polygons live in the spatial file, independently of
            // the world snapshot. Only X and Y are used by that file.
            [NonSerialized] internal (double X,double Y)[] Coordinates;
            internal int Count => Coordinates?.Length??Points.Length;
            internal (double X,double Y) Vertex(int i) =>
                Coordinates!=null ? Coordinates[i] : (Points[i].X,Points[i].Y);
            public double Left,Right,Bottom,Top,Radius;
            public Surrounding Kind;
            public bool Linear;
            public int Rank {
                get {
                    if(Radius>0) return Kind==Surrounding.Village ? 2 : 1;
                    switch(Kind) {
                        case Surrounding.Waterfront: return 8;
                        case Surrounding.Industrial: return 7;
                        case Surrounding.Woodland: return 6;
                        case Surrounding.Urban: return 5;
                        case Surrounding.Residential: return 4;
                        default: return 3;
                    }
                }
            }
            public bool Covers(double x,double y) {
                if(x<Left || x>Right || y<Bottom || y>Top) return false;
                if(Count==0) return false;
                var previous=Vertex(0);
                if(Radius>0) return Square(x-previous.X,y-previous.Y)<Radius*Radius;
                bool inside=false,water=Kind==Surrounding.Waterfront;
                for(int i=1;i<Count;i++) {
                    var a=previous; var b=Vertex(i);
                    previous=b;
                    if(!Linear && (a.Y>y)!=(b.Y>y) && x<(b.X-a.X)*(y-a.Y)/(b.Y-a.Y)+a.X) inside=!inside;
                    if(!water) continue;
                    double dx=b.X-a.X,dy=b.Y-a.Y,length=Square(dx,dy);
                    if(length<0.01) continue;
                    double t=Math.Max(0,Math.Min(1,((x-a.X)*dx+(y-a.Y)*dy)/length));
                    if(Square(x-a.X-t*dx,y-a.Y-t*dy)<=45*45) return true;
                }
                return inside;
            }
            static double Square(double x,double y) { return x*x+y*y; }
        }
        Dictionary<long,List<Area>> cells=new Dictionary<long,List<Area>>(World.GridComparer);
        readonly List<Area> large=new List<Area>();
        SpatialCellStore<Area> disk;
        internal void UseDisk(string path,bool build) {
            if(build) SpatialCellStore<Area>.Save(path,cells,(w,a)=>{
                w.Write(a.Left); w.Write(a.Right); w.Write(a.Bottom); w.Write(a.Top); w.Write(a.Radius);
                w.Write((int)a.Kind); w.Write(a.Linear); w.Write(a.Count);
                for(int i=0;i<a.Count;i++) {
                    var point=a.Vertex(i);
                    w.Write(point.X); w.Write(point.Y);
                }
            });
            disk=new SpatialCellStore<Area>(path,r=>{
                var area=new Area {Left=r.ReadDouble(),Right=r.ReadDouble(),Bottom=r.ReadDouble(),Top=r.ReadDouble(),
                    Radius=r.ReadDouble(),Kind=(Surrounding)r.ReadInt32(),Linear=r.ReadBoolean()};
                int count=r.ReadInt32();
                if(count<0 || count>10000000) throw new System.IO.InvalidDataException("Acoustic cache polygon");
                area.Coordinates=new (double,double)[count];
                for(int i=0;i<count;i++) area.Coordinates[i]=(r.ReadDouble(),r.ReadDouble());
                return area;
            },optional:true);
            cells=new Dictionary<long,List<Area>>(World.GridComparer);
        }
        static int Cell(double value) { return (int)Math.Floor(value/480); }

        public void AddSettlement(Spot point,Surrounding kind,double radius) {
            Add(new Area { Points=new[] {point},Radius=radius,Kind=kind,
                Left=point.X-radius,Right=point.X+radius,Bottom=point.Y-radius,Top=point.Y+radius });
        }
        public void AddArea(GeoPoint[] polygon,Surrounding kind,bool linear) =>
            AddPolygon(new Area {Points=polygon,Kind=kind,Linear=linear});
        internal bool TryAddSpatialArea((double X,double Y)[] coordinates,Surrounding kind,bool linear) =>
            AddPolygon(new Area {Coordinates=coordinates,Kind=kind,Linear=linear});
        bool AddPolygon(Area area) {
            if(area.Count<(area.Linear ? 2 : 4)) return true;
            double margin=area.Kind==Surrounding.Waterfront ? 45 : 0;
            var first=area.Vertex(0);
            double left=first.X,right=first.X,bottom=first.Y,top=first.Y;
            for(int i=1;i<area.Count;i++) {
                var point=area.Vertex(i);
                left=Math.Min(left,point.X); right=Math.Max(right,point.X);
                bottom=Math.Min(bottom,point.Y); top=Math.Max(top,point.Y);
            }
            area.Left=left-margin; area.Right=right+margin;
            area.Bottom=bottom-margin; area.Top=top+margin;
            return Add(area);
        }
        bool Add(Area area) {
            int x0=Cell(area.Left),x1=Cell(area.Right),y0=Cell(area.Bottom),y1=Cell(area.Top);
            if((long)(x1-x0+1)*(y1-y0+1)>100) {
                // Large areas are serialized as part of the world itself.
                // Ask the importer to retain their original point references.
                if(area.Coordinates!=null) return false;
                large.Add(area);
                return true;
            }
            for(int x=x0;x<=x1;x++) for(int y=y0;y<=y1;y++) {
                var key=World.GridKey(x,y);
                List<Area> group;
                if(!cells.TryGetValue(key,out group)) cells.Add(key,group=new List<Area>());
                group.Add(area);
            }
            return true;
        }
        public Surrounding Here(double x,double y,bool motorway,bool residentialStreet=false) {
            if(motorway) return Surrounding.Motorway;
            if(Regions!=null) {
                int bestRank=int.MinValue;
                var kind=residentialStreet ? Surrounding.Residential : Surrounding.Countryside;
                foreach(var r in Regions) {
                    var found=r.Map.Acoustics.Local(r.LocalX(x),r.LocalY(y),residentialStreet,out int rank);
                    if(rank>bestRank) { bestRank=rank; kind=found; }
                }
                return kind;
            }
            return Local(x,y,residentialStreet,out _);
        }
        [NonSerialized] internal RegionalMap[] Regions;
        Surrounding Local(double x,double y,bool residentialStreet,out int rank) {
            List<Area> nearby;
            if(disk==null) cells.TryGetValue(World.GridKey(Cell(x),Cell(y)),out nearby);
            else disk.TryGet(World.GridKey(Cell(x),Cell(y)),out nearby,optional:true);
            Area best=null;
            foreach(var area in large) if((best==null || area.Rank>best.Rank) && area.Covers(x,y)) best=area;
            if(nearby!=null) foreach(var area in nearby)
                if((best==null || area.Rank>best.Rank) && area.Covers(x,y)) best=area;
            rank=best?.Rank??int.MinValue;
            if(best!=null && best.Kind==Surrounding.Residential && nearby!=null &&
                nearby.Any(area=>area.Kind==Surrounding.Village && area.Covers(x,y))) return Surrounding.Village;
            return best==null ? (residentialStreet ? Surrounding.Residential : Surrounding.Countryside) : best.Kind;
        }
    }

    sealed class AudiblePlace {
        public readonly Spot Spot;
        public readonly float Gain,Pan,Muffle;
        public readonly bool Loop;
        public AudiblePlace(Spot spot,float gain,float pan,float muffle,bool loop) {
            Spot=spot; Gain=gain; Pan=pan; Muffle=muffle; Loop=loop;
        }
    }
    sealed class EnvironmentFrame {
        public readonly Surrounding Background;
        internal int TrafficSides, OppositeSide;
        internal double TrafficGap;
        internal bool NoTrucks;
        internal void SetTraffic(Road road,int lane,double shoulder) {
            TrafficSides=OppositeSide=0;
            if(road.Ferry!=null || (road.Context&RoadContext.ParkingStructure)!=0) return;
            var rules=road.Rules;
            bool left=road.TrafficSide<0 || road.TrafficSide==0 && rules!=null && rules.FirstLane==1 && rules.Away>0;
            if(Math.Abs(shoulder)>0.56) TrafficSides=shoulder>0 ? 1 : 2;
            else {
                if(road.Back!=null && road.Back.Allowed) TrafficSides=OppositeSide=left ? 2 : 1;
                if(rules!=null && lane>0 && rules.Toward>1) {
                    if(lane>rules.DrivingFirstLane) TrafficSides|=1;
                    if(lane<rules.LastLane) TrafficSides|=2;
                }
            }
            NoTrucks=road.ResidentialStreet || road.Access!=null && road.Access.NoTrucks;
            TrafficGap=road.Motorway ? 2.5 : road.ResidentialStreet ? 19 :
                Background==Surrounding.Urban ? 5 : Background==Surrounding.Residential ||
                Background==Surrounding.Industrial ? 9 : 16;
        }
        public readonly AudiblePlace[] Places;
        public readonly TrackPass Pass;
        public EnvironmentFrame(Surrounding background,AudiblePlace[] places,TrackPass pass=null) {
            Background=background; Places=places; Pass=pass;
        }
    }
    sealed class TrackPass {
        public readonly object Token;
        public readonly TrackKind Kind;
        public readonly float Gain,Pan;
        public TrackPass(object token,TrackKind kind,float gain,float pan) { Token=token; Kind=kind; Gain=gain; Pan=pan; }
    }

    sealed class TrackPasses {
        readonly Random random=new Random();
        double clock,ends,tramNear,trainNear,nextTram,nextTrain;
        object token;
        TrackKind active;

        public TrackPass Sample(AudibleTracks tracks,double x,double y,double heading,double isolation,double elapsed,bool railwayCrossing) {
            clock+=elapsed;
            double tramX,tramY,trainX=0,trainY=0;
            bool tram=tracks.Nearest(TrackKind.Tram,x,y,85,out tramX,out tramY);
            bool train=!railwayCrossing && tracks.Nearest(TrackKind.Railway,x,y,170,out trainX,out trainY);
            tramNear=tram && isolation>=0.2 ? tramNear+elapsed : 0;
            trainNear=train && isolation>=0.2 ? trainNear+elapsed : 0;
            if(clock>=ends || active==TrackKind.Railway && railwayCrossing) active=TrackKind.None;
            if(active==TrackKind.None) {
                if(tramNear>=1.4 && clock>=nextTram) {
                    active=TrackKind.Tram; token=new object(); ends=clock+14; nextTram=clock+32+random.NextDouble()*20;
                } else if(trainNear>=2.4 && clock>=nextTrain) {
                    active=TrackKind.Railway; token=new object(); ends=clock+21; nextTrain=clock+55+random.NextDouble()*35;
                }
            }
            bool isTram=active==TrackKind.Tram;
            if(active==TrackKind.None || !(isTram ? tram : train) || isolation<0.2) return null;
            double dx=isTram ? tramX : trainX,dy=isTram ? tramY : trainY;
            double distance=Math.Sqrt(dx*dx+dy*dy);
            double radius=isTram ? 85 : 170;
            double gain=Math.Pow(1-distance/radius,1.3)*isolation*(isTram ? 0.40 : 0.47);
            double pan=Math.Sin(Math.Atan2(dx,dy)-heading)*Math.Min(0.82,distance/11);
            return new TrackPass(token,active,(float)gain,(float)pan);
        }
    }

    sealed class EnvironmentDirector {
        sealed class Profile {
            public readonly double Radius,Seconds,Gap;
            public readonly float Strength;
            public bool Loop { get { return Seconds==0; } }
            public Profile(double radius,double seconds,double gap,float strength) { Radius=radius; Seconds=seconds; Gap=gap; Strength=strength; }
        }
        static readonly Dictionary<PlaceVoice,Profile> profiles=new Dictionary<PlaceVoice,Profile> {
            {PlaceVoice.Church,new Profile(180,5.0,28,0.85f)}, {PlaceVoice.School,new Profile(90,4.5,18,0.63f)},
            {PlaceVoice.Bank,new Profile(33,2.7,15,0.47f)}, {PlaceVoice.Atm,new Profile(22,1.8,14,0.36f)},
            {PlaceVoice.Factory,new Profile(145,0,0,0.77f)}, {PlaceVoice.Shop,new Profile(48,3.0,9,0.56f)},
            {PlaceVoice.Market,new Profile(100,6.0,16,0.68f)}, {PlaceVoice.Cafe,new Profile(60,4.0,12,0.50f)},
            {PlaceVoice.Station,new Profile(135,5.5,20,0.67f)}, {PlaceVoice.Fuel,new Profile(38,3.1,13,0.50f)},
            {PlaceVoice.Park,new Profile(115,0,0,0.61f)}, {PlaceVoice.Farm,new Profile(130,5.0,18,0.69f)},
            {PlaceVoice.Water,new Profile(105,0,0,0.64f)}, {PlaceVoice.Works,new Profile(125,0,0,0.64f)},
            {PlaceVoice.Sport,new Profile(105,4.4,17,0.60f)}, {PlaceVoice.Clinic,new Profile(37,2.7,16,0.34f)},
            {PlaceVoice.Airport,new Profile(65,5,20,0.48f)}
        };
        readonly HashSet<Spot> visited=new HashSet<Spot>();
        readonly TrackPasses trackPasses=new TrackPasses();
        readonly Dictionary<PlaceVoice,double> readyAt=new Dictionary<PlaceVoice,double>();
        double clock,cueUntil,nextCue;
        Spot intermittent;

        public EnvironmentFrame Sample(World world,double x,double y,double heading,Road road,double elapsed,bool railwayCrossing=false,int lane=0,double shoulder=0) {
            clock+=elapsed;
            if((road.Context&RoadContext.Tunnel)!=0) {intermittent=null;return null;}
            var zone=world.Acoustics.Here(x,y,road.Motorway,road.ResidentialStreet);
            double isolation=(road.Context&RoadContext.ParkingStructure)!=0 ? 0.24 : (road.Context&RoadContext.Covered)!=0 ? 0.48 : 1;
            if(road.Motorway) isolation*=0.36;
            var nearby=world.Around(x,y).Where(p=>p.Voice!=PlaceVoice.None)
                .Select(p=>Evaluate(p,x,y,heading,isolation*(p.Level==RoadLinks.Level(road) ? 1 : 0.19)))
                .Where(p=>p.Gain>0.008f)
                .OrderByDescending(p=>p.Gain).ToArray();
            var playing=nearby.Where(p=>p.Loop).GroupBy(p=>p.Spot.Voice).Select(g=>g.First()).Take(2).ToList();
            if(clock>=cueUntil) intermittent=null;
            if(intermittent==null && clock>=nextCue && isolation>=0.2) {
                var next=nearby.FirstOrDefault(p=>p.Spot.Level==RoadLinks.Level(road) && !p.Loop &&
                    p.Gain>0.39f*profiles[p.Spot.Voice].Strength && !visited.Contains(p.Spot) && Ready(p.Spot.Voice));
                if(next!=null) {
                    intermittent=next.Spot;
                    visited.Add(intermittent);
                    var profile=profiles[intermittent.Voice];
                    cueUntil=clock+profile.Seconds;
                    nextCue=cueUntil+1.0;
                    readyAt[intermittent.Voice]=clock+profile.Gap;
                }
            }
            var eventPosition=nearby.FirstOrDefault(p=>p.Spot==intermittent);
            if(eventPosition!=null) playing.Add(eventPosition);
            var pass=trackPasses.Sample(world.Tracks,x,y,heading,isolation,elapsed,railwayCrossing);
            var frame=new EnvironmentFrame(zone,playing.ToArray(),pass);
            frame.SetTraffic(road,lane,shoulder);
            return frame;
        }
        bool Ready(PlaceVoice kind) {
            double at;
            return !readyAt.TryGetValue(kind,out at) || clock>=at;
        }
        static AudiblePlace Evaluate(Spot spot,double x,double y,double heading,double isolation) {
            var profile=profiles[spot.Voice];
            double dx=spot.X-x,dy=spot.Y-y;
            double distance=Math.Sqrt(dx*dx+dy*dy);
            double ratio=Math.Min(1,Math.Max(0,distance-spot.VoiceRadius)/profile.Radius);
            double angle=Drive.Angle(Math.Atan2(dx,dy)-heading);
            float gain=(float)(profile.Strength*Math.Pow(1-ratio,1.55)*isolation*(Math.Abs(angle)>2.4 ? 0.78 : 1));
            float pan=(float)(Math.Sin(angle)*0.86*Math.Min(1,distance/6));
            return new AudiblePlace(spot,gain,pan,(float)ratio,profile.Loop);
        }
    }
}


