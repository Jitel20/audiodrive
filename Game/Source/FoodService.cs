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
            if(GameLanguage.Code==GameLanguage.Polish) {
                string status=$"Poziom {Array.IndexOf(ranks,Current(reputation))+1}. Reputacja: {reputation}";
                return next==null ? status+". Wszystkie kategorie dostępne." :
                    status+$" z {next.Threshold}. Następna kategoria: {InterfaceText.Polish(next.Label)}.";
            }
            if(GameLanguage.Code==GameLanguage.English) {
                string progress=$"Level {Array.IndexOf(ranks,Current(reputation))+1}. Reputation: {reputation}";
                return next==null ? progress+". All categories unlocked." :
                    progress+$" of {next.Threshold}. Next category: {InterfaceText.English(next.Label)}.";
            }
            return "Уровень "+(Array.IndexOf(ranks,Current(reputation))+1)+". Репутация: "+reputation+
                (next==null ? ". Открыты все категории." : " из "+next.Threshold+". Следующая категория: "+next.Label+".");
        }
    }

    sealed class FoodOrder : PickupWork {
        public string BrandAppKey {get;set;}
        public string GovernmentTask {get;set;}
        public bool GovernmentPassenger {get;set;}
        internal bool IsGovernment { get { return !string.IsNullOrEmpty(GovernmentTask); } }
        internal string AppName { get { if(IsGovernment) return Government.Name(Country); var brand=GroceryBrand.Find(BrandAppKey); return brand==null ? PhoneData.AppName(Country,true) : brand.Name; } }
        public FoodCategory Category {get;set;}
        public double? PickupTravelSeconds {get;set;}
        public double? DeliveryTravelSeconds {get;set;}
        public int DeliveryMeters {get;set;}
        internal override decimal ExperienceBasis => BaseExperience;
        internal bool Collected { get { return PickupExperience.HasValue; } }
        internal override TaxiPoint Current { get { return Collected ? Dropoff : Pickup; } }
        internal string Action { get { return InterfaceText.Translate(GovernmentPassenger ? (Collected ? "Высадить пассажира" : "Забрать пассажира") : Collected ? "Передать заказ" : "Забрать заказ"); } }
        internal override (int Points,int Remainder) ReputationQuote(DriverProfile driver,double appearance,TaxiAccount account) =>
            IsGovernment ? (Drive.AppearanceReputation(Government.Reputation(DeliveryMeters),appearance,RewardPenalty),account?.ReputationRemainder??0)
                : Skills.ReputationQuote(driver,Rank.Reputation,appearance,true,account,RewardPenalty);
        internal FoodRank Rank { get { return FoodRank.For(Category); } }
        internal FoodOrder Refresh(RoutePlan.OrderRouting routes,Drive car,GameCurrencies money,FuelPrices fuel) {
            int limit=IsGovernment || PickupMeters>5000 ? 10000 : 5000;
            int max=IsGovernment ? 50000 : BrandAppKey==null ? 12000 : 20000;
            if(!routes.Recheck(Pickup,Dropoff,Country,limit,400,max,out var route,out var delivery)) return null;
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
            if(GameLanguage.Code==GameLanguage.Polish) {
                string kind=IsGovernment ? InterfaceText.Translate(GovernmentTask)+". " :
                    BrandAppKey==null ? InterfaceText.Translate(Rank.Label)+". " : "";
                string source=IsGovernment ? (GovernmentPassenger ? "Odbierz pasażera" : "Odbierz ładunek") : "Odbiór";
                int xp=Collected ? PickupReward : Skills.ExperienceQuote(driver,needs,BaseExperience,RewardPenalty);
                return $"{kind}{source}: {Pickup.Label}. Cel: {Dropoff.Label}. "+
                    $"Do odbioru: {PickupMeters/1000.0:0.#} km. Dostawa: {DeliveryMeters/1000.0:0.#} km. "+
                    $"{(IsGovernment ? "Zwrot za paliwo" : "Zapłata")}: {money.DescribeAmount(Currency,Payment)}. Doświadczenie: {xp}. "+
                    $"{(IsGovernment ? "Reputacja państwowa" : "Reputacja")}: {ReputationQuote(driver,appearance,account).Points}.";
            }
            if(GameLanguage.Code==GameLanguage.English) {
                string category=IsGovernment ? InterfaceText.Translate(GovernmentTask)+". " :
                    BrandAppKey==null ? InterfaceText.Translate(Rank.Label)+". " : "";
                string pickup=IsGovernment ? (GovernmentPassenger ? "Pick up passenger" : "Pick up cargo") : "Pickup";
                string payment=IsGovernment ? "Fuel reimbursement" : "Pay";
                string reputation=IsGovernment ? "Government reputation" : "Reputation";
                int experience=Collected ? PickupReward : Skills.ExperienceQuote(driver,needs,BaseExperience,RewardPenalty);
                return $"{category}{pickup}: {Pickup.Label}. Destination: {Dropoff.Label}. "+
                    $"Pickup distance: {PickupMeters/1000.0:0.#} km. Journey: {DeliveryMeters/1000.0:0.#} km. "+
                    $"{payment}: {money.DescribeAmount(Currency,Payment)}. XP: {experience}. "+
                    $"{reputation}: {ReputationQuote(driver,appearance,account).Points}.";
            }
            if(IsGovernment) return GovernmentTask+". "+(GovernmentPassenger ? "Забрать пассажира: " : "Забрать груз: ")+Pickup.Label+". Доставить: "+Dropoff.Label+". До точки "+(PickupMeters/1000.0).ToString("0.#")+" км. Маршрут "+(DeliveryMeters/1000.0).ToString("0.#")+" км. Компенсация топлива: "+money.DescribeAmount(Currency,Payment)+". Опыт: "+(Collected ? PickupReward : Skills.ExperienceQuote(driver,needs,BaseExperience,RewardPenalty))+". Государственная репутация: "+ReputationQuote(driver,appearance,null).Points+".";
            return (BrandAppKey==null ? Rank.Label+". " : "")+"Забрать: "+Pickup.Label+". Доставить: "+Dropoff.Label+
                ". До заведения "+(PickupMeters/1000.0).ToString("0.#")+" км. Доставка "+
                (DeliveryMeters/1000.0).ToString("0.#")+" км. Оплата "+money.DescribeAmount(Currency,Payment)+
                ". Опыт: "+(Collected ? PickupReward : Skills.ExperienceQuote(driver,needs,BaseExperience,RewardPenalty))+". Репутация: "+ReputationQuote(driver,appearance,account).Points+".";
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
            var candidates=brand==null ? world.PlacesFor(new[]{"food:"+category},car.X,car.Y,pickupLimit,cancel) : brand.Candidates(world,car.X,car.Y,pickupLimit,cancel);
            var venues=candidates.Distinct()
                .Where(point=>MapLocation.Distance(point,car.X,car.Y)<=pickupLimit &&
                    (brand==null ? Category(point)==category : brand.Matches(point)) && IsOpen(point,now) && local(point))
                .OrderBy(point=>random.Next()).Take(96).ToArray();
            if(venues.Length==0) return new FoodOrder[0];
            using var routes=new RoutePlan.OrderRouting(world,car,cancel,avoidTolls,avoidFerries);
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
                var toVenue=routes.Pickup(pickup,pickupLimit,country);
                if(toVenue==null && door!=null) {
                    door=null;
                    toVenue=routes.Pickup(venue,pickupLimit,country);
                }
                if(toVenue==null || brand!=null && toVenue.Meters>pickupLimit) continue;
                if(!OpenThroughPickup(venue,now,toVenue.EstimatedSeconds)) continue;
                if(toVenue.Meters>standardPickup && offers.Any(order=>order.PickupMeters>standardPickup)) continue;
                foreach(var destination in Addresses(world,venue,local,random,cancel,brand==null ? 6500 : deliveryLimit)) {
                    if(destinations.Any(point=>TaxiService.SameStop(point,destination))) continue;
                    var route=routes.Delivery(toVenue,destination,deliveryLimit,country);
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
        internal static Spot Interaction(World world,Drive car,FoodOrder order) => order?.Interaction(world,car);
        internal static bool Advance(World world,Drive car,DriverProfile driver,GameCurrencies money,DateTimeOffset now,Action save,out bool newMail) {
            bool ok=AdvanceWithReceipt(world,car,driver,money,now,save,out var receipt);
            newMail=receipt.NewMail;
            return ok;
        }
        internal static bool AdvanceWithReceipt(World world,Drive car,DriverProfile driver,GameCurrencies money,DateTimeOffset now,Action save,out OrderReceipt receipt) {
            receipt=default;
            var order=driver.FoodOrder;
            if(order==null || !order.CanInteract(world,car)) return false;
            var brand=GroceryBrand.Find(order.BrandAppKey);
            var account=order.IsGovernment ? Government.Account(driver,order.Country) : order.BrandAppKey==null ? PhoneData.Account(driver,order.Country,true) : brand==null ? null : brand.Account(driver);
            if(account==null || !account.Registered || CountryAccess.Effective(driver,order.Country).Status<(order.IsGovernment ? CountryStatus.Guest : CountryStatus.Work)) return false;
            if(!order.Collected) {
                // A confirmed order is already reserved for the courier, regardless of later closing hours.
                order.ConfirmPickup(driver,save);
                return true;
            }
            int oldLevel=order.IsGovernment ? Government.Level(driver,order.Country) : 0;
            receipt=order.Settle(driver,money,account,car.Appearance,(previous,reputation)=>{
                if(order.IsGovernment) {
                    if(Government.Level(driver,order.Country)==oldLevel) return null;
                    return PhoneData.Send(driver,order.Country,"Новый государственный ранг",
                        Government.Progress(driver,order.Country,GameLanguage.Russian),now,sender:Government.Name(order.Country),
                        englishSubject:"New government rank",englishBody:Government.Progress(driver,order.Country,GameLanguage.English),
                        polishSubject:"Nowa ranga państwowa",polishBody:Government.Progress(driver,order.Country,GameLanguage.Polish));
                }
                if(brand!=null) {
                    if(GroceryBrand.Level(previous)==GroceryBrand.Level(reputation)) return null;
                    return PhoneData.Send(driver,order.Country,"Новый уровень курьера",
                        driver.FullName+", вы достигли нового уровня в нашей сети. "+GroceryBrand.Progress(reputation,GameLanguage.Russian),now,true,brand.Name,
                        englishSubject:"New courier rank",englishBody:$"{driver.FullName}, you have reached a new rank with our chain. "+GroceryBrand.Progress(reputation,GameLanguage.English),
                        polishSubject:"Nowy poziom kuriera",polishBody:$"{driver.FullName}, masz nowy poziom w naszej sieci. "+GroceryBrand.Progress(reputation,GameLanguage.Polish));
                }
                var rank=FoodRank.Current(reputation);
                if(FoodRank.Current(previous)==rank) return null;
                return PhoneData.Send(driver,order.Country,"Новая категория доставки",
                    driver.FullName+", теперь вы можете принимать заказы из категории «"+rank.Label+"». Ваша репутация: "+reputation+".",now,true,
                    englishSubject:"New delivery category",englishBody:$"{driver.FullName}, you can now accept orders in the {InterfaceText.English(rank.Label)} category. Your reputation: {reputation}.",
                    polishSubject:"Nowa kategoria dostaw",polishBody:$"{driver.FullName}, możesz teraz przyjmować zamówienia z kategorii „{InterfaceText.Polish(rank.Label)}”. Twoja reputacja: {reputation}.");
            },save);
            return true;
        }
    }
}
