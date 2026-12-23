using System;
using System.Linq;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed partial class GameWindow {
        bool BaseNearby() { return PermanentBaseNearby() || NearbyRentals().Length>0 || reclaimRental && storageRental!=null; }
        bool PermanentBaseNearby() {
            var driver=tripProfiles==null ? null : tripProfiles.Active;
            if(driver==null || driver.Base==null || world.Location==null) return false;
            var point=world.Location.Point(driver.Base.Latitude,driver.Base.Longitude);
            return MapLocation.Distance(point,car.X,car.Y)<=PointInteraction.Radius;
        }
        string UseBase(RentalBase rental=null) {
            if((rental==null ? !PermanentBaseNearby() : !NearbyRentals().Contains(rental)) || car.Speed>0.1) return "Чтобы воспользоваться базой, остановитесь рядом.";
            while(true) {
                int area=ChoiceScreen.Choose(ActiveScreen,rental==null ? "Постоянная база" : rental.Label(tripTime.Now),rental==null ? new[]{"Жильё","Гараж","Покинуть базу"} : new[]{"Жильё","Покинуть базу"});
                if(area==0) {
                    sound.Play(Cue.HomeDoor);
                    sound.Indoor=IndoorSound.Home; storageRental=rental;
                    try {
                        while(true) {
                            int home=ChoiceScreen.Choose(ActiveScreen,"Жильё","Спать 8 часов","Хранилище","Назад");
                            if(home==1) { ShowBaseStorage(); continue; }
                            if(home!=0) break;
                            if(rental!=null && tripTime.Now.AddHours(8)>rental.Expires) { ShowResult("До окончания аренды осталось меньше восьми часов."); continue; }
                            string warning=AdvanceAtBase(TimeSpan.FromHours(8),NeedsActivity.Sleeping);
                            sound.Play(Cue.Yawn);
                            ShowResult(("Вы поспали 8 часов. "+FormatTime(tripTime.Now)+" "+warning).TrimEnd(),"Жильё");
                            if(rental!=null && !rental.Active(tripTime.Now)) return "Срок аренды завершён.";
                        }
                    } finally { sound.Indoor=IndoorSound.None; storageRental=null; }
                    continue;
                }
                if(area==1 && rental==null) {
                    sound.Play(Cue.GarageDoor);
                    sound.Indoor=IndoorSound.Garage;
                    try {
                        while(true) {
                            int action=ChoiceScreen.Choose(ActiveScreen,"Гараж. "+car.AppearanceStatus,
                                "Осмотреть автомобиль. 15 минут","Привести автомобиль в порядок","Назад");
                            if(action==0) {
                                string warning=AdvanceAtBase(TimeSpan.FromMinutes(15));
                                sound.Play(Cue.Boot);
                                sound.Play(Cue.BootClose,delayMs:1800);
                                ShowResult(("Осмотр завершён. С автомобилем всё в порядке. Прошло 15 минут. "+warning).TrimEnd(),"Гараж");
                            } else if(action==1) {
                                string result=RestoreAppearanceAt(null);
                                if(result!=null) ShowResult(result,"Гараж");
                            } else break;
                        }
                    } finally { sound.Indoor=IndoorSound.None; storageRental=null; }
                    continue;
                }
                sound.Play(Cue.CarDoorOpen); sound.Play(Cue.CarDoorClose,delayMs:1400);
                return null;
            }
        }
        void ShowBaseStorage() {
            while(true) {
                int choice=ChoiceScreen.Choose(ActiveScreen,"Хранилище","Предметы в хранилище","Инвентарь","Назад");
                if(choice<0 || choice==2) return;
                ShowInventory(choice==0);
            }
        }
        string AdvanceAtBase(TimeSpan elapsed,NeedsActivity activity=NeedsActivity.Awake) {
            var driver=tripProfiles==null ? null : tripProfiles.Active;
            var previous=driver==null ? null : driver.CurrentNeeds;
            CommitParkedTime(tripTime.Now.Add(elapsed),car,activity);
            car.AdvanceParkedTime(elapsed.TotalSeconds);
            return driver==null ? "" : driver.CurrentNeeds.WarningsSince(previous);
        }
        void CommitParkedTime(DateTimeOffset time,Drive vehicle,NeedsActivity activity=NeedsActivity.Awake,DriverProfile needsSkills=null) {
            var driver=tripProfiles==null ? null : tripProfiles.Active;
            if(driver!=null) {
                var before=driver.VehiclePosition;
                string oldTime=driver.GameTime;
                var oldNeeds=driver.CurrentNeeds;
                driver.VehiclePosition=ParkedVehicle.Capture(world,vehicle);
                driver.GameTime=GameClock.Stamp(time);
                driver.Needs=oldNeeds.After(time-tripTime.Now,driver.Gender,activity,needsSkills??driver);
                try { tripProfiles.Save(root); }
                catch { driver.GameTime=oldTime; driver.VehiclePosition=before; driver.Needs=oldNeeds; throw; }
                PlayNeedsChange(oldNeeds,driver.Needs);
            }
            tripTime.JumpTo(time);
            clockSaveElapsed=0;
            if(vehicle==car) CheckAlarm();
        }
        async Task ReturnToBase() {
            if(tripProfiles==null || trip==null) return;
            var driver=tripProfiles.Active;
            var rented=driver.Rentals.Where(r=>r.Reserved(tripTime.Now)).ToArray();
            var labels=(driver.Base==null ? new string[0] : new[]{"Постоянная база. "+driver.Base.Address}).Concat(rented.Select(r=>r.Label(tripTime.Now))).ToArray();
            if(labels.Length==0) { SpeakStatus("Нет доступных баз."); return; }
            int selected=labels.Length==1 ? 0 : ChoiceScreen.Choose(ActiveScreen,"Выберите базу",labels.Concat(new[]{"Назад"}).ToArray());
            if(selected<0 || selected>=labels.Length) return;
            var rental=driver.Base!=null && selected==0 ? null : rented[selected-(driver.Base==null ? 0 : 1)];
            if(ChoiceScreen.Choose(ActiveScreen,"Вернуться на базу? Будут израсходованы топливо и игровое время.",
                "Отмена","Вернуться на базу")==1) {
                var map=world;
                var origin=car;
                BaseTransfer transfer;
                SetBusy(true);
                try {
                    transfer=await LoadWithStatus("Рассчитываю поездку до базы.",_=>Task.Run(()=>{
                        var address=rental==null ? DriverProfiles.FindBase(map,driver) : rental.Resolve(map);
                        return address==null ? new BaseTransfer {Error="Адрес базы недоступен на включённых картах."} :
                            BaseTransfer.Plan(map,origin,address);
                    }),"Возврат на базу");
                } catch(Exception error) {
                    transfer=new BaseTransfer {Error="Не удалось рассчитать поездку. "+error.Message};
                } finally { if(!IsDisposed) SetBusy(false); }
                if(IsDisposed || trip==null) return;
                if(transfer.Error!=null) { SpeakStatus(transfer.Error,SpeechGroup.Requested); return; }
                if(rental!=null && !rental.Active(tripTime.Now.AddSeconds(transfer.Seconds))) { SpeakStatus("В момент прибытия аренда не будет действовать.",SpeechGroup.Requested); return; }
                var previousNeeds=driver.CurrentNeeds;
                try { CommitParkedTime(tripTime.Now.AddSeconds(transfer.Seconds),transfer.Arrival); }
                catch(Exception error) { SpeakStatus("Не удалось сохранить возврат на базу. "+error.Message,SpeechGroup.Requested); return; }
                if(car.SeatBeltFastened) transfer.Arrival.ToggleSeatBelt();
                car=transfer.Arrival;
                CheckAlarm();
                car.SettleToll=SettleRoadToll;
                tripCountry=CountryAccess.At(world,car.X,car.Y);
                countryClock=0;
                workNavigation=null; lastNotice=null; routeNotice=false; pendingExitNotice=null; lastGuidedTurn=-1;
                edgeNotice=forkNotice=barrierNotice=specialStopNotice=atEnd=false;
                journey=new JourneyAnnouncements(world,car);
                speedWarnings=new SpeedWarnings();
                speedWarnings.Update(car.SpeedLimit,0,0,false);
                environment=new EnvironmentDirector(); environmentClock=0;
                ShowResult(("Вы вернулись на базу. Расстояние "+Math.Round(transfer.Meters)+" м. Прошло "+
                    Math.Round(transfer.Seconds)+" секунд. Израсходовано "+transfer.Liters.ToString("0.00")+" л. "+
                    driver.CurrentNeeds.WarningsSince(previousNeeds)).TrimEnd(),"Возврат на базу");
                try { UseBase(rental); }
                catch(Exception error) { ShowResult("Не удалось выполнить действие на базе. "+error.Message); }
                finally { if(trip!=null) trip.SetMenu(false); }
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
        public double? Appearance {get;set;}
        public System.Collections.Generic.List<ItemKind> Accessories {get;set;}
        public string PaidTollKey {get;set;}
        public long? FerryWay {get;set;}
        public double FerrySeconds {get;set;}
        public double FerryTargetLatitude {get;set;}
        public double FerryTargetLongitude {get;set;}
        public TollJourney TollJourney {get;set;}

        internal static ParkedVehicle Capture(World world,Drive car) {
            var road=car.Lane;
            var start=road.Back.To;
            double fraction=car.Offset/road.Length;
            var geo=world.Location.Geographic(start.X+(road.To.X-start.X)*fraction,start.Y+(road.To.Y-start.Y)*fraction);
            var ferry=car.RidingFerry;
            var target=ferry==null ? Tuple.Create(0d,0d) : world.Location.Geographic(ferry.To.X,ferry.To.Y);
            return new ParkedVehicle {FerryWay=ferry==null ? (long?)null : ferry.WayId,FerrySeconds=car.FerryRemaining,FerryTargetLatitude=target.Item1,FerryTargetLongitude=target.Item2,Latitude=geo.Item1,Longitude=geo.Item2,WayId=road.WayId,Direction=road.Angle,
                Level=RoadLinks.Level(road),Lateral=car.Lateral,Fuel=car.FuelLiters,Appearance=car.Appearance,Accessories=car.Accessories.ToList(),PaidTollKey=car.PaidTollKey,
                TollJourney=car.TollJourney==null ? null : car.TollJourney.Copy()};
        }
        internal Drive Restore(World world) {
            if(world.Location==null || !(Math.Abs(Latitude)<=90) || !(Math.Abs(Longitude)<=180) ||
                !(Fuel>=0) || double.IsInfinity(Fuel) || double.IsNaN(Lateral) || double.IsInfinity(Lateral) ||
                double.IsNaN(Direction) || double.IsInfinity(Direction)) return null;
            var point=world.Location.Point(Latitude,Longitude);
            Road best=null;
            double bestScore=double.PositiveInfinity,bestOffset=0;
            foreach(var start in world.RoadsNear(point.X,point.Y,35)) foreach(var edge in start.Roads) {
                if(edge.Ferry!=null || !edge.Allowed || RoadLinks.Level(edge)!=Level) continue;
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
            car.RestoreAppearance(Appearance??100);
            if(Accessories!=null) car.Accessories.AddRange(Accessories.Where(InventoryRules.Accessory).Distinct());
            car.PaidTollKey=PaidTollKey;
            car.TollJourney=TollJourney==null ? null : TollJourney.Copy();
            if(FerryWay.HasValue && FerrySeconds>0) {
                var target=world.Location.Point(FerryTargetLatitude,FerryTargetLongitude);
                var ferry=car.FerryOptions().FirstOrDefault(r=>r.WayId==FerryWay.Value && MapLocation.Distance(r.To,target.X,target.Y)<50);
                if(ferry==null || !car.BeginFerry(ferry,FerrySeconds)) return null;
            }
            return car;
        }
    }

    sealed class BaseTransfer {
        internal Drive Arrival;
        internal double Seconds,Liters,Meters;
        internal string Error;
        internal static BaseTransfer Plan(World world,Drive origin,Spot address) {
            if(origin.RidingFerry!=null) return new BaseTransfer {Error="Дождитесь окончания паромной переправы."};
            if(origin.TollJourney!=null) return new BaseTransfer {Error="Для мгновенного возврата сначала завершите проезд по платной дороге."};
            var car=new Drive(world,engineRunning:true,vehicle:origin.Vehicle);
            car.RestoreParked(origin.Lane,origin.Offset,origin.Lateral,origin.FuelLiters);
            car.CopyTransferContext(origin);
            car.EnableBorders(world);
            car.RestoreAppearance(origin.Appearance);
            car.Accessories.AddRange(origin.Accessories);
            bool alreadyThere=MapLocation.Distance(address,origin.X,origin.Y)<=PointInteraction.Radius &&
                RoadLinks.Level(origin.Lane)==address.Level;
            if(alreadyThere) return new BaseTransfer {Error="Автомобиль уже находится у базы."};
            var route=RoutePlan.Build(world,car.Lane,car.Offset,address,car.Turns,car.PhysicalLane,avoidTolls:true,avoidFerries:true);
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
                if(car.FerryOptions().Length>0 && car.Route!=null && car.Route.Roads.Any(r=>r.Ferry!=null)) return new BaseTransfer {Error="Для возвращения на базу необходимо пройти паромную переправу в обычной поездке."};
                if(car.AtBorder) return new BaseTransfer {Error="Для возвращения на базу необходимо пройти пограничный контроль в обычной поездке."};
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
        double appearance=100;
        internal double Appearance { get { return appearance; } }
        internal string AppearanceStatus { get { return "Внешний вид: "+Math.Floor(Appearance+1e-8)+" процентов."; } }
        internal void RestoreAppearance(double value) {
            appearance=double.IsNaN(value) ? 100 : Math.Max(0,Math.Min(100,value));
        }
        internal static int AppearanceReputation(int reward,double appearance) {
            int percent=appearance<15 ? 50 : appearance<30 ? 75 : 100;
            return (reward*percent+50)/100;
        }
        void RecordMovement(double meters) {
            Travel+=meters;
            var surface=AudioMix.Classify(Lane.Surface);
            int dirt=surface==RoadSound.Dirt ? 3 : surface==RoadSound.Gravel ? 2 : 1;
            RestoreAppearance(Appearance-meters*dirt/25000.0*Skills.Factor(SkillDriver,SkillKind.CarCare,5));
        }
        internal void RestoreParked(Road road,double offset,double lateral,double fuel) {
            SetStart(road,offset);
            Lateral=Math.Max(-road.HalfWidth-4,Math.Min(road.HalfWidth+4,lateral));
            selectedLane=road.Rules.LaneAt(Lateral,road.HalfWidth);
            KeepOwnSide(road);
            fuelLiters=Math.Max(0,Math.Min(Vehicle.TankLiters,fuel));
        }
        internal void CopyTransferContext(Drive source) {
            SkillDriver=source.SkillDriver;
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
