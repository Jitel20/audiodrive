using System;
using System.IO;
using System.Linq;
using System.Numerics;
using AudioDrive;

static class AuditScenarioSmoke {
    static void Check(bool success,string detail) {
        if(!success) throw new InvalidOperationException("Scenario audit: "+detail);
    }

    static void SimulateSaveFailure(Action<Action> transaction) {
        var failure=new IOException("Simulated storage error");
        try { transaction(()=>throw failure); }
        catch(IOException error) when(error==failure) { return; }
        throw new InvalidOperationException("Scenario audit: missing save or swallowed write failure");
    }

    static void VisitVenues() {
        var monday=new DateTimeOffset(2026,1,5,0,0,0,TimeSpan.FromHours(5.5));
        for(int i=0;i<7;i++) {
            var day=monday.AddDays(i);
            foreach(var schedule in new[]{"Mo-Fr","Mo-Fr; Sa-Su off"}) {
                var expected=i<5 ? OpeningState.Open : OpeningState.Closed;
                Check(OpeningHours.Evaluate(schedule,day)==expected && OpeningHours.Evaluate(schedule,day.AddDays(1).AddTicks(-1))==expected,
                    "weekday-only schedule "+schedule+" on "+day.DayOfWeek);
            }
        }
        Check(OpeningHours.Evaluate("Su 22:00-03:00",monday.AddHours(3).AddTicks(-1))==OpeningState.Open &&
            OpeningHours.Evaluate("Su 22:00-03:00",monday.AddHours(3))==OpeningState.Closed,"overnight service at week boundary");
        foreach(var type in new[]{"fuel","bank","car_wash"}) {
            var point=new Spot {Tags=new() {{"amenity",type},{"opening_hours","24/7"},{"food","yes"},{"opening_hours:kitchen","10:00-20:00"}}};
            Check(PointInteraction.CanEat(point,monday.AddHours(10)),"kitchen opens at "+type);
            Check(!PointInteraction.CanEat(point,monday.AddHours(20)) && PointInteraction.IsOpen(point,monday.AddHours(20)),
                "closed kitchen must not close "+type);
            point.Tags["opening_hours"]="12:00-16:00";
            Check(!PointInteraction.CanEat(point,monday.AddHours(11)),"kitchen cannot override closed venue "+type);
        }
        var business=new Spot {Tags=new() {{"access","customers"},{"shop","supermarket"},{"amenity","fuel"},{"tourism","hotel"}}};
        Check(PointInteraction.FuelStation(business) && PointInteraction.Shop(business) && Lodging.Matches(business)
            && FoodService.Category(business)==FoodCategory.Grocery && RoadAccess.Restricted("customers"),"customer access at venue and driveway");
        business.Tags["access"]="private";
        Check(!PointInteraction.FuelStation(business) && !PointInteraction.Shop(business) && !Lodging.Matches(business)
            && FoodService.Category(business)==null,"private businesses remain inaccessible");
        Check(!FoodService.OpenThroughPickup(business,monday,double.MaxValue) &&
            !FoodService.OpenThroughPickup(business,DateTimeOffset.MaxValue,0),"invalid pickup window");
        foreach(var flag in new[]{"abandoned","disused"}) {
            foreach(var type in new[]{"fuel","bank","atm","bureau_de_change"}) {
                var point=new Spot {Tags=new() {{"amenity",type},{"opening_hours","24/7"}}};
                Check(PointInteraction.Services.Any(s=>s.Matches(point)),"missing active "+type);
                point.Tags[flag]="yes";
                Check(!PointInteraction.Services.Any(s=>s.Matches(point)),flag+" "+type+" in nearby services");
            }
        }
    }

