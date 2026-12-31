using System;
using System.Collections.Generic;
using System.Linq;

namespace AudioDrive {
    sealed partial class Drive {
        sealed class Expansion {
            public int Left,Right;
            public int Carry(Road from,Road to,int lane) {
                return to.Rules.DrivingLane(to.Rules.DrivingFirstLane+lane-from.Rules.DrivingFirstLane+Left);
            }
        }
        sealed class Passage {
            public Road Road;
            public Spot Point;
            public double Distance,Half,Offset;
            public bool Single,SignOnly,Geometry,Closed;
            public bool Same(Passage other) {
                return other!=null && Geometry==other.Geometry && (Point!=null ? Point==other.Point : other.Point==null &&
                    (Road==other.Road || Road.WayId!=0 && Road.WayId==other.Road.WayId));
            }
        }
        sealed class ExitOption {
            public Road Approach,Link;
            public double Distance;
            public int Side;
            public string Label {
                get {
                    if(!string.IsNullOrEmpty(Approach.To.ExitRef)) return GameLanguage.Text("номер ","number ")+Approach.To.ExitRef;
                    if(Link.Features!=null && !string.IsNullOrEmpty(Link.Features.ExitReference))
                        return GameLanguage.Text("в сторону ","toward ")+Link.Features.ExitReference.Replace(";",", ");
                    if(Link.Features!=null && !string.IsNullOrEmpty(Link.Features.Sign))
                        return Link.Features.Sign.Replace(";",", ");
                    return Link.Name=="Безымянная дорога" ? "" : Link.Name;
                }
            }
        }
        sealed class ExitSeries {
            public ExitOption[] Options;
            public ExitOption Target;
            public double TargetStation;
            public bool FirstPassed;
        }

        double alignmentPending;
        double lastNarrowHalf;
        Road activePassage;
        public int LaneAdded { get; private set; }
        static bool SameLaneLayout(Road a,Road b) {
            return a.Rules.Total==b.Rules.Total && a.Rules.FirstLane==b.Rules.FirstLane &&
                a.Rules.LastLane==b.Rules.LastLane && a.Rules.Reversible==b.Rules.Reversible;
        }
        Passage upcomingPassage, passageAnnounced, mappedPassage;
        ExitSeries exitSeries,manualExitSeries;
        double exitScanDelay;
        public string ExitNotice { get; private set; }
        internal string NarrowingNotice { get; private set; }
        public double NarrowEdge { get; private set; }

