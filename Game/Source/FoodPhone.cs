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
        async Task<bool> ShowFood(DriverProfile driver,KeyValuePair<string,string> country,GroceryBrand brand=null) {
            string code=country.Key,name=brand==null ? PhoneData.AppName(code,true) : brand.Name;
            string description=brand==null ? FoodDescription(country) : brand.Description;
            var account=brand==null ? PhoneData.Account(driver,code,true) : brand.Account(driver);
            if(brand!=null && !account.Registered) return await ShowBrandRegistration(driver,brand,account);
            string intro=AppWelcome(name,account);
            Func<string> progress=()=>Identity(driver)+" "+(brand==null ? FoodRank.Progress(account.Reputation) : GroceryBrand.Progress(account.Reputation));
            while(trip!=null) {
                if(!account.Registered) {
                    if(ChoosePhoneMenu(ref intro,name,description,1,"Начать регистрацию","О приложении","Назад")!=0) return false;
                    RegisterWorkApp(driver,country,true);
                    continue;
                }
                var order=driver.FoodOrder;
                if(order!=null && !order.IsGovernment && order.BrandAppKey==(brand==null ? null : brand.Key) && string.Equals(order.Country,code,StringComparison.OrdinalIgnoreCase)) {
                    int action=ChoosePhoneMenu(ref intro,name+(order.Collected ? ". Заказ в машине" : ". Заказ ожидает получения"),description,4,
                        "Построить маршрут к текущей точке","Сведения о заказе","Отменить заказ","Уровень и репутация","О приложении","Назад");
                    if(action==0) {
                        if(await RouteToWorkPoint(order.Current,order.Country,name)) return true;
                    } else if(action==1) {
                        DetailScreen.Show(ActiveScreen,"Заказ доставки",new[]{order.Describe(money,driver.CurrentNeeds,car.Appearance,driver),"Следующее действие. "+order.Action});
                    } else if(action==2) {
                        if(PhoneChoose("Отменить доставку? Оплата и награда за заказ начислены не будут.","Назад","Отменить")==1) {
                            driver.FoodOrder=null;
                            try { SaveTripTime(); } catch { driver.FoodOrder=order; throw; }
                            ClearWorkNavigation();
                            sound.Play(Cue.OrderCancel);
                            ShowResult("Доставка отменена.",name);
                        }
                    } else if(action==3) DetailScreen.Show(ActiveScreen,"Уровень и репутация",new[]{progress()});
                    else return false;
                    continue;
                }
                int selected=ChoosePhoneMenu(ref intro,name,description,2,"Найти заказы","Уровень и репутация","О приложении","Назад");
                if(selected==1) { DetailScreen.Show(ActiveScreen,"Уровень и репутация",new[]{progress()}); continue; }
                if(selected!=0) return false;
                if(car.RidingFerry!=null) { ShowResult("Поиск заказов доступен после прибытия парома.",name); continue; }
                if(order!=null || driver.TaxiOrder!=null) {
                    string active=order==null ? PhoneData.TaxiName(driver.TaxiOrder.Country) : order.AppName;
                    ShowResult("Сначала завершите или отмените заказ в приложении "+active+".",name);
                    continue;
                }
                string current=CountryAccess.At(world,car.X,car.Y);
                if((current!=null || brand!=null) && !string.Equals(current,code,StringComparison.OrdinalIgnoreCase) ||
                    CountryAccess.Effective(driver,code).Status<CountryStatus.Work) {
                    ShowResult("Заказы доступны на территории страны приложения при наличии разрешения на работу.",name);
                    continue;
                }
                var categories=(FoodCategory[])Enum.GetValues(typeof(FoodCategory));
                int index=brand!=null ? 0 : PhoneChoose("Категория доставки",categories.Select(category=>{
                    var rank=FoodRank.For(category);
                    return rank.Label+(rank.Available(account.Reputation,administratorMode) ? "" : ". Откроется при "+rank.Threshold+" репутации.");
                }).Concat(new[]{"Назад"}).ToArray());
                if(index<0 || index>=categories.Length) continue;
                var kind=categories[index];
                if(!FoodRank.For(kind).Available(account.Reputation,administratorMode)) {
                    SpeakStatus(FoodRank.Progress(account.Reputation),SpeechGroup.Requested);
                    continue;
                }
                string poolKey="food-"+index;
                var pool=OrderPool.Find(account,poolKey,tripTime.Now);
                FoodOrder[] offers=pool==null ? null : pool.Food;
                if(offers==null) {
                    SetBusy(true);
                    sound.Play(Cue.PhoneSearch);
                    bool avoidTolls=speechSettings.AvoidTolls,avoidFerries=speechSettings.AvoidFerries;
                    try {
                        var maps=new MapManager(root);
                        var now=tripTime.Now;
                        bool administrator=administratorMode;
                        using(var cancellation=new CancellationTokenSource())
                            offers=await LoadWithStatus("Ищу заказы на доставку. Escape отменяет поиск.",_=>Task.Run(()=>
                                FoodService.Generate(world,car,driver,money,maps.CountryBySource,taxiRandom,code,kind,now,
                                    administrator,cancellation.Token,brand,avoidTolls,avoidFerries)),name,cancellation);
                    } catch(OperationCanceledException) { continue; }
                    finally { if(!IsDisposed) SetBusy(false); }
                    if(trip==null || IsDisposed) return false;
                    pool=new OrderPool {Slot=OrderPool.Period(tripTime.Now),Food=offers,AvoidTolls=avoidTolls,AvoidFerries=avoidFerries};
                    pool.SetPosition(world,car);
                    OrderPool.Store(account,poolKey,pool,SaveTripTime);
                }
                if(!FoodRank.For(kind).Available(account.Reputation,administratorMode)) continue;
                try { offers=await RefreshFoodOffers(account,poolKey,pool,name); }
                catch(OperationCanceledException) { continue; }
                pool=OrderPool.Find(account,poolKey,tripTime.Now)??pool;
                offers=offers.Where(item=>FoodService.CanOffer(world,item,tripTime.Now)).ToArray();
                if(offers.Length==0) {
                    ShowResult("Среди открытых заведений поблизости нет заказов с доступным подъездом и адресом доставки. "+OrderPool.Next(tripTime.Now),name);
                    continue;
                }
                sound.Play(Cue.OrderFound);
                int offer=PhoneChoose("Заказы на доставку. "+OrderPool.Next(tripTime.Now),offers.Select(item=>item.Describe(money,driver.CurrentNeeds,car.Appearance,driver))
                    .Concat(new[]{"Назад"}).ToArray());
                if(offer<0 || offer>=offers.Length ||
                    PhoneChoose(offers[offer].Describe(money,driver.CurrentNeeds,car.Appearance,driver),"Принять заказ","Назад")!=0) continue;
                if(!offers[offer].Rank.Available(account.Reputation,administratorMode)) continue;
                if(!FoodService.CanOffer(world,offers[offer],tripTime.Now)) {
                    ShowResult("Заведение уже закрыто или закроется до предполагаемого получения заказа.",name);
                    continue;
                }
                driver.FoodOrder=offers[offer];
                try { OrderPool.Store(account,poolKey,RemainingPool(pool,null,pool.Food.Where(item=>item!=offers[offer]).ToArray()),SaveTripTime); } catch { driver.FoodOrder=null; throw; }
                sound.Play(Cue.OrderAccept);
                if(PhoneChoose("Заказ принят.","Построить маршрут к текущей точке","Вернуться к поездке")!=0) return true;
                if(await RouteToWorkPoint(driver.FoodOrder.Current,code,name)) return true;
            }
            return false;
        }
    }
}
