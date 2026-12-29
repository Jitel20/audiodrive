using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace AudioDrive {
    enum FoodCategory { Grocery, FastFood, Cafe, Specialty, Restaurant }

    sealed class FoodRank {
        internal readonly string Label;
        internal readonly int Threshold, Reputation, Rate, BaseExperience;
        FoodRank(string label,int threshold,int reputation,int rate,int experience) {
            Label=label; Threshold=threshold; Reputation=reputation; Rate=rate; BaseExperience=experience;
        }
        static readonly FoodRank[] ranks={
            new FoodRank("Продуктовые магазины",0,5,100,4),
            new FoodRank("Фастфуд",25,7,110,5),
            new FoodRank("Кафе и кофейни",70,9,120,6),
            new FoodRank("Специализированные магазины",140,12,140,7),
            new FoodRank("Рестораны",240,15,160,8)
        };
        internal static FoodRank For(FoodCategory category) { return ranks[(int)category]; }
        internal static FoodRank Current(long reputation) { return ranks.Last(rank=>rank.Threshold<=Math.Max(0,reputation)); }
        internal bool Available(long reputation,bool administrator) { return administrator || reputation>=Threshold; }
        internal static string Progress(long reputation) {
            var next=ranks.FirstOrDefault(rank=>rank.Threshold>reputation);
            return "Уровень "+(Array.IndexOf(ranks,Current(reputation))+1)+". Репутация: "+reputation+
                (next==null ? ". Открыты все категории." : " из "+next.Threshold+". Следующая категория: "+next.Label+".");
        }
    }

    sealed class FoodOrder : RewardedWork {
        public TaxiPoint Pickup {get;set;}
        public TaxiPoint Dropoff {get;set;}
        public string Country {get;set;}
        public string BrandAppKey {get;set;}
        public string GovernmentTask {get;set;}
        public bool GovernmentPassenger {get;set;}
        internal bool IsGovernment { get { return !string.IsNullOrEmpty(GovernmentTask); } }
        internal string AppName { get { if(IsGovernment) return Government.Name(Country); var brand=GroceryBrand.Find(BrandAppKey); return brand==null ? PhoneData.AppName(Country,true) : brand.Name; } }
        public string Currency {get;set;}
        public FoodCategory Category {get;set;}
        public int PickupMeters {get;set;}
        public double? PickupTravelSeconds {get;set;}
        public double? DeliveryTravelSeconds {get;set;}
        public int DeliveryMeters {get;set;}
        public string Fare {get;set;}
        public int? PickupExperience {get;set;}
        public decimal? PickupExperienceRemainder {get;set;}
        public int? ReducedExperience {get;set;}
        public decimal? ReducedRemainder {get;set;}
        internal int PickupReward { get {
            int full=PickupExperience.GetValueOrDefault();
            return Reduced ? ReducedExperience??Math.Max(0,full-(int)Math.Floor(BaseExperience/2m)) : full;
        } }
        internal decimal? EarnedRemainder { get { return Reduced ? ReducedRemainder??PickupExperienceRemainder : PickupExperienceRemainder; } }
        internal bool Collected { get { return PickupExperience.HasValue; } }
        internal TaxiPoint Current { get { return Collected ? Dropoff : Pickup; } }
        internal string Action { get { return GovernmentPassenger ? (Collected ? "Высадить пассажира" : "Забрать пассажира") : Collected ? "Передать заказ" : "Забрать заказ"; } }
        internal BigInteger Payment { get { return Realism.Payment(BigInteger.Parse(Fare,CultureInfo.InvariantCulture),UsedRelaxedDriving); } }
        internal FoodRank Rank { get { return FoodRank.For(Category); } }
        internal FoodOrder Refresh(World world,Drive car,GameCurrencies money,FuelPrices fuel,CancellationToken cancel,bool avoidTolls,bool avoidFerries) {
            if(!OrderPool.PointsAvailable(world,Pickup,Dropoff)) return null;
            int limit=IsGovernment || PickupMeters>5000 ? 10000 : 5000;
            var route=OrderPool.Route(world,car,Pickup,Country,limit,cancel,avoidTolls,avoidFerries);
            if(route==null) return null;
            int max=IsGovernment ? 50000 : BrandAppKey==null ? 12000 : 20000;
            var delivery=OrderPool.DeliveryRoute(world,car,route,Dropoff,Country,max,cancel,avoidTolls,avoidFerries);
            if(delivery==null || delivery.Meters<400 || delivery.Meters>max) return null;
            var result=(FoodOrder)MemberwiseClone();
            result.PickupMeters=(int)Math.Round(route.Meters);
            result.PickupTravelSeconds=route.EstimatedSeconds;
            result.DeliveryMeters=(int)Math.Round(delivery.Meters);
            result.DeliveryTravelSeconds=delivery.EstimatedSeconds;
            result.Fare=(IsGovernment ? Government.Compensation(money,fuel,car.Vehicle,Country,result.DeliveryMeters) :
                FoodService.DeliveryPayment(money,Category,result.PickupMeters,result.DeliveryMeters,Currency,BrandAppKey!=null,Country)).ToString(CultureInfo.InvariantCulture);
            return result;
        }
        internal int BaseExperience { get { return IsGovernment ? Government.Experience(DeliveryMeters) : Rank.BaseExperience+Math.Min(5,DeliveryMeters/2000); } }
        internal string Describe(GameCurrencies money,DriverNeeds needs,double appearance=100,DriverProfile driver=null) {
            var brand=BrandAppKey==null ? null : GroceryBrand.Find(BrandAppKey);
            var account=driver==null ? null : brand==null ? PhoneData.Account(driver,Country,true) : brand.Account(driver);
            if(IsGovernment) return GovernmentTask+". "+(GovernmentPassenger ? "Забрать пассажира: " : "Забрать груз: ")+Pickup.Label+". Доставить: "+Dropoff.Label+". До точки "+(PickupMeters/1000.0).ToString("0.#")+" км. Маршрут "+(DeliveryMeters/1000.0).ToString("0.#")+" км. Компенсация топлива: "+money.DescribeAmount(Currency,Payment)+". Опыт: "+(Collected ? PickupReward : Skills.ExperienceQuote(driver,needs,BaseExperience,RewardPenalty))+". Государственная репутация: "+Drive.AppearanceReputation(Government.Reputation(DeliveryMeters),appearance,RewardPenalty)+".";
            return (BrandAppKey==null ? Rank.Label+". " : "")+"Забрать: "+Pickup.Label+". Доставить: "+Dropoff.Label+
                ". До заведения "+(PickupMeters/1000.0).ToString("0.#")+" км. Доставка "+
                (DeliveryMeters/1000.0).ToString("0.#")+" км. Оплата "+money.DescribeAmount(Currency,Payment)+
                ". Опыт: "+(Collected ? PickupReward : Skills.ExperienceQuote(driver,needs,BaseExperience,RewardPenalty))+". Репутация: "+Skills.Reputation(driver,Rank.Reputation,appearance,true,account,penalty:RewardPenalty)+".";
        }
    }

    static class FoodService {
        static readonly HashSet<string> specialty=new HashSet<string> {
            "bakery","pastry","greengrocer","butcher","seafood","dairy","cheese","deli","chocolate",
            "coffee","tea","pasta","frozen_food","nuts","spices"
        };
        static string Tag(Spot point,string key) { return MapLocation.Tag(point.Tags,key); }
        internal static FoodCategory? Category(Spot point) {
            string access=Tag(point,"access"),shop=Tag(point,"shop");
            if(RoadAccess.Restricted(access) || access=="employees" || access=="members" ||
                Tag(point,"disused")=="yes" || Tag(point,"abandoned")=="yes" || shop=="farm") return null;
            if(shop=="supermarket" || shop=="convenience" || shop=="food") return FoodCategory.Grocery;
            if(specialty.Contains(shop)) return FoodCategory.Specialty;
            if(Tag(point,"food")=="no" || Tag(point,"takeaway")=="no") return null;
            switch(Tag(point,"amenity")) {
                case "fast_food": return FoodCategory.FastFood;
                case "cafe": return FoodCategory.Cafe;
                case "restaurant":
                    if(Tag(point,"cuisine").Split(';').Any(value=>value.Trim()=="fine_dining")) return null;
                    string award=Tag(point,"award:michelin");
                    return award=="1" || award=="2" || award=="3" ? (FoodCategory?)null : FoodCategory.Restaurant;
                default: return null;
            }
        }
        internal static bool IsOpen(Spot point,DateTimeOffset now) {
            if(point==null) return false;
            if(OpeningHours.Evaluate(OpeningHours.Schedule(point),now)!=OpeningState.Open) return false;
            string kitchen=Tag(point,"opening_hours:kitchen");
            return kitchen=="" || OpeningHours.Evaluate(kitchen,now)==OpeningState.Open;
        }
        internal static bool OpenThroughPickup(Spot point,DateTimeOffset now,double travelSeconds) {
            if(point==null || double.IsNaN(travelSeconds) || double.IsInfinity(travelSeconds) || travelSeconds<0) return false;
            var until=now.AddSeconds(travelSeconds+15*60);
            for(var time=now;time<until;time=time.AddMinutes(1)) if(!IsOpen(point,time)) return false;
            return IsOpen(point,until);
        }
        internal static bool CanOffer(World world,FoodOrder order,DateTimeOffset now) {
            if(order==null || !OrderPool.PointsAvailable(world,order.Pickup,order.Dropoff)) return false;
            return OpenThroughPickup(order.Pickup.Resolve(world),now,order.PickupTravelSeconds??Math.Max(0,order.PickupMeters)*0.12);
        }
        internal static BigInteger Quote(GameCurrencies money,FoodCategory category,int pickup,int delivery,string currency,string country="US") {
            var cents=Math.Max(400,300+(delivery*80+500)/1000)*FoodRank.For(category).Rate;
            return money.Price(country,currency,EconomyCategory.Delivery,(cents+50)/100)+TaxiService.PickupBonus(money,pickup,currency,country,EconomyCategory.Delivery);
        }
        internal static FoodOrder[] Generate(World world,Drive car,DriverProfile driver,GameCurrencies money,
            Func<string,string> sourceCountry,Random random,string country,FoodCategory category,DateTimeOffset now,
            bool administrator,CancellationToken cancel,GroceryBrand brand=null,bool avoidTolls=false,bool avoidFerries=false) {
            cancel.ThrowIfCancellationRequested();
            var account=brand==null ? PhoneData.Account(driver,country,true) : brand.Account(driver);
            string current=CountryAccess.At(world,car.X,car.Y),currency;
            if(world.Location==null || car.RidingFerry!=null || driver.TaxiOrder!=null || driver.FoodOrder!=null || account==null || !account.Registered ||
                !FoodRank.For(category).Available(account.Reputation,administrator) ||
                CountryAccess.Effective(driver,country).Status<CountryStatus.Work ||
                current!=null && !string.Equals(current,country,StringComparison.OrdinalIgnoreCase) ||
                !money.TryCurrencyFor(country,out currency)) return new FoodOrder[0];
            const int standardPickup=5000;
            int pickupLimit=brand!=null && random.Next(100)<15 ? 10000 : standardPickup;
            int deliveryLimit=brand==null ? 12000 : 20000;
            Func<Spot,bool> local=point=>string.Equals(TaxiService.Country(world,point,sourceCountry),country,StringComparison.OrdinalIgnoreCase);
            var candidates=brand==null ? world.PlacesFor(new[]{"food:"+category},car.X,car.Y,pickupLimit) : brand.Candidates(world,car.X,car.Y,pickupLimit);
            var venues=candidates.Distinct()
                .Where(point=>MapLocation.Distance(point,car.X,car.Y)<=pickupLimit &&
                    (brand==null ? Category(point)==category : brand.Matches(point)) && IsOpen(point,now) && local(point))
                .OrderBy(point=>random.Next()).Take(96).ToArray();
            if(venues.Length==0) return new FoodOrder[0];
            Func<Spot,IEnumerable<Spot>> approaches=point=>world.RoadsNear(point.X,point.Y,RoutePlan.MaxApproachDistance);
            int offerLimit=random.Next(1,6);
            var offers=new List<FoodOrder>(offerLimit);
            var origins=new List<Spot>();
            var destinations=new List<Spot>();
            foreach(var venue in venues) {
                cancel.ThrowIfCancellationRequested();
                if(origins.Any(point=>TaxiService.SameStop(point,venue) || brand!=null &&
                    point.Level==venue.Level && (point.Address=="" || venue.Address=="" || point.Address==venue.Address) &&
                    MapLocation.Distance(point,venue.X,venue.Y)<=35)) continue;
                var door=TaxiService.Entrance(venue,world.EntrancesNear(venue.X,venue.Y,120).ToArray());
                var pickup=door==null ? venue : TaxiPoint.AtEntrance(venue,door);
                var toVenue=RoutePlan.Build(world,car.Lane,car.Offset,pickup,car.Turns,car.PhysicalLane,
                    approaches(pickup),RouteMode.Shortest,maxSpeed:car.Vehicle.MaxSpeedKph,maxCost:pickupLimit,cancel:cancel,avoidTolls:avoidTolls,avoidFerries:avoidFerries,country:country);
                if(toVenue==null && door!=null) {
                    door=null;
                    toVenue=RoutePlan.Build(world,car.Lane,car.Offset,venue,car.Turns,car.PhysicalLane,
                        approaches(venue),RouteMode.Shortest,maxSpeed:car.Vehicle.MaxSpeedKph,maxCost:pickupLimit,cancel:cancel,avoidTolls:avoidTolls,avoidFerries:avoidFerries,country:country);
                }
                if(toVenue==null || brand!=null && toVenue.Meters>pickupLimit) continue;
                if(!OpenThroughPickup(venue,now,toVenue.EstimatedSeconds)) continue;
                if(toVenue.Meters>standardPickup && offers.Any(order=>order.PickupMeters>standardPickup)) continue;
                var from=toVenue.Roads.Last();
                double offset=toVenue.DestinationOffset;
                foreach(var destination in Addresses(world,venue,local,random,cancel,brand==null ? 6500 : deliveryLimit)) {
                    if(destinations.Any(point=>TaxiService.SameStop(point,destination))) continue;
                    var route=RoutePlan.Build(world,from,offset,destination,toVenue.ArrivalTurns,approachNodes:approaches(destination),
                        mode:RouteMode.Shortest,maxSpeed:car.Vehicle.MaxSpeedKph,maxCost:deliveryLimit,cancel:cancel,avoidTolls:avoidTolls,avoidFerries:avoidFerries,country:country);
                    if(route==null || route.Meters<400 || brand!=null && route.Meters>deliveryLimit) continue;
                    int pickupMeters=(int)Math.Round(toVenue.Meters),deliveryMeters=(int)Math.Round(route.Meters);
                    offers.Add(new FoodOrder {Pickup=TaxiPoint.From(world,venue,door),Dropoff=TaxiPoint.From(world,destination),
                        Country=country,BrandAppKey=brand==null ? null : brand.Key,Currency=currency,Category=category,PickupMeters=pickupMeters,PickupTravelSeconds=toVenue.EstimatedSeconds,DeliveryTravelSeconds=route.EstimatedSeconds,DeliveryMeters=deliveryMeters,
                        Fare=DeliveryPayment(money,category,pickupMeters,deliveryMeters,currency,brand!=null,country).ToString(CultureInfo.InvariantCulture)});
                    origins.Add(venue);
                    destinations.Add(destination);
                    break;
                }
                if(offers.Count>=offerLimit) break;
            }
            return offers.ToArray();
        }
        internal static BigInteger DeliveryPayment(GameCurrencies money,FoodCategory category,int pickup,int delivery,string currency,bool branded,string country="US") {
            var payment=Quote(money,category,pickup,delivery,currency,country);
            return branded ? (payment*73+50)/100 : payment;
        }
        static IEnumerable<Spot> Addresses(World world,Spot venue,Func<Spot,bool> local,Random random,CancellationToken cancel,int radius) {
            const int limit=14;
            var sample=new List<Spot>(limit);
            int seen=0;
            var source=world.DiskAddresses==null ? world.Around(venue.X,venue.Y,radius,false) :
                world.DiskAddresses.RandomAddresses(random,venue.X,venue.Y,radius);
            foreach(var point in source) {
                cancel.ThrowIfCancellationRequested();
                double distance=MapLocation.Distance(point,venue.X,venue.Y);
                if(distance<400 || distance>radius || point.Address=="" || point.Level!=0 ||
                    Tag(point,"amenity")!="" || Tag(point,"shop")!="" || Tag(point,"tourism")!="" || !local(point)) continue;
                int slot=random.Next(++seen);
                if(sample.Count<limit) sample.Add(point);
                else if(slot<limit) sample[slot]=point;
                if(world.DiskAddresses!=null && seen>=limit*4) break;
            }
            return sample.Distinct().OrderBy(point=>random.Next());
        }
        internal static Spot Interaction(World world,Drive car,FoodOrder order) {
            var point=order==null ? null : order.Current.Resolve(world);
            return point!=null && RoadLinks.Level(car.Lane)==point.Level &&
                MapLocation.Distance(point,car.X,car.Y)<=PointInteraction.Radius ? point : null;
        }
        internal static bool Advance(World world,Drive car,DriverProfile driver,GameCurrencies money,DateTimeOffset now,Action save,out bool newMail) {
            newMail=false;
            var order=driver.FoodOrder;
            if(order==null || car.Speed>0.1 || car.SeatBeltFastened || Interaction(world,car,order)==null) return false;
            var brand=GroceryBrand.Find(order.BrandAppKey);
            var account=order.IsGovernment ? Government.Account(driver,order.Country) : order.BrandAppKey==null ? PhoneData.Account(driver,order.Country,true) : brand==null ? null : brand.Account(driver);
            if(account==null || !account.Registered || CountryAccess.Effective(driver,order.Country).Status<(order.IsGovernment ? CountryStatus.Guest : CountryStatus.Work)) return false;
            if(!order.Collected) {
                // A confirmed order is already reserved for the courier, regardless of later closing hours.
                decimal remainder;
                var previousPickupRemainder=order.PickupExperienceRemainder;
                order.ReducedExperience=Skills.ExperienceQuote(driver,driver.CurrentNeeds,order.BaseExperience,out remainder,50);
                order.ReducedRemainder=remainder;
                order.PickupExperience=Skills.ExperienceQuote(driver,driver.CurrentNeeds,order.BaseExperience,out remainder,0);
                order.PickupExperienceRemainder=remainder;
                try { save(); } catch { order.PickupExperience=null; order.PickupExperienceRemainder=previousPickupRemainder; throw; }
                return true;
            }
            long previousExperience=driver.Experience,previousReputation=account.Reputation;
            decimal previousExperienceRemainder=driver.SkillExperienceRemainder;
            long experience=checked(previousExperience+order.PickupReward);
            int previousRemainder=account.ReputationRemainder;
            int reward=order.IsGovernment ? Drive.AppearanceReputation(Government.Reputation(order.DeliveryMeters),car.Appearance,order.RewardPenalty) : Skills.Reputation(driver,order.Rank.Reputation,car.Appearance,true,account,penalty:order.RewardPenalty);
            int previousGovLevel=order.IsGovernment ? Government.Level(driver,order.Country) : 0;
            long reputation=checked(previousReputation+reward);
            var rank=FoodRank.Current(reputation);
            money.Credit(driver,order.Currency,order.Payment);
            driver.Experience=experience;
            if(order.EarnedRemainder.HasValue) driver.SkillExperienceRemainder=order.EarnedRemainder.Value;
            account.Reputation=reputation;
            if(!order.IsGovernment) Skills.Reputation(driver,order.Rank.Reputation,car.Appearance,true,account,true,order.RewardPenalty);
            driver.FoodOrder=null;
            var letter=order.IsGovernment ? (Government.Level(driver,order.Country)==previousGovLevel ? null : PhoneData.Send(driver,order.Country,"Новый государственный ранг",Government.Progress(driver,order.Country),now,sender:Government.Name(order.Country))) : (brand==null ? FoodRank.Current(previousReputation)==rank : GroceryBrand.Level(previousReputation)==GroceryBrand.Level(reputation)) ? null : PhoneData.Send(driver,order.Country,
                brand==null ? "Новая категория доставки" : "Новый уровень курьера",brand==null ?
                driver.FullName+", теперь вы можете принимать заказы из категории «"+rank.Label+"». Ваша репутация: "+reputation+"." :
                driver.FullName+", вы достигли нового уровня в нашей сети. "+GroceryBrand.Progress(reputation),now,true,brand==null ? null : brand.Name);
            try { save(); }
            catch {
                driver.FoodOrder=order;
                driver.Experience=previousExperience;
                driver.SkillExperienceRemainder=previousExperienceRemainder;
                account.Reputation=previousReputation;
                account.ReputationRemainder=previousRemainder;
                if(letter!=null) driver.Mailbox.Remove(letter);
                money.Debit(driver,order.Currency,order.Payment);
                throw;
            }
            newMail=letter!=null;
            return true;
        }
    }
}
