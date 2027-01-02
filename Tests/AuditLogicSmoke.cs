using System;
using System.IO;
using System.Linq;
using AudioDrive;
using Microsoft.Data.Sqlite;

static class AuditLogicSmoke {
    static void Check(bool success,string detail) {
        if(!success) throw new InvalidOperationException("Logic audit: "+detail);
    }

    static void MissedStop() {
        var line=new TransitLine {Calls=Enumerable.Range(0,5).Select(i=>new TransitCall {
            Stop=new TransitStop {Id=i}, EntryOnly=i is 2 or 3, ExitOnly=i==4
        }).ToArray()};
        line.Calls[4].Platform=new TransitStop {Request=true};
        var bus=TransitSpec.All.First(s=>s.Mode=="bus");
        var run=new TransitRun {Exits=new[]{0,6,0,0,2},Index=1,Capacity=8};
        run.Next(true);
        for(int i=2;i<=4;i++) {
            run.Approach(line,bus,DateTimeOffset.UnixEpoch);
            Check(run.Onboard==8 && run.Exits[4]==8,"passengers wait through boarding-only stops");
            run.Open(line,bus,0);
            if(i<4) run.Next(false);
        }
        Check(run.Onboard==0 && run.Boarded==0 && run.Missed==1,"alight at next permitted stop");
        Check(line.Calls[4].OnRequest,"request tag on platform");
    }

    static void Recovery() {
        var folder=Directory.CreateTempSubdirectory("AudioDrive-save-test-");
        try {
            var profiles=new DriverProfiles();
            var id=profiles.Add("Alex","Мужской","RU").Id;
            profiles.Save(folder.FullName);
            foreach(var damage in new[]{"DROP TABLE profiles","DROP TABLE revisions",
                "ALTER TABLE profiles RENAME COLUMN payload TO missing",
                "ALTER TABLE revisions RENAME COLUMN digest TO missing"}) {
                using(var db=new SqliteConnection(new SqliteConnectionStringBuilder {
                    DataSource=Path.Combine(folder.FullName,ProfileStore.Name),Pooling=false
                }.ToString())) {
                    db.Open();
                    using var command=db.CreateCommand();
                    command.CommandText=damage;
                    command.ExecuteNonQuery();
                }
                var recovered=DriverProfiles.Load(folder.FullName);
                Check(recovered.Recovered && recovered.Active.Id==id,"recover after "+damage);
                recovered.Save(folder.FullName);
                Check(!DriverProfiles.Load(folder.FullName).Recovered,"repaired primary database");
            }
        } finally { folder.Delete(true); }
    }

