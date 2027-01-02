using System;
using System.IO;
using System.Linq;
using AudioDrive;

static class AuditEdgeSmoke {
    static void Check(bool ok,string message) {
        if(!ok) throw new InvalidOperationException("Edge scenario: "+message);
    }

    static void TowToCompatibleStation(string root) {
        string file=Path.Combine(root,"tow.osm");
        File.WriteAllText(file,@"<osm version='0.6'>
          <node id='1' lat='0' lon='0'/><node id='2' lat='0' lon='0.01'/>
          <node id='3' lat='0.00001' lon='0.008'>
            <tag k='amenity' v='fuel'/><tag k='name' v='Station'/><tag k='addr:country' v='US'/>
            <tag k='fuel:octane_95' v='yes'/><tag k='opening_hours' v='24/7'/>
          </node>
          <way id='10'><nd ref='1'/><nd ref='2'/><tag k='highway' v='primary'/><tag k='name' v='Main'/></way>
        </osm>");
        var map=MapImport.Load(new[]{file},0,0,_=>{});
        var road=map.Junctions.SelectMany(j=>j.Roads).First(r=>r.MappedForward);
        var car=new Drive(map);
        car.SetStart(road,0);
        car.RestoreFuel(0);
        car.RestoreAppearance(42.25);
        car.WindowsOpen=true;
        car.Accessories.Add(ItemKind.ChildSeat);
        var now=DateTimeOffset.UnixEpoch;
        var plan=RoadsidePlan.Find(map,car,"US",false,_=>null,now);
        Check(plan?.Station.Name=="Station","tow a 92 RON vehicle to a 95 RON station");
        Check(RoadsidePlan.Find(map,car,"US",true,_=>null,now)==null,"delivery still requires the specified grade");
        var arrival=car.TransportTo(map,plan.Route.Roads.Last(),plan.Route.DestinationOffset);
        Check(!arrival.EngineRunning && arrival.FuelLiters==0 && arrival.Appearance==42.25 &&
            arrival.WindowsOpen && arrival.Accessories.Single()==ItemKind.ChildSeat,"tow vehicle state");
        Check(MapLocation.Distance(plan.Station,arrival.X,arrival.Y)<=PointInteraction.Radius,"tow within F11 range");
        var station=plan.Station;
        station.Tags.Remove("fuel:octane_95");
        station.Tags["fuel:diesel"]="yes";
        Check(RoadsidePlan.Find(map,car,"US",false,_=>null,now)==null,"reject diesel-only destination for petrol vehicle");
    }

    static void BorderAndProfileSwitch(string root) {
        var map=new World {Location=new MapLocation(0,0,111195)};
        var start=new Spot {X=0};
        var end=new Spot {X=500};
        MapImport.Connect(start,end,"Border road","asphalt",0);
        map.JunctionData.AddRange(new[]{start,end});
        foreach(var (left,right,country) in new[]{(-10,50,"IT"),(50,510,"BR")}) {
            var ring=new[]{new GeoPoint {X=left,Y=-10},new GeoPoint {X=right,Y=-10},new GeoPoint {X=right,Y=10},
                new GeoPoint {X=left,Y=10},new GeoPoint {X=left,Y=-10}};
            map.Administration.Add(new AdministrativeArea(country,2,new[]{ring},new GeoPoint[0][],country));
        }
        map.Start=start;
        map.Index();
        var car=new Drive(map);
        car.EnableBorders(map);
        for(int i=0;i<2000 && !car.AtBorder;i++) car.Tick(0.03,true,false,false);
        Check(car.AtBorder && BaseTransfer.Plan(map,car,end).Arrival==null,"no transfer through uncleared border");
        car.ClearBorder();
        var roster=new DriverProfiles();
        var first=roster.Add("Alex","Мужской","IT");
        first.VehiclePosition=ParkedVehicle.Capture(map,car);
        var second=roster.Add("Jo","Женский","BR");
        second.Inventory.Add(new InventoryItem {Kind=ItemKind.FuelCan,FuelTenths=197});
        roster.Save(root);
        roster.ActiveId=first.Id;
        roster.Checkpoint(root);
        var loaded=DriverProfiles.Load(root);
        Check(loaded.Active.Id==first.Id && loaded.Active.Inventory.Count==0 &&
            loaded.Drivers.Single(d=>d.Id==second.Id).Inventory.Single().FuelTenths==197,"separate profile state at switch");
        var restored=loaded.Active.VehiclePosition.Restore(map);
        Check(restored?.Clearance=="BR","permission survives profile change");
        var transfer=BaseTransfer.Plan(map,restored,end);
        Check(transfer.Arrival!=null && transfer.Arrival.X>450,"return after already clearing this border");
        Check(restored.Clearance=="BR" && restored.X<50,"planning does not consume original permission");
        Check(transfer.Arrival.Clearance==null,"permission consumed once across border");
    }

    static void TollDebtAndFuel(string root) {
        var map=new World {Start=new Spot(),HasTolls=true,Location=new MapLocation(0,0,111195)};
        Road Edge(Spot a,int y,long id) {
            var b=new Spot {Y=y};
            map.JunctionData.Add(b);
            MapImport.Connect(a,b,"Main","asphalt",1,1.625,id,traffic:TrafficRules.Read(new(){{"lanes","1"}},"primary",1));
            return a.Roads.Last();
        }
        map.JunctionData.Add(map.Start);
        var approach=Edge(map.Start,90,1);
        var section=Edge(approach.To,2590,2);
        var after=Edge(section.To,2900,3);
        section.Toll=RoadToll.ReadWay(new(){{"toll","yes"}},"",true);
        map.Index();
        var money=GameCurrencies.Load(AppContext.BaseDirectory);
        var roster=new DriverProfiles();
        var driver=roster.Add("Driver","Мужской","US");
        var car=new Drive(map);
        for(int i=0;i<2000 && !car.AtToll;i++) car.Tick(.03,true,false,false);
        Check(car.AtToll && !car.PayToll(driver,money,"USD",100,()=>{}),"empty wallet cannot pay at entry");
        var entryCharge=money.RequiredMinor(120,"EUR","USD");
        money.Credit(driver,"EUR",entryCharge);
        var before=driver.Wallet;
        try {
            car.PayToll(driver,money,"USD",100,()=>throw new IOException());
            throw new Exception("Expected a failed write");
        } catch(IOException) {}
        Check(driver.Wallet==before && money.Balance(driver,"EUR")==entryCharge && car.AtToll,"failed entry restores original currency");
        Check(car.PayToll(driver,money,"USD",100,()=>{},out var receipt) && receipt.Contains("20%") &&
            money.Balance(driver,"EUR")==0 && !car.PayToll(driver,money,"USD",100,()=>{}),"automatic conversion pays entry once");
        money.Credit(driver,"USD",149);
        section.TollAtEnd=RoadToll.ReadPoint(new Spot {OsmId=309,Tags=new(){{"barrier","toll_booth"}}},true);
        car.SettleToll=journey=>money.PayRoadFee(driver,journey.Currency,journey.Balance,out _);
        for(int i=0;i<12000 && !car.TollExitPending;i++) car.Tick(.03,true,false,false);
        Check(car.TollExitPending && !car.FinishToll() && car.TollJourney.Balance==150 &&
            money.Balance(driver,"USD")==149 && money.Balance(driver,"EUR")==0,"one cent short at exit");
        car.RestoreFuel(4.9);
        Check(car.TakeFuelWarning().Contains("10%"),"reserve at the exit");
        driver.VehiclePosition=ParkedVehicle.Capture(map,car);
        roster.Save(root);
        driver=DriverProfiles.Load(root).Active;
        var restored=driver.VehiclePosition.Restore(map);
        Check(restored.TollExitPending && restored.TollJourney.Balance==150,"F11 can retry immediately after loading");
        Check(restored.TakeFuelWarning()=="" && restored.FuelNotices!=0,"restart does not duplicate the reserve notice");
        restored.SettleToll=trip=>throw new IOException("Simulated settlement failure");
        try { restored.FinishToll(); } catch(IOException) {}
        Check(restored.TollExitPending && restored.TollJourney?.Balance==150,"exception cannot erase unpaid distance");
        money.Credit(driver,"EUR",3);
        int attempts=0;
        restored.SettleToll=trip=>{ attempts++; return money.PayRoadFee(driver,trip.Currency,trip.Balance,out _); };
        Check(restored.FinishToll() && !restored.TollExitPending && restored.FinishToll() &&
            attempts==1 && money.Balance(driver,"USD")==0 && money.Balance(driver,"EUR")==1,"cover only missing cent and settle once");
        restored=ParkedVehicle.Capture(map,restored).Restore(map);
        restored.ToggleIgnition();
        for(int i=0;i<500 && restored.Lane!=after;i++) restored.Tick(.03,true,false,false);
        Check(restored.Lane==after && restored.TollJourney==null,"no second payment at the mapped exit booth");

        section.Control=new RoadControl {Kind=ControlKind.Stop};
        var stop=new Drive(map);
        stop.SetStart(section,2490);
        stop.Speed=11;
        stop.TollJourney=new TollJourney {Currency="USD",Rate="100",Meters=2490};
        for(int i=0;i<100 && stop.Speed>0;i++) stop.Tick(.03,true,false,false);
        Check(stop.Speed==0 && stop.Travel>0 && Math.Abs(stop.TollJourney.Meters-2490-stop.Travel)<1e-6,
            "distance to the stop line counts on a paid road");
        var normal=new Drive(map);
        var skilled=new Drive(map) {SkillDriver=new DriverProfile()};
        skilled.SkillDriver.SkillLevels["Fuel"]=5;
        for(int i=0;i<100;i++) {
            normal.Tick(.03,true,false,false);
            skilled.Tick(.03,true,false,false);
        }
        Check(normal.FuelUsed>0 && Math.Abs(skilled.FuelUsed-normal.FuelUsed*.85)<1e-8 &&
            Math.Abs(normal.FuelUsed+normal.FuelLiters-normal.Vehicle.TankLiters)<1e-8,"economical driving conserves fuel");
        var idle=new Drive(map);
        idle.RestoreFuel(.0001);
        for(int i=0;i<100;i++) idle.Tick(.03,false,false,false);
        Check(idle.OutOfFuel && !idle.EngineRunning && Math.Abs(idle.FuelUsed-.0001)<1e-8 &&
            idle.ToggleIgnition()==IgnitionResult.NoFuel && idle.AddFuel(FuelKind.AI95,1) &&
            idle.ToggleIgnition()==IgnitionResult.Starting,"idle fuel depletion and restart");
    }

    static void TrainingAndActivities() {
        var money=GameCurrencies.Load(AppContext.BaseDirectory);
        var profiles=new DriverProfiles();
        var expected=new[]{
            new[]{SkillKind.Passenger},new[]{SkillKind.Courier},new[]{SkillKind.Professional,SkillKind.Modesty},
            new[]{SkillKind.Stamina,SkillKind.Modesty,SkillKind.Capacity},new[]{SkillKind.Fuel,SkillKind.CarCare},
            new[]{SkillKind.Trade,SkillKind.Economy},Array.Empty<SkillKind>()
        };
        for(int i=0;i<expected.Length;i++) {
            var driver=profiles.Add("Driver","Женский","US");
            var activity=StartingActivity.All[i];
            activity.Grant(driver,money);
            StartingActivity.All[(i+1)%expected.Length].Grant(driver,money);
            Check(driver.SkillLevels.Count==expected[i].Length && expected[i].All(kind=>Skills.Level(driver,kind)==2)
                && driver.InventoryCapacity==(i==3 ? 14 : 10) && money.Balance(driver,"USD")== (i==6 ? 150000 : 100000),
                "starting bonuses are granted once for "+activity.Name);
            Check(driver.TaxiApps.Count==(i==0 ? 1 : 0) && driver.FoodApps.Count==(i==1 ? 1 : 0),"only applicable apps granted");
            if(i==0) Check(driver.TaxiApps["US"].Registered &&
                TaxiRank.Current(driver.TaxiApps["US"].Reputation).Tariff==TaxiTariff.Comfort,"taxi rank");
            if(i==1) Check(driver.FoodApps["US"].Registered &&
                FoodRank.Current(driver.FoodApps["US"].Reputation)==FoodRank.For(FoodCategory.Cafe),"courier rank");
        }
        var student=profiles.Add("Student","Мужской","US");
        var time=DateTimeOffset.UnixEpoch;
        student.Experience=2600;
        bool Learn(LearningPlace place,Action<DateTimeOffset> commit) =>
            Skills.Learn(student,SkillKind.Capacity,place,time,"Test","US",commit);
        Check(!Learn(LearningPlace.Library,_=>{}) && Skills.Register(profiles,student,true,()=>{}) &&
            student.LibraryNumber.Length==10,"library registration required");
        for(int level=1;level<=5;level++) {
            var place=level==1 ? LearningPlace.Library : level<=3 ? LearningPlace.School : LearningPlace.Advanced;
            if(level==2) Check(!Learn(place,_=>{}) && Skills.Register(profiles,student,false,()=>{}) &&
                student.EducationNumber.Length==12,"education registration required");
            long before=student.Experience;
            try { Learn(place,_=>throw new IOException("Simulated interruption")); } catch(IOException) {}
            Check(student.Experience==before && student.InventoryCapacity==10+(level-1)*2 &&
                student.LearningHistory.Count==level-1 && Skills.Level(student,SkillKind.Capacity)==level-1,
                "interrupted study rolls back all benefits and costs");
            Check(Learn(place,end=>{
                student.Needs=student.CurrentNeeds.After(end-time,student.Gender,NeedsActivity.Awake,student);
                time=end;
            }),"complete level "+level);
        }
        Check(student.Experience==0 && student.InventoryCapacity==20 && time==DateTimeOffset.UnixEpoch.AddHours(75) &&
            student.LearningHistory.Count==5 && student.CurrentNeeds.Thirst==100 && student.CurrentNeeds.Hunger==100 &&
            student.CurrentNeeds.Alertness==0,
            "five levels charge the exact XP and time and cap needs");
        student.Experience=10000;
        Check(!Learn(LearningPlace.Advanced,_=>{}),"cannot buy a sixth level");
    }

    static void RealismSwitch() {
        bool previous=Realism.IgnoreClosures;
        try {
            foreach(bool taxi in new[]{true,false}) {
                Realism.IgnoreClosures=false;
                var driver=new DriverProfile();
                if(taxi) driver.TaxiOrder=new TaxiOrder {Fare="101"};
                else driver.FoodOrder=new FoodOrder {Fare="101"};
                var order=(PickupWork)driver.TaxiOrder??driver.FoodOrder;
                RewardedWork.RecordTravel(driver);
                Check(order.Payment==101 && order.RewardPenalty==0,"regular order amount");
                Realism.IgnoreClosures=true;
                RewardedWork.RecordTravel(driver);
                Realism.IgnoreClosures=false;
                Check(order.Payment==51 && order.RewardPenalty==50 &&
                    Skills.ExperienceQuote(driver,new DriverNeeds {Hunger=100,Thirst=100},100,order.RewardPenalty)==0 &&
                    Skills.Reputation(driver,10,10,!taxi,penalty:order.RewardPenalty)==0,"order keeps penalty without negative XP or reputation");
                Check(new TaxiOrder {Fare="101"}.Payment==101,"penalty does not affect a new order");
            }
        } finally { Realism.IgnoreClosures=previous; }
    }

    public static void Run() {
        var folder=Directory.CreateTempSubdirectory("AudioDrive-edge-");
        try {
            TowToCompatibleStation(folder.FullName);
            BorderAndProfileSwitch(folder.FullName);
            TrainingAndActivities();
            RealismSwitch();
            TollDebtAndFuel(folder.FullName);
        } finally { folder.Delete(true); }
    }
}
