using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AudioDrive {
    enum OpeningState { Open, Closed, Unknown }
    static class OpeningHours {
        static readonly string[] Days={"Mo","Tu","We","Th","Fr","Sa","Su"};
        static readonly string[] Months={"Jan","Feb","Mar","Apr","May","Jun","Jul","Aug","Sep","Oct","Nov","Dec"};
        const string Day="(?:Mo|Tu|We|Th|Fr|Sa|Su)";
        const string Month="(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)";
        const string Time="[0-9]{1,2}:[0-9]{2}";
        const string Span=Time+"\\s*-\\s*"+Time;
        static readonly Regex Rule=new Regex(@"^\s*(?:(?<months>"+Month+"(?:-"+Month+@")?)\s+)?(?:(?<days>"+Day+"(?:-"+Day+@")?(?:\s*,\s*"+Day+"(?:-"+Day+@")?)*)\s*)?(?<hours>"+Span+"(?:\\s*,\\s*"+Span+@")*|24/7)?\s*(?<mode>off|closed|open|unknown)?\s*$");
        static readonly Regex Comment=new Regex("\"[^\"\\r\\n]*\"");

        internal static string Schedule(Spot point) {
            var hours=MapLocation.Tag(point.Tags,"opening_hours");
            if(!string.IsNullOrWhiteSpace(hours)) return hours.Trim();
            unchecked {
                uint hash=2166136261;
                string id=point.OsmId!=0 ? point.OsmType+":"+point.OsmId.ToString(CultureInfo.InvariantCulture) : point.Name;
                foreach(char ch in id) hash=(hash^ch)*16777619;
                int start=8+(int)(hash%4);
                return start.ToString("D2")+":00-"+(start+12)+":00";
            }
        }
        static bool Selected(string selector,int value,string[] labels) {
            if(selector=="") return true;
            foreach(string piece in selector.Split(',')) {
                var bounds=piece.Trim().Split('-');
                int first=Array.IndexOf(labels,bounds[0]),last=Array.IndexOf(labels,bounds[bounds.Length-1]);
                if(first<=last ? value>=first && value<=last : value>=first || value<=last) return true;
            }
            return false;
        }
        static bool OnDate(Match rule,DateTimeOffset date) {
            return Selected(rule.Groups["months"].Value,date.Month-1,Months) &&
                Selected(rule.Groups["days"].Value,((int)date.DayOfWeek+6)%7,Days);
        }
        static int Minute(string time) {
            var parts=time.Trim().Split(':');
            int hour=int.Parse(parts[0],CultureInfo.InvariantCulture), minute=int.Parse(parts[1],CultureInfo.InvariantCulture);
            return hour>48 || minute>59 ? -1 : hour*60+minute;
        }
        internal static OpeningState Evaluate(string schedule,DateTimeOffset now) {
            if(string.IsNullOrWhiteSpace(schedule)) return OpeningState.Unknown;
            int minute=now.Hour*60+now.Minute;
            var state=OpeningState.Closed;
            // The final matching rule wins. Unknown calendar selectors are kept conservative.
            foreach(string section in Comment.Replace(schedule,"").Split(';')) {
                if(string.IsNullOrWhiteSpace(section)) continue;
                var rule=Rule.Match(section);
                if(!rule.Success) { state=OpeningState.Unknown; continue; }
                string mode=rule.Groups["mode"].Value,hours=rule.Groups["hours"].Value;
                if(mode=="" && hours=="") { state=OpeningState.Unknown; continue; }
                bool today=OnDate(rule,now);
                var status=mode=="unknown" ? OpeningState.Unknown : mode=="off" || mode=="closed" ? OpeningState.Closed : OpeningState.Open;
                if(hours=="" || hours=="24/7") { if(today) state=status; continue; }
                bool applies=false;
                foreach(string span in hours.Split(',')) {
                    var ends=span.Split('-');
                    int first=Minute(ends[0]),last=Minute(ends[1]);
                    if(first<0 || last<0 || first>=1440) return OpeningState.Unknown;
                    if(last<=first) last+=1440;
                    applies|=today && minute>=first && minute<last ||
                        minute+1440>=first && minute+1440<last && OnDate(rule,now.AddDays(-1));
                }
                if(applies) state=status;
                else if(today && status==OpeningState.Open && (rule.Groups["days"].Success || rule.Groups["months"].Success))
                    state=OpeningState.Closed;
            }
            return state;
        }
    }

    static class PointInteraction {
        internal const int Radius=50;
        internal static bool FuelStation(Spot point) { return MapLocation.Tag(point.Tags,"amenity")=="fuel"; }
        internal static Spot[] Nearby(World world,double x,double y) {
            return world.Around(x,y,Radius).Distinct().Where(FuelStation)
                .Select(point=>Tuple.Create(point,MapLocation.Distance(point,x,y)))
                .Where(hit=>hit.Item2<=Radius).OrderBy(hit=>hit.Item2).Select(hit=>hit.Item1)
                .GroupBy(point=>point.OsmId==0 ? null : Tuple.Create(point.OsmType,point.OsmId))
                .SelectMany(group=>group.Key==null ? group : group.Take(1)).ToArray();
        }
    }
}