    static void ServiceSettlement(GameCurrencies money) {
        var spec=TransitSpec.All.First(s=>s.Mode=="bus");
        var profiles=new DriverProfiles();
        var driver=profiles.Add("Pat","Женский","US");
        var needs=driver.Needs=new DriverNeeds {Hunger=81,Thirst=40,Alertness=55};
        driver.SkillExperienceRemainder=.6m;
        driver.FinishedLines=new(){12};
        money.Credit(driver,"USD",500);
        var job=driver.TransitJob=new TransitRun {Stage="drive",Line=13,Country="US",Index=2,
            Exits=new[]{0,0,0},Capacity=30,Served=3,TripLength=9500,Ready=true,Finished=true,UsedRelaxedDriving=true};
        Check(job.ValidProgress(3),"valid service state");
        job.Stage="missing";
        Check(!job.ValidProgress(3),"unknown stage must not erase a saved trip");
        job.Stage="drive";
        job.Exits[2]=int.MaxValue;
        Check(!job.ValidProgress(3),"invalid passenger count");
        job.Exits[2]=0;
        var account=Government.Account(driver,job.Country);
        long rank=account.Reputation;
        void Fail() => throw new IOException("storage error");
        try { GameWindow.SettleTransit(job,spec,driver,money,Fail); throw new Exception("Expected write failure"); }
        catch(IOException) { }
        Check(driver.CurrentNeeds==needs && needs.Hunger==81 && needs.Thirst==40 &&
            driver.Experience==0 && driver.SkillExperienceRemainder==.6m && account.Reputation==rank &&
            money.Balance(driver,"USD")==500 && driver.FinishedLines.SequenceEqual(new long[]{12}) &&
            job.Stage=="drive" && job.Report==null && job.Receipt==null,"rollback after failed service settlement");
        driver.Experience=long.MaxValue;
        try { GameWindow.SettleTransit(job,spec,driver,money,Fail); throw new Exception("Expected overflow"); }
        catch(OverflowException) { }
        Check(driver.Experience==long.MaxValue && account.Reputation==rank && job.Stage=="drive" &&
            money.Balance(driver,"USD")==500,"no partial credit after experience overflow");
        driver.Experience=0;
        var pay=Realism.Payment(money.Price("US","USD",EconomyCategory.Taxi,job.Cents(spec)),true);
        int saves=0;
        Check(GameWindow.SettleTransit(job,spec,driver,money,()=>saves++) &&
            !GameWindow.SettleTransit(job,spec,driver,money,()=>saves++) && saves==1 &&
            driver.FinishedLines.SequenceEqual(new long[]{12,13}) && job.Stage=="return" &&
            driver.CurrentNeeds.Hunger==0 && driver.CurrentNeeds.Thirst==0 && driver.CurrentNeeds.Alertness==55 &&
            money.Balance(driver,"USD")==500+pay && driver.Experience>0 && account.Reputation>rank,
            "retry settles with the saved penalty exactly once");
        var saved=System.Text.Json.JsonSerializer.Serialize(job,DriverProfiles.SaveFormat);
        var restored=System.Text.Json.JsonSerializer.Deserialize<TransitRun>(saved,DriverProfiles.SaveFormat);
        var language=GameLanguage.Code;
        try {
            GameLanguage.UseForSession("en");
            string report=GameWindow.TransitReport(restored,money);
            Check(report.StartsWith("Service completed.") && report.Contains(money.DescribeAmount("USD",pay)) &&
                report.Contains("XP: "+driver.Experience),"restored service uses English and the original award");
            GameLanguage.UseForSession("ru");
            Check(GameWindow.TransitReport(restored,money).StartsWith("Рейс завершён."),"restored service in Russian");
            Check(GameWindow.TransitReport(new TransitRun {Report="legacy"},money)=="legacy","legacy service report");
        } finally { GameLanguage.UseForSession(language); }
        job.Stage="home";
        try { GameWindow.EndTransit(job,driver,Fail); throw new Exception("Expected write failure"); }
        catch(IOException) { }
        Check(driver.TransitJob==job && job.Stage=="home","failed home arrival remains resumable");
        GameWindow.EndTransit(job,driver,()=>saves++);
        GameWindow.EndTransit(job,driver,()=>saves++);
        Check(driver.TransitJob==null && saves==2 && money.Balance(driver,"USD")==500+pay,
            "end service at former rental without another payout");
    }

