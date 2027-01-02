using System;
using System.Linq;
using System.Collections.Generic;

namespace AudioDrive {
    sealed class TransitSpec {
        internal readonly string Mode;
        readonly Func<string> title,unit;
        internal string Title => title();
        internal string Unit => unit();
        internal readonly int Capacity,Limit,Zone,Warning,Dwell,Factor;
        internal readonly double Accel,Brake;
        internal Cue HornSound {
            get {
                if(Mode=="tram")return Cue.TramBell;
                if(Mode=="subway")return Cue.MetroHorn;
                return Rail?Cue.RailBell:Cue.Horn;
            }
        }
        internal Cue DoorSound(bool opening) {
            if(Mode=="tram")return opening?Cue.TramOpen:Cue.TramClose;
            if(Mode=="subway")return opening?Cue.MetroOpen:Cue.MetroClose;
            if(Rail)return opening?Cue.RailOpen:Cue.RailClose;
            return opening?Cue.TransitOpen:Cue.TransitClose;
        }
        internal Cue PowerSound(bool on) {
            if(!on && Mode=="subway")return Cue.MetroOff;
            if(!on && Mode=="trolleybus")return Cue.TrolleyOff;
            if(!on && Mode=="tram")return Cue.TramOff;
            if(!on)return Mode=="bus"?Cue.BusOff:Mode=="share_taxi"?Cue.DieselOff:Cue.PowerOff;
            switch(Mode) {
                case "bus":return Cue.BusOn;
                case "share_taxi":return Cue.TaxiOn;
                case "tram":return Cue.TramOn;
                case "trolleybus":return Cue.TrolleyOn;
                case "subway":return Cue.MetroOn;
                case "light_rail":return Cue.LightOn;
                case "monorail":return Cue.MonoOn;
                default:throw new InvalidOperationException();
            }
        }
        internal bool Rail {get{return Mode!="bus"&&Mode!="share_taxi"&&Mode!="trolleybus";}}
        TransitSpec(string mode,Func<string> title,Func<string> unit,int capacity,int limit,int zone,int warning,int dwell,int factor,double accel,double brake) {
            Mode=mode; this.title=title; this.unit=unit; Capacity=capacity; Limit=limit; Zone=zone; Warning=warning;
            Dwell=dwell; Factor=factor; Accel=accel; Brake=brake;
        }
        internal static readonly TransitSpec[] All={
            new TransitSpec("bus",()=>GameLanguage.Text("Автобусы","Buses"),()=>GameLanguage.Text("Автобус","Bus"),90,80,8,250,7,115,1.5,2.4),
            new TransitSpec("share_taxi",()=>GameLanguage.Text("Маршрутные такси","Minibuses"),()=>GameLanguage.Text("Маршрутное такси","Minibus"),20,90,5,150,4,100,2,3),
            new TransitSpec("trolleybus",()=>GameLanguage.Text("Троллейбусы","Trolleybuses"),()=>GameLanguage.Text("Троллейбус","Trolleybus"),100,60,8,250,7,125,1.3,2.3),
            new TransitSpec("tram",()=>GameLanguage.Text("Трамваи","Trams"),()=>GameLanguage.Text("Трамвай","Tram"),150,60,10,350,10,135,1.1,1.7),
            new TransitSpec("subway",()=>GameLanguage.Text("Метро","Metro"),()=>GameLanguage.Text("Поезд метро","Metro train"),1200,80,15,700,15,150,1.2,1.5),
            new TransitSpec("light_rail",()=>GameLanguage.Text("Лёгкий рельсовый транспорт","Light rail"),()=>GameLanguage.Text("Скоростной трамвай","Light rail vehicle"),250,90,12,500,12,140,1.2,1.6),
            new TransitSpec("monorail",()=>GameLanguage.Text("Монорельсы","Monorail services"),()=>GameLanguage.Text("Монорельс","Monorail"),300,70,12,500,12,145,1,1.4)
        };
    }
    sealed partial class Drive {
        // Dedicated position for the existing map readers. The parked vehicle never changes.
        Road transitSegment;
        internal bool SingleTrack;
        internal string TrackSide;
        internal void ObserveTransit(World w,TransitPath path,double meters,TransitStop position) {
            int i=path.Segment(meters);
            var a=path.Points[i-1];var b=path.Points[i];
            var from=w.Location.Point(a.Lat,a.Lon);var to=w.Location.Point(b.Lat,b.Lon);
            heading=Math.Atan2(to.X-from.X,to.Y-from.Y);
            if(transitSegment==null||transitSegment.WayId!=path.WayIds[i]||transitSegment.Name!=path.Roads[i]) {
                long id=path.WayIds[i];
                var tags=id==0?null:w.RoadTags(id);
                SingleTrack=tags!=null && MapLocation.Tag(tags,"tracks")=="1";
                TrackSide=tags==null?"":MapLocation.Tag(tags,"driving_side");
                transitSegment=new Road {WayId=id,Name=path.Roads[i],Length=1,To=to,Back=new Road(),
                    Layer=tags==null?0:RoadTags.Layer(tags),HasLayer=tags!=null&&tags.ContainsKey("layer"),
                    Context=(tags==null?0:RoadTags.AlongWay(tags))|
                        (path.Roads[i].StartsWith("Тоннель.",StringComparison.Ordinal)?RoadContext.Tunnel:0)};
            }
            Lane=transitSegment;
            From=w.Location.Point(position.Lat,position.Lon);Offset=Lateral=0;
            Lane.Back.To=From;Lane.Angle=heading;Lane.To=to;
        }
    }
    sealed class TramStreets {
        readonly World world;
        readonly TransitPath path;
        string street, pending;
        double sampleAt, pendingAt;
        internal TramStreets(World world,TransitPath path) { this.world=world; this.path=path; }
        Spot Point(double meters) {
            var point=path.Position(meters);
            return world.Location.Point(point.Lat,point.Lon);
        }
        int Level(double meters) {
            var tags=world.RoadTags(path.WayIds[path.Segment(meters)]);
            if(tags!=null && tags.ContainsKey("layer")) return RoadTags.Layer(tags);
            if(path.Roads[path.Segment(meters)].StartsWith("Тоннель.",StringComparison.Ordinal)) return -1;
            var context=tags==null?0:RoadTags.AlongWay(tags);
            return (context&RoadContext.Tunnel)!=0?-1:RoadTags.Elevated(context)?1:0;
        }
        static bool Named(Road road) {
            return road.Ferry==null && !string.IsNullOrWhiteSpace(road.Name) && road.Name!="Безымянная дорога";
        }
        string Match(double meters) {
            var p=Point(meters); var a=Point(meters-8); var b=Point(meters+8);
            double heading=Math.Atan2(b.X-a.X,b.Y-a.Y), best=24;
            int level=Level(meters);
            string found=null;
            foreach(var from in world.RoadsNear(p.X,p.Y,24)) foreach(var road in from.Roads) {
                if(!Named(road) || RoadLinks.Level(road)!=level || road.Length<=0) continue;
                double angle=Math.Abs(Drive.Angle(road.Angle-heading));
                angle=Math.Min(angle,Math.PI-angle);
                if(angle>.42) continue;
                double dx=road.To.X-from.X,dy=road.To.Y-from.Y;
                double position=Math.Max(0,Math.Min(1,((p.X-from.X)*dx+(p.Y-from.Y)*dy)/(dx*dx+dy*dy)));
                double x=p.X-from.X-position*dx,y=p.Y-from.Y-position*dy;
                double score=Math.Sqrt(x*x+y*y)+angle*12;
                if(score<best) { best=score; found=road.Name; }
            }
            return found;
        }
        internal void Initialize(double meters) {
            street=pending=Match(meters);
            pendingAt=meters;
            sampleAt=meters+10;
        }
        internal string Update(double meters) {
            if(meters<sampleAt) return null;
            sampleAt=meters+10;
            var match=Match(meters);
            if(match!=pending) { pending=match; pendingAt=meters; }
            if(street==match || meters-pendingAt<(match==null?55:20)) return null;
            street=match;
            return street;
        }
        internal string Describe() {
            return street==null?GameLanguage.Text("Рельсовый путь. Улица не определена.","On the tracks. Street name unavailable."):GameLanguage.Text("Рельсовый путь. Улица — ","Rail track. Street: ")+street+".";
        }
        static double Cross(double ax,double ay,double bx,double by) { return ax*by-ay*bx; }
        internal string Junction(double meters) {
            double end=Math.Min(path.Length,meters+1000);
            double nearest=double.PositiveInfinity;
            string name=null;
            for(double start=meters;start<end;) {
                int segment=path.Segment(start);
                double stop=Math.Min(end,Math.Min(start+100,path.Meters[segment]));
                var a=Point(start); var b=Point(stop);
                double dx=b.X-a.X,dy=b.Y-a.Y;
                int level=Level(start);
                foreach(var from in world.RoadsNear((a.X+b.X)/2,(a.Y+b.Y)/2,Math.Sqrt(dx*dx+dy*dy)/2+3))
                    foreach(var road in from.Roads) {
                        if(!Named(road) || road.Name==street || RoadLinks.Level(road)!=level) continue;
                        double rx=road.To.X-from.X,ry=road.To.Y-from.Y;
                        double cross=Cross(dx,dy,rx,ry);
                        if(Math.Abs(cross)<.32*Math.Sqrt((dx*dx+dy*dy)*(rx*rx+ry*ry))) continue;
                        if(cross==0) continue;
                        double x=from.X-a.X,y=from.Y-a.Y;
                        double t=Cross(x,y,rx,ry)/cross,u=Cross(x,y,dx,dy)/cross;
                        double distance=start+(stop-start)*t-meters;
                        if(t<0 || t>1 || u<0 || u>1 || distance<2 || distance>=nearest) continue;
                        nearest=distance; name=road.Name;
                    }
                if(name!=null) break;
                start=stop;
            }
            return name==null?GameLanguage.Text("В ближайшем километре пересечение с именованной улицей не найдено.","No intersection with a named street in the next kilometer."):
                GameLanguage.Text("Через ","In ")+GameLanguage.Meters(nearest,shortRussian:true)+GameLanguage.Text(" пересечение. Улица — ",", intersection with ")+name+".";
        }
    }
    sealed class TransitPath {
        internal readonly List<TransitStop> Points=new List<TransitStop>();
        internal readonly List<double> Meters=new List<double>();
        internal double[] At;
        internal readonly List<int> Limits=new List<int>(),Lanes=new List<int>();
        internal readonly List<long> WayIds=new List<long>();
        internal readonly List<string> Roads=new List<string>();
        internal int Segment(double distance) {
            int pos=Meters.BinarySearch(distance);
            return Math.Min(Points.Count-1,Math.Max(1,pos>=0?pos+1:~pos));
        }
        internal float[] Side;
        internal double Seconds;
        internal double Length {get{return Meters.Count==0?0:Meters.Last();}}
        internal void Add(TransitStop p,int limit=0,int lanes=1,string road="",long wayId=0) {
            double gap=Points.Count==0?0:Points.Last().Distance(p.Lat,p.Lon);
            if(Points.Count>0 && gap<0.05) return;
            Meters.Add(Length+gap); Points.Add(p); Limits.Add(limit);Lanes.Add(Math.Max(1,lanes));Roads.Add(road??"");WayIds.Add(wayId);
        }
        internal float TramCurve(double distance,TransitStop centre) {
            // Compare two 14 m chords so densely sampled track does not mask a bend.
            if(Points.Count<3 || distance<1 || Length-distance<1)return 0;
            var before=Position(distance-14);
            var after=Position(distance+14);
            double scale=Math.Cos(centre.Lat*Math.PI/180);
            double incoming=Math.Atan2((centre.Lon-before.Lon)*scale,centre.Lat-before.Lat);
            double outgoing=Math.Atan2((after.Lon-centre.Lon)*scale,after.Lat-centre.Lat);
            double degrees=Math.Abs(Drive.Angle(outgoing-incoming))*180/Math.PI;
            return (float)Math.Min(1,Math.Max(0,(degrees-6)/15));
        }
        internal TransitStop Position(double distance) {
            int i=Meters.BinarySearch(distance);
            if(i>=0)return Points[i];
            i=~i;
            if(i==0)return Points[0];
            if(i>=Points.Count)return Points.Last();
            var a=Points[i-1]; var b=Points[i];
            double t=(distance-Meters[i-1])/(Meters[i]-Meters[i-1]);
            return new TransitStop {Lat=a.Lat+t*(b.Lat-a.Lat),Lon=a.Lon+t*(b.Lon-a.Lon)};
        }
        internal static TransitPath RoadTrip(World w,TransitStop a,TransitStop b,bool shortest=false) {
            var path=new TransitPath();
            var start=RoutePlan.StartAt(w,w.Location.Point(a.Lat,a.Lon));
            var dest=RoutePlan.StartAt(w,w.Location.Point(b.Lat,b.Lon));
            if(start==null||dest==null)return null;
            var r=dest.Item1;
            double t=dest.Item2/Math.Max(0.01,r.Length);
            var aim=new Spot {X=r.Back.To.X+(r.To.X-r.Back.To.X)*t,Y=r.Back.To.Y+(r.To.Y-r.Back.To.Y)*t};
            var plan=RoutePlan.Build(w,start.Item1,start.Item2,aim,mode:shortest?RouteMode.Shortest:RouteMode.Fastest,avoidFerries:true);
            if(plan==null||plan.Roads.Any(x=>x.Ferry!=null))return null;
            path.Add(a);
            foreach(var edge in plan.Roads.Take(Math.Max(0,plan.Roads.Length-1))) {
                var geo=w.Location.Geographic(edge.To.X,edge.To.Y);
                path.Add(new TransitStop {Lat=geo.Item1,Lon=geo.Item2},
                    edge.Rules==null||edge.Rules.Standard.Kph>350?0:(int)edge.Rules.Standard.Kph,
                    edge.Rules==null?1:edge.Rules.Toward,edge.Name,edge.WayId);
            }
            path.Add(b,r.Rules==null||r.Rules.Standard.Kph>350?0:(int)r.Rules.Standard.Kph,r.Rules==null?1:r.Rules.Toward,r.Name,r.WayId);
            path.Seconds=Math.Max(plan.EstimatedSeconds,path.Length/25);
            return path;
        }
        static TransitStop Vertex(int[] p,int i) {return new TransitStop {Lat=p[i]/1e7,Lon=p[i+1]/1e7};}
        internal static TransitPath Build(World w,TransitLine line,TransitSpec spec,bool shortest=false) {
            if(line.MissingStops || line.Calls.Length<2)return null;
            var path=new TransitPath();
            var first=line.Calls[0].Stop;
            if(line.Ways.Length==0) {
                if(spec.Rail)return null;
                for(int j=1;j<line.Calls.Length;j++) {
                    var leg=RoadTrip(w,line.Calls[j-1].Stop,line.Calls[j].Stop,shortest);
                    if(leg==null)return null;
                    for(int q=0;q<leg.Points.Count;q++)path.Add(leg.Points[q],leg.Limits[q],leg.Lanes[q],leg.Roads[q],leg.WayIds[q]);
                }
            } else {
                if(line.MissingWays)return null;
                for(int i=0;i<line.Ways.Length;i++) {
                    var xy=w.Transit.Geometry[line.Ways[i]];
                    var prev=path.Points.LastOrDefault()??first;
                    var a=Vertex(xy,0); var b=Vertex(xy,xy.Length-2);
                    bool rev=line.Roles[i]=="backward"||line.Roles[i]!="forward"&&prev.Distance(a.Lat,a.Lon)>prev.Distance(b.Lat,b.Lon);
                    var head=rev?b:a;
                    if(i>0&&prev.Distance(head.Lat,head.Lon)>1) {
                        if(spec.Rail)return null;
                        var leg=RoadTrip(w,prev,head);
                        if(leg==null)return null;
                        for(int q=0;q<leg.Points.Count;q++)path.Add(leg.Points[q],leg.Limits[q],leg.Lanes[q],leg.Roads[q],leg.WayIds[q]);
                    }
                    TransitSection section;
                    if(!w.Transit.Sections.TryGetValue(line.Ways[i],out section))section=new TransitSection();
                    for(int k=0;k<xy.Length;k+=2)path.Add(Vertex(xy,rev?xy.Length-2-k:k),
                        rev?section.Backward:section.Forward,rev?section.BackwardLanes:section.ForwardLanes,
                        (section.Tunnel?"Тоннель. ":"")+section.Name,line.Ways[i]);
                }
            }
            if(path.Project(line))return path;
            // A number of older relations order their way members from the far terminus.
            var reversed=new TransitPath();
            for(int i=path.Points.Count-1;i>=0;i--) {
                int k=Math.Min(i+1,path.Points.Count-1);
                reversed.Add(path.Points[i],path.Limits[k],path.Lanes[k],path.Roads[k],path.WayIds[k]);
            }
            return reversed.Project(line)?reversed:null;
        }
        internal bool Project(TransitLine line) {
            if(Points.Count<2)return false;
            At=new double[line.Calls.Length]; Side=new float[At.Length];
            int cursor=1;
            for(int j=0;j<At.Length;j++) {
                var call=line.Calls[j]; var p=call.Stop;
                double scale=Math.Cos(p.Lat*Math.PI/180),best=double.MaxValue;
                for(int i=cursor;i<Points.Count;i++) {
                    var a=Points[i-1];var b=Points[i];
                    double x=(b.Lon-a.Lon)*scale,y=b.Lat-a.Lat;
                    double t=Math.Max(0,Math.Min(1,((p.Lon-a.Lon)*scale*x+(p.Lat-a.Lat)*y)/Math.Max(1e-20,x*x+y*y)));
                    double pos=Meters[i-1]+t*(Meters[i]-Meters[i-1]);
                    if(j>0&&pos<At[j-1]+2)continue;
                    if(best<70&&pos>At[j]+175)break;
                    double gap=p.Distance(a.Lat+t*y,a.Lon+t*(b.Lon-a.Lon));
                    if(gap>=best || best<40&&pos>At[j]+60)continue;
                    cursor=i;best=gap;At[j]=pos;
                    var platform=call.Platform??p;
                    double cross=x*(platform.Lat-a.Lat)-y*(platform.Lon-a.Lon)*scale;
                    Side[j]=Math.Abs(cross)<1e-12?(line.LeftTraffic?-1:1):cross>0?-1:1;
                }
                if(best>350)return false;
            }
            return At.Last()-At[0]>10;
        }
    }
    // A road service keeps its scheduled stops even when the driver takes a detour.
    sealed class TransitRoad {
        readonly World world;
        readonly TransitRun job;
        readonly TransitPath path;
        readonly TransitSpec spec;
        internal readonly Drive Car;
        int target=-1;
        double left,atTravel;
        internal int Shift,Turn;
        internal bool Detached {get{return Car.OffRoute || (job.Index>0 && !job.Doors && Car.Route==null && target==job.Index);}}
        internal double Remaining {get{return left-(Car.Travel-atTravel);}}
        internal int Lanes {get{return Math.Max(1,Car.Lane.Rules.Toward);}}
        internal int Limit {get{return (int)Math.Min(spec.Limit,Car.SpeedLimit.Kph);}}
        internal bool AtCurb {get{return Car.AtServiceCurb;}}
        internal TransitStop Position() {
            var geo=world.Location.Geographic(Car.X,Car.Y);
            return new TransitStop {Lat=geo.Item1,Lon=geo.Item2};
        }
        Spot Point(double meters) {
            var p=path.Position(meters);
            return world.Location.Point(p.Lat,p.Lon);
        }
        static int Level(Dictionary<string,string> tags) {
            if(tags==null)return 0;
            if(tags.ContainsKey("layer"))return RoadTags.Layer(tags);
            var context=RoadTags.AlongWay(tags);
            return (context&RoadContext.Tunnel)!=0?-1:RoadTags.Elevated(context)?1:0;
        }
        double Bearing(double meters) {
            var a=Point(meters);
            var b=Point(Math.Min(path.Length,meters+3));
            return Math.Atan2(b.X-a.X,b.Y-a.Y);
        }
        // Restore bus-only links from this relation without opening them to private cars.
        readonly Dictionary<int,Road> dedicated=new Dictionary<int,Road>();
        void LoadServiceLinks() {
            var vertices=new Dictionary<Tuple<double,double>,Spot>();
            Func<int,Spot> vertex=k=>{
                var p=path.Points[k];
                var key=Tuple.Create(p.Lat,p.Lon);
                Spot found;
                if(vertices.TryGetValue(key,out found))return found;
                var point=world.Location.Point(p.Lat,p.Lon);
                found=world.RoadsNear(point.X,point.Y,2).FirstOrDefault(q=>
                    Math.Abs(q.X-point.X)<.05 && Math.Abs(q.Y-point.Y)<.05);
                return vertices[key]=found??point;
            };
            foreach(var group in Enumerable.Range(1,path.Points.Count-1).GroupBy(i=>path.WayIds[i])) {
                if(group.Key==0)continue;
                var tags=world.RoadTags(group.Key);
                if(tags==null)continue;
                string road=MapLocation.Tag(tags,"highway");
                string use=MapLocation.Tag(tags,"bus");
                if(use=="")use=MapLocation.Tag(tags,"psv");
                if(road=="" || use=="no" || MapLocation.Tag(tags,"smoothness")=="impassable")continue;
                if(road!="busway" && !(RoadAccess.Restricted(RoadAccess.Access(tags)) &&
                    (use=="yes" || use=="designated" || use=="permissive")))continue;
                foreach(int k in group) {
                    var a=vertex(k-1);var b=vertex(k);
                    var from=new Spot {X=a.X,Y=a.Y};
                    var to=new Spot {X=b.X,Y=b.Y,Control=b.Control,Impact=b.Impact};
                    var rule=new LaneRule(path.Lanes[k],path.Lanes[k],0,0,
                        new SpeedRule(path.Limits[k]>0?path.Limits[k]:50,path.Limits[k]>0?SpeedSource.Mapped:SpeedSource.Estimated),first:1);
                    MapImport.Connect(from,to,path.Roads[k],MapLocation.Tag(tags,"surface"),1,path.Lanes[k]*1.65,group.Key,
                        RoadTags.AlongWay(tags),traffic:new WayTraffic(rule,rule),layer:RoadTags.Layer(tags));
                    if(from.Roads.Count==0)continue;
                    var edge=from.Roads[0];
                    edge.To=b;edge.Back.To=a;
                    List<Road> links;
                    if(!Car.ServiceLinks.TryGetValue(a,out links))Car.ServiceLinks[a]=links=new List<Road>();
                    var same=links.Find(r=>r.To==b && r.WayId==edge.WayId);
                    if(same==null)links.Add(edge);
                    dedicated[k]=same??edge;
                }
            }
        }
        internal TransitRoad(World w,TransitRun run,TransitPath line,TransitSpec type,Drive drive) {
            world=w;job=run;path=line;spec=type;Car=drive;
            double distance=Math.Max(0,Math.Min(path.Length,job.Distance));
            var start=job.RoadSaved ? w.Location.Point(job.RoadLat,job.RoadLon) : Point(distance);
            var tags=w.RoadTags(job.RoadSaved?job.RoadWay:path.WayIds[path.Segment(distance)]);
            start.Level=Level(tags);
            var match=RoutePlan.ServiceStart(w,start,job.RoadSaved?job.RoadWay:path.WayIds[path.Segment(distance)],
                job.RoadSaved?job.RoadAngle:Bearing(distance));
            Car.ServiceLinks=new Dictionary<Spot,List<Road>>();
            LoadServiceLinks();
            Road link;
            if(dedicated.TryGetValue(path.Segment(distance),out link) && (!job.RoadSaved || job.RoadWay==link.WayId)) {
                double offset=(start.X-link.Back.To.X)*Math.Sin(link.Angle)+(start.Y-link.Back.To.Y)*Math.Cos(link.Angle);
                match=Tuple.Create(link,offset);
            }
            if(match==null) return;
            Car.SetStart(match.Item1,match.Item2);
            Car.Service=type;
            Car.ServiceSide=Math.Sign(path.Side[job.Index]);
            Car.RestoreServiceLane(job.RoadSaved && job.Index>0?job.Lane:0);
            Car.Speed=job.Speed;
            if(job.Index==0 || job.Doors || job.Finished) {
                target=job.Index;
                left=path.At[target]-distance;
            } else Plan(job.RoadDetour);
            Save();
        }
        internal bool Available {get{return Car.Service!=null;}}
        RoutePlan Scheduled(double cursor,double end) {
            var road=Car.Lane;
            double offset=Car.Offset;
            var turns=Car.Turns;
            var edges=new List<Road>();
            var goal=Point(end);
            // Walk only connected legal edges. Check both the way ID and geometry
            // so that parallel roads and different levels do not become junctions.
            for(int i=0;i<10000;i++) {
                edges.Add(road);
                double along=(goal.X-road.Back.To.X)*Math.Sin(road.Angle)+(goal.Y-road.Back.To.Y)*Math.Cos(road.Angle);
                double cross=(goal.X-road.Back.To.X)*Math.Cos(road.Angle)-(goal.Y-road.Back.To.Y)*Math.Sin(road.Angle);
                if(Math.Abs(cross)<2 && along>=offset-.05 && along<=road.Length+.05 && Math.Abs(cursor+along-offset-end)<12)
                    return RoutePlan.ServicePlan(goal,edges,Math.Max(offset,Math.Min(road.Length,along)),Car.Offset,turns);
                cursor+=road.Length-offset;
                if(cursor>=end+.1)return null;
                int pos=path.Segment(cursor);
                int best=-1;
                double error=16;
                for(int k=Math.Max(0,pos-3);k<=Math.Min(path.Points.Count-1,pos+3);k++) {
                    var p=Point(path.Meters[k]);
                    double gap=Math.Abs(road.To.X-p.X)+Math.Abs(road.To.Y-p.Y);
                    if(gap<error && Math.Abs(cursor-path.Meters[k])<12){best=k;error=gap;}
                }
                if(best>=0 && error<2)cursor=path.Meters[best];
                if(cursor>=end)return null;
                double angle=Bearing(cursor);
                long way=path.WayIds[path.Segment(cursor)];
                var next=Car.ServiceExits(road.To).Where(r=>r!=road.Back && r.Ferry==null && (way==0||r.WayId==way) &&
                    RoadLinks.Legal(road,r) && turns.Advance(road,r)!=null && Math.Abs(Drive.Angle(r.Angle-angle))<.6)
                    .OrderBy(r=>Math.Abs(Drive.Angle(r.Angle-angle))).FirstOrDefault();
                if(next==null)return null;
                turns=turns.Advance(road,next);road=next;offset=0;
            }
            return null;
        }
        internal bool Plan(bool detour) {
            target=job.Index;
            Car.ServiceSide=Math.Sign(path.Side[target]);
            double end=path.At[target];
            var plan=detour?null:Scheduled(job.Distance,end);
            job.RoadDetour=plan==null;
            if(plan==null && dedicated.ContainsKey(path.Segment(end))) {
                // Rejoin the public line at the entry of the dedicated section.
                int first=path.Segment(end);
                while(first>1 && dedicated.ContainsKey(first-1))first--;
                Road entrance=dedicated[first];
                var join=entrance.Back.To;
                var approach=RoutePlan.Build(world,Car.Lane,Car.Offset,join,Car.Turns,Car.PhysicalLane,
                    mode:job.Shortest?RouteMode.Shortest:RouteMode.Fastest,maxSpeed:spec.Limit,avoidFerries:true);
                if(approach!=null && approach.Roads.Last().To==join &&
                    Math.Abs(approach.DestinationOffset-approach.Roads.Last().Length)<.2) {
                    var edges=approach.Roads.ToList();
                    var state=approach.ArrivalTurns;
                    for(int k=first;k<=path.Segment(end);k++) {
                        var edge=dedicated[k];
                        if(!RoadLinks.Legal(edges.Last(),edge)) {state=null;break;}
                        state=state.Advance(edges.Last(),edge);
                        if(state==null)break;
                        edges.Add(edge);
                    }
                    if(state!=null) {
                        var last=edges.Last();
                        double offset=Math.Max(0,Math.Min(last.Length,end-path.Meters[path.Segment(end)-1]));
                        plan=RoutePlan.ServicePlan(Point(end),edges,offset,approach.Roads[0]==Car.Lane?Car.Offset:Car.Lane.Length-Car.Offset,state);
                    }
                }
            }
            if(plan==null && !dedicated.ContainsKey(path.Segment(end))) {
                var goal=Point(end);
                var tags=world.RoadTags(path.WayIds[path.Segment(end)]);
                goal.Level=Level(tags);
                plan=RoutePlan.Build(world,Car.Lane,Car.Offset,goal,Car.Turns,Car.PhysicalLane,
                    mode:job.Shortest?RouteMode.Shortest:RouteMode.Fastest,maxSpeed:spec.Limit,avoidFerries:true);
            }
            Car.SetRoute(plan);
            atTravel=Car.Travel;
            left=plan==null?double.PositiveInfinity:plan.Meters;
            if(plan==null){job.Auto=false;return false;}
            return true;
        }
        internal bool EnsureLeg() {
            if(target==job.Index)return true;
            job.RoadDetour=false;
            return Plan(false);
        }
        internal void Save() {
            var geo=world.Location.Geographic(Car.From.X+Math.Sin(Car.Lane.Angle)*Car.Offset,
                Car.From.Y+Math.Cos(Car.Lane.Angle)*Car.Offset);
            job.RoadLat=geo.Item1;job.RoadLon=geo.Item2;job.RoadWay=Car.Lane.WayId;
            job.RoadSaved=true;job.RoadAngle=Car.Lane.Angle;
            job.Speed=Car.Speed;job.Lane=Math.Max(1,Car.DirectionLaneNumber);
            if(Car.OffRoute)job.RoadDetour=true;
        }
        internal bool Step(double dt,bool gas,bool brake,int level) {
            if(job.Index==0)return AtCurb;
            if(job.DoorLock>0){job.DoorLock=Math.Max(0,job.DoorLock-dt);return false;}
            bool auto=job.Auto && !(level==0 && job.Notified && !job.Passing);
            if(!auto)Car.StopAutopilot();
            else if(!Car.AutopilotActive && !Car.Arrived && Car.EnableAutopilot()!=null)job.Auto=false;
            if(auto && Car.Arrived && !AtCurb && !Car.ChangingLane)
                Shift=Math.Sign(Car.ServiceCurb-Car.PhysicalLane);
            double before=Car.Travel;
            Car.PublicService=true;
            Car.Tick(dt,gas,brake,false,Shift,Turn);
            Shift=Turn=0;
            if(Car.AutopilotNotice!=null && !Car.Arrived)job.Auto=false;
            if(Car.Arrived && Car.SteeringRejected!=0)job.Auto=false;
            if(!Detached) {
                job.Distance=job.RoadDetour?Math.Min(path.At[target],job.Distance+Car.Travel-before):path.At[target]-Remaining;
                if(Car.Arrived) {left=0;atTravel=Car.Travel;job.Distance=path.At[target];}
            }
            Save();
            return !Detached && !job.Passing && Car.Speed==0 && Math.Abs(Remaining)<=spec.Zone && AtCurb;
        }
    }

