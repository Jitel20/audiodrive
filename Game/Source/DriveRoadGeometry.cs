using System;
using System.Collections.Generic;
using System.Linq;

namespace AudioDrive {
    sealed partial class Drive {
        sealed class Expansion {
            public int Delta,Side;
            public bool Estimated;
            public int Carry(Road from,Road to,int lane) {
                return to.Rules.DrivingLane(to.Rules.DrivingFirstLane+lane-from.Rules.DrivingFirstLane+(Side<0 ? Delta : 0));
            }
            public string Where { get { return Side<0 ? "слева" : "справа"; } }
        }
        sealed class Passage {
            public Road Road;
            public Spot Point;
            public double Distance,Half,Offset;
            public bool Single,SignOnly,Geometry,Closed;
            public int Priority;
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
                    if(!string.IsNullOrEmpty(Approach.To.ExitRef)) return "номер "+Approach.To.ExitRef;
                    if(Link.Features!=null && !string.IsNullOrEmpty(Link.Features.ExitReference))
                        return "в сторону "+Link.Features.ExitReference.Replace(";",", ");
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

        double alignmentPending, roadEventTime;
        double lastNarrowHalf;
        Road expansionAnnounced,activePassage;
        Passage upcomingPassage, passageAnnounced, occupiedPassage;
        double passageWaitUntil, passageOpenedUntil;
        bool passageBusy;
        TrafficVoice passageVoice;
        ExitSeries exitSeries,manualExitSeries;
        double exitScanDelay;
        public string ExitNotice { get; private set; }
        public double NarrowEdge { get; private set; }