        static Expansion AddedLanes(Road from,Road to) {
            int oldCount=from.Rules.Toward,newCount=to.Rules.Toward;
            if(oldCount<1 || newCount<=oldCount || from.Rules.FirstLane<=0 || to.Rules.FirstLane<=0 ||
                Math.Abs(Angle(to.Angle-from.Angle))>0.40 ||
                to.Features!=null && to.Features.Exit && (from.Features==null || !from.Features.Exit)) return null;
            int addition=newCount-oldCount;
            int left=0;
            double best=double.PositiveInfinity,second=double.PositiveInfinity;
            for(int shift=0;shift<=addition;shift++) {
                double error=0;
                for(int i=0;i<oldCount;i++) {
                    double current=from.Rules.Center(from.Rules.FirstLane+i,from.HalfWidth)+from.AxisEnd;
                    error+=Math.Abs(current-to.Rules.Center(to.Rules.FirstLane+i+shift,to.HalfWidth)-to.AxisStart);
                }
                if(error<best) { second=best; best=error; left=shift; }
                else second=Math.Min(second,error);
            }
            if(second-best<oldCount*0.36) {
                bool leftDriving=to.TrafficSide<0 || to.TrafficSide==0 && to.Rules.FirstLane==1 && to.Rules.Away>0;
                left=(SpecialRoad.TwoPlusOne(to) ? !leftDriving : leftDriving) ? addition : 0;
            }
            return new Expansion {Left=left,Right=addition-left};
        }
        static double NarrowHalf(Road road) {
            var f=road.Features;
            if(f==null) return road.HalfWidth;
            if(f.PhysicalWidth>0) return Math.Min(road.HalfWidth,f.PhysicalWidth/2);
            if(f.Narrow || f.PassingPriority!=0) return Math.Min(road.HalfWidth,Math.Max(1.34,road.HalfWidth*0.79));
            return road.HalfWidth;
        }
        static bool IsNarrowWay(Road road) {
            var f=road.Features;
            return f!=null && (f.Narrow || f.PassingPriority!=0 || f.PhysicalWidth>0 &&
                road.Back.Allowed && (f.PhysicalWidth<4.55 || f.PhysicalWidth/Math.Max(1,road.Rules.Total)<2.35));
        }
        public static bool SingleLaneThroat(Road road) {
            var f=road.Features;
            return f!=null && road.Back.Allowed && !SpecialRoad.WholeReversible(road) &&
                IsNarrowWay(road) && (NarrowHalf(road)<2.24 || road.Rules.Total==1 || f.PassingPriority!=0 && NarrowHalf(road)<2.75);
        }
        static Passage WayPassage(Road from,Road to,double distance) {
            bool shorterWidth=LaneNarrowing.Drop(from,to,distance)==null && to.Features!=null && to.Features.PhysicalWidth>0 &&
                NarrowHalf(to)<NarrowHalf(from)-0.53 && Math.Abs(Angle(to.Angle-from.Angle))<0.42 &&
                !(to.Features.Exit && (from.Features==null || !from.Features.Exit));
            if(!shorterWidth && (!IsNarrowWay(to) || IsNarrowWay(from) && (from.WayId==to.WayId ||
                Math.Abs(NarrowHalf(from)-NarrowHalf(to))<0.35))) return null;
            double half=NarrowHalf(to);
            return new Passage {Road=to,Distance=distance,Half=half,
                Single=to.Back.Allowed && !SpecialRoad.WholeReversible(to) &&
                    (half<2.24 || to.Rules.Total==1 || to.Features!=null && to.Features.PassingPriority!=0 && half<2.75)};
        }
        static Passage PointPassage(Road road,Spot point,double distance) {
            if(!point.Choke && !point.NarrowsAhead || !RoadLinks.NodeApplies(point==road.To ? road : road.Back)) return null;
            double half=point.ChokeWidth>0 ? point.ChokeWidth/2 :
                Math.Min(road.HalfWidth,Math.Max(1.35,road.HalfWidth*0.69));
            return new Passage {Road=road,Point=point,Distance=distance,Half=half,
                SignOnly=!point.Choke,Single=point.Choke && road.Back.Allowed &&
                    (point.PassingPriority!=0 || half<2.24 || road.Rules.Total==1)};
        }
        Passage MappedBarrierPassage(Road road,double lengthFromEnd) {
            double begin=road==Lane ? Offset : 0;
            if(mappedPassage!=null && mappedPassage.Geometry && mappedPassage.Road==road &&
                mappedPassage.Offset>=begin && mappedPassage.Offset<road.Length)
                return new Passage {Road=road,Distance=lengthFromEnd-road.Length+mappedPassage.Offset,
                    Offset=mappedPassage.Offset,Geometry=true,Half=mappedPassage.Half,
                    Single=mappedPassage.Single,Closed=mappedPassage.Closed};
            double first=Math.Max(1,Math.Ceiling((begin+0.7)/12)*12);
            if(first>=road.Length && road.Length-begin>0.35) first=(road.Length+begin)*0.5;
            for(double offset=first;offset<road.Length &&
                lengthFromEnd-road.Length+offset<113;offset+=12) {
                double left,right;
                if(!barriers.Margins(road,offset,out left,out right) || left+right>road.HalfWidth*2-0.68) continue;
                double half=(left+right)*0.5;
                double start=offset;
                for(double probe=offset-2;probe>begin && probe>offset-12;probe-=2) {
                    if(!barriers.Margins(road,probe,out left,out right) || left+right>road.HalfWidth*2-0.68) break;
                    start=probe;
                }
                return new Passage {Road=road,Distance=lengthFromEnd-road.Length+start,Offset=start,Geometry=true,Half=half,
                    Single=road.Back.Allowed && half<2.24,Closed=half<0.93};
            }
            return null;
        }
        double PassageHalf() {
            double half=NarrowHalf(Lane);
            var start=PointPassage(Lane,From,Offset);
            var end=PointPassage(Lane,Lane.To,Lane.Length-Offset);
            foreach(var point in new[] {start,end}) {
                if(point==null || point.SignOnly || point.Distance>11) continue;
                double pressure=Math.Max(0,1-point.Distance/11);
                half=Math.Min(half,Lane.HalfWidth+(point.Half-Lane.HalfWidth)*pressure);
            }
            if(upcomingPassage!=null && !upcomingPassage.SignOnly && !upcomingPassage.Geometry && upcomingPassage.Distance<=14) {
                double pressure=1-upcomingPassage.Distance/14;
                half=Math.Min(half,Lane.HalfWidth+(upcomingPassage.Half-Lane.HalfWidth)*pressure);
            }
            return half;
        }
        void ObserveRoadGeometry(double dt) {
            NarrowingNotice=null;
            upcomingPassage=null;
            if(Reverse) return;
            var road=Lane;
            var turns=Turns;
            double distance=Lane.Length-Offset;
            for(int i=0;i<65 && distance<131;i++) {
                if(upcomingPassage==null) upcomingPassage=MappedBarrierPassage(road,distance)??PointPassage(road,road.To,distance);
                var next=Choose(road,Choices(road,turns));
                if(next==null) break;
                if(upcomingPassage==null) upcomingPassage=WayPassage(road,next,distance);
                turns=turns.Advance(road,next);
                distance+=next.Length; road=next;
            }
            ObservePassage();
            UpdateExitSeries(dt);
        }
        void ObservePassage() {
            var passage=upcomingPassage;
            if(passage==null) { mappedPassage=passageAnnounced=null; return; }
            if(!passage.Same(passageAnnounced)) {
                passageAnnounced=passage;
                NarrowingNotice=GameLanguage.Text("Сужение через ","Road narrows in ")+Math.Round(passage.Distance)+GameLanguage.Text(" метров. "," meters. ")+
                    (passage.SignOnly ? "" : passage.Closed ? GameLanguage.Text("Проезд слишком узок для машины.","This section of the road is too narrow for your vehicle.") :
                        passage.Single ? GameLanguage.Text("Проезд шириной в одну полосу.","The passage is one lane wide.") : GameLanguage.Text("Следите за краями полосы.","Watch the lane edges."));
            }
            mappedPassage=passage.Geometry ? passage : null;
            if(passage.Closed && passage.Distance<gateDistance) { gateRoad=null; gateDistance=passage.Distance; }
        }
        public string RoadGeometryStatus() {
            if(upcomingPassage!=null)
                return GameLanguage.Text("Сужение через ","Road narrows in ")+Math.Round(upcomingPassage.Distance)+GameLanguage.Text(" метров. "," meters. ")+
                    (upcomingPassage.Closed ? GameLanguage.Text("Проезд слишком узок для машины. ","This section of the road is too narrow for your vehicle. ") : "");
            return lastNarrowHalf<Lane.HalfWidth-0.30 || IsNarrowWay(Lane) || activePassage==Lane ? GameLanguage.Text("Узкий участок дороги. ","Narrow section of road. ") : "";
        }
        void CarryPassage(Road next) {
            if(upcomingPassage!=null && !upcomingPassage.SignOnly && upcomingPassage.Point==null &&
                !upcomingPassage.Geometry && upcomingPassage.Road==next) activePassage=next;
            else if(activePassage!=null)
                activePassage=SpecialRoad.SameCorridor(Lane,next) && NarrowHalf(next)<=NarrowHalf(Lane)+0.30 ? next : null;
        }
        void PassageEdges(double edge,out double left,out double right) {
            left=right=edge;
            double a,b;
            if(!barriers.Margins(Lane,Offset,out a,out b)) return;
            left=Math.Min(left,a-0.74); right=Math.Min(right,b-0.74);
            if(left+right<0.12) { left=edge; right=edge; }
        }

