using System;
using System.Linq;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed partial class GameWindow {
        bool BaseNearby() {
            var driver=tripProfiles==null ? null : tripProfiles.Active;
            if(driver==null || driver.Base==null || world.Location==null) return false;
            var point=world.Location.Point(driver.Base.Latitude,driver.Base.Longitude);
            return MapLocation.Distance(point,car.X,car.Y)<=PointInteraction.Radius;
        }
        string UseBase() {
            if(!BaseNearby() || car.Speed>0.1) return "Чтобы воспользоваться базой, остановитесь рядом.";
            while(true) {
                int area=ChoiceScreen.Choose(ActiveScreen,"База","Жильё","Гараж","Назад");
                if(area==0) {
                    if(ChoiceScreen.Choose(ActiveScreen,"Жильё","Спать 8 часов","Назад")!=0) continue;
                    string warning=AdvanceAtBase(TimeSpan.FromHours(8),NeedsActivity.Sleeping);
                    return ("Вы поспали 8 часов. "+FormatTime(tripTime.Now)+" "+warning).TrimEnd();
                }
                if(area==1) {
                    if(ChoiceScreen.Choose(ActiveScreen,"Гараж","Осмотреть автомобиль. 15 минут","Назад")!=0) continue;
                    string warning=AdvanceAtBase(TimeSpan.FromMinutes(15));
                    return ("Осмотр завершён. С автомобилем всё в порядке. Прошло 15 минут. "+warning).TrimEnd();
                }
                return null;
            }
        }
        string AdvanceAtBase(TimeSpan elapsed,NeedsActivity activity=NeedsActivity.Awake) {
            var driver=tripProfiles.Active;
            var previous=driver.CurrentNeeds;
            CommitParkedTime(tripTime.Now.Add(elapsed),car,activity);
            car.AdvanceParkedTime(elapsed.TotalSeconds);
            return driver.CurrentNeeds.WarningsSince(previous);
        }
        void CommitParkedTime(DateTimeOffset time,Drive vehicle,NeedsActivity activity=NeedsActivity.Awake) {
            var driver=tripProfiles==null ? null : tripProfiles.Active;
            if(driver!=null) {
                var before=driver.VehiclePosition;
                string oldTime=driver.GameTime;
                var oldNeeds=driver.CurrentNeeds;
                driver.VehiclePosition=ParkedVehicle.Capture(world,vehicle);
                driver.GameTime=GameClock.Stamp(time);
                driver.Needs=oldNeeds.After(time-tripTime.Now,driver.Gender,activity);
                try { tripProfiles.Save(root); }
                catch { driver.GameTime=oldTime; driver.VehiclePosition=before; driver.Needs=oldNeeds; throw; }
            }
            tripTime.JumpTo(time);
            clockSaveElapsed=0;
        }
        async Task ReturnToBase() {
            if(tripProfiles==null || trip==null) return;
            var driver=tripProfiles.Active;
            if(driver.Base==null) { SpeakStatus("Сначала выберите адрес базы."); return; }
            if(ChoiceScreen.Choose(ActiveScreen,"Вернуться на базу? Будут израсходованы топливо и игровое время.",
                "Отмена","Вернуться на базу")==1) {
                var map=world;
                var origin=car;
                BaseTransfer transfer;
                SetBusy(true);
                try {
                    transfer=await LoadWithStatus("Рассчитываю поездку до базы.",_=>Task.Run(()=>{
                        var address=DriverProfiles.FindBase(map,driver);
                        return address==null ? new BaseTransfer {Error="Адрес базы недоступен на включённых картах."} :
                            BaseTransfer.Plan(map,origin,address);
                    }),"Возврат на базу");
                } catch(Exception error) {
                    transfer=new BaseTransfer {Error="Не удалось рассчитать поездку. "+error.Message};
                } finally { if(!IsDisposed) SetBusy(false); }
                if(IsDisposed || trip==null) return;
                if(transfer.Error!=null) { SpeakStatus(transfer.Error,SpeechGroup.Requested); return; }
                var previousNeeds=driver.CurrentNeeds;
                try { CommitParkedTime(tripTime.Now.AddSeconds(transfer.Seconds),transfer.Arrival); }
                catch(Exception error) { SpeakStatus("Не удалось сохранить возврат на базу. "+error.Message,SpeechGroup.Requested); return; }
                if(car.SeatBeltFastened) transfer.Arrival.ToggleSeatBelt();
                car=transfer.Arrival;
                car.SettleToll=SettleRoadToll;
                tripCountry=CountryAccess.At(world,car.X,car.Y);
                countryTravel=car.Travel; countryClock=0;
                workNavigation=null; lastNotice=null; routeNotice=false; pendingExitNotice=null; lastGuidedTurn=-1;
                edgeNotice=forkNotice=barrierNotice=specialStopNotice=atEnd=false;
                journey=new JourneyAnnouncements(world,car);
                speedWarnings=new SpeedWarnings();
                speedWarnings.Update(car.SpeedLimit,0,0,false);
                environment=new EnvironmentDirector(); environmentClock=0;
                ShowResult(("Вы вернулись на базу. Расстояние "+Math.Round(transfer.Meters)+" м. Прошло "+
                    Math.Round(transfer.Seconds)+" секунд. Израсходовано "+transfer.Liters.ToString("0.00")+" л. "+
                    driver.CurrentNeeds.WarningsSince(previousNeeds)).TrimEnd(),"Возврат на базу");
                trip.SetMenu(false);
            }
        }
    }
    sealed class ParkedVehicle {
        public double Latitude {get;set;}
        public double Longitude {get;set;}
        public long WayId {get;set;}
        public double Direction {get;set;}
        public int Level {get;set;}
        public double Lateral {get;set;}
        public double Fuel {get;set;}
        public string PaidTollKey {get;set;}
        public TollJourney TollJourney {get;set;}

        internal static ParkedVehicle Capture(World world,Drive car) {
            var road=car.Lane;
            var start=road.Back.To;
            double fraction=car.Offset/road.Length;
            var geo=world.Location.Geographic(start.X+(road.To.X-start.X)*fraction,start.Y+(road.To.Y-start.Y)*fraction);
            return new ParkedVehicle {Latitude=geo.Item1,Longitude=geo.Item2,WayId=road.WayId,Direction=road.Angle,
                Level=RoadLinks.Level(road),Lateral=car.Lateral,Fuel=car.FuelLiters,PaidTollKey=car.PaidTollKey,
                TollJourney=car.TollJourney==null ? null : car.TollJourney.Copy()};
        }
        internal Drive Restore(World world) {
            if(world.Location==null || !(Math.Abs(Latitude)<=90) || !(Math.Abs(Longitude)<=180) ||
                !(Fuel>=0) || double.IsInfinity(Fuel) || double.IsNaN(Lateral) || double.IsInfinity(Lateral) ||
                double.IsNaN(Direction) || double.IsInfinity(Direction)) return null;
            var point=world.Location.Point(Latitude,Longitude);
            Road best=null;
            double bestScore=double.PositiveInfinity,bestOffset=0;
            foreach(var start in world.Junctions) foreach(var edge in start.Roads) {
                if(!edge.Allowed || RoadLinks.Level(edge)!=Level) continue;
                double dx=edge.To.X-start.X,dy=edge.To.Y-start.Y,x=point.X-start.X,y=point.Y-start.Y;
                if(Math.Abs(x-Math.Max(Math.Min(0,dx),Math.Min(Math.Max(0,dx),x)))>35 ||
                    Math.Abs(y-Math.Max(Math.Min(0,dy),Math.Min(Math.Max(0,dy),y)))>35) continue;
                double offset=Math.Max(0,Math.Min(edge.Length,(x*dx+y*dy)/edge.Length));
                double fraction=offset/edge.Length;
                double distance=Math.Sqrt(Math.Pow(x-dx*fraction,2)+Math.Pow(y-dy*fraction,2));
                if(distance>35) continue;
                double score=distance+(edge.WayId==WayId ? 0 : 5)+Math.Abs(Drive.Angle(edge.Angle-Direction))*3;
                if(score>=bestScore) continue;
                bestScore=score; best=edge; bestOffset=offset;
            }
            if(best==null) return null;
            var car=new Drive(world,engineRunning:false);
            car.RestoreParked(best,bestOffset,Lateral,Fuel);
            car.PaidTollKey=PaidTollKey;
            car.TollJourney=TollJourney==null ? null : TollJourney.Copy();
            return car;
        }
    }

    sealed class BaseTransfer {
        internal Drive Arrival;
        internal double Seconds,Liters,Meters;
        internal string Error;
        internal static BaseTransfer Plan(World world,Drive origin,Spot address) {
            if(origin.TollJourney!=null) return new BaseTransfer {Error="Для мгновенного возврата сначала завершите проезд по платной дороге."};
            var car=new Drive(world,engineRunning:true,vehicle:origin.Vehicle);
            car.RestoreParked(origin.Lane,origin.Offset,origin.Lateral,origin.FuelLiters);
            car.CopyTransferContext(origin);
            bool alreadyThere=MapLocation.Distance(address,origin.X,origin.Y)<=PointInteraction.Radius &&
                RoadLinks.Level(origin.Lane)==address.Level;
            if(alreadyThere) return new BaseTransfer {Error="Автомобиль уже находится у базы."};
            var route=RoutePlan.Build(world,car.Lane,car.Offset,address,car.Turns,car.PhysicalLane,avoidTolls:true);
            if(route==null) return new BaseTransfer {Error="До базы нет доступного бесплатного маршрута. Постройте маршрут в навигаторе, чтобы оплатить проезд в поездке."};
            if(car.OutOfFuel) return new BaseTransfer {Error="Недостаточно топлива, чтобы вернуться на базу."};
            car.SetRoute(route);
            string error=car.EnableAutopilot();
            if(error!=null) return new BaseTransfer {Error=error};
            const double step=0.06;
            double elapsed=0;
            double limit=600+route.Roads.Sum(edge=>edge.Length)*2;
            while(car.AutopilotActive && elapsed<limit) {
                car.Tick(step,false,false,false);
                if(car.AtToll) return new BaseTransfer {Error="Для проезда до базы требуется оплатить дорогу в обычной поездке."};
                elapsed+=step;
            }
            if(!car.Arrived) return new BaseTransfer {Error=car.OutOfFuel ?
                "Недостаточно топлива, чтобы вернуться на базу." : "Не удалось завершить поездку до базы. "+(car.AutopilotNotice??"")};
            var result=new BaseTransfer {Arrival=car,Seconds=elapsed,Liters=origin.FuelLiters-car.FuelLiters,Meters=car.Travel};
            car.ParkAfterTransfer(origin);
            return result;
        }
    }

    sealed partial class Drive {
        internal void RestoreParked(Road road,double offset,double lateral,double fuel) {
            SetStart(road,offset);
            Lateral=Math.Max(-road.HalfWidth-4,Math.Min(road.HalfWidth+4,lateral));
            selectedLane=road.Rules.LaneAt(Lateral,road.HalfWidth);
            fuelLiters=Math.Max(0,Math.Min(Vehicle.TankLiters,fuel));
        }
        internal void CopyTransferContext(Drive source) {
            Turns=source.Turns;
            gateClock=source.gateClock;
            RoadControls.CopyClock(source.RoadControls);
        }
        internal void ParkAfterTransfer(Drive origin) {
            Travel+=origin.Travel;
            FuelUsed+=origin.FuelUsed;
            Speed=0;
            SetRoute(null);
            StopEngine();
        }
        internal void RestoreFuel(double liters) { fuelLiters=liters; }
        internal void AdvanceParkedTime(double seconds) {
            gateClock+=seconds;
            RoadControls.AdvanceClock(seconds);
        }
    }
}