        static Expansion AddedLanes(Road from,Road to) {
            int oldCount=from.Rules.Toward,newCount=to.Rules.Toward;
            if(oldCount<1 || newCount<=oldCount || from.Rules.FirstLane<=0 || to.Rules.FirstLane<=0 ||
                Math.Abs(Angle(to.Angle-from.Angle))>0.40 ||
                to.Features!=null && to.Features.Exit && (from.Features==null || !from.Features.Exit)) return null;
            int addition=newCount-oldCount;
            double left=0,right=0;
            for(int i=0;i<oldCount;i++) {
                double current=from.Rules.Center(from.Rules.FirstLane+i,from.HalfWidth)+from.AxisEnd;
                left+=Math.Abs(current-to.Rules.Center(to.Rules.FirstLane+i+addition,to.HalfWidth)-to.AxisStart);
                right+=Math.Abs(current-to.Rules.Center(to.Rules.FirstLane+i,to.HalfWidth)-to.AxisStart);
            }
            bool estimated=Math.Abs(left-right)<oldCount*0.36;
            bool leftDriving=to.TrafficSide<0 || to.TrafficSide==0 && to.Rules.FirstLane==1 && to.Rules.Away>0;
            int side=estimated ? (SpecialRoad.TwoPlusOne(to) ? (leftDriving ? 1 : -1) : leftDriving ? -1 : 1) :
                left<right ? -1 : 1;
            return new Expansion {Delta=addition,Side=side,Estimated=estimated};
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
            bool shorterWidth=to.Features!=null && to.Features.PhysicalWidth>0 &&
                NarrowHalf(to)<NarrowHalf(from)-0.53 && Math.Abs(Angle(to.Angle-from.Angle))<0.42 &&
                !(to.Features.Exit && (from.Features==null || !from.Features.Exit));
            if(!shorterWidth && (!IsNarrowWay(to) || IsNarrowWay(from) && (from.WayId==to.WayId ||
                Math.Abs(NarrowHalf(from)-NarrowHalf(to))<0.35))) return null;
            double half=NarrowHalf(to);
            int priority=to.Features==null ? 0 : to.Features.PassingPriority;
            return new Passage {Road=to,Distance=distance,Half=half,Priority=priority,
                Single=to.Back.Allowed && !SpecialRoad.WholeReversible(to) &&
                    (half<2.24 || to.Rules.Total==1 || priority!=0 && half<2.75)};
        }
        static Passage PointPassage(Road road,Spot point,double distance) {
            if(!point.Choke && !point.NarrowsAhead || !RoadLinks.NodeApplies(point==road.To ? road : road.Back)) return null;
            double half=point.ChokeWidth>0 ? point.ChokeWidth/2 :
                Math.Min(road.HalfWidth,Math.Max(1.35,road.HalfWidth*0.69));
            int priority=point.PassingPriority*(road.MappedForward ? 1 : -1);
            return new Passage {Road=road,Point=point,Distance=distance,Half=half,Priority=priority,
                SignOnly=!point.Choke,Single=point.Choke && road.Back.Allowed &&
                    (priority!=0 || half<2.24 || road.Rules.Total==1)};
        }
        Passage MappedBarrierPassage(Road road,double lengthFromEnd) {
            double begin=road==Lane ? Offset : 0;
            if(occupiedPassage!=null && occupiedPassage.Geometry && occupiedPassage.Road==road &&
                occupiedPassage.Offset>=begin && occupiedPassage.Offset<road.Length)
                return new Passage {Road=road,Distance=lengthFromEnd-road.Length+occupiedPassage.Offset,
                    Offset=occupiedPassage.Offset,Geometry=true,Half=occupiedPassage.Half,
                    Single=occupiedPassage.Single,Closed=occupiedPassage.Closed};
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
            roadEventTime+=dt; passageVoice=null; upcomingPassage=null;
            if(Reverse) return;
            var road=Lane;
            var turns=Turns;
            double distance=Lane.Length-Offset;
            bool sawExpansion=false;
            for(int i=0;i<65 && distance<131;i++) {
                if(upcomingPassage==null) upcomingPassage=MappedBarrierPassage(road,distance)??PointPassage(road,road.To,distance);
                var next=Choose(road,Choices(road,turns));
                if(next==null) break;
                if(upcomingPassage==null) upcomingPassage=WayPassage(road,next,distance);
                var widening=AddedLanes(road,next);
                if(!sawExpansion && widening!=null && distance<125 &&
                    !(SpecialRoad.TwoPlusOne(next) && (!SpecialRoad.TwoPlusOne(road) || road.Rules.Toward!=next.Rules.Toward))) {
                    sawExpansion=true;
                    if(expansionAnnounced!=next) {
                        expansionAnnounced=next;
                        string side=widening.Estimated ? "По оценке, полоса добавляется "+widening.Where+"." : "Полоса добавляется "+widening.Where+".";
                        SpecialMessage("Расширение через "+Math.Round(distance)+" метров. "+side);
                    }
                }
                turns=turns.Advance(road,next);
                distance+=next.Length; road=next;
            }
            ObservePassage();
            UpdateExitSeries(dt);
        }
        void ObservePassage() {
            var passage=upcomingPassage;
            if(passage==null) { passageBusy=false; occupiedPassage=null; passageAnnounced=null; return; }
            if(!passage.Same(passageAnnounced)) {
                passageAnnounced=passage;
                SpecialMessage("Сужение через "+Math.Round(passage.Distance)+" метров. "+
                    (passage.SignOnly ? "" : passage.Closed ? "Проезд слишком узок для машины." :
                        passage.Single ? "Проезд по очереди." : "Следите за краями полосы."));
            }
            if(passage.Closed) {
                occupiedPassage=passage;
                if(passage.Distance<gateDistance) { gateRoad=null; gateDistance=passage.Distance; }
                passageBusy=false;
                return;
            }
            if(!passage.Single || passage.Distance>42) { passageBusy=false; return; }
            if(passage.Geometry && passage.Same(occupiedPassage) && Lane==occupiedPassage.Road &&
                Offset>occupiedPassage.Offset+0.2) {
                passageBusy=false;
                return;
            }
            if(!passage.Same(occupiedPassage)) {
                occupiedPassage=passage;
                passageWaitUntil=roadEventTime+(passage.Priority>0 ? 2.4 : 6.0);
                passageOpenedUntil=passageWaitUntil+14;
                passageBusy=false;
            }
            if(roadEventTime>passageOpenedUntil && passage.Distance>4) {
                passageWaitUntil=roadEventTime+5.7;
                passageOpenedUntil=passageWaitUntil+14;
            }
            bool busy=roadEventTime<passageWaitUntil;
            if(busy!=passageBusy) {
                SpecialMessage(busy ? "В сужении встречная машина. Уступите." : "Встречная машина проехала. Сужение свободно.");
                passageBusy=busy;
            }
            double side=passage.Road.TrafficSide<0 ? 1 : -1;
            if(!busy) {
                double after=roadEventTime-passageWaitUntil;
                if(after<2.1) passageVoice=new TrafficVoice {Id=-19,Gain=(float)(0.23*(1-after/2.1)/(1+passage.Distance*0.034)),
                    Pan=(float)(side*0.72),Speed=8.2f,Doppler=0.94f,Clarity=0.45f};
                return;
            }
            if(passage.Distance<gateDistance) { gateRoad=null; gateDistance=passage.Distance; }
            double range=passage.Distance+Math.Max(0,passageWaitUntil-roadEventTime)*6.2;
            passageVoice=new TrafficVoice {Id=-19,Gain=(float)(0.69/(1+range*0.055)),Pan=(float)(side*0.52),
                Speed=8.2f,Doppler=1.045f,Clarity=0.71f};
        }
        bool PassageBlocks(Road current,Road next) {
            return passageBusy && upcomingPassage!=null && !upcomingPassage.Geometry &&
                (upcomingPassage.Point==current.To || upcomingPassage.Point==null && upcomingPassage.Road==next);
        }
        public string RoadGeometryStatus() {
            if(upcomingPassage!=null)
                return "Сужение через "+Math.Round(upcomingPassage.Distance)+" метров. "+
                    (passageBusy ? "Встречная машина в проезде. " : "");
            return lastNarrowHalf<Lane.HalfWidth-0.30 || IsNarrowWay(Lane) || activePassage==Lane ? "Узкий участок дороги. " : "";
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
        static string ExitName(ExitOption option,int index) {
            return ExitOrdinal(index)+" съезд "+(option.Side<0 ? "налево" : "направо")+
                (option.Label=="" ? "" : ", "+option.Label);
        }
        void ResetRoadGeometry() {
            alignmentPending=exitScanDelay=0; upcomingPassage=passageAnnounced=occupiedPassage=null;
            lastNarrowHalf=double.PositiveInfinity;
            passageBusy=false; passageVoice=null; expansionAnnounced=activePassage=null;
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
                    exitSeries.TargetStation=TrafficStation+target.Distance;
                    return;
                }
                exitSeries=new ExitSeries {Options=options.ToArray(),Target=target,TargetStation=TrafficStation+target.Distance};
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
                ExitNotice="Продолжайте до следующего. Нужен "+ExitName(series.Target,target)+".";
                return;
            }
        }
        string PlannedCloseExit() {
            var series=exitSeries;
            if(series==null || series.TargetStation<TrafficStation-0.2) return "";
            int index=Array.IndexOf(series.Options,series.Target);
            return "Через "+Math.Round(Math.Max(0,series.TargetStation-TrafficStation))+" м "+ExitOrdinal(index)+
                " съезд "+(series.Target.Side<0 ? "налево." : "направо.");
        }
        public string NearbyExitStatus() {
            if(manualExitSeries!=null && manualExitSeries.FirstPassed) {
                int chosen=Array.IndexOf(manualExitSeries.Options,manualExitSeries.Target);
                return "Выбран "+ExitName(manualExitSeries.Target,chosen)+", "+
                    Math.Round(Math.Max(0,manualExitSeries.TargetStation-TrafficStation))+" метров. ";
            }
            if(exitSeries!=null && exitSeries.FirstPassed) return PlannedCloseExit()+" ";
            foreach(int side in new[] {-1,1}) {
                var nearby=NearbyExits(side);
                if(nearby.Count<2 || nearby[0].Distance>155) continue;
                string list=string.Join(". ",nearby.Select((exit,i)=>ExitName(exit,i)+", "+Math.Round(exit.Distance)+" метров"));
                var armed=nearby.FindIndex(exit=>exit.Approach==branchApproach && exit.Link==branchExit);
                return list+". "+(armed<0 ? "" : "Выбран "+ExitName(nearby[armed],armed)+". ");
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
            manualExitSeries=new ExitSeries {Options=nearby.ToArray(),Target=option,TargetStation=TrafficStation+option.Distance};
            BranchSelected=side;
            ExitNotice="Выбран "+ExitName(option,chosen)+"."+(chosen>0 && nearby[0].Approach!=option.Approach ?
                " До первого съезда держитесь полосы для движения прямо." : "");
            return true;
        }
    }
}

