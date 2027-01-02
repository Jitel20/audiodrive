using System;
using System.Linq;

namespace AudioDrive {
    static class TripWarnings {
        internal static string Deadlines(DriverProfile driver,DateTimeOffset now,DateTimeOffset end) {
            string result="";
            if(GameClock.TryRead(driver.AlarmTime,out var alarm) && alarm>now && alarm<=end)
                result+=GameLanguage.Text(" За это время сработает будильник."," Your alarm will go off during this time.");
            foreach(var rental in driver.Rentals.Where(r=>r.Reserved(now) && r.Expires<=end).OrderBy(r=>r.Expires)) {
                result+=GameLanguage.Text(" Закончится аренда: "," Rental expires: ")+rental.Location.Label+".";
                if(rental.Storage.Count>0) result+=GameLanguage.Text(" В хранилище остались вещи."," You still have items in storage there.");
            }
            return result;
        }
        internal static string Study(DriverProfile driver,DateTimeOffset now,DateTimeOffset end) {
            var needs=driver.CurrentNeeds.After(end-now,driver.Gender,NeedsActivity.Awake,driver);
            return GameLanguage.Text("После занятия. ","After studying. ")+needs.Describe()+Deadlines(driver,now,end);
        }
        internal static string SkillPayback(DriverProfile driver,int level) {
            int required=Skills.Cost(level)*20;
            int remaining=Skills.Books.Where(b=>b.Kind!=SkillKind.Professional)
                .Sum(b=>Enumerable.Range(1,5).Where(i=>i>Skills.Level(driver,b.Kind)).Sum(Skills.Cost));
            return GameLanguage.Text(
                $"Чтобы окупить этот уровень при бонусе 5% без штрафов, нужно заработать {required} базового опыта.",
                $"With the extra 5% bonus and no penalties, you need {required} base XP to earn back the cost of this level.")+
                (remaining>=required ? "" : GameLanguage.Text(
                    $" На полное развитие остальных навыков требуется меньше опыта: {remaining}.",
                    $" It takes less XP to max out all your other skills: {remaining}."));
        }
        internal static string LeftBehind(RentalBase rental) =>
            rental?.Storage?.Count>0 ? GameLanguage.Text(
                $" В хранилище остались вещи. Их можно забрать после окончания аренды. Место: {rental.Location.Label}.",
                $" You left items in storage at {rental.Location.Label}. You can collect them after the rental ends.") : "";
        internal static string ExpiredStorage(DriverProfile driver,DateTimeOffset before,DateTimeOffset now) {
            if(before.Date==now.Date) return ""; // All bookings end at midnight.
            string text="";
            foreach(var r in driver.Rentals) {
                if(!r.Reserved(before) || r.Expires>now || r.Storage.Count==0) continue;
                text+=GameLanguage.Text(" Аренда завершилась."," Your rental has ended.")+LeftBehind(r);
            }
            return text;
        }
        internal static string CanInfo(InventoryItem item,Drive car) {
            if(item.Kind!=ItemKind.FuelCan || car==null) return "";
            string room=(car.Vehicle.TankLiters-car.FuelLiters).ToString("0.##",GameLanguage.Culture);
            string label=GameLanguage.Text($" В баке свободно {room} л.",$" Tank space available: {room} L.");
            if(item.FuelTenths==0) return label;
            return label+(FuelPrices.Compatible(car.Vehicle.RequiredFuel,item.FuelType) ?
                GameLanguage.Text(" Топливо подходит автомобилю."," The fuel is compatible with this car.") :
                GameLanguage.Text(" Топливо не подходит автомобилю."," The fuel is incompatible with this car."));
        }
        internal static string ShortRental(DateTimeOffset now) {
            var left=Lodging.Midnight(now).AddDays(1)-now;
            if(left.TotalHours>=8) return "";
            string remaining=left.TotalMinutes<1 ? GameLanguage.Text("меньше минуты","less than a minute") :
                GameWindow.TravelMinutes(left.TotalSeconds);
            return GameLanguage.Text(
                $" До полуночи осталось {remaining}. Сегодняшние сутки оплачиваются полностью. Можно начать аренду завтра или оплатить только сон.",
                $" Only {remaining} until midnight. You’ll pay the full daily rate for today. You can start tomorrow or pay just for sleep instead.");
        }
        internal static string SmallSnack(DriverNeeds needs,ItemKind kind) {
            if(kind!=ItemKind.HotDog && kind!=ItemKind.Coffee) return "";
            bool food=kind==ItemKind.HotDog;
            double benefit=(food ? needs.Hunger : needs.Thirst)-20;
            if(benefit<=0 || benefit>=5) return "";
            string change=benefit<0.1 ? GameLanguage.Text("менее 0,1","less than 0.1") :
                (Math.Floor(benefit*10)/10).ToString("0.#",GameLanguage.Culture);
            return GameLanguage.Text(
                (food ? "Хот-дог снизит голод" : "Кофе снизит жажду")+$" до 20%. Эффект всего {change} из 15 процентных пунктов. Предмет будет потрачен целиком.",
                (food ? "The hot dog will reduce hunger" : "The coffee will reduce thirst")+$" to 20%. You’ll get only {change} out of 15 percentage points and use up the whole item.");
        }
    }

