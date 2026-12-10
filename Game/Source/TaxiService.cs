using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace AudioDrive {
    sealed class TaxiPoint {
        public string Name {get;set;}
        public string Address {get;set;}
        public string OsmType {get;set;}
        public long OsmId {get;set;}
        public int Level {get;set;}
        public double Latitude {get;set;}
        public double Longitude {get;set;}
        public double? EntranceLatitude {get;set;}
        public double? EntranceLongitude {get;set;}
        public string Label { get { return string.IsNullOrEmpty(Name) ? Address :
            string.IsNullOrEmpty(Address) ? Name : Name+", "+Address; } }

        internal static TaxiPoint From(World world,Spot point,Spot entrance=null) {
            var geo=world.Location.Geographic(point.X,point.Y);
            var door=entrance==null ? null : world.Location.Geographic(entrance.X,entrance.Y);
            return new TaxiPoint {Name=point.Name,Address=point.Address,OsmType=point.OsmType,OsmId=point.OsmId,
                Latitude=geo.Item1,Longitude=geo.Item2,Level=point.Level,
                EntranceLatitude=door==null ? (double?)null : door.Item1,EntranceLongitude=door==null ? (double?)null : door.Item2};
        }
        internal Spot Resolve(World world) {
            if(world.Location==null) return null;
            var location=world.Location.Point(Latitude,Longitude);
            var resolved=world.Around(location.X,location.Y,8)
                .Concat(world.Around(location.X,location.Y,8,false))
                .Where(point=>point.Level==Level && MapLocation.Distance(point,location.X,location.Y)<=8 &&
                    (OsmId>0 ? point.OsmId==OsmId && point.OsmType==OsmType :
                        point.Name==Name && point.Address==Address))
                .OrderBy(point=>MapLocation.Distance(point,location.X,location.Y)).FirstOrDefault();
            if(resolved==null || !EntranceLatitude.HasValue || !EntranceLongitude.HasValue) return resolved;
            var access=world.Location.Point(EntranceLatitude.Value,EntranceLongitude.Value);
            var entrance=world.Entrances.Where(door=>door.Level==Level &&
                (resolved.Address!="" && resolved.Address==door.Address || resolved.Name!="" && resolved.Name==door.Name) &&
                MapLocation.Distance(door,access.X,access.Y)<=8)
                .OrderBy(door=>MapLocation.Distance(door,access.X,access.Y)).FirstOrDefault();
            return entrance==null ? resolved : AtEntrance(resolved,entrance);
        }
        internal static Spot AtEntrance(Spot venue,Spot entrance) {
            return new Spot {X=entrance.X,Y=entrance.Y,Name=venue.Name,Address=venue.Address,Level=venue.Level,
                HasLevel=venue.HasLevel,Tags=venue.Tags,MapSource=venue.MapSource,OsmType=venue.OsmType,OsmId=venue.OsmId};
        }
    }
    sealed class TaxiOrder {
        public TaxiPoint Pickup {get;set;}
        public TaxiPoint Dropoff {get;set;}
        public string Country {get;set;}
        public string Currency {get;set;}
        public string Fare {get;set;}
        public int PickupMeters {get;set;}
        public int TripMeters {get;set;}
        public bool OnBoard {get;set;}
        public int? PickupExperience {get;set;}
        internal TaxiPoint Current { get { return OnBoard ? Dropoff : Pickup; } }
        internal string Action { get { return OnBoard ? "Высадить пассажира" : "Забрать пассажира"; } }
        internal BigInteger Payment { get { return BigInteger.Parse(Fare,CultureInfo.InvariantCulture); } }
        internal int ExperienceReward { get { return 5+Math.Max(0,Math.Min(7,TripMeters/2000)); } }
        internal int AwardedExperience { get { return PickupExperience??ExperienceReward; } }
        internal string Describe(GameCurrencies money,DriverNeeds needs=null) {
            string experience="Опыт за заказ: "+ExperienceReward+".";
            if(OnBoard && PickupExperience.HasValue)
                experience="Базовый опыт: "+ExperienceReward+". Будет начислено: "+AwardedExperience+".";
            else if(!OnBoard && needs!=null && needs.TaxiExperience(ExperienceReward)!=ExperienceReward)
                experience="Базовый опыт: "+ExperienceReward+". По текущему состоянию: "+needs.TaxiExperience(ExperienceReward)+".";
            return "Подача: "+Pickup.Label+". Назначение: "+Dropoff.Label+". До пассажира при заказе "+
                (PickupMeters/1000.0).ToString("0.0")+" км. С пассажиром "+(TripMeters/1000.0).ToString("0.0")+
                " км. Оплата "+money.DescribeAmount(Currency,Payment)+". "+experience;
        }
    }
    static class TaxiService {
        internal static BigInteger Quote(GameCurrencies money,int meters,string currency) {
            // 2 USD base fare plus 70 cents per kilometre, with a minimum of 4 USD.
            int usdCents=Math.Max(400,200+(meters*70+500)/1000);
            return money.ConvertMinor(usdCents,"USD",currency);
        }
        static double Length(RoutePlan route,Road current,double offset) {
            var first=route.Roads[0];
            double from=first==current ? offset : first==current.Back ? current.Length-offset : 0;
            return Math.Max(0,route.Roads.Take(route.Roads.Length-1).Sum(road=>road.Length)+route.DestinationOffset-from);
        }
        static string Country(World world,Spot point,Func<string,string> sourceCountry) {
            return CountryAccess.At(world,point.X,point.Y) ?? Nonempty(MapLocation.Tag(point.Tags,"addr:country")) ?? sourceCountry(point.MapSource);
        }
        static string Nonempty(string value) { return string.IsNullOrEmpty(value) ? null : value; }
        internal static bool StaysInCountry(World world,RoutePlan route,string country,Road current,double offset) {
            for(int i=0;i<route.Roads.Length;i++) {
                var road=route.Roads[i];
                var from=road.Back.To;
                double start=i==0 ? (road==current ? offset : road==current.Back ? road.Length-offset : 0) : 0;
                double end=i==route.Roads.Length-1 ? route.DestinationOffset : road.Length;
                int steps=Math.Max(1,(int)Math.Ceiling(Math.Abs(end-start)/250));
                for(int step=0;step<=steps;step++) {
                    double t=(start+(end-start)*step/steps)/road.Length;
                    string at=CountryAccess.At(world,from.X+(road.To.X-from.X)*t,from.Y+(road.To.Y-from.Y)*t);
                    if(at!=null && !string.Equals(at,country,StringComparison.OrdinalIgnoreCase)) return false;
                }
            }
            return true;
        }
        static bool PassengerPoint(Spot point) {
            if(point.Address!="") return true;
            return point.Name!="" && LandmarkCatalog.Categories(point).Any(tag=>
                tag.Key=="amenity" || tag.Key=="shop" || tag.Key=="tourism" ||
                tag.Key=="public_transport" || tag.Key=="railway" || tag.Key=="leisure");
        }
        static Spot Entrance(Spot point,Spot[] entrances) {
            if(point.Address=="" && point.Name=="") return null;
            return entrances.Where(door=>door.Level==point.Level && MapLocation.Distance(door,point.X,point.Y)<=120 &&
                (point.Address!="" && point.Address==door.Address || point.Name!="" && point.Name==door.Name))
                .OrderBy(door=>MapLocation.Tag(door.Tags,"entrance")=="main" ? 0 : 1)
                .ThenBy(door=>MapLocation.Distance(door,point.X,point.Y)).FirstOrDefault();
        }
        static Spot[] Sample(World world,double x,double y,double inner,int radius,int limit,Random random) {
            var sample=new List<Spot>(limit);
            int seen=0;
            foreach(var point in world.Around(x,y,radius).Concat(world.Around(x,y,radius,false))) {
                double distance=MapLocation.Distance(point,x,y);
                if(distance<inner || distance>radius || !PassengerPoint(point)) continue;
                // Sample throughout the radius, without building a list of all regional addresses.
                int slot=random.Next(++seen);
                if(sample.Count<limit) sample.Add(point);
                else if(slot<limit) sample[slot]=point;
            }
            return sample.Distinct().OrderBy(point=>random.Next()).ToArray();
        }
        static bool SameStop(Spot first,Spot second) {
            return first.Level==second.Level &&
                (first.OsmId>0 && first.OsmId==second.OsmId && first.OsmType==second.OsmType ||
                    MapLocation.Distance(first,second.X,second.Y)<=15 ||
                    first.Address!="" && string.Equals(first.Address,second.Address,StringComparison.OrdinalIgnoreCase) &&
                    MapLocation.Distance(first,second.X,second.Y)<=75);
        }
        internal static TaxiOrder[] Generate(World world,Drive car,DriverProfile driver,GameCurrencies money,Func<string,string> sourceCountry,Random random) {
            if(world.Location==null || !driver.TaxiRegistered || driver.TaxiOrder!=null) return new TaxiOrder[0];
            var offers=new List<TaxiOrder>(3);
            var usedVenues=new List<Spot>(3);
            var usedStops=new List<Spot>(3);
            var pickups=Sample(world,car.X,car.Y,65,3000,10,random);
            if(pickups.Length==0) return offers.ToArray();
            var destinations=Sample(world,car.X,car.Y,900,18000,48,random);
            var approachNodes=LocalApproaches(world,car.X,car.Y,18050);
            var entrances=world.Entrances.Where(door=>MapLocation.Distance(door,car.X,car.Y)<=18200 &&
                (door.Address!="" || door.Name!="")).ToArray();
            string currentCountry=CountryAccess.At(world,car.X,car.Y);
            foreach(var pickup in pickups) {
                string country=Country(world,pickup,sourceCountry),currency;
                if(!money.TryCurrencyFor(country,out currency) || currentCountry!=null && !string.Equals(currentCountry,country,StringComparison.OrdinalIgnoreCase) ||
                    CountryAccess.Effective(driver,country).Status<CountryStatus.Work) continue;
                var pickupDoor=Entrance(pickup,entrances);
                var pickupTarget=pickupDoor==null ? pickup : TaxiPoint.AtEntrance(pickup,pickupDoor);
                var toPickup=RoutePlan.Build(world,car.Lane,car.Offset,pickupTarget,car.Turns,car.PhysicalLane,approachNodes);
                if(toPickup==null && pickupDoor!=null) {
                    pickupDoor=null;
                    toPickup=RoutePlan.Build(world,car.Lane,car.Offset,pickup,car.Turns,car.PhysicalLane,approachNodes);
                }
                if(toPickup==null || Length(toPickup,car.Lane,car.Offset)>3000 ||
                    !StaysInCountry(world,toPickup,country,car.Lane,car.Offset)) continue;
                var from=toPickup.Roads.Last();
                double offset=toPickup.DestinationOffset;
                var candidates=destinations.Where(point=>{
                    double meters=MapLocation.Distance(point,pickup.X,pickup.Y);
                    return meters>=400 && meters<=15000 && !usedVenues.Any(used=>SameStop(used,point)) &&
                        string.Equals(Country(world,point,sourceCountry),country,StringComparison.OrdinalIgnoreCase);
                });
                int attempts=0;
                foreach(var destination in candidates) {
                    var destinationDoor=Entrance(destination,entrances);
                    var target=destinationDoor==null ? destination : TaxiPoint.AtEntrance(destination,destinationDoor);
                    if(usedStops.Any(used=>SameStop(used,target))) continue;
                    if(attempts++==8) break;
                    var route=RoutePlan.Build(world,from,offset,target,turnState:toPickup.ArrivalTurns,approachNodes:approachNodes);
                    if(route==null && destinationDoor!=null) {
                        destinationDoor=null;
                        target=destination;
                        if(usedStops.Any(used=>SameStop(used,target))) continue;
                        route=RoutePlan.Build(world,from,offset,destination,turnState:toPickup.ArrivalTurns,approachNodes:approachNodes);
                    }
                    if(route==null) continue;
                    int trip=(int)Math.Round(Length(route,from,offset));
                    if(trip<2000 || trip>15000 || !StaysInCountry(world,route,country,from,offset)) continue;
                    offers.Add(new TaxiOrder { Pickup=TaxiPoint.From(world,pickup,pickupDoor),Dropoff=TaxiPoint.From(world,destination,destinationDoor),
                        Country=country,Currency=currency,PickupMeters=(int)Math.Round(Length(toPickup,car.Lane,car.Offset)),
                        TripMeters=trip,Fare=Quote(money,trip,currency).ToString(CultureInfo.InvariantCulture)});
                    usedVenues.Add(destination);
                    usedStops.Add(target);
                    break;
                }
                if(offers.Count==3) break;
            }
            return offers.ToArray();
        }
        static Spot[] LocalApproaches(World world,double x,double y,double radius) {
            double left=x-radius,right=x+radius,bottom=y-radius,top=y+radius;
            return world.Junctions.Where(point=>
                point.X>=left && point.X<=right && point.Y>=bottom && point.Y<=top ||
                point.Roads.Any(road=>Math.Min(point.X,road.To.X)<=right && Math.Max(point.X,road.To.X)>=left &&
                    Math.Min(point.Y,road.To.Y)<=top && Math.Max(point.Y,road.To.Y)>=bottom)).ToArray();
        }
        internal static Spot Interaction(World world,Drive car,TaxiOrder order) {
            if(order==null) return null;
            var point=order.Current.Resolve(world);
            return point!=null && RoadLinks.Level(car.Lane)==point.Level &&
                MapLocation.Distance(point,car.X,car.Y)<=PointInteraction.Radius ? point : null;
        }
        internal static bool Complete(World world,Drive car,DriverProfile driver,GameCurrencies money,Action save) {
            var order=driver.TaxiOrder;
            if(car.Speed>0.1 || car.SeatBeltFastened || Interaction(world,car,order)==null) return false;
            if(!order.OnBoard) {
                var before=order.PickupExperience;
                order.PickupExperience=driver.CurrentNeeds.TaxiExperience(order.ExperienceReward);
                order.OnBoard=true;
                try { save(); } catch { order.OnBoard=false; order.PickupExperience=before; throw; }
            } else {
                long previousExperience=driver.Experience;
                long experience=checked(previousExperience+order.AwardedExperience);
                money.Credit(driver,order.Currency,order.Payment);
                driver.Experience=experience;
                driver.TaxiOrder=null;
                try { save(); } catch {
                    driver.TaxiOrder=order;
                    driver.Experience=previousExperience;
                    money.Debit(driver,order.Currency,order.Payment);
                    throw;
                }
            }
            return true;
        }
    }
}
