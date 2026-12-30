using System;
using System.Collections.Generic;

namespace AudioDrive {
    enum LaneSignal { Open, Leaving, Closed, Opposing }
    sealed class MedianPath {
        public readonly Road[] Roads;
        public MedianPath(Road[] roads) { Roads=roads; }
        public Road Exit { get { return Roads[Roads.Length-1]; } }
    }
    static class SpecialRoad {
        public static bool WholeReversible(Road road) { return road.Features!=null && road.Features.ReversibleWay; }
        public static bool Reversible(Road road) { return WholeReversible(road) || road.Rules.Reversible>0 && road.Rules.FirstLane>0; }
        public static bool TwoPlusOne(Road road) {
            var lane=road.Rules;
            return road.Back.Allowed && lane.Total==3 && lane.Shared==0 && lane.Reversible==0 &&
                (lane.Toward==2 && lane.Away==1 || lane.Toward==1 && lane.Away==2);
        }
        public static bool SameCorridor(Road from,Road to) {
            return from==to || from.ReversibleGroup!=0 && from.ReversibleGroup==to.ReversibleGroup &&
                from.ReversibleForward==to.ReversibleForward || (from.WayId!=0 && from.WayId==to.WayId &&
                Math.Abs(Drive.Angle(from.Angle-to.Angle))<Math.PI*0.75);
        }
        public static long ReversibleKey(Road road) {
            if(road.ReversibleGroup!=0) return road.ReversibleGroup;
            if(road.WayId!=0) return road.WayId;
            var endpoint=road.MappedForward ? road.Back.To : road.To;
            return unchecked((long)Math.Round(endpoint.X)*183397L+(long)Math.Round(endpoint.Y)*32719L);
        }
        public static bool SignalForward(Road road) {
            return road.ReversibleGroup==0 ? road.MappedForward : road.ReversibleForward;
        }
        public static void GroupReversibleRoads(World world) {
            long group=0;
            var pending=new Queue<Road>();
            foreach(var point in world.Junctions) if(point.Link==null) foreach(var start in point.Roads) {
                if(start.ReversibleGroup!=0 || !Reversible(start) || !start.Allowed || !start.Back.Allowed) continue;
                group++;
                Assign(start,group,start.MappedForward,pending);
                while(pending.Count>0) {
                    var segment=pending.Dequeue();
                    Road continuation=null;
                    foreach(var next in segment.To.Roads) {
                        if(next==segment.Back || !next.Allowed || !next.Back.Allowed || !Reversible(next) ||
                            !RoadLinks.Connects(segment,next) ||
                            WholeReversible(next)!=WholeReversible(segment) || next.Rules.Reversible!=segment.Rules.Reversible ||
                            next.Name!=segment.Name || Math.Abs(Drive.Angle(next.Angle-segment.Angle))>0.5) continue;
                        if(continuation!=null) { continuation=null; break; }
                        continuation=next;
                    }
                    if(continuation!=null && continuation.ReversibleGroup==0)
                        Assign(continuation,group,segment.ReversibleForward,pending);
                }
            }
        }
        static void Assign(Road road,long group,bool forward,Queue<Road> pending) {
            road.ReversibleGroup=road.Back.ReversibleGroup=-group;
            road.ReversibleForward=forward;
            road.Back.ReversibleForward=!forward;
            pending.Enqueue(road);
            pending.Enqueue(road.Back);
        }
        static bool OppositeCarriageway(Road approach,Road exit) {
            if(!exit.Allowed || exit.Back.Allowed || exit.WayId==approach.WayId ||
                Math.Abs(Drive.Angle(approach.Angle-exit.Angle))<2.64) return false;
            bool sameName=approach.Name==exit.Name && approach.Name!="Безымянная дорога";
            bool unnamed=approach.Name=="Безымянная дорога" && exit.Name==approach.Name;
            if(!sameName && !unnamed && !(approach.Motorway && exit.Motorway)) return false;
            double dx=exit.Back.To.X-approach.To.X,dy=exit.Back.To.Y-approach.To.Y;
            double gap=Math.Abs(dx*Math.Cos(approach.Angle)-dy*Math.Sin(approach.Angle));
            return gap>=1.2 && gap<=(unnamed ? 31 : 72) && dx*dx+dy*dy<=(unnamed ? 48*48 : 115*115);
        }
        public static MedianPath FindMedian(Road approach,Road connector,TurnState turns) {
            bool marked=approach.Features!=null && approach.Features.HasReverseArrow &&
                connector.Features!=null && connector.Features.Exit;
            if(approach.Back.Allowed || connector.Back.Allowed && connector.Length>55 ||
                connector.Length>105 || connector==approach.Back || connector.WayId==approach.WayId ||
                (connector.Features!=null && connector.Features.Roundabout) ||
                Math.Abs(Drive.Angle(connector.Angle-approach.Angle))<(marked ? 0.08 : 0.43)) return null;
            var start=turns.Advance(approach,connector);
            if(start==null) return null;
            var path=new List<Road> {connector};
            return FindExit(approach,connector,start,path,connector.Length,marked ? 28 : 5);
        }
        static MedianPath FindExit(Road approach,Road link,TurnState turns,List<Road> path,double length,int limit) {
            foreach(var next in link.To.Roads) {
                if(next==link.Back || !RoadLinks.Legal(link,next) || path.Contains(next) || next.Features!=null && next.Features.Roundabout) continue;
                var following=turns.Advance(link,next);
                if(following==null) continue;
                path.Add(next);
                if(OppositeCarriageway(approach,next)) return new MedianPath(path.ToArray());
                if(path.Count<=limit && length+next.Length<=115) {
                    var found=FindExit(approach,next,following,path,length+next.Length,limit);
                    if(found!=null) return found;
                }
                path.RemoveAt(path.Count-1);
            }
            return null;
        }
    }
    sealed class LaneSignals {
        readonly Dictionary<long,double> delays=new Dictionary<long,double>();
        double clock,heldSince;
        long? held;
        public void Update(double dt,Road road,bool inReversible) {
            clock+=dt;
            long? occupied=inReversible ? (long?)SpecialRoad.ReversibleKey(road) : null;
            if(held.HasValue && held!=occupied) {
                long key=held.Value;
                delays[key]=Delay(key)+Math.Max(0,clock-heldSince);
                held=null;
            }
            if(inReversible && !held.HasValue && Raw(road)==LaneSignal.Opposing) {
                held=occupied; heldSince=clock;
            }
        }
        double Delay(long key) { double value; return delays.TryGetValue(key,out value) ? value : 0; }
        LaneSignal Raw(Road road) {
            long key=SpecialRoad.ReversibleKey(road);
            bool fast=road.Features!=null && road.Features.Alternating;
            double green=fast ? 25 : 44, warning=7, clear=fast ? 7 : 9;
            double half=green+warning+clear;
            double offset=(Math.Abs((key%41)*7.0)%((2*half)));
            double phase=(clock+offset-Delay(key))%(2*half);
            if(phase<0) phase+=2*half;
            double active=phase>=half ? phase-half : phase;
            if(active>=green+warning) return LaneSignal.Closed;
            if((phase<half)!=SpecialRoad.SignalForward(road)) return LaneSignal.Opposing;
            return active<green ? LaneSignal.Open : LaneSignal.Leaving;
        }
        public LaneSignal State(Road road) {
            return held.HasValue && held.Value==SpecialRoad.ReversibleKey(road) ? LaneSignal.Closed : Raw(road);
        }
        public static string Describe(LaneSignal state,bool inside,bool whole) {
            string label=whole ? GameLanguage.Text("Реверсивный проезд","Reversible road") : GameLanguage.Text("Реверсивная полоса","Reversible lane");
            switch(state) {
                case LaneSignal.Open: return label+GameLanguage.Text(". Открыто в вашем направлении.",". Open in your direction.");
                case LaneSignal.Leaving: return label+GameLanguage.Text(". Скоро закрытие. ",". Closing soon. ")+
                    (inside ? whole ? GameLanguage.Text("Завершите проезд.","Continue until you clear the section.") : GameLanguage.Text("Выйдите в попутную полосу.","Move into a lane in your direction.") : GameLanguage.Text("Въезд закрыт.","Entry closed."));
                case LaneSignal.Opposing: return label+GameLanguage.Text(". Открыто только для встречного направления.",". Open to oncoming traffic only.");
                default: return label+GameLanguage.Text(". Оба направления закрыты. ",". Closed in both directions. ")+(inside ? GameLanguage.Text("Освободите участок.","Clear the section.") : GameLanguage.Text("Дождитесь разрешающего сигнала.","Wait for the signal to allow entry."));
            }
        }
    }
}

