using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AudioDrive {
    enum SpeedSource { Estimated, Mapped, Zone, Unrestricted, Walking }
    struct SpeedRule {
        public readonly double Kph;
        public readonly SpeedSource Source;
        public SpeedRule(double kph,SpeedSource source) { Kph=kph; Source=source; }
        public static string Number(double kph) { return kph.ToString("0.#",GameLanguage.Culture); }
        public static string Unit(double kph) { return Number(kph)+GameLanguage.Text(" километров в час"," kilometers per hour"); }
        public string Describe() {
            if(GameLanguage.Code==GameLanguage.Polish) {
                if(Source==SpeedSource.Unrestricted) return "Brak stałego ograniczenia prędkości.";
                if(Source==SpeedSource.Walking) return "Prędkość pieszego. Limit w grze: "+Unit(Kph)+".";
                return (Source==SpeedSource.Estimated ? "Szacowane ograniczenie prędkości: " :
                    Source==SpeedSource.Zone ? "Ograniczenie strefowe według mapy: " : "Ograniczenie prędkości: ")+Unit(Kph)+".";
            }
            if(GameLanguage.Code==GameLanguage.English) {
                if(Source==SpeedSource.Unrestricted) return "No fixed speed limit.";
                if(Source==SpeedSource.Walking) return "Walking pace. Game limit "+Unit(Kph)+".";
                string englishLabel=Source==SpeedSource.Estimated ? "Estimated speed limit " :
                    Source==SpeedSource.Zone ? "Mapped zone speed limit " : "Speed limit ";
                return englishLabel+Unit(Kph)+".";
            }
            if(Source==SpeedSource.Unrestricted) return "Фиксированного ограничения скорости нет.";
            if(Source==SpeedSource.Walking) return "Скорость шага. Игровой лимит "+Unit(Kph)+".";
            string label=Source==SpeedSource.Estimated ? "Расчётное ограничение " : Source==SpeedSource.Zone ? "Ограничение по зоне карты " : "Ограничение ";
            return label+Unit(Kph)+".";
        }
        public bool SameLimit(SpeedRule other) { return Kph==other.Kph && Source==other.Source; }
    }

    enum LaneFlow { Unknown, WithTraffic, Shared, Oncoming, Reversible }

    sealed class LaneRule : IEquatable<LaneRule> {
        public readonly int Total,Toward,Away,Shared;
        public readonly int Reversible;
        public readonly SpeedRule Standard;
        readonly SpeedRule?[] byLane;
        readonly bool reverseMiddle;
        public readonly int FirstLane;
        public int LastLane { get { return FirstLane>0 ? FirstLane+Toward-1 : Total; } }
        public int DrivingFirstLane { get { return FirstLane>0 ? FirstLane : 1; } }
        public LaneRule(int total,int toward,int away,int shared,SpeedRule speed,SpeedRule?[] limits=null,int first=0,int reversible=0,bool reverse=false) {
            Total=total; Toward=toward; Away=away; Shared=shared; Standard=speed;
            byLane=limits; FirstLane=first;
            Reversible=reversible;
            reverseMiddle=reverse;
        }
        public bool HasLaneLimits { get { return byLane!=null; } }
        public bool Equals(LaneRule other) {
            return ReferenceEquals(this,other) || other!=null && byLane==null && other.byLane==null &&
                Total==other.Total && Toward==other.Toward && Away==other.Away && Shared==other.Shared &&
                FirstLane==other.FirstLane && Reversible==other.Reversible && reverseMiddle==other.reverseMiddle &&
                Standard.SameLimit(other.Standard);
        }
        public override bool Equals(object other) { return Equals(other as LaneRule); }
        public override int GetHashCode() {
            unchecked {
                int hash=Total;
                hash=hash*31+Toward; hash=hash*31+Away; hash=hash*31+Shared;
                hash=hash*31+FirstLane; hash=hash*31+Reversible; hash=hash*31+(reverseMiddle ? 1 : 0);
                return (hash*31+(int)Standard.Source)*31+Standard.Kph.GetHashCode();
            }
        }
        public int LaneAt(double lateral,double halfWidth) {
            if(Total<=0) return 0;
            double fraction=(lateral+halfWidth)/(2*halfWidth);
            return Math.Max(1,Math.Min(Total,1+(int)Math.Floor(fraction*Total)));
        }
        public int DrivingLane(int lane) {
            return Total<=0 ? 0 : Math.Max(DrivingFirstLane,Math.Min(LastLane,lane));
        }
        public int CarriagewayLane(int lane) { return Total<=0 ? 0 : Math.Max(1,Math.Min(Total,lane)); }
        public LaneFlow FlowAt(int lane) {
            if(lane<1 || lane>Total) return LaneFlow.Unknown;
            if(FirstLane<=0) return Total==1 && Shared==1 ||
                Reversible==0 && Shared>0 && Toward==Away && Toward>0 && Toward+Away+Shared==Total &&
                lane>Toward && lane<=Toward+Shared ? LaneFlow.Shared : LaneFlow.Unknown;
            if(lane>=FirstLane && lane<=LastLane) return LaneFlow.WithTraffic;
            if(Away<=0 && Reversible==0) return LaneFlow.Unknown;
            int fromOwn=lane<FirstLane ? FirstLane-lane : lane-LastLane;
            if(fromOwn>Shared+Reversible) return LaneFlow.Oncoming;
            int start=(FirstLane>1 ? FirstLane-Shared-Reversible : LastLane+1)+(reverseMiddle ? Shared : 0);
            return lane>=start && lane<start+Reversible ? LaneFlow.Reversible : LaneFlow.Shared;
        }
        public int ReturnDirection(int lane) {
            return FlowAt(lane)!=LaneFlow.Oncoming ? 0 : lane<FirstLane ? 1 : -1;
        }
        public double Center(int lane,double halfWidth) { return Total<=0 ? 0 : -halfWidth+(lane-0.5)*(2*halfWidth/Total); }
        public SpeedRule LimitAt(int physicalLane) {
            int i=physicalLane-FirstLane;
            return byLane!=null && i>=0 && i<byLane.Length && byLane[i].HasValue ? byLane[i].Value : Standard;
        }
        public string Describe(double lateral,double halfWidth) {
            int lane=LaneAt(lateral,halfWidth);
            if(Toward>0) {
                if(FlowAt(lane)==LaneFlow.WithTraffic)
                    return GameLanguage.Text($"Полоса {lane-FirstLane+1} из {Toward} по ходу движения, счёт слева.",
                        $"Lane {lane-FirstLane+1} of {Toward} in your direction, counting from the left.",$"Pas {lane-FirstLane+1} z {Toward} w twoim kierunku, licząc od lewej.");
                return GameLanguage.Text($"Попутных полос: {Toward}.",$"Lanes in your direction: {Toward}.",$"Pasy w twoim kierunku: {Toward}.");
            }
            if(Shared>0 && Toward==0) return GameLanguage.Text("Общая полоса.","Shared lane.");
            return GameLanguage.Text("Число попутных полос не указано.","The number of lanes in your direction is unknown.");
        }

    }

    sealed class WayTraffic {
        public readonly LaneRule Forward,Backward;
        public WayTraffic(LaneRule forward,LaneRule backward) { Forward=forward; Backward=backward; }
    }

    static class TrafficRules {
        const int MaxLanes=24;
        static readonly Regex numeric=new Regex(@"^(\d+(?:[.,]\d+)?)\s*(km/?h|kph|kmph|mph|knots?|kt)?$",
            RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.Compiled);
        static string Get(Dictionary<string,string> tags,string key) {
            string value;
            return tags!=null && tags.TryGetValue(key,out value) ? value.Trim() : "";
        }
        static int Count(Dictionary<string,string> tags,string key) {
            int value;
            return int.TryParse(Get(tags,key),NumberStyles.None,CultureInfo.InvariantCulture,out value) &&
                value>=0 && value<=MaxLanes ? value : -1;
        }
        internal static SpeedRule? ParseSpeed(string value) {
            value=(value??"").Trim();
            if(value.Length==0) return null;
            if(value.Equals("none",StringComparison.OrdinalIgnoreCase)) return new SpeedRule(double.PositiveInfinity,SpeedSource.Unrestricted);
            if(value.Equals("walk",StringComparison.OrdinalIgnoreCase)) return new SpeedRule(5,SpeedSource.Walking);
            var zone=ZoneSpeed(value);
            if(zone.HasValue) return zone;
            var match=numeric.Match(value);
            double speed;
            if(!match.Success || !double.TryParse(match.Groups[1].Value.Replace(',','.'),NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,out speed)) return null;
            switch(match.Groups[2].Value.ToLowerInvariant()) {
                case "mph": speed*=1.609344; break;
                case "knot": case "knots": case "kt": speed*=1.852; break;
            }
            return speed>0 && speed<=350 ? (SpeedRule?)new SpeedRule(speed,SpeedSource.Mapped) : null;
        }
        // Interpret the mapped zone, without deriving local law from road class.
        static SpeedRule? ZoneSpeed(string value) {
            if(value.IndexOf(':')<0) return null;
            double speed;
            switch(value.ToUpperInvariant()) {
                case "RU:LIVING_STREET": case "BY:LIVING_STREET": speed=20; break;
                case "RU:URBAN": case "BY:URBAN": speed=60; break;
                case "RU:RURAL": case "BY:RURAL": speed=90; break;
                case "RU:MOTORWAY": speed=110; break;
                case "DE:URBAN": speed=50; break;
                case "DE:RURAL": speed=100; break;
                case "DE:MOTORWAY": return new SpeedRule(double.PositiveInfinity,SpeedSource.Unrestricted);
                case "GB:NSL_SINGLE": case "UK:NSL_SINGLE": speed=60*1.609344; break;
                case "GB:NSL_DUAL": case "GB:MOTORWAY": case "UK:NSL_DUAL": case "UK:MOTORWAY": speed=70*1.609344; break;
                default: return null;
            }
            return new SpeedRule(speed,SpeedSource.Zone);
        }
        static SpeedRule? GeneralSpeed(Dictionary<string,string> tags) {
            string defined=Get(tags,"maxspeed");
            var result=ParseSpeed(defined);
            if(result.HasValue || (defined!="" && defined!="implicit")) return result;
            return ZoneSpeed(Get(tags,"maxspeed:type"))??ZoneSpeed(Get(tags,"source:maxspeed"));
        }
        public static WayTraffic Read(Dictionary<string,string> tags,string highway,int oneWay,int forwardMarkings=0,int backwardMarkings=0,string drivingSide=null) {
            var fallback=new SpeedRule(DefaultSpeed(highway),SpeedSource.Estimated);
            var common=GeneralSpeed(tags)??fallback;
            SpeedRule forward=ParseSpeed(Get(tags,"maxspeed:forward"))??common;
            SpeedRule backward=ParseSpeed(Get(tags,"maxspeed:backward"))??common;
            int total=Count(tags,"lanes"), with=Count(tags,"lanes:forward"), against=Count(tags,"lanes:backward");
            int shared=Math.Max(0,Count(tags,"lanes:both_ways"));
            int reversible=Math.Max(0,Count(tags,"lanes:reversible"));
            if(reversible==0) reversible=Get(tags,"oneway:lanes").Split('|').Count(v=>v.Trim()=="reversible" || v.Trim()=="alternating");
            if(reversible>MaxLanes || oneWay!=0) reversible=0;
            if(reversible>0 && total>0 && with>0 && against>0 && with+against+shared==total)
                shared=Math.Max(0,shared-reversible);
            var withSpeeds=ReadLaneSpeeds(Get(tags,"maxspeed:lanes:forward"));
            var againstSpeeds=ReadLaneSpeeds(Get(tags,"maxspeed:lanes:backward"));
            var commonLanes=ReadLaneSpeeds(Get(tags,"maxspeed:lanes"));
            if(oneWay!=0) {
                if(oneWay>0) withSpeeds=withSpeeds??commonLanes;
                else againstSpeeds=againstSpeeds??commonLanes;
                if(total<=0) {
                    int explicitCount=oneWay>0 ? with : against;
                    var laneSpeeds=oneWay>0 ? withSpeeds : againstSpeeds;
                    total=explicitCount>0 ? explicitCount : laneSpeeds!=null ? laneSpeeds.Length : oneWay>0 ? forwardMarkings : backwardMarkings;
                }
                if(total<=0) total=1;
                with=oneWay>0 ? total : 0;
                against=oneWay<0 ? total : 0;
                shared=0;
            } else {
                if(with<0 && withSpeeds!=null) with=withSpeeds.Length;
                if(against<0 && againstSpeeds!=null) against=againstSpeeds.Length;
                if(with<0 && forwardMarkings>0) with=forwardMarkings;
                if(against<0 && backwardMarkings>0) against=backwardMarkings;
                int middle=shared+reversible;
                if(total<0 && with>=0 && against>=0) total=with+against+middle;
                if(total>0 && with>=0 && against<0 && total>with+middle) against=total-with-middle;
                if(total>0 && against>=0 && with<0 && total>against+middle) with=total-against-middle;
                if(total>0 && with<0 && against<0 && total>middle && (total-middle)%2==0) with=against=(total-middle)/2;
                if(total==1 && with<0 && against<0) shared=1;
                if(total<=0) {
                    if(with<0) with=1;
                    if(against<0) against=1;
                    total=with+against+shared+reversible;
                }
                if(total>MaxLanes) total=-1;
            }
            int firstForward=0,firstBackward=0;
            if(oneWay>0 && total>0) firstForward=1;
            if(oneWay<0 && total>0) firstBackward=1;
            string side=Get(tags,"driving_side");
            if(side=="") side=string.IsNullOrEmpty(drivingSide) ? "right" : drivingSide;
            if(oneWay==0 && total>0 && with>0 && against>0 && with+against+shared+reversible==total &&
                (side=="left" || side=="right")) {
                firstForward=side=="left" ? 1 : against+shared+reversible+1;
                firstBackward=side=="left" ? 1 : with+shared+reversible+1;
            }
            return new WayTraffic(
                new LaneRule(total,with,against,shared,forward,Compatible(withSpeeds,with,firstForward),firstForward,reversible),
                new LaneRule(total,against,with,shared,backward,Compatible(againstSpeeds,against,firstBackward),firstBackward,reversible,true));
        }
        static SpeedRule?[] ReadLaneSpeeds(string value) {
            if(value.Length==0) return null;
            string[] lanes=value.Split('|');
            if(lanes.Length>MaxLanes) return null;
            var result=lanes.Select(ParseSpeed).ToArray();
            return result.Any(rule=>rule.HasValue) ? result : null;
        }
        static SpeedRule?[] Compatible(SpeedRule?[] limits,int count,int first) {
            return limits!=null && limits.Length==count && first>0 ? limits : null;
        }
        static double DefaultSpeed(string highway) {
            switch(highway) {
                case "motorway": return 100;
                case "trunk": return 90;
                case "motorway_link": case "trunk_link": return 55;
                case "primary": return 70;
                case "secondary": case "tertiary": case "primary_link": case "secondary_link": return 55;
                case "living_street": return 20;
                case "track": case "service": return 30;
                default: return 50;
            }
        }
    }

    enum SpeedWarningEvent { None, LimitChanged, Exceeded }
    sealed class SpeedWarnings {
        public SpeedWarningEvent Event { get; private set; }
        bool initialized,over;
        double sinceWarning;
        SpeedRule previous;
        public string Update(SpeedRule limit,double kph,double elapsed,bool cruiseLowered) {
            bool changed=!initialized || !previous.SameLimit(limit);
            previous=limit; initialized=true;
            sinceWarning+=elapsed;
            bool above=kph>limit.Kph+0.05;
            bool announce=above && (!over || changed || sinceWarning>=14);
            if(announce) { over=true; sinceWarning=0; }
            else if(kph<=limit.Kph-0.45 || changed && !above) over=false;
            Event=announce ? SpeedWarningEvent.Exceeded : changed ? SpeedWarningEvent.LimitChanged : SpeedWarningEvent.None;
            string cruiseNotice=cruiseLowered ? GameLanguage.Text(" Круиз снижен до "," Cruise control reduced to ")+SpeedRule.Unit(limit.Kph)+"." : "";
            if(announce) return GameLanguage.Text("Превышение скорости. ","Speed limit exceeded. ")+SpeedRule.Unit(kph)+". "+limit.Describe()+cruiseNotice;
            if(changed) return limit.Describe()+cruiseNotice;
            return null;
        }
    }
}