    sealed partial class Drive {
        // Latch each threshold independently. A save made inside a refuelling
        // transaction must see the new level without changing the old latches on failure.
        const int Reserve=1,Critical=2;
        internal int FuelNotices;
        internal int CurrentFuelNotices => FuelLiters>Vehicle.TankLiters*.12 ? 0 :
            FuelLiters>Vehicle.TankLiters*.05 ? FuelNotices&Reserve : FuelNotices&(Reserve|Critical);
        internal string TakeFuelWarning() {
            FuelNotices=CurrentFuelNotices;
            if(OutOfFuel || FuelLiters>Vehicle.TankLiters*.10) return "";
            bool critical=FuelLiters<=Vehicle.TankLiters*.03;
            if((FuelNotices&(critical ? Critical : Reserve))!=0) return "";
            FuelNotices|=critical ? Reserve|Critical : Reserve;
            return critical ? GameLanguage.Text(" Критический остаток топлива. В баке 3% или меньше. F — запас хода.",
                " Critically low fuel. 3% or less left. Press F to check your range.") :
                GameLanguage.Text(" Мало топлива. В баке 10% или меньше. F — запас хода.",
                " Low fuel. 10% or less left. Press F to check your range.");
        }

        // Bounded rolling history, including idling between distance samples.
        const int Samples=5;
        readonly (double Distance,double Liters)[] history=new (double,double)[Samples];
        int sampleIndex;
        double sampleDistance,sampleLiters;
        void RecordFuelSample(double distance,double liters) {
            sampleDistance+=distance;
            sampleLiters+=liters;
            if(sampleDistance<1000) return;
            history[sampleIndex]=(sampleDistance,sampleLiters);
            sampleIndex=(sampleIndex+1)%Samples;
            sampleDistance=sampleLiters=0;
        }
        internal string FuelRange() {
            if(OutOfFuel) return "";
            double distance=sampleDistance,liters=sampleLiters;
            foreach(var sample in history) { distance+=sample.Distance; liters+=sample.Liters; }
            bool recent=distance>=1000 && liters>0;
            double consumption=recent ? liters*100000/distance : Vehicle.CombinedConsumption;
            double range=FuelLiters*100/consumption;
            string km=range<1 ? GameLanguage.Text("менее 1 км","under 1 km") :
                Math.Floor(range).ToString("0",GameLanguage.Culture)+GameLanguage.Text(" км"," km");
            return recent ? GameLanguage.Text($" Примерный запас хода по недавнему расходу: {km}.",
                $" Estimated range based on recent fuel use: {km}.") :
                GameLanguage.Text($" Запас хода по паспортному расходу: {km}.",
                $" Estimated range based on the manufacturer’s fuel consumption rating: {km}.");
        }
    }
}
