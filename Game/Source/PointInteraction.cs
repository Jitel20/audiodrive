using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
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
                foreach(char ch in id??"") hash=(hash^ch)*16777619;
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
                // No holiday calendar yet. Use normal weekly hours on simulated days.
                if(Regex.IsMatch(section,@"^\s*(?:PH|SH)\s+(?:off|closed)\s*$") && state!=OpeningState.Unknown) continue;
                var rule=Rule.Match(section);
                if(!rule.Success) { state=OpeningState.Unknown; continue; }
                string mode=rule.Groups["mode"].Value,hours=rule.Groups["hours"].Value;
                // A weekday selector on its own covers the entire day.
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
        internal const int MealMinutes=30;
        internal static string TypeLabel(Spot point) {
            var types=new List<string>();
            string amenity=MapLocation.Tag(point.Tags,"amenity");
            if(FuelStation(point)) types.Add("АЗС");
            if(Lodging.Matches(point)) types.Add("Жильё для аренды");
            if(amenity=="ferry_terminal") types.Add("Паромный терминал");
            if(ExchangePoint(point)) types.Add(amenity=="atm" ? "Банкомат" : amenity=="bank" ? "Банк" : "Обмен валют");
            if(MealVenue(point)) {
                int price=MealPriceCents(point.Tags);
                types.Add(price==2500 ? "Ресторан" : price==1600 ? "Кафе" : price==1200 ? "Фастфуд" : "Столовая");
            }
            if(Shop(point)) types.Add(MapLocation.Tag(point.Tags,"shop")=="supermarket" ? "Супермаркет" : "Магазин");
            if(AppearanceService(point)) types.Add("Автомойка");
            var learning=Skills.Classify(point);
            if(learning!=LearningPlace.None) types.Add(Skills.PlaceLabel(learning));
            if(PermitPlaces.ForeignMinistry(point)) types.Add("МИД");
            else if(PermitPlaces.Government(point)) types.Add("Государственное учреждение");
            if(PermitPlaces.DiplomaticCountry(point)!=null) types.Add("Дипломатическое учреждение");
            string rest=RoadRest.Label(point.Tags);
            if(rest!="") types.Add(rest);
            return types.Count==0 ? GameLanguage.Text("Объект","Location") : string.Join(", ",types.Select(InterfaceText.Translate));
        }
        internal static bool PublicService(Spot point) {
            string access=MapLocation.Tag(point.Tags,"access");
            // A customer can enter a business. Its driveway still has separate access rules.
            return (access=="customers" || !RoadAccess.Restricted(access)) && access!="employees" && access!="members" &&
                MapLocation.Tag(point.Tags,"disused")!="yes" && MapLocation.Tag(point.Tags,"abandoned")!="yes";
        }
        internal static bool ExchangePoint(Spot point) {
            var amenity=MapLocation.Tag(point.Tags,"amenity");
            return (amenity=="bank" || amenity=="atm" || amenity=="bureau_de_change") && PublicService(point);
        }
        internal static bool Shop(Spot point) {
            string shop=MapLocation.Tag(point.Tags,"shop");
            return shop!="" && shop!="no" && shop!="vacant" && shop!="disused" && shop!="closed" && PublicService(point);
        }
        internal static bool FuelStation(Spot point) { return MapLocation.Tag(point.Tags,"amenity")=="fuel" && PublicService(point); }
        internal static bool AppearanceService(Spot point) {
            var tags=point.Tags;
            if(!PublicService(point)) return false;
            return MapLocation.Tag(tags,"amenity")=="car_wash" || new[]{"yes","self_service","automatic","automated","manual","hand"}.Contains(MapLocation.Tag(tags,"car_wash")) ||
                MapLocation.Tag(tags,"service:vehicle:car_wash")=="yes" ||
                MapLocation.Tag(tags,"service:vehicle:detailing")=="yes";
        }
        internal static int WashPriceCents(Spot point) {
            var tags=point.Tags;
            string type=MapLocation.Tag(tags,"car_wash");
            if(MapLocation.Tag(tags,"car_wash:self_service")=="yes" || type=="self_service" ||
                MapLocation.Tag(tags,"amenity")=="car_wash" && MapLocation.Tag(tags,"self_service")=="yes") return 10;
            if(MapLocation.Tag(tags,"car_wash:automated")=="yes" || type=="automatic" || type=="automated" ||
                MapLocation.Tag(tags,"amenity")=="car_wash" && MapLocation.Tag(tags,"automated")=="yes") return 15;
            if(MapLocation.Tag(tags,"car_wash:automated")=="no" || type=="manual" || type=="hand" ||
                MapLocation.Tag(tags,"amenity")=="car_wash" && MapLocation.Tag(tags,"automated")=="no" ||
                MapLocation.Tag(tags,"service:vehicle:detailing")=="yes") return 25;
            return 15;
        }
        internal static bool MealVenue(Spot point) { return MealPriceCents(point.Tags)>0; }
        internal static int MealPriceCents(Dictionary<string,string> tags) {
            switch(MapLocation.Tag(tags,"access")) {
                case "private": case "no": case "employees": case "members": case "delivery": return 0;
            }
            if(MapLocation.Tag(tags,"food")=="no" || MapLocation.Tag(tags,"delivery")=="only" ||
                MapLocation.Tag(tags,"takeaway")=="only" || MapLocation.Tag(tags,"disused")=="yes" ||
                MapLocation.Tag(tags,"abandoned")=="yes") return 0;
            switch(MapLocation.Tag(tags,"amenity")) {
                case "restaurant": return 2500;
                case "cafe": case "ice_cream": return 1600;
                case "fast_food": return 1200;
                case "canteen": case "food_court": return 900;
            }
            if(MapLocation.Tag(tags,"cafe")=="yes") return 1600;
            if(MapLocation.Tag(tags,"restaurant")=="yes") return 2500;
            if(MapLocation.Tag(tags,"fast_food")=="yes") return 1200;
            if(MapLocation.Tag(tags,"food")=="yes" || MapLocation.Tag(tags,"cuisine")!="" ||
                MapLocation.Tag(tags,"canteen")=="yes") return 900;
            return 0;
        }
        internal static bool CanEat(Spot point,DateTimeOffset now) =>
            MealVenue(point) && Availability(point,now,out _,Meals)==OpeningState.Open;
        internal static OpeningState Availability(Spot point,DateTimeOffset now,out string hours,Service service=null) {
            if((RoadRest.Label(point.Tags)!="" || Lodging.Matches(point)) && MapLocation.Tag(point.Tags,"opening_hours")=="") {
                hours=GameLanguage.Text("круглосуточно","24 hours a day");
            } else {
                hours=OpeningHours.Schedule(point);
                var state=OpeningHours.Evaluate(hours,now);
                if(state!=OpeningState.Open) return state;
            }
            var kitchen=MapLocation.Tag(point.Tags,"opening_hours:kitchen");
            if(string.IsNullOrWhiteSpace(kitchen)) return OpeningState.Open;
            // Kitchen hours apply to meals, never to other services at the same location.
            if(service==null ? !MealVenue(point) || Services.Any(item=>item!=Meals && item.Matches(point)) : service!=Meals)
                return OpeningState.Open;
            hours=kitchen;
            return OpeningHours.Evaluate(kitchen,now);
        }
        internal static bool BuyMeal(GameCurrencies money,DriverProfile driver,string currency,BigInteger price,
            DateTimeOffset now,Action<DateTimeOffset> commit) {
            var end=now.AddMinutes(MealMinutes);
            if(!money.Debit(driver,currency,price)) return false;
            try { commit(end); }
            catch { money.Credit(driver,currency,price); throw; }
            return true;
        }
        internal static bool IsOpen(Spot point,DateTimeOffset now) {
            string hours;
            return Availability(point,now,out hours)==OpeningState.Open;
        }
        internal sealed class Service {
            internal readonly string Label;
            internal readonly Func<Spot,bool> Matches;
            internal Service(string label,Func<Spot,bool> matches) { Label=label; Matches=matches; }
        }
        static readonly Service Meals=new Service("Где поесть",MealVenue);
        internal static readonly Service[] Services={
            Meals,
            new Service("Гостиницы и жильё",Lodging.Matches),
            new Service("Заправки",FuelStation),
            new Service("Паромные терминалы",point=>MapLocation.Tag(point.Tags,"amenity")=="ferry_terminal"),
            new Service("Магазины",Shop),
            new Service("Государственные учреждения",PermitPlaces.Government),
            new Service("Министерства иностранных дел",PermitPlaces.ForeignMinistry),
            new Service("Дипломатические учреждения",point=>PermitPlaces.DiplomaticCountry(point)!=null),
            new Service("Банки, банкоматы и обмен валют",ExchangePoint),
            new Service("Автомойки и уход за автомобилем",AppearanceService),
            new Service("Библиотеки",point=>Skills.Classify(point)==LearningPlace.Library),
            new Service("Школы",point=>Skills.Classify(point)==LearningPlace.School),
            new Service("Другие учебные заведения",point=>Skills.Classify(point)==LearningPlace.Advanced),
            new Service("Места отдыха и карманы",point=>RoadRest.Label(point.Tags)!="")
        };
        internal static Spot[] Nearby(World world,double x,double y,int radius=Radius,Service service=null) {
            var candidates=service==null ? world.Around(x,y,radius) : world.PlacesFor(new[]{"service:"+service.Label},x,y,radius);
            return candidates.Distinct().Where(point=>service==null ? Services.Any(item=>item.Matches(point)) : service.Matches(point))
                .Select(point=>Tuple.Create(point,MapLocation.Distance(point,x,y)))
                .Where(hit=>hit.Item2<=radius).OrderBy(hit=>hit.Item2).Select(hit=>hit.Item1)
                .GroupBy(point=>point.OsmId==0 ? null : Tuple.Create(point.OsmType,point.OsmId))
                .SelectMany(group=>group.Key==null ? group : group.Take(1)).ToArray();
        }
    }
}
