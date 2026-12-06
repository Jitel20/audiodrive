using System;
using System.Collections.Generic;

namespace AudioDrive {
    sealed class BarrierMap {
        sealed class Segment {
            public double X,Y,DX,DY;
            public int Layer;
        }
        readonly Dictionary<long,List<Segment>> sections=new Dictionary<long,List<Segment>>(World.GridComparer);
        static int Cell(double coord) { return (int)Math.Floor(coord/24); }
        public void Add(GeoPoint from,GeoPoint to,int layer) {
            double dx=to.X-from.X,dy=to.Y-from.Y;
            int pieces=Math.Max(1,(int)Math.Ceiling(Math.Max(Math.Abs(dx),Math.Abs(dy))/20));
            if(pieces>1500) return;
            dx/=pieces; dy/=pieces;
            for(int i=0;i<pieces;i++) {
                var s=new Segment {X=from.X+i*dx,Y=from.Y+i*dy,DX=dx,DY=dy,Layer=layer};
                for(int x=Cell(Math.Min(s.X,s.X+dx));x<=Cell(Math.Max(s.X,s.X+dx));x++)
                    for(int y=Cell(Math.Min(s.Y,s.Y+dy));y<=Cell(Math.Max(s.Y,s.Y+dy));y++) {
                        var cell=World.GridKey(x,y);
                        List<Segment> list;
                        if(!sections.TryGetValue(cell,out list)) sections.Add(cell,list=new List<Segment>());
                        list.Add(s);
                    }
            }
        }
        public double Limit(double x,double y,double dx,double dy,int layer,double padding=0.06) {
            if(sections.Count==0) return 1;
            double nearest=1;
            for(int cx=Cell(Math.Min(x,x+dx));cx<=Cell(Math.Max(x,x+dx));cx++)
                for(int cy=Cell(Math.Min(y,y+dy));cy<=Cell(Math.Max(y,y+dy));cy++) {
                    List<Segment> list;
                    if(!sections.TryGetValue(World.GridKey(cx,cy),out list)) continue;
                    foreach(var s in list) {
                        if(s.Layer!=layer) continue;
                        double det=dx*s.DY-dy*s.DX;
                        if(Math.Abs(det)<0.000001) continue;
                        double rx=s.X-x,ry=s.Y-y;
                        double t=(rx*s.DY-ry*s.DX)/det;
                        double u=(rx*dy-ry*dx)/det;
                        if(t>0.0001 && t<=1 && u>=0 && u<=1) nearest=Math.Min(nearest,Math.Max(0,t-padding));
                    }
                }
            return nearest;
        }
        public bool Margins(Road road,double offset,out double left,out double right) {
            left=right=road.HalfWidth;
            if(sections.Count==0) return false;
            double nx=Math.Cos(road.Angle),ny=-Math.Sin(road.Angle),axis=road.Axis(offset);
            double x=road.Back.To.X+Math.Sin(road.Angle)*offset+nx*axis;
            double y=road.Back.To.Y+Math.Cos(road.Angle)*offset+ny*axis;
            left*=Limit(x,y,-nx*left,-ny*left,RoadLinks.Level(road),0);
            right*=Limit(x,y,nx*right,ny*right,RoadLinks.Level(road),0);
            return left<road.HalfWidth-0.10 || right<road.HalfWidth-0.10;
        }
    }