    static void ExchangeAndShop() {
        var money=GameCurrencies.Load(AppContext.BaseDirectory);
        Check(!money.TryAmount("JPY","1.99",out _,exact:true) && !money.TryAmount("USD","1.009",out _,exact:true),
            "excess precision in exchange amount");
        Check(money.TryAmount("USD","1.09",out var cents,exact:true) && cents==109,"valid exchange amount");
        var currencies=money.Codes;
        var target=BigInteger.Pow(10,36)+1;
        foreach(var from in currencies) foreach(var to in currencies) {
            var cost=money.RequiredMinor(target,from,to);
            Check(money.ConvertMinor(cost,from,to)>=target && money.ConvertMinor(cost-1,from,to)<target,
                "minimum exchange debit "+from+" to "+to);
        }
        var driver=new DriverProfile {Needs=new DriverNeeds {Hunger=23,Thirst=80,Alertness=67}};
        money.Credit(driver,"USD",99999);
        SimulateSaveFailure(save=>InventoryRules.Buy(driver,money,"USD",ItemKind.HotDog,3,save));
        Check(money.Balance(driver,"USD")==99999 && driver.Inventory.Count==0,"rollback bulk purchase");
        Check(InventoryRules.Buy(driver,money,"USD",ItemKind.HotDog,3,()=>{}),"buy snacks");
        var items=driver.Inventory.ToArray();
        SimulateSaveFailure(save=>InventoryRules.Eat(driver,driver.Inventory,items[1],save));
        Check(driver.CurrentNeeds.Hunger==23 && driver.Inventory.SequenceEqual(items),"restore inventory order on failed save");
        Check(InventoryRules.Eat(driver,driver.Inventory,items[1],()=>{}) &&
            !InventoryRules.Eat(driver,driver.Inventory,items[0],()=>{}) && driver.CurrentNeeds.Hunger==20 &&
            driver.CurrentNeeds.Thirst==80 && driver.CurrentNeeds.Alertness==67 && driver.Inventory.Count==2,"snack floor");
    }

    static void AcceptOrders() {
        var driver=new DriverProfile();
        var account=new TaxiAccount();
        var midnight=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.FromHours(-8));
        var now=midnight.AddTicks(-1);
        var first=new TaxiOrder();
        var other=new TaxiOrder();
        var pool=new OrderPool {Slot=OrderPool.Period(now),Taxi=new[]{first,other}};
        OrderPool.Store(account,"standard",pool,()=>{});
        Check(!pool.Accept(driver,account,"standard",first,midnight,()=>{}),"expired offer at midnight");
        SimulateSaveFailure(save=>pool.Accept(driver,account,"standard",first,now,save));
        Check(driver.TaxiOrder==null && OrderPool.Find(account,"standard",now)==pool && pool.Taxi.Length==2,"restore rejected write");
        Check(pool.Accept(driver,account,"standard",first,now,()=>{}) && driver.TaxiOrder==first,"retry on same offer");
        var remaining=OrderPool.Find(account,"standard",now);
        Check(remaining.Taxi.Single()==other && !remaining.Accept(driver,account,"standard",other,now,()=>{}),"reject simultaneous order");
        driver.TaxiOrder=null;
        Check(!pool.Accept(driver,account,"standard",first,now,()=>{}),"stale menu cannot reclaim consumed offer");
    }

    static void Drive() {
        var input=new DrivingInput();
        for(int i=0;i<20;i++) {
            input.Press(DrivingControl.LaneRight);
            input.Press(DrivingControl.LaneRight);
            input.Release(DrivingControl.LaneRight);
        }
        Check(input.Press(DrivingControl.Brake),"brake with full command buffer");
        for(int i=0;i<8;i++) Check(input.Next() is {Lane:1,Brake:true},"queued lane change while braking");
        Check(input.Next() is {Lane:0,Brake:true},"no extra maneuver after queue saturation");
        input.Press(DrivingControl.TurnRight);
        input.Clear();
        Check(input.Next()==default,"no pending controls on resume");
    }

    public static void Run() {
        Drive();
        AcceptOrders();
        ExchangeAndShop();
        VisitVenues();
    }
}