    sealed partial class Drive {
        internal Dictionary<Spot,List<Road>> ServiceLinks;
        internal IEnumerable<Road> ServiceExits(Spot point) {
            List<Road> extra;
            if(ServiceLinks!=null && ServiceLinks.TryGetValue(point,out extra))return point.Roads.Concat(extra);
            return point.Roads;
        }
        internal TransitSpec Service;
        internal int ServiceSide;
        bool DedicatedEntry(Road from,Road to) {
            List<Road> links;
            return ServiceLinks!=null && ServiceLinks.TryGetValue(from.To,out links) && links.Contains(to) &&
                LaneConnections.Between(from,to)==null && !Enumerable.Range(from.Rules.DrivingFirstLane,from.Rules.Toward)
                    .Any(n=>AutopilotTransitionAllows(from,to,n,true));
        }
        int EntryLane(Road from,Road to) {
            bool left=BranchSide(from,to)<0;
            for(int i=0;i<from.Rules.Toward;i++) {
                int lane=left?from.Rules.DrivingFirstLane+i:from.Rules.LastLane-i;
                if(PermittedLane(from,lane,true) && from.Rules.FlowAt(lane)==LaneFlow.WithTraffic)return lane;
            }
            return -1;
        }
        internal int ServiceCurb {get{return CurbFor(Lane);}}
        internal int CurbFor(Road road) {
                var rules=road.Rules;
                if(rules.Toward<=1)return rules.DrivingFirstLane;
                for(int n=0;n<rules.Toward;n++) {
                    int lane=ServiceSide<0?rules.FirstLane+n:rules.LastLane-n;
                    if(PermittedLane(road,lane,true))return lane;
                }
                return rules.DrivingFirstLane;
        }
        internal bool AtServiceCurb {get{return !OnShoulder && !ChangingLane && (Lane.Rules.Toward<=1 || PhysicalLane==ServiceCurb);}}
        internal void RestoreServiceLane(int number) {
            if(Lane.Rules.Toward<=1)return;
            int lane=number>0?Lane.Rules.FirstLane+number-1:ServiceCurb;
            if(lane<Lane.Rules.FirstLane || lane>Lane.Rules.LastLane || !PermittedLane(Lane,lane,true))return;
            selectedLane=lane;Lateral=Lane.Rules.Center(lane,Lane.HalfWidth);
        }
    }

