using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AudioDrive {
    sealed class GroceryBrand {
        internal readonly string Country, Key, Brand, Id, CountryName;
        internal readonly int Count;
        readonly HashSet<string> aliases;
        readonly HashSet<string> ids=new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> keys=new HashSet<string>(StringComparer.Ordinal);
        bool multinational;
        internal string Name { get { return multinational ? Brand+" ("+InterfaceText.Translate(CountryName)+")" : Brand; } }
        internal string Description { get { if(GameLanguage.Code==GameLanguage.Polish)
            return $"Dostawa zakupów ze sklepów sieci {Brand}. Aby się zarejestrować, odwiedź najbliższy sklep. Dostawy zwiększają reputację w tej sieci.";
            if(GameLanguage.Code==GameLanguage.English)
            return $"Deliver groceries from {Brand} stores. To register, visit the nearest branch. Deliveries earn reputation with this chain.";
            return "Доставка продуктов из магазинов сети "+Brand+
            ". Для регистрации посетите ближайший филиал. За доставки начисляется репутация этой сети."; } }

        GroceryBrand(string[] fields) {
            Country=fields[0]; CountryName=fields[1]; Brand=fields[2]; Count=int.Parse(fields[3],CultureInfo.InvariantCulture); Id=fields[4];
            Key=Country+"/"+(Id=="" ? Normalize(Brand) : Id);
            keys.Add(Key); if(Id!="") ids.Add(Id);
            aliases=new HashSet<string>(fields.Skip(5).Concat(new[]{Brand}).Select(Normalize),StringComparer.Ordinal);
        }
        static readonly Lazy<GroceryBrand[]> catalog=new Lazy<GroceryBrand[]>(()=>{
            var entries=new List<GroceryBrand>();
            using(var reader=new StreamReader(typeof(GroceryBrand).Assembly.GetManifestResourceStream("GroceryBrands.tsv"))) {
                string line;
                while((line=reader.ReadLine())!=null) entries.Add(new GroceryBrand(line.Split('\t')));
            }
            var countries=entries.GroupBy(entry=>entry.Id=="" ? Normalize(entry.Brand) : entry.Id)
                .ToDictionary(g=>g.Key,g=>g.Select(entry=>entry.Country).Distinct().Count());
            var names=entries.GroupBy(entry=>Normalize(entry.Brand))
                .ToDictionary(g=>g.Key,g=>g.Select(entry=>entry.Country).Distinct().Count());
            foreach(var entry in entries) entry.multinational=names[Normalize(entry.Brand)]>1 ||
                entry.Id!="" && countries[entry.Id]>1;
            return entries.GroupBy(entry=>entry.Country+"/"+Normalize(entry.Brand)).Select(group=>{
                var main=group.OrderByDescending(entry=>entry.Count).First();
                foreach(var other in group) { main.aliases.UnionWith(other.aliases); main.ids.UnionWith(other.ids); main.keys.UnionWith(other.keys); }
                return main;
            }).ToArray();
        });
        static readonly Lazy<HashSet<string>> KnownAliases=new Lazy<HashSet<string>>(()=>new HashSet<string>(catalog.Value.SelectMany(entry=>entry.aliases),StringComparer.Ordinal));
        internal static bool IsKnownAlias(string alias) { return KnownAliases.Value.Contains(alias); }
        internal static string Normalize(string value) {
            return string.Join(" ",(value??"").Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace('ё','е')
                .Split((char[])null,StringSplitOptions.RemoveEmptyEntries));
        }
        internal static GroceryBrand Find(string key) { return catalog.Value.FirstOrDefault(entry=>key!=null && entry.keys.Contains(key)); }
        internal static GroceryBrand[] For(string country) {
            return catalog.Value.Where(entry=>entry.Country==country).OrderBy(entry=>entry.Name,GameLanguage.Alphabetical).ToArray();
        }
        internal TaxiAccount Account(DriverProfile driver) {
            TaxiAccount account;
            return driver.BrandApps.TryGetValue(Key,out account) ? account : null;
        }
        internal bool CanWork(DriverProfile driver,string currentCountry) {
            return Country==currentCountry && CountryAccess.Effective(driver,Country).Status>=CountryStatus.Work;
        }
        internal bool Matches(Spot point) {
            string id=MapLocation.Tag(point.Tags,"brand:wikidata");
            string brand=MapLocation.Tag(point.Tags,"brand");
            if(brand=="") brand=MapLocation.Tag(point.Tags,"name");
            if(id=="Q1191685") id="Q11247682";
            if(Country=="RU" && Normalize(brand)=="магнит") id="Q940518";
            bool matches=id!="" && ids.Count>0 ? ids.Contains(id) : aliases.Contains(Normalize(brand));
            return matches;
        }
        internal IEnumerable<Spot> Candidates(World world,double x,double y,double radius,CancellationToken cancel=default) {
            var keys=aliases.Select(alias=>"brand-name:"+alias).Concat(ids.Select(id=>"brand-id:"+id));
            if(Id=="Q11247682") keys=keys.Concat(new[]{"brand-id:Q1191685"});
            return world.PlacesFor(keys,x,y,radius,cancel);
        }
        internal TaxiPoint Nearest(World world,Drive car,Func<string,string> sourceCountry,CancellationToken cancel) {
            const int radius=50000;
            Spot nearest=null;
            double distance=radius;
            foreach(var point in Candidates(world,car.X,car.Y,radius,cancel)) {
                cancel.ThrowIfCancellationRequested();
                double candidate=MapLocation.Distance(point,car.X,car.Y);
                if(candidate>distance || !Matches(point) || TaxiService.Country(world,point,sourceCountry)!=Country) continue;
                nearest=point;
                distance=candidate;
            }
            if(nearest==null) return null;
            var door=TaxiService.Entrance(nearest,world.EntrancesNear(nearest.X,nearest.Y,50).ToArray());
            return TaxiPoint.From(world,nearest,door);
        }
        internal Spot RegistrationStop(World world,Drive car,TaxiAccount account) {
            var target=account.RegistrationPoint;
            if(target==null || world.Location==null) return null;
            var geo=world.Location.Point(target.EntranceLatitude??target.Latitude,target.EntranceLongitude??target.Longitude);
            if(MapLocation.Distance(geo,car.X,car.Y)>PointInteraction.Radius) return null;
            var point=target.Resolve(world);
            return point!=null && RoadLinks.Level(car.Lane)==point.Level &&
                MapLocation.Distance(point,car.X,car.Y)<=PointInteraction.Radius ? point : null;
        }
        internal bool Register(World world,Drive car,DriverProfile driver,GameCurrencies money,DateTimeOffset now,Action save) {
            var account=Account(driver);
            if(account==null || account.Registered || car.Speed>0.1 || car.SeatBeltFastened ||
                !CanWork(driver,CountryAccess.At(world,car.X,car.Y))) return false;
            var point=RegistrationStop(world,car,account);
            if(point==null || !FoodService.IsOpen(point,now)) return false;
            string currency=money.CurrencyFor(Country);
            var fee=money.AdministrationFee(Country,20);
            if(!money.Debit(driver,currency,fee)) return false;
            var target=account.RegistrationPoint;
            account.Registered=true;
            account.RegistrationPoint=null;
            var letter=PhoneData.Send(driver,Country,"Регистрация завершена",
                driver.FullName+", теперь вы можете доставлять заказы из магазинов нашей сети. Оплачен взнос: "+
                money.DescribeAmount(currency,fee,System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))+".",now,true,Name,englishSubject:"Registration complete",
                englishBody:$"{driver.FullName}, you can now deliver orders from our stores. Registration fee paid: {money.DescribeAmount(currency,fee,System.Globalization.CultureInfo.GetCultureInfo("en-US"))}.",
                polishSubject:"Rejestracja zakończona",polishBody:$"{driver.FullName}, możesz teraz dostarczać zamówienia z naszych sklepów. Zapłacona opłata rejestracyjna: {money.DescribeAmount(currency,fee,System.Globalization.CultureInfo.GetCultureInfo("pl-PL"))}.");
            try { save(); }
            catch {
                account.Registered=false;
                account.RegistrationPoint=target;
                driver.Mailbox.Remove(letter);
                money.Credit(driver,currency,fee);
                throw;
            }
            return true;
        }
        static readonly string[] ranks={"Стажёр","Помощник","Проверенный курьер","Специалист","Амбассадор сети","Партнёр сети"};
        static readonly int[] thresholds={0,100,250,500,900,1500};
        internal static int Level(long reputation) { return Array.FindLastIndex(thresholds,value=>value<=Math.Max(0,reputation)); }
        internal static int Discount(long reputation) { return Level(reputation)*5; }
        internal static string Progress(long reputation,string language=null) {
            int level=Level(reputation);
            language??=GameLanguage.Code;
            if(language==GameLanguage.Polish) {
                string next=level==ranks.Length-1 ? "Najwyższa ranga." :
                    $"Następna ranga: {InterfaceText.Polish(ranks[level+1])}, od {thresholds[level+1]} punktów reputacji.";
                return $"{InterfaceText.Polish(ranks[level])}. Reputacja: {reputation}. {next} Zniżka w sklepach sieci: {Discount(reputation)}%.";
            }
            if(language==GameLanguage.English) {
                string next=level==ranks.Length-1 ? "Highest rank." :
                    $"Next rank: {InterfaceText.English(ranks[level+1])} at {thresholds[level+1]} reputation.";
                return $"{InterfaceText.English(ranks[level])}. Reputation: {reputation}. {next} Store discount: {Discount(reputation)}%.";
            }
            return ranks[level]+". Репутация: "+reputation+(level==ranks.Length-1 ? ". Высший ранг." : " из "+thresholds[level+1]+". Следующий ранг: "+ranks[level+1]+".")+
                " Скидка в магазинах сети: "+Discount(reputation)+"%.";
        }
        internal static void Migrate(DriverProfile driver) {
            foreach(var pair in driver.BrandApps.ToArray()) {
                var brand=Find(pair.Key);
                if(brand==null || pair.Key==brand.Key) continue;
                TaxiAccount current;
                if(!driver.BrandApps.TryGetValue(brand.Key,out current)) driver.BrandApps[brand.Key]=pair.Value;
                else {
                    current.Registered|=pair.Value.Registered;
                    if(pair.Value.Reputation>current.Reputation) {
                        current.Reputation=pair.Value.Reputation; current.ReputationRemainder=pair.Value.ReputationRemainder;
                    }
                    if(current.RegistrationPoint==null && !current.Registered) current.RegistrationPoint=pair.Value.RegistrationPoint;
                }
                driver.BrandApps.Remove(pair.Key);
            }
            if(driver.FoodOrder!=null && driver.FoodOrder.BrandAppKey!=null) {
                var brand=Find(driver.FoodOrder.BrandAppKey);
                if(brand!=null) driver.FoodOrder.BrandAppKey=brand.Key;
            }
        }
        internal static int DiscountFor(DriverProfile driver,string country,Spot point) {
            if(driver==null || country==null) return 0;
            return For(country).Where(brand=>brand.Matches(point)).Select(brand=>brand.Account(driver))
                .Where(account=>account!=null && account.Registered).Select(account=>Discount(account.Reputation)).DefaultIfEmpty(0).Max();
        }
    }
}
