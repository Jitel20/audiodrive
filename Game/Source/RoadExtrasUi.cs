using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed partial class GameWindow {
        void NavigatorSettings() {
            ChoiceScreen.Interact(ActiveScreen,"Настройки навигатора",new object[]{"Избегать платных дорог. "+Toggle(speechSettings.AvoidTolls),"Назад"},
                (screen,selected)=>{
                    if(selected!=0) return false;
                    speechSettings.AvoidTolls=!speechSettings.AvoidTolls;
                    SaveSpeechSettings();
                    screen.UpdateItem(0,"Избегать платных дорог. "+Toggle(speechSettings.AvoidTolls));
                    return true;
                });
        }
        async Task NearbyRestAreas() {
            var points=RoadRest.Near(world,car.X,car.Y,20000).Take(30).ToArray();
            if(points.Length==0) { SpeakStatus("На включённых картах в радиусе 20 км нет мест отдыха или карманов.",SpeechGroup.Requested); return; }
            int choice=ChoiceScreen.Choose(ActiveScreen,"Места отдыха и карманы",points.Select(point=>point.Name+". "+
                RoadRest.Label(point.Tags)+". "+Math.Round(MapLocation.Distance(point,car.X,car.Y))+" м по прямой.")
                .Concat(new[]{"Назад"}).ToArray());
            if(choice>=0 && choice<points.Length) await BuildRoute(points[choice]);
        }
        string RestAt(Spot point) {
            if(RoadRest.Emergency(point)) return "Аварийный карман. Здесь можно остановиться в аварийной ситуации.";
            if(tripProfiles==null) return "Место остановки доступно. Отдых с восстановлением бодрости доступен в поездке за персонажа.";
            if(ChoiceScreen.Choose(ActiveScreen,point.Name,"Отдохнуть 30 минут","Назад")!=0) return null;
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
            money.TryCurrencyFor(TollCountry(toll,point),out local);
            return toll.Price(money,local,out currency,out amount);
        }
        string RouteFees(RoutePlan route) {
            var amounts=new Dictionary<string,BigInteger>();
            bool unknown=false;
            for(int i=1;i<route.Roads.Length;i++) {
                var previous=route.Roads[i-1];
                var next=route.Roads[i];
                var toll=RoadToll.At(previous,next);
                if(toll==null || i==1 && toll.Key(previous,next)==car.PaidTollKey) continue;
                string currency;
                BigInteger amount,total;
                if(!TryTollPrice(toll,previous.To,out currency,out amount)) { unknown=true; continue; }
                amounts.TryGetValue(currency,out total);
                amounts[currency]=total+amount;
            }
            if(amounts.Count==0 && !unknown) return "";
            var parts=amounts.Select(item=>money.DescribeAmount(item.Key,item.Value)).ToList();
            if(unknown) parts.Add("часть стоимости неизвестна");
            return " Плата за проезд: "+string.Join(", ",parts)+".";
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
            if(ChoiceScreen.Choose(ActiveScreen,"Пункт оплаты. Стоимость проезда "+price+".","Оплатить проезд","Назад")!=0) return;
            try {
                if(!car.PayToll(driver,money,currency,amount,SaveTripTime)) {
                    ShowResult("Недостаточно средств или автомобиль уже не у пункта оплаты. Стоимость проезда "+price+".","Платная дорога");
                    return;
                }
            }
            catch(Exception error) {
                ShowResult("Не удалось сохранить оплату. "+error.Message,"Платная дорога");
                return;
            }
            sound.Play(Cue.GateOpen);
            SpeakStatus("Проезд оплачен. "+price+".",SpeechGroup.Requested);
        }
    }
}
