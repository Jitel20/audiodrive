using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed partial class GameWindow {
        void NavigatorSettings() {
            ChoiceScreen.Interact(ActiveScreen,"Настройки навигатора",new object[]{"Избегать платных дорог. "+Toggle(speechSettings.AvoidTolls),
                "Избегать паромных переправ. "+Toggle(speechSettings.AvoidFerries),"Назад"},(screen,selected)=>{
                if(selected==0) {
                    speechSettings.AvoidTolls=!speechSettings.AvoidTolls;
                    screen.UpdateItem(0,"Избегать платных дорог. "+Toggle(speechSettings.AvoidTolls));
                } else if(selected==1) {
                    speechSettings.AvoidFerries=!speechSettings.AvoidFerries;
                    screen.UpdateItem(1,"Избегать паромных переправ. "+Toggle(speechSettings.AvoidFerries));
                } else return false;
                SaveSpeechSettings(); return true;
            });
        }
        async Task NearbyServices() {
            const int radius=20000;
            var services=PointInteraction.Services;
            int category;
            while((category=ChoiceScreen.Choose(ActiveScreen,"Места рядом",services.Select(item=>item.Label).Concat(new[]{"Назад"}).ToArray()))>=0 && category<services.Length) {
                var points=PointInteraction.Nearby(world,car.X,car.Y,radius,services[category]);
                if(points.Length==0) { ShowResult("В радиусе 20 км нет подходящих точек."); continue; }
                int page=0;
                const int size=50;
                while(true) {
                    var visible=points.Skip(page*size).Take(size).ToArray();
                    var items=visible.Select(place=>place.DisplayName+". "+GameLanguage.Meters(MapLocation.Distance(place,car.X,car.Y),shortRussian:true)+GameLanguage.Text(" по прямой. "," in a straight line. ")+
                        (PointInteraction.Availability(place,tripTime.Now,out _,services[category])==OpeningState.Open ? "Открыто." : "Сейчас недоступно.")).ToList();
                    int prev=-1,next=-1;
                    if(page>0) { prev=items.Count; items.Add("Предыдущая страница"); }
                    if((page+1)*size<points.Length) { next=items.Count; items.Add("Следующая страница"); }
                    items.Add("Назад");
                    int chosen=ChoiceScreen.Choose(ActiveScreen,services[category].Label+". Найдено "+points.Length+".",items.ToArray());
                    if(chosen<0 || chosen==items.Count-1) break;
                    if(chosen==prev) { page--; continue; }
                    if(chosen==next) { page++; continue; }
                    var point=visible[chosen];
                    string hours;
                    var state=PointInteraction.Availability(point,tripTime.Now,out hours,services[category]);
                    string address=MapLocation.PlaceAddress(world,point);
                    string summary=point.DisplayName+(address=="" ? "" : ", "+address)+". "+
                        InterfaceText.Translate(state==OpeningState.Open ? "Открыто." : state==OpeningState.Closed ? "Закрыто." : "Часы работы не определены.")+" "+InterfaceText.Translate(hours)+".";
                    int action=ChoiceScreen.Choose(ActiveScreen,summary,"Построить маршрут","Подробнее","Назад");
                    if(action==0) { var old=car.Route; await BuildRoute(point); if(car.Route!=null && car.Route!=old) return; }
                    if(action==1) DetailScreen.Show(ActiveScreen,"Информация о месте",new[]{summary,
                        "Расстояние по прямой: "+Math.Round(MapLocation.Distance(point,car.X,car.Y))+GameLanguage.Text(" м."," m.")}.Concat(LandmarkCatalog.Tags(point)));
                }
            }
        }
        string RestOnShoulder() {
            int[] minutes={15,30,60,120};
            int selected=ChoiceScreen.Choose(ActiveScreen,"Обочина дороги",minutes.Select(m=>GameLanguage.Text("Отдохнуть ","Rest for ")+m+GameLanguage.Text(" минут"," minutes")).Concat(new[]{"Назад"}).ToArray());
            if(selected<0 || selected>=minutes.Length) return null;
            string warning=AdvanceAtBase(TimeSpan.FromMinutes(minutes[selected]),NeedsActivity.Resting);
            return (GameLanguage.Text("Прошло ","Time elapsed: ")+minutes[selected]+GameLanguage.Text(" минут. "," minutes. ")+FormatTime(tripTime.Now)+" "+warning).TrimEnd();
        }
        string RestAt(Spot point) {
            if(tripProfiles==null) return "Место остановки доступно. Отдых с восстановлением бодрости доступен в поездке за персонажа.";
            if(RoadRest.Bay(point)) {
                if(ChoiceScreen.Choose(ActiveScreen,point.DisplayName,"Поспать в машине. 8 часов","Назад")!=0) return null;
                string sleepWarning=AdvanceAtBase(TimeSpan.FromHours(8),NeedsActivity.Sleeping);
                sound.Play(Cue.Yawn);
                return ("Вы поспали в машине 8 часов. Бодрость 100 процентов. "+FormatTime(tripTime.Now)+" "+sleepWarning).TrimEnd();
            }
            if(ChoiceScreen.Choose(ActiveScreen,point.DisplayName,"Отдохнуть 30 минут","Назад")!=0) return null;
            string warning=AdvanceAtBase(TimeSpan.FromMinutes(30),NeedsActivity.Resting);
            return ("Прошло 30 минут. Текущая бодрость: "+Math.Round(tripProfiles.Active.CurrentNeeds.Alertness)+"%. "+warning).TrimEnd();
        }
        string TollCountry(RoadToll toll,Spot point) {
            if(money==null) money=GameCurrencies.Load(root);
            string local,country=trainingTrip ? "US" : CountryAccess.At(world,point.X,point.Y);
            if(money.TryCurrencyFor(country,out local)) return country;
            if(money.TryCurrencyFor(toll.Country,out local)) return toll.Country;
            return new MapManager(root).CountryBySource(toll.Source);
        }
        bool TryTollPrice(RoadToll toll,Spot point,out string currency,out BigInteger amount) {
            string local;
            money=money??GameCurrencies.Load(root);
            string country=TollCountry(toll,point);
            money.TryCurrencyFor(country,out local);
            return toll.Price(money,local,out currency,out amount,country);
        }
        string RouteFees(RoutePlan route) {
            var amounts=new Dictionary<string,BigInteger>();
            bool unknown=false;
            var journey=car.TollJourney==null ? null : car.TollJourney.Copy();
            Action<string,BigInteger> add=(currency,amount)=>{
                BigInteger total;
                amounts.TryGetValue(currency,out total);
                amounts[currency]=total+amount;
            };
            for(int i=0;i<route.Roads.Length;i++) {
                var previous=route.Roads[i];
                double start=i!=0 ? 0 : previous==car.Lane ? car.Offset : car.Lane.Length-car.Offset;
                double end=i==route.Roads.Length-1 ? route.DestinationOffset : previous.Length;
                if(journey!=null && previous.Toll!=null) journey.Meters+=Math.Max(0,end-start);
                if(i==route.Roads.Length-1) break;
                var next=route.Roads[i+1];
                if(journey!=null && previous.Toll!=null) {
                    if(next.Toll==null) { add(journey.Currency,journey.Balance); journey=null; }
                    continue;
                }
                var toll=RoadToll.At(previous,next);
                if(toll==null || i==0 && toll.Key(previous,next)==car.PaidTollKey) continue;
                string currency;
                BigInteger amount;
                if(!TryTollPrice(toll,previous.To,out currency,out amount)) { unknown=true; continue; }
                add(currency,amount);
                if(next.Toll!=null) journey=new TollJourney {Currency=currency,
                    Rate=amount.ToString(System.Globalization.CultureInfo.InvariantCulture)};
            }
            if(journey!=null) add(journey.Currency,journey.Balance);
            if(amounts.Count==0 && !unknown) return "";
            var parts=amounts.Select(item=>money.DescribeAmount(item.Key,item.Value)).ToList();
            if(unknown) parts.Add(GameLanguage.Text("часть стоимости неизвестна","part of the cost is unknown"));
            return GameLanguage.Text(" Плата за проезд: "," Tolls: ")+string.Join(", ",parts)+".";
        }
        bool SettleRoadToll(TollJourney journey) {
            if(money==null) money=GameCurrencies.Load(root);
            var wallet=tripProfiles==null ? sessionWallet : tripProfiles.Active;
            string price=money.DescribeAmount(journey.Currency,journey.Balance);
            var previous=wallet?.Wallet;
            if(wallet==null || !money.PayRoadFee(wallet,journey.Currency,journey.Balance,out var receipt)) {
                Say(GameLanguage.Text(
                    $"Для съезда нужно оплатить {price}. Недостаточно средств с учётом автообмена. F11 — повторить оплату.",
                    $"You owe {price} to exit. Insufficient funds even with automatic exchange. Press F11 to retry."),true,SpeechGroup.Warning);
                return false;
            }
            try { SaveTripTime(); }
            catch(Exception error) {
                wallet.Wallet=previous;
                Say("Не удалось сохранить оплату. "+error.Message+" Нажмите F11.",true,SpeechGroup.Warning);
                return false;
            }
            // A notification failure cannot undo an already saved debit.
            try {
                Say(GameLanguage.Text("За оставшееся расстояние списано ","Toll for the remaining distance: ")+price+"."+receipt,false,SpeechGroup.Requested);
                sound.Play(Cue.Cash);
            } catch(Exception error) { Diagnostics.Record(root,"toll.notification",error); }
            return true;
        }
        void PayRoadToll() {
            var toll=car.UpcomingToll;
            string currency;
            BigInteger amount;
            if(!TryTollPrice(toll,car.TollApproach.To,out currency,out amount)) {
                ShowResult("На карте не удалось определить валюту пункта оплаты.","Платная дорога");
                return;
            }
            var driver=PointWallet(TollCountry(toll,car.TollApproach.To)??"US");
            string price=money.DescribeAmount(currency,amount);
            if(ChoiceScreen.Choose(ActiveScreen,"Пункт оплаты. Тариф за первый километр "+price+".","Оплатить","Назад")!=0) return;
            string receipt;
            try {
                if(!car.PayToll(driver,money,currency,amount,SaveTripTime,out receipt)) {
                    ShowResult(car.AtToll ? GameLanguage.Text(
                        $"Недостаточно средств с учётом автообмена. Стоимость проезда {price}.",
                        $"Insufficient funds even with automatic exchange. Toll: {price}.") :
                        GameLanguage.Text("Автомобиль уже не у пункта оплаты.","You’re no longer at the toll booth."),"Платная дорога");
                    return;
                }
            }
            catch(Exception error) {
                ShowResult("Не удалось сохранить оплату. "+error.Message,"Платная дорога");
                return;
            }
            sound.Play(Cue.GateOpen);
            sound.Play(Cue.Cash,delayMs:600);
            SpeakStatus(GameLanguage.Text("Проезд оплачен. ","Toll paid. ")+price+"."+receipt,SpeechGroup.Requested);
        }
    }
}
