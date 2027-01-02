using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AudioDrive {
    enum ControlKind { None, Signal, Stop, Yield, Pedestrian, Railway }
    enum RoadDivider { Unknown, Dashed, Solid, Physical }
    sealed class RoadControl {
        public ControlKind Kind;
        public bool Barrier, Lights, Bell, Signalized;
        public int Direction;
        public string Label {
            get {
                switch(Kind) {
                    case ControlKind.Signal: return GameLanguage.Text("Светофор","Traffic light");
                    case ControlKind.Stop: return GameLanguage.Text("Знак СТОП","Stop sign");
                    case ControlKind.Yield: return GameLanguage.Text("Уступите дорогу","Give way");
                    case ControlKind.Pedestrian: return GameLanguage.Text("Пешеходный переход","Pedestrian crossing");
                    default: return Barrier ? GameLanguage.Text("Железнодорожный переезд со шлагбаумом","Gated railroad crossing") :
                        GameLanguage.Text("Железнодорожный переезд","Railroad crossing");
                }
            }
        }
        public static RoadControl Read(Dictionary<string,string> tags) {
            string highway=RoadFeatures.Get(tags,"highway"), crossing=RoadFeatures.Get(tags,"crossing");
            bool rail=RoadFeatures.Get(tags,"railway")=="level_crossing" && crossing!="no";
            var kind=rail ? ControlKind.Railway : highway=="traffic_signals" ? ControlKind.Signal :
                highway=="stop" ? ControlKind.Stop : highway=="give_way" ? ControlKind.Yield :
                highway=="crossing" && crossing!="no" ? ControlKind.Pedestrian : ControlKind.None;
            if(kind==ControlKind.None) return null;
            string direction=RoadFeatures.Get(tags,"direction");
            if(kind==ControlKind.Signal) {
                string signalDirection=RoadFeatures.Get(tags,"traffic_signals:direction");
                if(signalDirection!="") direction=signalDirection;
            }
            return new RoadControl {Kind=kind,Direction=direction=="forward" ? 1 : direction=="backward" ? -1 : 0,
                Signalized=crossing=="traffic_signals" || RoadFeatures.Get(tags,"crossing:signals")=="yes",
                Barrier=RoadFeatures.Enabled(tags,"crossing:barrier"),Lights=RoadFeatures.Enabled(tags,"crossing:light"),
                Bell=RoadFeatures.Enabled(tags,"crossing:bell")};
        }
    }
    sealed class RoadFeatures {
        public string[] Turn, Change, Destination;
        public string Sign;
        public double Grade, Roughness;
        public bool Roundabout, Exit, NoOvertaking;
        public int UnmarkedSide;
        public RoadDivider Divider;
        public string ChangeBoth;
        public bool HasMarkings;
        public bool Narrow;
        public int PassingPriority;
        public double PhysicalWidth,AdvisoryKph;
        public string Placement,PlacementStart,PlacementEnd,ExitReference;
        public bool ReversibleWay,Alternating;
        public string SharedTurns;
        public static string Get(Dictionary<string,string> tags,string key) {
            string value;
            return tags!=null && tags.TryGetValue(key,out value) ? value.Trim() : "";
        }
        public static bool Enabled(Dictionary<string,string> tags,string key) {
            string value=Get(tags,key);
            return value!="" && value!="no" && value!="none" && value!="unknown";
        }
        static string Directional(Dictionary<string,string> tags,string key,string side,bool common) {
            string value=Get(tags,key+":"+side);
            return value.Length==0 && common ? Get(tags,key) : value;
        }
        static string[] Lanes(string value) { return value=="" ? null : value.Split('|'); }
        public static double Width(Dictionary<string,string> tags) {
            foreach(string key in new[] {"width:carriageway","width"}) {
                var value=Get(tags,key);
                if(value.EndsWith("m",StringComparison.Ordinal)) value=value.Substring(0,value.Length-1).Trim();
                double width;
                if(double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out width) && width>=1.9 && width<=32) return width;
            }
            return 0;
        }
        public static int Priority(Dictionary<string,string> tags) {
            string value=Get(tags,"priority");
            return value=="forward" ? 1 : value=="backward" ? -1 : 0;
        }
        public static double PlacementOffset(string value,LaneRule rules,double halfWidth) {
            if(string.IsNullOrEmpty(value) || rules.Total<=0) return 0;
            string[] parts=value.Split(':');
            int ordinal;
            if(parts.Length!=2 || !int.TryParse(parts[1],out ordinal) || ordinal<1 || ordinal>Math.Max(0,rules.Toward)) return 0;
            int lane=rules.DrivingFirstLane+ordinal-1;
            double half=halfWidth/rules.Total;
            if(parts[0]=="middle_of") return -rules.Center(lane,halfWidth);
            if(parts[0]=="left_of") return -rules.Center(lane,halfWidth)+half;
            return parts[0]=="right_of" ? -rules.Center(lane,halfWidth)-half : 0;
        }
        static double GradeOf(string value) {
            if(value=="up") return 0.045;
            if(value=="down") return -0.045;
            double amount;
            if(value.EndsWith("%") && double.TryParse(value.Substring(0,value.Length-1),NumberStyles.Float,CultureInfo.InvariantCulture,out amount)
                && !double.IsNaN(amount) && !double.IsInfinity(amount))
                return Math.Max(-0.45,Math.Min(0.45,amount/100));
            if(value.EndsWith("°") && double.TryParse(value.Substring(0,value.Length-1),NumberStyles.Float,CultureInfo.InvariantCulture,out amount)
                && !double.IsNaN(amount) && !double.IsInfinity(amount))
                return Math.Tan(Math.Max(-24,Math.Min(24,amount))*Math.PI/180);
            return 0;
        }
        public static RoadFeatures Read(Dictionary<string,string> tags,int oneWay,bool forward,string countrySide=null) {
            string side=forward ? "forward" : "backward";
            bool common=forward ? oneWay>=0 : oneWay<0;
            string overtaking=Get(tags,"overtaking");
            string directedOvertaking=Get(tags,"overtaking:"+side);
            string drivingSide=Get(tags,"driving_side");
            if(drivingSide=="") drivingSide=countrySide;
            double markedWidth;
            int unmarkedSide=oneWay==0 && (drivingSide=="left" || drivingSide=="right") &&
                double.TryParse(Get(tags,"width"),NumberStyles.Float,CultureInfo.InvariantCulture,out markedWidth)
                && markedWidth>=5.2 && markedWidth<=12 ? (drivingSide=="left" ? -1 : 1) : 0;
            var result=new RoadFeatures {
                Turn=Lanes(Directional(tags,"turn:lanes",side,oneWay!=0 && common)),
                Change=Lanes(Directional(tags,"change:lanes",side,oneWay!=0 && common)),
                Destination=Lanes(Directional(tags,"destination:lanes",side,oneWay!=0 && common)),
                Roundabout=Get(tags,"junction")=="roundabout",Exit=Get(tags,"highway").EndsWith("_link",StringComparison.Ordinal),
                Sign=Directional(tags,"destination",side,common),
                UnmarkedSide=unmarkedSide,
                Divider=ReadDivider(Get(tags,"divider")),
                ChangeBoth=Directional(tags,"change",side,true),
                HasMarkings=Get(tags,"lane_markings")=="yes",
                Narrow=Get(tags,"narrow")=="yes" || Get(tags,"traffic_calming")=="choker" ||
                    Get(tags,"traffic_calming")=="chicane" || Get(tags,"traffic_calming")=="island",
                PassingPriority=Priority(tags)*(forward ? 1 : -1),
                PhysicalWidth=Width(tags),
                AdvisoryKph=(TrafficRules.ParseSpeed(Directional(tags,"maxspeed:advisory",side,true))??new SpeedRule()).Kph,
                Placement=Directional(tags,"placement",side,oneWay!=0 && common),
                PlacementStart=Directional(tags,forward ? "placement:start" : "placement:end",side,oneWay!=0 && common),
                PlacementEnd=Directional(tags,forward ? "placement:end" : "placement:start",side,oneWay!=0 && common),
                ExitReference=Directional(tags,"destination:ref",side,common),
                ReversibleWay=Get(tags,"oneway")=="reversible" || Get(tags,"oneway")=="alternating",
                Alternating=Get(tags,"oneway")=="alternating",
                SharedTurns=Directional(tags,"turn:lanes:both_ways",side,true),
                NoOvertaking=directedOvertaking=="" ? overtaking=="no" || overtaking==(forward ? "backward" : "forward") :
                    directedOvertaking=="no"
            };
            if(result.PlacementStart=="") result.PlacementStart=Get(tags,"placement:"+side+(forward ? ":start" : ":end"));
            if(result.PlacementEnd=="") result.PlacementEnd=Get(tags,"placement:"+side+(forward ? ":end" : ":start"));
            if(result.SharedTurns=="") result.SharedTurns=Directional(tags,"turn:both_ways",side,true);
            if(result.Sign=="") result.Sign=Directional(tags,"destination:ref",side,common);
            if(result.Sign=="") result.Sign=Directional(tags,"destination:street",side,common);
            string grade=Get(tags,"incline:"+side);
            result.Grade=grade=="" ? GradeOf(Get(tags,"incline"))*(forward ? 1 : -1) : GradeOf(grade);
            string rough=Get(tags,"smoothness");
            switch(rough) {
                case "excellent": case "good": break;
                case "intermediate": result.Roughness=0.25; break;
                case "bad": result.Roughness=0.52; break;
                case "very_bad": result.Roughness=0.72; break;
                case "horrible": case "very_horrible": case "impassable": result.Roughness=1; break;
                case "":
                    switch(Get(tags,"tracktype")) {
                        case "grade2": result.Roughness=0.22; break;
                        case "grade3": result.Roughness=0.38; break;
                        case "grade4": result.Roughness=0.56; break;
                        case "grade5": result.Roughness=0.72; break;
                    }
                    break;
            }
            return result.LaneCount>0 || result.Roundabout || result.Exit || result.NoOvertaking || result.UnmarkedSide!=0 ||
                result.Divider!=RoadDivider.Unknown || result.ChangeBoth!="" || result.HasMarkings || result.ReversibleWay || result.SharedTurns!="" ||
                result.Narrow || result.PassingPriority!=0 || result.PhysicalWidth>0 || result.Placement!="" ||
                result.PlacementStart!="" || result.PlacementEnd!="" ||
                result.Sign!="" || result.Roughness>0 || result.Grade!=0 || result.AdvisoryKph>0 ? result : null;
        }
        static RoadDivider ReadDivider(string value) {
            switch(value) {
                case "solid_line": case "double_solid_line": return RoadDivider.Solid;
                case "dashed_line": return RoadDivider.Dashed;
                case "barrier": case "guard_rail": case "wall": case "kerb": case "raised": return RoadDivider.Physical;
                default: return RoadDivider.Unknown;
            }
        }
        public int MergeSide(int count) {
            if(Turn==null || Turn.Length!=count || count<2) return 0;
            bool left=Turn[0].Split(';').Any(t=>t.Trim()=="merge_to_right");
            bool right=Turn[count-1].Split(';').Any(t=>t.Trim()=="merge_to_left");
            return left==right ? 0 : left ? -1 : 1;
        }
        public int LaneCount {
            get { return Math.Max(Turn==null ? 0 : Turn.Length,Math.Max(Change==null ? 0 : Change.Length,Destination==null ? 0 : Destination.Length)); }
        }
        static bool Allows(string value,int side) {
            return value.Split(';').Select(mark=>mark.Trim()).Any(mark=>side<0 ?
                mark=="left" || mark=="slight_left" || mark=="sharp_left" : side>0 ?
                mark=="right" || mark=="slight_right" || mark=="sharp_right" : mark=="through");
        }
        public bool SharedTurnOnly {
            get { return SharedTurns!=null && (Allows(SharedTurns,-1) || Allows(SharedTurns,1)) && !Allows(SharedTurns,0); }
        }
        public bool SharedAllows(int side) { return SharedTurns!=null && Allows(SharedTurns,side); }
        public bool? LaneAllows(int side,int physicalLane,int firstLane,int count) {
            int index=physicalLane-firstLane;
            if(Turn==null || firstLane<=0 || count!=Turn.Length || index<0 || index>=Turn.Length || Turn[index]=="" || Turn[index]=="none") return null;
            return Allows(Turn[index],side);
        }
        static bool ReverseArrow(string value) {
            return value.Split(';').Any(mark=>mark.Trim()=="reverse");
        }
        public bool HasReverseArrow { get { return Turn!=null && Turn.Any(ReverseArrow); } }
        public bool LaneAllowsReversal(int physicalLane,int firstLane,int count) {
            int index=physicalLane-firstLane;
            return Turn!=null && firstLane>0 && count==Turn.Length && index>=0 && index<count && ReverseArrow(Turn[index]);
        }
        public string LaneAdvice(int side,int physicalLane,int firstLane,string sign,string road) {
            int[] lanes=Destination==null ? new int[0] : Enumerable.Range(0,Destination.Length)
                .Where(i=>Destination[i].Split(';').Any(s=>s.Trim()!="" &&
                    (string.Equals(s.Trim(),sign,StringComparison.OrdinalIgnoreCase) || string.Equals(s.Trim(),road,StringComparison.OrdinalIgnoreCase))))
                .ToArray();
            if(lanes.Length==0 && Turn!=null) lanes=Enumerable.Range(0,Turn.Length).Where(i=>Allows(Turn[i],side)).ToArray();
            if(lanes.Length==0) return "";
            int nearest=firstLane>0 ? lanes.OrderBy(i=>Math.Abs(i+firstLane-physicalLane)).First() : lanes[0];
            string destination=Destination!=null && nearest<Destination.Length ? Destination[nearest] : "";
            string position=firstLane>0 ? (nearest+firstLane==physicalLane ? GameLanguage.Text("Оставайтесь в полосе ","Stay in lane ") : GameLanguage.Text("Займите полосу ","Move into lane "))+(nearest+firstLane)
                : GameLanguage.Text("Займите полосу ","Move into lane ")+(nearest+1)+GameLanguage.Text(" по ходу, счёт слева"," in your direction, counting from the left");
            return position
                +(destination=="" ? ". " : GameLanguage.Text(", направление ",", toward ")+destination.Replace("; ",", ").Replace(";",", ")+". ");
        }
        public bool CanChange(int from,int to,int firstLane,int count) {
            int i=from-firstLane;
            if(from==to) return true;
            string mark=firstLane>0 && Change!=null && count==Change.Length && i>=0 && i<Change.Length ?
                Change[i].Trim() : ChangeBoth;
            return mark!="no" && !(to>from && (mark=="not_right" || mark=="only_left"))
                && !(to<from && (mark=="not_left" || mark=="only_right"));
        }
    }

    sealed class OsmMember {
        public long Id;
        public string Role;
        public int Type;
    }
    sealed class TurnRelation {
        public long Id, From, To, Node;
        public long[] Via;
        public string Kind;
    }
    sealed class TurnPath {
        public long Relation;
        public int Id;
        public bool Only;
        public Road[] Exits;
    }
    sealed class TurnState {
        struct Progress {
            public TurnPath Path;
            public int Step;
        }
        public static readonly TurnState Empty=new TurnState(new List<Progress>());
        readonly List<Progress> active;
        public readonly string Key;
        TurnState(List<Progress> paths) {
            active=paths;
            Key=string.Join(",",paths.OrderBy(p=>p.Path.Relation).ThenBy(p=>p.Path.Id).ThenBy(p=>p.Step)
                .Select(p=>p.Path.Relation+":"+p.Path.Id+":"+p.Step));
        }
        public TurnState Advance(Road incoming,Road outgoing) {
            if(active.Count==0 && incoming.Turns==null) return Empty;
            IEnumerable<Progress> candidates=active;
            if(incoming.Turns!=null) candidates=candidates.Concat(incoming.Turns.Select(p=>new Progress {Path=p}));
            List<Progress> next=null;
            foreach(var group in candidates.GroupBy(p=>p.Path.Relation)) {
                bool expected=false,only=false;
                foreach(var p in group) {
                    only=p.Path.Only;
                    if(p.Path.Exits[p.Step]!=outgoing) continue;
                    expected=true;
                    if(p.Step+1==p.Path.Exits.Length) {
                        if(!only) return null;
                    } else {
                        if(next==null) next=new List<Progress>();
                        next.Add(new Progress {Path=p.Path,Step=p.Step+1});
                    }
                }
                if(only && !expected) return null;
            }
            return next==null ? Empty : new TurnState(next);
        }
    }
    sealed class RoadControlRun {
        Road approach;
        double clock, dwell, distance, nextBell;
        internal void CopyClock(RoadControlRun source) { clock=source.clock; }
        internal void AdvanceClock(double seconds) { clock+=seconds; }
        bool announced, stopped, passed, previousClosed, previousYellow, lineReported;
        public bool Blocking { get; private set; }
        public Road Approach { get { return approach; } }
        public double Distance { get { return distance; } }
        public string Notice { get; private set; }
        public Cue? Signal { get; private set; }
        public Cue? WarningLoop { get { return passed ? null : warningLoop; } }
        Cue? warningLoop;
        public bool Bell { get; private set; }
        public double Train { get; private set; }

        public void Update(Road road,double remaining,double speed,double dt,bool stopping) {
            clock+=dt; Notice=null; Signal=null; warningLoop=null; Bell=false; Train=0;
            if(road!=approach) {
                approach=road; dwell=0; announced=stopped=passed=previousClosed=previousYellow=lineReported=false; nextBell=0;
            }
            distance=remaining;
            var control=road==null ? null : road.Control;
            if(control==null) { Blocking=false; return; }
            double shift=Math.Abs((road.To.X*0.13+road.To.Y*0.17)%60);
            double cycle=control.Kind==ControlKind.Railway ? 56 : 28;
            double phase=(clock+shift)%cycle;
            double line=Math.Min(1.4,road.Length*0.45);
            bool yellow=false;
            switch(control.Kind) {
                case ControlKind.Stop:
                    if(distance<=line+3 && speed<=0.10 && stopping) dwell+=dt; else dwell=0;
                    stopped=stopped || dwell>=0.55;
                    Blocking=!stopped;
                    break;
                case ControlKind.Signal:
                    yellow=phase>=13 && phase<16;
                    Blocking=phase>=16;
                    if(yellow && !(announced && !previousClosed && distance<Math.Max(2,speed*speed/11))) Blocking=true;
                    break;
                case ControlKind.Yield: Blocking=false; break;
                case ControlKind.Pedestrian: Blocking=control.Signalized ? phase>=16 : phase>=20 && phase<24; break;
                case ControlKind.Railway:
                    Blocking=phase>=33 && phase<49;
                    if(phase>=36 && phase<46 && distance<110 && !passed)
                        Train=Math.Min(1,Math.Min((phase-36)/2,(46-phase)/2))*Math.Max(0,1-distance/115);
                    if(Blocking && control.Bell && distance<85 && clock>=nextBell && !passed) {
                        Bell=true; nextBell=clock+0.92;
                    }
                    break;
            }
            if(passed) { Blocking=false; return; }
            double range=Math.Min(145,Math.Max(65,30+speed*4));
            if(distance>range) return;
            var dedicated=DedicatedSignal(control.Kind,yellow);
            if(dedicated==Cue.SignalRed || dedicated==Cue.CrossingWait) warningLoop=dedicated;
            if(!announced) {
                previousYellow=yellow;
                Notice=Describe();
                Signal=dedicated ?? (control.Kind==ControlKind.Pedestrian ? (Cue?)Cue.CrossingAhead : null);
                announced=true;
            } else if(Blocking!=previousClosed || yellow!=previousYellow) {
                Notice=control.Label+". "+State(yellow);
                Signal=dedicated ?? (control.Kind==ControlKind.Pedestrian ? (Cue?)Cue.CrossingClear : null);
                if(!Signal.HasValue && control.Kind!=ControlKind.Pedestrian) {
                    if(!Blocking && !yellow) Signal=Cue.ControlClear;
                    else if(control.Kind!=ControlKind.Stop) Signal=Cue.ControlWait;
                }
            }
            previousClosed=Blocking; previousYellow=yellow;
        }
        Cue? DedicatedSignal(ControlKind kind,bool yellow) {
            if(kind==ControlKind.Signal) return yellow ? Cue.SignalYellow : Blocking ? Cue.SignalRed : Cue.SignalGreen;
            if(kind==ControlKind.Pedestrian) return Blocking ? Cue.CrossingWait : (Cue?)null;
            return null;
        }
        public string Describe() {
            if(approach==null || passed) return GameLanguage.Text("Впереди нет отмеченного перекрёстка или переезда.","No marked intersection or crossing ahead.");
            return approach.Control.Label+GameLanguage.Text(" через "," in ")+GameLanguage.Meters(Math.Max(0,distance))+". "+State(previousYellow);
        }
        string State(bool yellow) {
            switch(approach.Control.Kind) {
                case ControlKind.Signal: return yellow ? GameLanguage.Text("Жёлтый.","Yellow.") : Blocking ? GameLanguage.Text("Красный.","Red.") : GameLanguage.Text("Зелёный.","Green.");
                case ControlKind.Stop: return Blocking ? GameLanguage.Text("Полностью остановитесь перед стоп-линией.","Come to a complete stop before the stop line.") : GameLanguage.Text("Остановка засчитана. Можно продолжить.","You have stopped. You may proceed.");
                case ControlKind.Yield: return GameLanguage.Text("Снизьте скорость перед перекрёстком.","Slow down before the intersection.");
                case ControlKind.Pedestrian: return Blocking ? GameLanguage.Text("Пропустите пешеходов.","Yield to pedestrians.") : GameLanguage.Text("Переход свободен.","The pedestrian crossing is clear.");
                default:
                    return Blocking ? (approach.Control.Barrier ? GameLanguage.Text("Шлагбаум закрыт. ","The barrier is down. ") : "")+
                        (approach.Control.Lights ? GameLanguage.Text("Сигнал переезда включён. ","The crossing signal is active. ") : "")+GameLanguage.Text("Ждите открытия переезда.","Wait for the railroad crossing to reopen.")
                        : approach.Control.Barrier ? GameLanguage.Text("Шлагбаум открыт.","The barrier is open.") : GameLanguage.Text("Переезд свободен.","The railroad crossing is clear.");
            }
        }
        public bool Blocks(Road road) { return approach==road && Blocking && !passed; }
        public void ReachedLine(Road road) {
            if(!Blocks(road) || Notice!=null || lineReported) return;
            lineReported=true;
            Notice=road.Control.Kind==ControlKind.Stop ? GameLanguage.Text("Стоп-линия. Отпустите газ или нажмите тормоз для полной остановки.","Stop line. Release the accelerator or apply the brake to come to a complete stop.") : State(previousYellow);
            Signal=road.Control.Kind==ControlKind.Signal ? (Cue?)null : DedicatedSignal(road.Control.Kind,false) ?? Cue.ControlWait;
        }
        public void Passed(Road road) { if(road==approach) { passed=true; Train=0; } }
    }

}
