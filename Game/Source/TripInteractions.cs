using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace AudioDrive {
    sealed partial class GameWindow {
        enum InteractionKind { Point,Passenger,Delivery,Home,Rental,Registration,Shoulder,Ferry }
        async void InteractWithPoint() {
            if(car.RidingFerry!=null && FerryInteraction()) return;
            if(car.AtBorder) {
                var borderScreen=trip; borderScreen.SetMenu(true);
                try { ProcessBorder(); } catch(Exception error) { ShowResult("Не удалось пройти контроль. "+error.Message); } finally { if(trip==borderScreen) borderScreen.SetMenu(false); }
                return;
            }
            if(car.AtPermit) {
                var panel=trip; panel.SetMenu(true);
                try {
                    if(ChoiceScreen.Choose(panel,"Для въезда требуется разрешение. Бесплатно, ожидание от 1 до 5 минут.","Запросить разрешение на проезд","Назад")==0) {
                        int minutes=new Random().Next(1,6);
                        string info=AdvanceAtBase(TimeSpan.FromMinutes(minutes));
                        car.ApprovePermit();
                        ShowResult(GameLanguage.Text("Проезд разрешён. Время ожидания в минутах: ","Access granted. Waiting time in minutes: ")+minutes+". "+info);
                    }
                } catch(Exception error) { ShowResult("Не удалось оформить разрешение. "+error.Message); }
                finally { if(trip==panel) panel.SetMenu(false); }
                return;
            }
            if(car.AtToll || car.TollExitPending) {
                var owner=trip;
                owner.SetMenu(true);
                try {
                    if(car.TollExitPending) car.FinishToll();
                    else PayRoadToll();
                }
                catch(Exception error) { ShowResult("Не удалось оплатить проезд. "+error.Message,"Платная дорога"); }
                finally { if(trip==owner) owner.SetMenu(false); }
                return;
            }
            if(car.Speed>0.1) { Say("Остановитесь, чтобы взаимодействовать с точкой.",true,SpeechGroup.Requested); return; }
            bool ferryAvailable=car.FerryOptions().Length!=0;
            if(car.SeatBeltFastened) {
                Say("Отстегните ремень клавишей B, чтобы взаимодействовать с точкой.",true,SpeechGroup.Requested);
                return;
            }
            var screen=trip;
            var driver=TaxiDriver;
            var order=driver==null ? null : driver.TaxiOrder;
            var passenger=TaxiService.Interaction(world,car,order);
            var delivery=driver==null ? null : driver.FoodOrder;
            var foodStop=FoodService.Interaction(world,car,delivery);
            var registrations=NearbyBrandRegistrations(driver);
            bool homeNearby=PermanentBaseNearby();
            var nearbyRentals=NearbyRentals();
            var points=PointInteraction.Nearby(world,car.X,car.Y).Where(point=>point.Level==RoadLinks.Level(car.Lane)).ToArray();
            bool shoulder=car.OnShoulder;
            if(!ferryAvailable && !shoulder && points.Length==0 && passenger==null && foodStop==null && !homeNearby && nearbyRentals.Length==0 && registrations.Length==0) { Say("В пределах 50 метров нет точек, с которыми можно взаимодействовать.",true,SpeechGroup.Requested); return; }
            screen.SetMenu(true);
            string feedback=null;
            bool newMail=false;
            bool keepMenu=false;
            try {
                var options=new List<(string Label,InteractionKind Kind,int Index)>();
                for(int i=0;i<points.Length;i++) {
                    var point=points[i];
                    options.Add((PointInteraction.TypeLabel(point)+". "+point.DisplayName+", "+Math.Round(MapLocation.Distance(point,car.X,car.Y))+GameLanguage.Text(" м"," m")+
                        (string.IsNullOrEmpty(point.Address) ? "" : ", "+point.Address),InteractionKind.Point,i));
                }
                if(passenger!=null) options.Add((order.Action+". "+order.Current.Label,InteractionKind.Passenger,0));
                if(foodStop!=null) options.Add((delivery.Action+". "+delivery.Current.Label,InteractionKind.Delivery,0));
                if(homeNearby) options.Add((GameLanguage.Text("База. ","Home base. ")+tripProfiles.Active.Base.Address,InteractionKind.Home,0));
                for(int i=0;i<nearbyRentals.Length;i++) options.Add((nearbyRentals[i].Label(tripTime.Now),InteractionKind.Rental,i));
                for(int i=0;i<registrations.Length;i++) options.Add((GameLanguage.Text("Продолжить регистрацию. ","Continue registration. ")+registrations[i].Name,InteractionKind.Registration,i));
                if(shoulder) options.Add(("Обочина дороги",InteractionKind.Shoulder,0));
                if(ferryAvailable) options.Add(("Паромная переправа",InteractionKind.Ferry,0));
                int selected=ChoiceScreen.Choose(ActiveScreen,"Взаимодействие с точкой",
                    options.Select(item=>item.Label).Append("Назад").ToArray());
                if(selected<0 || selected>=options.Count) return;
                var (_,kind,index)=options[selected];
                if(kind==InteractionKind.Point) {
                    var point=points[index];
                    int letters=driver==null || driver.Mailbox==null ? 0 : driver.Mailbox.Count;
                    feedback=PointCard(point);
                    newMail=driver!=null && driver.Mailbox!=null && driver.Mailbox.Count>letters;
                }
                else if(kind==InteractionKind.Ferry) FerryInteraction(true);
                else if(kind==InteractionKind.Shoulder) feedback=RestOnShoulder();
                else if(kind==InteractionKind.Home) feedback=UseBase();
                else if(kind==InteractionKind.Rental) feedback=UseBase(nearbyRentals[index]);
                else if(kind==InteractionKind.Registration)
                    feedback=FinishBrandRegistration(driver,registrations[index],out newMail);
                else if(kind==InteractionKind.Delivery) {
                    using var parked=delivery.GovernmentPassenger ? null : sound.Radio.LeaveVehicle();
                    bool delivering=delivery.Collected;
                    if(FoodService.AdvanceWithReceipt(world,car,driver,money,tripTime.Now,SaveTripTime,out var receipt)) {
                        newMail=receipt.NewMail;
                        ClearWorkNavigation();
                        if(delivery.GovernmentPassenger) { sound.Play(Cue.CarDoorOpen); sound.Play(Cue.CarDoorClose,delayMs:1500); }
                        else { sound.Play(Cue.Boot); sound.Play(Cue.ItemMove,delayMs:1500); sound.Play(Cue.BootClose,delayMs:2350); }
                        if(delivering) PlayWorkReward(newMail,3200);
                        if(delivering) feedback=(delivery.GovernmentPassenger ? GameLanguage.Text("Пассажир высажен. Получено ","Passenger dropped off. Received ") : GameLanguage.Text("Заказ доставлен. Получено ","Order delivered. Received "))+receipt.Describe(money,delivery.Currency);
                        else if(PhoneChoose(delivery.GovernmentPassenger ? "Пассажир в машине." : "Заказ получен.","Построить маршрут к получателю","Вернуться к поездке")==0)
                            keepMenu=await RouteToWorkPoint(delivery.Current,delivery.Country,delivery.AppName);
                    } else feedback="Действие с заказом недоступно.";
                }
                else if(kind==InteractionKind.Passenger) {
                    bool dropping=order.OnBoard;
                    if(!dropping && order.Tariff==TaxiTariff.Child && !car.Accessories.Contains(ItemKind.ChildSeat))
                        feedback="Установите детское кресло из инвентаря перед посадкой пассажира.";
                    else if(TaxiService.Complete(world,car,driver,money,SaveTripTime,out var receipt,tripTime.Now)) {
                        ClearWorkNavigation();
                        sound.Play(Cue.CarDoorOpen,0.55f);
                        sound.Play(Cue.CarDoorClose,0.55f,delayMs:1500);
                        if(dropping) {
                            feedback=GameLanguage.Text("Пассажир высажен. Получено ","Passenger dropped off. Received ")+receipt.Describe(money,order.Currency);
                            if(receipt.NewMail) {
                                var rank=TaxiRank.Current(PhoneData.Account(driver,order.Country).Reputation);
                                feedback+=GameLanguage.Text($" Новый ранг: {rank.Name}. Открылся тариф «{rank.Label}».",
                                    $" New rank: {InterfaceText.Translate(rank.Name)}. You’ve unlocked {InterfaceText.Translate(rank.Label)} rides.");
                                newMail=true;
                            }
                            PlayWorkReward(newMail,2600);
                        }
                        else {
                            string pickup=GameLanguage.Text("Пассажир в машине. Опыт за заказ: ","Passenger on board. XP for this job: ")+order.AwardedExperience+".";
                            if(ChoiceScreen.Choose(ActiveScreen,pickup,"Построить маршрут к месту высадки","Вернуться к поездке")==0)
                                keepMenu=await RouteToTaxiPoint(order);
                        }
                    }
                }
            } catch(Exception error) { feedback="Не удалось выполнить действие. "+error.Message; }
            finally {
                try {
                    if(trip==screen && feedback!=null) ShowResult(feedback,"Взаимодействие с точкой");
                    if(trip==screen && newMail) NotifyNewMail();
                } finally { if(trip==screen && !keepMenu) screen.SetMenu(false); }
            }
        }
        string PointCard(Spot point) {
            while(true) {
                string openHours;
                bool available=PointInteraction.Availability(point,tripTime.Now,out openHours)==OpeningState.Open;
                int action=ChoiceScreen.Choose(ActiveScreen,point.DisplayName,GameLanguage.Text("Войти в ","Enter ")+point.DisplayName+(available ? "" : GameLanguage.Text(". Закрыто",". Closed")),GameLanguage.Text("Просмотреть информацию о ","About ")+point.DisplayName,"Назад");
                if(action==0) {
                    if(available) return InteractAt(point);
                    ShowResult(GameLanguage.Text("Точка сейчас недоступна. Часы работы: ","This location is closed. Hours: ")+openHours+".",point.DisplayName);
                } else if(action==1) {
                    var description=GameLanguage.PointDescription(point.Tags);
                    DetailScreen.Show(ActiveScreen,point.DisplayName,new[]{PointInteraction.TypeLabel(point),point.Address,GameLanguage.Text("Часы работы: ","Opening hours: ")+openHours,
                        string.IsNullOrWhiteSpace(description) ? "Описание в OpenStreetMap отсутствует." : description});
                } else return null;
            }
        }
        string ServiceAppearancePoint(Spot point) {
            if(PointInteraction.FuelStation(point)) {
                int action=ChoiceScreen.Choose(ActiveScreen,point.DisplayName,"Заправиться","Привести автомобиль в порядок","Назад");
                if(action==0) return RefuelAt(point);
                if(action!=1) return null;
            }
            return RestoreAppearanceAt(point);
        }
        string RestoreAppearanceAt(Spot point) {
            double previous=car.Appearance;
            double missing=100-previous;
            if(missing<0.000001) return "Внешний вид уже 100 процентов.";
            var elapsed=TimeSpan.FromSeconds(Math.Ceiling(missing*90));
            string country=null,currency=null,priceText="";
            System.Numerics.BigInteger price=0;
            if(point!=null) {
                if(!PointCurrency(point,out country,out currency)) return "По карте не удалось определить валюту услуги.";
                int discount=VisitDiscount(point,SkillKind.Economy);
                price=Skills.Discount(money.Price(country,currency,EconomyCategory.AutoService,(int)Math.Ceiling(missing*PointInteraction.WashPriceCents(point))),discount);
                priceText=GameLanguage.Text(" Стоимость "," Cost: ")+money.DescribeAmount(currency,price)+"."+DiscountLabel(discount);
            }
            string prompt=car.AppearanceStatus+GameLanguage.Text(" Восстановление до 100 процентов займёт "," Restoring exterior condition to 100 percent will take ")+
                (int)elapsed.TotalMinutes+GameLanguage.Text(" мин. "," min. ")+elapsed.Seconds+GameLanguage.Text(" сек."," sec.")+priceText;
            if(ChoiceScreen.Choose(ActiveScreen,prompt,"Назад","Восстановить внешний вид")==1) {
                var wallet=point==null ? null : PointWallet(country);
                if(wallet!=null && !money.Debit(wallet,currency,price)) return GameLanguage.Text("Недостаточно средств.","Insufficient funds.")+priceText;
                car.RestoreAppearance(100);
                try { AdvanceAtBase(elapsed); }
                catch {
                    car.RestoreAppearance(previous);
                    if(wallet!=null) money.Credit(wallet,currency,price);
                    throw;
                }
                sound.Play(point==null ? Cue.Wipe : Cue.Wash);
                if(point!=null) sound.Play(Cue.Cash,delayMs:800);
                return GameLanguage.Text("Внешний вид восстановлен до 100 процентов.","Your car’s exterior condition is back to 100%.")+priceText;
            }
            return null;
        }
        string ExchangeAt(Spot point) {
            var driver=TaxiDriver;
            if(driver==null) return "Обмен валют доступен персонажу.";
            var available=money.Codes.Where(code=>money.Balance(driver,code)>0).ToArray();
            if(available.Length==0) return "В кошельке нет средств.";
            int mode=ChoiceScreen.Choose(ActiveScreen,"Обмен валют","Указать сумму списания","Указать сумму получения","Назад");
            if(mode<0 || mode>1) return null;
            int source=ChoiceScreen.Choose(ActiveScreen,"Валюта списания",available.Select(code=>money.CurrencyLabel(code)+". "+money.DescribeAmount(code,money.Balance(driver,code))).Concat(new[]{"Назад"}).ToArray());
            if(source<0 || source>=available.Length) return null;
            string from=available[source];
            var targets=money.Codes.Where(code=>code!=from).ToArray();
            int target=ChoiceScreen.Choose(ActiveScreen,"Валюта получения",targets.Select(money.CurrencyLabel).Concat(new[]{"Назад"}).ToArray());
            if(target<0 || target>=targets.Length) return null;
            string to=targets[target], codeForInput=mode==0 ? from : to;
            string value;
            using(var dialog=new Form {Text=Program.GameName,AccessibleRole=AccessibleRole.Window,Width=500,Height=130,StartPosition=FormStartPosition.CenterParent})
            using(var input=new TextBox {Dock=DockStyle.Top,AccessibleName=GameLanguage.Text("Введите сумму в ","Enter amount in ")+codeForInput})
            using(var ok=new Button {Text=GameLanguage.Text("Продолжить","Continue"),Dock=DockStyle.Bottom,DialogResult=DialogResult.OK}) {
                dialog.Controls.Add(input); dialog.Controls.Add(ok); dialog.AcceptButton=ok;
                dialog.KeyPreview=true;
                dialog.KeyDown+=(sender,key)=>{
                    if(key.KeyCode==Keys.Escape) { key.SuppressKeyPress=true; dialog.DialogResult=DialogResult.Cancel; }
                };
                dialog.ActiveControl=input;
                if(dialog.ShowDialog(ActiveScreen)!=DialogResult.OK) return null;
                value=input.Text.Trim();
            }
            System.Numerics.BigInteger amount;
            if(!money.TryAmount(codeForInput,value,out amount,exact:true) || amount<=0) return "Некорректная сумма.";
            var debit=mode==0 ? amount : money.RequiredMinor(amount,from,to);
            var credit=mode==0 ? money.ConvertMinor(amount,from,to) : amount;
            if(credit<=0 || debit<=0) return "Сумма слишком мала для обмена.";
            string quote=GameLanguage.Text("Списать ","Debit ")+money.DescribeAmount(from,debit)+GameLanguage.Text(". Получить ",". Receive ")+money.DescribeAmount(to,credit)+".";
            if(ChoiceScreen.Choose(ActiveScreen,quote,"Назад","Подтвердить обмен")!=1) return null;
            if(!money.ExchangeQuoted(driver,from,to,debit,credit,SaveTripTime)) return "Недостаточно средств.";
            sound.Play(Cue.Atm); sound.Play(Cue.MoneyReceived,delayMs:1000);
            return GameLanguage.Text("Обмен выполнен. ","Exchange complete. ")+quote;
        }
        string RefuelAt(Spot station) {
            if(!car.CanRefuel) return "Бак уже полон.";
            string country,code;
            if(!PointCurrency(station,out country,out code)) return "По карте не удалось определить страну и валюту заправки.";
            int discount=VisitDiscount(station,SkillKind.Trade);
            var fuel=ChooseFuel(station,country,code,discount);
            if(!fuel.HasValue) return null;
            if(!FuelPrices.Compatible(car.Vehicle.RequiredFuel,fuel.Value)) return "Этот вид топлива не подходит автомобилю.";
            double volume=ChooseFuelVolume(car.Vehicle.TankLiters-car.FuelLiters,"Заправить до полного бака");
            if(volume<=0) return null;
            var price=Skills.Discount(FuelMarket.Cost(money,country,code,fuel.Value,volume),discount);
            string amount=money.DescribeAmount(code,price);
            if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Заправить ","Refuel with ")+volume.ToString("0.##")+GameLanguage.Text(" л "," liters of ")+FuelPrices.Name(fuel.Value)+GameLanguage.Text(". Стоимость ",". Cost: ")+amount+"."+DiscountLabel(discount),"Оплатить","Назад")!=0) return null;
            var driver=PointWallet(country);
            if(!money.Debit(driver,code,price)) return GameLanguage.Text("Недостаточно средств в валюте ","Insufficient funds in currency ")+code+GameLanguage.Text(". Стоимость ",". Cost: ")+amount+".";
            double previousFuel=car.FuelLiters;
            if(!car.AddFuel(fuel.Value,volume)) { money.Credit(driver,code,price); return "Заправка недоступна."; }
            try { SaveTripTime(); }
            catch { car.RestoreFuel(previousFuel); money.Credit(driver,code,price); throw; }
            sound.Play(Cue.FuelFill);
            sound.Play(Cue.Cash,delayMs:1800);
            return GameLanguage.Text("Заправлено ","Refueled ")+volume.ToString("0.##")+GameLanguage.Text(" л. Списано "," liters. Charged ")+amount+". "+FuelStatus();
        }
        string EatAt(Spot venue) {
            string country,code;
            if(!PointCurrency(venue,out country,out code)) return "По карте не удалось определить страну и валюту заведения.";
            int discount=VisitDiscount(venue,SkillKind.Economy);
            var price=Skills.Discount(money.Price(country,code,EconomyCategory.Restaurant,PointInteraction.MealPriceCents(venue.Tags)),discount);
            string amount=money.DescribeAmount(code,price);
            if(ChoiceScreen.Choose(ActiveScreen,venue.DisplayName,GameLanguage.Text("Поесть за ","Eat for ")+amount+". "+
                PointInteraction.MealMinutes+GameLanguage.Text(" минут игрового времени."," minutes of game time.")+DiscountLabel(discount),"Назад")!=0)
                return null;
            var driver=PointWallet(country);
            var previous=driver.CurrentNeeds;
            if(!PointInteraction.BuyMeal(money,driver,code,price,tripTime.Now,time=>CommitParkedTime(time,car,NeedsActivity.Eating)))
                return GameLanguage.Text("Недостаточно средств в валюте ","Insufficient funds in currency ")+code+GameLanguage.Text(". Стоимость ",". Cost: ")+amount+".";
            car.AdvanceParkedTime(TimeSpan.FromMinutes(PointInteraction.MealMinutes).TotalSeconds);
            sound.Play(Cue.Eat); sound.Play(Cue.Drink,delayMs:1700); sound.Play(Cue.Cash,delayMs:3800);
            string result=GameLanguage.Text($"Приём пищи завершён. Списано {amount}. Прошло {PointInteraction.MealMinutes} минут.",
                $"Meal finished. You paid {amount}. Time elapsed: {PointInteraction.MealMinutes} minutes.");
            return tripProfiles==null ? result :
                (result+GameLanguage.Text(" Голод и жажда утолены. "," Hunger and thirst satisfied. ")+driver.CurrentNeeds.WarningsSince(previous)).TrimEnd();
        }
        bool PointCurrency(Spot point,out string country,out string code) {
            if(money==null) money=GameCurrencies.Load(root);
            country=trainingTrip ? "US" : CountryAccess.At(world,point.X,point.Y);
            if(money.TryCurrencyFor(country,out code)) return true;
            country=MapLocation.Tag(point.Tags,"addr:country");
            if(money.TryCurrencyFor(country,out code)) return true;
            country=new MapManager(root).CountryBySource(point.MapSource);
            return money.TryCurrencyFor(country,out code);
        }
        DriverProfile PointWallet(string country) {
            var driver=tripProfiles==null ? sessionWallet : tripProfiles.Active;
            if(driver==null) {
                sessionWallet=driver=new DriverProfile {Country=country};
                money.GrantStartingMoney(driver);
            }
            return driver;
        }
    }
}
