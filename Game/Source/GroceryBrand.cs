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
        bool multinational;
        internal string Name { get { return multinational ? Brand+" ("+CountryName+")" : Brand; } }
        internal string Description { get { return "Доставка продуктов из магазинов сети "+Brand+
            ". Для регистрации посетите ближайший филиал. За доставки начисляется репутация этой сети."; } }

        GroceryBrand(string[] fields) {
            Country=fields[0]; CountryName=fields[1]; Brand=fields[2]; Count=int.Parse(fields[3],CultureInfo.InvariantCulture); Id=fields[4];
            Key=Country+"/"+(Id=="" ? Normalize(Brand) : Id);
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
            return entries.ToArray();
        });
        static readonly Lazy<HashSet<string>> KnownAliases=new Lazy<HashSet<string>>(()=>new HashSet<string>(catalog.Value.SelectMany(entry=>entry.aliases),StringComparer.Ordinal));
        internal static bool IsKnownAlias(string alias) { return KnownAliases.Value.Contains(alias); }
        internal static string Normalize(string value) {
            return string.Join(" ",(value??"").Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace('ё','е')
                .Split((char[])null,StringSplitOptions.RemoveEmptyEntries));
        }
        internal static GroceryBrand Find(string key) { return catalog.Value.FirstOrDefault(entry=>entry.Key==key); }
        internal static GroceryBrand[] For(string country) {
            return catalog.Value.Where(entry=>entry.Country==country).OrderBy(entry=>entry.Brand).ToArray();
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
            bool matches=id!="" && Id!="" ? id==Id : aliases.Contains(Normalize(brand));
            return matches;
        }
        internal IEnumerable<Spot> Candidates(World world,double x,double y,double radius) {
            var keys=aliases.Select(alias=>"brand-name:"+alias).Concat(new[]{"brand-id:"+Id});
            if(Id=="Q11247682") keys=keys.Concat(new[]{"brand-id:Q1191685"});
            return world.PlacesFor(keys,x,y,radius);
        }
        internal TaxiPoint Nearest(World world,Drive car,Func<string,string> sourceCountry,CancellationToken cancel) {
            const int radius=50000;
            Spot nearest=null;
            double distance=radius;
            foreach(var point in Candidates(world,car.X,car.Y,radius)) {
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
            var fee=money.RoundUsdToLeadingDigit(20,currency);
            if(!money.Debit(driver,currency,fee)) return false;
            var target=account.RegistrationPoint;
            account.Registered=true;
            account.RegistrationPoint=null;
            var letter=PhoneData.Send(driver,Country,"Регистрация завершена",
                driver.FullName+", теперь вы можете доставлять заказы из магазинов нашей сети. Оплачен взнос: "+
                money.DescribeAmount(currency,fee)+".",now,true,Name);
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
        internal static string Progress(long reputation) {
            var rank=FoodRank.Current(reputation);
            int level=(int)Enum.GetValues(typeof(FoodCategory)).Cast<FoodCategory>().First(category=>FoodRank.For(category)==rank)+1;
            return "Уровень "+level+" из 5. Репутация: "+reputation+
                (level==5 ? "." : " из "+FoodRank.For((FoodCategory)level).Threshold+" до следующего уровня.");
        }
    }
}
