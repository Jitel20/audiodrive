using System;
using System.Linq;
using System.Collections.Generic;

namespace AudioDrive {
    sealed class TransitSpec {
        internal readonly string Mode,Title,Unit;
        internal readonly int Capacity,Limit,Zone,Warning,Dwell,Factor;
        internal readonly double Accel,Brake;
        internal Cue PowerSound(bool on) {
            if(!on && Mode=="subway")return Cue.MetroOff;
            if(!on)return Mode=="bus"||Mode=="share_taxi"?Cue.DieselOff:Cue.PowerOff;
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
        TransitSpec(string mode,string title,string unit,int capacity,int limit,int zone,int warning,int dwell,int factor,double accel,double brake) {
            Mode=mode; Title=title; Unit=unit; Capacity=capacity; Limit=limit; Zone=zone; Warning=warning;
            Dwell=dwell; Factor=factor; Accel=accel; Brake=brake;
        }
        internal static readonly TransitSpec[] All={
            new TransitSpec("bus","Автобусы","Автобус",90,80,8,250,7,115,1.5,2.4),
            new TransitSpec("share_taxi","Маршрутные такси","Маршрутное такси",20,90,5,150,4,100,2,3),
            new TransitSpec("trolleybus","Троллейбусы","Троллейбус",100,60,8,250,7,125,1.3,2.3),
            new TransitSpec("tram","Трамваи","Трамвай",150,60,10,350,10,135,1.1,1.7),
            new TransitSpec("subway","Метро","Поезд метро",1200,80,15,700,15,150,1.2,1.5),
            new TransitSpec("light_rail","Лёгкий рельсовый транспорт","Скоростной трамвай",250,90,12,500,12,140,1.2,1.6),
            new TransitSpec("monorail","Монорельсы","Монорельс",300,70,12,500,12,145,1,1.4)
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
    sealed class TransitRun {
        public long Line;
        public string Country,Home,Stage,Report;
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
        internal static TransitRun Start(TransitLine l,TransitSpec s,TransitPath p,string country,int seed) {
            double length=p.At.Last()-p.At[0];
            return new TransitRun {Line=l.Id,Country=country,Stage="out",Seed=seed,Distance=p.At[0],
                TripLength=length,Capacity=s.Mode=="bus"&&length>=50000?50:s.Capacity,Exits=new int[l.Calls.Length]};
        }
        internal bool Last {get{return Index==Exits.Length-1;}}
        internal bool Success {get{return Served>0 && Served*5>=(Served+Missed)*4 && Onboard==0 && Last && Ready;}}
        internal int Demand(DateTimeOffset now,TransitCall c) {
            if(Last||c.ExitOnly)return 0;
            int h=now.Hour;
            double factor=h<5?.15:h<7?.6:h<10?(now.DayOfWeek==DayOfWeek.Saturday||now.DayOfWeek==DayOfWeek.Sunday?.9:1.5):h<16?.9:h<20?1.5:h<23?.7:.35;
            if(Attraction!=null&&Attraction.Length==Exits.Length)factor*=Attraction[Index];
            return (int)Math.Round(Capacity*factor*(Index==0?.45:.17)*new Random(unchecked(Seed+Index*871)).NextDouble());
        }
        internal void Approach(TransitLine l,TransitSpec s,DateTimeOffset now) {
            var c=l.Calls[Index];
            Waiting=Demand(now,c);
            Passing=Index>0&&!Last&&s.Mode!="subway"&&(c.Stop.Request||c.Platform!=null&&c.Platform.Request)&&Exits[Index]==0&&Waiting==0;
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
