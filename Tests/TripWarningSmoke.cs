using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AudioDrive;

static class TripWarningSmoke {
    static void Check(bool ok,string message) {
        if(!ok) throw new InvalidOperationException("Trip warnings: "+message);
    }
    internal static void Run() {
        var saved=GameLanguage.Code;
        try {
            var money=GameCurrencies.Load(AppContext.BaseDirectory);
            AllCurrencyPairs(money);
            foreach(string language in new[]{"ru","en"}) {
                GameLanguage.UseForSession(language);
                TollExchange(money);
                Fuel();
                Previews(money,language=="en");
                PassengerService();
            }
        } finally { GameLanguage.UseForSession(saved); }
    }
    static void AllCurrencyPairs(GameCurrencies money) {
        // 5 minor units short -> 6 with the fee. The regular bank quote
        // gives an independent reference for the minimum source amount.
        var codes=money.Codes;
        int checks=0;
        foreach(var from in codes) foreach(var to in codes) {
            if(from==to) continue;
            var required=money.RequiredMinor(6,from,to);
            var d=new DriverProfile();
            money.Credit(d,to,17);
            money.Credit(d,from,required-1);
            Check(!money.PayRoadFee(d,to,22,out _) && money.Balance(d,to)==17 &&
                money.Balance(d,from)==required-1,"short by one source unit "+from+" -> "+to);
            money.Credit(d,from,1);
            Check(money.PayRoadFee(d,to,22,out var receipt) && d.Wallet.Count==0 &&
                receipt.Contains("20%") && receipt.Contains(from) && receipt.Contains(to),"exact minimum "+from+" -> "+to);
            checks++;
        }
        Console.WriteLine($"Toll exchange: {checks} currency pairs, exact minimum and one unit short.");
    }
    static void TollExchange(GameCurrencies money) {
        var d=new DriverProfile();
        money.Credit(d,"USD",50);
        money.Credit(d,"EUR",100);
        Check(!money.Debit(d,"USD",51),"ordinary purchases do not exchange");
        Check(money.PayRoadFee(d,"USD",50,out var receipt) && receipt=="" && money.Balance(d,"EUR")==100,
            "no penalty in local currency");
        money.Credit(d,"USD",250);
        money.Credit(d,"EUR",1000);
        var dues=new Dictionary<string,BigInteger>{{"USD",350},{"EUR",900}};
        var required=money.RequiredMinor(120,"EUR","USD");
        Check(money.PayRoadFees(d,dues,out receipt) && receipt.Contains("20%") && receipt.Contains("USD") && receipt.Contains("EUR") &&
            money.Balance(d,"EUR")==200-required && money.Balance(d,"USD")==0,"deduct fee from shortfall only");
        if(GameLanguage.Code=="en") LocalizationSmoke.English(receipt);
        d=new DriverProfile();
        money.Credit(d,"USD",99);
        money.Credit(d,"GBP",40);
        money.Credit(d,"EUR",40);
        money.Credit(d,"JPY",210);
        var original=d.Wallet;
        Check(!money.PayRoadFee(d,"USD",325,out receipt) && receipt=="" && d.Wallet==original &&
            money.Balance(d,"GBP")==40 && money.Balance(d,"USD")==99,"insufficient foreign funds leave every balance intact");
        Check(money.PayRoadFee(d,"USD",250,out receipt) && receipt.Contains("GBP") && receipt.Contains("JPY") &&
            money.Balance(d,"EUR")==40,"largest equivalent balances first");
        d=new DriverProfile();
        BigInteger huge=BigInteger.Pow(10,35);
        var charge=money.RequiredMinor(huge*6/5,"KWD","JPY");
        money.Credit(d,"KWD",charge-1);
        Check(!money.PayRoadFee(d,"JPY",huge,out _) && money.Balance(d,"KWD")==charge-1,"no rounding down");
        money.Credit(d,"KWD",1);
        Check(money.PayRoadFee(d,"JPY",huge,out _) && d.Wallet.Count==0,"zero and three decimal currencies, large balances");
    }

    static void Fuel() {
        var map=Training.BuildCruiseCourse();
        var car=new Drive(map);
        car.RestoreFuel(5.01);
        Check(car.TakeFuelWarning()=="" && car.FuelRange().Contains("73"),"rated range before the first kilometer");
        car.RestoreFuel(5);
        Check(car.TakeFuelWarning().Contains("10%") && car.TakeFuelWarning()=="","reserve once");
        Check(car.AddFuel(FuelKind.AI95,1) && car.CurrentFuelNotices!=0,"exactly 12% does not rearm");
        car.RestoreFuel(1.5);
        Check(car.TakeFuelWarning().Contains("3%") && car.TakeFuelWarning()=="","critical once");
        Check(car.AddFuel(FuelKind.AI92,1) && car.TakeFuelWarning()=="","exactly 5% does not rearm");
        car.RestoreFuel(1.49);
        Check(car.TakeFuelWarning()=="" && car.AddFuel(FuelKind.AI92,1.1) && car.TakeFuelWarning()=="","small refill rearms only critical");
        car.RestoreFuel(1.49);
        Check(car.TakeFuelWarning().Contains("3%"),"critical repeated after recovery");
        Check(car.AddFuel(FuelKind.AI95,5) && car.TakeFuelWarning()=="" && car.CurrentFuelNotices==0,"refill above 12% rearms both");
        car.RestoreFuel(5.02);
        int count=0;
        for(int frame=0;frame<2000 && car.Travel<1100;frame++) {
            for(int i=0;i<10;i++) car.Tick(.03,true,false,false);
            if(car.TakeFuelWarning()!="") count++;
        }
        Check(car.Travel>=1000 && count==1 && car.FuelRange().Contains(GameLanguage.Text("недавнему","recent")),"fast time and measured consumption");
        car.RestoreFuel(0);
        Check(car.FuelRange()=="" && car.TakeFuelWarning()=="","empty tank has separate alert");
    }

