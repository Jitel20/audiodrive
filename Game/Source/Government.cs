using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace AudioDrive {
    static class Government {
        static readonly string[] ranks={"Незнакомец","Знакомое лицо","Надёжный человек","Доверенное лицо","Уважаемый житель","Добропорядочный гражданин","Заслуженный гражданин","Почётный гражданин","Особо уважаемый гражданин","Национальное достояние"};
        static readonly int[] thresholds={0,100,300,700,1500,3000,5000,7500,10000,20000};
        internal static string Name(string country) { country=CountryAccess.Normalize(country); return "Gov."+(country=="GB" ? "uk" : country.ToLowerInvariant()); }
        internal static bool Initialize(DriverProfile driver) {
            if(driver.GovApps!=null) return false;
            driver.GovApps=new Dictionary<string,TaxiAccount>(StringComparer.OrdinalIgnoreCase);
            string country=CountryAccess.Normalize(driver.PrimaryCitizenship??driver.Country);
            if(!string.IsNullOrEmpty(country)) driver.GovApps[country]=new TaxiAccount {Registered=true,Reputation=3000};
            return true;
        }
        internal static TaxiAccount Account(DriverProfile driver,string country) {
            country=CountryAccess.Normalize(country);
            TaxiAccount account;
            return driver!=null && driver.GovApps!=null && country!=null && driver.GovApps.TryGetValue(country,out account) ? account : null;
        }
        internal static int Level(DriverProfile driver,string country) {
            var account=Account(driver,country);
            long reputation=account==null ? 0 : account.Reputation;
            int level=Array.FindLastIndex(thresholds,value=>value<=Math.Max(0,reputation))+1;
            return CountryAccess.Effective(driver,country).Status==CountryStatus.Citizen ? level : Math.Min(6,level);
        }
        internal static string Progress(DriverProfile driver,string country) {
            int level=Level(driver,country);
            var account=Account(driver,country);
            long reputation=account==null ? 0 : account.Reputation;
            string next=level==10 ? "Высший ранг." : level==6 && CountryAccess.Effective(driver,country).Status!=CountryStatus.Citizen ?
                "Для дальнейшего роста ранга необходимо гражданство. Репутация продолжает накапливаться." : "Следующий уровень при "+thresholds[level]+" репутации.";
            return ranks[level-1]+", уровень "+level+". Репутация: "+reputation+". "+next;
        }
        internal static bool Register(DriverProfile driver,string country,string current,DateTimeOffset now,Action save) {
            var account=Account(driver,country);
            if(account==null || account.Registered || !string.Equals(country,current,StringComparison.OrdinalIgnoreCase)) return false;
            account.Registered=true;
            var letter=PhoneData.Send(driver,country,"Регистрация завершена",driver.FullName+", государственный профиль активирован. Регистрация бесплатна.",now,sender:Name(country));
            try { save(); } catch { account.Registered=false; driver.Mailbox.Remove(letter); throw; }
            return true;
        }
        internal static int Experience(int meters) { return 5+2*(meters/1000); }
        internal static int Reputation(int meters) { return 10+3*(meters/1000); }
        internal static BigInteger Compensation(GameCurrencies money,FuelPrices fuel,VehicleProfile vehicle,string country,int meters) {
            return fuel.Cost(money,country,money.CurrencyFor(country),vehicle.RequiredFuel,meters*vehicle.CombinedConsumption/100000.0);
        }
        // The labels describe the passenger/cargo; the corresponding OSM tag identifies the facility.
        static readonly Dictionary<string,string[]> tasks=new Dictionary<string,string[]> {
            {"school",new[]{"Перевозка школьника","Перевозка преподавателя","Доставка учебных материалов"}},
            {"university",new[]{"Перевозка студента","Перевозка преподавателя","Перевозка учащегося на экзамен"}},
            {"college",new[]{"Перевозка студента","Перевозка преподавателя"}},
            {"kindergarten",new[]{"Перевозка ребёнка в детский сад"}},
            {"library",new[]{"Перевозка посетителя библиотеки","Доставка книг между библиотеками"}},
            {"hospital",new[]{"Перевозка пациента","Перевозка медицинского работника","Доставка медикаментов"}},
            {"clinic",new[]{"Перевозка пациента на обследование","Перевозка медицинского работника"}},
            {"doctors",new[]{"Перевозка пациента"}}, {"pharmacy",new[]{"Перевозка пожилого человека","Доставка лекарств"}},
            {"social_facility",new[]{"Перевозка социального работника","Доставка продуктов","Доставка одежды"}},
            {"place_of_worship",new[]{"Перевозка посетителя религиозного учреждения","Перевозка священнослужителя"}},
            {"townhall",new[]{"Перевозка гражданина в государственное учреждение","Перевозка государственного служащего","Доставка государственных документов","Доставка корреспонденции между учреждениями","Перевозка коммунального служащего"}},
            {"polling_station",new[]{"Доставка материалов на избирательный участок"}},
            {"courthouse",new[]{"Перевозка посетителя суда","Доставка документов"}},
            {"embassy",new[]{"Перевозка сотрудника дипломатического учреждения"}},
            {"theatre",new[]{"Перевозка посетителя театра","Перевозка сотрудника культуры"}},
            {"museum",new[]{"Перевозка посетителя музея","Доставка материалов"}},
            {"arts_centre",new[]{"Перевозка участника культурного мероприятия","Доставка материалов"}},
            {"sports_centre",new[]{"Перевозка спортсмена","Перевозка тренера","Доставка спортивного инвентаря"}},
            {"stadium",new[]{"Перевозка участника соревнования","Доставка спортивного инвентаря"}},
            {"station",new[]{"Перевозка сотрудника железнодорожной станции"}},
            {"aerodrome",new[]{"Перевозка работника аэропорта"}},
            {"post_office",new[]{"Перевозка почтового служащего","Доставка почтовой корреспонденции"}},
            {"park",new[]{"Доставка материалов в общественный парк","Перевозка коммунального работника"}},
            {"animal_shelter",new[]{"Доставка кормов в приют","Перевозка волонтёра"}},
            {"car_repair",new[]{"Перевозка автомобилиста в автосервис","Доставка инструментов"}},
            {"fuel",new[]{"Доставка топлива водителю"}}, {"charity",new[]{"Доставка одежды в благотворительную организацию","Перевозка волонтёра"}}, {"rehabilitation",new[]{"Перевозка посетителя реабилитационного центра"}}, {"road_service",new[]{"Перевозка сотрудника дорожной службы","Доставка инструментов коммунальным работникам"}}
        };
        internal static string[] Tasks(Spot point) {
            foreach(string key in new[]{"amenity","tourism","leisure","railway","aeroway","shop","office","healthcare"}) {
                string[] labels;
                if(tasks.TryGetValue(MapLocation.Tag(point.Tags,key),out labels)) return labels;
            }
            return PermitPlaces.Government(point) ? tasks["townhall"] : new string[0];
        }
        static IEnumerable<Spot> Sample(IEnumerable<Spot> source,int limit,Random random,CancellationToken cancel) {
            var result=new List<Spot>(); int seen=0;
            foreach(var point in source) {
                cancel.ThrowIfCancellationRequested();
                int slot=random.Next(++seen);
                if(result.Count<limit) result.Add(point); else if(slot<limit) result[slot]=point;
            }
            return result.OrderBy(p=>random.Next());
        }
        internal static FoodOrder[] Generate(World world,Drive car,DriverProfile driver,GameCurrencies money,FuelPrices fuel,Func<string,string> sourceCountry,
            Random random,string country,DateTimeOffset now,CancellationToken cancel,bool avoidTolls=false,bool avoidFerries=false) {
            var account=Account(driver,country);
            if(world.Location==null || car.RidingFerry!=null || account==null || !account.Registered || driver.TaxiOrder!=null || driver.FoodOrder!=null || CountryAccess.Effective(driver,country).Status<CountryStatus.Guest) return new FoodOrder[0];
            if(CountryAccess.At(world,car.X,car.Y)!=country) return new FoodOrder[0];
            Func<Spot,bool> local=p=>TaxiService.Country(world,p,sourceCountry)==country;
            var facilities=Sample(world.Around(car.X,car.Y,10000).Where(p=>Tasks(p).Length>0 && local(p)),32,random,cancel).ToArray();
            var addressSource=world.DiskAddresses==null ? world.Around(car.X,car.Y,10000,false) : world.DiskAddresses.RandomAddresses(random,car.X,car.Y,10000);
            var addressCandidates=addressSource.Where(p=>{
                cancel.ThrowIfCancellationRequested();
                return p.Address!="" && p.Level==0 && MapLocation.Distance(p,car.X,car.Y)<=10000 && local(p);
            });
            var addresses=Sample(world.DiskAddresses==null ? addressCandidates : addressCandidates.Take(192),48,random,cancel).ToArray();
            var offers=new List<FoodOrder>(); int limit=random.Next(1,6);
            var usedPickups=new List<Spot>(); var usedDropoffs=new List<Spot>();
            var pickupRoutes=new Dictionary<Spot,RoutePlan>();
            foreach(var facility in facilities) {
                cancel.ThrowIfCancellationRequested();
                var labels=Tasks(facility); string task=labels[random.Next(labels.Length)];
                bool passenger=task.StartsWith("Перевозка",StringComparison.Ordinal);
                bool fromFacility=random.Next(2)==0;
                bool toFacilityOnly=task.Contains(" в ") || task.Contains(" на экзамен") || task.Contains(" на обследование") || task.Contains("на избирательный участок");
                bool fromFacilityOnly=task.Contains("водителю") || task.Contains("на дом");
                if(toFacilityOnly || fromFacilityOnly) fromFacility=fromFacilityOnly;
                IEnumerable<Spot> targets=task.Contains("между библиотеками") ? facilities.Where(p=>MapLocation.Tag(p.Tags,"amenity")=="library" && p!=facility) :
                    task.Contains("между учреждениями") ? facilities.Where(p=>PermitPlaces.Government(p) && p!=facility) : addresses;
                var candidates=targets.OrderBy(p=>random.Next()).Take(12).ToArray();
                // A one-way street can make only one direction possible for a flexible task.
                int before=offers.Count;
                for(int attempt=0;attempt<(toFacilityOnly || fromFacilityOnly ? 1 : 2) && offers.Count==before;attempt++) {
                    if(attempt==1) fromFacility=!fromFacility;
                    cancel.ThrowIfCancellationRequested();
                    foreach(var address in candidates) {
                        var pickup=fromFacility ? facility : address; var drop=fromFacility ? address : facility;
                        if(MapLocation.Distance(pickup,car.X,car.Y)>10000 || MapLocation.Distance(pickup,drop.X,drop.Y)<400 ||
                            usedPickups.Any(p=>TaxiService.SameStop(p,pickup)) || usedDropoffs.Any(p=>TaxiService.SameStop(p,drop))) continue;
                        RoutePlan first;
                        if(!pickupRoutes.TryGetValue(pickup,out first)) {
                            first=RoutePlan.Build(world,car.Lane,car.Offset,pickup,car.Turns,car.PhysicalLane,approachNodes:world.RoadsNear(pickup.X,pickup.Y,RoutePlan.MaxApproachDistance),mode:RouteMode.Shortest,maxSpeed:car.Vehicle.MaxSpeedKph,maxCost:10000,cancel:cancel,avoidTolls:avoidTolls,avoidFerries:avoidFerries,country:country);
                            pickupRoutes[pickup]=first;
                        }
                        if(first==null) continue;
                        if(Tasks(pickup).Length>0 && !FoodService.OpenThroughPickup(pickup,now,first.EstimatedSeconds)) continue;
                        var road=first.Roads.Last(); double offset=first.DestinationOffset;
                        var route=RoutePlan.Build(world,road,offset,drop,first.ArrivalTurns,approachNodes:world.RoadsNear(drop.X,drop.Y,RoutePlan.MaxApproachDistance),mode:RouteMode.Shortest,maxSpeed:car.Vehicle.MaxSpeedKph,maxCost:50000,cancel:cancel,avoidTolls:avoidTolls,avoidFerries:avoidFerries,country:country);
                        if(route==null || route.Meters<400) continue;
                        if(Tasks(drop).Length>0 && !FoodService.OpenThroughPickup(drop,now.AddSeconds(first.EstimatedSeconds+route.EstimatedSeconds),0)) continue;
                        int meters=(int)Math.Round(route.Meters);
                        offers.Add(new FoodOrder {GovernmentTask=task,GovernmentPassenger=passenger,Country=country,Currency=money.CurrencyFor(country),
                            Pickup=TaxiPoint.From(world,pickup),Dropoff=TaxiPoint.From(world,drop),PickupMeters=(int)Math.Round(first.Meters),PickupTravelSeconds=first.EstimatedSeconds,DeliveryTravelSeconds=route.EstimatedSeconds,DeliveryMeters=meters,
                            Fare=Compensation(money,fuel,car.Vehicle,country,meters).ToString(CultureInfo.InvariantCulture)});
                        usedPickups.Add(pickup); usedDropoffs.Add(drop);
                        break;
                    }
                }
                if(offers.Count>=limit) break;
            }
            return offers.ToArray();
        }
        internal static bool CanOffer(World world,FoodOrder order,DateTimeOffset now) {
            var pickup=order.Pickup.Resolve(world); var drop=order.Dropoff.Resolve(world);
            if(pickup==null || drop==null) return false;
            double first=order.PickupTravelSeconds??Math.Max(0,order.PickupMeters)*0.12;
            double second=order.DeliveryTravelSeconds??Math.Max(0,order.DeliveryMeters)*0.12;
            return (Tasks(pickup).Length==0 || FoodService.OpenThroughPickup(pickup,now,first)) &&
                (Tasks(drop).Length==0 || FoodService.OpenThroughPickup(drop,now.AddSeconds(first+second),0));
        }
    }
}
