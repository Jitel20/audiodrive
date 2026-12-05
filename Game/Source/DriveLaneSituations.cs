using System;
using System.Linq;

namespace AudioDrive {
    sealed partial class Drive {
        readonly LaneSignals laneSignals=new LaneSignals();
        double laneClock,medianStarted;
        MedianPath medianPath;
        int medianIndex;
        Road lastSignalRoad,lastTwoPlusWay;
        LaneSignal lastSignal;
        bool sharedPreviously,medianWasBusy,sharedWaiting;
        Road gateRoad;
        double gateDistance=double.PositiveInfinity;
        TrafficVoice medianVoice;
        public string LaneSituation { get; private set; }
        public bool SpecialStop { get; private set; }
        public LaneSignal RawLaneSignal(Road road) { return SpecialRoad.Reversible(road) ? laneSignals.State(road) : LaneSignal.Closed; }
        public bool OccupiesReversible(Road road) {
            return InsideReversible && SpecialRoad.SameCorridor(Lane,road);
        }
        LaneSignal SignalFor(Road road) {
            var signal=RawLaneSignal(road);
            return signal==LaneSignal.Open && Traffic!=null && Traffic.ClearingReversible(this,road) ? LaneSignal.Closed : signal;
        }

        bool InsideReversible {
            get { return SpecialRoad.WholeReversible(Lane) || Lane.Rules.FlowAt(PhysicalLane)==LaneFlow.Reversible; }
        }
        public bool SharedTurn {
            get { return CurrentFlow==LaneFlow.Shared && Lane.Features!=null && Lane.Features.SharedTurnOnly; }
        }
        public TrafficVoice[] TrafficVoices {
            get {
                var traffic=Traffic==null ? null : Traffic.Voices;
                if(medianVoice==null && passageVoice==null && sideVehicle==null && layerVoice==null) return traffic;
                return (traffic??new TrafficVoice[0]).Concat(new[] {medianVoice,passageVoice,sideVehicle,layerVoice}.Where(v=>v!=null)).ToArray();
            }
        }
        void ResetSpecialLanes() {
            medianPath=null; lastSignalRoad=lastTwoPlusWay=gateRoad=null;
            medianIndex=0; medianStarted=0; medianVoice=null;
            sharedPreviously=medianWasBusy=sharedWaiting=SpecialStop=false;
            LaneSituation=null;
        }
        void SpecialMessage(string text) {
            LaneSituation=LaneSituation==null ? text : LaneSituation+" "+text;
        }
        TurnState TurnsAt(Road road) {
            if(road==Lane) return Turns;
            var current=Lane;
            var turns=Turns;
            for(int i=0;i<90;i++) {
                var options=Choices(current,turns);
                if(options.Count!=1) break;
                var next=options[0];
                turns=turns.Advance(current,next);
                if(next==road) return turns;
                current=next;
            }
            return TurnState.Empty;
        }
        public MedianPath MedianFor(Road approach,Road exit) {
            return SpecialRoad.FindMedian(approach,exit,TurnsAt(approach));
        }
        public string LaneStatus() {
            if(InsideReversible)
                return LaneSignals.Describe(SignalFor(Lane),true,SpecialRoad.WholeReversible(Lane))+" ";
            if(SpecialRoad.Reversible(Lane)) return LaneSignals.Describe(SignalFor(Lane),false,false)+" ";
            if(SharedTurn) return "Общая центральная полоса только для поворота. ";
            return SpecialRoad.TwoPlusOne(Lane) ? "Дорога два плюс один. Попутных полос "+Lane.Rules.Toward+". " : "";
        }
        public string UpcomingLaneStatus() {
            if(sharedWaiting) return "Перед поворотом пропустите встречную машину. ";
            if(medianPath!=null && medianIndex+1<medianPath.Roads.Length && medianPath.Roads[medianIndex+1]==medianPath.Exit)
                return medianWasBusy ? "Встречный поток на выезде из разворота. Уступите. " : "Выезд из разворота свободен. ";
            if(gateRoad!=null && SpecialRoad.WholeReversible(gateRoad)) {
                var state=SignalFor(gateRoad);
                if(state!=LaneSignal.Open) return "Через "+Math.Round(gateDistance)+" метров. "+LaneSignals.Describe(state,false,true)+" ";
            }
            return LaneStatus();
        }
        bool CanEnterSpecialLane(int target) {
            if(Lane.Rules.FlowAt(target)!=LaneFlow.Reversible || Lane.Rules.FlowAt(PhysicalLane)==LaneFlow.Reversible) return true;
            var state=SignalFor(Lane);
            if(state==LaneSignal.Open) return true;
            SpecialMessage(LaneSignals.Describe(state,false,false));
            return false;
        }
        bool WholeWayBlocked(Road from,Road next) {
            return SpecialRoad.WholeReversible(next) && !SpecialRoad.SameCorridor(from,next) &&
                SignalFor(next)!=LaneSignal.Open;
        }
        void ObserveSignal(Road road,double distance) {
            var state=SignalFor(road);
            bool same=lastSignalRoad!=null && SpecialRoad.SameCorridor(lastSignalRoad,road);
            if(!same || state!=lastSignal) {
                lastSignalRoad=road; lastSignal=state;
                string range=distance>4 ? "Через "+Math.Round(distance)+" метров. " : "";
                SpecialMessage(range+LaneSignals.Describe(state,road==Lane && InsideReversible,SpecialRoad.WholeReversible(road)));
            }
        }
        void ObserveSpecialLanes(double dt) {
            laneClock+=dt;
            LaneSituation=null; SpecialStop=false; gateRoad=null; gateDistance=double.PositiveInfinity; medianVoice=null;
            laneSignals.Update(dt,Lane,InsideReversible);
            if(SharedTurn && !sharedPreviously) SpecialMessage("Общая полоса для поворота. Пропустите встречную машину, если она занимает полосу.");
            sharedPreviously=SharedTurn;
            if(Reverse) return;
            var road=Lane;
            var turns=Turns;
            double distance=Lane.Length-Offset;
            Road signalRoad=SpecialRoad.Reversible(road) ? road : null;
            double signalDistance=0;
            bool observedTwoPlus=false;
            for(int i=0;i<65 && distance<145;i++) {
                var next=Choose(road,Choices(road,turns));
                if(next==null) break;
                if(signalRoad==null && SpecialRoad.Reversible(next)) { signalRoad=next; signalDistance=distance; }
                if(gateDistance==double.PositiveInfinity && WholeWayBlocked(road,next)) {
                    gateRoad=next; gateDistance=distance;
                }
                bool changed=SpecialRoad.TwoPlusOne(next) &&
                    (!SpecialRoad.TwoPlusOne(road) || next.Rules.Toward!=road.Rules.Toward);
                if(!observedTwoPlus && changed) {
                    observedTwoPlus=true;
                    if(lastTwoPlusWay!=next) {
                        lastTwoPlusWay=next;
                        if(next.Rules.Toward==2)
                            SpecialMessage("Через "+Math.Round(distance)+" метров появится дополнительная попутная полоса.");
                        else if(!SpecialRoad.TwoPlusOne(road))
                            SpecialMessage("Через "+Math.Round(distance)+" метров дорога два плюс один. По ходу одна полоса.");
                    }
                }
                turns=turns.Advance(road,next);
                distance+=next.Length; road=next;
            }
            if(!observedTwoPlus && !SpecialRoad.TwoPlusOne(Lane)) lastTwoPlusWay=null;
            if(signalRoad!=null) ObserveSignal(signalRoad,signalDistance);
            else lastSignalRoad=null;
            ObserveMedian();
            double sharedDistance=Lane.Length-Offset;
            bool nowWaiting=sharedDistance<34 && SharedTurnBlocked(Choose(Lane,Choices(Lane)),sharedDistance);
            if(nowWaiting && sharedDistance<gateDistance) { gateRoad=null; gateDistance=sharedDistance; }
            if(nowWaiting && !sharedWaiting) SpecialMessage("Перед поворотом пропустите встречную машину.");
            else if(!nowWaiting && sharedWaiting && SharedTurn) SpecialMessage("Путь для поворота свободен.");
            sharedWaiting=nowWaiting;
        }
        bool SharedTurnBlocked(Road next,double distance) {
            return SharedTurn && next!=null && BranchSide(Lane,next)!=0 && Traffic!=null && Traffic.CrossTrafficAt(this,distance);
        }
        void ObserveMedian() {
            if(medianPath==null || medianIndex+1>=medianPath.Roads.Length || medianPath.Roads[medianIndex+1]!=medianPath.Exit) return;
            double distance=Lane.Length-Offset;
            if(distance>42) return;
            if(medianStarted==0) medianStarted=laneClock;
            double phase=(laneClock-medianStarted+2)%19;
            bool busy=phase<7.5;
            if(busy!=medianWasBusy) {
                SpecialMessage(busy ? "Встречная машина на выезде из разворота. Уступите." : "Встречная машина прошла. Выезд свободен.");
                medianWasBusy=busy;
            }
            if(busy) {
                if(distance<gateDistance) { gateRoad=null; gateDistance=distance; }
                double approach=(7.5-phase)*7.5;
                double side=Math.Sin(Lane.Angle-medianPath.Exit.Angle);
                medianVoice=new TrafficVoice {Id=-8,Speed=10,Doppler=1.04f,Clarity=0.75f,
                    Pan=(float)Math.Max(-0.9,Math.Min(0.9,side*0.85)),
                    Gain=(float)(0.60/(1+Math.Sqrt(distance*distance+approach*approach)*0.045))};
            }
        }
        bool MedianExitBlocked(Road next) {
            return medianPath!=null && medianIndex+1<medianPath.Roads.Length &&
                medianPath.Roads[medianIndex+1]==next && next==medianPath.Exit && medianWasBusy;
        }
        void ContinueMedian(Road from,Road to,TurnState before) {
            if(medianPath!=null) {
                if(medianIndex+1<medianPath.Roads.Length && medianPath.Roads[medianIndex+1]==to && to!=medianPath.Exit) {
                    medianIndex++; return;
                }
                medianPath=null; medianIndex=0; medianWasBusy=false; medianStarted=0;
            }
            medianPath=SpecialRoad.FindMedian(from,to,before);
        }
    }
}

