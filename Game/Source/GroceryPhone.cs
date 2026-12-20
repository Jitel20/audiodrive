using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed partial class GameWindow {
        async Task<bool> ShowBrandCard(DriverProfile driver,KeyValuePair<string,string> country,GroceryBrand brand) {
            while(true) {
                bool installed=brand.Account(driver)!=null;
                int action=ChooseApp(brand.Name,brand.Description,1,0,installed ? "Открыть" : "Установить","О приложении","Назад");
                if(action!=0) return false;
                if(installed) return await ShowFood(driver,country,brand);
                driver.BrandApps.Add(brand.Key,new TaxiAccount());
                try { SaveTripTime(); } catch { driver.BrandApps.Remove(brand.Key); throw; }
                sound.Play(Cue.AppInstalled);
            }
        }

        string BrandRegistrationPrice(GroceryBrand brand) {
            string currency=money.CurrencyFor(brand.Country);
            return money.DescribeAmount(currency,money.AdministrationFee(brand.Country,20));
        }

        async Task<bool> ShowBrandRegistration(DriverProfile driver,GroceryBrand brand,TaxiAccount account) {
            string intro=AppWelcome(brand.Name,account);
            var target=account.RegistrationPoint;
            if(target==null) {
                int action=ChoosePhoneMenu(ref intro,brand.Name,brand.Description,1,"Начать регистрацию","О приложении","Назад");
                if(action!=0) return false;
                string prompt=Identity(driver)+" Регистрация нужна для получения заказов сети. Она доступна в стране приложения при наличии права на работу. Игра найдёт ближайший филиал в пределах 50 км и предложит маршрут. "+
                    "Когда приедете в открытый магазин, нажмите F11, выберите продолжение регистрации и внесите взнос "+
                    BrandRegistrationPrice(brand)+". Готовы начать регистрацию?";
                if(!ConfirmRegistration("Регистрация. "+brand.Name,prompt,"Начать регистрацию")) return false;
                if(!brand.CanWork(driver,CountryAccess.At(world,car.X,car.Y))) {
                    ShowResult("Начать регистрацию можно в стране приложения при наличии разрешения на работу.",brand.Name);
                    return false;
                }
                try {
                    var maps=new MapManager(root);
                    using(var cancellation=new CancellationTokenSource())
                        target=await LoadWithStatus("Ищу ближайший магазин сети. Escape отменяет поиск.",_=>Task.Run(()=>
                            brand.Nearest(world,car,maps.CountryBySource,cancellation.Token)),brand.Name,cancellation);
                } catch(OperationCanceledException) { return false; }
                if(trip==null || IsDisposed) return false;
                if(target==null) {
                    ShowResult("В пределах 50 км нет магазина сети на загруженных картах.",brand.Name);
                    return false;
                }
                account.RegistrationPoint=target;
                try { SaveTripTime(); } catch { account.RegistrationPoint=null; throw; }
            }
            intro=(intro==null ? "" : intro+" ")+"Регистрация. "+target.Label;
            int next=ChoosePhoneMenu(ref intro,"Регистрация. "+target.Label,brand.Description,2,
                "Построить маршрут к магазину","Отменить регистрацию","О приложении","Назад");
            if(next==0) {
                var point=target.Resolve(world);
                if(point==null) {
                    ShowResult("Филиал недоступен. Включите карту, на которой находится магазин.",brand.Name);
                    return false;
                }
                var previous=car.Route;
                await BuildRoute(point,(route,road,offset)=>TaxiService.StaysInCountry(world,route,brand.Country,road,offset));
                return trip!=null && car.Route!=null && car.Route!=previous;
            }
            if(next==1 && ConfirmRegistration("Регистрация. "+brand.Name,"Отменить начатую регистрацию?","Отменить")) {
                account.RegistrationPoint=null;
                try { SaveTripTime(); } catch { account.RegistrationPoint=target; throw; }
            }
            return false;
        }

        GroceryBrand[] NearbyBrandRegistrations(DriverProfile driver) {
            if(driver==null) return new GroceryBrand[0];
            return driver.BrandApps.Where(entry=>!entry.Value.Registered && entry.Value.RegistrationPoint!=null)
                .Select(entry=>GroceryBrand.Find(entry.Key)).Where(brand=>brand!=null && brand.RegistrationStop(world,car,brand.Account(driver))!=null)
                .ToArray();
        }

        string FinishBrandRegistration(DriverProfile driver,GroceryBrand brand,out bool newMail) {
            newMail=false;
            var account=brand.Account(driver);
            var point=brand.RegistrationStop(world,car,account);
            if(account.Registered || point==null || !brand.CanWork(driver,CountryAccess.At(world,car.X,car.Y)))
                return "Регистрация в этом месте недоступна.";
            if(!FoodService.IsOpen(point,tripTime.Now))
                return "Магазин закрыт. Часы работы: "+OpeningHours.Schedule(point)+".";
            string currency=money.CurrencyFor(brand.Country);
            var fee=money.AdministrationFee(brand.Country,20);
            string price=money.DescribeAmount(currency,fee);
            if(!ConfirmRegistration("Регистрация. "+brand.Name,"Завершить регистрацию? Взнос: "+price+".","Оплатить"))
                return null;
            if(!brand.Register(world,car,driver,money,tripTime.Now,SaveTripTime))
                return "Не удалось завершить регистрацию. Проверьте баланс. Взнос: "+price+".";
            newMail=true;
            sound.Play(Cue.OrderAccept);
            sound.Play(Cue.Cash,delayMs:600);
            return "Регистрация завершена. "+brand.Name+".";
        }
    }
}