    struct TrafficLeg {
        public Road Road;
        public double Start;
    }
    sealed class TrafficVoice {
        public int Id;
        public LaneUse Use;
        public float Gain,Pan,Speed,Doppler,Clarity;
    }
    sealed class LaneNarrowing {
        public Road Road,Next;
        public int Side;
        public double Distance;
        int Removed { get { return Road.Rules.Toward-Next.Rules.Toward; } }
        public bool Ends(int lane) {
            return Road.Rules.FlowAt(lane)==LaneFlow.WithTraffic &&
                (Side<0 ? lane<Road.Rules.FirstLane+Removed : lane>Road.Rules.LastLane-Removed);
        }
        public int TargetLane { get { return Side<0 ? Road.Rules.FirstLane+Removed : Road.Rules.LastLane-Removed; } }
        public int Carry(int lane) {
            return Next.Rules.DrivingLane(Next.Rules.FirstLane+lane-Road.Rules.FirstLane-(Side<0 ? Removed : 0));
        }
    }
    sealed class TrafficRun {
        enum Role { Opposite, SharedOpposite, ReversibleOpposite, Queue, Merge }
        sealed class Car {
            public int Id,Lane,Order;
            public Role Role;
            public double Station,Speed,Limit,Stop,Lateral;
            public double X,Y;
            public bool Located;
            public Road Road;
        }
        readonly List<Car> cars=new List<Car>(6);
        public readonly List<TrafficLeg> Path=new List<TrafficLeg>(48);
        double nextOpposite, time, nextHazard, nextContact, queueReleased;
        Road queueAt,mergeAt,mergeNoticeAt;
        bool queueRed;
        int nextId;
        public string Notice { get; private set; }
        public bool Alert { get; private set; }
        public bool Contact { get; private set; }
        public LaneNarrowing Narrowing { get; private set; }
        public TrafficVoice[] Voices { get; private set; }
        public void Reset() {
            cars.Clear(); Path.Clear(); nextOpposite=time=nextHazard=nextContact=queueReleased=0;
            queueRed=false;
            queueAt=mergeAt=mergeNoticeAt=null; Notice=null; Alert=Contact=false; Narrowing=null; Voices=null;
        }
        public static LaneNarrowing Drop(Road from,Road to,double distance) {
            if(from.Rules.FirstLane<=0 || to.Rules.FirstLane<=0 || to.Rules.Toward<1 || from.Rules.Toward<=to.Rules.Toward ||
                Math.Abs(Drive.Angle(to.Angle-from.Angle))>0.45 ||
                to.Features!=null && to.Features.Exit && (from.Features==null || !from.Features.Exit)) return null;
            int side=from.Features==null ? 0 : from.Features.MergeSide(from.Rules.Toward);
            if(side==0) {
                bool left=from.TrafficSide<0 || from.TrafficSide==0 && from.Rules.FirstLane==1 && from.Rules.Away>0;
                bool exchange=SpecialRoad.TwoPlusOne(from) && SpecialRoad.TwoPlusOne(to);
                side=(left!=exchange) ? -1 : 1;
            }
            return new LaneNarrowing {Road=from,Next=to,Distance=distance,Side=side};
        }
        static double OppositeCenter(Road road) {
            if(!road.Back.Allowed || road.HalfWidth<2.45 || SpecialRoad.WholeReversible(road) || Drive.SingleLaneThroat(road)) return 0;
            for(int i=1;i<=road.Rules.Total;i++)
                if(road.Rules.FlowAt(i)==LaneFlow.Oncoming) return road.Rules.Center(
                    road.Rules.FirstLane>1 ? road.Rules.FirstLane-road.Rules.Shared-road.Rules.Reversible-1 :
                    road.Rules.LastLane+road.Rules.Shared+road.Rules.Reversible+1,road.HalfWidth);
            return road.Rules.Total==1 ? 0 : -road.TrafficSide*road.HalfWidth*0.48;
        }
        static bool InFlow(Road road,LaneFlow flow,out double center) {
            for(int i=1;i<=road.Rules.Total;i++) {
                if(road.Rules.FlowAt(i)!=flow) continue;
                center=road.Rules.Center(i,road.HalfWidth);
                return true;
            }
            center=0; return false;
        }
        static bool Opposing(Role role) { return role==Role.Opposite || role==Role.SharedOpposite || role==Role.ReversibleOpposite; }
        double Center(Car actor,Road road) {
            if(actor.Role==Role.Opposite) return OppositeCenter(road);
            double center;
            if(actor.Role==Role.SharedOpposite) return InFlow(road,LaneFlow.Shared,out center) ? center : double.NaN;
            if(actor.Role==Role.ReversibleOpposite) return SpecialRoad.WholeReversible(road) ? 0 :
                InFlow(road,LaneFlow.Reversible,out center) ? center : double.NaN;
            if(road.Rules.Total<=0) return road.TrafficSide*road.HalfWidth*0.47;
            return road.Rules.Center(road.Rules.DrivingLane(actor.Lane),road.HalfWidth);
        }
        bool Locate(double distance,out TrafficLeg leg,out double offset) {
            foreach(var candidate in Path) {
                if(distance<=candidate.Start+candidate.Road.Length+0.001 && distance>=candidate.Start-0.001) {
                    leg=candidate; offset=distance-candidate.Start; return true;
                }
            }
            leg=default(TrafficLeg); offset=0; return false;
        }
        Car Add(Role role,double station,double speed,int lane) {
            var car=new Car {Id=++nextId,Role=role,Station=station,Speed=speed,Lane=lane,Limit=Opposing(role) ? speed : 12.5};
            cars.Add(car);
            return car;
        }
        public void Update(Drive driver,double dt) {
            time+=dt; Notice=null; Alert=Contact=false; Narrowing=null;
            if(Path.Count==0) { cars.Clear(); Voices=null; return; }
            double traveled=driver.TrafficStation;
            for(int i=1;i<Path.Count;i++) {
                var narrowing=Drop(Path[i-1].Road,Path[i].Road,Path[i].Start);
                if(narrowing==null) continue;
                int projected=narrowing.Road.Rules.LaneAt(driver.Lateral,narrowing.Road.HalfWidth);
                if(narrowing.Ends(projected)) { Narrowing=narrowing; break; }
            }
            if(Narrowing!=null && Narrowing.Distance<125 && !ReferenceEquals(Narrowing.Road,mergeNoticeAt)) {
                mergeNoticeAt=Narrowing.Road;
                Notice=(Narrowing.Side>0 ? "Правая" : "Левая")+" полоса заканчивается через "+
                    Math.Round(Narrowing.Distance)+" метров. Перестройтесь "+(Narrowing.Side>0 ? "влево." : "вправо.");
                if(Narrowing.Road!=mergeAt && Narrowing.Distance>22 && driver.Speed>2) {
                    mergeAt=Narrowing.Road;
                    cars.RemoveAll(a=>a.Role==Role.Merge);
                    var merging=Add(Role.Merge,traveled-5,Math.Max(6,Math.Min(15,driver.Speed+3)),Narrowing.TargetLane);
                    merging.Lateral=Narrowing.Road.Rules.Center(Narrowing.TargetLane,Narrowing.Road.HalfWidth);
                }
            }
            var signal=driver.RoadControls.Approach;
            double controlDistance=driver.RoadControls.Distance;
            if(!driver.Reverse && driver.RoadControls.SignalIsRed && controlDistance>25 && controlDistance<138 && signal!=queueAt) {
                queueAt=signal; queueReleased=0;
                cars.RemoveAll(a=>a.Role==Role.Queue);
                int lane=signal.Rules.DrivingLane(signal.Rules.LaneAt(driver.Lateral,signal.HalfWidth));
                double stop=traveled+controlDistance-5.2;
                for(int n=0;n<2;n++) {
                    double end=stop-n*7.1;
                    var follower=Add(Role.Queue,Math.Max(traveled+10-n*6,end-Math.Min(35,controlDistance*0.37)),7,lane);
                    follower.Stop=end; follower.Order=n;
                }
            }
            if(!driver.Reverse) queueRed=signal==queueAt && driver.RoadControls.SignalIsRed;
            bool red=queueRed;
            if(red) queueReleased=0;
            else if(queueReleased==0) queueReleased=time;
            Car front=null;
            double nearest=double.PositiveInfinity;
            foreach(var actor in cars) {
                double distance=actor.Station-traveled;
                if(actor.Role==Role.Queue) {
                    double wanted=actor.Limit;
                    if(red) wanted=Math.Min(wanted,Math.Sqrt(Math.Max(0,4*(actor.Stop-actor.Station))));
                    else if(time-queueReleased<0.85+actor.Order*0.95) wanted=0;
                    if(front!=null) wanted=Math.Min(wanted,Math.Max(0,front.Speed+(front.Station-actor.Station-7)*0.65));
                    double previous=actor.Speed;
                    actor.Speed+=Math.Max(-4.8*dt,Math.Min(2.1*dt,wanted-actor.Speed));
                    if(actor.Order==1 && previous<0.15 && actor.Speed>=0.15 && !red && distance>=1 && distance<45)
                        Notice="Очередь тронулась.";
                    actor.Station=red && actor.Station<=actor.Stop ? Math.Min(actor.Stop,actor.Station+actor.Speed*dt) : actor.Station+actor.Speed*dt;
                    front=actor;
                } else if(Opposing(actor.Role)) {
                    bool conflict=distance>0 && Math.Abs(driver.Lateral-actor.Lateral)<1.55;
                    double wanted=actor.Limit;
                    if(conflict && distance<13) wanted=Math.Min(wanted,Math.Max(0,(distance-4.7)*1.45));
                    actor.Speed+=Math.Max(-7.2*dt,Math.Min(2.8*dt,wanted-actor.Speed));
                    double movement=actor.Speed*dt;
                    if(conflict && distance-movement<4.8) {
                        movement=Math.Max(0,distance-4.8); actor.Speed=0;
                    }
                    actor.Station-=movement;
                } else actor.Station+=actor.Speed*dt;
                if(Opposing(actor.Role)) nearest=Math.Min(nearest,actor.Station-traveled);
            }
            if(time>=nextOpposite && (nearest<0 || double.IsPositiveInfinity(nearest))) {
                double station=Math.Min(118,Path[Path.Count-1].Start+Path[Path.Count-1].Road.Length-2);
                TrafficLeg leg;
                double offset;
                if(station>27 && Locate(station,out leg,out offset)) {
                    bool known=OppositeCenter(driver.Lane)!=0;
                    double center;
                    double local=Math.Min(65,Path[Path.Count-1].Start+Path[Path.Count-1].Road.Length-2);
                    TrafficLeg closer;
                    if(local>22 && Locate(local,out closer,out offset) &&
                        ((closer.Road.Features!=null && closer.Road.Features.SharedTurnOnly && nextId%3==1 &&
                          InFlow(closer.Road,LaneFlow.Shared,out center)) ||
                         (driver.RawLaneSignal(closer.Road)==LaneSignal.Opposing && !driver.OccupiesReversible(closer.Road) &&
                          (SpecialRoad.WholeReversible(closer.Road) || InFlow(closer.Road,LaneFlow.Reversible,out center))))) {
                        bool reversible=driver.RawLaneSignal(closer.Road)==LaneSignal.Opposing && !driver.OccupiesReversible(closer.Road) &&
                            (SpecialRoad.WholeReversible(closer.Road) || InFlow(closer.Road,LaneFlow.Reversible,out center));
                        var role=reversible ? Role.ReversibleOpposite : Role.SharedOpposite;
                        InFlow(closer.Road,reversible ? LaneFlow.Reversible : LaneFlow.Shared,out center);
                        var actor=Add(role,traveled+local,reversible ? 11 : 7,0);
                        actor.Lateral=center; actor.Road=closer.Road;
                        nextOpposite=time+13+(nextId%5)*1.8;
                    } else if(known && OppositeCenter(leg.Road)!=0) {
                        double target=Math.Max(7,Math.Min(17,leg.Road.Back.Rules.Standard.Kph/3.6*0.83));
                        Add(Role.Opposite,traveled+station,target,0).Lateral=OppositeCenter(leg.Road);
                        nextOpposite=time+13+(nextId%5)*1.8;
                    }
                }
            }
            UpdateLocations(driver,dt);
        }
        void UpdateLocations(Drive driver,double dt) {
            var voices=new List<TrafficVoice>(cars.Count);
            for(int i=cars.Count-1;i>=0;i--) {
                var actor=cars[i];
                double distance=actor.Station-driver.TrafficStation;
                if(distance< -34 || distance>175) { cars.RemoveAt(i); continue; }
                TrafficLeg leg;
                double offset;
                double lateral=actor.Lateral;
                double ahead=distance,side=lateral-driver.Lateral;
                if(Locate(distance,out leg,out offset)) {
                    double center=Center(actor,leg.Road);
                    if(double.IsNaN(center) || actor.Role==Role.Opposite && center==0) { cars.RemoveAt(i); continue; }
                    double laneSpeed=3.1*dt;
                    lateral=actor.Located ? lateral+Math.Max(-laneSpeed,Math.Min(laneSpeed,center-lateral)) : center;
                    double axis=leg.Road.Axis(offset);
                    double x=leg.Road.Back.To.X+Math.Sin(leg.Road.Angle)*offset+Math.Cos(leg.Road.Angle)*(lateral+axis);
                    double y=leg.Road.Back.To.Y+Math.Cos(leg.Road.Angle)*offset-Math.Sin(leg.Road.Angle)*(lateral+axis);
                    if(actor.Located && distance>8 && Math.Abs(x-actor.X)+Math.Abs(y-actor.Y)>8) {
                        cars.RemoveAt(i); continue;
                    }
                    actor.X=x; actor.Y=y; actor.Located=true;
                    actor.Road=leg.Road;
                    double dx=x-driver.X,dy=y-driver.Y;
                    ahead=dx*Math.Sin(driver.Heading)+dy*Math.Cos(driver.Heading);
                    side=dx*Math.Cos(driver.Heading)-dy*Math.Sin(driver.Heading);
                } else if(distance>=0) { cars.RemoveAt(i); continue; }
                actor.Lateral=lateral;
                double range=Math.Sqrt(ahead*ahead+side*side);
                double closing=Opposing(actor.Role) ? driver.Speed+actor.Speed : driver.Speed-actor.Speed;
                double gain=Math.Max(0,1-range/145)*0.67/(1+range*0.043);
                voices.Add(new TrafficVoice {Id=actor.Id,Gain=(float)gain,
                    Pan=(float)Math.Max(-0.9,Math.Min(0.9,side/(2.5+range*0.14))),
                    Speed=(float)actor.Speed,Doppler=(float)(1+Math.Sign(ahead)*closing*0.0025),
                    Clarity=(float)((ahead>=0 ? 1 : 0.62)/(1+range*0.017))});
                bool inLine=Math.Abs(driver.Lateral-lateral)<1.53;
                if(distance>0 && distance<Math.Min(95,8+closing*(Opposing(actor.Role) ? 3.1 : 2.15)) &&
                    inLine && closing>3 && time>=nextHazard) {
                    nextHazard=time+3.8; Alert=true;
                    Notice=actor.Role==Role.SharedOpposite ? "Встречная машина в общей полосе. Уступите." :
                        actor.Role==Role.ReversibleOpposite ? "Встречная машина освобождает реверсивную полосу." :
                        actor.Role==Role.Opposite ?
                        "Встречная машина сближается. "+(driver.ReturnDirection==0 ? "Тормозите." :
                            "Вернитесь "+(driver.ReturnDirection>0 ? "вправо." : "влево.")) :
                        actor.Role==Role.Queue ? "Очередь впереди. Тормозите." : "Машина впереди. Тормозите.";
                }
            }
            Voices=voices.Count==0 ? null : voices.ToArray();
        }
        public bool Occupies(Drive driver,double lateral) {
            foreach(var actor in cars) {
                double distance=actor.Station-driver.TrafficStation;
                if(distance> -5.2 && distance<6.8 && Math.Abs(actor.Lateral-lateral)<1.66) return true;
            }
            return false;
        }
        public double ForwardRoom(Drive driver) {
            double room=double.PositiveInfinity;
            foreach(var actor in cars) {
                double distance=actor.Station-driver.TrafficStation;
                if(distance>=0 && Math.Abs(actor.Lateral-driver.Lateral)<1.53)
                    room=Math.Min(room,Math.Max(0,distance-4.85));
            }
            return room;
        }
        public string Describe(Drive driver) {
            Car nearest=null;
            double distance=95;
            foreach(var actor in cars) {
                double gap=actor.Station-driver.TrafficStation;
                if(gap<0 || gap>=distance || !Opposing(actor.Role) && Math.Abs(actor.Lateral-driver.Lateral)>1.6) continue;
                nearest=actor; distance=gap;
            }
            string traffic=nearest==null ? "" :
                (Opposing(nearest.Role) ? "Встречная машина " : nearest.Role==Role.Queue ? "Хвост очереди " : "Машина впереди ")+
                "через "+Math.Round(distance)+" метров. ";
            return traffic+(Narrowing==null ? "" : "Конец полосы через "+Math.Round(Narrowing.Distance)+" метров. ");
        }
        public bool ClearingReversible(Drive driver,Road road) {
            return cars.Exists(a=>a.Role==Role.ReversibleOpposite && a.Road!=null &&
                SpecialRoad.SameCorridor(road,a.Road) && a.Station-driver.TrafficStation> -6);
        }
        public bool CrossTrafficAt(Drive driver,double junctionDistance) {
            foreach(var actor in cars) {
                if(actor.Role!=Role.Opposite && actor.Role!=Role.ReversibleOpposite) continue;
                double gap=actor.Station-driver.TrafficStation-junctionDistance;
                if(gap>=-5 && gap<=actor.Speed*2.7+6) return true;
            }
            return false;
        }
        public void Hit(double speed) {
            if(speed<2.3 || time<nextContact) return;
            nextContact=time+2.2; Contact=true;
            Notice="Контакт с автомобилем. Вы остановились.";
        }
    }
}

