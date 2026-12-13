using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed partial class GameWindow {
        static string FoodDescription(KeyValuePair<string,string> country) {
            return "Игровая служба доставки еды и продуктов. Страна: "+country.Value+
                ". Забирайте готовые заказы в заведениях и отвозите их по адресам. Репутация в этой службе открывает новые категории.";
        }
        async Task<bool> ShowFood(DriverProfile driver,KeyValuePair<string,string> country) {
            string code=country.Key,name=PhoneData.AppName(code,true),description=FoodDescription(country);
            var account=PhoneData.Account(driver,code,true);
            while(trip!=null) {
                if(!account.Registered) {
                    if(ChooseApp(name,description,1,0,"Зарегистрироваться","О приложении","Назад")!=0) return false;
                    RegisterWorkApp(driver,country,true);
                    continue;
                }
                var order=driver.FoodOrder;
                if(order!=null && string.Equals(order.Country,code,StringComparison.OrdinalIgnoreCase)) {
                    int action=ChooseApp(name+(order.Collected ? ". Заказ в машине" : ". Заказ ожидает получения"),description,4,0,
                        "Построить маршрут к текущей точке","Сведения о заказе","Отменить заказ","Уровень и репутация","О приложении","Назад");
                    if(action==0) {
                        if(await RouteToWorkPoint(order.Current,order.Country,name)) return true;
                    } else if(action==1) {
                        DetailScreen.Show(ActiveScreen,"Заказ доставки",new[]{order.Describe(money,driver.CurrentNeeds),"Следующее действие. "+order.Action});
                    } else if(action==2) {
                        if(PhoneChoose("Отменить доставку? Оплата и награда за заказ начислены не будут.","Назад","Отменить")==1) {
                            driver.FoodOrder=null;
                            try { SaveTripTime(); } catch { driver.FoodOrder=order; throw; }
                            ClearWorkNavigation();
                            ShowResult("Доставка отменена.",name);
                        }
                    } else if(action==3) SpeakStatus(FoodRank.Progress(account.Reputation),SpeechGroup.Requested);
                    else return false;
                    continue;
                }
                int selected=ChooseApp(name,description,2,0,"Найти заказы","Уровень и репутация","О приложении","Назад");
                if(selected==1) { SpeakStatus(FoodRank.Progress(account.Reputation),SpeechGroup.Requested); continue; }
                if(selected!=0) return false;
                if(order!=null || driver.TaxiOrder!=null) {
                    string active=order==null ? PhoneData.TaxiName(driver.TaxiOrder.Country) : PhoneData.AppName(order.Country,true);
                    ShowResult("Сначала завершите или отмените заказ в приложении "+active+".",name);
                    continue;
                }
                string current=CountryAccess.At(world,car.X,car.Y);
                if(current!=null && !string.Equals(current,code,StringComparison.OrdinalIgnoreCase) ||
                    CountryAccess.Effective(driver,code).Status<CountryStatus.Work) {
                    ShowResult("Заказы доступны на территории страны приложения при наличии разрешения на работу.",name);
                    continue;
                }
                var categories=(FoodCategory[])Enum.GetValues(typeof(FoodCategory));
                int index=PhoneChoose("Категория доставки",categories.Select(category=>{
                    var rank=FoodRank.For(category);
                    return rank.Label+(rank.Available(account.Reputation,administratorMode) ? "" : ". Откроется при "+rank.Threshold+" репутации.");
                }).Concat(new[]{"Назад"}).ToArray());
                if(index<0 || index>=categories.Length) continue;
                var kind=categories[index];
                if(!FoodRank.For(kind).Available(account.Reputation,administratorMode)) {
                    SpeakStatus(FoodRank.Progress(account.Reputation),SpeechGroup.Requested);
                    continue;
                }
                FoodOrder[] offers;
                SetBusy(true);
                sound.Play(Cue.PhoneSearch);
                try {
                    var maps=new MapManager(root);
                    var now=tripTime.Now;
                    bool administrator=administratorMode;
                    using(var cancellation=new CancellationTokenSource())
                        offers=await LoadWithStatus("Ищу заказы на доставку. Escape отменяет поиск.",_=>Task.Run(()=>
                            FoodService.Generate(world,car,driver,money,maps.CountryBySource,taxiRandom,code,kind,now,
                                administrator,cancellation.Token)),name,cancellation);
                } catch(OperationCanceledException) { continue; }
                finally { if(!IsDisposed) SetBusy(false); }
                if(trip==null || IsDisposed) return false;
                if(offers.Length==0) {
                    ShowResult("Среди открытых заведений поблизости нет заказов с доступным подъездом и адресом доставки.",name);
                    continue;
                }
                int offer=PhoneChoose("Заказы на доставку",offers.Select(item=>item.Describe(money,driver.CurrentNeeds))
                    .Concat(new[]{"Назад"}).ToArray());
                if(offer<0 || offer>=offers.Length ||
                    PhoneChoose(offers[offer].Describe(money,driver.CurrentNeeds),"Принять заказ","Назад")!=0) continue;
                driver.FoodOrder=offers[offer];
                try { SaveTripTime(); } catch { driver.FoodOrder=null; throw; }
            }
            return false;
        }
    }
}
