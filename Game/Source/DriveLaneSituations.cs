using System;

namespace AudioDrive {
    sealed partial class Drive {
        readonly LaneSignals laneSignals=new LaneSignals();
        Road lastSignalRoad,lastTwoPlusWay;
        LaneSignal lastSignal;
        bool sharedPreviously;
        Road gateRoad;
        double gateDistance=double.PositiveInfinity;
        public string LaneSituation { get; private set; }
        public bool SpecialStop { get; private set; }
        public LaneSignal RawLaneSignal(Road road) { return SpecialRoad.Reversible(road) ? laneSignals.State(road) : LaneSignal.Closed; }

        bool InsideReversible {
            get { return SpecialRoad.WholeReversible(Lane) || Lane.Rules.FlowAt(PhysicalLane)==LaneFlow.Reversible; }
        }
        public bool SharedTurn {
            get { return CurrentFlow==LaneFlow.Shared && Lane.Features!=null && Lane.Features.SharedTurnOnly; }
        }
        void ResetSpecialLanes() {
            lastSignalRoad=lastTwoPlusWay=gateRoad=null;
            sharedPreviously=SpecialStop=false;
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
                return LaneSignals.Describe(RawLaneSignal(Lane),true,SpecialRoad.WholeReversible(Lane))+" ";
            if(SpecialRoad.Reversible(Lane)) return LaneSignals.Describe(RawLaneSignal(Lane),false,false)+" ";
            if(SharedTurn) return "Общая центральная полоса только для поворота. ";
            return SpecialRoad.TwoPlusOne(Lane) ? "Дорога два плюс один. Попутных полос "+Lane.Rules.Toward+". " : "";
        }
        public string UpcomingLaneStatus() {
            if(gateRoad!=null && SpecialRoad.WholeReversible(gateRoad)) {
                var state=RawLaneSignal(gateRoad);
                if(state!=LaneSignal.Open) return "Через "+Math.Round(gateDistance)+" метров. "+LaneSignals.Describe(state,false,true)+" ";
            }
            return LaneStatus();
        }
        bool CanEnterSpecialLane(int target) {
            if(Lane.Rules.FlowAt(target)!=LaneFlow.Reversible || Lane.Rules.FlowAt(PhysicalLane)==LaneFlow.Reversible) return true;
            var state=RawLaneSignal(Lane);
            if(state==LaneSignal.Open) return true;
            SpecialMessage(LaneSignals.Describe(state,false,false));
            return false;
        }
        bool WholeWayBlocked(Road from,Road next) {
            return SpecialRoad.WholeReversible(next) && !SpecialRoad.SameCorridor(from,next) &&
                RawLaneSignal(next)!=LaneSignal.Open;
        }
        void ObserveSignal(Road road,double distance) {
            var state=RawLaneSignal(road);
            bool same=lastSignalRoad!=null && SpecialRoad.SameCorridor(lastSignalRoad,road);
            if(!same || state!=lastSignal) {
                lastSignalRoad=road; lastSignal=state;
                string range=distance>4 ? "Через "+Math.Round(distance)+" метров. " : "";
                SpecialMessage(range+LaneSignals.Describe(state,road==Lane && InsideReversible,SpecialRoad.WholeReversible(road)));
            }
        }
        void ObserveSpecialLanes(double dt) {
            LaneSituation=null; SpecialStop=false; gateRoad=null; gateDistance=double.PositiveInfinity;
            laneSignals.Update(dt,Lane,InsideReversible);
            if(SharedTurn && !sharedPreviously) SpecialMessage("Общая центральная полоса только для поворота.");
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
        }
    }
}