    static void Previews(GameCurrencies money,bool english) {
        var now=new DateTimeOffset(2027,1,2,23,55,0,TimeSpan.Zero);
        var driver=new DriverProfile {Gender="Мужской",AlarmTime=GameClock.Stamp(now.AddHours(5))};
        driver.Rentals.Add(new RentalBase {Location=new TaxiPoint{Name="Hotel"},End=GameClock.Stamp(now.AddMinutes(5)),Storage=new(){new InventoryItem()}});
        var preview=TripWarnings.Study(driver,now,now.AddHours(5));
        Check(preview.Contains("Hotel") && preview.Contains(english ? "alarm" : "будильник") && preview.Contains("25%") &&
            preview.Contains("40%") && driver.CurrentNeeds.Hunger==0,"study previews, midnight and inclusive alarm");
        var midnight=now.AddMinutes(5);
        Check(TripWarnings.ExpiredStorage(driver,now,midnight).Contains("Hotel") &&
            TripWarnings.ExpiredStorage(driver,midnight,midnight.AddDays(1))=="","storage at expiry only");
        driver.Rentals[0].Cancelled=true;
        Check(TripWarnings.Deadlines(driver,now,now.AddHours(4))=="","ignore canceled rental and later alarm");
        Check(TripWarnings.ShortRental(now).Contains("5") && TripWarnings.ShortRental(now.AddHours(-8))=="","late booking only");
        Check(TripWarnings.SkillPayback(driver,5).Contains("20000"),"payback basis");
        var needs=new DriverNeeds {Hunger=21,Thirst=25};
        Check(TripWarnings.SmallSnack(needs,ItemKind.HotDog)!="" && TripWarnings.SmallSnack(needs,ItemKind.Coffee)=="" &&
            TripWarnings.SmallSnack(needs,ItemKind.FuelCan)=="","quick-use boundaries");
        Check(TaxiRank.LostTariffs(driver,81,79)=="","no alert for locked fares");
        driver.TaxiApps["US"]=new TaxiAccount {Registered=true,Reputation=750};
        string lost=TaxiRank.LostTariffs(driver,80,79.99);
        Check(lost.Contains("80%") && lost.Contains("79%") && TaxiRank.LostTariffs(driver,81,80)=="" &&
            TaxiRank.LostTariffs(driver,79,78)=="" && TaxiRank.LostTariffs(driver,79,81)=="","single alert on actual loss");
        var car=new Drive(Training.BuildCruiseCourse());
        car.RestoreFuel(42);
        var can=new InventoryItem {Kind=ItemKind.FuelCan,FuelTenths=20,FuelType=FuelKind.Diesel};
        var label=TripWarnings.CanInfo(can,car);
        Check(label.Contains("8") && label.Contains(english ? "incompatible" : "не подходит"),"can contents and fuel compatibility");
        var cost=GameWindow.GovernmentPickupCost(new FoodOrder {Country="PL",Currency="PLN",PickupMeters=1000},money,
            new FuelPrices(AppContext.BaseDirectory),car.Vehicle);
        Check(cost.Contains("PLN") && cost.Contains("068"),"uncompensated government pickup");
        if(english) {
            LocalizationSmoke.English(cost);
            LocalizationSmoke.English(label);
            LocalizationSmoke.English(preview);
            LocalizationSmoke.English(lost);
            LocalizationSmoke.English(TripWarnings.ShortRental(now));
            LocalizationSmoke.English(TripWarnings.SmallSnack(needs,ItemKind.HotDog));
        }
    }
    static void PassengerService() {
        var bus=TransitSpec.All.First(s=>s.Mode=="bus");
        var subway=TransitSpec.All.First(s=>s.Mode=="subway");
        var line=new TransitLine {Calls=Enumerable.Range(0,5).Select(i=>new TransitCall {Stop=new TransitStop()}).ToArray()};
        var job=new TransitRun {Index=1,Served=1,Exits=new int[5]};
        Check(job.MissWarning(line,bus)=="" && TransitRun.MinimumServed(5)==4,"five stops allow one miss");
        line.Calls[2].Stop.Request=true;
        Check(job.MissWarning(line,bus)!="" && job.MissWarning(line,subway)=="","request stop may be skipped on bus only");
        job.Exits[2]=1;
        Check(job.MissWarning(line,bus)=="","passenger already needs the request stop");
        job.Exits[2]=0;
        job.Next(true);
        Check(job.MissWarning(line,bus).Contains(GameLanguage.Text("сорвёт","fail")),"no misses left");
        job.Passing=true;
        Check(job.MissWarning(line,bus).Contains(GameLanguage.Text("слишком много","too many")),"no passengers at optional stop");
        job.Index=4; job.Passing=false; job.Served=3; job.Ready=true;
        Check(!job.Success && job.FailureReason().Contains("4"),"3/4 fails");
        job.Served=4;
        Check(job.Success && job.MissWarning(line,bus)=="","4/5 passes");
    }
}
