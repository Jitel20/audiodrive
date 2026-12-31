using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AudioDrive {
    enum LaneUse { General, Bus, Bicycle, Tram }
    enum EntranceGate { None, Timed, Closed, Permit, Delivery, Closure }
    enum RoadRestriction { Open, Closure, Permit, Delivery }
    static class Realism {
        internal static volatile bool IgnoreClosures;
        [ThreadStatic] internal static bool Building;
        internal static GameClock Clock;
        internal static bool AllowClosed { get { return Building || IgnoreClosures; } }
        internal static int Penalty { get { return IgnoreClosures ? 50 : 0; } }
        internal static System.Numerics.BigInteger Payment(System.Numerics.BigInteger amount,bool used=false) {
            return (IgnoreClosures || used) ? (amount+1)/2 : amount;
        }
    }
    sealed class ShoulderSpec {
        public double Width;
        public string Surface;
        public bool Kerb;
        public bool Soft { get { return Surface=="ground" || Surface=="dirt" || Surface=="grass" || Surface=="sand" || Surface=="mud"; } }
        public string Label {
            get {
                switch(AudioMix.Classify(Surface)) {
                    case RoadSound.Gravel: return GameLanguage.Text("Гравийная обочина","Gravel shoulder");
                    case RoadSound.Dirt: return Surface=="grass" ? GameLanguage.Text("Травяная обочина","Grass shoulder") : GameLanguage.Text("Грунтовая обочина","Dirt shoulder");
                    default: return GameLanguage.Text("Обочина","Road shoulder");
                }
            }
        }
    }
    sealed class RoadAccess {
        public ShoulderSpec Left,Right;
        public LaneUse[] Lanes;
        public LaneUse OutsideLeft,OutsideRight;
        internal RoadRestriction Restriction;
        internal string Conditional;
        internal bool Permit { get { return Restriction==RoadRestriction.Permit || Restriction==RoadRestriction.Delivery; } }
        internal bool Available { get { return Realism.AllowClosed || OpenUnderRules; } }
        internal bool OpenUnderRules {
            get {
                bool normallyOpen=Restriction!=RoadRestriction.Closure;
                if(Conditional==null) return normallyOpen;
                var now=Realism.Clock==null ? DateTimeOffset.Now : Realism.Clock.Now;
                foreach(var clause in Conditional.Split(';')) {
                    int at=clause.IndexOf('@');
                    if(at<0) continue;
                    string rule=clause.Substring(0,at).Trim();
                    if(rule!="no" && rule!="yes") continue;
                    string schedule=clause.Substring(at+1).Trim().Trim('(',')').Trim();
                    if(OpeningHours.Evaluate(schedule,now)==OpeningState.Open) return rule=="yes";
                    DateTime start,end;
                    var dates=System.Text.RegularExpressions.Regex.Match(schedule,@"^(\d{4} [A-Za-z]{3} \d{1,2})\s*-\s*(\d{4} [A-Za-z]{3} \d{1,2})$");
                    if(dates.Success && DateTime.TryParse(dates.Groups[1].Value,CultureInfo.InvariantCulture,DateTimeStyles.None,out start)
                       && DateTime.TryParse(dates.Groups[2].Value,CultureInfo.InvariantCulture,DateTimeStyles.None,out end)
                       && now.Date>=start && now.Date<=end) return rule=="yes";
                }
                return normallyOpen;
            }
        }
        internal static RoadRestriction RestrictionFor(string access) {
            if(access=="no") return RoadRestriction.Closure;
            if(access=="delivery") return RoadRestriction.Delivery;
            if(access=="private" || access=="customers" || access=="permit" || access=="residents") return RoadRestriction.Permit;
            return RoadRestriction.Open;
        }
        public bool NoTrucks,Service,Local,NoLeftShoulder,NoRightShoulder;
        static string Value(Dictionary<string,string> tags,string key) { return RoadFeatures.Get(tags,key); }
        public static string Access(Dictionary<string,string> tags) {
            foreach(string key in new[] {"motorcar","motor_vehicle","vehicle","access"}) {
                string value=Value(tags,key);
                if(value!="") return value;
            }
            return "";
        }
        public static bool Restricted(string access) {
            return access=="no" || access=="private" || access=="delivery" || access=="customers" ||
                access=="agricultural" || access=="forestry" || access=="permit" || access=="residents" ||
                access=="military" || access=="emergency";
        }
        public static EntranceGate Gate(Dictionary<string,string> tags) {
            string value=Value(tags,"barrier");
            var kind=RestrictionFor(Access(tags));
            if((value=="" || value=="border_control") && kind==RoadRestriction.Closure) return EntranceGate.Closure;
            if(value=="" && kind==RoadRestriction.Permit) return EntranceGate.Permit;
            if(value=="" && kind==RoadRestriction.Delivery) return EntranceGate.Delivery;
            if(value!="gate" && value!="lift_gate" && value!="swing_gate" && value!="bollard" &&
                value!="block" && value!="bus_trap" && value!="chain" && value!="sliding_gate") return EntranceGate.None;
            string access=Access(tags),bollard=Value(tags,"bollard");
            // In the simulation, a movable barrier marked no blocks the node during its closed phase.
            // Physical obstacles stay blocked even when road closures are ignored.
            if((kind==RoadRestriction.Open && Restricted(access)) || value=="block" || value=="bus_trap")
                return EntranceGate.Closed;
            if(value=="bollard" && bollard!="rising" && bollard!="removable") return EntranceGate.Closed;
            if(kind==RoadRestriction.Permit) return EntranceGate.Permit;
            if(kind==RoadRestriction.Delivery) return EntranceGate.Delivery;
            if(kind==RoadRestriction.Closure && (Value(tags,"locked")=="yes" || value=="chain")) return EntranceGate.Closure;
            if(Value(tags,"locked")=="yes") return EntranceGate.Closed;
            if(value=="chain" && access!="yes" && access!="permissive" && access!="destination" &&
                Value(tags,"locked")!="no") return EntranceGate.Closed;
            return EntranceGate.Timed;
        }
        public static bool Lowered(Dictionary<string,string> tags) {
            string value=Value(tags,"kerb");
            return value=="lowered" || value=="flush" || value=="no";
        }
        static string Directional(Dictionary<string,string> tags,string key,string direction,bool same) {
            string value=Value(tags,key+":"+direction);
            return value=="" && same ? Value(tags,key) : value;
        }
        static string SideTag(Dictionary<string,string> tags,string key,string side,string suffix="") {
            string value=Value(tags,key+":"+side+suffix);
            if(value=="") value=Value(tags,key+":both"+suffix);
            return value;
        }
        static ShoulderSpec Shoulder(Dictionary<string,string> tags,string side) {
            string value=SideTag(tags,"shoulder",side);
            string global=Value(tags,"shoulder");
            bool present=value=="yes" || value=="paved" || value=="unpaved" ||
                value=="" && (global=="yes" || global=="both" || global==side || global=="paved" || global=="unpaved");
            if(!present) return null;
            string surface=SideTag(tags,"shoulder",side,":surface");
            if(surface=="") surface=Value(tags,"shoulder:surface");
            if(surface=="") surface=value=="paved" || global=="paved" ? "asphalt" : "gravel";
            string width=SideTag(tags,"shoulder",side,":width");
            if(width=="") width=Value(tags,"shoulder:width");
            double meters;
            if(!double.TryParse(width.TrimEnd('m',' '),NumberStyles.Float,CultureInfo.InvariantCulture,out meters) ||
                !(meters>=0.30 && meters<=6)) meters=1.15;
            string kerb=SideTag(tags,"kerb",side);
            if(kerb=="") kerb=Value(tags,"kerb");
            return new ShoulderSpec {Width=meters,Surface=surface,Kerb=kerb=="raised" || kerb=="high" || kerb=="yes"};
        }
        static bool ShoulderForbidden(Dictionary<string,string> tags,string side) {
            string value=SideTag(tags,"shoulder",side);
            if(value!="") return value=="no" || value=="none";
            string global=Value(tags,"shoulder");
            return global=="no" || global=="none" || (global=="left" || global=="right") && global!=side;
        }
        public static RoadAccess Read(Dictionary<string,string> tags,int direction,bool forward,LaneRule rules,string countrySide) {
            string heading=forward ? "forward" : "backward";
            string left=forward ? "left" : "right",right=forward ? "right" : "left";
            bool same=direction!=0 && (direction>0)==forward;
            var index=new RoadAccess {NoTrucks=Restricted(Directional(tags,"hgv",forward ? "forward" : "backward",true)),Left=Shoulder(tags,left),Right=Shoulder(tags,right),
                NoLeftShoulder=ShoulderForbidden(tags,left),NoRightShoulder=ShoulderForbidden(tags,right),
                Service=Value(tags,"highway")=="service" || Value(tags,"service")=="driveway",
                Local=Access(tags)=="destination" || Value(tags,"highway")=="emergency_bay",
                OutsideLeft=EdgeUse(tags,left),OutsideRight=EdgeUse(tags,right)};
            index.Restriction=Value(tags,"highway")=="construction" || Value(tags,"construction")=="yes" ||
                Value(tags,"closed")=="yes" ? RoadRestriction.Closure : RestrictionFor(Access(tags));
            if(tags.ContainsKey("motorcar:conditional") || tags.ContainsKey("motor_vehicle:conditional") ||
                tags.ContainsKey("vehicle:conditional") || tags.ContainsKey("access:conditional"))
                foreach(string key in new[]{"motorcar:conditional","motor_vehicle:conditional","vehicle:conditional","access:conditional"})
                    if(Value(tags,key)!="") { index.Conditional=Value(tags,key); break; }
            var lanes=new LaneUse[Math.Max(0,rules.Toward)];
            Fill(lanes,Directional(tags,"psv:lanes",heading,same),LaneUse.Bus);
            Fill(lanes,Directional(tags,"bus:lanes",heading,same),LaneUse.Bus);
            Fill(lanes,Directional(tags,"bicycle:lanes",heading,same),LaneUse.Bicycle);
            Fill(lanes,Directional(tags,"tram:lanes",heading,same),LaneUse.Tram);
            Fill(lanes,Directional(tags,"railway:lanes",heading,same),LaneUse.Tram);
            var general=Directional(tags,"motor_vehicle:lanes",heading,same);
            if(general=="") general=Directional(tags,"motorcar:lanes",heading,same);
            if(general!="") {
                var allowed=general.Split('|');
                var bus=Directional(tags,"bus:lanes",heading,same);
                if(bus=="") bus=Directional(tags,"psv:lanes",heading,same);
                var bicycle=Directional(tags,"bicycle:lanes",heading,same);
                if(allowed.Length==lanes.Length) {
                    Fill(lanes,bus,LaneUse.Bus,allowed);
                    Fill(lanes,bicycle,LaneUse.Bicycle,allowed);
                    for(int i=0;i<lanes.Length;i++)
                        if(allowed[i].Trim()=="yes" || allowed[i].Trim()=="permissive") lanes[i]=LaneUse.General;
                }
            }
            index.Lanes=lanes.Any(l=>l!=LaneUse.General) ? lanes : null;
            if(index.OutsideLeft==LaneUse.General && index.OutsideRight==LaneUse.General &&
                (Value(tags,"cycleway")=="lane" || Value(tags,"cycleway")=="track" || Value(tags,"busway")=="lane")) {
                var kind=Value(tags,"busway")=="lane" ? LaneUse.Bus : LaneUse.Bicycle;
                string own=Value(tags,"driving_side");
                if(own=="") own=countrySide;
                if(own=="left") index.OutsideLeft=kind;
                else if(rules.FirstLane>1 || own=="right") index.OutsideRight=kind;
            }
            return index.Restriction!=RoadRestriction.Open || index.Conditional!=null || index.NoLeftShoulder || index.NoRightShoulder || index.Left!=null || index.Right!=null || index.Lanes!=null || index.Service || index.Local ||
                index.OutsideLeft!=LaneUse.General || index.OutsideRight!=LaneUse.General ? index : null;
        }
        static LaneUse EdgeUse(Dictionary<string,string> tags,string side) {
            string cycle=SideTag(tags,"cycleway",side);
            if(cycle=="lane" || cycle=="track" || cycle=="opposite_lane" || cycle=="opposite_track") return LaneUse.Bicycle;
            string bus=SideTag(tags,"busway",side);
            return bus=="lane" || bus=="opposite_lane" ? LaneUse.Bus : LaneUse.General;
        }
        static void Fill(LaneUse[] lanes,string value,LaneUse usage,string[] motor=null) {
            if(value.Length==0) return;
            var parts=value.Split('|');
            if(parts.Length!=lanes.Length) return;
            for(int i=0;i<parts.Length;i++) {
                string key=parts[i].Trim();
                if(key=="designated" || usage==LaneUse.Tram && (key=="yes" || key=="tram") ||
                    motor!=null && motor[i].Trim()=="no" && key=="yes") lanes[i]=usage;
            }
        }
        public ShoulderSpec Shoulder(int side) { return side<0 ? Left : Right; }
        public LaneUse Use(Road road,int lane) {
            int at=lane-road.Rules.FirstLane;
            return road.Rules.FirstLane>0 && Lanes!=null && at>=0 && at<Lanes.Length ? Lanes[at] : LaneUse.General;
        }
        public LaneUse Edge(int side) { return side<0 ? OutsideLeft : OutsideRight; }
        public static string Label(LaneUse use) {
            return use==LaneUse.Bus ? GameLanguage.Text("автобусная полоса","bus lane") : use==LaneUse.Bicycle ? GameLanguage.Text("велосипедная полоса","cycle lane") :
                use==LaneUse.Tram ? GameLanguage.Text("трамвайная полоса","tram lane") : GameLanguage.Text("обычная полоса","general traffic lane");
        }
    }
    static class RoadLinks {
        public static int Level(Road road) {
            return road.HasLayer || road.Layer!=0 ? road.Layer : (road.Context&RoadContext.Tunnel)!=0 ? -1 : RoadTags.Elevated(road.Context) ? 1 : 0;
        }
        public static bool Connects(Road from,Road to) {
            if(from.Ferry!=null || to.Ferry!=null) return from.To==to.Back.To;
            if(Level(from)==Level(to)) return true;
            if(from.To!=to.Back.To) return false;
            double angle=Math.Abs(Drive.Angle(from.Angle-to.Angle));
            if(from.WayId!=0 && from.WayId==to.WayId) return true;
            bool slip=from.Features!=null && from.Features.Exit || to.Features!=null && to.Features.Exit;
            if(from.WayEnd && to.AtWayStart) return slip || angle<0.70 ||
                !from.HasLayer && !to.HasLayer && (Level(from)==0 || Level(to)==0) && angle<1.82;
            return slip && (from.WayEnd || to.AtWayStart) && angle<1.05;
        }
        internal static void ApplyLevel(Road incoming) {
            if(NodeApplies(incoming)) return;
            incoming.Control=null;
            incoming.TollAtEnd=null;
            incoming.EndImpact&=~(RoadImpact.Railway|RoadImpact.Tram|RoadImpact.SpeedBump|RoadImpact.RaisedTable|
                RoadImpact.RumbleStrip|RoadImpact.CattleGrid);
        }
        public static bool NodeApplies(Road incoming) {
            int level=Level(incoming);
            var point=incoming.To;
            if(point.HasLevel) return point.Level==level;
            if(level==0 || !point.Roads.Any(r=>Level(r)==0)) return true;
            return point.Roads.Any(r=>r!=incoming.Back && Level(r)==0 && Connects(incoming,r));
        }
        public static bool GateAffects(Road from,Road to) {
            if(from.To.Gate==EntranceGate.None || !NodeApplies(from)) return false;
            if(to==null) return true;
            if(from.To.GateSideOnly && from.WayId!=0 && from.WayId==to.WayId && from!=to.Back &&
                (from.Access==null || !from.Access.Service)) return false;
            return true;
        }
        public static bool GateBlocks(Road from,Road to) {
            return (from.To.Gate==EntranceGate.Closed || from.To.Gate==EntranceGate.Closure && !Realism.AllowClosed) && GateAffects(from,to);
        }
        public static bool Legal(Road from,Road to) {
            return to.Allowed && Connects(from,to) && !GateBlocks(from,to);
        }
    }
}

