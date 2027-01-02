using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed partial class GameWindow {
        static string GovernmentDescription(string country) {
            if(GameLanguage.Code==GameLanguage.English)
                return $"Government app for {InterfaceText.Translate(country)}. View your profile, check your reputation with the government, and find public service jobs. You can register for free while you are in the country.";
            return "Государственное приложение страны "+country+". Позволяет просмотреть личный профиль, государственную репутацию и выполнять общественно полезные заказы. Регистрация бесплатна на территории страны.";
        }
        internal static string GovernmentPickupCost(FoodOrder order,GameCurrencies money,FuelPrices prices,VehicleProfile vehicle) {
            if(order.PickupMeters<=0) return "";
            double liters=order.PickupMeters*vehicle.CombinedConsumption/100000.0;
            var cost=money.DescribeAmount(order.Currency,prices.Cost(money,order.Country,order.Currency,vehicle.RequiredFuel,liters));
            return GameLanguage.Text(
                $" Путь до места получения заказа не компенсируется. Примерный расход на этот участок: {liters:0.###} л, около {cost}.",
                $" Fuel for the drive to the pickup isn’t reimbursed. Estimated fuel use for that leg: {liters:0.###} L, about {cost}.");
        }
        async Task<bool> ShowGovernmentCard(DriverProfile driver,KeyValuePair<string,string> country) {
            string code=country.Key,name=Government.Name(code);
            while(true) {
                bool installed=Government.Account(driver,code)!=null;
                if(ChooseApp(name,GovernmentDescription(country.Value),1,0,installed ? "Открыть" : "Установить","О приложении","Назад")!=0) return false;
                if(installed) return await ShowGovernment(driver,country);
                driver.GovApps.Add(code,new TaxiAccount());
                try { SaveTripTime(); } catch { driver.GovApps.Remove(code); throw; }
                sound.Play(Cue.AppInstalled);
            }
        }
        void GovernmentProfile(DriverProfile driver,KeyValuePair<string,string> country) {
            string code=country.Key;
            var status=CountryAccess.Effective(driver,code);
            string primary=PhoneData.Countries(root).FirstOrDefault(c=>c.Key==driver.PrimaryCitizenship).Value??driver.PrimaryCitizenship;
            DetailScreen.Show(ActiveScreen,Government.Name(code),new[]{driver.FullName,"Пол: "+InterfaceText.Translate(driver.Gender),"Первичное гражданство: "+InterfaceText.Translate(primary),
                "Страна: "+InterfaceText.Translate(country.Value),"Статус: "+CountryAccess.Describe(status),Government.Progress(driver,code),
                status.Status==CountryStatus.Citizen ? "Гражданство оформлено." : CitizenshipExam.Progress(driver,code)});
        }
        async Task<bool> ShowGovernment(DriverProfile driver,KeyValuePair<string,string> country) {
            string code=country.Key,name=Government.Name(code),description=GovernmentDescription(country.Value);
            var account=Government.Account(driver,code);
            string intro=AppWelcome(name,account);
            while(trip!=null) {
                if(!account.Registered) {
                    int action=ChoosePhoneMenu(ref intro,name,description,1,"Зарегистрироваться","О приложении","Назад");
                    if(action!=0) return false;
                    if(!ConfirmRegistration(name,GameLanguage.Text(
                        "Регистрация бесплатна и доступна только на территории страны. Она позволит пользоваться государственным профилем и заказами. Зарегистрироваться?",
                        "Registration is free. You must be in the country to register. Once registered, you can view your government profile and take government jobs. Register now?"),
                        "Зарегистрироваться")) continue;
                    if(Government.Register(driver,code,CountryAccess.At(world,car.X,car.Y),tripTime.Now,SaveTripTime)) {
                        ShowResult("Регистрация завершена.",name); NotifyNewMail();
                    } else ShowResult("Регистрация доступна только на территории страны приложения.",name);
                    continue;
                }
                var order=driver.FoodOrder;
                bool active=order!=null && order.IsGovernment && order.Country==code;
                int selected=ChoosePhoneMenu(ref intro,name,description,4,"Мой профиль","Государственная репутация","Доступные статусы",
                    active ? "Текущий государственный заказ" : "Найти заказы","О приложении","Назад");
                if(selected==0) GovernmentProfile(driver,country);
                else if(selected==1) ShowResult(Government.Progress(driver,code),name);
                else if(selected==2) DetailScreen.Show(ActiveScreen,"Государственные статусы",new[]{CountryAccess.Describe(CountryAccess.Effective(driver,code)),
                    "Разрешение на работу: уровень 1 или действующее международное соглашение.","Вид на жительство: уровень 4.","Гражданство: уровень 6, вид на жительство и экзамен (7 из 10). Первая попытка бесплатная, следующие — эквивалент 400 долларов США.",
                    CitizenshipExam.Progress(driver,code),"Оформление в государственных учреждениях."});
                else if(selected!=3) return false;
                else if(active) {
                    int option=PhoneChoose(order.Describe(money,driver.CurrentNeeds,car.Appearance,driver),"Построить маршрут к текущей точке","Отменить заказ","Назад");
                    if(option==0 && await RouteToWorkPoint(order.Current,order.Country,name)) return true;
                    if(option==1 && PhoneChoose("Отменить государственный заказ?","Назад","Отменить")==1) {
                        driver.FoodOrder=null;
                        try { SaveTripTime(); } catch { driver.FoodOrder=order; throw; }
                        ClearWorkNavigation(); sound.Play(Cue.OrderCancel);
                    }
                } else {
                    if(order!=null || driver.TaxiOrder!=null) { ShowResult("Сначала завершите или отмените текущий заказ.",name); continue; }
                    if(car.RidingFerry!=null) { ShowResult("Поиск заказов доступен после прибытия парома.",name); continue; }
                    if(CountryAccess.At(world,car.X,car.Y)!=code || CountryAccess.Effective(driver,code).Status<CountryStatus.Guest) { ShowResult("Заказы доступны на территории страны приложения.",name); continue; }
                    const string key="gov";
                    var pool=OrderPool.Find(account,key,tripTime.Now);
                    var offers=pool==null ? null : pool.Food;
                    if(offers==null) {
                        SetBusy(true); sound.Play(Cue.PhoneSearch);
                        bool avoidTolls=speechSettings.AvoidTolls,avoidFerries=speechSettings.AvoidFerries;
                        try {
                            var maps=new MapManager(root); var fuel=FuelMarket; var now=tripTime.Now;
                            using(var cancel=new CancellationTokenSource()) offers=await LoadWithStatus("Ищу государственные заказы. Escape отменяет поиск.",_=>Task.Run(()=>Government.Generate(world,car,driver,money,fuel,maps.CountryBySource,taxiRandom,code,now,cancel.Token,avoidTolls,avoidFerries)),name,cancel);
                        } catch(OperationCanceledException) { continue; }
                        finally { if(!IsDisposed) SetBusy(false); }
                        if(trip==null || IsDisposed) return false;
                        pool=new OrderPool {Slot=OrderPool.Period(tripTime.Now),Food=offers,AvoidTolls=avoidTolls,AvoidFerries=avoidFerries}; pool.SetPosition(world,car); OrderPool.Store(account,key,pool,SaveTripTime);
                    }
                    try { pool=await RefreshOffers(account,key,pool,name); }
                    catch(OperationCanceledException) { continue; }
                    offers=pool.Food;
                    offers=offers.Where(o=>Government.CanOffer(world,o,tripTime.Now)).ToArray();
                    if(offers.Length==0) { ShowResult(GameLanguage.Text("Подходящих заказов нет. ","No suitable government jobs available. ")+NextOffers(),name); continue; }
                    sound.Play(Cue.OrderFound);
                    int choice=PhoneChoose(GameLanguage.Text("Государственные заказы. ","Government jobs. ")+NextOffers(),offers.Select(o=>o.Describe(money,driver.CurrentNeeds,car.Appearance,driver)).Concat(new[]{"Назад"}).ToArray());
                    if(choice<0 || choice>=offers.Length || PhoneChoose(offers[choice].Describe(money,driver.CurrentNeeds,car.Appearance,driver)+
                        GovernmentPickupCost(offers[choice],money,FuelMarket,car.Vehicle),"Принять заказ","Назад")!=0) continue;
                    if(!Government.CanOffer(world,offers[choice],tripTime.Now)) { ShowResult("Заведение закрыто или закроется до прибытия.",name); continue; }
                    if(!pool.Accept(driver,account,key,offers[choice],tripTime.Now,SaveTripTime)) {
                        ShowResult("Заказ уже недоступен. Обновите список заказов.",name);
                        continue;
                    }
                    sound.Play(Cue.OrderAccept);
                    if(PhoneChoose("Заказ принят.","Построить маршрут к текущей точке","Вернуться к поездке")!=0) return true;
                    if(await RouteToWorkPoint(driver.FoodOrder.Current,code,name)) return true;
                }
            }
            return false;
        }
    }
}
