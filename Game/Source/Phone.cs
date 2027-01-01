using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AudioDrive {
    sealed partial class GameWindow {
        sealed class PhoneMenuSounds : IMenuSound {
            readonly DrivingSound sound;
            internal PhoneMenuSounds(DrivingSound sound) { this.sound=sound; }
            public void MenuMoved() { sound.Play(Cue.PhoneMove); }
        }
        readonly Random taxiRandom=new Random();
        RoutePlan workNavigation;
        DriverProfile TaxiDriver { get { return tripProfiles==null ? null : tripProfiles.Active; } }

        async void OpenTripApp(Func<Task> open) {
            if(busy || trip==null) return;
            var screen=trip;
            var previous=car.Route;
            screen.SetMenu(true);
            try { await open(); }
            catch(Exception error) { ShowResult(error.Message); }
            finally {
                if(trip==screen && screen.MenuOpen && previous==car.Route) screen.SetMenu(false);
            }
        }
        async Task ShowPhone() {
            var driver=TaxiDriver;
            if(driver==null || trainingTrip) {
                ShowResult("Телефон доступен в поездке за персонажа по загруженным картам.","Телефон");
                return;
            }
            var countries=PhoneData.Countries(root);
            while(trip!=null) {
                int unread=driver.Mailbox.Count(letter=>!letter.Read && !letter.Deleted);
                int item=PhoneChoose("Телефон",unread==0 ? "Почта" : "Почта. Непрочитанных: "+unread,
                    "Будильник","Контакты","Установленные приложения","Магазин приложений","Назад");
                if(item==0) ShowMail(driver);
                else if(item==1) ShowAlarm(driver);
                else if(item==2) { if(await ShowContacts()) return; }
                else if(item==3) { if(await ShowInstalledApps(driver,countries)) return; }
                else if(item==4) { if(await ShowAppStore(driver,countries)) return; }
                else return;
            }
        }
        const string AlarmDescription="Будильник срабатывает один раз в ближайшее указанное игровое время. Сигнал и настройка сохраняются у персонажа.";
        void ShowAlarm(DriverProfile driver) {
            string intro=AppWelcome("Будильник");
            while(true) {
                DateTimeOffset target;
                bool active=GameClock.TryRead(driver.AlarmTime,out target);
                string status=active ? "Будильник установлен. "+FormatTime(target) : "Будильник не установлен.";
                if(intro!=null) status=intro+" "+status;
                intro=null;
                int choice=ChoosePhoneIntro("Будильник",status,AlarmDescription,active ? 2 : 1,
                    active ? new object[]{"Установить время","Отключить будильник","О приложении","Назад"} :
                        new object[]{"Установить время","О приложении","Назад"});
                if(choice==0) {
                    int hour=PhoneChooseAt("Часы",tripTime.Now.Hour,Enumerable.Range(0,24).Select(h=>(object)h.ToString("00")).Concat(new object[]{"Назад"}).ToArray());
                    if(hour<0 || hour>=24) continue;
                    int minute=PhoneChooseAt("Минуты",tripTime.Now.Minute,Enumerable.Range(0,60).Select(m=>(object)m.ToString("00")).Concat(new object[]{"Назад"}).ToArray());
                    if(minute<0 || minute>=60) continue;
                    SetAlarm(driver,GameClock.Stamp(GameClock.NextAlarm(tripTime.Now,hour,minute)));
                } else if(active && choice==1) SetAlarm(driver,null);
                else return;
            }
        }
        void SetAlarm(DriverProfile driver,string value) {
            string old=driver.AlarmTime;
            driver.AlarmTime=value;
            try { SaveTripTime(); } catch { driver.AlarmTime=old; throw; }
        }
        void CheckAlarm() {
            var driver=TaxiDriver;
            DateTimeOffset target;
            if(driver==null || !GameClock.TryRead(driver.AlarmTime,out target) || target>tripTime.Now) return;
            try { SetAlarm(driver,null); }
            catch(Exception error) { SpeakStatus("Не удалось сохранить будильник. "+error.Message); return; }
            sound.Play(Cue.AlarmClock);
            if(!speech.SayNvda("Будильник. "+FormatTime(target),false)) speech.Say(SpeechGroup.Requested,"Будильник. "+FormatTime(target),false);
        }
        const string MailDescription="Внутриигровая почта персонажа. Здесь хранятся подтверждения регистрации и письма о новых рангах.";
        const string StoreDescription="Внутриигровой магазин приложений. Основные приложения находятся в стандартном разделе. Местные службы отсортированы по странам. Установка бесплатна.";
        int ChooseApp(string title,string description,int about,int selected,params object[] items) {
            using(var screen=new ChoiceScreen(title,items,selected,new PhoneMenuSounds(sound),(window,index)=>{
                sound.Play(Cue.PhoneSelect);
                if(index!=about) return false;
                speech.SayNvda(description,true);
                return true;
            },showHeading:title.Contains(". ") || about<0 && (title.Length>45 || title.EndsWith("?"))))
                return screen.ShowDialog(ActiveScreen)==System.Windows.Forms.DialogResult.OK ? screen.Choice : -1;
        }
        int ChoosePhoneMenu(ref string intro,string title,string description,int about,params object[] items) {
            if(intro==null) return ChooseApp(title,description,about,0,items);
            string message=intro;
            intro=null;
            return ChoosePhoneIntro(title,message,description,about,items);
        }
        int ChoosePhoneIntro(string title,string message,string description,int about,object[] items) {
            using(var screen=new ChoiceScreen(title,new object[]{message}.Concat(items).ToArray(),0,new PhoneMenuSounds(sound),(window,index)=>{
                if(index==0) { window.SelectItem(1); return true; }
                sound.Play(Cue.PhoneSelect);
                if(index!=about+1 || about<0) return false;
                speech.SayNvda(description,true);
                return true;
            },showHeading:false,firstItemInformational:true))
                return screen.ShowDialog(ActiveScreen)==System.Windows.Forms.DialogResult.OK ? screen.Choice-1 : -1;
        }
        bool ConfirmRegistration(string title,string prompt,string action) {
            return ChoosePhoneIntro(title,prompt,null,-1,new object[]{"Назад",action})==1;
        }
        static string AppWelcome(string name,TaxiAccount account=null) {
            if(GameLanguage.Code==GameLanguage.Polish)
                return "Witamy w aplikacji "+InterfaceText.Translate(name)+"."+
                    (account==null || account.Registered ? "" : account.RegistrationPoint!=null ?
                        " Nie masz jeszcze konta. Rejestracja jest rozpoczęta." : " Nie masz jeszcze konta.");
            if(GameLanguage.Code==GameLanguage.English)
                return "Welcome to "+InterfaceText.Translate(name)+"."+
                    (account==null || account.Registered ? "" : account.RegistrationPoint!=null ?
                        " You have not registered yet. Registration has started." : " You have not registered yet.");
            return "Добро пожаловать в "+name+"."+(account==null || account.Registered ? "" :
                account.RegistrationPoint!=null ? " Вы ещё не зарегистрированы. Регистрация начата." : " Вы ещё не зарегистрированы.");
        }
        int PhoneChoose(string title,params object[] items) { return PhoneChooseAt(title,0,items); }
        int PhoneChooseAt(string title,int selected,params object[] items) {
            return ChooseApp(title,null,-1,selected,items);
        }
        void ShowMail(DriverProfile driver) {
            var folders=new[]{"Входящие","Непрочитанные","Корзина"};
            int folder=0;
            string intro=AppWelcome("Почта");
            while(true) {
                var items=folders.Concat(new[]{"Учётная запись","О приложении","Назад"}).ToArray();
                folder=intro==null ? ChooseApp("Почта",MailDescription,4,folder,items) :
                    ChoosePhoneMenu(ref intro,"Почта",MailDescription,4,items);
                if(folder==3) { DetailScreen.Show(ActiveScreen,"Учётная запись почты",new[]{Identity(driver)}); continue; }
                if(folder<0 || folder>=folders.Length) return;
                ShowMailFolder(driver,folders[folder],folder==1,folder==2);
            }
        }
        void ShowMailFolder(DriverProfile driver,string folder,bool unreadOnly,bool trash) {
            int selected=0;
            while(true) {
                var letters=driver.Mailbox.AsEnumerable().Reverse().Where(message=>message.Deleted==trash &&
                    (!unreadOnly || !message.Read)).ToArray();
                var items=letters.Select(message=>(message.Read ? "" : GameLanguage.Text("Новое. ","New. "))+
                    InterfaceText.Translate(message.Sender)+". "+message.DisplaySubject)
                    .Concat(new[]{"Назад"}).ToArray();
                selected=PhoneChooseAt(InterfaceText.Translate(folder)+(letters.Length==0 ? GameLanguage.Text(". Папка пуста.",". This folder is empty.") : ""),selected,items);
                if(selected<0 || selected==letters.Length) return;
                var letter=letters[selected];
                int action;
                while((action=PhoneChoose(letter.DisplaySubject,trash ?
                    new[]{"Прочитать","Восстановить","Удалить навсегда","Назад"} :
                    new[]{"Прочитать","Удалить","Назад"}))>=0) {
                    if(action==0) {
                        if(!letter.Read) {
                            letter.Read=true;
                            try { SaveTripTime(); } catch { letter.Read=false; throw; }
                        }
                        DateTimeOffset date;
                        string timestamp=GameClock.TryRead(letter.Date,out date) ? FormatTime(date) : "";
                        DetailScreen.Show(ActiveScreen,letter.DisplaySubject,new[]{
                            GameLanguage.Text("Отправитель: ","From: ")+InterfaceText.Translate(letter.Sender),timestamp,"",letter.DisplayBody});
                        continue;
                    }
                    if(action==1) PhoneData.ChangeLetter(driver,letter,!trash,false,SaveTripTime);
                    if(trash && action==2) {
                        if(PhoneChoose("Удалить письмо навсегда?","Отмена","Удалить")==1)
                            PhoneData.ChangeLetter(driver,letter,true,true,SaveTripTime);
                        else continue;
                    }
                    break;
                }
                selected=Math.Min(selected,Math.Max(0,letters.Length-2));
            }
        }
        async Task<bool> ShowAppStore(DriverProfile driver,KeyValuePair<string,string>[] countries) {
            int selected=0;
            while(true) {
                selected=ChooseApp("Магазин приложений",StoreDescription,countries.Length+1,selected,new[]{"Стандартные приложения"}
                    .Concat(countries.Select(country=>country.Value)).Concat(new[]{"О приложении","Назад"}).ToArray());
                if(selected<0 || selected==countries.Length+2) return false;
                if(selected==0) {
                    int standard=PhoneChoose("Стандартные приложения","Почта","Будильник","Контакты","Назад");
                    if(standard==0 && await ShowStoreCard(driver,null)) return true;
                    if(standard==1 && ChooseApp("Будильник",AlarmDescription,1,0,"Открыть","О приложении","Назад")==0) ShowAlarm(driver);
                    if(standard==2 && ChooseApp("Контакты",ContactsDescription,1,0,"Открыть","О приложении","Назад")==0 && await ShowContacts()) return true;
                } else {
                    var country=countries[selected-1];
                    var brands=GroceryBrand.For(country.Key);
                    int app=PhoneChoose(country.Value,new[]{PhoneData.TaxiName(country.Key),PhoneData.AppName(country.Key,true),Government.Name(country.Key)}
                        .Concat(brands.Select(brand=>brand.Name)).Concat(new[]{"Назад"}).ToArray());
                    if(app==0 || app==1) { if(await ShowStoreCard(driver,country,app==1)) return true; }
                    else if(app==2) { if(await ShowGovernmentCard(driver,country)) return true; }
                    else if(app>=3 && app<brands.Length+3 && await ShowBrandCard(driver,country,brands[app-3])) return true;
                }
            }
        }
        static string TaxiDescription(KeyValuePair<string,string> country) {
            return PhoneData.TaxiDescription(country.Key);
        }
        async Task<bool> ShowStoreCard(DriverProfile driver,KeyValuePair<string,string>? country,bool food=false) {
            string name=country.HasValue ? PhoneData.AppName(country.Value.Key,food) : "Почта";
            string description=country.HasValue ? (food ? FoodDescription(country.Value) : TaxiDescription(country.Value)) : MailDescription;
            while(true) {
                bool installed=!country.HasValue || PhoneData.Account(driver,country.Value.Key,food)!=null;
                int action=ChooseApp(name,description,1,0,installed ? "Открыть" : "Установить","О приложении","Назад");
                if(action!=0) return false;
                if(installed) {
                    if(!country.HasValue) { ShowMail(driver); return false; }
                    return await (food ? ShowFood(driver,country.Value) : ShowTaxi(driver,country.Value));
                }
                string code=country.Value.Key;
                var apps=PhoneData.Apps(driver,food);
                apps.Add(code,new TaxiAccount());
                try { SaveTripTime(); } catch { apps.Remove(code); throw; }
                sound.Play(Cue.AppInstalled);
            }
        }
        async Task<bool> ShowInstalledApps(DriverProfile driver,KeyValuePair<string,string>[] countries) {
            var installed=countries.Where(country=>PhoneData.Account(driver,country.Key)!=null ||
                PhoneData.Account(driver,country.Key,true)!=null || Government.Account(driver,country.Key)!=null || GroceryBrand.For(country.Key).Any(brand=>brand.Account(driver)!=null)).ToArray();
            int selected=0;
            while(true) {
                selected=PhoneChooseAt(installed.Length==0 ?
                    "Установленные приложения. Приложений из магазина пока нет." : "Установленные приложения",selected,
                    installed.Select(country=>country.Value).Concat(new[]{"Назад"}).ToArray());
                if(selected<0 || selected>=installed.Length) return false;
                var entry=installed[selected];
                var apps=new[]{false,true}.Where(food=>PhoneData.Account(driver,entry.Key,food)!=null).ToArray();
                var brands=GroceryBrand.For(entry.Key).Where(brand=>brand.Account(driver)!=null).ToArray();
                bool gov=Government.Account(driver,entry.Key)!=null;
                int app=PhoneChoose(entry.Value,apps.Select(food=>PhoneData.AppName(entry.Key,food))
                    .Concat(gov ? new[]{Government.Name(entry.Key)} : new string[0]).Concat(brands.Select(brand=>brand.Name)).Concat(new[]{"Назад"}).ToArray());
                if(app>=0 && app<apps.Length && await (apps[app] ? ShowFood(driver,entry) : ShowTaxi(driver,entry))) return true;
                if(gov && app==apps.Length && await ShowGovernment(driver,entry)) return true;
                int brandIndex=app-apps.Length-(gov ? 1 : 0);
                if(brandIndex>=0 && brandIndex<brands.Length && await ShowFood(driver,entry,brands[brandIndex])) return true;
            }
        }
        void RegisterWorkApp(DriverProfile driver,KeyValuePair<string,string> country,bool food=false) {
            string code=country.Key;
            string name=PhoneData.AppName(code,food);
            string currency=money.CurrencyFor(code);
            string price=money.DescribeAmount(currency,money.AdministrationFee(code,food ? 35 : 50));
            string prompt=Identity(driver)+" Регистрация нужна, чтобы принимать заказы и получать репутацию. Она доступна в стране приложения при наличии права на работу. "+
                "Разовый взнос составляет "+price+". После подтверждения взнос спишется, и вы сможете принимать заказы. Готовы начать регистрацию?";
            if(GameLanguage.Code==GameLanguage.Polish)
                prompt=Identity(driver)+$" Aby przyjmować zamówienia i zdobywać reputację, trzeba się zarejestrować. Można to zrobić w kraju aplikacji, mając prawo do pracy. Jednorazowa opłata wynosi {price} i zostanie pobrana po potwierdzeniu. Czy chcesz się zarejestrować?";
            if(GameLanguage.Code==GameLanguage.English)
                prompt=Identity(driver)+$" Register to accept orders and earn reputation. You must be in the app's country and have permission to work there. The one-time fee is {price}. The fee will be charged when you confirm. Would you like to register?";
            if(!ConfirmRegistration("Регистрация. "+name,prompt,"Зарегистрироваться")) return;
            string current=CountryAccess.At(world,car.X,car.Y);
            if(!string.Equals(code,current,StringComparison.OrdinalIgnoreCase)) {
                ShowResult(current==null ? "По карте не удалось определить страну. Регистрация доступна на территории страны приложения." :
                    "Регистрация доступна только на территории страны приложения. "+country.Value+".",name);
                return;
            }
            if(!PhoneData.CanRegister(driver,code,current,food)) {
                ShowResult("Для регистрации требуется разрешение на работу в этой стране.",name);
                return;
            }
            if(PhoneData.Register(driver,code,current,money,tripTime.Now,SaveTripTime,food)) {
                sound.Play(Cue.OrderAccept);
                sound.Play(Cue.Cash,delayMs:600);
                ShowResult("Регистрация завершена.",name);
                NotifyNewMail();
            } else ShowResult("Недостаточно средств. Взнос: "+price+".",name);
        }
        async Task<bool> ShowTaxi(DriverProfile driver,KeyValuePair<string,string> country) {
            string code=country.Key;
            string name=PhoneData.TaxiName(code);
            var account=PhoneData.Account(driver,code);
            string intro=AppWelcome(name,account);
            while(trip!=null) {
                if(!account.Registered) {
                    int registration=ChoosePhoneMenu(ref intro,name,TaxiDescription(country),1,"Начать регистрацию","О приложении","Назад");
                    if(registration==0) RegisterWorkApp(driver,country);
                    else return false;
                    continue;
                }
                var order=driver.TaxiOrder;
                if(order==null || !string.Equals(order.Country,code,StringComparison.OrdinalIgnoreCase)) {
                    int menu=ChoosePhoneMenu(ref intro,name,TaxiDescription(country),2,"Найти заказы","Ранг и репутация","О приложении","Назад");
                    if(menu==1) { ShowTaxiRank(name,account); continue; }
                    if(menu!=0) return false;
                    if(car.RidingFerry!=null) { ShowResult("Поиск заказов доступен после прибытия парома.",name); continue; }
                    if(order!=null) {
                        ShowResult("Сначала завершите или отмените заказ в приложении "+PhoneData.TaxiName(order.Country)+".",name);
                        continue;
                    }
                    if(driver.FoodOrder!=null) {
                        ShowResult("Сначала завершите или отмените доставку в приложении "+driver.FoodOrder.AppName+".",name);
                        continue;
                    }
                    var transfer=TaxiRank.For(TaxiTariff.Transfer);
                    var intercity=TaxiRank.For(TaxiTariff.Intercity);
                    int category=PhoneChoose("Вид заказа","Стандартные заказы",
                        TaxiCategoryLabel(account,transfer),TaxiCategoryLabel(account,intercity),"Назад");
                    if(category<0 || category==3) continue;
                    if(category==1 && !transfer.Available(account.Reputation,administratorMode) ||
                        category==2 && !intercity.Available(account.Reputation,administratorMode)) {
                        ShowTaxiRank(name,account);
                        continue;
                    }
                    string currentCountry=CountryAccess.At(world,car.X,car.Y);
                    if(currentCountry!=null && !string.Equals(currentCountry,code,StringComparison.OrdinalIgnoreCase)) {
                        ShowResult("Эта служба принимает заказы только в своей стране. "+country.Value+".",name);
                        continue;
                    }
                    if(CountryAccess.Effective(driver,code).Status<CountryStatus.Work) {
                        ShowResult("Для заказов в этой стране нужно право на работу. Откройте «Страны и разрешения» в меню персонажа.",name);
                        continue;
                    }
                    string poolKey="taxi-"+category;
                    var pool=OrderPool.Find(account,poolKey,tripTime.Now);
                    TaxiOrder[] offered=pool==null ? null : pool.Taxi;
                    if(offered==null) {
                        SetBusy(true);
                        sound.Play(Cue.PhoneSearch);
                        bool avoidTolls=speechSettings.AvoidTolls,avoidFerries=speechSettings.AvoidFerries;
                        try {
                            var maps=new MapManager(root);
                            var currencies=money;
                            bool unlockRanks=administratorMode;
                            using(var cancel=new CancellationTokenSource())
                                offered=await LoadWithStatus("Ищу заказы такси. Escape отменяет поиск.",_=>Task.Run(()=>
                                    TaxiService.Generate(world,car,driver,currencies,maps.CountryBySource,taxiRandom,code,
                                        (TaxiCategory)category,unlockRanks,cancel.Token,avoidTolls,avoidFerries)),name,cancel);
                        } catch(OperationCanceledException) {
                            continue;
                        } finally { if(!IsDisposed) SetBusy(false); }
                        if(trip==null || IsDisposed) return false;
                        pool=new OrderPool {Slot=OrderPool.Period(tripTime.Now),Taxi=offered,AvoidTolls=avoidTolls,AvoidFerries=avoidFerries};
                        pool.SetPosition(world,car);
                        OrderPool.Store(account,poolKey,pool,SaveTripTime);
                    }
                    try { pool=await RefreshOffers(account,poolKey,pool,"Такси"); }
                    catch(OperationCanceledException) { continue; }
                    offered=pool.Taxi;
                    offered=offered.Where(item=>item.Terms.Available(account.Reputation,administratorMode) &&
                        car.Appearance>=item.Terms.MinimumAppearance && (item.Tariff!=TaxiTariff.Child || InventoryRules.HasChildSeat(driver,car)) &&
                        OrderPool.PointsAvailable(world,item.Pickup,item.Dropoff)).ToArray();
                    if(offered.Length==0) {
                        ShowResult("На включённых картах нет подходящих заказов выбранного вида. "+OrderPool.Next(tripTime.Now),name);
                        continue;
                    }
                    sound.Play(Cue.OrderFound);
                    int selected=PhoneChoose("Заказы такси. "+OrderPool.Next(tripTime.Now),offered.Select(item=>item.Describe(money,driver.CurrentNeeds,car.Appearance,driver))
                        .Concat(new[]{"Назад"}).ToArray());
                    if(selected<0 || selected==offered.Length) continue;
                    var proposal=offered[selected];
                    if(PhoneChoose(proposal.Describe(money,driver.CurrentNeeds,car.Appearance,driver),"Принять заказ","Назад")!=0) continue;
                    if(!proposal.Terms.Available(account.Reputation,administratorMode)) {
                        ShowTaxiRank(name,account);
                        continue;
                    }
                    if(car.Appearance<proposal.Terms.MinimumAppearance) {
                        ShowResult(GameLanguage.Text(
                            $"Для тарифа «{proposal.Terms.Label}» нужен внешний вид от {proposal.Terms.MinimumAppearance} процентов.",
                            $"Your car’s exterior condition must be at least {proposal.Terms.MinimumAppearance}% for {InterfaceText.Translate(proposal.Terms.Label)} rides.",$"Taryfa „{InterfaceText.Translate(proposal.Terms.Label)}” wymaga wyglądu samochodu na poziomie co najmniej {proposal.Terms.MinimumAppearance} procent."),name);
                        continue;
                    }
                    if(proposal.Tariff==TaxiTariff.Child && !InventoryRules.HasChildSeat(driver,car)) {
                        ShowResult("Для заказа с детьми необходимо детское кресло.","Такси"); continue;
                    }
                    if(!pool.Accept(driver,account,poolKey,proposal,tripTime.Now,SaveTripTime)) {
                        ShowResult("Заказ уже недоступен. Обновите список заказов.",name);
                        continue;
                    }
                    sound.Play(Cue.OrderAccept);
                    if(PhoneChoose("Заказ принят.","Построить маршрут к текущей точке","Вернуться к поездке")!=0) return true;
                    if(await RouteToTaxiPoint(proposal)) return true;
                    continue;
                }
                int action=ChoosePhoneMenu(ref intro,name+(order.OnBoard ? GameLanguage.Text(". Пассажир в машине",". Passenger on board") : GameLanguage.Text(". Подача автомобиля",". On the way to pick up the passenger")),TaxiDescription(country),4,
                    "Построить маршрут к текущей точке","Сведения о заказе","Отменить заказ","Ранг и репутация","О приложении","Назад");
                if(action==0) { if(await RouteToTaxiPoint(order)) return true; continue; }
                if(action==1) DetailScreen.Show(ActiveScreen,"Заказ такси",new[]{order.Describe(money,driver.CurrentNeeds,car.Appearance,driver),GameLanguage.Text("Следующее действие. ","Next action. ")+order.Action});
                else if(action==2) {
                    if(PhoneChoose("Отменить заказ такси?","Назад","Отменить заказ")==1) {
                        driver.TaxiOrder=null;
                        try { SaveTripTime(); } catch { driver.TaxiOrder=order; throw; }
                        ClearWorkNavigation();
                        sound.Play(Cue.OrderCancel);
                        ShowResult("Заказ отменён.",name);
                    }
                } else if(action==3) ShowTaxiRank(name,account);
                else return false;
            }
            return false;
        }
        void PlayWorkReward(bool promotion,int delay=0) {
            sound.Play(Cue.OrderComplete,delayMs:delay);
            sound.Play(Cue.MoneyReceived,delayMs:delay+550);
            if(promotion) sound.Play(Cue.RankUp,delayMs:delay+2000);
        }
        string TaxiCategoryLabel(TaxiAccount account,TaxiRank rank) {
            return InterfaceText.Translate(rank.Label)+(rank.Available(account.Reputation,administratorMode) ? "" :
                GameLanguage.Text($". Откроется при {rank.Threshold} репутации.",$". Unlocks at {rank.Threshold} reputation.",$". Dostępne od {rank.Threshold} punktów reputacji."));
        }
        void ShowTaxiRank(string name,TaxiAccount account) {
            DetailScreen.Show(ActiveScreen,"Ранг и репутация",new[]{Identity(TaxiDriver),TaxiRank.Progress(account.Reputation)});
        }
        async Task<bool> RouteToTaxiPoint(TaxiOrder order) {
            return await RouteToWorkPoint(order.Current,order.Country,"Такси");
        }
        async Task<OrderPool> RefreshOffers(TaxiAccount account,string key,OrderPool pool,string title) {
            bool tolls=speechSettings.AvoidTolls,ferries=speechSettings.AvoidFerries;
            if(pool.Empty || pool.AtPosition(world,car,tolls,ferries)) return pool;
            var fuel=pool.Food==null ? null : FuelMarket;
            SetBusy(true);
            try {
                using var cancel=new CancellationTokenSource();
                var updated=await LoadWithStatus("Проверяю маршруты заказов. Escape отменяет проверку.",_=>Task.Run(()=>
                    pool.Recheck(world,car,money,fuel,cancel.Token,tolls,ferries)),title,cancel);
                if(trip==null || OrderPool.Find(account,key,tripTime.Now)!=pool) throw new OperationCanceledException();
                OrderPool.Store(account,key,updated,SaveTripTime);
                return updated;
            } finally { if(!IsDisposed) SetBusy(false); }
        }
        async Task<bool> RouteToWorkPoint(TaxiPoint target,string country,string title) {
            var point=target.Resolve(world);
            if(point==null) {
                ShowResult("Точка заказа недоступна. Включите нужную карту. Заказ сохранён.",title);
                return false;
            }
            var previous=car.Route;
            await BuildRoute(point,country);
            if(trip==null || car.Route==null || car.Route==previous) return false;
            workNavigation=car.Route;
            return true;
        }
        void ClearWorkNavigation() {
            if(workNavigation!=null && car.Route==workNavigation) {
                car.SetRoute(null);
                routeNotice=false;
            }
            workNavigation=null;
        }
    }
}