    static void TollConnections(GameCurrencies money) {
        var map=new World {Start=new Spot(),HasTolls=true,Location=new MapLocation(0,0,111195)};
        map.JunctionData.Add(map.Start);
        Road Link(Spot start,int x,int y,long id) {
            var end=new Spot {X=x,Y=y};
            map.JunctionData.Add(end);
            MapImport.Connect(start,end,"Main","asphalt",1,1.625,id,
                traffic:TrafficRules.Read(new(){{"lanes","1"}},"primary",1));
            return start.Roads.Last();
        }
        var section=Link(map.Start,0,2500,1);
        section.Toll=RoadToll.ReadWay(new(){{"toll","yes"}},"",true);
        section.TollAtEnd=RoadToll.ReadPoint(new Spot {OsmId=71,Tags=new(){{"barrier","toll_booth"}}},true);
        var exit=Link(section.To,0,2900,2);
        map.Index();
        var car=new Drive(map);
        car.SetStart(section,section.Length);
        car.TollJourney=new TollJourney {Currency="USD",Rate="100",Meters=2500};
        Check(!car.FinishToll(exit) && car.TollExitPending,"unpaid exit awaits payment");
        var planned=BaseTransfer.Plan(map,car,exit.To,(toll,point)=>Tuple.Create("USD",new System.Numerics.BigInteger(100)));
        Check(planned.Error==null && planned.Fees["USD"]==150 && planned.Arrival.TollJourney==null &&
            car.TollExitPending && car.TollJourney.Balance==150,"home transfer includes unpaid toll once without altering source");
        car.Reverse=true;
        for(int i=0;i<30;i++) car.Tick(.03,true,false,false);
        Check(car.Travel>0 && !car.TollExitPending && car.TollJourney.Meters>2500 &&
            car.TollJourney.ExitKey==null,"reversing leaves the booth, not the toll road");

        var ferry=Link(section.To,1000,2500,3);
        ferry.Ferry=ferry.Back.Ferry=new FerryInfo {Seconds=90,Meters=1000};
        Link(ferry.To,1000,2700,4);
        car=new Drive(map);
        car.SetStart(section,section.Length-2);
        car.TollJourney=new TollJourney {Currency="USD",Rate="100",Meters=2500};
        var driver=new DriverProfile();
        money.Credit(driver,"USD",149);
        money.Credit(driver,"EUR",300);
        Check(!car.PayAndBoardFerry(ferry,money,driver,"EUR",300,()=>throw new Exception("unexpected save")) &&
            money.Balance(driver,"EUR")==300 && car.RidingFerry==null && car.TollJourney.Balance==150,
            "insufficient toll funds roll back the ferry ticket");
        var exchange=money.RequiredMinor(12,"EUR","USD");
        money.Debit(driver,"USD",9);
        money.Credit(driver,"EUR",exchange);
        try {
            car.PayAndBoardFerry(ferry,money,driver,"EUR",300,()=>throw new IOException("storage error"));
            throw new Exception("Expected write failure");
        } catch(IOException) { }
        Check(money.Balance(driver,"EUR")==300+exchange && money.Balance(driver,"USD")==140 &&
            car.RidingFerry==null && car.TollJourney.Balance==150 && car.EngineRunning,"failed boarding preserves both balances and the vehicle");
        Check(car.PayAndBoardFerry(ferry,money,driver,"EUR",300,()=>driver.VehiclePosition=ParkedVehicle.Capture(map,car),out var receipt) &&
            receipt.Contains("20%") && receipt.Contains(money.DescribeAmount("EUR",exchange)) &&
            driver.VehiclePosition.TollJourney==null && driver.VehiclePosition.FerryWay==3 && !car.EngineRunning &&
            money.Balance(driver,"EUR")==0 && money.Balance(driver,"USD")==0,"ferry and toll commit together");
    }

    public static void Run() {
        MissedStop();
        Recovery();
        var now=DateTimeOffset.UnixEpoch.AddHours(19);
        var place=new Spot {Tags=new() {{"opening_hours","24/7"},{"opening_hours:kitchen","08:00-19:10"}}};
        Check(!FoodService.OpenThroughPickup(place,now,0) &&
            FoodService.OpenThroughPickup(place,now,0,requiresKitchen:false),"kitchen cutoff affects prepared food only");
        var money=GameCurrencies.Load(AppContext.BaseDirectory);
        ServiceSettlement(money);
        TollConnections(money);
        var profiles=new DriverProfiles();
        var owner=profiles.Add("Alex","Мужской","RU");
        var other=profiles.Add("Alice","Женский","RU");
        money.Credit(owner,"USD",1000);
        var last=DateTimeOffset.MaxValue;
        Check(Lodging.Book(owner,new TaxiPoint(),money,"USD",100,last,last,()=>{})==null &&
            money.Balance(owner,"USD")==1000,"unrepresentable rental expiry never debits player");
        var start=Lodging.Midnight(now).AddDays(1);
        var rental=Lodging.Book(owner,new TaxiPoint(),money,"USD",100,start,start,()=>{});
        Check(rental!=null && !Lodging.Cancel(other,rental,money,now,()=>{}) &&
            money.Balance(other,"USD")==0 && !rental.Cancelled,"only renter can claim a refund");
    }
}
