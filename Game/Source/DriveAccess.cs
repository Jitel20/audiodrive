using System;
using System.Linq;

namespace AudioDrive {
    sealed partial class Drive {
        const double GatePhaseSeconds=30;
        double streetTime,shoulderCueAt,gateClock,gateGap;
        bool gateWasClosed;
        int shoulderTarget;
        bool shoulderWasOccupied;
        Road gateApproach,audibleGate;
        public bool GateOpeningSound { get; private set; }
        public bool GateClosingSound { get; private set; }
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
        public bool OnShoulder { get { return Math.Abs(ShoulderMix)>0.56; } }
        static readonly ShoulderSpec InferredShoulder=new ShoulderSpec {Width=1.4,Surface="gravel"};
        ShoulderSpec RoadShoulder(int side) {
            if(side==0) return null;
            var access=Lane.Access;
            if(access!=null) {
                if(access.Edge(side)!=LaneUse.General || (side<0 ? access.NoLeftShoulder : access.NoRightShoulder)) return null;
                var mapped=access.Shoulder(side);
                if(mapped!=null) return mapped;
            }
            return (Lane.Context&(RoadContext.Bridge|RoadContext.Viaduct|RoadContext.Tunnel|RoadContext.Ford|RoadContext.ParkingStructure))!=0 ? null : InferredShoulder;
        }
        bool ShoulderOpen(int side) {
            var info=RoadShoulder(side);
            if(info==null) return false;
            return !info.Kerb || From.LoweredKerb && Offset<2.7 || Lane.To.LoweredKerb && Lane.Length-Offset<2.7;
        }
        bool AskForShoulder(int side) {
            var info=RoadShoulder(side);
            if(info==null || Reverse) return false;
            if(Speed*3.6>20.001) { SteeringRejected=side; return true; }
            if(!ShoulderOpen(side)) {
                SpecialMessage("Высокий бордюр. Съезд в этом месте закрыт.");
                BarrierContact=true; LaneLimit=side; return true;
            }
            double target=side*(Lane.HalfWidth+Math.Min(0.65,info.Width*0.57));
            if(BarrierLimit(Lateral,target)<1) {
                SpecialMessage("Съезд перекрыт ограждением.");
                BarrierContact=true; LaneLimit=side; return true;
            }
            requestedLane=0; shoulderTarget=side; branchApproach=branchExit=null; branchSide=0; manualExitSeries=null;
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
                shoulderTarget=0; alignmentPending=2.6; wheel=0; return false;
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
                if(info!=null) SpecialMessage(info.Label+GameLanguage.Text(". Вы можете остановиться и отдохнуть.",". You can stop here to rest."));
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
            string height=level==0 ? "" : level>0 ? GameLanguage.Text("Над уровнем улицы. ","Above street level. ") : GameLanguage.Text("Ниже уровня улицы. ","Below street level. ");
            string result=gateApproach==null ? "" : GameLanguage.Text("Ограждение через ","Barrier in ")+Math.Round(gateGap)+GameLanguage.Text(" метров. "," meters. ")+
                GateDescription(gateApproach,gateWasClosed)+" ";
            if(Lane.Access==null || PhysicalLane<=0) return height+result;
            var current=UseAt(Lane,PhysicalLane);
            if(current!=LaneUse.General) result+=RoadAccess.Label(current)+". ";
            foreach(int side in new[] {-1,1}) {
                int adjacent=PhysicalLane+side;
                LaneUse use=adjacent<1 || adjacent>Lane.Rules.Total ? Lane.Access.Edge(side) : UseAt(Lane,adjacent);
                if(use!=LaneUse.General) result+=(side<0 ? GameLanguage.Text("Слева ","On the left: ") : GameLanguage.Text("Справа ","On the right: "))+RoadAccess.Label(use)+". ";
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
            return use==LaneUse.General ? "" : GameLanguage.Text("При повороте пересекается ","Turning crosses a ")+
                RoadAccess.Label(use)+GameLanguage.Text(". Уступите, если там есть транспорт. ",". Give way to traffic in that lane. ");
        }
        double GateWait { get { return Math.Max(0,GatePhaseSeconds-gateClock%(2*GatePhaseSeconds)); } }
        Road requestedFrom,requestedTo,approvedFrom,approvedTo;
        double permitGap;
        internal bool PublicService;
        TaxiPoint lastTarget;
        Spot DeliveryAddress;
        internal void SetDeliveryTarget(World world,TaxiPoint value) {
            if(lastTarget==value) return;
            lastTarget=value;
            DeliveryAddress=value==null ? null : value.Resolve(world);
        }
        internal bool AtPermit { get { return requestedFrom!=null && permitGap<=5 && Speed<=0.1; } }
        internal static bool PermitEntry(Road from,Road next) {
            if(next==null) return false;
            bool inside=from.Access!=null && from.Access.Permit;
            if(inside && !(from.Access.Restriction==RoadRestriction.Delivery && (from.To.Gate==EntranceGate.Permit || next.Access!=null && next.Access.Restriction==RoadRestriction.Permit))) return false;
            return next.Access!=null && next.Access.Permit ||
                (from.To.Gate==EntranceGate.Permit || from.To.Gate==EntranceGate.Delivery) && RoadLinks.GateAffects(from,next);
        }
        bool NeedsPermit(Road from,Road next) {
            if(PublicService || !PermitEntry(from,next) || from==approvedFrom && next==approvedTo) return false;
            if(DeliveryAddress!=null && from.To.Gate!=EntranceGate.Permit && (next.Access==null || next.Access.Restriction!=RoadRestriction.Permit) && (from.To.Gate==EntranceGate.Delivery ||
                next.Access!=null && next.Access.Restriction==RoadRestriction.Delivery) &&
                (Route!=null && Route.Address!=null && MapLocation.Distance(DeliveryAddress,Route.Address.X,Route.Address.Y)<=10 ||
                 MapLocation.Distance(DeliveryAddress,from.To.X,from.To.Y)<=100)) return false;
            return true;
        }
        internal void ApprovePermit() {
            if(!AtPermit) return;
            approvedFrom=requestedFrom; approvedTo=requestedTo;
            requestedFrom=requestedTo=null;
        }
        bool AccessBlocked(Road from,Road next) {
            return NeedsPermit(from,next) || RoadLinks.GateBlocks(from,next) ||
                from.To.Gate==EntranceGate.Timed && RoadLinks.GateAffects(from,next) && GateWait>0;
        }
        string GateDescription(Road road,bool closed) {
            if(road==requestedFrom) return GameLanguage.Text("Требуется разрешение на проезд. Остановитесь и нажмите F11.","Access permission required. Stop and press F11.");
            if(road.To.Gate==EntranceGate.Closure || road.To.Gate==EntranceGate.Closed) return GameLanguage.Text("Проезд закрыт для автомобиля.","Closed to motor vehicles.");
            return closed ? GameLanguage.Text("Ворота закрыты. Открытие примерно через ","Gate closed. It opens in about ")+Math.Ceiling(GateWait)+GameLanguage.Text(" секунд."," seconds.") :
                GameLanguage.Text("Ворота открыты. Проезд разрешён.","Gate open. You may proceed.");
        }
        void ObserveAccess(double dt) {
            streetTime+=dt; gateClock+=dt; GateOpeningSound=false; GateClosingSound=false;
            var road=Reverse ? Lane.Back : Lane;
            var turns=Turns;
            double distance=Reverse ? Offset : Lane.Length-Offset;
            var previousRequest=requestedFrom;
            requestedFrom=requestedTo=null;
            Road gate=null;
            bool closed=false;
            double gap=0;
            for(int i=0;i<72 && distance<Math.Max(110,Speed*Speed/6.4+35);i++) {
                var next=Reverse ? null : Choose(road,Choices(road,turns));
                bool request=NeedsPermit(road,next);
                if(request) { requestedFrom=road; requestedTo=next; permitGap=distance; }
                if(request || RoadLinks.GateBlocks(road,next) || road.To.Gate==EntranceGate.Timed && RoadLinks.GateAffects(road,next)) {
                    bool blocked=AccessBlocked(road,next);
                    if(gate==null || request) { gate=road; gap=distance; closed=blocked; }
                    if(blocked) {
                        if(distance<gateDistance) { gateRoad=null; gateDistance=distance; }
                        break;
                    }
                }
                if(next==null) break;
                turns=turns.Advance(road,next);
                distance+=next.Length; road=next;
            }
            if(gate!=null && (gate!=gateApproach || closed!=gateWasClosed || requestedFrom!=previousRequest)) {
                string range=gate!=gateApproach && gap>4 ? GameLanguage.Text($"Через {Math.Round(gap)} метров. ",$"In {Math.Round(gap)} meters. ",$"Za {Math.Round(gap)} metrów. ") : "";
                SpecialMessage(range+GateDescription(gate,closed));
            }
            GateClosingSound=gate!=null && gate==gateApproach && closed && !gateWasClosed && gap<=12;
            gateApproach=gate; gateGap=gap; gateWasClosed=closed;
            if(gate!=null && !closed && gap<=12 && gate!=audibleGate) {
                audibleGate=gate;
                GateOpeningSound=true;
            }
            if(gate==null || closed || gap>20) audibleGate=null;
        }
        void ResetAccess() {
            shoulderTarget=0; shoulderWasOccupied=false;
            requestedFrom=requestedTo=approvedFrom=approvedTo=null;
            gateApproach=audibleGate=null; GateOpeningSound=false; GateClosingSound=false;
            streetTime=shoulderCueAt=gateGap=0; gateWasClosed=false;
        }
    }
}

