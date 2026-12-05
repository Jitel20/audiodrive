using System;
using System.Collections.Generic;

namespace AudioDrive {
    sealed partial class Drive {
        public bool AutopilotActive { get; private set; }
        public bool AutopilotAccelerating { get; private set; }
        public string AutopilotNotice { get; private set; }
        string autopilotFault;
        double autopilotLaneRetry, autopilotWait, autopilotStall;

        public string EnableAutopilot() {
            if(Route==null) return "Сначала постройте маршрут.";
            if(!EngineRunning) return "Для автопилота сначала запустите двигатель клавишей E.";
            if(Arrived) return "Вы уже на месте. Постройте новый маршрут.";
            if(OffRoute || RouteIndex<0 && (Route.Roads[0]!=Lane.Back || !CanTurnAround(Lane,Offset,Turns)))
                return "Сначала перестройте маршрут от текущего положения.";
            CancelCruise();
            AutopilotActive=true;
            AutopilotNotice=autopilotFault=null;
            autopilotWait=autopilotLaneRetry=autopilotStall=0;
            branchApproach=branchExit=null;
            branchSide=0;
            manualExitSeries=null;
            oncomingConfirmRoad=null;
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
            if(Math.Abs(moved)<0.002 && Speed<0.08) autopilotStall+=dt; else autopilotStall=0;
            if(autopilotStall>120 && autopilotFault==null) autopilotFault="Проезд остаётся заблокированным.";
            if(Arrived) {
                StopAutopilot();
                AutopilotNotice="Автопилот завершил поездку.";
            } else if(autopilotFault!=null && Speed<=0.08) {
                string reason=autopilotFault;
                StopAutopilot();
                AutopilotNotice="Автопилот остановился. "+reason;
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
        int AutopilotTurnLane(Road approach,Road next,int lane) {
            if(approach.Rules.Total<=0) return 0;
            int side=BranchSide(approach,next);
            if(AutopilotLaneAllows(approach,side,lane)) return lane;
            int best=0;
            for(int i=1;i<=approach.Rules.Total;i++) {
                if(approach.Rules.FlowAt(i)!=LaneFlow.WithTraffic || UseAt(approach,i)!=LaneUse.General ||
                    !AutopilotLaneAllows(approach,side,i)) continue;
                if(best==0 || Math.Abs(lane-i)<Math.Abs(lane-best)) best=i;
            }
            return best;
        }
        bool AutopilotLaneAllows(Road road,int side,int lane) {
            if(road.Rules.Total<=0) return road!=Lane || CurrentFlow!=LaneFlow.Oncoming;
            var flow=road.Rules.FlowAt(lane);
            if(road==Lane && flow==LaneFlow.Shared && SharedTurn) return road.Features.SharedAllows(side);
            if(flow==LaneFlow.Oncoming || flow==LaneFlow.Unknown && road.Rules.FirstLane>0) return false;
            return road.Features==null || road.Features.LaneAllows(side,lane,road.Rules.FirstLane,road.Rules.Toward)!=false;
        }
        double AutopilotGoal(double physicalLimit,double grip,double dt,out int steer) {
            steer=0;
            if(autopilotFault!=null || RouteIndex<0 || Reverse || Arrived) return 0;
            double target=Math.Min(physicalLimit,SpeedLimit.Kph/3.6);
            if(requestedLane>0) target=Math.Min(target, Lane.Rules.LimitAt(requestedLane).Kph/3.6);
            double distance=Lane.Length-Offset;
            double lookahead=Math.Max(150,Speed*Speed/4+35);
            if(CurrentFlow==LaneFlow.Oncoming) steer=ReturnDirection;
            var drop=Traffic==null ? null : Traffic.Narrowing;
            if(drop!=null && drop.Distance<Math.Max(38,Speed*6) &&
                drop.Ends(drop.Road.Rules.LaneAt(Lateral,drop.Road.HalfWidth))) steer=-drop.Side;
            bool laneBlocked=false;
            int routeEnd=Route.Roads.Length-1;
            for(int i=RouteIndex;i<routeEnd && distance<lookahead;i++) {
                var from=Route.Roads[i];
                var to=Route.Roads[i+1];
                double angle=Math.Abs(Angle(to.Angle-from.Angle));
                double nextSpeed=to.Rules.LimitAt(to.Rules.DrivingLane(to.Rules.LaneAt(Lateral,to.HalfWidth))).Kph/3.6;
                if(angle>=0.16) nextSpeed=Math.Min(nextSpeed,CornerSpeed(from,to,angle,grip)*0.94);
                target=Math.Min(target,BrakingTarget(nextSpeed,distance-2));
                int approachLane=from.Rules.LaneAt(Lateral,from.HalfWidth);
                bool correct=AutopilotLaneAllows(from,BranchSide(from,to),approachLane);
                if(!correct && (from==Lane || from.Rules.Total==Lane.Rules.Total && from.Rules.FirstLane==Lane.Rules.FirstLane &&
                    string.Equals(from.Name,Lane.Name,StringComparison.OrdinalIgnoreCase))) {
                    int wanted=AutopilotTurnLane(from,to,approachLane);
                    if(steer==0 && wanted>0) steer=Math.Sign(wanted-approachLane);
                    target=Math.Min(target,BrakingTarget(0,distance-2.7));
                    laneBlocked=from==Lane && distance<5;
                    break;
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
            if(Traffic!=null)
                target=Traffic.Alert ? 0 : Math.Min(target,BrakingTarget(0,Traffic.ForwardRoom(this)-1.8-Speed*0.55));
            if(drop!=null && drop.Ends(drop.Road.Rules.LaneAt(Lateral,drop.Road.HalfWidth)))
                target=Math.Min(target,BrakingTarget(0,drop.Distance-2.0));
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
