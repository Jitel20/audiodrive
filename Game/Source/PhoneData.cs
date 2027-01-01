using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AudioDrive {
    sealed class TaxiAccount {
        public TaxiPoint RegistrationPoint {get;set;}
        public bool Registered {get;set;}
        public long Reputation {get;set;}
        public int ReputationRemainder {get;set;}
        public Dictionary<string,OrderPool> OfferPools {get;set;}
    }
    // Remember use during travel, not while browsing offers or changing settings.
    abstract class RewardedWork {
        public bool UsedRelaxedDriving { get; set; }
        internal bool Reduced { get { return UsedRelaxedDriving || Realism.IgnoreClosures; } }
        internal int RewardPenalty { get { return Reduced ? 50 : 0; } }
        internal static void RecordTravel(DriverProfile driver) {
            if(driver==null || !Realism.IgnoreClosures) return;
            if(driver.TaxiOrder!=null) driver.TaxiOrder.UsedRelaxedDriving=true;
            if(driver.FoodOrder!=null) driver.FoodOrder.UsedRelaxedDriving=true;
        }
    }
    sealed class OrderPool {
        public long Slot {get;set;}
        public TaxiOrder[] Taxi {get;set;}
        public FoodOrder[] Food {get;set;}
        public double? Latitude {get;set;}
        public double? Longitude {get;set;}
        public bool AvoidTolls {get;set;}
        public bool AvoidFerries {get;set;}
        internal bool IgnoredClosures;
        internal WeakReference ValidatedWorld;
        internal WeakReference ValidatedRoad;
        internal int ValidatedLane;
        internal string ValidatedTurns;
        internal void SetPosition(World world,Drive car) {
            IgnoredClosures=Realism.IgnoreClosures;
            ValidatedTurns=car.Turns?.Key;
            ValidatedWorld=new WeakReference(world);
            ValidatedRoad=new WeakReference(car.Lane); ValidatedLane=car.PhysicalLane;
            var position=world.Location.Geographic(car.X,car.Y);
            Latitude=position.Item1; Longitude=position.Item2;
        }
        internal bool AtPosition(World world,Drive car,bool avoidTolls,bool avoidFerries) {
            if(IgnoredClosures!=Realism.IgnoreClosures || ValidatedWorld==null || ValidatedWorld.Target!=world || ValidatedRoad==null || ValidatedRoad.Target!=car.Lane ||
                ValidatedTurns!=car.Turns?.Key || ValidatedLane!=car.PhysicalLane || AvoidTolls!=avoidTolls || AvoidFerries!=avoidFerries) return false;
            if(!Latitude.HasValue || !Longitude.HasValue) return false;
            var point=world.Location.Point(Latitude.Value,Longitude.Value);
            return MapLocation.Distance(point,car.X,car.Y)<1;
        }
        internal bool Empty => !(Taxi?.Length>0 || Food?.Length>0);
        internal OrderPool Recheck(World world,Drive car,GameCurrencies money,FuelPrices fuel,CancellationToken cancel,bool tolls,bool ferries) {
            using var routes=new RoutePlan.OrderRouting(world,car,cancel,tolls,ferries);
            var updated=new OrderPool {
                Slot=Slot,AvoidTolls=tolls,AvoidFerries=ferries,
                Taxi=Taxi?.Select(o=>o.Refresh(routes,money)).Where(o=>o!=null).ToArray(),
                Food=Food?.Select(o=>o.Refresh(routes,car,money,fuel)).Where(o=>o!=null).ToArray()
            };
            cancel.ThrowIfCancellationRequested();
            updated.SetPosition(world,car);
            return updated;
        }
        internal bool Accept(DriverProfile driver,TaxiAccount account,string key,PickupWork selected,DateTimeOffset now,Action save) {
            if(driver.TaxiOrder!=null || driver.FoodOrder!=null || Find(account,key,now)!=this) return false;
            var remaining=(OrderPool)MemberwiseClone();
            if(selected is TaxiOrder taxi && Taxi!=null && Taxi.Contains(taxi)) {
                remaining.Taxi=Taxi.Where(item=>item!=taxi).ToArray();
                driver.TaxiOrder=taxi;
            } else if(selected is FoodOrder delivery && Food!=null && Food.Contains(delivery)) {
                remaining.Food=Food.Where(item=>item!=delivery).ToArray();
                driver.FoodOrder=delivery;
            } else return false;
            try { Store(account,key,remaining,save); }
            catch { driver.TaxiOrder=null; driver.FoodOrder=null; throw; }
            return true;
        }
        internal static bool PointsAvailable(World world,TaxiPoint pickup,TaxiPoint dropoff) {
            return pickup!=null && dropoff!=null && pickup.Resolve(world)!=null && dropoff.Resolve(world)!=null;
        }
        internal static long Period(DateTimeOffset now) { return now.Ticks/TimeSpan.FromMinutes(5).Ticks; }
        internal static OrderPool Find(TaxiAccount account,string category,DateTimeOffset now) {
            OrderPool pool;
            return account.OfferPools!=null && account.OfferPools.TryGetValue(category,out pool) && pool!=null && pool.Slot==Period(now) ? pool : null;
        }
        internal static void Store(TaxiAccount account,string category,OrderPool pool,Action save) {
            var previous=account.OfferPools;
            account.OfferPools=previous==null ? new Dictionary<string,OrderPool>() : new Dictionary<string,OrderPool>(previous);
            account.OfferPools[category]=pool;
            try { save(); } catch { account.OfferPools=previous; throw; }
        }
        internal static string Next(DateTimeOffset now) {
            var next=now.AddTicks(TimeSpan.FromMinutes(5).Ticks-now.Ticks%TimeSpan.FromMinutes(5).Ticks);
            return GameLanguage.Text("Следующие новые заказы в ","New offers at ")+next.ToString("HH:mm")+".";
        }
    }
    sealed class PhoneLetter {
        public string Sender {get;set;}
        public string Subject {get;set;}
        public string Body {get;set;}
        public string EnglishSubject {get;set;}
        public string EnglishBody {get;set;}
        public string PolishSubject {get;set;}
        public string PolishBody {get;set;}
        internal string DisplaySubject => GameLanguage.Text(Subject,EnglishSubject??InterfaceText.Translate(Subject),PolishSubject??InterfaceText.Translate(Subject));
        internal string DisplayBody => GameLanguage.Text(Body,EnglishBody??InterfaceText.Translate(Body),PolishBody??InterfaceText.Translate(Body));
        public string Date {get;set;}
        public bool Read {get;set;}
        public bool Deleted {get;set;}
    }
    static class PhoneData {
        static readonly Lazy<Dictionary<string,string>> taxiDescriptions=new Lazy<Dictionary<string,string>>(()=>{
            var descriptions=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            using(var reader=new StreamReader(typeof(PhoneData).Assembly.GetManifestResourceStream("TaxiDescriptions.tsv"))) {
                string line;
                while((line=reader.ReadLine())!=null) {
                    var fields=line.Split(new[]{'\t'},2);
                    descriptions.Add(fields[0],fields[1]);
                }
            }
            return descriptions;
        });
        static readonly GameLanguage.Table localizedTaxiDescriptions=new("TaxiDescriptions",2,0);

        internal static string TaxiDescription(string country) {
            return localizedTaxiDescriptions.TryGetValue(country,out var localized)
                ? localized[1] : taxiDescriptions.Value[country];
        }
        internal static void ChangeLetter(DriverProfile driver,PhoneLetter letter,bool deleted,bool permanent,Action save) {
            bool previous=letter.Deleted;
            int index=driver.Mailbox.IndexOf(letter);
            if(permanent) driver.Mailbox.RemoveAt(index);
            else letter.Deleted=deleted;
            try { save(); }
            catch {
                if(permanent) driver.Mailbox.Insert(index,letter);
                else letter.Deleted=previous;
                throw;
            }
        }
        internal static string TaxiName(string country) {
            return AppName(country,false);
        }
        internal static string AppName(string country,bool food) {
            return (food ? "Еда." : "Такси.")+(string.Equals(country,"GB",StringComparison.OrdinalIgnoreCase) ? "uk" : country.ToLowerInvariant());
        }
        internal static Dictionary<string,TaxiAccount> Apps(DriverProfile driver,bool food) { return food ? driver.FoodApps : driver.TaxiApps; }
        internal static KeyValuePair<string,string>[] Countries(string root) {
            return MapManager.CatalogLines(root,"Countries.tsv").Select(line=>line.Split('\t'))
                .Where(row=>row.Length>=2).Select(row=>new KeyValuePair<string,string>(row[0],InterfaceText.Translate(row[1])))
                .OrderBy(country=>country.Value,GameLanguage.Alphabetical).ThenBy(country=>country.Key,StringComparer.Ordinal).ToArray();
        }
        internal static TaxiAccount Account(DriverProfile driver,string country,bool food=false) {
            TaxiAccount account;
            return country!=null && Apps(driver,food).TryGetValue(country.ToUpperInvariant(),out account) ? account : null;
        }
        static void MergeItaly(Dictionary<string,TaxiAccount> apps) {
            TaxiAccount vatican,italy;
            if(apps==null || !apps.TryGetValue("VA",out vatican)) return;
            if(!apps.TryGetValue("IT",out italy)) apps["IT"]=vatican;
            else { italy.Registered|=vatican.Registered; italy.Reputation=Math.Max(italy.Reputation,vatican.Reputation); }
            apps.Remove("VA");
        }
        internal static void Migrate(DriverProfile driver) {
            driver.Country=CountryAccess.Normalize(driver.Country);
            if(driver.TaxiApps==null) driver.TaxiApps=new Dictionary<string,TaxiAccount>(StringComparer.OrdinalIgnoreCase);
            if(driver.FoodApps==null) driver.FoodApps=new Dictionary<string,TaxiAccount>(StringComparer.OrdinalIgnoreCase);
            if(driver.BrandApps==null) driver.BrandApps=new Dictionary<string,TaxiAccount>(StringComparer.Ordinal);
            if(driver.Mailbox==null) driver.Mailbox=new List<PhoneLetter>();
            GroceryBrand.Migrate(driver);
            MergeItaly(driver.TaxiApps); MergeItaly(driver.FoodApps); MergeItaly(driver.GovApps);
            if(driver.TaxiOrder!=null) driver.TaxiOrder.Country=CountryAccess.Normalize(driver.TaxiOrder.Country);
            if(driver.FoodOrder!=null) driver.FoodOrder.Country=CountryAccess.Normalize(driver.FoodOrder.Country);
            CountryRecord vatican,italy;
            if(driver.Countries!=null && driver.Countries.TryGetValue("VA",out vatican)) {
                if(!driver.Countries.TryGetValue("IT",out italy) || vatican.Status>italy.Status) driver.Countries["IT"]=vatican;
                driver.Countries.Remove("VA");
            }
            if(!driver.TaxiRegistered && driver.TaxiReputation==0 && driver.TaxiOrder==null) return;
            if(driver.TaxiApps.Count==0) {
                string country=driver.TaxiOrder==null ? driver.Country : driver.TaxiOrder.Country;
                if(!string.IsNullOrEmpty(country))
                    driver.TaxiApps.Add(country.ToUpperInvariant(),new TaxiAccount {Registered=true,Reputation=driver.TaxiReputation});
            }
            driver.TaxiRegistered=false;
            driver.TaxiReputation=0;
        }
        internal static bool CanRegister(DriverProfile driver,string country,string currentCountry,bool food=false) {
            var account=Account(driver,country,food);
            return account!=null && !account.Registered &&
                string.Equals(country,currentCountry,StringComparison.OrdinalIgnoreCase) &&
                CountryAccess.Effective(driver,country).Status>=CountryStatus.Work;
        }
        internal static bool Register(DriverProfile driver,string country,string currentCountry,
            GameCurrencies money,DateTimeOffset now,Action save,bool food=false) {
            if(!CanRegister(driver,country,currentCountry,food)) return false;
            string currency=money.CurrencyFor(country);
            var price=money.AdministrationFee(country,food ? 35 : 50);
            if(!money.Debit(driver,currency,price)) return false;
            var account=Account(driver,country,food);
            account.Registered=true;
            var letter=Send(driver,country,"Вы зарегистрированы",food ?
                "Здравствуйте, "+driver.FullName+"! Профиль курьера активирован. Вступительный взнос: "+
                money.DescribeAmount(currency,price,System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))+". Начните с продуктовых магазинов. За доставки вы получите репутацию и доступ к новым заказам." :
                "Здравствуйте, "+driver.FullName+"! Ваш профиль водителя активирован. Вступительный взнос: "+
                money.DescribeAmount(currency,price,System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))+
                ". Вам доступен тариф «Эконом». За выполненные заказы начисляется репутация. До встречи на дороге!\r\nДиспетчерская служба",now,food,
                englishSubject:"You're registered",englishBody:food ?
                    $"Hello, {driver.FullName}! Your courier profile is active. Registration fee: {money.DescribeAmount(currency,price,System.Globalization.CultureInfo.GetCultureInfo("en-US"))}. Start by delivering groceries. As you complete deliveries and build your reputation, more types of jobs will open up." :
                    $"Hello, {driver.FullName}! Your driver profile is active. Registration fee: {money.DescribeAmount(currency,price,System.Globalization.CultureInfo.GetCultureInfo("en-US"))}. You can now accept Economy rides. Each completed ride builds your reputation. See you out there!\r\nDispatch",
                polishSubject:"Rejestracja zakończona",polishBody:food ?
                    $"Dzień dobry, {driver.FullName}! Twój profil kuriera jest aktywny. Opłata rejestracyjna: {money.DescribeAmount(currency,price,System.Globalization.CultureInfo.GetCultureInfo("pl-PL"))}. Zacznij od sklepów spożywczych. Dostawy zwiększają reputację i dają dostęp do nowych zamówień." :
                    $"Dzień dobry, {driver.FullName}! Twój profil kierowcy jest aktywny. Opłata rejestracyjna: {money.DescribeAmount(currency,price,System.Globalization.CultureInfo.GetCultureInfo("pl-PL"))}. Możesz przyjmować przejazdy w taryfie ekonomicznej. Każdy ukończony przejazd zwiększa reputację. Do zobaczenia na drodze!\r\nDyspozytornia");
            try { save(); }
            catch {
                account.Registered=false;
                driver.Mailbox.Remove(letter);
                money.Credit(driver,currency,price);
                throw;
            }
            return true;
        }
        internal static PhoneLetter Send(DriverProfile driver,string country,string subject,string body,DateTimeOffset now,
            bool food=false,string sender=null,string englishSubject=null,string englishBody=null,
            string polishSubject=null,string polishBody=null) {
            var letter=new PhoneLetter {Sender=sender??AppName(country,food),Subject=subject,Body=body,
                EnglishSubject=englishSubject,EnglishBody=englishBody,PolishSubject=polishSubject,PolishBody=polishBody,Date=GameClock.Stamp(now)};
            driver.Mailbox.Add(letter);
            return letter;
        }
    }
}
