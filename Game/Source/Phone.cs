using System;
using System.Linq;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed partial class GameWindow {
        readonly Random taxiRandom=new Random();
        RoutePlan taxiNavigation;
        DriverProfile TaxiDriver { get { return tripProfiles==null ? null : tripProfiles.Active; } }

        async void OpenTripApp(Func<Task> open) {
            if(busy || trip==null) return;
            var screen=trip;
            var previous=car.Route;
            screen.SetMenu(true);
            try { await open(); }
            catch(Exception error) { SpeakStatus(error.Message,SpeechGroup.Requested); }
            finally {
                if(trip==screen && screen.MenuOpen && previous==car.Route) screen.SetMenu(false);
            }
        }
        async Task ShowPhone() {
            while(trip!=null && ChoiceScreen.Choose(ActiveScreen,"Телефон","Такси","Назад")==0) {
                if(await ShowTaxi()) return;
            }
        }
        async Task<bool> ShowTaxi() {
            var driver=TaxiDriver;
            if(driver==null || trainingTrip) {
                SpeakStatus("Такси доступно в поездке за персонажа по загруженным картам.",SpeechGroup.Requested);
                return false;
            }
            if(!driver.TaxiRegistered) {
                if(ChoiceScreen.Choose(ActiveScreen,"Такси. Водитель не зарегистрирован","Зарегистрироваться","Назад")!=0) return false;
                driver.TaxiRegistered=true;
                try { SaveTripTime(); } catch { driver.TaxiRegistered=false; throw; }
            }
            while(trip!=null) {
                var order=driver.TaxiOrder;
                if(order==null) {
                    int menu=ChoiceScreen.Choose(ActiveScreen,"Такси","Найти заказы","Ранг и репутация","Назад");
                    if(menu==1) { ShowTaxiRank(driver); continue; }
                    if(menu!=0) return false;
                    var transfer=TaxiRank.For(TaxiTariff.Transfer);
                    var intercity=TaxiRank.For(TaxiTariff.Intercity);
                    int category=ChoiceScreen.Choose(ActiveScreen,"Вид заказа","Стандартные заказы",
                        TaxiCategoryLabel(driver,transfer),TaxiCategoryLabel(driver,intercity),"Назад");
                    if(category<0 || category==3) continue;
                    if(category==1 && driver.TaxiReputation<transfer.Threshold ||
                        category==2 && driver.TaxiReputation<intercity.Threshold) {
                        ShowTaxiRank(driver);
                        continue;
                    }
                    string currentCountry=CountryAccess.At(world,car.X,car.Y);
                    if(currentCountry!=null && CountryAccess.Effective(driver,currentCountry).Status<CountryStatus.Work) {
                        SpeakStatus("Для заказов в этой стране нужно право на работу. Откройте «Страны и разрешения» в меню персонажа.",SpeechGroup.Requested);
                        continue;
                    }
                    TaxiOrder[] offered;
                    SetBusy(true);
                    SpeakStatus("Ищу заказы такси рядом с автомобилем.",SpeechGroup.Requested);
                    try {
                        var maps=new MapManager(root);
                        var currencies=money;
                        offered=await Task.Run(()=>TaxiService.Generate(world,car,driver,currencies,maps.CountryBySource,taxiRandom,(TaxiCategory)category));
                    } finally { if(!IsDisposed) SetBusy(false); }
                    if(trip==null || IsDisposed) return false;
                    if(offered.Length==0) {
                        SpeakStatus("На включённых картах нет подходящих заказов выбранного вида.",SpeechGroup.Requested);
                        continue;
                    }
                    int selected=ChoiceScreen.Choose(ActiveScreen,"Заказы такси",offered.Select(item=>item.Describe(money,driver.CurrentNeeds))
                        .Concat(new[]{"Назад"}).ToArray());
                    if(selected<0 || selected==offered.Length) continue;
                    var proposal=offered[selected];
                    if(ChoiceScreen.Choose(ActiveScreen,proposal.Describe(money,driver.CurrentNeeds),"Принять заказ","Назад")!=0) continue;
                    driver.TaxiOrder=proposal;
                    try { SaveTripTime(); } catch { driver.TaxiOrder=null; throw; }
                    continue;
                }
                int action=ChoiceScreen.Choose(ActiveScreen,order.OnBoard ? "Такси. Пассажир в машине" : "Такси. Подача автомобиля",
                    "Построить маршрут к текущей точке","Сведения о заказе","Отменить заказ","Ранг и репутация","Назад");
                if(action==0) { if(await RouteToTaxiPoint(order)) return true; continue; }
                if(action==1) DetailScreen.Show(ActiveScreen,"Заказ такси",new[]{order.Describe(money,driver.CurrentNeeds),"Следующее действие. "+order.Action});
                else if(action==2) {
                    if(ChoiceScreen.Choose(ActiveScreen,"Отменить заказ такси?","Назад","Отменить заказ")==1) {
                        driver.TaxiOrder=null;
                        try { SaveTripTime(); } catch { driver.TaxiOrder=order; throw; }
                        ClearTaxiNavigation();
                        SpeakStatus("Заказ отменён.",SpeechGroup.Requested);
                    }
                } else if(action==3) ShowTaxiRank(driver);
                else return false;
            }
            return false;
        }
        static string TaxiCategoryLabel(DriverProfile driver,TaxiRank rank) {
            return rank.Label+(driver.TaxiReputation>=rank.Threshold ? "" : ". Откроется при "+rank.Threshold+" репутации.");
        }
        void ShowTaxiRank(DriverProfile driver) {
            DetailScreen.Show(ActiveScreen,"Ранг и репутация в такси",new[]{TaxiRank.Progress(driver.TaxiReputation)});
        }
        async Task<bool> RouteToTaxiPoint(TaxiOrder order) {
            var point=order.Current.Resolve(world);
            if(point==null) {
                SpeakStatus("Точка заказа недоступна. Включите нужную карту. Заказ сохранён.",SpeechGroup.Requested);
                return false;
            }
            var previous=car.Route;
            await BuildRoute(point,(route,road,offset)=>TaxiService.StaysInCountry(world,route,order.Country,road,offset));
            if(trip==null || car.Route==null || car.Route==previous) return false;
            taxiNavigation=car.Route;
            return true;
        }
        void ClearTaxiNavigation() {
            if(taxiNavigation!=null && car.Route==taxiNavigation) {
                car.SetRoute(null);
                routeNotice=false;
            }
            taxiNavigation=null;
        }
    }
}
