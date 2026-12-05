using System;
using System.Linq;

namespace AudioDrive {
    sealed partial class Drive {
        readonly LevelScene levels;
        TrafficVoice layerVoice,sideVehicle;
        double streetTime,levelSampleAt,sideStation,sideVehicleSpeed,nextSideVehicle;
        int shoulderTarget,vehicleSide,sideId=-100;
        double shoulderCueAt,gateLastTime;
        bool shoulderWasOccupied,sideWaiting;
        LaneUse vehicleKind;
        Road vehicleRoad,gateApproach,audibleGate;
        public bool GateOpeningSound { get; private set; }
        public RoadSound ShoulderSurface {
            get {
                var info=RoadShoulder(Math.Sign(Lateral));
                return info==null ? RoadSound.Asphalt : AudioMix.Classify(info.Surface);
            }
        }
        public bool GrassShoulder {
            get { var info=RoadShoulder(Math.Sign(Lateral)); return info!=null && info.Surface=="grass"; }
        }
        public double ShoulderMix {
            get {
                int side=Math.Sign(Lateral);
                var info=RoadShoulder(side);
                if(info==null) return 0;
                return side*Math.Max(0,Math.Min(1,(Math.Abs(Lateral)-Lane.HalfWidth+0.34)/Math.Min(0.82,info.Width)));
            }
        }
        ShoulderSpec RoadShoulder(int side) { return Lane.Access==null || side==0 ? null : Lane.Access.Shoulder(side); }
        bool ShoulderOpen(int side) {
            var info=RoadShoulder(side);
            if(info==null) return false;
            return !info.Kerb || From.LoweredKerb && Offset<2.7 || Lane.To.LoweredKerb && Lane.Length-Offset<2.7;
        }
        bool AskForShoulder(int side) {
            var info=RoadShoulder(side);
            if(info==null || Reverse) return false;
            if(!ShoulderOpen(side)) {
                SpecialMessage("Высокий бордюр. Съезд в этом месте закрыт.");
                BarrierContact=true; LaneLimit=side; return true;
            }
            double target=side*(Lane.HalfWidth+Math.Min(0.65,info.Width*0.57));
            if(BarrierLimit(Lateral,target)<1) {
                SpecialMessage("Съезд перекрыт ограждением.");
                BarrierContact=true; LaneLimit=side; return true;
            }
            requestedLane=0; shoulderTarget=side;
            return true;
        }
        bool ShoulderSteering(double dt,int pressed,bool handbrake) {
            if(shoulderTarget==0) return false;
            int side=shoulderTarget;
            var info=RoadShoulder(side);
            if(info==null) { shoulderTarget=0; return false; }
            if(pressed==-side) {
                if(info.Kerb && !ShoulderOpen(side)) {
                    SpecialMessage("Бордюр. Вернитесь через понижение.");
                    return true;
                }
                shoulderTarget=0; wheel=0; return false;
            }
            double target=side*(Lane.HalfWidth+Math.Min(info.Soft ? 0.85 : 0.60,info.Width*0.57));
            if(Speed>0.30 && !handbrake) {
                double rate=Math.Min(1.45,Speed*0.40+0.12);
                Lateral=Approach(Lateral,target,dt*rate);
            }
            return true;
        }
        void ShoulderBounds(double edge,ref double left,ref double right) {
            if(upcomingPassage!=null && upcomingPassage.Distance<12 || edge<Lane.HalfWidth-0.83) return;
            var a=RoadShoulder(-1); var b=RoadShoulder(1);
            if(a!=null && (ShoulderOpen(-1) || shoulderTarget==-1 && Lateral< -Lane.HalfWidth))
                left=Math.Max(left,Lane.HalfWidth+Math.Min(a.Width*0.88,1.35));
            if(b!=null && (ShoulderOpen(1) || shoulderTarget==1 && Lateral>Lane.HalfWidth))
                right=Math.Max(right,Lane.HalfWidth+Math.Min(b.Width*0.88,1.35));
        }
        void ShoulderChanged() {
            bool occupied=Math.Abs(ShoulderMix)>0.47;
            if(occupied && !shoulderWasOccupied) {
                var info=RoadShoulder(Math.Sign(Lateral));
                if(info!=null) SpecialMessage(info.Label+". Снизьте скорость и вернитесь в полосу.");
            } else if(!occupied && shoulderWasOccupied && streetTime>shoulderCueAt) {
                SpecialMessage("Вы вернулись на дорожное полотно.");
                shoulderCueAt=streetTime+1.7;
            }
            shoulderWasOccupied=occupied;
        }
        static LaneUse UseAt(Road road,int lane) { return road.Access==null ? LaneUse.General : road.Access.Use(road,lane); }
        public string AccessStatus() {
            if(Math.Abs(ShoulderMix)>0.42) return RoadShoulder(Math.Sign(Lateral)).Label+". ";
            int level=RoadLinks.Level(Lane);
            string height=level==0 ? "" : level>0 ? "Над уровнем улицы. " : "Ниже уровня улицы. ";
            string result=gateApproach!=null ? (gateApproach.To.Gate==EntranceGate.Closed ? "Закрытые ворота через " :
                "Доступный въезд с воротами через ")+Math.Round(Math.Max(0,GateDistance()))+" метров. " : "";
            if(Lane.Access==null || PhysicalLane<=0) return height+result;
            var current=UseAt(Lane,PhysicalLane);
            if(current!=LaneUse.General) result+=RoadAccess.Label(current)+". ";
            foreach(int side in new[] {-1,1}) {
                int adjacent=PhysicalLane+side;
                LaneUse use=adjacent<1 || adjacent>Lane.Rules.Total ? Lane.Access.Edge(side) : UseAt(Lane,adjacent);
                if(use!=LaneUse.General) result+=(side<0 ? "Слева " : "Справа ")+RoadAccess.Label(use)+". ";
            }
            return height+result;
        }
        static LaneUse CrossedUse(Road road,int lane,int side) {
            if(road.Access==null || side==0) return LaneUse.General;
            for(int i=lane+side;i>=1 && i<=road.Rules.Total;i+=side) {
                var use=UseAt(road,i);
                if(use!=LaneUse.General) return use;
            }
            return road.Access.Edge(side);
        }
        public static string TurnAccessAdvice(Road from,int lane,int side) {
            var use=CrossedUse(from,lane,side);
            return use==LaneUse.General ? "" : "При повороте пересекается "+RoadAccess.Label(use)+". Уступите, если там есть транспорт. ";
        }
        double GateDistance() {
            if(gateApproach==null) return 0;
            if(gateApproach==Lane) return Lane.Length-Offset;
            double distance=Lane.Length-Offset;
            var road=Lane;
            var turns=Turns;
            for(int i=0;i<55 && distance<120;i++) {
                var next=Choose(road,Choices(road,turns));
                if(next==null) return 0;
                turns=turns.Advance(road,next);
                road=next; distance+=road.Length;
                if(road==gateApproach) return distance;
            }
            return 0;
        }
        bool ClosedAccessAhead(Road road,Road next) {
            return RoadLinks.GateBlocks(road,next);
        }
        void ObserveAccess(double dt) {
            streetTime+=dt; sideVehicle=null; GateOpeningSound=false;
            if(streetTime>=levelSampleAt) {
                layerVoice=levels.Sample(X,Y,Heading,Lane,streetTime);
                levelSampleAt=streetTime+0.20;
            }
            if(Reverse) return;
            var road=Lane;
            var turns=Turns;
            double distance=Lane.Length-Offset;
            Road gate=null;
            double gap=0;
            for(int i=0;i<65 && distance<110;i++) {
                var next=Choose(road,Choices(road,turns));
                if(road.To.Gate!=EntranceGate.None && RoadLinks.NodeApplies(road) &&
                    (road.To.Gate!=EntranceGate.Closed || ClosedAccessAhead(road,next))) {
                    gate=road; gap=distance; break;
                }
                if(next==null) break;
                turns=turns.Advance(road,next);
                distance+=next.Length; road=next;
            }
            if(gate!=null && gate!=gateApproach) {
                var message=gate.To.Gate==EntranceGate.Closed ? "Ворота закрыты. Остановитесь перед въездом." :
                    "Впереди доступный въезд с воротами.";
                SpecialMessage("Через "+Math.Round(gap)+" метров. "+message);
            }
            gateApproach=gate;
            if(gate!=null && gate.To.Gate==EntranceGate.Public && gap<=12 && gate!=audibleGate) {
                audibleGate=gate;
                GateOpeningSound=true;
            }
            if(gate==null || gap>20 && gate==audibleGate) audibleGate=null;
            if(gate!=null && gate.To.Gate==EntranceGate.Closed && gap<gateDistance) {
                gateRoad=null; gateDistance=gap;
            }
            ObserveSpecialTraffic(dt);
        }
        void ObserveSpecialTraffic(double dt) {
            var next=Choose(Lane,Choices(Lane));
            double distance=Lane.Length-Offset;
            int turn=next==null || distance>83 ? 0 : BranchSide(Lane,next);
            LaneUse kind=turn==0 ? LaneUse.General : CrossedUse(Lane,PhysicalLane,turn);
            int side=turn;
            bool watchedTurn=kind!=LaneUse.General;
            if(kind==LaneUse.General && Lane.Access!=null) {
                foreach(int sign in new[] {-1,1}) {
                    var nearby=CrossedUse(Lane,PhysicalLane,sign);
                    if(nearby==LaneUse.General) continue;
                    kind=nearby; side=sign; break;
                }
            }
            if(kind==LaneUse.General) { vehicleRoad=null; sideWaiting=false; return; }
            if(vehicleRoad==null || vehicleKind!=kind || vehicleSide!=side ||
                !SpecialRoad.SameCorridor(vehicleRoad,Lane) && Math.Abs(Angle(vehicleRoad.Angle-Lane.Angle))>0.25) {
                vehicleRoad=Lane; vehicleKind=kind; vehicleSide=side;
                sideVehicleSpeed=kind==LaneUse.Bicycle ? 5.4 : kind==LaneUse.Tram ? 10.2 : 9.4;
                sideStation=TrafficStation+(watchedTurn ? Math.Max(-18,distance-23) : -19);
                nextSideVehicle=streetTime+18; sideId--;
            }
            sideStation+=sideVehicleSpeed*dt;
            double along=sideStation-TrafficStation;
            if((along< -54 || along>100) && streetTime>=nextSideVehicle) {
                sideStation=TrafficStation+(watchedTurn ? Math.Max(-20,distance-23) : -28);
                along=sideStation-TrafficStation; nextSideVehicle=streetTime+20; sideId--;
            }
            if(along>= -60 && along<=110) {
                double strength=kind==LaneUse.Bicycle ? 0.49 : 0.68;
                double range=Math.Sqrt(along*along+9);
                sideVehicle=new TrafficVoice {Id=sideId,Use=kind,Speed=(float)sideVehicleSpeed,Clarity=along>0 ? 0.8f : 0.54f,
                    Pan=(float)(side*0.83/(1+range/38)),Gain=(float)(strength/(1+range*0.062)),
                    Doppler=(float)(1+Math.Sign(along)*(Speed-sideVehicleSpeed)*0.0022)};
            }
            bool blocked=watchedTurn && distance<33 && SpecialTrafficBlocks(next,distance);
            if(blocked && distance<gateDistance) { gateDistance=distance; gateRoad=null; }
            if(blocked!=sideWaiting) {
                if(blocked) SpecialMessage("Уступите. "+(side>0 ? "Справа" : "Слева")+" приближается "+RoadAccess.Vehicle(kind)+".");
                else if(watchedTurn) SpecialMessage("Транспорт прошёл. Можно повернуть.");
                sideWaiting=blocked;
            }
        }
        bool SpecialTrafficBlocks(Road next,double distance) {
            if(next==null || vehicleRoad==null || sideVehicle==null) return false;
            int side=BranchSide(Lane,next);
            if(side==0 || side!=vehicleSide || CrossedUse(Lane,PhysicalLane,side)!=vehicleKind) return false;
            double atJunction=sideStation-TrafficStation-distance;
            return atJunction> -sideVehicleSpeed*3.6-6 && atJunction<6;
        }
        void ApproachPublicGate(Road from,Road to) {
            if(from.To.Gate!=EntranceGate.Public || !RoadLinks.NodeApplies(from) || streetTime<gateLastTime) return;
            SpecialMessage(to.Access!=null && to.Access.Service ? "Ворота открыты. Продолжайте во двор." : "Ворота открыты. Проезд разрешён.");
            gateLastTime=streetTime+3;
        }
        void ResetAccess() {
            shoulderTarget=0; shoulderWasOccupied=false; sideWaiting=false;
            gateApproach=vehicleRoad=audibleGate=null; sideVehicle=layerVoice=null; GateOpeningSound=false;
            levelSampleAt=streetTime=gateLastTime=shoulderCueAt=0;
        }
    }
}