        List<ExitOption> NearbyExits(int side) {
            var result=new List<ExitOption>();
            var road=Lane;
            var turns=Turns;
            double distance=Lane.Length-Offset;
            for(int i=0;i<90 && distance<=260;i++) {
                var choices=Choices(road,turns);
                var straight=Continuation(road,choices);
                var sideRoads=choices.Where(r=>(r.Length>=4 || r.Features!=null && r.Features.Exit) && BranchSide(road,r,straight)==side &&
                    (r.Features==null || !r.Features.Roundabout))
                    .OrderBy(r=>Math.Abs(Angle(r.Angle-road.Angle))).ToArray();
                if(straight!=null) foreach(var exit in sideRoads) {
                    if(result.Count>0 && distance-result[result.Count-1].Distance>155) return result;
                    result.Add(new ExitOption {Approach=road,Link=exit,Distance=distance,Side=side});
                    if(result.Count==3) return result;
                }
                if(straight==null || straight==Lane) break;
                turns=turns.Advance(road,straight);
                distance+=straight.Length; road=straight;
            }
            return result;
        }
        static string ExitOrdinal(int index) { return index==0 ? "первый" : index==1 ? "второй" : "третий"; }
        static string PolishExit(int index,bool left) =>
            (index==0 ? "pierwszy" : index==1 ? "drugi" : "trzeci")+" zjazd "+(left ? "w lewo" : "w prawo");
        static string ExitName(ExitOption option,int index) {
            if(GameLanguage.Code==GameLanguage.Polish)
                return PolishExit(index,option.Side<0)+(option.Label=="" ? "" : ", "+option.Label);
            if(GameLanguage.Code==GameLanguage.English)
                return $"exit {index+1} on the {(option.Side<0 ? "left" : "right")}"+
                    (option.Label=="" ? "" : ", "+option.Label);
            return ExitOrdinal(index)+" съезд "+(option.Side<0 ? "налево" : "направо")+
                (option.Label=="" ? "" : ", "+option.Label);
        }
        void ResetRoadGeometry() {
            alignmentPending=exitScanDelay=0; upcomingPassage=passageAnnounced=mappedPassage=null;
            lastNarrowHalf=double.PositiveInfinity;
            activePassage=null; LaneAdded=0;
            exitSeries=manualExitSeries=null; ExitNotice=null; NarrowEdge=0;
        }
        void UpdateExitSeries(double dt) {
            ExitNotice=null;
            exitScanDelay-=dt;
            if(Route==null || OffRoute || Arrived || RouteIndex<0) { exitSeries=null; return; }
            if(exitScanDelay>0) return;
            exitScanDelay=0.19;
            if(exitSeries!=null && exitSeries.FirstPassed) return;
            var nextLinks=new Dictionary<Road,Road>();
            double distance=Lane.Length-Offset;
            for(int i=RouteIndex+1;i<Route.Roads.Length && distance<=260;i++) {
                nextLinks[Route.Roads[i-1]]=Route.Roads[i];
                distance+=Route.Roads[i].Length;
            }
            foreach(int side in new[] {-1,1}) {
                var options=NearbyExits(side);
                if(options.Count<2) continue;
                var target=options.FirstOrDefault(e=>{
                    Road road; return nextLinks.TryGetValue(e.Approach,out road) && road==e.Link;
                });
                if(target==null) continue;
                if(exitSeries!=null && exitSeries.Target.Link==target.Link) {
                    exitSeries.TargetStation=RoadStation+target.Distance;
                    return;
                }
                exitSeries=new ExitSeries {Options=options.ToArray(),Target=target,TargetStation=RoadStation+target.Distance};
                return;
            }
            exitSeries=null;
        }
        void PassedExit(Road from,Road to) {
            PassExitSeries(ref exitSeries,from,to);
            PassExitSeries(ref manualExitSeries,from,to);
        }
        void PassExitSeries(ref ExitSeries series,Road from,Road to) {
            if(series==null) return;
            int target=Array.IndexOf(series.Options,series.Target);
            if(to==series.Target.Link || from==series.Target.Approach) { series=null; return; }
            if(BranchSide(from,to)!=0) return;
            for(int i=0;i<target;i++) {
                var option=series.Options[i];
                if(option.Approach!=from || option.Link==to || series.Options[i+1].Approach==from) continue;
                series.FirstPassed=true;
                ExitNotice=GameLanguage.Text("Продолжайте до следующего. Нужен ","Continue to the next exit. Take ")+ExitName(series.Target,target)+".";
                return;
            }
        }
        string PlannedCloseExit() {
            int routeIndex;
            return PlannedCloseExit(out routeIndex,Double.PositiveInfinity);
        }
        string PlannedCloseExit(out int routeIndex,double range) {
            routeIndex=-1;
            var series=exitSeries;
            if(series==null || series.TargetStation<RoadStation-0.2) return "";
            double distance=Math.Max(0,series.TargetStation-RoadStation);
            if(distance>range) return "";
            for(int i=RouteIndex+1;i<Route.Roads.Length;i++)
                if(Route.Roads[i-1]==series.Target.Approach && Route.Roads[i]==series.Target.Link) {
                    routeIndex=i;
                    break;
                }
            if(routeIndex<0) return "";
            int index=Array.IndexOf(series.Options,series.Target);
            if(GameLanguage.Code==GameLanguage.Polish)
                return $"Za {Math.Round(distance)} metrów {PolishExit(index,series.Target.Side<0)}.";
            if(GameLanguage.Code==GameLanguage.English)
                return $"In {Math.Round(distance)} meters, take exit {index+1} on the {(series.Target.Side<0 ? "left" : "right")}.";
            return "Через "+Math.Round(distance)+" м "+ExitOrdinal(index)+
                " съезд "+(series.Target.Side<0 ? "налево." : "направо.");
        }
        public string NearbyExitStatus() {
            if(manualExitSeries!=null && manualExitSeries.FirstPassed) {
                int chosen=Array.IndexOf(manualExitSeries.Options,manualExitSeries.Target);
                return GameLanguage.Text("Выбран ","Selected ")+ExitName(manualExitSeries.Target,chosen)+", "+
                    Math.Round(Math.Max(0,manualExitSeries.TargetStation-RoadStation))+GameLanguage.Text(" метров. "," meters. ");
            }
            if(exitSeries!=null && exitSeries.FirstPassed) return PlannedCloseExit()+" ";
            foreach(int side in new[] {-1,1}) {
                var nearby=NearbyExits(side);
                if(nearby.Count<2 || nearby[0].Distance>155) continue;
                string list=string.Join(". ",nearby.Select((exit,i)=>ExitName(exit,i)+", "+Math.Round(exit.Distance)+GameLanguage.Text(" метров"," meters")));
                var armed=nearby.FindIndex(exit=>exit.Approach==branchApproach && exit.Link==branchExit);
                return list+". "+(armed<0 ? "" : GameLanguage.Text("Выбран ","Selected ")+ExitName(nearby[armed],armed)+". ");
            }
            return "";
        }
        bool SelectCloseExit(int side) {
            var nearby=NearbyExits(side).Where(exit=>CanUseTurn(exit.Approach,side)).ToList();
            if(nearby.Count<2 || nearby[0].Distance>65) return false;
            int current=nearby.FindIndex(exit=>exit.Approach==branchApproach && exit.Link==branchExit);
            int chosen=(current+1)%nearby.Count;
            var option=nearby[chosen];
            branchApproach=option.Approach; branchExit=option.Link; branchSide=side;
            confirmedApproach=option.Approach; confirmedExit=option.Link;
            manualExitSeries=new ExitSeries {Options=nearby.ToArray(),Target=option,TargetStation=RoadStation+option.Distance};
            BranchSelected=side;
            ExitNotice=GameLanguage.Text("Выбран ","Selected ")+ExitName(option,chosen)+"."+
                (chosen>0 && nearby[0].Approach!=option.Approach ? GameLanguage.Text(
                    " До первого съезда держитесь полосы для движения прямо."," Stay in a through lane until you pass the first exit.") : "");
            return true;
        }
    }
}