    // Keep the original award even if the language or reward settings change
    // between saving the completed service and reopening its report.
    sealed class TransitReceipt {
        public bool Completed,First;
        public int Experience,Reputation;
        public string Currency,MinorUnits;
    }

    sealed class TransitRun : RewardedWork {
        public bool RoadSaved,RoadDetour;
        public double RoadLat,RoadLon,RoadAngle;
        public long RoadWay;
        public long Line;
        public string Country,Home,Stage,Report; // Report is the legacy preformatted text.
        public TransitReceipt Receipt;
        public double Lat,Lon,Distance,Speed,Wait;
        public int Lane=1;
        public int Index,Served,Perfect,Missed,Boarded,Spoken,Required,Waiting,Seed,Capacity;
        public int[] Exits;
        public bool Power,Doors,Auto,Notified,Announced,Ready,Passing,Assisting;
        public double TripLength,TaxiMeters,Elapsed,TaxiLength;
        public bool TaxiInProgress,ReportRead;
        internal static double EstimateTransferSeconds(TransitStop start,TransitStop finish) {
            // Allow for road detours and town traffic without building a road graph route.
            return start.Distance(finish.Lat,finish.Lon)*1.25/(45/3.6);
        }
        public double[] Attraction;
        public bool Departure,Finished,Shortest,WindowsOpen,TaxiWindowsOpen;
        public double DoorLock;
        internal bool Move(TransitSpec spec, double delta,double dt,bool gas,bool brake,int level,int limit=0) {
            if(DoorLock>0){DoorLock-=dt;return false;}
            if(!Power||Doors||Finished)return false;
            double maximum=(limit>0?Math.Min(limit,spec.Limit):spec.Limit)/3.6;
            bool automatic=Auto && !(level==0&&Notified&&!Passing);
            if(automatic) {
                double target=maximum;
                if(!Passing) target=Math.Min(target,Math.Sqrt(2*spec.Brake*.88*Math.Max(0,delta)));
                Speed=Math.Max(0,Math.Min(Speed+spec.Accel*dt,Math.Max(Speed-spec.Brake*dt,target)));
            } else Speed=Math.Max(0,Math.Min(Math.Max(Speed-spec.Brake*dt,maximum),Speed+dt*(brake?-spec.Brake:gas?spec.Accel:-.18)));
            double step=Speed*dt;
            if(!Passing && automatic && delta<=step+.02) {
                Distance+=Math.Max(0,delta); Speed=0;return true;
            }
            Distance+=step;
            return false;
        }
        public int Onboard {get{return Exits==null?0:Exits.Sum();}}
        internal bool ValidProgress(int stops) =>
            Stage is "out" or "drive" or "return" or "home" &&
            stops>=2 && Exits?.Length==stops && Index>=0 && Index<stops &&
            Capacity>0 && Exits.All(count=>count>=0) && Exits.Sum(count=>(long)count)<=Capacity &&
            (!TaxiInProgress || Stage is "out" or "return");
        internal static TransitRun Start(TransitLine l,TransitSpec s,TransitPath p,string country,int seed) {
            double length=p.At.Last()-p.At[0];
            return new TransitRun {Line=l.Id,Country=country,Stage="out",Seed=seed,Distance=p.At[0],
                TripLength=length,Capacity=s.Mode=="bus"&&length>=50000?50:s.Capacity,Exits=new int[l.Calls.Length]};
        }
        internal bool Last {get{return Index==Exits.Length-1;}}
        internal static int MinimumServed(int counted) => counted-counted/5;
        internal bool Success => Served>0 && Served>=MinimumServed(Served+Missed) && Onboard==0 && Last && Ready;
        static bool Optional(TransitLine line,TransitSpec spec,int index) =>
            index>0 && index<line.Calls.Length-1 && spec.Mode!="subway" && line.Calls[index].OnRequest;
        internal static string StopRule(TransitLine line,TransitSpec spec) {
            int mandatory=0;
            for(int i=0;i<line.Calls.Length;i++) if(!Optional(line,spec,i)) mandatory++;
            var rule=GameLanguage.Text(" Обслужите не менее 80% остановок, включая первую и последнюю.",
                " Serve at least 80% of stops, including the first and last.");
            int minimum=MinimumServed(mandatory);
            if(mandatory==line.Calls.Length)
                return rule+GameLanguage.Text($" Минимум — {minimum} из {mandatory}.",$" Minimum: {minimum} out of {mandatory}.");
            return rule+GameLanguage.Text(
                $" Если вызовов нет, минимум — {minimum} из {mandatory}. Остановки по требованию учитываются, когда кто-то садится или выходит.",
                $" Without any requests, the minimum is {minimum} out of {mandatory}. Request stops count only when someone needs to get on or off.");
        }
        internal string MissWarning(TransitLine line,TransitSpec spec) {
            // Already counted stops include a stop whose doors are still open.
            int remaining=0,optional=0;
            for(int i=Index+(Doors || Ready || Passing ? 1 : 0);i<line.Calls.Length;i++) {
                remaining++;
                if(Optional(line,spec,i) && Exits[i]==0 && !(i==Index && Notified)) optional++;
            }
            int max=Served+Missed+remaining;
            if(Missed>max/5) return GameLanguage.Text(" Уже пропущено слишком много остановок для успешного рейса.",
                " You’ve already missed too many stops to complete this service successfully.");
            if(remaining==0) return "";
            if(Missed==max/5) return GameLanguage.Text(" Ещё один пропуск сорвёт рейс."," Miss one more stop and you’ll fail this service.");
            if(Missed>=(max-optional)/5) return GameLanguage.Text(" Ещё один пропуск может сорвать рейс. Это зависит от остановок по требованию.",
                " One more missed stop could cost you the service, depending on how many request stops count.");
            return "";
        }
        internal string FailureReason() {
            if(Served==0 || Index==0) return GameLanguage.Text(" Не обслужена начальная остановка."," You didn’t serve the first stop.");
            if(!Last || !Ready || Onboard>0) return GameLanguage.Text(" Высадка на конечной не завершена."," Passengers didn’t finish getting off at the last stop.");
            return GameLanguage.Text($" Обслужено остановок: {Served} из {Served+Missed}. Требовалось минимум {MinimumServed(Served+Missed)}.",
                $" Stops served: {Served} out of {Served+Missed}. You needed at least {MinimumServed(Served+Missed)}.");
        }
        internal int Demand(DateTimeOffset now,TransitCall c) {
            if(Last||c.ExitOnly)return 0;
            int h=now.Hour;
            double factor=h<5?.15:h<7?.6:h<10?(now.DayOfWeek==DayOfWeek.Saturday||now.DayOfWeek==DayOfWeek.Sunday?.9:1.5):h<16?.9:h<20?1.5:h<23?.7:.35;
            if(Attraction!=null&&Attraction.Length==Exits.Length)factor*=Attraction[Index];
            return (int)Math.Round(Capacity*factor*(Index==0?.45:.17)*new Random(unchecked(Seed+Index*871)).NextDouble());
        }
        internal void Approach(TransitLine l,TransitSpec s,DateTimeOffset now) {
            var c=l.Calls[Index];
            // After a missed stop, passengers must wait for a stop that allows alighting.
            if(c.EntryOnly && !Last && Exits[Index]>0) {
                int next=Index+1;
                while(next<Exits.Length-1 && l.Calls[next].EntryOnly) next++;
                Exits[next]+=Exits[Index];
                Exits[Index]=0;
            }
            Waiting=Demand(now,c);
            Passing=Optional(l,s,Index)&&Exits[Index]==0&&Waiting==0;
            Notified=true;Announced=false;
            if(!Passing)Required++;
        }
        internal void Open(TransitLine l,TransitSpec s,double delta) {
            if(Doors||Ready||Passing||!Notified||Speed>0||Math.Abs(delta)>s.Zone)return;
            int leaving=Exits[Index];Exits[Index]=0;
            int incoming=Math.Min(Waiting,Capacity-Onboard);
            var random=new Random(unchecked(Seed+Index*331));
            for(int i=0;i<incoming;i++) {
                int dest=random.Next(Index+1,Exits.Length);
                if(Attraction!=null&&Attraction.Length==Exits.Length) {
                    int other=random.Next(Index+1,Exits.Length);
                    if(random.NextDouble()*(Attraction[other]+Attraction[dest])<Attraction[other])dest=other;
                }
                while(dest<Exits.Length-1&&l.Calls[dest].EntryOnly)dest++;
                Exits[dest]++;
            }
            Boarded+=incoming; Served++; if(Math.Abs(delta)<=s.Zone/3.0)Perfect++;
            Doors=true; Wait=s.Dwell+Math.Max(leaving,incoming)/Math.Max(1,Capacity/30.0);
        }
        internal void Next(bool missed) {
            if(Last)return;
            if(missed) {Missed++;Exits[Index+1]+=Exits[Index];Exits[Index]=0;}
            Index++; Departure=false; Doors=Ready=Notified=Announced=Passing=Assisting=false;
        }
        internal int Cents(TransitSpec s) {
            double bonus=.15*Spoken/Math.Max(1,Required)+.10*Perfect/Math.Max(1,Served)+(Missed==0?.05:0);
            return (int)Math.Round((300+.06*TripLength+35*Served)*s.Factor/100*(1+bonus)*Served/Math.Max(1,Served+Missed));
        }
        internal int Experience(bool first) {
            double km=TripLength/1000;
            return (int)Math.Round((10+km+.5*Math.Max(0,km-100)+2*Served)*(first?1.5:1));
        }
    }
}
