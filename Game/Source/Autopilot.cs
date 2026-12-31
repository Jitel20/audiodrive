using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace AudioDrive {
    sealed partial class Drive {
        public bool AutopilotActive { get; private set; }
        public bool AutopilotAccelerating { get; private set; }
        public string AutopilotNotice { get; private set; }
        string autopilotFault;
        double autopilotLaneRetry, autopilotWait, autopilotStall, lanePlanRefresh;
        int lanePlanIndex=-1;
        int[] plannedSteering;
        static readonly ConditionalWeakTable<Road,Dictionary<Road,bool>> medianLinks=new ConditionalWeakTable<Road,Dictionary<Road,bool>>();

        public string EnableAutopilot() {
            if(Route==null) return "Сначала постройте маршрут.";
            if(!EngineRunning) return "Автопилот недоступен.";
            if(Arrived) return "Вы уже на месте. Постройте новый маршрут.";
            if(OffRoute || RouteIndex<0 && (Route.Roads[0]!=Lane.Back || !CanTurnAround(Lane,Offset,Turns)))
                return "Сначала перестройте маршрут от текущего положения.";
            CancelCruise();
            AutopilotActive=true;
            AutopilotNotice=autopilotFault=null;
            autopilotWait=autopilotLaneRetry=autopilotStall=0;
            lanePlanIndex=-1;
            branchApproach=branchExit=null;
            branchSide=0;
            manualExitSeries=null;

            if(requestedLane>0 && Lane.Rules.FlowAt(requestedLane)==LaneFlow.Oncoming) {
                requestedLane=0;
                selectedLane=PhysicalLane;
            }
            return null;
        }
        public void StopAutopilot() {
            if(AutopilotActive && requestedLane>0) {
                selectedLane=PhysicalLane;
                requestedLane=0;
                lateralSpeed=0;
            }
            AutopilotActive=AutopilotAccelerating=false;
            autopilotFault=null;
        }
        void PrepareAutopilot() {
            AutopilotNotice=null;
            AutopilotAccelerating=false;
            if(!AutopilotActive || autopilotFault!=null) return;
            if(Route==null || OffRoute) { autopilotFault="Маршрут недоступен."; return; }
            if(Reverse && Speed<=0.1) Reverse=false;
            if(RouteIndex<0 && !Reverse && Speed<=0.1 && !TurnAround()) autopilotFault="Не удалось развернуться.";
        }
        void FinishAutopilotTick(double dt,double moved) {
            if(!AutopilotActive) return;
            if(Math.Abs(moved)<0.002 && Speed<0.08 && !AtBorder && !AtPermit && !AtToll && !TollExitPending && FerryOptions().Length==0) autopilotStall+=dt; else autopilotStall=0;
            if(autopilotStall>120 && autopilotFault==null) autopilotFault="Проезд остаётся заблокированным.";
            if(Arrived) {
                StopAutopilot();
                AutopilotNotice=GameLanguage.Text("Автопилот завершил поездку.","Autopilot has finished the trip.");
            } else if(autopilotFault!=null && Speed<=0.08) {
                string reason=autopilotFault;
                StopAutopilot();
                AutopilotNotice=GameLanguage.Text("Автопилот остановился. ","Autopilot stopped. ")+InterfaceText.Translate(reason);
            }
        }
        Road AutopilotChoice(Road incoming,List<Road> legal) {
            if(Route==null || RouteIndex<0 || OffRoute || autopilotFault!=null) return null;
            int end=Math.Min(Route.Roads.Length-1,RouteIndex+100);
            for(int i=RouteIndex;i<end;i++)
                if(Route.Roads[i]==incoming) return legal.Contains(Route.Roads[i+1]) ? Route.Roads[i+1] : null;
            return null;
        }
        static double BrakingTarget(double target,double distance) {
            return Math.Sqrt(target*target+5.2*Math.Max(0,distance));
        }
        static bool AdvertisesTurn(Road road,int side) {
            for(int i=road.Rules.DrivingFirstLane;i<=road.Rules.LastLane;i++)
                if(road.Features.LaneAllows(side,i,road.Rules.FirstLane,road.Rules.Toward)==true) return true;
            return false;
        }
        static bool PermittedLane(Road road,int lane,bool service) {
            var use=UseAt(road,lane);
            return use==LaneUse.General || service && use==LaneUse.Bus;
        }
        static bool MarkedAutopilotLaneAllows(Road road,Road next,int lane,bool service) {
            if(road.Rules.Total<=0) return true;
            var flow=road.Rules.FlowAt(lane);
            if(lane<=0 || !PermittedLane(road,lane,service) || flow==LaneFlow.Oncoming ||
                flow==LaneFlow.Unknown && road.Rules.FirstLane>0) return false;
            int side=BranchSide(road,next);
            if(flow==LaneFlow.Shared && road.Features!=null && road.Features.SharedTurnOnly)
                return road.Features.SharedAllows(side);
            if(road.Features==null || road.Features.Turn==null || road.Rules.Toward!=road.Features.Turn.Length) return true;
            if(side!=0 && road.Features.HasReverseArrow && next.Features!=null && next.Features.Exit) {
                var links=medianLinks.GetOrCreateValue(road);
                lock(links) {
                    bool reversal;
                    if(!links.TryGetValue(next,out reversal))
                        links.Add(next,reversal=SpecialRoad.FindMedian(road,next,TurnState.Empty)!=null);
                    if(reversal) return road.Features.LaneAllowsReversal(lane,road.Rules.FirstLane,road.Rules.Toward);
                }
            }

            Road other=null,straight=null;
            int exits=0;
            double angle=Angle(next.Angle-road.Angle);
            bool sameWayContinues=false;
            foreach(var exit in road.To.Roads) {
                if(exit==road.Back || !RoadLinks.Legal(road,exit)) continue;
                exits++;
                if(exit!=next) other=exit;
                int exitSide=BranchSide(road,exit);
                if(exitSide==0) straight=exit;
                if(exitSide==0 && exit.WayId!=0 && exit.WayId==road.WayId) sameWayContinues=true;
            }
            // A single OSM way can carry turn tags across intermediate geometry nodes.
            if(side==0 && (exits<=1 || sameWayContinues && !road.WayEnd)) return true;
            bool through=AdvertisesTurn(road,0);
            if(exits==2 && !AdvertisesTurn(road,side)) {
                // Lane arrows at a shallow fork describe the exits relative to each other.
                int relative=angle<Angle(other.Angle-road.Angle) ? -1 : 1;
                if(!through && side==0 && Math.Abs(angle)<=0.48 && AdvertisesTurn(road,relative))
                    side=relative;
                else if(through && straight==null && Math.Abs(angle)<=0.48 && AdvertisesTurn(road,BranchSide(road,other)))
                    side=0;
                else if(sameWayContinues && !road.WayEnd && side!=0)
                    return lane==(side<0 ? road.Rules.DrivingFirstLane : road.Rules.LastLane);
            }
            return road.Features.LaneAllows(side,lane,road.Rules.FirstLane,road.Rules.Toward)!=false;
        }
        static bool AutopilotTransitionAllows(Road road,Road next,int lane,bool service=false) {
            var connections=LaneConnections.Between(road,next);
            if(connections==null ? !MarkedAutopilotLaneAllows(road,next,lane,service) :
                !connections.Carry(road,next,lane).HasValue || road.Rules.FlowAt(lane)==LaneFlow.Oncoming ||
                !PermittedLane(road,lane,service)) return false;
            int carried=CarriedAutopilotLane(road,next,lane,Angle(next.Angle-road.Angle));
            return PermittedLane(next,carried,service) && next.Rules.FlowAt(carried)!=LaneFlow.Oncoming;
        }
        bool AutopilotLaneAllows(Road road,Road next,int lane) {
            if(road==Lane && CurrentFlow==LaneFlow.Oncoming)return false;
            if(AutopilotTransitionAllows(road,next,lane,Service!=null))return true;
            // Ordinary turn arrows may omit the entrance to a separate PSV carriageway.
            return DedicatedEntry(road,next) && lane==EntryLane(road,next);
        }
        static int CarriedAutopilotLane(Road from,Road to,int lane,double angle) {
            var mapped=LaneConnections.Between(from,to);
            if(mapped!=null) {
                var carry=mapped.Carry(from,to,lane);
                if(carry.HasValue) return carry.Value;
            }
            var drop=LaneNarrowing.Drop(from,to,0);
            if(drop!=null && from.Rules.FlowAt(lane)==LaneFlow.WithTraffic) return LaneAfterDrop(to,drop.Carry(lane));
            var widening=AddedLanes(from,to);
            if(widening!=null && from.Rules.FlowAt(lane)==LaneFlow.WithTraffic) return widening.Carry(from,to,lane);
            if(SameLaneLayout(from,to) && (from.WayId==to.WayId || Math.Abs(angle)<=0.28))
                return to.Rules.CarriagewayLane(lane);
            double projected=(from.Rules.Center(lane,from.HalfWidth)+from.AxisEnd)*Math.Cos(angle)-to.AxisStart;
            return to.Rules.DrivingLane(to.Rules.LaneAt(projected,to.HalfWidth));
        }
        static int LaneAfterDrop(Road road,int lane) {
            return Enumerable.Range(road.Rules.DrivingFirstLane,road.Rules.LastLane-road.Rules.DrivingFirstLane+1)
                .Where(candidate=>road.Rules.FlowAt(candidate)==LaneFlow.WithTraffic && UseAt(road,candidate)==LaneUse.General)
                .OrderBy(candidate=>Math.Abs(candidate-lane)).DefaultIfEmpty(lane).First();
        }
        static bool CanPlanLaneChange(Road road,int from,int to,bool service=false) {
            var flow=road.Rules.FlowAt(to);
            if(to<=0 || to>road.Rules.Total || !PermittedLane(road,to,service) ||
                flow==LaneFlow.Oncoming || flow==LaneFlow.Reversible || flow==LaneFlow.Unknown && road.Rules.FirstLane>0) return false;
            var features=road.Features;
            if(features==null) return true;
            if(features.Divider==RoadDivider.Physical && CrossesCenter(road,road.Rules.Center(from,road.HalfWidth),
                road.Rules.Center(to,road.HalfWidth))) return false;
            return features.CanChange(from,to,road.Rules.FirstLane,road.Rules.Toward);
        }
        internal static Road NextLockedLaneRoad(Road road,int lane) {
            if(road.WayId==0 || lane<=0 || lane>road.Rules.Total) return null;
            return road.To.Roads.Find(next=>next!=road.Back && next.WayId==road.WayId &&
                SameLaneLayout(road,next) && RoadLinks.Legal(road,next) &&
                Math.Abs(Angle(next.Angle-road.Angle))<=0.45);
        }
        internal static bool CanLeaveStartingLane(Road road,int lane) {
            return lane<=0 || CanPlanLaneChange(road,lane,lane-1) || CanPlanLaneChange(road,lane,lane+1);
        }
        internal static bool LockedLaneCanFollow(Road road,Road next,int lane) {
            return AutopilotTransitionAllows(road,next,lane);
        }
        void PlanAutopilotLanes(double horizon) {
            var roads=Route.Roads;
            int end=RouteIndex;
            double distance=Lane.Length-Offset;
            while(end<roads.Length-1 && end<RouteIndex+100 && distance<horizon)
                distance+=roads[++end].Length;
            double[] nextCosts=null;
            if(Service!=null && end==roads.Length-1 && end>RouteIndex && roads[end].Rules.Toward>1) {
                int curb=CurbFor(roads[end]);
                nextCosts=Enumerable.Range(0,roads[end].Rules.Total+1).Select(n=>4.0*Math.Abs(curb-n)).ToArray();
            }
            for(int i=end-1;i>=RouteIndex;i--) {
                var road=roads[i]; var next=roads[i+1];
                double angle=Angle(next.Angle-road.Angle);
                int count=Math.Max(0,road.Rules.Total);
                var exitCosts=new double[count+1];
                for(int lane=0;lane<=count;lane++) {
                    if(!AutopilotLaneAllows(road,next,lane)) {
                        exitCosts[lane]=double.PositiveInfinity;
                        continue;
                    }
                    int carried=CarriedAutopilotLane(road,next,lane,angle);
                    double future=nextCosts==null ? 0 : nextCosts[carried];
                    // Still approach a blockage if no lane on this road can avoid it.
                    exitCosts[lane]=double.IsPositiveInfinity(future) ? 200 : future;
                }
                var costs=new double[count+1];
                if(i==RouteIndex) plannedSteering=new int[count+1];
                double changeCost=1+Math.Max(0,i-RouteIndex)*0.035;
                for(int lane=0;lane<=count;lane++) {
                    double best=exitCosts[lane];
                    int direction=0;
                    if(lane>0) for(int side=-1;side<=1;side+=2) {
                        for(int other=lane+side;other>0 && other<=count;other+=side) {
                            if(!CanPlanLaneChange(road,other-side,other,Service!=null)) break;
                            if(i==RouteIndex && other==lane+side &&
                                BarrierLimit(Lateral,road.Rules.Center(other,road.HalfWidth))<1) break;
                            double cost=exitCosts[other]+Math.Abs(other-lane)*changeCost;
                            if(cost<best) { best=cost; direction=side; }
                        }
                    }
                    costs[lane]=best;
                    if(i==RouteIndex) plannedSteering[lane]=direction;
                }
                nextCosts=costs;
            }
            if(nextCosts==null) plannedSteering=null;
        }
        int PlannedAutopilotSteering(double horizon,double dt) {
            lanePlanRefresh-=dt;
            if(lanePlanIndex!=RouteIndex || lanePlanRefresh<=0) {
                PlanAutopilotLanes(horizon);
                lanePlanIndex=RouteIndex;
                lanePlanRefresh=0.22;
            }
            return plannedSteering==null ? 0 : plannedSteering[PhysicalLane];
        }
        bool AutopilotHoldsLaneChange(Road next,int desiredLane) {
            int currentLane=PhysicalLane;
            if(next==null || desiredLane<=0 || currentLane==desiredLane || LaneNarrowing.Drop(Lane,next,0)!=null) return false;
            return !SameLaneLayout(Lane,next) || Math.Abs(Angle(next.Angle-Lane.Angle))>0.45 ||
                !CanPlanLaneChange(next,currentLane,desiredLane,Service!=null);
        }
        int AutopilotReturnToGeneralLane() {
            int lane=PhysicalLane;
            if(lane<=0) return shoulderTarget==0 ? 0 : -shoulderTarget;
            if(PermittedLane(Lane,lane,Service!=null)) return 0;
            for(int side=-1;side<=1;side+=2) {
                int adjacent=lane+side;
                if(Lane.Rules.FlowAt(adjacent)==LaneFlow.WithTraffic && CanPlanLaneChange(Lane,lane,adjacent,Service!=null))
                    return side;
            }
            return 0;
        }
        double AutopilotGoal(double physicalLimit,double grip,double dt,out int steer) {
            steer=0;
            if(autopilotFault!=null || RouteIndex<0 || Reverse || Arrived) return 0;
            double target=Math.Min(physicalLimit,SpeedLimit.Kph/3.6);
            if(requestedLane>0) target=Math.Min(target, Lane.Rules.LimitAt(requestedLane).Kph/3.6);
            double distance=Lane.Length-Offset;
            double lookahead=Math.Max(150,Speed*Speed/4+35);
            steer=CurrentFlow==LaneFlow.Oncoming ? ReturnDirection : PlannedAutopilotSteering(Math.Max(260,lookahead),dt);
            if(Service!=null && RouteIndex==Route.Roads.Length-1 && !ChangingLane &&
                Math.Abs(Route.DestinationOffset-Offset)<Math.Max(150,Speed*10))
                steer=Math.Sign(ServiceCurb-PhysicalLane);
            if(steer==0) steer=AutopilotReturnToGeneralLane();
            bool laneBlocked=!PermittedLane(Lane,PhysicalLane,Service!=null);
            if(laneBlocked) target=Math.Min(target,steer!=0 || ChangingLane ? 3.5 : 0);
            int routeEnd=Route.Roads.Length-1;
            if(RouteIndex<routeEnd) {
                int desiredLane=requestedLane>0 ? requestedLane : steer==0 ? 0 : PhysicalLane+steer;
                if(AutopilotHoldsLaneChange(Route.Roads[RouteIndex+1],desiredLane))
                    target=Math.Min(target,BrakingTarget(0,distance-1.8));
            }
            int forecastLane=PhysicalLane;
            for(int i=RouteIndex;i<routeEnd && distance<lookahead;i++) {
                var from=Route.Roads[i];
                var to=Route.Roads[i+1];
                double turnAngle=Angle(to.Angle-from.Angle);
                double angle=Math.Abs(turnAngle);
                int carried=CarriedAutopilotLane(from,to,forecastLane,turnAngle);
                double nextSpeed=to.Rules.LimitAt(carried).Kph/3.6;
                if(i==RouteIndex && requestedLane>0) {
                    carried=CarriedAutopilotLane(from,to,requestedLane,turnAngle);
                    nextSpeed=Math.Min(nextSpeed,to.Rules.LimitAt(carried).Kph/3.6);
                }
                forecastLane=carried;
                if(angle>=0.16) nextSpeed=Math.Min(nextSpeed,CornerSpeed(from,to,angle,grip)*0.94);
                target=Math.Min(target,BrakingTarget(nextSpeed,distance-Math.Max(2,Speed*0.65)));
                if(i==RouteIndex && !AutopilotLaneAllows(from,to,PhysicalLane)) {
                    target=Math.Min(target,BrakingTarget(0,distance-2.7));
                    laneBlocked=distance<5;
                }
                distance+=i+1==routeEnd ? Route.DestinationOffset : to.Length;
            }
            if(RouteIndex==routeEnd) distance=Math.Max(0,Route.DestinationOffset-Offset);
            if(RouteIndex==routeEnd || RemainingAutopilotDistance(lookahead,out distance))
                target=Math.Min(target,BrakingTarget(0.45,distance-0.1));
            if(RoadControls.Approach!=null && RoadControls.Blocks(RoadControls.Approach)) {
                double line=Math.Min(1.4,RoadControls.Approach.Length*0.45);
                target=Math.Min(target,BrakingTarget(0,RoadControls.Distance-line-0.14));
            }
            if(laneBlocked && Speed<0.3) autopilotWait+=dt;
            else autopilotWait=0;
            if(autopilotWait>20) autopilotFault="Не удалось занять полосу для поворота.";
            if(CurrentFlow==LaneFlow.Oncoming) target=Math.Min(target,3.5);
            autopilotLaneRetry-=dt;
            if(steer==0 || ChangingLane || autopilotLaneRetry>0) steer=0;
            else autopilotLaneRetry=0.75;
            return autopilotFault==null ? target : 0;
        }
        bool RemainingAutopilotDistance(double horizon,out double distance) {
            distance=Lane.Length-Offset;
            for(int i=RouteIndex+1;i<Route.Roads.Length && distance<horizon;i++) {
                if(i==Route.Roads.Length-1) { distance+=Route.DestinationOffset; return distance<horizon; }
                distance+=Route.Roads[i].Length;
            }
            return false;
        }
    }
}
