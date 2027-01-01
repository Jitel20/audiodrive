using System;

namespace AudioDrive {
    sealed partial class Drive {
        World borderWorld;
        string borderCountry,clearedCountry;
        internal string BorderDestination {get;private set;}
        double borderDistance;
        internal bool AtBorder { get { return BorderDestination!=null && borderDistance<=4 && Speed<=0.1; } }
        internal void EnableBorders(World world) {
            borderWorld=world; borderCountry=CountryAccess.At(world,X,Y);
        }
        internal string Clearance { get { return clearedCountry; } }
        internal double ClearanceLat,ClearanceLon;
        internal void RestoreClearance(string country,double lat,double lon) {
            clearedCountry=country; ClearanceLat=lat; ClearanceLon=lon;
        }
        internal void ClearBorder() {
            if(!AtBorder) return;
            var here=borderWorld.Location==null ? Tuple.Create(X,Y) : borderWorld.Location.Geographic(X,Y);
            RestoreClearance(BorderDestination,here.Item1,here.Item2);
        }
        string CountryOn(Road road,double offset) {
            var start=road.Back.To; double t=offset/road.Length;
            return CountryAccess.At(borderWorld,start.X+(road.To.X-start.X)*t,start.Y+(road.To.Y-start.Y)*t);
        }
        void ObserveBorder() {
            if(borderWorld==null) return;
            if(clearedCountry!=null && (borderWorld.Location==null ? Math.Sqrt(Math.Pow(X-ClearanceLat,2)+Math.Pow(Y-ClearanceLon,2)) : MapLocation.Distance(borderWorld.Location.Point(ClearanceLat,ClearanceLon),X,Y))>50)
                clearedCountry=null;
            string current=CountryAccess.At(borderWorld,X,Y);
            if(current!=null && current!=borderCountry) {
                borderCountry=current;
                if(current==clearedCountry) clearedCountry=null;
            }
            string previous=BorderDestination;
            BorderDestination=null;
            if(borderCountry==null) return;
            var road=Lane; double offset=Offset,distance=0;
            double horizon=Math.Max(105,Speed*Speed/6.4+30);
            for(int i=0;i<80 && distance<horizon;i++) {
                double end=Reverse ? 0 : road.Length;
                double length=Math.Min(Math.Abs(end-offset),horizon-distance);
                int steps=Math.Max(1,(int)Math.Ceiling(length/20));
                for(int j=0;j<=steps;j++) {
                    double along=length*j/steps;
                    string target=CountryOn(road,offset+(Reverse ? -along : along));
                    if(target==null || target==borderCountry || target==clearedCountry) continue;
                    double low=Math.Max(0,along-length/steps),high=along;
                    for(int k=0;k<12;k++) {
                        double mid=(low+high)/2;
                        if(CountryOn(road,offset+(Reverse ? -mid : mid))==target) high=mid; else low=mid;
                    }
                    BorderDestination=target; borderDistance=distance+high;
                    if(borderDistance<gateDistance) { gateRoad=null; gateDistance=borderDistance; }
                    if(previous!=target) SpecialMessage("Граница страны впереди. Автомобиль остановится. Для прохождения контроля нажмите F11.");
                    return;
                }
                if(Reverse || length<Math.Abs(end-offset)) break;
                distance+=length;
                road=IntendedBranch(road);
                if(road==null) break;
                offset=0;
            }
        }
    }
    sealed partial class GameWindow {
        void ProcessBorder() {
            var driver=TaxiDriver;
            if(driver==null || !car.AtBorder) return;
            string country=car.BorderDestination;
            string name=InterfaceText.Translate(Array.Find(PhoneData.Countries(root),c=>c.Key==country).Value??country);
            if(CountryAccess.Effective(driver,country).Status==CountryStatus.None) {
                ShowResult(GameLanguage.Text($"Для въезда в {name} требуется гостевой статус.",$"Guest status is required to enter {name}.",$"Wjazd do kraju {name} wymaga statusu gościa."));
                return;
            }
            if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text(
                $"Пограничный контроль. {name}. Формальности займут от {Skills.BorderMinutes(driver,30)} до {Skills.BorderMinutes(driver,120)} минут игрового времени.",
                $"Border control. {name}. Formalities take {Skills.BorderMinutes(driver,30)} to {Skills.BorderMinutes(driver,120)} minutes of game time.",$"Kontrola graniczna. {name}. Formalności potrwają od {Skills.BorderMinutes(driver,30)} do {Skills.BorderMinutes(driver,120)} minut czasu gry."),
                "Пройти пограничный контроль","Назад")!=0) return;
            int minutes=Skills.BorderMinutes(driver,new Random().Next(30,121));
            car.ClearBorder();
            try { CommitParkedTime(tripTime.Now.AddMinutes(minutes),car); }
            catch { car.RestoreClearance(null,0,0); throw; }
            car.AdvanceParkedTime(minutes*60);
            sound.Play(Cue.Stamp);
            ShowResult(GameLanguage.Text($"Пограничный контроль завершён. Прошло {minutes} минут. Можно продолжать поездку.",
                $"Border control complete. {minutes} minutes have elapsed. You may continue driving.",$"Kontrola graniczna zakończona. Minęło {minutes} minut. Można jechać dalej."));
        }
    }
}
