using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed class RoadsidePlan {
        internal Spot Station;
        internal RoutePlan Route;
        internal string Country;
        internal double Meters,Seconds;
        internal static RoadsidePlan Find(World world,Drive car,string country,bool fuel,Func<string,string> sourceCountry,DateTimeOffset? now=null,System.Threading.CancellationToken cancel=default(System.Threading.CancellationToken)) {
            cancel.ThrowIfCancellationRequested();
            var location=new Spot {X=car.X,Y=car.Y,Level=RoadLinks.Level(car.Lane),HasLevel=true};
            RoadsidePlan best=null;
            var checkedStations=new System.Collections.Generic.HashSet<Tuple<double,double,long>>();
            foreach(int radius in new[]{5000,20000,50000,150000,500000}) {
                var points=world.PlaceSearch!=null ?
                    world.PlacesFor(new[]{"service:Заправки"},location.X,location.Y,radius,cancel) :
                    world.AllPlaces.Where(p=>PointInteraction.FuelStation(p) && MapLocation.Distance(p,location.X,location.Y)<=radius);
                foreach(var station in points.Where(PointInteraction.FuelStation)
                    .OrderBy(p=>MapLocation.Distance(p,location.X,location.Y))) {
                    cancel.ThrowIfCancellationRequested();
                    double direct=MapLocation.Distance(station,location.X,location.Y);
                    if(best!=null && direct>best.Meters+RoutePlan.MaxApproachDistance*2) break;
                    if(!checkedStations.Add(Tuple.Create(station.X,station.Y,station.OsmId))) continue;
                    string local=TaxiService.Country(world,station,sourceCountry);
                    if(string.IsNullOrEmpty(local) || country!=null && local!=country) continue;
                    if(fuel && now.HasValue && !PointInteraction.IsOpen(station,now.Value)) continue;
                    var available=FuelPrices.Available(station,local);
                    if(fuel ? !available.Contains(car.Vehicle.RequiredFuel) :
                        !available.Any(kind=>FuelPrices.Compatible(car.Vehicle.RequiredFuel,kind))) continue;
                    RoutePlan route;
                    if(fuel) {
                        if(!RoutePlan.HasApproach(world,station,world.RoadsNear(station.X,station.Y,RoutePlan.MaxApproachDistance))) continue;
                        var start=RoutePlan.StartAt(world,station,cancel:cancel);
                        if(start==null) continue;
                        route=RoutePlan.Build(world,start.Item1,start.Item2,location,mode:RouteMode.Shortest,avoidFerries:true,maxCost:best==null ? double.PositiveInfinity : best.Meters,cancel:cancel,country:local);
                        if(route==null) continue;
                    } else {
                        route=RoutePlan.Build(world,car.Lane,car.Offset,station,car.Turns,car.PhysicalLane,
                            mode:RouteMode.Shortest,avoidFerries:true,maxCost:best==null ? double.PositiveInfinity : best.Meters,cancel:cancel,country:local);
                        if(route==null) continue;
                    }
                    double distance=route.Meters,seconds=route.EstimatedSeconds;
                    if(!fuel && now.HasValue && !PointInteraction.IsOpen(station,
                        now.Value.AddMinutes(Math.Max(1,Math.Ceiling(seconds/60))+10))) continue;
                    if(best==null || distance<best.Meters) best=new RoadsidePlan {Station=station,Route=route,Country=local,Meters=distance,Seconds=seconds};
                }
                if(best!=null && best.Meters<=radius-100) break;
            }
            return best;
        }
        internal BigInteger Price(GameCurrencies money,FuelPrices market,string currency,FuelKind kind,bool fuel) {
            long cents=(long)Math.Round(Meters*(fuel ? 0.5 : 0.3),MidpointRounding.AwayFromZero);
            return money.ConvertMinor(cents+(fuel ? 2000 : 0),"USD",currency)+
                (fuel ? market.Cost(money,Country,currency,kind,20) : BigInteger.Zero);
        }
    }

    sealed partial class GameWindow {
        const string ContactsDescription="Игровые службы помощи на дороге. Здесь можно вызвать доставку топлива и эвакуатор.";
        async Task<bool> ShowContacts() {
            while(trip!=null) {
                int choice=ChooseApp("Контакты",ContactsDescription,2,0,
                    "Помощь на дороге. Доставка топлива","Эвакуатор","О приложении","Назад");
                if(choice<0 || choice>1) return false;
                if(await CallRoadside(choice==0)) return true;
            }
            return false;
        }
        async Task<bool> CallRoadside(bool fuel) {
            var driver=TaxiDriver;
            if(driver==null || car==null) return false;
            if(car.RidingFerry!=null || car.Speed>0.1) { ShowResult("Сначала остановитесь на дороге."); return false; }
            if(!fuel && (car.AtToll || car.TollExitPending || car.AtBorder || car.TollJourney!=null)) {
                ShowResult("Сначала завершите текущую дорожную формальность."); return false;
            }
            if(fuel && !car.CanRefuel) { ShowResult("Бак автомобиля уже полон."); return false; }
            if(money==null) money=GameCurrencies.Load(root);
            var map=world; var origin=car;
            string country=CountryAccess.At(map,origin.X,origin.Y);
            RoadsidePlan plan;
            var manager=new MapManager(root);
            SetBusy(true);
            try {
                var now=tripTime.Now;
                using(var cancel=new System.Threading.CancellationTokenSource())
                    plan=await LoadWithStatus("Ищу открытую заправку с подходящим топливом. Escape отменяет поиск.",_=>Task.Run(()=>
                        RoadsidePlan.Find(map,origin,country,fuel,manager.CountryBySource,now,cancel.Token)),"Помощь на дороге",cancel);
            } catch(OperationCanceledException) { return false; } finally { if(!IsDisposed) SetBusy(false); }
            if(IsDisposed || trip==null) return false;
            if(plan==null) { ShowResult("Подходящая заправка с доступным автомобильным маршрутом не найдена на включённых картах."); return false; }
            string currency=money.CurrencyFor(plan.Country);
            var price=plan.Price(money,FuelMarket,currency,origin.Vehicle.RequiredFuel,fuel);
            double volume=Math.Min(20,origin.Vehicle.TankLiters-origin.FuelLiters);
            int minutes=Math.Max(1,(int)Math.Ceiling(plan.Seconds/60))+10;
            string name=plan.Station.Name=="" ? GameLanguage.Text("АЗС","Fuel station") : plan.Station.Name;
            string message=name+". "+(plan.Meters/1000).ToString("0.##")+" км. Стоимость "+money.DescribeAmount(currency,price)+
                ". Ожидаемое время "+minutes+" мин. "+(fuel ? "Доставка 20 л "+FuelPrices.Name(origin.Vehicle.RequiredFuel)+
                ". В бак поместится "+volume.ToString("0.##")+" л." : "Автомобиль будет доставлен к заправке.");
            if(GameLanguage.Code==GameLanguage.English) {
                string service=fuel ?
                    $"Delivery of 20 liters of {InterfaceText.Translate(FuelPrices.Name(origin.Vehicle.RequiredFuel))}. The tank can take {volume:0.##} liters." :
                    "Your car will be towed to the fuel station.";
                message=$"{name}. {plan.Meters/1000:0.##} km. Cost: {money.DescribeAmount(currency,price)}. Expected wait: {minutes} min. {service}";
            }
            if(fuel && volume<19.995) message+=GameLanguage.Text(
                $" Вы заплатите за все 20 л. Не поместится {20-volume:0.##} л.",
                $" You’ll pay for all 20 liters. {20-volume:0.##} liters won’t fit in the tank.");
            if(PhoneChoose(message,"Подтвердить вызов","Назад")!=0) return false;
            if(!money.Debit(driver,currency,price)) { ShowResult("Недостаточно средств."); return false; }
            using var parked=fuel ? null : sound.Radio.LeaveVehicle();
            double oldFuel=origin.FuelLiters;
            var order=(RewardedWork)driver.TaxiOrder??driver.FoodOrder;
            bool previousPenalty=order?.UsedRelaxedDriving??false;
            Drive arrival=origin;
            try {
                if(fuel) {
                    if(!origin.AddFuel(origin.Vehicle.RequiredFuel,volume)) throw new InvalidOperationException("Не удалось пополнить бак.");
                } else {
                    arrival=origin.TransportTo(map,plan.Route.Roads.Last(),plan.Route.DestinationOffset);
                    if(order!=null && plan.Meters>0 && Realism.IgnoreClosures) order.UsedRelaxedDriving=true;
                }
                CommitParkedTime(tripTime.Now.AddMinutes(minutes),arrival);
            } catch {
                origin.RestoreFuel(oldFuel);
                if(order!=null) order.UsedRelaxedDriving=previousPenalty;
                money.Credit(driver,currency,price);
                throw;
            }
            arrival.AdvanceParkedTime(minutes*60);
            if(!fuel) ArriveAfterTransfer(arrival);
            sound.Play(Cue.PhoneRing);
            if(fuel) sound.Play(Cue.FuelFill,delayMs:1800);
            sound.Play(Cue.Cash,delayMs:fuel ? 3600 : 1800);
            string result=fuel ? GameLanguage.Text($"Звонок службы помощи. Помощь оказана. Долито {volume:0.##} л. ",
                $"Roadside assistance complete. Added {volume:0.##} liters. ")+FuelStatus() :
                GameLanguage.Text("Звонок службы помощи. Эвакуация завершена. Автомобиль у заправки. ",
                    "Towing complete. Your car is at the fuel station. ")+name+".";
            ShowResult(result+GameLanguage.Text(" Списано "," Charged ")+money.DescribeAmount(currency,price)+".");
            if(trip!=null) trip.SetMenu(false);
            return true;
        }
    }
}
