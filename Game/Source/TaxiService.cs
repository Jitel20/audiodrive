using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace AudioDrive {
    enum TaxiCategory { Standard, Transfer, Intercity }
    enum TaxiTariff { Economy, Metro, Comfort, Child, ComfortPlus, Transfer, Business, Intercity }

    sealed class TaxiRank {
        internal readonly TaxiTariff Tariff;
        internal readonly string Name, Label;
        internal readonly int Threshold, Rate, Reward;
        internal readonly decimal ExperienceFactor;
        TaxiRank(TaxiTariff tariff,string name,string label,int threshold,int rate,int reward,decimal experienceFactor=1m) {
            Tariff=tariff; Name=name; Label=label; Threshold=threshold; Rate=rate; Reward=reward;
            ExperienceFactor=experienceFactor;
        }
        static readonly TaxiRank[] Ranks={
            new TaxiRank(TaxiTariff.Economy,"Стажёр","Эконом",0,100,10),
            new TaxiRank(TaxiTariff.Metro,"Водитель","До метро",40,110,11,1.10m),
            new TaxiRank(TaxiTariff.Comfort,"Опытный водитель","Комфорт",100,130,12,1.20m),
            new TaxiRank(TaxiTariff.Child,"Профессионал","Детский",400,140,13,1.30m),
            new TaxiRank(TaxiTariff.ComfortPlus,"Старший водитель","Комфорт плюс",550,160,14,1.40m),
            new TaxiRank(TaxiTariff.Transfer,"Водитель трансферов","Трансфер",180,150,16),
            new TaxiRank(TaxiTariff.Business,"Водитель бизнес-класса","Бизнес",750,200,17,1.60m),
            new TaxiRank(TaxiTariff.Intercity,"Водитель дальних поездок","Межгород",280,125,20)
        };
        static readonly TaxiRank[] Progression=Ranks.OrderBy(rank=>rank.Threshold).ToArray();
        internal static TaxiRank For(TaxiTariff tariff) { return Ranks[(int)tariff]; }
        internal int MinimumAppearance {
            get {
                switch(Tariff) {
                    case TaxiTariff.Comfort: return 30;
                    case TaxiTariff.ComfortPlus: return 50;
                    case TaxiTariff.Business: return 80;
                    default: return 0;
                }
            }
        }
        internal static string LostTariffs(DriverProfile driver,double before,double after) {
            if(driver==null || before<=after) return "";
            string warning="";
            foreach(var rank in Ranks) {
                int threshold=rank.MinimumAppearance;
                if(before<threshold || after>=threshold ||
                    !driver.TaxiApps.Values.Any(a=>a.Registered && rank.Available(a.Reputation,false))) continue;
                warning+=rank.ConditionWarning(after);
            }
            return warning=="" ? "" : warning+GameLanguage.Text(
                " Восстановите внешний вид на мойке или в гараже на базе.",
                " Visit a car wash or your garage at home to restore the exterior.");
        }
        internal string ConditionWarning(double condition) {
            return condition>=MinimumAppearance ? "" : GameLanguage.Text(
                $" Тариф «{Label}» недоступен. Внешний вид {Math.Floor(condition)}%, нужно не менее {MinimumAppearance}%.",
                $" {InterfaceText.English(Label)} is unavailable. Exterior condition is {Math.Floor(condition)}%. This fare requires at least {MinimumAppearance}%.");
        }
        internal static string Restrictions(DriverProfile driver,Drive car,TaxiAccount account,bool admin) {
            string result="";
            foreach(var rank in Progression) {
                if(!rank.Available(account.Reputation,admin)) continue;
                result+=rank.ConditionWarning(car.Appearance);
                if(rank.Tariff==TaxiTariff.Child && !InventoryRules.HasChildSeat(driver,car))
                    result+=GameLanguage.Text(" Для детского тарифа нужно детское кресло. Его можно купить в любом магазине.",
                        " The Child Seat fare requires a child seat. You can buy one at any shop.");
            }
            return result;
        }
        internal bool Available(long reputation,bool administratorMode) { return administratorMode || reputation>=Threshold; }
        internal static TaxiRank Current(long reputation) { return Progression.Last(rank=>reputation>=rank.Threshold || rank.Threshold==0); }
        internal static string Progress(long reputation) {
            var current=Current(reputation);
            var next=Progression.FirstOrDefault(rank=>rank.Threshold>reputation);
            if(GameLanguage.Code==GameLanguage.English) {
                string progress=$"{InterfaceText.English(current.Name)}. Reputation: {reputation}";
                if(next==null) return progress+". Highest rank.";
                return progress+$" of {next.Threshold}. Earn {next.Threshold-reputation} more to reach "+
                    $"{InterfaceText.English(next.Name)} and unlock {InterfaceText.English(next.Label)}.";
            }
            return current.Name+". Репутация: "+reputation+(next==null ? ". Высший ранг." :
                " из "+next.Threshold+". До ранга «"+next.Name+"» осталось "+(next.Threshold-reputation)+
                ". Откроется «"+next.Label+"».");
        }
    }
    sealed class TaxiPoint {
        public string Name {get;set;}
        public string Address {get;set;}
        public string Settlement {get;set;}
        public string OsmType {get;set;}
        public long OsmId {get;set;}
        public int Level {get;set;}
        public double Latitude {get;set;}
        public double Longitude {get;set;}
        public double? EntranceLatitude {get;set;}
        public double? EntranceLongitude {get;set;}
        public long EntranceId {get;set;}
        public string EntranceType {get;set;}
        public int? RoadAccessLevel {get;set;}
        public string Label { get { string label=string.IsNullOrEmpty(Name) ? Address :
            string.IsNullOrEmpty(Address) || string.Equals(Name,Address,StringComparison.CurrentCultureIgnoreCase) ?
                LandmarkCatalog.DisplayName(Name) : LandmarkCatalog.DisplayName(Name)+", "+Address;
            return string.IsNullOrEmpty(Settlement) || (label??"").IndexOf(Settlement,StringComparison.OrdinalIgnoreCase)>=0 ? label : label+", "+Settlement; } }

        internal static TaxiPoint From(World world,Spot point,Spot entrance=null,bool roadAccess=false) {
            var geo=world.Location.Geographic(point.X,point.Y);
            var door=entrance==null ? null : world.Location.Geographic(entrance.X,entrance.Y);
            return new TaxiPoint {Name=point.Name,Address=MapLocation.PlaceAddress(world,point,entrance),OsmType=point.OsmType,OsmId=point.OsmId,
                Latitude=geo.Item1,Longitude=geo.Item2,Level=point.Level,
                EntranceLatitude=door==null ? (double?)null : door.Item1,EntranceLongitude=door==null ? (double?)null : door.Item2,
                EntranceId=entrance==null ? 0 : entrance.OsmId,EntranceType=entrance==null ? null : entrance.OsmType,
                RoadAccessLevel=roadAccess && entrance!=null ? (int?)entrance.Level : null};
        }
        internal Spot Resolve(World world) {
            if(world.Location==null) return null;
            var location=world.Location.Point(Latitude,Longitude);
            var resolved=world.Around(location.X,location.Y,8)
                .Concat(world.Around(location.X,location.Y,8,false))
                .Where(point=>point.Level==Level && MapLocation.Distance(point,location.X,location.Y)<=8 &&
                    (OsmId>0 ? point.OsmId==OsmId && point.OsmType==OsmType :
                        point.Name==Name && (point.Address==Address || string.IsNullOrEmpty(point.Address))))
                .OrderBy(point=>MapLocation.Distance(point,location.X,location.Y)).FirstOrDefault();
            if(resolved==null || !EntranceLatitude.HasValue || !EntranceLongitude.HasValue) return resolved;
            var access=world.Location.Point(EntranceLatitude.Value,EntranceLongitude.Value);
            if(RoadAccessLevel.HasValue) {
                access.Level=RoadAccessLevel.Value;
                access.HasLevel=true;
                return AtEntrance(resolved,access);
            }
            var entrance=world.EntrancesNear(access.X,access.Y,8).Concat(EntranceId>0 ? world.Around(access.X,access.Y,8) : Enumerable.Empty<Spot>())
                .Where(door=>(EntranceId>0 ? door.OsmId==EntranceId && door.OsmType==EntranceType :
                door.Level==Level && (resolved.Address!="" && resolved.Address==door.Address || resolved.Name!="" && resolved.Name==door.Name)) &&
                MapLocation.Distance(door,access.X,access.Y)<=8)
                .OrderBy(door=>MapLocation.Distance(door,access.X,access.Y)).FirstOrDefault();
            return entrance==null ? resolved : AtEntrance(resolved,entrance);
        }
        internal static Spot AtEntrance(Spot venue,Spot entrance) {
            return new Spot {X=entrance.X,Y=entrance.Y,Name=venue.Name,Address=venue.Address,Level=entrance.Level,
                HasLevel=entrance.HasLevel,Tags=venue.Tags,MapSource=venue.MapSource,OsmType=venue.OsmType,OsmId=venue.OsmId};
        }
    }
    sealed class TaxiOrder : PickupWork {
        public string PickupBonusMinor {get;set;}
        public int TripMeters {get;set;}
        public bool OnBoard {get;set;}
        internal override decimal ExperienceBasis => BaseExperience;
        public decimal? QuotedExperience {get;set;}
        public TaxiTariff Tariff {get;set;}
        internal TaxiRank Terms { get { return TaxiRank.For(Tariff); } }
        internal override TaxiPoint Current { get { return OnBoard ? Dropoff : Pickup; } }
        internal string Action { get { return GameLanguage.Text(OnBoard ? "Высадить пассажира" : "Забрать пассажира",OnBoard ? "Drop off passenger" : "Pick up passenger"); } }
        internal decimal BaseExperience { get { return QuotedExperience??TaxiService.StandardExperience(TripMeters); } }
        internal int ExperienceReward { get { return (int)Math.Round(BaseExperience,MidpointRounding.AwayFromZero); } }
        internal override (int Points,int Remainder) ReputationQuote(DriverProfile driver,double appearance,TaxiAccount account) =>
            Skills.ReputationQuote(driver,Terms.Reward,appearance,false,account,RewardPenalty);
        internal override int CompletionExperience => AwardedExperience;
        internal int AwardedExperience { get { return PickupExperience.HasValue ? PickupReward : ExperienceReward; } }
        internal TaxiOrder Refresh(RoutePlan.OrderRouting routes,GameCurrencies money) {
            int limit=Tariff==TaxiTariff.Intercity || PickupMeters>3000 ? 10000 : 3000;
            int min=Tariff==TaxiTariff.Intercity ? 50000 : Tariff==TaxiTariff.Metro ? 1000 : 2000;
            int max=Tariff==TaxiTariff.Intercity ? 200000 : Tariff==TaxiTariff.Transfer ? 60000 : 15000;
            if(!routes.Recheck(Pickup,Dropoff,Country,limit,min,max,out var route,out var delivery)) return null;
            var result=(TaxiOrder)MemberwiseClone();
            result.PickupMeters=(int)Math.Round(route.Meters);
            result.TripMeters=(int)Math.Round(delivery.Meters);
            result.QuotedExperience=TaxiService.QuoteExperience(Tariff,result.TripMeters);
            var bonus=Tariff==TaxiTariff.Intercity ? BigInteger.Zero : TaxiService.PickupBonus(money,result.PickupMeters,Currency,Country);
            result.PickupBonusMinor=bonus.IsZero ? null : bonus.ToString(CultureInfo.InvariantCulture);
            result.Fare=(TaxiService.Quote(money,result.TripMeters,Currency,Tariff,Country)+bonus).ToString(CultureInfo.InvariantCulture);
            return result;
        }
        internal string Describe(GameCurrencies money,DriverNeeds needs=null,double appearance=100,DriverProfile driver=null) {
            int quote=OnBoard || needs==null ? ExperienceReward : Skills.ExperienceQuote(driver,needs,BaseExperience,RewardPenalty);
            if(GameLanguage.Code==GameLanguage.English) {
                string xp=OnBoard && PickupExperience.HasValue ? $"Base XP: {ExperienceReward}. XP to be awarded: {AwardedExperience}." :
                    quote!=ExperienceReward ? $"Base XP: {ExperienceReward}. Estimated XP: {quote}." : $"XP: {ExperienceReward}.";
                string bonus=string.IsNullOrEmpty(PickupBonusMinor) ? "" : " Includes a pickup bonus of "+
                    money.DescribeAmount(Currency,Realism.Payment(BigInteger.Parse(PickupBonusMinor,CultureInfo.InvariantCulture),UsedRelaxedDriving))+".";
                int reputation=ReputationQuote(driver,appearance,driver==null ? null : PhoneData.Account(driver,Country)).Points;
                return $"{InterfaceText.Translate(Terms.Label)}. Pickup: {Pickup.Label}. Destination: {Dropoff.Label}. "+
                    string.Create(GameLanguage.Culture,$"Pickup distance: {PickupMeters/1000.0:0.0} km. Distance with passenger: {TripMeters/1000.0:0.0} km. ")+
                    $"Fare: {money.DescribeAmount(Currency,Payment)}.{bonus} {xp} Reputation: {reputation}.";
            }
            string experience="Опыт за заказ: "+ExperienceReward+".";
            if(OnBoard && PickupExperience.HasValue)
                experience="Базовый опыт: "+ExperienceReward+". Будет начислено: "+AwardedExperience+".";
            else if(quote!=ExperienceReward)
                experience="Базовый опыт: "+ExperienceReward+". "+(Skills.Level(driver,SkillKind.Professional)==0 ? "По текущему состоянию: " : "С учётом навыков и состояния: ")+quote+".";
            return Terms.Label+". Подача: "+Pickup.Label+". Назначение: "+Dropoff.Label+". До пассажира при заказе "+
                (PickupMeters/1000.0).ToString("0.0")+" км. С пассажиром "+(TripMeters/1000.0).ToString("0.0")+
                " км. Оплата "+money.DescribeAmount(Currency,Payment)+". "+
                (string.IsNullOrEmpty(PickupBonusMinor) ? "" : "В том числе доплата за подачу "+
                    money.DescribeAmount(Currency,Realism.Payment(BigInteger.Parse(PickupBonusMinor,CultureInfo.InvariantCulture),UsedRelaxedDriving))+". ")+
                experience+" Репутация: "+ReputationQuote(driver,appearance,driver==null ? null : PhoneData.Account(driver,Country)).Points+".";
        }
    }
    static class TaxiService {
        internal static BigInteger PickupBonus(GameCurrencies money,int meters,string currency,string country="US",EconomyCategory category=EconomyCategory.Taxi) {
            return money.Price(country,currency,category,(Math.Max(0,meters-3000)*50+500)/1000);
        }
        internal static int StandardExperience(int meters) { return 5+Math.Max(0,Math.Min(7,meters/2000)); }
        internal static decimal QuoteExperience(TaxiTariff tariff,int meters) {
            if(tariff==TaxiTariff.Intercity) return 20+meters/5000;
            if(tariff==TaxiTariff.Transfer) return 9+meters/3000;
            return StandardExperience(meters)*TaxiRank.For(tariff).ExperienceFactor;
        }
        internal static BigInteger Quote(GameCurrencies money,int meters,string currency,TaxiTariff tariff=TaxiTariff.Economy,string country="US") {
            // 3 USD base fare plus 1 USD per kilometre, with a minimum of 5 USD.
            int usdCents=Math.Max(500,300+(meters*100+500)/1000);
            return money.Price(country,currency,EconomyCategory.Taxi,(usdCents*TaxiRank.For(tariff).Rate+50)/100);
        }
        static double Length(RoutePlan route,Road current,double offset) {
            return route.Meters;
        }
        internal static string Country(World world,Spot point,Func<string,string> sourceCountry) {
            return CountryAccess.Normalize(CountryAccess.At(world,point.X,point.Y) ?? Nonempty(MapLocation.Tag(point.Tags,"addr:country")) ?? sourceCountry(point.MapSource));
        }
        static string Nonempty(string value) { return string.IsNullOrEmpty(value) ? null : value; }
        internal static bool StaysInCountry(World world,RoutePlan route,string country,Road current,double offset) {
            for(int i=0;i<route.Roads.Length;i++) {
                var road=route.Roads[i];
                double start=i==0 ? (road==current ? offset : road==current.Back ? road.Length-offset : 0) : 0;
                if(!InCountry(world,road,country,start,i==route.Roads.Length-1 ? route.DestinationOffset : road.Length)) return false;
            }
            return true;
        }
        internal static bool InCountry(World world,Road road,string country,double start,double end) {
            var from=road.Back.To;
            int steps=road.Ferry!=null ? 1 : Math.Max(1,(int)Math.Ceiling(Math.Abs(end-start)/250));
            for(int step=0;step<=steps;step++) {
                double t=(start+(end-start)*step/steps)/road.Length;
                string at=CountryAccess.At(world,from.X+(road.To.X-from.X)*t,from.Y+(road.To.Y-from.Y)*t);
                if(at!=null && !string.Equals(at,country,StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }
        static bool PassengerPoint(Spot point) {
            if(point.Address!="") return true;
            return point.Name!="" && LandmarkCatalog.Categories(point).Any(tag=>
                tag.Key=="amenity" || tag.Key=="shop" || tag.Key=="tourism" ||
                tag.Key=="public_transport" || tag.Key=="railway" || tag.Key=="leisure");
        }
        internal static Spot Entrance(Spot point,Spot[] entrances) {
            if(point.Address=="" && point.Name=="") return null;
            return entrances.Where(door=>door.Level==point.Level && MapLocation.Distance(door,point.X,point.Y)<=120 &&
                (point.Address!="" && point.Address==door.Address || point.Name!="" && point.Name==door.Name))
                .OrderBy(door=>MapLocation.Tag(door.Tags,"entrance")=="main" ? 0 : 1)
                .ThenBy(door=>MapLocation.Distance(door,point.X,point.Y)).FirstOrDefault();
        }
        static Spot[] Sample(World world,double x,double y,double inner,int radius,int limit,Random random,CancellationToken cancel) {
            var sample=new List<Spot>(limit);
            int seen=0;
            var addresses=world.DiskAddresses==null ? world.Around(x,y,radius,false) :
                world.DiskAddresses.RandomAddresses(random,x,y,radius).Where(point=>{
                    cancel.ThrowIfCancellationRequested();
                    double distance=MapLocation.Distance(point,x,y);
                    return distance>=inner && distance<=radius && PassengerPoint(point);
                }).Take(limit*4);
            foreach(var point in world.Around(x,y,radius).Concat(addresses)) {
                cancel.ThrowIfCancellationRequested();
                double distance=MapLocation.Distance(point,x,y);
                if(distance<inner || distance>radius || !PassengerPoint(point)) continue;
                // Sample throughout the radius, without building a list of all regional addresses.
                int slot=random.Next(++seen);
                if(sample.Count<limit) sample.Add(point);
                else if(slot<limit) sample[slot]=point;
            }
            return sample.Distinct().OrderBy(point=>random.Next()).ToArray();
        }
        static string Tag(Spot point,string key) { return MapLocation.Tag(point.Tags,key); }
        static bool Metro(Spot point) {
            return (Tag(point,"railway")=="station" || Tag(point,"public_transport")=="station") &&
                (Tag(point,"station")=="subway" || Tag(point,"subway")=="yes");
        }
        static bool Hotel(Spot point) { return Tag(point,"tourism")=="hotel"; }
        static bool ExcludedAviation(Spot point) {
            string types=Tag(point,"aerodrome")+";"+Tag(point,"aerodrome:type");
            return Tag(point,"access")=="private" || Tag(point,"access")=="no" || Tag(point,"passenger")=="no" ||
                Tag(point,"disused")=="yes" || Tag(point,"abandoned")=="yes" || Tag(point,"military")=="airfield" ||
                Tag(point,"terminal")=="cargo" || Tag(point,"aeroway:terminal")=="cargo" || Tag(point,"usage")=="freight" ||
                Tag(point,"club")=="aeronautics" || Tag(point,"club")=="aviation" ||
                types.Split(';').Any(type=>type=="military" || type=="airstrip" || type=="airfield" ||
                    type=="gliding" || type=="airsport" || type=="private" || type=="cargo");
        }
        static bool PassengerAerodrome(Spot point) {
            if(Tag(point,"aeroway")!="aerodrome" || ExcludedAviation(point)) return false;
            string iata=Tag(point,"iata");
            return Tag(point,"passenger")=="yes" || Tag(point,"scheduled_service")=="yes" ||
                iata.Length==3 && iata.All(letter=>letter>='A' && letter<='Z');
        }
        static bool Airport(World world,Spot point) {
            if(Tag(point,"aeroway")!="terminal") return PassengerAerodrome(point);
            string name=Tag(point,"name")+" "+Tag(point,"name:en");
            if(ExcludedAviation(point) || Tag(point,"building:part")=="yes" ||
                name.IndexOf("cargo",StringComparison.OrdinalIgnoreCase)>=0 ||
                name.IndexOf("грузов",StringComparison.OrdinalIgnoreCase)>=0 ||
                name.IndexOf("business aviation",StringComparison.OrdinalIgnoreCase)>=0 ||
                name.IndexOf("бизнес-авиац",StringComparison.OrdinalIgnoreCase)>=0) return false;
            return Tag(point,"passenger")=="yes" || Tag(point,"scheduled_service")=="yes" ||
                world.PlacesFor(new[]{"aerodrome"},point.X,point.Y,2500).Any(airport=>PassengerAerodrome(airport) &&
                    MapLocation.Distance(airport,point.X,point.Y)<=2500);
        }
        internal static bool Terminal(World world,Spot point) => Terminal(world,point,Airport(world,point));
        static bool Terminal(World world,Spot point,bool airport) {
            if(Tag(point,"access")=="private" || Tag(point,"access")=="no" || Tag(point,"passenger")=="no") return false;
            if(airport || Tag(point,"amenity")=="bus_station") return true;
            string railway=Tag(point,"railway"),kind=Tag(point,"station");
            if(Metro(point) || kind=="light_rail" || kind=="tram" || Tag(point,"usage")=="freight" ||
                Tag(point,"train")=="no" || Tag(point,"disused")=="yes" || Tag(point,"abandoned")=="yes" ||
                railway!="" && railway!="station") return false;
            if(railway!="station" && !(Tag(point,"public_transport")=="station" && Tag(point,"train")=="yes") &&
                Tag(point,"building")!="train_station") return false;
            string wikidata=Tag(point,"wikidata");
            return world.LongDistanceStops.Contains(Tuple.Create(point.OsmType,point.OsmId)) ||
                wikidata=="Q801196" || wikidata=="Q1344454";
        }
        static bool Settlement(Spot point) {
            switch(Tag(point,"place")) {
                case "city": case "town": case "village": case "hamlet": return true;
                default: return false;
            }
        }
        static string SettlementAt(Spot point,Spot[] localities) {
            string city=Tag(point,"addr:city");
            if(city!="") return city;
            double closest=double.PositiveInfinity;
            Spot nearest=null;
            foreach(var place in localities) {
                double dx=place.X-point.X,dy=place.Y-point.Y;
                double squared=dx*dx+dy*dy;
                if(squared>=closest || squared>15000d*15000) continue;
                double radius=Tag(place,"place") switch { "city"=>15000, "town"=>7000, _=>2500 };
                if(squared<=radius*radius) { nearest=place; closest=squared; }
            }
            return nearest?.Name??"";
        }
        internal static bool SameStop(Spot first,Spot second) {
            return first.Level==second.Level &&
                (first.OsmId>0 && first.OsmId==second.OsmId && first.OsmType==second.OsmType ||
                    MapLocation.Distance(first,second.X,second.Y)<=15 ||
                    first.Address!="" && string.Equals(first.Address,second.Address,StringComparison.OrdinalIgnoreCase) &&
                    MapLocation.Distance(first,second.X,second.Y)<=75);
        }
        static bool SameRailTerminal(Spot first,Spot second) {
            string id=Tag(first,"wikidata");
            return (Tag(first,"building")=="train_station" && Tag(second,"railway")=="station" ||
                Tag(second,"building")=="train_station" && Tag(first,"railway")=="station") &&
                id!="" && id==Tag(second,"wikidata") && MapLocation.Distance(first,second.X,second.Y)<=350;
        }
        internal static TaxiOrder[] Generate(World world,Drive car,DriverProfile driver,GameCurrencies money,Func<string,string> sourceCountry,Random random,
            string appCountry,TaxiCategory category=TaxiCategory.Standard,bool administratorMode=false,
            CancellationToken cancel=default(CancellationToken),bool avoidTolls=false,bool avoidFerries=false) {
            cancel.ThrowIfCancellationRequested();
            var account=PhoneData.Account(driver,appCountry);
            if(car.RidingFerry!=null || world.Location==null || account==null || !account.Registered || driver.TaxiOrder!=null || driver.FoodOrder!=null ||
                CountryAccess.Effective(driver,appCountry).Status<CountryStatus.Work) return new TaxiOrder[0];
            string currentCountry=CountryAccess.At(world,car.X,car.Y);
            if(currentCountry!=null && !string.Equals(currentCountry,appCountry,StringComparison.OrdinalIgnoreCase)) return new TaxiOrder[0];
            long reputation=account.Reputation;
            if(category==TaxiCategory.Transfer && !TaxiRank.For(TaxiTariff.Transfer).Available(reputation,administratorMode) ||
                category==TaxiCategory.Intercity && !TaxiRank.For(TaxiTariff.Intercity).Available(reputation,administratorMode)) return new TaxiOrder[0];
            var offers=new List<TaxiOrder>();
            var usedVenues=new List<Spot>(3);
            var usedStops=new List<Spot>(3);
            var usedPickups=new List<Spot>();
            bool transfers=category==TaxiCategory.Transfer, intercity=category==TaxiCategory.Intercity;
            bool extendedPickup=!intercity && random.Next(100)<15;
            int offerLimit=random.Next(1,6);
            bool metroAvailable=category==TaxiCategory.Standard && TaxiRank.For(TaxiTariff.Metro).Available(reputation,administratorMode);
            var mappedAirports=new HashSet<Spot>();
            var transferPoints=transfers ? world.PlacesFor(new[]{"transfer"},car.X,car.Y,70000,cancel).Where(point=>{
                cancel.ThrowIfCancellationRequested();
                if(MapLocation.Distance(point,car.X,car.Y)>70000) return false;
                bool airport=Airport(world,point);
                if(!Hotel(point) && !Terminal(world,point,airport)) return false;
                if(airport) mappedAirports.Add(point);
                return true;
            }).ToArray() : Array.Empty<Spot>();
            var localities=intercity || transfers ? world.Localities.Where(place=>intercity ? Settlement(place) :
                Tag(place,"place")=="city" || Tag(place,"place")=="town")
                .Where(place=>MapLocation.Distance(place,car.X,car.Y)<=(intercity ? 220000 : 85000)).ToArray() : new Spot[0];
            var metros=metroAvailable ? world.PlacesFor(new[]{"metro"},car.X,car.Y,25000,cancel).Where(Metro)
                .Where(point=>MapLocation.Distance(point,car.X,car.Y)<=25000).ToArray() : new Spot[0];
            int pickupRadius=intercity || extendedPickup ? 10000 : 3000;
            var pickups=transfers ? transferPoints.Where(point=>{
                    double distance=MapLocation.Distance(point,car.X,car.Y);
                    return distance>=65 && distance<=pickupRadius;
                }).OrderBy(point=>random.Next()).ToArray()
                : Sample(world,car.X,car.Y,65,intercity ? 10000 : 3000,metroAvailable ? 32 : 18,random,cancel)
                    .Concat(extendedPickup ? Sample(world,car.X,car.Y,3000,10000,12,random,cancel) : new Spot[0]).Distinct().ToArray();
            if(pickups.Length==0) return offers.ToArray();
            int searchRadius=intercity ? 210000 : transfers ? 70000 : 15000+pickupRadius;
            var destinations=transfers ? transferPoints.Where(point=>MapLocation.Distance(point,car.X,car.Y)<=searchRadius)
                    .OrderBy(point=>random.Next()).ToArray()
                : intercity ? localities.Where(place=>MapLocation.Distance(place,car.X,car.Y)<=searchRadius)
                    .OrderByDescending(place=>MapLocation.Distance(place,car.X,car.Y)>=47000)
                    .ThenBy(place=>random.Next()).Take(24).SelectMany(place=>
                    Sample(world,place.X,place.Y,0,2000,4,random,cancel)).Distinct().ToArray()
                : Sample(world,car.X,car.Y,900,searchRadius,64,random,cancel);
            using var routes=new RoutePlan.OrderRouting(world,car,cancel,avoidTolls,avoidFerries);
            Func<Spot,IEnumerable<Spot>> approaches=point=>world.RoadsNear(point.X,point.Y,RoutePlan.MaxApproachDistance);
            var premium=new[]{TaxiTariff.Comfort,TaxiTariff.Child,TaxiTariff.ComfortPlus,TaxiTariff.Business}
                .Where(tariff=>TaxiRank.For(tariff).Available(reputation,administratorMode) && car.Appearance>=TaxiRank.For(tariff).MinimumAppearance &&
                    (tariff!=TaxiTariff.Child || InventoryRules.HasChildSeat(driver,car))).ToArray();
            var metroByPickup=metros.Length==0 ? null : pickups.ToDictionary(pickup=>pickup,pickup=>NearestMetro(pickup,metros));
            pickups=pickups.OrderByDescending(pickup=>extendedPickup && MapLocation.Distance(pickup,car.X,car.Y)>3000)
                .ThenByDescending(pickup=>metroByPickup?[pickup]!=null).ToArray();
            bool metroOffered=false;
            bool airportOffered=false, extendedOffered=false;
            var entranceByPoint=new Dictionary<Spot,Spot>();
            Func<Spot,Spot> entranceFor=point=>{
                Spot door;
                if(!entranceByPoint.TryGetValue(point,out door)) entranceByPoint.Add(point,door=Entrance(point,world.EntrancesNear(point.X,point.Y,120).ToArray()));
                return door;
            };
            var terminalAccess=new Dictionary<Spot,Spot[]>();
            Func<Spot,Spot[]> accessFor=point=>{
                Spot[] access;
                if(terminalAccess.TryGetValue(point,out access)) return access;
                bool airport=Tag(point,"aeroway")=="terminal";
                double radius=airport || Tag(point,"building")!="train_station" ? 350 : 150;
                access=world.EntrancesNear(point.X,point.Y,radius)
                    .OrderBy(door=>Tag(door,"entrance")=="main" ? 0 : 1)
                    .ThenBy(door=>MapLocation.Distance(door,point.X,point.Y))
                    .Select(door=>RoutePlan.TerminalAccess(world,door,approaches(door))).Where(door=>door!=null)
                    .GroupBy(door=>Tuple.Create((int)(door.X/20),(int)(door.Y/20),door.Level))
                    .Select(group=>group.First()).Take(8).ToArray();
                terminalAccess.Add(point,access);
                return access;
            };
            Func<Spot,bool> hasApproach=point=>{
                cancel.ThrowIfCancellationRequested();
                if(routes.Reachable(point)) return true;
                var door=entranceFor(point);
                if(door!=null) {
                    var target=TaxiPoint.AtEntrance(point,door);
                    if(routes.Reachable(target)) return true;
                }
                return Tag(point,"aeroway")!="aerodrome" && accessFor(point).Length>0;
            };
            var airports=transfers ? destinations.Where(point=>mappedAirports.Contains(point) && hasApproach(point)).ToArray() : Array.Empty<Spot>();
            var hotels=transfers ? destinations.Where(Hotel).ToArray() : new Spot[0];
            var stations=transfers ? destinations.Where(point=>!Hotel(point) && !mappedAirports.Contains(point))
                .OrderByDescending(point=>Tag(point,"building")=="train_station").ToArray() : new Spot[0];
            var transportBuildings=new HashSet<Spot>(stations.Concat(airports.Where(point=>Tag(point,"aeroway")=="terminal")));
            var terminals=stations.Concat(airports).ToArray();
            var airportSet=new HashSet<Spot>(airports);
            var airportPickups=transfers ? pickups.Where(point=>airportSet.Contains(point) || Hotel(point))
                .OrderByDescending(point=>airportSet.Contains(point)).ToArray() : pickups;
            var pickupRoutes=new Dictionary<Spot,Tuple<RoutePlan,Spot>>();
            var settlements=new Dictionary<Spot,string>();
            Func<Spot,string> settlementOf=point=>{
                string value;
                if(!settlements.TryGetValue(point,out value)) settlements.Add(point,value=SettlementAt(point,localities));
                return value;
            };
            var stationCities=new HashSet<string>(stations.Select(settlementOf).Where(city=>city!=""),StringComparer.OrdinalIgnoreCase);
            var hotelCities=new HashSet<string>(hotels.Select(settlementOf).Where(city=>city!=""),StringComparer.OrdinalIgnoreCase);
            if(transfers) pickups=pickups.Where(point=>!mappedAirports.Contains(point) || airportSet.Contains(point))
                .OrderByDescending(point=>Hotel(point) ? stationCities.Contains(settlementOf(point)) :
                    !airportSet.Contains(point) && hotelCities.Contains(settlementOf(point)))
                .ThenByDescending(point=>Tag(point,"building")=="train_station").ToArray();
            var countries=new Dictionary<Spot,string>();
            Func<Spot,string> countryOf=point=>{
                string value;
                if(!countries.TryGetValue(point,out value)) countries.Add(point,value=Country(world,point,sourceCountry));
                return value;
            };
            var usedSettlements=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var phases=airports.Length>0 && hotels.Length>0 ? (extendedPickup ? new[]{1,2,0} : new[]{1,0}) : new[]{0};
            foreach(int phase in phases) foreach(var pickup in phase==0 ? pickups : airportPickups) {
                cancel.ThrowIfCancellationRequested();
                if(offers.Count>=offerLimit || phase!=0 && airportOffered) break;
                if(usedPickups.Any(used=>SameStop(used,pickup))) continue;
                bool airportOnly=phase!=0;
                int maximum=intercity || phase==2 || phase==0 && extendedPickup && !extendedOffered ? 10000 : 3000;
                if(MapLocation.Distance(pickup,car.X,car.Y)>maximum+170) continue;
                string country=countryOf(pickup),currency;
                if(!string.Equals(appCountry,country,StringComparison.OrdinalIgnoreCase) || !money.TryCurrencyFor(country,out currency)) continue;
                var candidates=!transfers ? destinations : Hotel(pickup) ? (airportOnly ? airports : terminals) : hotels;
                if(candidates.Length==0) continue;
                Tuple<RoutePlan,Spot> cachedPickup;
                if(!pickupRoutes.TryGetValue(pickup,out cachedPickup)) {
                    RoutePlan plan=null;
                    Spot door=null;
                    var choices=new[]{entranceFor(pickup)}.Where(candidate=>candidate!=null);
                    if(transportBuildings.Contains(pickup)) choices=choices.Concat(accessFor(pickup));
                    foreach(var candidate in choices.Concat(new Spot[]{null})) {
                        var target=candidate==null ? pickup : TaxiPoint.AtEntrance(pickup,candidate);
                        var route=routes.Pickup(target,pickupRadius,country);
                        if(route==null) continue;
                        if(plan!=null && plan.Meters<=route.Meters) continue;
                        plan=route;
                        door=candidate;
                        if(!airportSet.Contains(pickup)) break;
                    }
                    pickupRoutes.Add(pickup,cachedPickup=Tuple.Create(plan,door));
                }
                var toPickup=cachedPickup.Item1;
                var pickupDoor=cachedPickup.Item2;
                double pickupLength=toPickup==null ? double.PositiveInfinity : Length(toPickup,car.Lane,car.Offset);
                if(toPickup==null || pickupLength>maximum || phase==2 && pickupLength<=3000) continue;
                var from=toPickup.Roads.Last();
                double offset=toPickup.DestinationOffset;
                string pickupSettlement=intercity || transfers && !airportOnly ? settlementOf(pickup) : "";
                if(intercity && pickupSettlement=="") continue;
                var nearestMetro=metroOffered ? null : metroByPickup?[pickup];
                var options=(nearestMetro==null ? candidates : new[]{nearestMetro}.Concat(candidates.Where(point=>point!=nearestMetro))).Where(point=>{
                    double meters=MapLocation.Distance(point,pickup.X,pickup.Y);
                    if(intercity) {
                        string settlement=settlementOf(point);
                        if(settlement=="" || string.Equals(settlement,pickupSettlement,StringComparison.OrdinalIgnoreCase)) return false;
                    }
                    return meters>=400 && meters<=(intercity ? 200000 : transfers ? 60000 : 15000) &&
                        !usedVenues.Any(used=>SameStop(used,point) || transfers && SameRailTerminal(used,point)) &&
                        string.Equals(countryOf(point),country,StringComparison.OrdinalIgnoreCase);
                });
                Func<Spot,bool> sameCityStation=point=>transfers && !airportOnly && !airportSet.Contains(pickup) &&
                    !airportSet.Contains(point) && pickupSettlement!="" &&
                    string.Equals(pickupSettlement,settlementOf(point),StringComparison.OrdinalIgnoreCase);
                if(intercity) options=options.OrderBy(point=>usedSettlements.Contains(settlementOf(point))).ThenBy(point=>random.Next());
                else if(transfers && !airportOnly) options=options.OrderByDescending(sameCityStation);
                else if(!airportOnly && nearestMetro==null) options=options.OrderBy(point=>random.Next());
                int attempts=0,localAttempts=0;
                foreach(var destination in options) {
                    cancel.ThrowIfCancellationRequested();
                    bool toMetro=destination==nearestMetro;
                    if(!airportOnly) {
                        if(sameCityStation(destination)) { if(localAttempts++>=8) continue; }
                        else if(attempts++>=8) break;
                    }
                    var namedDoor=entranceFor(destination);
                    IEnumerable<Spot> doors=namedDoor==null ? Enumerable.Empty<Spot>() : new[]{namedDoor};
                    if(toMetro) doors=doors.Concat(MetroEntrances(world,destination,metros)).Distinct().Take(6);
                    else if(transportBuildings.Contains(destination)) doors=doors.Concat(accessFor(destination));
                    Spot destinationDoor=null,target=null;
                    RoutePlan route=null;
                    foreach(var door in doors.Concat(new Spot[]{null})) {
                        var stop=door==null ? destination : TaxiPoint.AtEntrance(destination,door);
                        if(usedStops.Any(used=>SameStop(used,stop))) continue;
                        route=routes.Delivery(toPickup,stop,intercity ? 200000 : transfers ? 60000 : 15000,country);
                        if(route==null) continue;
                        destinationDoor=door;
                        target=stop;
                        break;
                    }
                    if(route==null) continue;
                    double length=Length(route,from,offset);
                    int min=intercity ? 50000 : toMetro ? 1000 : 2000;
                    int max=intercity ? 200000 : transfers ? 60000 : 15000;
                    if(length<min || length>max) continue;
                    int trip=(int)Math.Round(length);
                    var tariff=intercity ? TaxiTariff.Intercity : transfers ? TaxiTariff.Transfer : toMetro ? TaxiTariff.Metro :
                        premium.Length==0 || random.Next(premium.Length+1)==0 ? TaxiTariff.Economy : premium[random.Next(premium.Length)];
                    metroOffered|=toMetro;
                    int pickupMeters=(int)Math.Round(pickupLength);
                    var bonus=intercity ? BigInteger.Zero : PickupBonus(money,pickupMeters,currency,country);
                    offers.Add(new TaxiOrder {
                        Pickup=TaxiPoint.From(world,pickup,pickupDoor,transportBuildings.Contains(pickup) && accessFor(pickup).Contains(pickupDoor)),
                        Dropoff=TaxiPoint.From(world,destination,destinationDoor,transportBuildings.Contains(destination) && accessFor(destination).Contains(destinationDoor)),
                        Country=appCountry.ToUpperInvariant(),Currency=currency,PickupMeters=pickupMeters,
                        PickupBonusMinor=bonus.IsZero ? null : bonus.ToString(CultureInfo.InvariantCulture),
                        Tariff=tariff,TripMeters=trip,QuotedExperience=QuoteExperience(tariff,trip),
                        Fare=(Quote(money,trip,currency,tariff,country)+bonus).ToString(CultureInfo.InvariantCulture)});
                    airportOffered|=airportSet.Contains(pickup) || airportSet.Contains(destination);
                    extendedOffered|=pickupLength>3000;
                    if(intercity) {
                        string city=settlementOf(destination);
                        usedSettlements.Add(city);
                        var drop=offers.Last().Dropoff;
                        drop.Settlement=city;
                    }
                    usedVenues.Add(destination);
                    usedStops.Add(target);
                    usedPickups.Add(pickup);
                    break;
                }
                if(offers.Count>=offerLimit) break;
            }
            return offers.ToArray();
        }
        static Spot NearestMetro(Spot pickup,Spot[] stations) {
            var nearest=stations.MinBy(station=>MapLocation.Distance(station,pickup.X,pickup.Y));
            if(nearest==null) return null;
            double meters=MapLocation.Distance(nearest,pickup.X,pickup.Y);
            return meters>=1000 && meters<=15000 ? nearest : null;
        }
        static IEnumerable<Spot> MetroEntrances(World world,Spot station,Spot[] stations) {
            return world.PlacesFor(new[]{"metro"},station.X,station.Y,320)
                .Where(door=>Tag(door,"railway")=="subway_entrance" && Tag(door,"access")!="no" && Tag(door,"access")!="private" &&
                    Tag(door,"entrance")!="exit" && MapLocation.Distance(door,station.X,station.Y)<=320 &&
                    stations.MinBy(candidate=>MapLocation.Distance(candidate,door.X,door.Y))==station)
                .OrderBy(door=>MapLocation.Distance(door,station.X,station.Y));
        }
        internal static Spot Interaction(World world,Drive car,TaxiOrder order) => order?.Interaction(world,car);
        internal static bool Complete(World world,Drive car,DriverProfile driver,GameCurrencies money,Action save,DateTimeOffset? time=null) =>
            Complete(world,car,driver,money,save,out _,time);
        internal static bool Complete(World world,Drive car,DriverProfile driver,GameCurrencies money,Action save,out OrderReceipt receipt,DateTimeOffset? time=null) {
            receipt=default;
            var order=driver.TaxiOrder;
            if(order==null || !order.CanInteract(world,car)) return false;
            var account=PhoneData.Account(driver,order.Country);
            if(account==null || !account.Registered) return false;
            if(!order.OnBoard) {
                if(order.Tariff==TaxiTariff.Child && !car.Accessories.Contains(ItemKind.ChildSeat)) return false;
                order.OnBoard=true;
                try { order.ConfirmPickup(driver,save); }
                catch { order.OnBoard=false; throw; }
            } else {
                receipt=order.Settle(driver,money,account,car.Appearance,(previous,reputation)=>{
                    var after=TaxiRank.Current(reputation);
                    if(after==TaxiRank.Current(previous)) return null;
                    return PhoneData.Send(driver,order.Country,"Новый ранг: "+after.Name,
                        "Поздравляем, "+driver.FullName+"! Вы заработали "+reputation+
                        " репутации в нашей службе. Теперь вам доступны заказы «"+after.Label+
                        "»."+(after.Tariff==TaxiTariff.Child ? " Для этих поездок требуется детское кресло. Его можно купить в любом магазине." : "")+
                        " Ваша диспетчерская желает вам удачных поездок.",time??DateTimeOffset.Now,
                        englishSubject:"New rank: "+InterfaceText.English(after.Name),
                        englishBody:$"Congratulations, {driver.FullName}! Your reputation is now {reputation}. You can now accept {InterfaceText.English(after.Label)} rides."+
                            (after.Tariff==TaxiTariff.Child ? " These rides require a child seat. You can buy one at any shop." : "")+" Drive safely!\r\nDispatch");
                },save);
            }
            return true;
        }
    }
}
