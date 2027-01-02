using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Keys=System.Windows.Forms.Keys;
using System.Threading;
using AudioDrive;
using System.Text.Json;

static class AutopilotLaneSmoke {
    static void Check(bool condition,string message) {
        if(!condition) throw new Exception(message);
    }
    static Road Edge(World map,Spot from,Spot to,long id,int lanes,string turn=null,string change=null,double halfWidth=0) {
        if(!map.Junctions.Contains(from)) map.JunctionData.Add(from);
        if(!map.Junctions.Contains(to)) map.JunctionData.Add(to);
        var tags=new Dictionary<string,string>{{"lanes",lanes.ToString()},{"maxspeed","60"}};
        if(turn!=null) tags.Add("turn:lanes",turn);
        if(change!=null) tags.Add("change:lanes",change);
        MapImport.Connect(from,to,"Test road","asphalt",1,halfWidth>0 ? halfWidth : lanes*1.625,id,
            traffic:TrafficRules.Read(tags,"primary",1),forwardFeatures:RoadFeatures.Read(tags,1,true));
        return from.Roads.Last();
    }
    static Drive Begin(World map,double x,double y) {
        var drive=new Drive(map);
        var route=RoutePlan.Build(map,drive.Lane,drive.Offset,new Spot{X=x,Y=y,Address="Destination"});
        Check(route!=null,"route exists");
        drive.SetRoute(route);
        Check(drive.EnableAutopilot()==null,"autopilot starts");
        return drive;
    }
    static void Run(Drive drive,Action<Drive> inspect) {
        for(int i=0;i<8000 && drive.AutopilotActive;i++) {
            drive.Tick(0.03,false,false,false);
            Check(!drive.OffRoute && drive.CurrentFlow!=LaneFlow.Oncoming,"stays on route and off opposing lanes");
            inspect(drive);
        }
    }

    static void SegmentedApproach() {
        var start=new Spot();
        var beforeSolid=new Spot{Y=12};
        var bend=new Spot{Y=42};
        var fork=new Spot{Y=90};
        var map=new World{Start=start};
        var flexible=Edge(map,start,beforeSolid,10,2,"left|through");
        var solid=Edge(map,beforeSolid,bend,10,2,"left|through","no|no");
        solid.AxisStart=solid.AxisEnd=-1.8;
        Edge(map,bend,fork,10,2,"left|through","no|no",2.5);
        Edge(map,fork,new Spot{Y=200},11,2);
        var exit=Edge(map,fork,new Spot{X=-140,Y=90},12,1);
        var car=Begin(map,-110,90);
        int crossings=0;
        Run(car,drive=>{
            if(drive.LaneCrossed!=0) crossings++;
            if(drive.Lane.WayId==10 && drive.Lane!=flexible)
                Check(drive.PhysicalLane==1,"prepares on the short legal segment and keeps lane through shape points");
            Check(!drive.MarkedCrossing,"does not finish the manoeuvre across the solid divider");
        });
        Check(car.Arrived && car.Lane==exit && crossings==1,"one deliberate lane change, then correct turn");
    }

    static void Reduction(int before,int after,bool startsLeft,string marks,string change) {
        var a=new Spot(); var b=new Spot{Y=105}; var c=new Spot{Y=170}; var d=new Spot{Y=280};
        var map=new World{Start=a};
        var approach=Edge(map,a,b,1,before,change:change);
        Edge(map,b,c,2,before,marks,change);
        var narrow=Edge(map,c,d,3,after);
        Edge(map,d,new Spot{Y=410},4,after);
        var car=Begin(map,0,375);
        if(startsLeft) car.Lateral=approach.Rules.Center(1,approach.HalfWidth);
        bool passed=false;
        int shifts=0;
        Run(car,drive=>{
            if(drive.LaneCrossed!=0) shifts++;
            if(drive.Lane==narrow) passed=true;
        });
        Check(passed && car.Arrived && shifts>=1,"automatically joins the surviving lane without stopping");
    }

    static void TwoPlusOne() {
        var first=new Spot(); var split=new Spot{Y=120}; var swap=new Spot{Y=240};
        var end=new Spot{Y=360};
        var map=new World{Start=first};
        var nodes=new[]{first,split,swap,end};
        var ways=new Road[3];
        map.JunctionData.AddRange(nodes);
        for(int i=0;i<ways.Length;i++) {
            var tags=new Dictionary<string,string>{{"lanes","3"},{"lanes:forward",i==1 ? "1" : "2"},
                {"lanes:backward",i==1 ? "2" : "1"},{"maxspeed","60"},{"overtaking","no"}};
            MapImport.Connect(nodes[i],nodes[i+1],"2+1","asphalt",0,4.875,i+20,
                traffic:TrafficRules.Read(tags,"primary",0,drivingSide:"right"));
            ways[i]=nodes[i].Roads.Last();
        }
        var car=Begin(map,0,330);
        var seen=new HashSet<Road>();
        Run(car,drive=>{
            seen.Add(drive.Lane);
            Check(drive.CurrentFlow==LaneFlow.WithTraffic,"stays in the permitted direction at a 2+1 swap");
        });
        Check(car.Arrived && seen.Count==3,"drives both 2+1 changes");
    }

    static void ExitLaneSplitsOff() {
        var start=new Spot(); var split=new Spot{Y=95};
        var map=new World{Start=start};
        var approach=Edge(map,start,split,35,3,"left|left|none");
        var through=Edge(map,split,new Spot{Y=260},36,2);
        var exit=Edge(map,split,new Spot{X=-110,Y=210},37,2);
        var drop=LaneNarrowing.Drop(approach,through,0);
        Check(drop!=null && drop.Side==-1,"turn-only lanes split off on their marked side");
        Check(LaneNarrowing.Drop(approach,exit,0)==null,"a turn onto a narrower road is not a lane drop");
        var car=Begin(map,0,235);
        Run(car,_=>{});
        Check(car.Arrived && car.Lane==through,"continues in the through lane while the exit separates");
    }

    static void LockedStartDetour() {
        var start=new Spot(); var fork=new Spot{Y=100}; var around=new Spot{Y=220};
        var reconnect=new Spot{X=100,Y=100};
        var map=new World{Start=start};
        var origin=Edge(map,start,fork,40,2,"through|right","no|no");
        var straight=Edge(map,fork,around,41,2);
        var shortcut=Edge(map,fork,reconnect,42,1);
        Edge(map,around,new Spot{X=100,Y=220},43,1);
        Edge(map,map.Junctions.Last(),reconnect,44,1);
        Edge(map,reconnect,new Spot{X=240,Y=100},45,1);
        var target=new Spot{X=225,Y=100,Address="Detour"};
        var route=RoutePlan.Build(map,origin,0,target,startLane:1);
        Check(route!=null && route.Roads.Contains(straight) && !route.Roads.Contains(shortcut),
            "navigator avoids a turn unavailable from the locked starting lane");
        var car=new Drive(map);
        car.SetRoute(route);
        Check(car.EnableAutopilot()==null,"detour autopilot enabled");
        Run(car,_=>{});
        Check(car.Arrived,"detour succeeds");
    }
    static void ReservedAndUnmarkedLanes() {
        var start=new Spot(); var end=new Spot{Y=90}; var unmarkedEnd=new Spot{Y=170};
        var map=new World{Start=start};
        var reserved=Edge(map,start,end,51,2);
        reserved.Access=new RoadAccess {Lanes=new[]{LaneUse.General,LaneUse.Bus}};
        MapImport.Connect(end,unmarkedEnd,"Unmarked","asphalt",0,3.25,52);
        map.JunctionData.Add(unmarkedEnd);
        var done=Edge(map,unmarkedEnd,new Spot{Y=250},53,1);
        var car=Begin(map,0,230);
        Check(car.PhysicalLane==1,"start picks the general lane");
        Run(car,drive=>{
            if(drive.Lane==reserved) Check(drive.PhysicalLane==1,"does not enter the reserved lane");
        });
        Check(car.Arrived && car.Lane==done,"crosses a road with no lane-count data");
    }
    sealed class MenuHost : System.Windows.Forms.Form,IMenuSound {
        public readonly List<string> Spoken=new();
        public void MenuMoved() {}
        public void AnnounceValue(string text) => Spoken.Add(text);
    }
    static void CheckNestedMenus() {
        using var window=new MenuHost {Opacity=0,ShowInTaskbar=false};
        var list=new MenuListBox();
        list.Items.AddRange(new object[]{"Начать","Настройки"});
        list.SelectedIndex=1;
        window.Controls.Add(list);
        window.ActiveControl=list;
        window.Show();
        var handle=list.Handle;
        int count=System.Windows.Forms.Application.OpenForms.Count;
        bool nested=false,returned=false;
        using var settings=new ChoiceScreen("Настройки",new object[]{"Подсказки","Звук"},sound:window,activate:(parent,index)=>{
            parent.UpdateItem(index,"Звук включён");
            parent.UpdateItem(index,"Звук включён");
            using var volume=new VolumeScreen(parent,window.AnnounceValue);
            volume.AddSlider("Скорость",100,25,600,5,_=>{});
            window.BeginInvoke(new Action(()=>{
                nested=list.Page==volume && handle==list.Handle && window.ActiveControl==list &&
                    System.Windows.Forms.Application.OpenForms.Count==count;
                System.Windows.Forms.Message msg=default;
                volume.Command(ref msg,Keys.Right);
                volume.Command(ref msg,Keys.Escape);
            }));
            volume.ShowDialog(parent);
            parent.UpdateItem(index,"Новый голос");
            return true;
        });
        window.BeginInvoke(new Action(()=>{
            list.SelectedIndex=1;
            System.Windows.Forms.Message msg=default;
            settings.Command(ref msg,Keys.Enter);
            returned=list.Page==settings && list.SelectedIndex==1 && list.Text=="Новый голос";
            settings.Command(ref msg,Keys.Escape);
        }));
        settings.ShowDialog(window);
        Check(nested && returned && list.Page==null && list.Handle==handle && list.SelectedIndex==1 &&
            list.Text=="Настройки","nested settings keep native list and restore both selections");
        Check(window.Spoken.SequenceEqual(new[]{"Звук включён","105%"}),"one announcement per toggle and slider change");
        var links=new List<System.Diagnostics.ProcessStartInfo>();
        bool restored=false;
        window.BeginInvoke(new Action(()=>{
            System.Windows.Forms.Message msg=default;
            void Select(int index) {
                list.SelectedIndex=index;
                list.Page.Command(ref msg,Keys.Enter);
            }
            window.BeginInvoke(new Action(()=>{ Select(0); Select(1); Select(2); }));
            Select(0);
            restored=list.Text=="Связаться с разработчиком" && list.Items[1].ToString()=="Открыть русскоязычную группу игры в Telegram";
            Select(1);
            Select(2);
            Select(3);
        }));
        GameWindow.ShowContacts(window,links.Add);
        Check(restored && list.Text=="Настройки" && links.All(link=>link.UseShellExecute && link.Arguments=="") &&
            links.Select(link=>link.FileName).SequenceEqual(new[]{"mailto:jjitel20@gmail.com","https://t.me/Jitel20","https://t.me/+VNYgmV8_hQExM2E6","https://t.me/+X9V9Iek5tY80Nzdi"}),
            "contact menus, shell targets and exact Telegram invitation");
        Console.WriteLine("PASS developer contacts, Telegram group invitation and menu return.");
        int reports=0,cancels=0;
        using var progress=new ProgressMenu(window,"Строю маршрут.",()=>cancels++,()=>reports++);
        list.Enabled=false;
        bool loading=false;
        window.BeginInvoke(new Action(()=>{
            loading=list.Page==progress && list.Enabled && list.Text=="Строю маршрут." && list.Items.Count==2;
            System.Windows.Forms.Message msg=default;
            progress.Command(ref msg,Keys.Space);
            progress.Command(ref msg,Keys.Tab);
            progress.Command(ref msg,Keys.Enter);
            progress.Command(ref msg,Keys.Escape);
            progress.DialogResult=System.Windows.Forms.DialogResult.OK;
        }));
        progress.ShowPage(window,list);
        Check(loading && reports==1 && cancels==1 && !list.Enabled && list.SelectedIndex==1 &&
            list.Text=="Настройки" && window.Spoken.Last()=="Останавливаю поиск.","progress, cancellation and disabled host restoration");
        Console.WriteLine("PASS nested menus, focus restoration, single announcements, progress and cancellation.");
    }

    static void CheckMenuAccessibility() {
        using var screen=new ChoiceScreen("Зарегистрироваться в приложении?",new object[]{"Да","Нет"});
        var list=(MenuListBox)screen.ActiveControl;
        _=list.Handle;
        var accessible=list.AccessibilityObject;
        Check(accessible.Role==System.Windows.Forms.AccessibleRole.List,"menu exposes native list role");
        Check(accessible.GetChildCount()==3 && accessible.GetChild(0).Name=="Зарегистрироваться в приложении?" &&
            accessible.GetChild(1).Name=="Да" && accessible.GetChild(2).Name=="Нет","NVDA menu names and question order");
        using var field=new DriveField();
        Check(field.AccessibilityObject.Role==System.Windows.Forms.AccessibleRole.Pane &&
            field.AccessibilityObject.Name=="Управление автомобилем","driving surface accessible role and name");
        Console.WriteLine("PASS accessible menu roles, prompt order, items and driving surface.");
    }

    static void CheckIndexScan() {
        string path=Path.Combine(AppContext.BaseDirectory,"scan-"+Guid.NewGuid().ToString("N")+".bin");
        using var addresses=new AddressStore(path);
        using var places=new AddressStore(path+".places-v1.bin");
        var world=new World {DiskAddresses=addresses,DiskPlaces=places};
        int[] lengths={0,1,63,64,65,127,128,255,16384,65535,65536,65537};
        for(int i=0;i<3200;i++) {
            var point=new Spot {X=i*8.125,Y=-i*0.25,OsmId=10001+i,OsmType="node",IndexKinds=3,
                Level=i%3,HasLevel=i%2==0,Entrance=i%7==0,VoiceRadius=i*0.5,
                Name="Библиотека Östra "+i,Street="Ångström 大街",Address="улица Ёлочная "+i,
                MapSource=i<lengths.Length ? new string('x',lengths[i]) : "Rīga 😀",
                Tags=i%9==8 ? null : new() {{"name:en","Central Library "+i},{"amenity","library"},
                    {"addr:city","Рига"},{"addr:city:lv","Rīga"},{"note",i==22 ? new string('ё',40000) : ""}}};
            addresses.Add(point); places.Add(point);
        }
        addresses.Complete(0,0); places.Complete(0,0);
        var offsets=new List<long>();
        using(var reference=addresses.All().GetEnumerator()) {
            addresses.ScanForIndex((offset,p)=>{
                Check(reference.MoveNext(),"sequential record count");
                var q=reference.Current;
                Check(p.OsmId==q.OsmId && p.OsmType==q.OsmType && p.Name==q.Name && p.Street==q.Street &&
                    p.Address==q.Address && p.Level==q.Level && p.HasLevel==q.HasLevel && p.X==q.X && p.Y==q.Y &&
                    p.Entrance==q.Entrance && p.VoiceRadius==q.VoiceRadius && p.MapSource==q.MapSource &&
                    p.IndexKinds==q.IndexKinds && (q.Tags==null ? p.Tags==null : p.Tags.SequenceEqual(q.Tags)),
                    "scan across UTF-8, length and read-ahead boundaries");
                offsets.Add(offset);
            });
            Check(!reference.MoveNext(),"all index records visited");
        }
        Check(addresses.ReadAt(offsets).Select(p=>p.OsmId).SequenceEqual(Enumerable.Range(10001,3200).Select(i=>(long)i)),
            "sequential offsets support random reads");
        var updates=new List<string>();
        world.OpenSearchIndexes(path,true,updates.Add);
        Check(updates.Any(text=>text.Contains("Адреса — прочитано")) &&
            updates.Any(text=>text.Contains("Объекты карты — прочитано")) &&
            updates.Count<220,"bounded search progress from both parallel writers");
        updates.Clear();
        world.OpenSearchIndexes(path,true,updates.Add);
        Check(updates.Count==0,"warm indexes skip build progress");
        string[] files={path+TextSearchIndex.Suffix,places.FilePath+TextSearchIndex.NameSuffix,places.FilePath+PlaceSearchIndex.Suffix};
        var expected=files.Select(File.ReadAllBytes).ToArray();
        foreach(string file in files) File.Delete(file);
        world.OpenSearchIndexes(path);
        for(int i=0;i<files.Length;i++) {
            Check(File.ReadAllBytes(files[i]).SequenceEqual(expected[i]),"same serial and parallel search indexes");
            File.Delete(files[i]);
        }
        // Change the logical string length without invalidating the outer checksum.
        using(var raw=new MemoryStream()) {
            using(var original=PackedCache.Open(path)) original.CopyTo(raw);
            File.Delete(path);
            raw.Position=offsets[0]+24;
            using(var text=new BinaryWriter(raw,System.Text.Encoding.UTF8,true)) text.Write7BitEncodedInt(int.MaxValue);
            using var packed=PackedCache.Create(path);
            raw.WriteTo(packed);
        }
        bool rejected=false;
        try { addresses.ScanForIndex((_,_)=>{}); } catch(InvalidDataException) { rejected=true; }
        Check(rejected,"reject a string crossing the cell directory before allocating");
        File.Delete(path); File.Delete(places.FilePath);
        Console.WriteLine("PASS bounded index scan, long multilingual records, offsets, parallel categories and malformed lengths.");
    }
    static void CheckSpillMerge() {
        string root=AppContext.BaseDirectory;
        foreach(bool sort in new[]{false,true}) {
            byte[] baseline=null;
            foreach(int limit in new[]{10000,541,7}) {
                string path=Path.Combine(root,"merge-test.bin");
                using(var index=new IndexBuilder<long>(path,StringComparer.Ordinal,(writer,item)=>writer.Write(item),
                    reader=>reader.ReadInt64(),sort ? (a,b)=>a.CompareTo(b) : null,limit)) {
                    for(int i=3001;i>=0;i--) index.Add(i==2014?"once":i%19==0?"rare":"common",i%211);
                    index.Save(42,sizeof(long));
                }
                var bytes=File.ReadAllBytes(path);
                baseline??=bytes;
                Check(bytes.SequenceEqual(baseline),"external merge preserves duplicates, key offsets and order");
            }
        }
        // Long, cross-window postings, more spills than slots, rare keys
        // in a different order each time and a key only in the final tail.
        byte[] expected=null;
        foreach(int limit in new[]{100000,12001,1024}) {
            string path=Path.Combine(root,"merge-windows.bin");
            using(var builder=new IndexBuilder<long>(path,StringComparer.OrdinalIgnoreCase,
                (writer,value)=>writer.Write(value),reader=>reader.ReadInt64(),null,limit)) {
                for(int i=0;i<72051;i++) {
                    string key=i==72050 ? "tail" : i%5==0 ? "é"+(i%181) : i%2==0 ? "Main" : "MAIN";
                    builder.Add(key,24L+i*100000L);
                }
                builder.Save(404,8);
            }
            byte[] actual=File.ReadAllBytes(path);
            expected??=actual;
            Check(expected.SequenceEqual(actual),"windowed merge preserves prefix offsets and unsaved tail");
        }
        var invalid=Path.Combine(root,"invalid-header.bin");
        foreach(var kind in new[]{"oversized","overlap","duplicate","trailing"}) {
            using(var writer=new BinaryWriter(File.Create(invalid))) {
                writer.Write(42); writer.Write(kind=="oversized"?int.MaxValue:2);
                writer.Write("a"); writer.Write(36L); writer.Write(1);
                writer.Write(kind=="duplicate"?"a":"b"); writer.Write(kind=="overlap"?36L:44L); writer.Write(1);
                writer.Write(1L); writer.Write(2L);
                if(kind=="trailing") writer.Write((byte)1);
            }
            bool rejected=false;
            try { IndexDirectory.Read(invalid,42,8,new Dictionary<string,IndexRange>()); }
            catch(InvalidDataException) { rejected=true; }
            Check(rejected,"invalid header: "+kind);
        }
        using(var data=new MemoryStream()) {
            using var writer=new BinaryWriter(data);
            writer.Write(0L);
            for(int i=0;i<4097;i++) { writer.Write((long)i); writer.Write(4L); }
            var entries=new Dictionary<long,long>();
            IndexDirectory.ReadCells(data,8,4,entries);
            Check(entries.Count==4097 && entries[4096]==4,"cell directory spans two batches");
            data.Position=data.Length; writer.Write(0L); writer.Write(4L);
            entries.Clear();
            bool rejected=false;
            try { IndexDirectory.ReadCells(data,8,4,entries); } catch(InvalidDataException) { rejected=true; }
            Check(rejected,"duplicate cell across batches");
        }
        Console.WriteLine("PASS multi-run index merge, identical text postings and corrupt directory rejection.");
    }
    static void CheckOrderRouting(bool benchmark=false) {
        var world=new World {Start=new Spot(),Location=new MapLocation(0,0,111195)};
        var first=Edge(world,world.Start,new Spot {Y=2000},1,1);
        for(int i=0;i<80;i++) Edge(world,new Spot {X=i+100,Y=1900},new Spot {X=i+100,Y=2100},2+i,1);
        world.Index();
        var car=new Drive(world);
        car.SetStart(first,0);
        var door=new Spot {X=5,Y=1850};
        using var token=new CancellationTokenSource();
        using var batch=new RoutePlan.OrderRouting(world,car,token.Token,false,false);
        Check(batch.Pickup(door,1000,null)==null,"pickup distance budget enforced");
        var route=batch.Pickup(new Spot {X=5,Y=1850},2000,null);
        Check(route!=null && batch.Lookups==1,"same entrance shares projection but respects a new budget");
        Check(!batch.Reachable(new Spot {X=5,Y=1850,Level=1}) && batch.Lookups==2,"different levels do not share approaches");
        Check(batch.Delivery(route,new Spot {Y=500},3000,null)==null,"delivery keeps one-way direction");
        if(benchmark) {
            for(int i=0;i<6;i++) {
                long start=GC.GetAllocatedBytesForCurrentThread();
                var watch=System.Diagnostics.Stopwatch.StartNew();
                for(int j=0;j<1000;j++) {
                    var result=i%2==0 ? RoutePlan.Build(world,car.Lane,car.Offset,door,car.Turns,car.PhysicalLane,
                        mode:RouteMode.Shortest,maxSpeed:car.Vehicle.MaxSpeedKph,maxCost:2000) : batch.Pickup(door,2000,null);
                    Check(result!=null && result.Meters==route.Meters,"order benchmark route length");
                }
                Console.WriteLine((i%2==0?"direct":"batch")+" 1000 pickups "+watch.ElapsedMilliseconds+" ms "+(GC.GetAllocatedBytesForCurrentThread()-start)+" bytes");
            }
        }
        token.Cancel();
        bool cancelled=false;
        try { batch.Reachable(door); } catch(OperationCanceledException) { cancelled=true; }
        Check(cancelled,"cached projection responds to cancellation");
        Console.WriteLine("PASS order batches, approach reuse, distance limits, road levels, direction and cancellation.");
    }
    static void CheckRandomBases() {
        foreach(int size in new[]{0,1,35,1024,10000}) {
            var random=new Random(21);
            var expected=Enumerable.Range(0,size).ToArray();
            for(int i=0;i<size;i++) {
                int swap=random.Next(i,size);
                (expected[i],expected[swap])=(expected[swap],expected[i]);
            }
            Check(RandomSequence.Indices(size,new Random(21)).SequenceEqual(expected),"sparse and dense permutations agree");
        }
        string path=Path.Combine(AppContext.BaseDirectory,"random-cities.bin");
        using(var writer=new AddressStore(path)) {
            for(int i=0;i<10001;i++) {
                var tags=new Dictionary<string,string>{{"addr:country","RU"},{"addr:city",i==9999 ? "Ивангород" : "Иваново"}};
                if(i==9999) { tags["addr:city:en"]="Ivangorod"; tags["addr:town"]="Ивангород"; }
                if(i==10000) tags["addr:country"]="BY";
                writer.Add(new Spot {X=300*i,Y=0,Address="Дом "+i,Tags=tags});
            }
            writer.Complete(0,0);
        }
        using var store=new AddressStore(path);
        Spot initial=store.AroundCached(0,0,1).Single();
        try {
            MapMemory.Enabled=false;
            for(int i=1;i<=300;i++) Check(store.AroundCached(300*i,0,1).Single().X==300*i,"read address cell");
            Check(store.AroundCached(0,0,1).Single()==initial,"unrestricted address cache");
        } finally { MapMemory.Enabled=true; }
        var reread=store.AroundCached(0,0,1).Single();
        Check(reread!=initial && reread.Address==initial.Address,"trim address cache without losing addresses");
        var map=new World {DiskAddresses=store};
        map.AddressSearch=TextSearchIndex.Open(path+TextSearchIndex.Suffix,store,map);
        foreach(var name in new[]{"Ивангород","город","Ivangorod","РОД","ГО"}) {
            var result=DriverProfiles.RandomBases(map,"RU",name,new Random(11));
            Check(result.Count==1 && result[0].Address=="Дом 9999","full locality match "+name);
        }
        Check(DriverProfiles.RandomBases(map,"BY","Иваново",new Random(9)).Single().Address=="Дом 10000","country filtering on shared locality prefix");
        Check(store.RandomAddresses(new Random(44)).Select(p=>p.Address).Distinct().Count()==10001,"all disk cells once");
        Check(DriverProfiles.RandomBases(map,"RU","",new Random(4),0).Count==0,"zero suggestion limit");
        bool cancelled=false;
        try { DriverProfiles.RandomBases(map,"RU","Ивангород",new Random(),cancel:new CancellationToken(true)); }
        catch(OperationCanceledException) { cancelled=true; }
        Check(cancelled,"base lookup can be cancelled");
        Console.WriteLine("PASS random bases, sparse permutation, shared prefixes, substring, short names, translations and cancellation.");
    }
    static void BenchmarkBases() {
        var root=Directory.CreateTempSubdirectory("ad-bases-");
        string path=Path.Combine(root.FullName,"bases.bin");
        try {
            using var store=new AddressStore(path);
            var world=new World {DiskAddresses=store};
            var tags=new Dictionary<string,string>{{"addr:country","RU"},{"addr:city","Иваново"}};
            for(int i=0;i<100000;i++) {
                tags["addr:city"]=i%5000==0 ? "Ивангород" : "Иваново";
                store.Add(new Spot {X=i%500*300,Y=i/500*300,Address="Дом "+i,Tags=tags});
            }
            store.Complete(0,0);
            world.AddressSearch=TextSearchIndex.Open(path+TextSearchIndex.Suffix,store,world);
            for(int pass=0;pass<3;pass++) foreach(string query in new[]{"","Ивангород"}) {
                long start=GC.GetAllocatedBytesForCurrentThread();
                var watch=System.Diagnostics.Stopwatch.StartNew();
                int count=DriverProfiles.RandomBases(world,"RU",query,new Random(123)).Count;
                Check(count==(query=="" ? 128 : 20),"base suggestion completeness");
                Console.WriteLine($"Bases '{query}' {count} hits {watch.ElapsedMilliseconds} ms {GC.GetAllocatedBytesForCurrentThread()-start} bytes");
            }
        } finally {
            File.Delete(path+TextSearchIndex.Suffix);
            File.Delete(path);
            root.Delete();
        }
    }

    static void BenchmarkDirectory() {
        string path=Path.Combine(Path.GetTempPath(),"ad-"+Guid.NewGuid().ToString("N")+".bin");
        try {
            using(var writer=new BinaryWriter(File.Create(path))) {
                writer.Write(24L+64*100000); writer.Write(0d); writer.Write(0d);
                writer.BaseStream.Position=24L+64*100000;
                for(int i=0;i<100000;i++) { writer.Write(World.GridKey(i%1000,i/1000)); writer.Write(24L+i*64); }
            }
            for(int i=0;i<4;i++) {
                long start=GC.GetAllocatedBytesForCurrentThread();
                var watch=System.Diagnostics.Stopwatch.StartNew();
                using var store=new AddressStore(path);
                Check(!store.IsBuilding,"warm directory");
                Console.WriteLine("100000 cells "+watch.ElapsedMilliseconds+" ms "+(GC.GetAllocatedBytesForCurrentThread()-start)+" bytes");
            }
        } finally { File.Delete(path); }
    }
    static void BenchmarkDisk(string export=null) {
        var root=Directory.CreateTempSubdirectory("ad-disk-");
        try {
            var map=new World {Start=new Spot(),Location=new MapLocation(0,0,111195)};
            var node=map.Start;
            for(int i=1;i<=6000;i++) {
                var next=new Spot {Y=i*50};
                Edge(map,node,next,i,1);
                Edge(map,node,new Spot {X=250,Y=node.Y},10000+i,1);
                node=next;
            }
            map.Index();
            var path=Path.Combine(root.FullName,"roads.bin");
            WorldCache.Save(path,map);
            if(export!=null) File.Copy(path,export);
            for(int run=0;run<5;run++) {
                var world=WorldCache.Load(path);
                var first=world.Start.Roads.First(r=>r.WayId==1);
                for(int pass=0;pass<2;pass++) {
                    long before=GC.GetAllocatedBytesForCurrentThread();
                    var watch=System.Diagnostics.Stopwatch.StartNew();
                    var routes=RoutePlan.Alternatives(world,first,0,new Spot {Y=300000},null,0,180);
                    watch.Stop();
                    long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
                    Check(routes.Length==2 && routes.All(r=>Math.Abs(r.Meters-300000)<1),"disk route distance");
                    Console.WriteLine($"Disk {run} {pass} {watch.Elapsed.TotalMilliseconds:F2} ms {allocated} bytes");
                }
            }
        } finally { root.Delete(true); }
    }
    static void BenchmarkNavigation() {
        var map=new World {Start=new Spot(),Location=new MapLocation(0,0,111195)};
        var node=map.Start;
        for(int i=1;i<=3000;i++) {
            var next=new Spot {Y=i*100};
            Edge(map,node,next,i,1);
            Edge(map,node,new Spot {X=200,Y=node.Y},i+4000,1);
            node=next;
        }
        map.Index();
        var origin=map.Start.Roads[0];
        for(int pass=0;pass<4;pass++) {
            long start=GC.GetAllocatedBytesForCurrentThread();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            for(int i=0;i<10;i++) {
                var route=RoutePlan.Build(map,origin,0,node,mode:RouteMode.Shortest);
                Check(route!=null && route.Roads.Length==3000,"300 km routing benchmark");
            }
            Console.WriteLine("300 km x 10: "+watch.ElapsedMilliseconds+" ms, "+(GC.GetAllocatedBytesForCurrentThread()-start)+" bytes");
        }
    }
    [STAThread] static void Main(string[] args) {
        if(args.Length==1 && args[0]=="--bases") { BenchmarkBases(); return; }
        if(args.Length is 1 or 2 && args[0]=="--disk") { BenchmarkDisk(args.ElementAtOrDefault(1)); return; }
        if(args.Length==1 && args[0]=="--benchmark") { BenchmarkNavigation(); CheckOrderRouting(true); BenchmarkDirectory(); return; }
        MemoryProtectionSmoke.Run();
        CheckMapPreparation();
        MapTransportSmoke.Run();
        Console.WriteLine("PASS secure map downloads, certificate rejection, HTTPS redirects, stream truncation and cancellation.");
        UpdaterSmoke.Run(new[]{AppContext.BaseDirectory});
        AuditLogicSmoke.Run();
        Console.WriteLine("PASS missed stops, recovery from missing tables, kitchen schedules, rent and refunds.");
        TripWarningSmoke.Run();
        Console.WriteLine("PASS road toll exchange, reserve fuel, trip warnings, transit and study previews in both languages.");
        AuditEdgeSmoke.Run();
        Console.WriteLine("PASS tow to compatible pump, vehicle state, border clearance and profile switching.");
        AuditScenarioSmoke.Run();
        Console.WriteLine("PASS queue saturation, midnight, exchange precision, customer access, failed writes and weekly schedules.");
        AuditGeoSmoke.Run();
        CheckOrderRouting();
        CheckSpillMerge();
        CheckIndexScan();
        CheckRandomBases();
        CheckMenuAccessibility();
        var levels=new AudibleTracks();
        levels.Add(TrackKind.Railway,-20,0,20,0,-1,true);
        levels.Add(TrackKind.Tram,0,-20,0,20,1);
        Check(levels.LevelsNear(0,0,12).ToHashSet().SetEquals(new[]{(TrackKind.Railway,-1),(TrackKind.Tram,1)}) &&
            !levels.Nearest(TrackKind.Railway,0,0,12,out _,out _) && levels.LevelsNear(20,20,12).Count()==0,
            "track levels include tunnels without introducing underground ambient sound");
        Check(TripKeys.IsCommand(Keys.Control|Keys.H) && !TripKeys.IsRadio(Keys.Control|Keys.H) &&
            TripKeys.IsRadio(Keys.Control|Keys.Shift|Keys.R),"road levels and radio have distinct shortcuts");
        CheckNestedMenus();
        SegmentedApproach();
        Reduction(2,1,false,null,null);
        Reduction(3,1,false,null,null);
        Reduction(2,1,false,"through|merge_to_left","yes|no");
        Reduction(2,1,true,"merge_to_right|through","no|yes");
        Reduction(2,1,false,null,"no|no");
        TwoPlusOne();
        CheckManualLaneTransitions();
        CheckManualLaneCommands();
        ExitLaneSplitsOff();
        LockedStartDetour();
        ReservedAndUnmarkedLanes();
        CheckAutopilotLaneSpeed();
        CheckAutopilotReservedLaneAhead();
        CheckAutopilotMarkedReversalAndFork();
        CheckAutopilotManualTakeover();
        CheckRoadService();
        CheckCruiseControls();
        CheckNavigationGuidance();
        CheckRouteModes();
        CheckRoadExtras(Path.GetDirectoryName(args[0]));
        CheckRoadContinuation();
        TrainingMapSmoke.Run(args[0]);
        CheckMapMigration();
        CheckInstalledMapManagement();
        CheckTransit();
        CheckTransitOperations();
        Check(AudioMix.BeaconSide(30)>.48 && AudioMix.BeaconSide(30)<AudioMix.BeaconSide(2) &&
            AudioMix.BeaconSide(0)==1 && AudioMix.BeaconSide(-2)==AudioMix.BeaconSide(2),"stop beacon stays on its side");
        Check(new EnvironmentDirector().Sample(null,0,0,0,new Road {Context=RoadContext.Tunnel},1)==null,
            "tunnel never queries surface sound data");
        Check(TransitRun.EstimateTransferSeconds(new TransitStop(),new TransitStop {Lon=.01})>60,
            "instant transfer uses a distance-based game time");
        Check(TransitInformer.Language("北京南站",null,"ru")=="zh" &&
            TransitInformer.Language("東京",null,"ja")=="ja" &&
            TransitInformer.Language("Beijing South","en","ru")=="en" &&
            TransitInformer.Language("Минск","ru","be")=="ru","mixed-language passenger announcements");
        CheckTransitMapAndAudio();
        CheckDiskAddresses(args[0]);
        CheckPreparedMap(args[0]);
        CheckRegionSeams();
        CheckGeometrySpill();
        CheckAcousticOutlines();
        CheckDriverProfiles(Path.Combine(Path.GetDirectoryName(args[0]),"Countries.tsv"));
        var mapCatalog=new MapManager(Path.GetDirectoryName(args[0]));
        foreach(var countryRow in File.ReadLines(Path.Combine(Path.GetDirectoryName(args[0]),"Countries.tsv"))) {
            string countryCode=countryRow.Split('\t')[0];
            Check(mapCatalog.OrderedRegionIds(countryCode).FirstOrDefault()==countryCode,"whole country is first: "+countryCode);
        }
        Check(mapCatalog.SourceLabel=="По умолчанию" && mapCatalog.DownloadSource("BY","BY").Host=="osm.download.movisda.io" &&
            mapCatalog.DownloadMapId("RU","RU-SPE")=="RU-SPE","default maps use original exact region");
        Check(MapManager.GridSource(MapManager.GridId(59.9343,30.3351)).AbsoluteUri=="https://osm.download.movisda.io/grid/N59E030-latest.osm.pbf","default coordinate tiles");
        string mapSourceTest=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"map-source");
        Directory.CreateDirectory(mapSourceTest);
        File.Copy(Path.Combine(Path.GetDirectoryName(args[0]),"Regions.tsv"),Path.Combine(mapSourceTest,"Regions.tsv"),true);
        var sourceTest=new MapManager(mapSourceTest);
        sourceTest.SetSource(true);
        var sourceFolder=Path.Combine(mapSourceTest,"Maps");
        using(var registryLock=File.Create(Path.Combine(sourceFolder,"ExternalMaps.txt")))
        using(var sourceLock=File.Open(Path.Combine(sourceFolder,"MapSource.txt"),FileMode.Open,FileAccess.Read,FileShare.Read)) {
            var preference=new MapManager.SourcePreference(mapSourceTest);
            bool denied=false;
            try { preference.Set(false); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException) { denied=true; }
            Check(denied && preference.Alternate && !Directory.EnumerateFiles(sourceFolder,"*.tmp").Any(),"failed preference write is atomic and independent of installed maps");
        }
        var languageRoot=Directory.CreateDirectory(Path.Combine(mapSourceTest,"migration")).FullName;
        var legacy=Path.Combine(languageRoot,"Language.txt");
        File.WriteAllText(legacy,"en");
        File.SetAttributes(legacy,FileAttributes.ReadOnly);
        try {
            AudioDrive.Program.PrepareSettings(languageRoot);
            Check(GameLanguage.Code=="en" && File.Exists(legacy),"read-only legacy preference does not prevent startup");
        } finally {
            File.SetAttributes(legacy,FileAttributes.Normal);
            GameLanguage.ReadPreference(AppContext.BaseDirectory);
        }
        mapCatalog=new MapManager(mapSourceTest);
        Check(mapCatalog.SourceLabel=="Geofabrik","alternative choice persists");
        Check(mapCatalog.DownloadSource("BY","BY").Host=="download.geofabrik.de" &&
            mapCatalog.DownloadSource("US","US-CA").Host=="download.geofabrik.de" &&
            mapCatalog.DownloadMapId("RU","RU-SPE")==mapCatalog.DownloadMapId("RU","RU-LEN") &&
            mapCatalog.DownloadSource("RU","RU-SPE").AbsoluteUri.Contains("northwestern-fed-district"),"Geofabrik mapping and shared district");
        Check(MapManager.CoordinateDownloadId(59.9343,30.3351)==mapCatalog.DownloadMapId("RU","RU-SPE"),"coordinate lookup uses the smallest published extract");
        foreach(var row in MapManager.CatalogLines(Path.GetDirectoryName(args[0]),"Regions.tsv")) {
            var fields=row.Split('\t');
            Check(mapCatalog.DownloadSource(fields[0],fields[1]).Host=="download.geofabrik.de","every existing region uses Geofabrik: "+fields[1]);
        }
        CheckDriverCreationTabOrder();
        CheckTripMenuGroups();
        CheckBaseTransitMenu();
        CheckSpeechMenuSlider();
        CheckSearchScreens();
        AudioLifecycleSmoke.Run(Path.GetDirectoryName(args[0]));
        AuditAudioSmoke.Run(Path.GetDirectoryName(args[0]));
        CheckRadioCoverage(Path.GetDirectoryName(args[0]));
        CheckRadioReceptionRules();
        CheckRadioModes();
        CheckAudioArchive(Path.GetDirectoryName(args[0]));
        CheckOrderPools();
        CheckRecovery();
        CheckPackedCache();
        CheckLayerPacking();
        CheckPaging();
        CheckJunctionPages();
        CheckRoutingTiles();
        CheckTileReuse();
        CheckStreamingSave();
        CheckCompactRuns();
        CheckImportEdgeBuffer();
        CheckDiskJunctions();
        CheckRealism();
        CheckAuditRegressions();
        var legacyPhone=new DriverProfile {Country="RU",TaxiApps=null,FoodApps=null,BrandApps=null,Mailbox=null,TaxiRegistered=true,TaxiReputation=40};
        PhoneData.Migrate(legacyPhone);
        Check(legacyPhone.TaxiApps["RU"].Registered && legacyPhone.TaxiApps["RU"].Reputation==40 && legacyPhone.FoodApps!=null && legacyPhone.BrandApps!=null && legacyPhone.Mailbox!=null,"legacy null phone collections recover");
        CheckStartingActivities(Path.GetDirectoryName(args[0]));
        mapCatalog.SetSource(false);
        Check(new MapManager(mapSourceTest).DownloadSource("BY","BY").Host=="osm.download.movisda.io","return to default persists");
        var changes=GameWindow.ReadChangeLog();
        var history="0.3.9.1 0.3.9 0.3.8.2 0.3.8.1 0.3.8 0.3.7.1 0.3.7 0.3.6 0.3.5 0.3.4 0.3.3 0.3.2 0.3.1 0.3 0.2.6 0.2.5 0.2.4 0.2.3 0.2.2 0.2.1 0.2 0.1.3.4 0.1.3.3 0.1.3.2 0.1.3.1 0.1.3 0.1.2 0.1.1 0.1".Split(' ');
        Check(changes.Length>=history.Length && changes[0][0].TrimEnd()=="Версия "+Updates.VersionText &&
            changes.Skip(changes.Length-history.Length).Select(c=>c[0].TrimEnd()).SequenceEqual(history.Select(v=>"Версия "+v)) &&
            changes.Last()[1].Trim()=="Первая общедоступная версия игры",
            "public changelog contains current and first public releases");
        CheckCountryAccess(Path.Combine(Path.GetDirectoryName(args[0]),"CountryAccess.tsv"));
        CheckCitizenship(Path.GetDirectoryName(args[0]));
        CheckCurrencies(Path.GetDirectoryName(args[0]));
        CheckGameTime();
        CheckDriverNeeds();
        CheckSkills(Path.GetDirectoryName(args[0]));
        CheckLandmarkCatalog();
        CheckPointInteraction(Path.GetDirectoryName(args[0]));
        CheckTaxi(Path.GetDirectoryName(args[0]));
        CheckTaxiCategories(Path.GetDirectoryName(args[0]));
        CheckTransferStations();
        CheckPhoneData(Path.GetDirectoryName(args[0]));
        CheckFoodDelivery(Path.GetDirectoryName(args[0]));
        CheckGovernment(Path.GetDirectoryName(args[0]));
        CheckFerry(Path.GetDirectoryName(args[0]));
        CheckClippedFerry();
        CheckTrolleyAudio(Path.GetDirectoryName(args[0]));
        CheckBusAudio(Path.GetDirectoryName(args[0]));
        CheckMetroAudio(Path.GetDirectoryName(args[0]));
        CheckNewMechanics(Path.GetDirectoryName(args[0]));
        CheckSeatBelt(); CheckInventory(Path.GetDirectoryName(args[0]));
        CheckDataCleanup();
        CheckBaseAndParking();
        CheckRentalBases(Path.GetDirectoryName(args[0]));
        RoadWarningAudioSmoke.Run(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(args[0]),"Audio"));
        Console.WriteLine("PASS split approaches, lane continuity, left and right merges, forbidden lane changes, 2+1, reserved and unmarked lanes.");
    }
    static void CheckAutopilotLaneSpeed() {
        var map=new World {Start=new Spot()};
        var split=new Spot {Y=350};
        var before=Edge(map,map.Start,split,743,3,"left|through|through");
        var after=Edge(map,split,new Spot {Y=650},744,2);
        Edge(map,split,new Spot {X=-120,Y=420},745,1);
        var fast=new SpeedRule(90,SpeedSource.Mapped);
        var slow=new SpeedRule(25,SpeedSource.Mapped);
        before.Rules=new LaneRule(3,3,0,0,fast,first:1);
        after.Rules=new LaneRule(2,2,0,0,fast,new SpeedRule?[]{slow,fast},first:1);
        var drive=Begin(map,0,600);
        drive.Lateral=before.Rules.Center(2,before.HalfWidth);
        bool entered=false;
        Run(drive,car=>{
            if(entered || car.Lane!=after) return;
            entered=true;
            Check(car.PhysicalLane==1 && car.Speed*3.6<=26,
                "autopilot brakes for the speed limit of the actual lane carried through a drop: "+car.Speed*3.6);
        });
        Check(entered && drive.Arrived,"route with different limits in the surviving lanes reaches the destination");
    }
    static void CheckAutopilotReservedLaneAhead() {
        var map=new World {Start=new Spot()};
        var boundary=new Spot {Y=160};
        var before=Edge(map,map.Start,boundary,746,2);
        var after=Edge(map,boundary,new Spot {Y=310},747,2);
        after.Access=new RoadAccess {Lanes=new[]{LaneUse.General,LaneUse.Bus}};
        var drive=Begin(map,0,290);
        drive.Lateral=before.Rules.Center(before.Rules.LastLane,before.HalfWidth);
        Run(drive,car=>{
            if(car.Lane==after) Check(car.PhysicalLane==after.Rules.FirstLane,
                "autopilot does not enter a lane newly reserved for buses");
        });
        Check(drive.Arrived,"autopilot changes lanes on the approach and reaches the destination");
    }
    static void CheckAutopilotMarkedReversalAndFork() {
        var map=new World {Start=new Spot()};
        var fork=new Spot {Y=90};
        var approach=Edge(map,map.Start,fork,748,3,"reverse|through|through");
        approach.WayEnd=true;
        Edge(map,fork,new Spot {Y=220},749,3);
        var previous=fork;
        Road first=null;
        foreach(var point in new[]{new Spot {X=-2,Y=98},new Spot {X=-4,Y=103},new Spot {X=-7,Y=106},
            new Spot {X=-11,Y=108},new Spot {X=-15,Y=108},new Spot {X=-19,Y=106},
            new Spot {X=-22,Y=102},new Spot {X=-23,Y=97}}) {
            var link=Edge(map,previous,point,750,1);
            if(first==null) { first=link; first.Features=new RoadFeatures {Exit=true}; }
            previous=point;
        }
        var opposite=Edge(map,previous,new Spot {X=-23,Y=-60},751,2);
        var drive=Begin(map,-23,-35);
        Check(Drive.LockedLaneCanFollow(approach,first,1) && !Drive.LockedLaneCanFollow(approach,first,2),
            "a shallow, segmented median link uses only the lane marked for reversal");
        Run(drive,_=>{});
        Check(drive.Arrived && drive.Lane==opposite,"autopilot completes the marked reversal");

        map=new World {Start=new Spot()};
        fork=new Spot {Y=95};
        approach=Edge(map,map.Start,fork,752,3,"reverse;slight_right|slight_right|slight_right");
        approach.WayEnd=true;
        Edge(map,fork,new Spot {X=-65,Y=195},753,1);
        var shallow=Edge(map,fork,new Spot {X=13,Y=245},754,3);
        drive=Begin(map,11,220);
        Run(drive,_=>{});
        Check(drive.Arrived && drive.Lane==shallow,"an exclusively marked slight-right lane can follow the right branch of a shallow fork");
    }
    static void CheckAutopilotManualTakeover() {
        var map=new World {Start=new Spot()};
        var fork=new Spot {Y=160};
        var approach=Edge(map,map.Start,fork,755,3,"left|through|through");
        Edge(map,fork,new Spot {Y=290},756,3);
        Edge(map,fork,new Spot {X=-145,Y=215},757,1);
        var drive=Begin(map,-130,209);
        drive.Lateral=approach.Rules.Center(2,approach.HalfWidth);
        drive.Speed=8;
        for(int i=0;i<80 && !drive.ChangingLane;i++) drive.Tick(0.03,false,false,false);
        Check(drive.ChangingLane && drive.PhysicalLane==2,"autopilot initiates a left lane change before the fork");
        drive.StopAutopilot();
        drive.Tick(0.03,false,false,false,steerPressed:1);
        for(int i=0;i<130;i++) drive.Tick(0.03,false,false,false);
        Check(!drive.AutopilotActive && drive.Lane==approach && drive.PhysicalLane==3 && !drive.ChangingLane,
            "taking over mid-maneuver cancels the planned change and honors one manual key press");
    }
    static void CheckRoadContinuation() {
        var start=new Spot {Y=-100};
        var fork=new Spot();
        var map=new World {Start=start};
        var incoming=Edge(map,start,fork,35497022,1);
        var bend=Edge(map,fork,new Spot {X=-109,Y=100},35497022,1);
        var side=Edge(map,fork,new Spot {X=60,Y=100},162913717,1);
        var drive=new Drive(map);
        Check(drive.IntendedBranch(incoming)==bend && Drive.BranchSide(incoming,side)==1,
            "a 47-degree bend in the same OSM way continues past a nearby branch");
        var corner=new Spot {Y=200};
        var approach=Edge(map,fork,corner,25,1);
        Edge(map,corner,new Spot {X=-100,Y=200},26,1);
        Edge(map,corner,new Spot {X=-100,Y=250},27,1);
        drive.SetStart(approach,approach.Length-3);
        Check(drive.IntendedBranch(approach)==null && drive.TurnPrompt().Contains("Нажмите стрелку влево") &&
            !drive.TurnPrompt().Contains("вправо"),"a real fork only announces the available turn side");
    }
    static void CheckRouteModes() {
        var map=new World {Start=new Spot {Y=-100}};
        var fork=new Spot();
        var bend=new Spot {X=400,Y=500};
        var join=new Spot {Y=1000};
        var end=new Spot {Y=1200};
        var start=Edge(map,map.Start,fork,100,1);
        MapImport.Connect(fork,join,"Slow","asphalt",1,way:101,
            traffic:TrafficRules.Read(new Dictionary<string,string>{{"maxspeed","20"}},"primary",1));
        var slow=fork.Roads.Last();
        var fast=Edge(map,fork,bend,102,1);
        Edge(map,bend,join,102,1);
        Edge(map,join,end,103,1);
        var target=new Spot {Y=1100};
        var alternatives=RoutePlan.Alternatives(map,start,25,target,TurnState.Empty,0,180);
        Check(alternatives.Select(plan=>plan.Mode).SequenceEqual(new[]{RouteMode.Fastest,RouteMode.Shortest}),
            "navigator returns both alternatives in menu order");
        var fastest=alternatives[0];
        var shortest=alternatives[1];
        Check(shortest!=null && fastest!=null && shortest.Roads.Contains(slow) && fastest.Roads.Contains(fast) &&
            shortest.Meters<fastest.Meters && fastest.EstimatedSeconds<shortest.EstimatedSeconds,
            "shortest optimizes driven meters while fastest optimizes travel time");
        Check(Math.Abs(shortest.Meters-1175)<0.001,"route metrics include only the driven portions of the first and last roads");
        Check(RoutePlan.Build(map,start,25,target,mode:RouteMode.Shortest,maxCost:1174)==null &&
            RoutePlan.Build(map,start,25,target,mode:RouteMode.Shortest,maxCost:1175)!=null,
            "distance-limited searches stop at the bound and accept arrivals exactly at the limit");
        var far=end;
        for(int i=1;i<=175;i++) {
            var step=new Spot {Y=1200+i*2000};
            Edge(map,far,step,200+i,1);
            far=step;
        }
        fast.Toll=RoadToll.ReadWay(new Dictionary<string,string>{{"toll","yes"}},"test",true);
        var island=new Spot {X=5000,Y=351200};
        Edge(map,island,new Spot {X=5100,Y=island.Y},500,1);
        map.Index();
        var reference=RoutePlan.Alternatives(map,start,25,far,null,0,180);
        var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"long-route.bin");
        WorldCache.Save(path,map);
        var cached=WorldCache.Load(path);
        var first=cached.Start.Roads.First();
        var actual=RoutePlan.Alternatives(cached,first,25,far,null,0,180);
        Check(actual.Length==2 && reference.Length==2 && actual[0].Meters>actual[1].Meters,"long route alternatives");
        for(int i=0;i<2;i++) Check(actual[i].Roads.Select(e=>e.WayId).SequenceEqual(reference[i].Roads.Select(e=>e.WayId))
            && actual[i].EstimatedSeconds==reference[i].EstimatedSeconds,"indexed 350 km path matches original search");
        var stages=new List<string>();
        var free=RoutePlan.Alternatives(cached,first,25,far,null,0,180,true,progress:stages.Add);
        Check(free.Length==2 && free.All(r=>r.Roads.All(e=>e.WayId!=102)) && stages.Count==3,"long routes avoid a paid shortcut and report both stages");
        stages.Clear();
        Check(RoutePlan.Alternatives(cached,first,25,island,null,0,180,false,progress:stages.Add).Length==0 && stages.Count==2,"isolated destination avoids redundant second search");
        using(var stop=new CancellationTokenSource()) {
            bool cancelled=false;
            try { RoutePlan.Alternatives(cached,first,25,far,null,0,180,false,cancel:stop.Token,progress:_=>stop.Cancel()); }
            catch(OperationCanceledException) { cancelled=true; }
            Check(cancelled,"cancel long route while preparing the index");
        }
        foreach(bool inside in new[]{false,true}) {
            var publicNode=new Spot();
            var permitMap=new World { Start=publicNode, Location=new MapLocation(0,0,111195) };
            var entrance=new Spot {X=500};
            var middle=new Spot {X=27000};
            var finish=new Spot {X=30000};
            var approach=Edge(permitMap,publicNode,entrance,900,1);
            var permit=new RoadAccess {Restriction=RoadRestriction.Permit};
            if(inside) approach.Access=permit;
            Edge(permitMap,entrance,middle,901,1).Access=permit;
            Edge(permitMap,middle,finish,902,1).Access=permit;
            permitMap.Index();
            var before=RoutePlan.Alternatives(permitMap,approach,1,finish,null,0,150);
            var permitFile=path+".permit-"+inside;
            WorldCache.Save(permitFile,permitMap);
            var loaded=WorldCache.Load(permitFile);
            var after=RoutePlan.Alternatives(loaded,loaded.Start.Roads.First(),1,finish,null,0,150);
            Check(before.Length==2 && after.Length==2 && before.Zip(after).All(p=>p.First.EstimatedSeconds==p.Second.EstimatedSeconds &&
                p.First.Meters==p.Second.Meters && p.Second.Roads.Length==3),"indexed permit wait from public and private roads");
        }
    }
    static void CheckRoadExtras(string game) {
        string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"road-extras.osm");
        File.WriteAllText(file,@"<osm version='0.6'>
          <node id='1' lat='0' lon='0'/>
          <node id='2' lat='0.002' lon='0'/>
          <node id='3' lat='0.004' lon='0'><tag k='barrier' v='toll_booth'/><tag k='charge' v='2.35 USD'/></node>
          <node id='4' lat='0.007' lon='0'/>
          <node id='5' lat='0.009' lon='0'/>
          <node id='6' lat='0.004' lon='0.004'/>
          <node id='7' lat='0.007' lon='0.004'/>
          <node id='8' lat='0.008' lon='0.0001'><tag k='highway' v='rest_area'/></node>
          <node id='9' lat='0.0082' lon='0.0001'><tag k='amenity' v='parking'/><tag k='parking' v='layby'/></node>
          <node id='10' lat='0.0083' lon='0.0001'><tag k='highway' v='emergency_bay'/></node>
          <way id='20'><nd ref='1'/><nd ref='2'/><tag k='highway' v='primary'/><tag k='oneway' v='yes'/><tag k='lanes' v='2'/></way>
          <way id='21'><nd ref='2'/><nd ref='3'/><tag k='highway' v='primary'/><tag k='oneway' v='yes'/><tag k='lanes' v='2'/></way>
          <way id='22'><nd ref='3'/><nd ref='4'/><tag k='highway' v='primary'/><tag k='oneway' v='yes'/>
             <tag k='toll' v='yes'/><tag k='lanes' v='2'/><tag k='maxspeed' v='90'/><tag k='maxspeed:advisory:forward' v='35'/></way>
          <way id='23'><nd ref='4'/><nd ref='5'/><tag k='highway' v='primary'/><tag k='oneway' v='yes'/><tag k='lanes' v='2'/></way>
          <way id='24'><nd ref='2'/><nd ref='6'/><nd ref='7'/><nd ref='4'/>
             <tag k='highway' v='secondary'/><tag k='oneway' v='yes'/><tag k='lanes' v='2'/></way>
          <relation id='30'><member type='way' ref='20' role='from'/><member type='node' ref='2' role='via'/>
             <member type='way' ref='21' role='to'/><tag k='type' v='connectivity'/><tag k='connectivity' v='2:1'/></relation>
          </osm>");
        string index=file+".bin";
        var money=GameCurrencies.Load(game);
        for(int pass=0;pass<2;pass++) {
            var world=MapImport.Load(new[]{file},0,0,_=>{},addressIndex:index);
            var start=RoutePlan.StartAt(world,world.Location.Point(0.0002,0));
            var car=new Drive(world); car.SetStart(start.Item1,start.Item2);
            var target=world.Location.Point(0.0088,0);
            var paid=RoutePlan.Build(world,car.Lane,car.Offset,target,car.Turns,car.PhysicalLane,mode:RouteMode.Shortest);
            var free=RoutePlan.Build(world,car.Lane,car.Offset,target,car.Turns,car.PhysicalLane,mode:RouteMode.Shortest,avoidTolls:true);
            Check(paid!=null && free!=null && paid.Meters<free.Meters && free.Roads.All(road=>road.Toll==null),
                "avoiding tolls selects an available free detour");
            Check(RoadRest.Near(world,target.X,target.Y,150).Count()==3,"all rest and bay points survive map preparation");
            Check(RoadRest.Near(world,target.X,target.Y,150).Count(RoadRest.Bay)==2 &&
                RoadRest.Bay(new Spot {Tags=new Dictionary<string,string>{{"parking","layby"}}}) &&
                RoadRest.Bay(new Spot {Tags=new Dictionary<string,string>{{"highway","emergency_bay"}}}) &&
                !RoadRest.Bay(new Spot {Tags=new Dictionary<string,string>{{"highway","rest_area"}}}),
                "sleep in the car is available at standard and emergency bays while regular rest areas retain short rest");
            var before=paid.Roads[0]; var after=paid.Roads[1];
            var connection=LaneConnections.Between(before,after);
            Check(connection!=null && !connection.Carry(before,after,1).HasValue && connection.Carry(before,after,2)==1,
                "node connectivity links the mapped physical lanes");
            var tollRoad=paid.Roads.First(road=>road.WayId==22);
            Check(Drive.AdvisoryKph(tollRoad)==35 && Drive.AdvisoryKph(tollRoad.Back)==0 &&
                tollRoad.Rules.Standard.Kph==90,"directional advisory does not alter the legal limit");
            car.SetRoute(paid);
            Check(car.Guidance().Contains("слева: 2"),"navigator announces the connected lane");
            Check(car.EnableAutopilot()==null,"toll route enables autopilot");
            for(int i=0;i<6000 && car.AutopilotActive && !car.AtToll;i++) car.Tick(0.03,false,false,false);
            Check(car.AtToll && car.AutopilotActive && car.Lane.WayId==21,"autopilot stops for payment after the mapped lane transition");
            string currency;
            BigInteger amount;
            Check(car.UpcomingToll.Price(money,"USD",out currency,out amount) && currency=="USD" && amount==235,
                "a posted plaza charge keeps its cents and currency");
            var driver=new DriverProfile {Country="US"};
            Check(!car.PayToll(driver,money,currency,amount,()=>{}),"insufficient balance leaves the plaza closed");
            money.GrantStartingMoney(driver);
            var balance=money.Balance(driver,"USD");
            try { car.PayToll(driver,money,currency,amount,()=>{throw new IOException();}); } catch(IOException) {}
            Check(car.AtToll && money.Balance(driver,"USD")==balance,"failed save rolls back a toll payment");
            Check(car.PayToll(driver,money,currency,amount,()=>{}) && !car.PayToll(driver,money,currency,amount,()=>{}) &&
                ParkedVehicle.Capture(world,car).Restore(world).PaidTollKey==car.PaidTollKey,
                "payment is single-use and survives restoring the parked vehicle");
            Run(car,drive=>{
                if(drive.Lane==tollRoad) Check(drive.Speed*3.6<=36,"autopilot honors the advisory speed");
            });
            Check(car.Arrived && car.PaidTollKey==null && money.Balance(driver,"USD")==balance-235,
                "autopilot continues after payment without a second charge");
        }
        var virtualEntry=RoadToll.ReadWay(new Dictionary<string,string>{{"toll","yes"}},"",true);
        string local;
        BigInteger fallback;
        Check(virtualEntry.Price(money,"RUB",out local,out fallback,"RU") && local=="RUB" &&
            fallback==money.Price("RU","RUB",EconomyCategory.Toll,10),"an unpriced toll uses national factor in local currency");
        var virtualWorld=new World {Start=new Spot(),HasTolls=true,Location=new MapLocation(0,0,111195)};
        var entry=new Spot {Y=90};
        var boundary=new Spot {Y=150};
        var approach=Edge(virtualWorld,virtualWorld.Start,entry,801,1);
        var section=Edge(virtualWorld,entry,boundary,802,1);
        var exit=new Spot {Y=2590};
        var extension=Edge(virtualWorld,boundary,exit,803,1);
        var afterExit=Edge(virtualWorld,exit,new Spot {Y=2800},804,1);
        section.Toll=extension.Toll=virtualEntry;
        var previewOrigin=new Drive(virtualWorld);
        var preview=BaseTransfer.Plan(virtualWorld,previewOrigin,afterExit.To,(toll,point)=>Tuple.Create(local,fallback));
        Check(preview.Error==null && preview.Fees[local]==fallback+(fallback*3+1)/2 && preview.Arrival.TollJourney==null &&
            previewOrigin.Travel==0 && previewOrigin.TollJourney==null,"instant return calculates actual toll distance without mutating origin");
        var midway=BaseTransfer.Plan(virtualWorld,previewOrigin,new Spot {Y=2090},(toll,point)=>Tuple.Create(local,fallback));
        Check(midway.Error==null && midway.Fees[local]==fallback*2 && midway.Arrival.TollJourney!=null && midway.Arrival.TollJourney.Balance==0,
            "return to a base on a paid section settles distance at arrival");
        var remaining=BaseTransfer.Plan(virtualWorld,midway.Arrival,afterExit.To,(toll,point)=>Tuple.Create(local,fallback));
        Check(remaining.Error==null && remaining.Fees[local]==(fallback+1)/2 && remaining.Arrival.TollJourney==null,
            "next return pays only the remaining paid section distance");
        var manual=new Drive(virtualWorld);
        for(int i=0;i<1800 && !manual.AtToll;i++) manual.Tick(0.03,true,false,false);
        Check(manual.AtToll && manual.Lane==approach,"manual acceleration cannot bypass an unmapped toll plaza");
        var visitor=new DriverProfile {Country="RU"};
        money.GrantStartingMoney(visitor);
        Check(manual.PayToll(visitor,money,local,fallback,()=>{}),"the virtual entry accepts its posted fallback");
        for(int i=0;i<2000 && manual.Lane!=extension;i++) manual.Tick(0.03,true,false,false);
        Check(manual.Lane==extension && !manual.AtToll,"a continuous paid section is charged once");
        BigInteger balanceBeforeExit=money.Balance(visitor,local);
        manual.SettleToll=journey=>false;
        for(int i=0;i<12000 && !manual.TollExitPending;i++) manual.Tick(0.03,true,false,false);
        Check(manual.TollExitPending && Math.Abs(manual.TollJourney.Meters-2500)<0.01 &&
            manual.TollJourney.Copy().Balance==(fallback*3+1)/2,"the remaining 1.5 km is measured across OSM ways");
        manual.SettleToll=journey=>money.Debit(visitor,journey.Currency,journey.Balance);
        Check(manual.FinishToll(),"the exit retries payment after an unsuccessful attempt");
        for(int i=0;i<500 && manual.Lane!=afterExit;i++) manual.Tick(0.03,true,false,false);
        Check(manual.Lane==afterExit && manual.TollJourney==null &&
            money.Balance(visitor,local)==balanceBeforeExit-(fallback*3+1)/2,"the exit balance is debited once");
        Check(new DriverNeeds {Alertness=40}.After(TimeSpan.FromMinutes(30),"Мужской",NeedsActivity.Resting).Alertness==46,
            "a half-hour rest restores six points of alertness");
    }
    static void CheckManualLaneTransitions() {
        foreach(int side in new[]{-1,1,2}) {
            var map=new World {Start=new Spot()};
            var begin=new Spot {Y=40};
            var end=new Spot {Y=80};
            var start=Edge(map,map.Start,begin,201,1);
            var wider=Edge(map,begin,end,202,side==2 ? 3 : 2);
            var narrow=Edge(map,end,new Spot {Y=150},203,1);
            int preserved=side==1 ? wider.Rules.FirstLane : wider.Rules.FirstLane+1;
            wider.AxisStart=start.Rules.Center(start.Rules.FirstLane,start.HalfWidth)-
                wider.Rules.Center(preserved,wider.HalfWidth);
            var drive=new Drive(map);
            drive.SetStart(start,39);
            drive.Speed=8;
            drive.Tick(0.20,false,false,false);
            Check(drive.Lane==wider && drive.LaneAdded==side,"expansion signals the correct side at the boundary");
            drive.Tick(0.03,false,false,false);
            Check(drive.LaneAdded==0,"expansion signals only once");
            drive.SetStart(wider,39);
            drive.Lateral=wider.Rules.Center(wider.Rules.LastLane,wider.HalfWidth);
            drive.Speed=8;
            drive.Tick(0.20,false,false,false);
            Check(drive.Lane==narrow && drive.Speed>0 && drive.CurrentFlow==LaneFlow.WithTraffic,
                "manual driving carries an ending lane into the available through lane without stopping");
        }
    }
    static void CheckManualLaneCommands() {
        var map=new World {Start=new Spot()};
        var fork=new Spot {Y=50};
        var main=Edge(map,map.Start,fork,730,3);
        Edge(map,fork,new Spot {Y=130},731,3);
        var exit=Edge(map,fork,new Spot {X=80,Y=70},732,1);
        var drive=new Drive(map);
        drive.SetStart(main,0);
        drive.Lateral=main.Rules.Center(main.Rules.FirstLane+1,main.HalfWidth);
        drive.Speed=5;
        int crosses=0;
        for(int i=0;i<100;i++) {
            drive.Tick(0.03,false,false,false,steerPressed:i==0 ? 1 : 0);
            if(drive.LaneCrossed!=0) crosses++;
            Check(drive.BranchSelected==0,"a single command cannot repeatedly change lanes or select a turn");
        }
        Check(crosses==1 && drive.PhysicalLane==main.Rules.LastLane,"one key press shifts by exactly one lane");
        drive.Tick(0.03,false,false,false,turnPressed:1);
        Check(drive.BranchSelected==1 && drive.IntendedBranch(main)==exit && drive.ExitNotice!=null,
            "a new press toward the exit selects it from the outside lane");

        var shoulderMap=new World {Start=new Spot()};
        var longRoad=Edge(shoulderMap,shoulderMap.Start,new Spot {Y=1000},733,1);
        var shoulderDrive=new Drive(shoulderMap);
        shoulderDrive.SetStart(longRoad,0);
        shoulderDrive.Speed=8;
        shoulderDrive.Tick(0.03,false,false,false,steerPressed:1);
        Check(shoulderDrive.SteeringRejected==1 && !shoulderDrive.OnShoulder,"shoulder entry above 20 km/h is rejected");
        for(int i=0;i<100;i++) {
            shoulderDrive.Speed=3;
            shoulderDrive.Tick(0.03,false,false,false,steerPressed:i==0 ? 1 : 0);
        }
        Check(shoulderDrive.OnShoulder && shoulderDrive.PhysicalLane==0,"slow edge command enters shoulder");
        var parked=new Drive(shoulderMap);
        parked.RestoreParked(longRoad,shoulderDrive.Offset,shoulderDrive.Lateral,30);
        Check(parked.OnShoulder,"parked shoulder position is restored");
        for(int i=0;i<100;i++) {
            parked.Speed=3;
            parked.Tick(0.03,false,false,false,steerPressed:i==0 ? -1 : 0);
        }
        Check(!parked.OnShoulder && parked.PhysicalLane==1,"opposite command returns from shoulder");
        var defaultRules=TrafficRules.Read(new Dictionary<string,string>(),"primary",0,drivingSide:"right");
        Check(defaultRules.Forward.Total==2 && defaultRules.Forward.Toward==1,"missing lane count defaults to one each way");
        var mergeMap=new World {Start=new Spot()};
        var merge=new Spot {Y=60};
        var wide=Edge(mergeMap,mergeMap.Start,merge,740,2);
        var narrow=Edge(mergeMap,merge,new Spot {Y=200},741,1);
        narrow.Features=new RoadFeatures {PhysicalWidth=3.25};
        var merging=new Drive(mergeMap);
        merging.SetStart(wide,38);
        merging.Lateral=wide.Rules.Center(wide.Rules.FirstLane,wide.HalfWidth);
        merging.Speed=8;
        for(int step=0;step<150 && merging.Lane==wide;step++) {
            merging.Tick(0.03,false,false,false);
            Check(merging.LaneSituation==null,"a lane drop with width tags is not announced as a physical narrowing");
        }
        Check(merging.Lane==narrow && merging.Speed>0 && merging.PhysicalLane==narrow.Rules.FirstLane,
            "the disappearing lane merges without stopping");
        Check(new SpeechSettings()[SpeechGroup.Maneuvers]==SpeechChannel.Nvda,"maneuvers default to NVDA");
        Check(new SpeechSettings()[SpeechGroup.Surroundings]==SpeechChannel.Nvda && new SpeechSettings()[SpeechGroup.Administration]==SpeechChannel.Nvda && new SpeechSettings()[SpeechGroup.Road]==SpeechChannel.Nvda,"surroundings and boundaries default to NVDA independently of road announcements");
    }
    static void CheckRoadService() {
        var minibus=TransitSpec.All.Single(s=>s.Mode=="share_taxi");
        Check(!minibus.Rail && minibus.Limit==90 && minibus.Capacity==20 && minibus.Zone==5 &&
            minibus.Warning==150 && minibus.Dwell==4 && minibus.Accel==2 && minibus.Brake==3,"minibus road profile");
        foreach(var spec in TransitSpec.All.Where(s=>!s.Rail)) {
            foreach(var kind in new[]{ControlKind.Signal,ControlKind.Pedestrian,ControlKind.Railway}) {
                var w=new World {Location=new MapLocation(0,0,111195),Start=new Spot {Y=-40}};
                var a=new Spot();var b=new Spot {Y=200};
                var first=Edge(w,w.Start,a,801,2);
                first.Control=new RoadControl {Kind=kind};
                Edge(w,a,b,802,2);
                var path=new TransitPath {At=new[]{0d,180d},Side=new[]{-1f,1f}};
                path.Add(new TransitStop {Lat=-16/111195d});
                path.Add(new TransitStop(),60,2,"test",801);
                path.Add(new TransitStop {Lat=200/111195d},60,2,"test",802);
                var j=new TransitRun {Power=true,Auto=true,Exits=new int[2]};
                var drive=new Drive(w);
                var service=new TransitRoad(w,j,path,spec,drive);
                Check(service.Available && service.AtCurb && j.Lane==1,"service origin");
                j.Next(false);
                Check(service.EnsureLeg() && !j.RoadDetour && drive.Route.Roads.Length==2,"schedule uses real roads");
                drive.Speed=7.5;
                drive.RoadControls.AdvanceClock(kind==ControlKind.Signal?17:kind==ControlKind.Railway?33:20);
                bool stopped=false,arrived=false;
                for(int i=0;i<4000 && !arrived;i++) {
                    arrived=service.Step(.03,false,false,3);
                    stopped|=drive.RoadControls.Blocking && drive.Speed<.1;
                    Check(j.Speed<=60/3.6+.01,"service speed cap");
                }
                Check(stopped && arrived && j.Lane==2 && service.AtCurb,"service stops and reaches curb "+kind+" "+j.Lane+" "+service.Remaining);
                if(spec==minibus) {
                    var legacy=new TransitRun {Index=1,Distance=55,Speed=5,Power=true,Exits=new int[2]};
                    var converted=new TransitRoad(w,legacy,path,spec,new Drive(w));
                    Check(converted.Available && legacy.RoadSaved && legacy.RoadWay==802 &&
                        Math.Abs(converted.Car.Y-39)<1 && legacy.Speed==5 && converted.Car.Route!=null,"legacy minibus resume");
                }
                var resume=new TransitRoad(w,j,path,spec,new Drive(w));
                Check(resume.Available && resume.AtCurb && Math.Abs(resume.Car.Y-drive.Y)<.1,"service resume");
            }
            var map=new World {Location=new MapLocation(0,0,111195),Start=new Spot()};
            var fork=new Spot {Y=100};var right=new Spot {Y=100,X=200};var ahead=new Spot {Y=200};
            Edge(map,map.Start,fork,1,1);
            Edge(map,fork,right,2,1);
            Edge(map,fork,ahead,3,1);
            Edge(map,ahead,new Spot {Y=100,X=115},4,1);
            Edge(map,ahead,fork,5,1);
            var line=new TransitPath {At=new[]{0d,250d},Side=new[]{1f,1f}};
            line.Add(new TransitStop());
            line.Add(new TransitStop {Lat=100/111195d},60,1,"test",1);
            line.Add(new TransitStop {Lat=100/111195d,Lon=200/111195d},60,1,"test",2);
            var manual=new TransitRun {Power=true,Exits=new int[2],Index=1};
            var rightTurn=new TransitRoad(map,manual,line,spec,new Drive(map));
            for(int n=0;n<900 && rightTurn.Car.Lane.WayId==1;n++) {
                if(rightTurn.Car.Offset>55 && rightTurn.Car.Offset<56)rightTurn.Turn=1;
                rightTurn.Step(.03,true,false,1);
            }
            Check(rightTurn.Car.Lane.WayId==2 && !rightTurn.Detached,"requested turn follows service");
            var job=new TransitRun {Power=true,Exits=new int[2],Index=1};
            var bus=new TransitRoad(map,job,line,spec,new Drive(map));
            Check(bus.Car.Guidance().Contains("направо"),"service turn "+bus.Car.Guidance());
            for(int n=0;n<800 && !bus.Detached;n++)bus.Step(.03,true,false,1);
            Check(bus.Detached && job.Index==1,"manual wrong turn");
            Check(bus.Plan(true) && !bus.Detached && job.Index==1,"service reroute");
            job=JsonSerializer.Deserialize<TransitRun>(JsonSerializer.Serialize(job,DriverProfiles.SaveFormat),DriverProfiles.SaveFormat);
            var rerouted=new TransitRoad(map,job,line,spec,new Drive(map));
            Check(rerouted.Car.Lane.WayId==bus.Car.Lane.WayId && Math.Abs(rerouted.Car.Offset-bus.Car.Offset)<.01,"save after detour");
        }
        var restricted=new World {Location=new MapLocation(0,0,111195),Start=new Spot()};
        var entry=new Spot {Y=50};
        Edge(restricted,restricted.Start,entry,101,1);
        restricted.AddRoadTags(102,new Dictionary<string,string>{{"highway","residential"},{"vehicle","no"},{"psv","designated"}});
        var route=new TransitPath {At=new[]{0d,100d},Side=new[]{1f,1f}};
        route.Add(new TransitStop());
        route.Add(new TransitStop{Lat=50/111195d},50,1,"road",101);
        route.Add(new TransitStop{Lat=120/111195d},50,1,"bus only",102);
        var publicDrive=new Drive(restricted);
        var shuttle=new TransitRoad(restricted,new TransitRun{Index=1,Power=true,Exits=new int[2]},route,TransitSpec.All[0],publicDrive);
        Check(shuttle.Available && publicDrive.Route!=null && publicDrive.Route.Roads.Last().WayId==102 &&
            publicDrive.Choices(publicDrive.Lane).Count==1 && new Drive(restricted).Choices(publicDrive.Lane).Count==0,"dedicated vehicle access is isolated");
        Console.WriteLine("PASS bus, minibus and trolleybus controls, stop lanes, deviations, navigation and resume");
    }

    static void CheckCruiseControls() {
        var cases=new[]{
            Tuple.Create(ControlKind.Signal,2.0,false),Tuple.Create(ControlKind.Signal,17.0,true),
            Tuple.Create(ControlKind.Pedestrian,2.0,false),Tuple.Create(ControlKind.Pedestrian,20.0,true),
            Tuple.Create(ControlKind.Railway,2.0,false),Tuple.Create(ControlKind.Railway,33.0,true),
            Tuple.Create(ControlKind.Yield,2.0,false),Tuple.Create(ControlKind.Stop,2.0,true)
        };
        foreach(var scenario in cases) {
            var map=new World {Start=new Spot {Y=-40}};
            var line=new Spot();
            var approach=Edge(map,map.Start,line,107,1);
            approach.Control=new RoadControl {Kind=scenario.Item1};
            var beyond=Edge(map,line,new Spot {Y=800},107,1);
            var drive=new Drive(map);
            drive.SetStart(approach,24);
            drive.Speed=7.5;
            Check(drive.ToggleCruise(),"cruise engages for "+scenario.Item1);
            double target=drive.CruiseTarget;
            drive.RoadControls.AdvanceClock(scenario.Item2);
            bool stopped=false;
            for(int step=0;step<850 && drive.Lane!=beyond;step++) {
                drive.Tick(0.03,false,false,false);
                Check(drive.CruiseActive && drive.CruiseTarget==target,"road control preserves cruise target "+scenario);
                stopped|=drive.Speed<0.1;
            }
            Check(drive.Lane==beyond && stopped==scenario.Item3,"cruise stops only when the control requires it "+scenario);
            drive.Tick(0.03,false,true,false);
            Check(!drive.CruiseActive,"manual brake still cancels cruise");
        }
    }
    static void CheckNavigationGuidance() {
        var map=new World {Start=new Spot()};
        var first=new Spot {Y=35};
        var second=new Spot {Y=80};
        var approach=Edge(map,map.Start,first,121,1);
        Edge(map,first,second,121,1);
        Edge(map,second,new Spot {Y=190},121,1);
        Edge(map,first,new Spot {X=110,Y=45},122,1);
        var exit=Edge(map,second,new Spot {X=150,Y=90},123,1);
        var drive=new Drive(map);
        var destination=new Spot {X=120,Y=88};
        var route=RoutePlan.Build(map,approach,0,destination);
        Check(route!=null && route.Roads.Last()==exit,"route uses the second of two close exits");
        drive.SetRoute(route);
        int maneuver;
        string automatic=drive.Guidance(out maneuver,120);
        Check(maneuver==2 && automatic==drive.Guidance() && automatic.Contains("второй съезд"),
            "automatic guidance and F8 identify the same close exit");
        drive.Guidance(out maneuver,50);
        Check(maneuver==-1,"automatic guidance waits for the target exit to enter its announcement range");
        drive.SetRoute(null);
        Check(drive.Guidance(out maneuver,120)==drive.Guidance() && maneuver==-1,"clearing route clears its guidance");
    }

    static void CheckDriverNeeds() {
        var initial=new DriverNeeds();
        var male=initial.After(TimeSpan.FromHours(8),"Мужской",NeedsActivity.Awake);
        var female=initial.After(TimeSpan.FromHours(8),"Женский",NeedsActivity.Awake);
        Check(male.Hunger==40 && male.Thirst==64 && Math.Abs(male.Alertness-72.8)<1e-9 &&
            female.Hunger==34 && Math.Abs(female.Thirst-54.4)<1e-9 && female.Alertness==68,
            "needs follow the agreed per-hour rates and gender modifiers");
        var meal=male.After(TimeSpan.FromMinutes(30),"Мужской",NeedsActivity.Eating);
        Check(meal.Hunger==0 && meal.Thirst==0 && Math.Abs(meal.Alertness-71.1)<1e-9,
            "a meal clears hunger and thirst after 30 awake minutes");
        var sleep=female.After(TimeSpan.FromHours(8),"Женский",NeedsActivity.Sleeping);
        Check(sleep.Hunger==51 && Math.Abs(sleep.Thirst-81.6)<1e-9 && sleep.Alertness==100,
            "sleep restores alertness while hunger and thirst grow at half their adjusted rates");
        var exhausted=initial.After(TimeSpan.FromHours(100),"Мужской",NeedsActivity.Awake);
        Check(exhausted.Hunger==100 && exhausted.Thirst==100 && exhausted.Alertness==0 &&
            exhausted.WarningsSince(initial).Contains("сильная жажда") && exhausted.WarningsSince(exhausted)=="",
            "needs stay within bounds and threshold warnings do not repeat");
        var clock=new GameClock(DateTimeOffset.Now);
        var start=clock.Now;
        clock.SetRate(4);
        clock.Advance(0.1,_=>{});
        Check(clock.Now==start,"menus and stopped game time do not advance needs");
        clock.Running=true;
        clock.Advance(0.1,_=>{});
        Check(Math.Abs(initial.After(clock.Now-start,"Женский",NeedsActivity.Awake).Hunger-4.25/3600)<1e-9,
            "one simulated second at x10 advances needs by one game second");
        string folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"driver-needs")).FullName;
        File.WriteAllText(Path.Combine(folder,"Drivers.json"),"{\"Version\":1,\"ActiveId\":\"old\",\"Drivers\":[{\"Id\":\"old\"}]}");
        var profiles=DriverProfiles.Load(folder);
        Check(profiles.Active.CurrentNeeds.Describe()==initial.Describe(),"old saves begin at the agreed defaults");
        profiles.Active.Needs=meal; profiles.Save(folder);
        var loaded=DriverProfiles.Load(folder).Active.CurrentNeeds;
        Check(loaded.Hunger==meal.Hunger && loaded.Thirst==meal.Thirst && loaded.Alertness==meal.Alertness,
            "fractional needs persist per character");
    }

    static void CheckDriverCreationTabOrder() {
        using(var screen=new DriverCreationScreen(new[]{"Беларусь","Россия"})) {
            screen.Show();
            var expected=new[]{"Имя","Фамилия","Пол","Гражданство","Вид деятельности"};
            foreach(string field in expected) {
                Check(screen.ActiveControl.AccessibleName==field,"creation tab reaches "+field);
                if(field=="Пол" || field=="Гражданство" || field=="Вид деятельности")
                    Check(screen.ActiveControl is System.Windows.Forms.ListBox,"creation choice is a native list: "+field);
                if(field=="Вид деятельности") {
                    var list=(System.Windows.Forms.ListBox)screen.ActiveControl;
                    Check(list.Items.Count==StartingActivity.All.Length,"all activities are available");
                    for(int i=0;i<list.Items.Count;i++) Check(list.Items[i].ToString().Contains(StartingActivity.All[i].Description) &&
                        list.Items[i].ToString().Contains(StartingActivity.All[i].Benefits),"activity item includes description and benefits");
                }
                Check(screen.SelectNextControl(screen.ActiveControl,true,true,true,true),"creation tab advances from "+field);
            }
            Check(screen.ActiveControl==screen.AcceptButton,"creation tab advances to submit");
            Check(screen.SelectNextControl(screen.ActiveControl,false,true,true,true) &&
                screen.ActiveControl.AccessibleName=="Вид деятельности","shift tab returns to activity list");
        }
    }

    static void CheckSpeechMenuSlider() {
        string spoken=null;
        using(var screen=new VolumeScreen(announce:value=>spoken=value)) {
            int rate=100, actions=0;
            screen.AddAction("Каналы вывода",()=>actions++);
            screen.AddAction("Голос SAPI",()=>actions++);
            screen.AddSlider("Скорость SAPI",rate,25,600,5,value=>rate=value);
            screen.AddAction("Прослушать образец",()=>actions++);
            screen.AddBack();
            var list=(System.Windows.Forms.ListBox)screen.ActiveControl;
            _=screen.Handle; _=list.Handle;
            var message=System.Windows.Forms.Message.Create(IntPtr.Zero,0x100,IntPtr.Zero,IntPtr.Zero);
            var process=typeof(VolumeScreen).GetMethod("ProcessCmdKey",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
            Func<System.Windows.Forms.Keys,bool> key=k=>(bool)process.Invoke(screen,new object[]{message,k});
            Check(screen.AccessibilityObject.Role==System.Windows.Forms.AccessibleRole.Window &&
                list.AccessibilityObject.Role==System.Windows.Forms.AccessibleRole.List,"settings window and native list");
            Check(key(System.Windows.Forms.Keys.Down) && key(System.Windows.Forms.Keys.Down) &&
                list.SelectedIndex==2,"arrow keys reach speed row");
            Check(key(System.Windows.Forms.Keys.Right) && rate==105 && spoken=="105%" &&
                key(System.Windows.Forms.Keys.Left) && rate==100 && spoken=="100%" && actions==0,
                "left and right announce actual speed percentage");
            Check(key(System.Windows.Forms.Keys.Down) && list.SelectedIndex==3 &&
                key(System.Windows.Forms.Keys.Up) && list.SelectedIndex==2,"up and down navigate settings");
        }
    }

    static void CheckSearchScreens() {
        using var screen=new AddressDialog(new World{Location=new MapLocation(0,0,111195)},0,0,start:true);
        screen.Show();
        var input=screen.Controls.OfType<System.Windows.Forms.TextBox>().Single();
        var results=screen.Controls.OfType<System.Windows.Forms.ListBox>().Single();
        Check(input.Visible && !results.Visible && screen.ActiveControl==input,"single search input");
        input.Text="0 0";
        var message=System.Windows.Forms.Message.Create(IntPtr.Zero,0x100,IntPtr.Zero,IntPtr.Zero);
        var process=typeof(AddressDialog).GetMethod("ProcessCmdKey",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
        process.Invoke(screen,new object[]{message,System.Windows.Forms.Keys.Enter});
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while(!results.Visible && watch.ElapsedMilliseconds<5000) {
            System.Windows.Forms.Application.DoEvents();
            System.Threading.Thread.Sleep(10);
        }
        Check(results.Visible && !input.Visible && results.Items.Count==1 && screen.ActiveControl==results,"results replace search input");
        process.Invoke(screen,new object[]{message,System.Windows.Forms.Keys.Escape});
        Check(input.Visible && !results.Visible && input.Text=="0 0" && screen.ActiveControl==input,"escape restores previous query");
        screen.Close();
        using var filter=new SearchInputScreen("Поиск ориентиров","магазин");
        Check(filter.Controls.Count==1 && filter.ActiveControl is System.Windows.Forms.TextBox,"landmark filter is a single editor");
        Console.WriteLine("PASS sequential input and search results, Escape restores query.");
    }

    static void CheckTripMenuGroups() {
        foreach(bool character in new[]{false,true}) using(var screen=new TripScreen(new DriveField(),character:character)) {
            var menu=(System.Windows.Forms.ListBox)typeof(TripScreen).GetField("menu",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(screen);
            var labels=menu.Items.Cast<string>().ToArray();
            Check(labels.Contains("Автомобиль") && labels.Contains("Персонаж")==character &&
                labels.Contains("Завершить поездку") && !labels.Contains("Статус автомобиля") && !labels.Contains("Телефон") &&
                !labels.Contains("Инвентарь") && !labels.Contains("Аксессуары автомобиля") && !labels.Contains("Вернуться на базу"),
                "trip menu groups character and vehicle options without exposing character options in free driving");
        }
    }

    static void CheckBaseTransitMenu() {
        using var driving=new DriveField();
        using var trip=new TripScreen(driving,character:true) {Opacity=0,ShowInTaskbar=false};
        trip.Show();
        Check(!trip.MenuOpen,"new trip starts with the driving surface");
        trip.SetMenu(true);
        var list=(MenuListBox)trip.ActiveControl;
        int windows=System.Windows.Forms.Application.OpenForms.Count;
        var items=new object[]{"Жильё","Специальные поручения","Покинуть базу"};
        using var page=new ChoiceScreen("База",items,selected:1);
        bool hosted=false;
        trip.BeginInvoke(new Action(()=>{
            hosted=trip.ActiveControl==list && list.Page==page && list.Text=="Специальные поручения" &&
                System.Windows.Forms.Application.OpenForms.Count==windows;
            page.DialogResult=System.Windows.Forms.DialogResult.Cancel;
        }));
        page.ShowDialog(trip);
        trip.SetMenu(false);
        Check(hosted && list.Page==null && trip.ActiveControl==driving,
            "base and transit choices reuse the trip list and restore the driving surface");
    }

    static void CheckRadioCoverage(string game) {
        using(var receiver=new RadioReceiver(AppDomain.CurrentDomain.BaseDirectory)) {
            Check(receiver.Available().Length==0,"no FM stations without a geographical position");
            receiver.Position(43.633333,51.263333);
            Check(receiver.Available().Any(station=>station.City.Contains("(mgg)")),"Kazakhstan FM coverage in Aktau");
            receiver.ChangeMode(RadioMode.Am);
            Check(receiver.Available().Any(station=>station.Band==RadioBand.Mw && station.Frequency==1341 &&
                station.Name=="Qazaq Radiosy" && station.Url.StartsWith("https://radio-streams.kaztrk.kz/")),
                "Kazakhstan medium wave in Aktau");
            receiver.ChangeMode(RadioMode.Fm);
            receiver.Position(45.62,63.32);
            Check(receiver.Available().Any(station=>station.Band==RadioBand.Oirt && station.Frequency==72.8 &&
                station.City.Contains("Bayqoñır")),"Kazakhstan OIRT coverage in Baikonur");
            receiver.Position(55.75204,37.61781);
            var moscow=receiver.Available();
            Check(moscow.Any(s=>s.Frequency==87.5 && s.City=="Moskva/Ostankino (MV)") &&
                moscow.Any(s=>s.Frequency==72.92 && s.Band==RadioBand.Oirt && s.Name=="Радио Радонеж") &&
                moscow.All(s=>s.Distance(55.75204,37.61781)<=75),"Moscow actual transmitter coverage and OIRT");
            var ostankino=moscow.First(s=>s.City=="Moskva/Ostankino (MV)");
            Check(ostankino.Distance(55.75204,37.61781)>1,"transmitter coordinates replace city center coordinates");
            receiver.Position(0,0);
            Check(receiver.Available().Length==0,"no coverage far from installed transmitters");
            receiver.Position(59.93863,30.31413);
            Check(receiver.Available().Any(s=>s.Frequency==69.47 && s.Band==RadioBand.Oirt && s.City.Contains("Olgino")) &&
                receiver.Available().Any(s=>s.Frequency==87.5 && s.City.Contains("LRTPC")),"Saint Petersburg actual transmitter coverage");
            receiver.Position(51.73733,36.18735);
            Check(receiver.Available().Any(s=>s.Frequency==106.2 && s.City=="Kursk/ORTPC (KU)"),"Kursk actual transmitter coverage");
            receiver.Position(55.0084,82.9357);
            Check(receiver.Available().Any(s=>s.Frequency==101.4 && s.City=="Novosibirsk/ORTPC (NS)"),"Novosibirsk actual transmitter coverage");
            receiver.Position(58.0105,56.2502);
            Check(receiver.Available().Any(s=>s.Frequency==102 && s.City=="Perm/RTPS (PR)"),"Perm actual transmitter coverage");
            receiver.Position(56.32867,44.00205);
            Check(receiver.Available().Any(s=>s.Frequency==88.4 && s.City.Contains("Nizhniy Novgorod/ORTPC")) &&
                receiver.Available().Any(s=>s.Frequency==105.4 && s.Name=="Дорожное радио"),"Nizhny Novgorod actual transmitter coverage");
            receiver.Position(53.1959,50.1002);
            Check(receiver.Available().Any(s=>s.Frequency==97.3 && s.City.Contains("Samara/PC7")),"Samara transmitter coverage");
            receiver.Position(54.74306,55.96779);
            Check(receiver.Available().Any(s=>s.Frequency==105.5 && s.City.Contains("Ufa/")),"Ufa actual transmitter coverage");
            receiver.Position(56.8527,53.2115);
            Check(receiver.Available().Any(s=>s.Frequency==104.5 && s.City.Contains("Izhevsk/")),"Izhevsk actual transmitter coverage");
            receiver.Position(53.95,27.783333);
            var minsk=receiver.Available();
            Check(minsk.Any(s=>s.Band==RadioBand.Oirt && s.Frequency==70.43 && s.City.Contains("Kolodischi")) &&
                minsk.Any(s=>s.Band==RadioBand.Fm && s.Frequency==87.5 && s.City.Contains("Kolodischi")),"Minsk actual transmitter and OIRT frequencies");
            Check(minsk.First().Band==RadioBand.Oirt && minsk.Last().Band==RadioBand.Fm,"ordered frequency bands");
            receiver.Position(55.5,28.666667);
            var noStream=receiver.Available().Single(s=>s.Frequency==98.1 && s.Name=="Радио Нафтан");
            Check(noStream.Url=="" && noStream.ToString().Contains("Поток недоступен") && receiver.Tune(noStream)=="Поток недоступен" && receiver.TakeNotice()==null,
                "unavailable stream remains on the dial and does not attempt a connection");
            receiver.Position(56.916667,24.133333);
            Check(receiver.Available().Any(s=>s.Frequency==90.7 && s.Name=="Latvijas Radio 1" && s.City.Contains("Zaķusala") && s.Distance(56.916667,24.133333)<.01),
                "Riga uses the actual Latvian transmitter location");
            receiver.Position(56.516667,27.333333);
            var rezekne=receiver.Available().Single(s=>s.Frequency==91.4 && s.Name=="Radio Ef-Ei");
            Check(receiver.Tune(rezekne)=="Поток недоступен" && receiver.Available().Any(s=>s.Frequency==105.1 && s.Name=="Radio Rēzekne" && s.Url!=""),
                "regional Latvian stations and unlisted streams on the dial");
            receiver.ResetPosition();
            Check(receiver.Available().Length==0 && receiver.Status=="Радио выключено","training map cannot reuse previous geographic position");
        }
        using(var reader=new StreamReader(typeof(RadioReceiver).Assembly.GetManifestResourceStream("RadioStations.tsv"))) {
            var entries=reader.ReadToEnd().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Where(line=>line[0]!='#').Select(line=>line.Split('\t')).ToArray();
            var belarus=entries.Where(row=>row.Length==7).Select(row=>new RadioStation(row)).ToArray();
            Check(belarus.Length==486 && belarus.Count(s=>s.Band==RadioBand.Oirt)==100 && belarus.Count(s=>s.Band==RadioBand.Fm)==386 &&
                belarus.Select(s=>s.City).Distinct().Count()==76 && !entries.Any(row=>new[]{"Минск","Брест","Могилёв"}.Contains(row[0])),"full Belarus dataset replaces city-center records");
            var kazakhstan=entries.Where(row=>row.Length>=8 && row[7]=="KZ").Select(row=>new RadioStation(row)).ToArray();
            Check(kazakhstan.Length==639 && kazakhstan.Count(s=>s.Band==RadioBand.Fm)==636 &&
                kazakhstan.Count(s=>s.Band==RadioBand.Oirt)==2 && kazakhstan.Count(s=>s.Band==RadioBand.Mw)==1 &&
                kazakhstan.Select(s=>(s.City,s.Frequency,s.Name)).Distinct().Count()==639,"Kazakhstan catalogue bands and unique assignments");
            var latvia=entries.Where(row=>row.Length==8 && row[7]=="LV").Select(row=>new RadioStation(row)).ToArray();
            Check(latvia.Length==276 && latvia.All(s=>s.Band==RadioBand.Fm && s.Frequency>=87.5 && s.Frequency<=108) &&
                latvia.Select(s=>s.City).Distinct().Count()==92 && latvia.Select(s=>s.Name).Distinct().Count()==41 && latvia.Count(s=>s.Url!="")==275 &&
                latvia.Select(s=>Tuple.Create(s.City,s.Frequency,s.Name)).Distinct().Count()==276,"complete Latvian frequency allocation and transmitter catalogue");
            Check(belarus.Count(s=>s.Name=="Первый национальный канал" && s.Url=="https://media2.datacenter.by/stream/1kanal/stream")==79 &&
                belarus.Count(s=>s.Name=="Культура" && s.Url=="https://media2.datacenter.by/stream/kultura/stream")==64 &&
                !belarus.Any(s=>s.Url=="https://stream2.datacenter.by/1kanal" || s.Url=="https://stream2.datacenter.by/kultura"),
                "all Belarusian assignments for the First National Channel and Kultura use their replacement streams");
            var estonianFm=entries.Where(row=>row.Length==8 && row[7]=="EE" && row[6]=="FM").Select(row=>new RadioStation(row)).ToArray();
            Check(estonianFm.Length==236 && estonianFm.All(s=>s.Band==RadioBand.Fm) &&
                estonianFm.Select(s=>s.City).Distinct().Count()==73 &&
                estonianFm.Select(s=>s.Name).Distinct().Count()==39 &&
                estonianFm.Count(s=>s.Url!="")==233,"Estonian FM transmitters and streams");
            var estonianDab=entries.Where(row=>row.Length==11 && row[10]=="EE").Select(row=>new RadioStation(row)).ToArray();
            Check(estonianDab.Length==289 && estonianDab.All(s=>s.Band==RadioBand.DabPlus) &&
                estonianDab.GroupBy(s=>s.MultiplexKey).Count()==25 &&
                estonianDab.GroupBy(s=>s.MultiplexKey).All(g=>g.Select(s=>s.Name).Distinct().Count()==(g.First().Multiplex=="2002"?1:12)) &&
                estonianDab.Where(s=>s.Url!="").Select(s=>s.Name).Distinct().Count()==23,"Estonian DAB+ catalogue");
            var amRows=entries.Where(row=>row[6]=="Mw" || row[6]=="Lw").ToArray();
            Check(amRows.Length==40 && amRows.Count(row=>row[6]=="Lw")==2 && amRows.Count(row=>row[7]=="RU")==10 && amRows.Count(row=>row[7]=="EE" && row[1]=="1035" && row[2]=="Radio Eli" && row[5]!="")==1 &&
                amRows.Count(row=>row[1]=="765" && row[5]!="")==8 &&
                amRows.Count(row=>row[7]=="RU" && (row[1]=="1485" || row[1]=="1584"))==2,"FMscan AM catalogue");
            var finnish=entries.Where(row=>row.Length==8 && row[7]=="FI").Select(row=>new RadioStation(row)).ToArray();
            var finnishFm=finnish.Where(s=>s.Band==RadioBand.Fm).ToArray();
            Check(finnish.Length==963 && finnishFm.Length==959 && finnishFm.Select(s=>s.City).Distinct().Count()==217 &&
                finnishFm.Count(s=>s.Url!="")==897 &&
                finnishFm.Select(s=>Tuple.Create(s.City,s.Frequency,s.Name)).Distinct().Count()==959 &&
                finnishFm.Any(s=>s.Distance(60.17,24.94)<50) && finnishFm.Any(s=>s.Distance(60.10,19.94)<50),
                "Finnish FM catalogue and local reception including Aland");
            Check(finnish.Where(s=>s.Band==RadioBand.Mw).Select(s=>s.Frequency).OrderBy(f=>f).SequenceEqual(new[]{1242.0,1485.0,1602.0}) &&
                finnish.Single(s=>s.Band==RadioBand.Lw).Frequency==252 &&
                finnish.Single(s=>s.Frequency==1602 && s.Band==RadioBand.Mw).Url!="",
                "Finnish medium and long wave catalogue");
            var lithuanian=entries.Where(row=>row.Length==8 && row[7]=="LT").Select(row=>new RadioStation(row)).ToArray();
            var lithuanianFm=lithuanian.Where(s=>s.Band==RadioBand.Fm).ToArray();
            Check(lithuanian.Length==337 && lithuanianFm.Length==334 && lithuanianFm.Select(s=>s.City).Distinct().Count()==88 &&
                lithuanianFm.Count(s=>s.Url!="")==333 && lithuanianFm.Select(s=>Tuple.Create(s.City,s.Frequency,s.Name)).Distinct().Count()==334 &&
                lithuanianFm.Any(s=>s.Distance(54.69,25.28)<50) && lithuanianFm.Any(s=>s.Distance(55.71,21.12)<50),
                "Lithuanian FM transmitters and local reception");
            Check(lithuanian.Where(s=>s.Band==RadioBand.Mw).Select(s=>s.Frequency).OrderBy(f=>f).SequenceEqual(new[]{666.0,1386.0,1557.0}) &&
                lithuanian.Count(s=>s.Band==RadioBand.Mw && s.Url!="")==2,
                "Lithuanian medium wave transmitters");
            var russianRows=entries.Where(row=>row.Length==9 && row[7]=="RU" && row[6]!="Mw" && row[6]!="Lw").ToArray();
            var russian=russianRows.Select(row=>new RadioStation(row)).ToArray();
            var expected=new Dictionary<string,int>{{"SP",45},{"LE",104},{"NO",46},{"TV",144},{"MV",54},{"MO",204},{"NN",150},{"SA",156},{"NS",116},{"KU",55},{"PR",207},{"BA",289},{"UD",171},
                {"PS",63},{"SM",67},{"VL",137},{"CV",56},{"TS",197},{"SV",332},{"TY",179},{"OM",76},{"TL",62},{"OL",45},
                {"RY",86},{"MD",40},{"PZ",68},{"UL",78},{"BR",64},{"ME",49},{"KY",259},{"YN",159},{"VO",81},{"YA",69},{"AR",90},{"KS",56},{"IV",57},{"BE",120},{"VN",100},{"KL",79},{"LI",58},{"TA",53},{"KR",61},{"KO",118},{"KA",65},{"MU",75},{"NE",25},{"KV",76},{"OB",163},{"SR",76},{"VG",135},{"KX",22},{"AD",29},{"AS",38},{"KD",494},{"RO",153},{"CR",264},{"SE",25},{"KG",41},{"KE",128},{"TO",91},{"ST",162},{"AL",166},{"PM",146},{"RA",27},{"KB",27},{"CB",176},{"KN",206},{"KH",110},{"RS",166},{"DA",90},{"CC",104},{"IR",169},{"BU",74},{"ZA",85},{"AM",51},{"YV",25},{"SL",127},{"KM",37},{"MA",43},{"CK",87},{"IN",12},{"KC",34},{"SO",32},{"RK",57},{"TU",23},{"DO",86},{"LU",109},{"ZP",134},{"HN",90}};
            Check(russianRows.Length==9255 && expected.All(region=>russianRows.Count(row=>row[8]==region.Key)==region.Value) &&
                russian.Count(s=>s.Band==RadioBand.Oirt)==89 && russian.Count(s=>s.Band==RadioBand.Vhf)==59 && russian.Count(s=>s.Band==RadioBand.Fm)==9107 &&
                russian.Select(s=>Tuple.Create(s.City,s.Frequency,s.Name)).Distinct().Count()==9255 && russian.Count(s=>s.Url!="")==8524,
                "all 89 Russian regions are present without duplicated stations");
            var addedFm=new Dictionary<string,int>{{"KG",199},{"SG",18},{"LI",1},{"BN",17},{"LU",43},{"UZ",150},
                {"PL",1171},{"TM",269},{"TJ",85},{"SK",435},{"HU",376}};
            Check(addedFm.All(country=>entries.Count(row=>(row.Length==8 || row.Length==10) && row[7]==country.Key && row[6]=="FM")==country.Value),
                "FM catalogue row counts by country");
            var luxDigital=entries.Where(row=>row.Length==11 && row[10]=="LU").Select(row=>new RadioStation(row)).ToArray();
            Check(luxDigital.Length==108 && luxDigital.GroupBy(s=>s.MultiplexKey).Count()==9 &&
                luxDigital.All(s=>s.Block=="7D") && amRows.Count(row=>row[7]=="KG")==3,
                "Luxembourg digital multiplex sites and Kyrgyzstan MW");
            var polishDigital=entries.Where(row=>row.Length==11 && row[10]=="PL").Select(row=>new RadioStation(row)).ToArray();
            var turkmenDigital=entries.Where(row=>row.Length==11 && row[10]=="TM").Select(row=>new RadioStation(row)).ToArray();
            Check(polishDigital.Length==1092 && polishDigital.GroupBy(s=>s.MultiplexKey).Count()==97 &&
                polishDigital.All(s=>s.Band==RadioBand.DabPlus && s.Url!="") &&
                turkmenDigital.Length==8 && turkmenDigital.Select(s=>s.Block).Distinct().OrderBy(s=>s).SequenceEqual(new[]{"13B","7B"}) &&
                turkmenDigital.GroupBy(s=>s.MultiplexKey).All(group=>group.Count()==4),
                "Polish and Turkmen digital multiplexes");
            Check(amRows.Where(row=>row[7]=="PL").Select(row=>new RadioStation(row)).Select(s=>s.Frequency)
                .OrderBy(f=>f).SequenceEqual(new[]{225.0,963.0,1602.0}) &&
                amRows.Where(row=>row[7]=="TJ").Select(row=>new RadioStation(row)).Select(s=>s.Frequency)
                .OrderBy(f=>f).SequenceEqual(new[]{972.0,1143.0,1251.0,1296.0,1323.0}),
                "Polish and Tajik AM frequencies");
            var slovak=entries.Where(row=>row.Length==11 && row[10]=="SK").Select(row=>new RadioStation(row)).ToArray();
            Check(slovak.Length==210 && slovak.All(s=>s.Band==RadioBand.DabPlus && s.Url!="") &&
                slovak.GroupBy(s=>s.MultiplexKey).Count()==15 &&
                slovak.GroupBy(s=>s.MultiplexKey).All(g=>g.Select(s=>s.Name).Distinct().Count()==14) &&
                slovak.Any(s=>s.Distance(48.15,17.11)<50),"Slovak DAB+ services and Bratislava reception");
            var hungaryAm=amRows.Where(row=>row[7]=="HU").Select(row=>new RadioStation(row)).ToArray();
            Check(hungaryAm.Length==10 && hungaryAm.All(s=>s.Band==RadioBand.Mw && s.Url!="") &&
                hungaryAm.Single(s=>s.Frequency==540).Distance(46.83,19.03)<5,"Hungarian medium wave including Solt");
            foreach(var country in new[]{"SK","HU"}) {
                var fm=entries.Where(row=>(row.Length==8 || row.Length==10) && row[7]==country && row[6]=="FM").Select(row=>new RadioStation(row)).ToArray();
                Check(fm.All(s=>s.Band==RadioBand.Fm && s.Frequency>=87.5 && s.Frequency<=108) &&
                    fm.Select(s=>(s.City,s.Frequency,s.Name)).Distinct().Count()==fm.Length &&
                    fm.Count(s=>s.Url!="")== (country=="SK"?435:367) &&
                    fm.Any(s=>s.Url!="" && (country=="SK"?s.Distance(48.15,17.11):s.Distance(47.5,19.04))<50),
                    country+" FM frequencies, streams and reception in the capital");
            }
            var schedules=entries.Where(row=>row.Length==10 && row[7]=="SK").Select(row=>new RadioStation(row))
                .GroupBy(s=>(s.City,s.Latitude,s.Longitude,s.Frequency)).ToArray();
            Check(schedules.Length==11 && schedules.All(g=>g.Count()==2 && Enumerable.Range(0,24).All(h=>g.Count(s=>s.OnAir(h))==1)),
                "Every shared Slovak FM frequency has exactly one program per hour");
            using(var scan=new RadioReceiver(game)) {
                foreach(var group in schedules)
                    foreach(int h in new[]{5,6,17,18,23,0}) {
                        scan.Position(group.Key.Latitude,group.Key.Longitude,h);
                        var station=scan.Available().Single(s=>s.Frequency==group.Key.Frequency);
                        Check(station.City==group.Key.City && station.Name.EndsWith(h>=6 && h<18 ? "(6-18)" : "(18-6)"),
                            "Shared FM frequency schedule at "+group.Key.City+" hour "+h);
                    }
            }
            Check(entries.Length==16695 && entries.All(row=>row.Length>=7),
                $"world radio catalogue row count and format. Actual rows: {entries.Length}");
        }
        var day=new RadioStation(new[]{"Site","89.6","Day","48","20","","FM","SK","6","18"});
        var night=new RadioStation(new[]{"Site","89.6","Night","48","20","","FM","SK","18","6"});
        using(var shared=new RadioReceiver(game,new[]{day,night})) {
            shared.Position(48,20,17);
            shared.Tune(day);
            shared.Position(48,20,18);
            Check(shared.Selected==night,"FM program switches at 18:00 without retuning");
            shared.Tune(day);
            Check(shared.Selected==night,"stale list entry follows the current FM program");
            shared.ChangeMode(RadioMode.Am);
            shared.Position(48,20,6);
            shared.ChangeMode(RadioMode.Fm);
            Check(shared.Selected==day,"FM preset follows the morning schedule");
        }
        var japanese=new RadioStation(new[]{"Tokyo","90.1","Test","35.7","139.7","","Japan"});
        Check(japanese.Band==RadioBand.Japan && japanese.ToString().Contains("FM Япония"),"Japanese band can overlap European FM");
        using(var receiver=new RadioReceiver(game)) {
            receiver.Position(0,0);
            var broken=new RadioStation(new[]{"Test","88.0","Test","0","0","http://127.0.0.1:1/unavailable"});
            receiver.Tune(broken);
            string notice=null;
            var deadline=DateTime.UtcNow.AddSeconds(17);
            while(notice==null && DateTime.UtcNow<deadline) { Thread.Sleep(40); notice=receiver.TakeNotice(); }
            Check(notice=="Не удалось подключиться к потоку" && receiver.Status.Contains(notice) && receiver.TakeNotice()==null,"failed decoder connection reports once");
            receiver.Stop();
            Check(receiver.TakeNotice()==null && receiver.Status=="Радио выключено","stopping clears outstanding notice");
        }
        Console.WriteLine("PASS radio catalogue, all Belarus transmitters, frequency bands, range, missing streams and failed connection.");
    }

    static void CheckRadioModes() {
        var lw=new RadioStation(new[]{"Site","198","LW","0","0","","Lw"});
        var mw=new RadioStation(new[]{"Site","999","MW","0","0","","Mw"});
        var dab=new RadioStation(new[]{"Site","220","DAB","0","0","https://example.invalid/radio","Dab","11D","Network","First"});
        var other=new RadioStation(new[]{"Site","220","DAB","1","0","","DabPlus","11D","Network","Second"});
        var secondService=new RadioStation(new[]{"Site","220","Music","0","0","","DabPlus","11D","Network","First"});
        using(var radio=new RadioReceiver(Path.Combine(Path.GetTempPath(),"AudioDrive-radio-test-no-decoder"),
            new[]{mw,lw,dab,other,secondService})) {
            radio.ChangeMode(RadioMode.Am);
            radio.Position(500/111.195,0,21);
            Check(radio.Available().SequenceEqual(new[]{lw}),"AM daytime range");
            radio.Position(500/111.195,0,22);
            Check(radio.Available().Contains(mw),"AM nighttime begins at 22");
            radio.Tune(mw);
            radio.Position(500/111.195,0,5);
            Check(radio.Available().Contains(mw),"AM nighttime lasts until 06");
            radio.Position(500/111.195,0,6);
            Check(!radio.Available().Contains(mw) && radio.TakeNotice()=="Сигнал потерян" &&
                radio.TakeNotice()==null,"AM signal loss at 06 is reported once");
            radio.Position(801/111.195,0,0);
            Check(radio.Available().Length==0,"AM beyond 800 km");
            radio.ChangeMode(RadioMode.Digital);
            radio.Position(.5,0,12);
            Check(radio.Available().Length==3 && Equals(dab.MultiplexKey,secondService.MultiplexKey) &&
                !Equals(dab.MultiplexKey,other.MultiplexKey),"digital services group by physical transmitter");
            radio.Tune(dab);
            radio.Position(90/111.195,0);
            Check(radio.Selected==dab && !radio.Available().Contains(dab) &&
                !radio.Status.Contains("сигнал потерян"),"digital reception beyond scan radius");
            radio.Position(101/111.195,0);
            Check(radio.Selected==dab && radio.Status.Contains("сигнал потерян"),"digital receiver retains transmitter");
            radio.Position(90/111.195,0);
            Check(!radio.Status.Contains("сигнал потерян"),"digital resumes inside reception radius");
            radio.ChangeMode(RadioMode.Am);
            Check(radio.Selected==mw,"AM preset retained");
        }
        Console.WriteLine("PASS AM schedules, digital multiplexes and reception.");
    }
    static void CheckRadioReceptionRules() {
        using(var receiver=new RadioReceiver(Path.Combine(Path.GetTempPath(),"AudioDrive-radio-test-no-decoder"))) {
            receiver.Position(55.75204,37.61781);
            var station=receiver.Available().First(s=>s.Frequency==72.92 && s.Name=="Радио Радонеж");
            receiver.Position(station.Latitude+49.9/111.195,station.Longitude);
            Check(!receiver.ListLabel(station).Contains("Слабый сигнал"),"clear signal label below 50 km");
            receiver.Position(station.Latitude+50.1/111.195,station.Longitude);
            Check(receiver.ListLabel(station).Contains("Слабый сигнал"),"weak signal label above 50 km");
            receiver.Position(station.Latitude+74.9/111.195,station.Longitude);
            Check(receiver.Available().Contains(station) && receiver.ListLabel(station).Contains("Слабый сигнал"),"weak station remains on the dial within 75 km");
            receiver.HideWeakStations=true;
            Check(!receiver.Available().Contains(station) && receiver.Available().All(s=>!receiver.ListLabel(s).Contains("Слабый сигнал")),
                "radio filter hides weak stations and leaves clear stations");
            receiver.HideWeakStations=false;
            Check(receiver.Available().Contains(station),"disabled filter restores weak stations");
            receiver.Position(station.Latitude+75.1/111.195,station.Longitude);
            Check(!receiver.Available().Contains(station) && receiver.Tune(station)=="Станция вне зоны настройки.","unavailable for new tuning beyond 75 km");
            var selected=new RadioStation(new[]{"Test","95.05","Test station","0","0","http://127.0.0.1:1/unavailable"});
            receiver.Position(0,0);
            receiver.Tune(selected);
            receiver.HideWeakStations=true;
            receiver.Position(60/111.195,0);
            Check(receiver.Status.Contains(selected.Description) && !receiver.Status.Contains("сигнал потерян"),"filter does not turn off current weak reception");
            receiver.Position(90/111.195,0);
            Check(receiver.Status.Contains(selected.Description) && !receiver.Status.Contains("сигнал потерян"),"selected reception continues beyond scan range");
            receiver.Position(101/111.195,0);
            Check(receiver.Status.Contains("сигнал потерян"),"reception lost at 100 km");
            receiver.Position(90/111.195,0);
            Check(receiver.Status.Contains("сигнал потерян"),"lost signal does not reacquire outside scan range");
            receiver.Position(74/111.195,0);
            Check(!receiver.Status.Contains("сигнал потерян"),"selected station can reacquire within scan range");
            var hidden=new RadioStation(new[]{"Test","95.05","Hidden station","55.03258","37.61781","http://127.0.0.1:1/unavailable"});
            receiver.Position(hidden.Latitude,hidden.Longitude); receiver.Tune(hidden);
            receiver.Position(55.75204,37.61781);
            var next=receiver.Available().First(s=>s.Band==RadioBand.Fm && s.Frequency>hidden.Frequency);
            receiver.Step(1);
            Check(receiver.Status.Contains(next.Description),"stepping from hidden station selects next frequency in the dial");
        }
        Console.WriteLine("PASS radio scan range, weak signal labels, continuing reception, signal loss and tuning.");
    }

    static void CheckAudioArchive(string game) {
        var archive=AudioArchive.Open(Path.Combine(game,"Audio"));
        Check(archive!=null && archive.Names.Count()==186 && archive.Names.Contains("transit-tram-bell") && archive.Names.Contains("transit-tram-open") && archive.Names.Contains("transit-tram-close") && archive.Names.Contains("transit-tram-curve") && Enumerable.Range(0,3).All(i=>archive.Names.Contains("transit-tram-joint"+i)) && archive.Names.Contains("transit-tram-fan") && archive.Names.Contains("transit-tram-off") && archive.Names.Contains("transit-trolley-regen") && archive.Names.Contains("transit-trolley-fan") && archive.Names.Contains("transit-trolley-off") && !archive.Names.Contains("transit-bus") && archive.Names.Contains("transit-bus-idle") && archive.Names.Contains("transit-bus-off") && archive.Names.Contains("transit-diesel-off"),"all compressed clips available");
        foreach(string clip in archive.Names.Where(n=>n.StartsWith("transit-")))
            Check(archive.Read(clip,1,30).Any(x=>Math.Abs((int)x)>500),"transit recording "+clip);
        for(int i=0;i<10;i++) Check(archive.Read("traffic-"+i,1,30).Any(x=>Math.Abs((int)x)>1500),"traffic recording "+i);
        var scene=new EnvironmentFrame(Surrounding.Motorway,new AudiblePlace[0]);
        var road=new Road {Motorway=true,Back=new Road {Allowed=true}};
        scene.SetTraffic(road,1,0);
        Check(scene.TrafficSides==1,"opposite traffic on left");
        road.TrafficSide=-1;
        scene.SetTraffic(road,1,0);
        Check(scene.TrafficSides==2,"opposite traffic on right");
        road.Back.Allowed=false;
        scene.SetTraffic(road,1,0);
        Check(scene.TrafficSides==0,"no invented passing lane");
        scene.SetTraffic(road,0,1);
        var traffic=new PassingTraffic(Path.Combine(game,"Audio"),new Random(42));
        double l=0,r=0;
        for(int block=0;block<400;block++) {
            traffic.Select(scene,0,1024,false);
            for(int j=0;j<1024;j++) {
                double a=0,b=0;
                traffic.Add(ref a,ref b,1);
                l+=Math.Abs(a); r+=Math.Abs(b);
            }
        }
        Check(l>r*1.5 && r>10000,"passing traffic left of right shoulder");
        traffic.Select(null,0,1024,false);
        for(int i=0;i<12000;i++) traffic.Add(ref l,ref r,1);
        l=r=0; traffic.Add(ref l,ref r,1);
        Check(l==0 && r==0,"traffic fades on disable");
        Check(archive.Read("menu-music",2,900).Length>1000000 && archive.Read("engine-idle",1,30).Any(s=>s!=0),"stereo and mono audio decode");
        using(var resource=typeof(AudioArchive).Assembly.GetManifestResourceStream("Audio.dat"))
        using(var buffer=new MemoryStream()) {
            resource.CopyTo(buffer);
            byte[] bytes=buffer.ToArray(); bytes[32]^=1;
            bool rejected=false;
            try { AudioArchive.Decrypt(bytes); } catch(InvalidDataException) { rejected=true; }
            Check(rejected,"modified encrypted archive rejected");
        }
        Console.WriteLine("PASS authenticated compressed audio, exact catalogue and stereo decoding.");
    }
    static void CheckAuditRegressions() {
        string folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"audit")).FullName;
        var profiles=new DriverProfiles();
        var driver=profiles.Add("A","М","RU");
        driver.TaxiOrder=new TaxiOrder {Fare="100",PickupExperience=10,ReducedExperience=5,Country="RU"};
        try {
            Realism.IgnoreClosures=true;
            RewardedWork.RecordTravel(driver);
        } finally { Realism.IgnoreClosures=false; }
        var file=Path.Combine(folder,"Drivers.json");
        File.WriteAllText(file+".bak1",JsonSerializer.Serialize(profiles,DriverProfiles.SaveFormat));
        foreach(var bad in new[]{"{}","{\"Version\":1}","{\"Version\":1,\"Drivers\":[{}]}",
            "{\"Version\":1,\"ActiveId\":\"a\",\"Drivers\":[{\"Id\":\"a\"},{\"Id\":\"a\"}]}"}) {
            File.WriteAllText(file,bad);
            var restored=DriverProfiles.Load(folder);
            Check(restored.Recovered && restored.Active.Id==driver.Id,"partial document must not hide a valid backup");
            var order=restored.Active.TaxiOrder;
            Check(order.Payment==50 && order.AwardedExperience==5 && Skills.Reputation(restored.Active,100,25,false,penalty:order.RewardPenalty)==25,
                "discounted reward persists across restart after settings change");
        }
        profiles.RemoveDriver(driver,folder);
        var empty=DriverProfiles.Load(folder);
        Check(!empty.Recovered && empty.Drivers.Count==0,"intentional deletion of last driver is respected");
        Console.WriteLine("PASS incomplete saves, duplicate driver IDs, empty roster and persistent order penalty.");

        string path=Path.Combine(folder,"map.osm");
        string xml="<osm version='0.6'>";
        for(int i=1;i<=5;i++) xml+="<node id='"+i+"' lat='0.00"+i+"' lon='0'/>";
        for(int i=1;i<=4;i++) xml+="<way id='"+i+"'><nd ref='"+i+"'/><nd ref='"+(i+1)+"'/><tag k='highway' v='residential'/>"+(i==2?"<tag k='access' v='private'/>":"")+"</way>";
        xml+="</osm>";
        foreach(int size in new[]{0,100000}) {
            string original=xml+new string(' ',size);
            File.WriteAllText(path,original);
            var stamp=File.GetLastWriteTimeUtc(path);
            string index=AddressStore.CachePath(folder,new[]{path},null);
            var world=MapImport.Load(new[]{path},0,0,_=>{},addressIndex:index);
            Check(AddressStore.CachePath(folder,new[]{path},null)==index,"source version is stable on reads");
            var nodes=world.Junctions.OrderBy(n=>n.Y).ToArray();
            var start=nodes.First().Roads.Single();
            var route=RoutePlan.Build(world,start,0,nodes.Last(),mode:RouteMode.Shortest,maxCost:1000);
            Check(route!=null && Math.Abs(route.Meters-444.78)<0.1 && route.EstimatedSeconds>180,"permission adds time but no fictitious metres");
            Check(RoutePlan.Build(world,start,0,nodes.Last(),mode:RouteMode.Shortest,maxCost:300)==null,"actual distance still bounded");
            File.WriteAllText(path,original.Replace("private","yes    "));
            File.SetLastWriteTimeUtc(path,stamp);
            string after=AddressStore.CachePath(folder,new[]{path},null);
            Check(index!=after,"same size and timestamp map replacement");
            var revised=MapImport.Load(new[]{path},0,0,_=>{},addressIndex:after);
            Check(!revised.Junctions.SelectMany(n=>n.Roads).Any(r=>r.Access!=null && r.Access.Permit),"region layers match updated map");
        }
        Console.WriteLine("PASS map replacement with preserved timestamps, permit ETA and distance caps.");

        string download=Path.Combine(folder,"download.part");
        using(var output=new BinaryWriter(File.Create(download))) {
            foreach(string kind in new[]{"OSMHeader","OSMData"}) {
                output.Write(System.Net.IPAddress.HostToNetworkOrder(kind.Length+4));
                output.Write((byte)10); output.Write((byte)kind.Length); output.Write(System.Text.Encoding.ASCII.GetBytes(kind));
                output.Write(new byte[]{24,4,10,2,8,1});
            }
        }
        Pbf.ValidateDownload(download,CancellationToken.None);
        using(var stream=File.OpenWrite(download)) stream.SetLength(stream.Length-1);
        bool truncated=false;
        try { Pbf.ValidateDownload(download,CancellationToken.None); } catch(InvalidDataException) { truncated=true; }
        Check(truncated,"truncated final map block");
        Console.WriteLine("PASS framing validation before installing a downloaded map.");
        CheckDensePbf(Path.Combine(folder,"dense.pbf"));
        var percentages=new List<string>();
        var tracker=new NodeProgress(percentages.Add,50007,"Roads");
        for(int node=0;node<50007;node++) tracker.Update(node);
        Check(percentages.SequenceEqual(Enumerable.Range(0,100).Select(n=>"Roads. "+n+"%.")),
            "bounded, monotonic junction progress, including non-multiple totals");
        var currentLanguage=GameLanguage.Code;
        try {
            GameLanguage.UseForSession("en");
            string report=MapImport.LinkProgress(20000,2,3,51);
            Check(report.Contains("51%") && report.Contains("Map 2 of 3") && report.All(c=>c<128) &&
                !MapImport.LinkProgress(20000,2,3,-1).Contains("%"),"per-region layer progress and unknown gzip length");
            GameLanguage.UseForSession("ru");
            Check(MapImport.LinkProgress(10000,1,1,33).Contains("33% слоя дорог"),"Russian layer progress");
        } finally { GameLanguage.UseForSession(currentLanguage); }
        CheckMapCompression();
    }
    static void CheckMapCompression() {
        var payload=new byte[204813];
        new Random(88).NextBytes(payload);
        void Write(BinaryWriter writer) {
            for(int i=0;i<payload.Length;i+=513) writer.Write(payload,i,Math.Min(513,payload.Length-i));
        }
        foreach(bool parallel in new[]{false,true}) {
            string path=Path.Combine(AppContext.BaseDirectory,"map-pipe-"+Guid.NewGuid().ToString("N")+".bin");
            try {
                using(var target=PackedCache.CreateRegion(path)) MapImport.WriteCompressed(target,4096,parallel,Write);
                using var input=PackedCache.OpenRegion(path);
                using var restored=new MemoryStream();
                input.CopyTo(restored);
                Check(restored.ToArray().SequenceEqual(payload),"complete map archive under backpressure");
            } finally { File.Delete(path); }
            bool cancelled=false,failed=false;
            try {
                using var sink=new MemoryStream();
                MapImport.WriteCompressed(sink,4096,parallel,w=>{Write(w);throw new OperationCanceledException();});
            } catch(OperationCanceledException) { cancelled=true; }
            try {
                using var full=new MemoryStream(new byte[8],true);
                MapImport.WriteCompressed(full,4096,parallel,Write);
            } catch(NotSupportedException) { failed=true; }
            Check(cancelled && failed,"archive producer and output errors reach caller");
        }
        Console.WriteLine("PASS map compression, bounded pipeline, cancellation and write failures.");
    }
    static void CheckDensePbf(string path) {
        static byte[] Field(byte tag,params byte[] bytes) {
            Check(bytes.Length<128,"small test field");
            return new byte[]{tag,(byte)bytes.Length}.Concat(bytes).ToArray();
        }
        void Write(byte[] dense,bool compressed,byte[] mixed=null) {
            using var output=new BinaryWriter(File.Create(path));
            void Blob(string type,byte[] content,bool pack) {
                byte[] blob;
                if(pack) {
                    using var bytes=new MemoryStream();
                    using(var z=new System.IO.Compression.ZLibStream(bytes,System.IO.Compression.CompressionLevel.Fastest,true))
                        z.Write(content);
                    blob=new byte[]{16,(byte)content.Length}.Concat(Field(26,bytes.ToArray())).ToArray();
                } else blob=Field(10,content);
                Check(blob.Length<128,"small test blob");
                output.Write(System.Net.IPAddress.HostToNetworkOrder(type.Length+4));
                output.Write(Field(10,System.Text.Encoding.ASCII.GetBytes(type)));
                output.Write(new byte[]{24,(byte)blob.Length});
                output.Write(blob);
            }
            Blob("OSMHeader",new byte[]{8,1},false);
            if(mixed!=null) {
                Blob("OSMData",mixed,compressed);
                return;
            }
            var strings=Field(10,10,0,10,1,107,10,1,118);
            Blob("OSMData",strings.Concat(Field(18,Field(18,dense))).ToArray(),compressed);
            Blob("OSMData",strings.Concat(Field(18,Field(18,8,8,64,0,72,0))).ToArray(),compressed);
        }
        foreach(bool compressed in new[]{true,false}) {
            // Fields out of order, empty and split packed sequences, negative
            // deltas, an unpacked value, and a tag split across two fields.
            Write(new byte[]{74,3,1,2,0,10,2,2,4,66,0,66,3,2,2,1,8,1,82,1,1,82,4,2,0,0,0},compressed);
            var seen=new List<(long,long,long,string)>();
            var tracking=new Dictionary<long,int>();
            Pbf.Read(path,(id,y,x,tags)=>seen.Add((id,(long)Math.Round(y*1e7),(long)Math.Round(x*1e7),
                tags?.GetValueOrDefault("k"))),null,index:tracking,reuseNodeTags:true);
            var progress=new List<int>();
            Pbf.Read(path,(_,_,_,_)=>{},null,index:tracking,percent:progress.Add);
            Check(progress.SequenceEqual(new[]{0,50,100}),"PBF phase progress counts only requested blocks");
            Check(seen.SequenceEqual(new (long,long,long,string)[]{
                (1,1,-1,"v"),(3,2,0,null),(2,1,0,null),(4,0,0,null)}),"streaming PBF columns and reused block boundaries");
        }
        foreach(bool compressed in new[]{true,false}) {
            var table=Field(10,new[]{"","name","A","B","type","multipolygon","ref"}
                .SelectMany(s=>Field(10,System.Text.Encoding.ASCII.GetBytes(s))).ToArray());
            var group=Field(18,Field(18,8,2,64,2,72,4)
                .Concat(Field(26,8,11,18,2,1,6,26,2,2,3,66,2,2,2))
                .Concat(Field(34,8,30,18,1,4,26,1,5,66,1,0,74,1,22,82,1,1))
                .Concat(Field(26,8,12,18,1,1,26,1,3,66,2,4,1)).ToArray());
            Write(null,compressed,(compressed ? table.Concat(group) : group.Concat(table)).ToArray());
            var index=new Dictionary<long,int>();
            int relations=0,nodes=0;
            Pbf.Read(path,null,null,(id,m,t)=>{
                Check(id==30 && m.Single().Id==11 && t["type"]=="multipolygon","mixed block relation");
                relations++;
            },index);
            Check(relations==1 && index.Values.Single()==7,"index covers all types on first pass");
            var owned=new List<Dictionary<string,string>>();
            Pbf.Read(path,null,(id,r,t)=>owned.Add(t),index:index);
            Check(owned.Count==2 && owned[0]["name"]=="A" && owned[1]["name"]=="B","independent way tags");
            var scratch=new Dictionary<string,string>();
            int ways=0;
            Pbf.Read(path,null,(id,r,t)=>{
                Check(ReferenceEquals(scratch,t) && owned[ways].SequenceEqual(t)
                    && r.SequenceEqual(ways==0 ? new long[]{1,2} : new long[]{2,1}),"way scratch cleared between callbacks");
                ways++;
            },index:index,wayBuffer:scratch);
            Pbf.Read(path,(id,y,x,t)=>nodes++,null,index:index);
            Check(ways==2 && nodes==1,"mixed block covered on subsequent passes");
            foreach(var bad in new[]{new byte[]{8,11,18,1,1},new byte[]{8,11,18,1,1,26,1,10}}) {
                Write(null,compressed,table.Concat(Field(18,Field(26,bad))).ToArray());
                bool failed=false;
                try { Pbf.Read(path,null,(_,_,_)=>{},wayBuffer:scratch); } catch(InvalidDataException) { failed=true; }
                Check(failed,"reject malformed way tags");
            }
        }
        // The cafe must keep its own tags after the following road reuses
        // the import buffer, right up to the delayed creation of the POI.
        var names=Field(10,new[]{"","name","A","B","amenity","cafe","highway","road"}
            .SelectMany(s=>Field(10,System.Text.Encoding.ASCII.GetBytes(s))).ToArray());
        var features=Field(18,Field(18,10,2,2,2,66,2,0,0,74,3,0,128,64)
            .Concat(Field(26,8,11,18,2,1,4,26,2,2,5,66,2,2,2))
            .Concat(Field(26,8,12,18,2,1,6,26,2,3,7,66,2,2,2)).ToArray());
        Write(null,false,names.Concat(features).ToArray());
        var imported=MapImport.Load(path,0,0,_=>{});
        Check(imported.Places.Any(p=>p.OsmId==11 && p.Tags["name"]=="A" && p.Tags["amenity"]=="cafe" &&
            !p.Tags.ContainsKey("highway")) && imported.RoadTags(12)["name"]=="B","way tags survive deferred feature creation");
        foreach(var broken in new[]{new byte[]{8,2,64,2},new byte[]{8,2,64,2,72,0,82,1,1},
            new byte[]{8,2,64,2,72,0,82,3,1,7,0},new byte[]{8,2,64,2,72,0,82,2,1,2},
            new byte[]{10,2,2,2,66,2,0,0,74,2,0,0,82,1,0}}) {
            Write(broken,true);
            bool failed=false;
            try { Pbf.Read(path,(_,_,_,_)=>{},null); } catch(InvalidDataException) { failed=true; }
            Check(failed,"reject incomplete coordinates and bad string indices");
        }
        foreach(byte[] entity in new[]{Field(10,8,2,64,0),Field(10,8,2,72,0),Field(10,64,0,72,0),
            Field(26,66,1,2),Field(34,18,1,1,26,1,2)}) {
            Write(null,false,names.Concat(Field(18,entity)).ToArray());
            bool failed=false;
            try { Pbf.Read(path,(_,_,_,_)=>{},(_,_,_)=>{},(_,_,_)=>{}); }
            catch(InvalidDataException) { failed=true; }
            Check(failed,"reject missing entity IDs and coordinates, preserve explicit zeroes");
        }
        Console.WriteLine("PASS raw and zlib PBF, split packed columns, tag reuse, shortened blocks and malformed coordinates.");
    }
    static void CheckRealism() {
        string root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"realism")).FullName;
        string file=Path.Combine(root,"bridge.osm"),index=Path.Combine(root,"index.bin");
        string settings=Path.Combine(root,"settings.txt");
        Check(!SpeechSettings.Load(settings).IgnoreClosures,"closures default off");
        var config=SpeechSettings.Load(settings); config.IgnoreClosures=true; config.Save(settings);
        Check(SpeechSettings.Load(settings).IgnoreClosures,"closure preference saved");
        using(var writer=new StreamWriter(file)) {
            writer.WriteLine("<osm version='0.6'>");
            for(int i=1;i<=7;i++) writer.WriteLine("<node id='{0}' lat='0.00{0}' lon='0'/>",i);
            for(int i=1;i<7;i++) writer.WriteLine("<way id='{0}'><nd ref='{0}'/><nd ref='{1}'/><tag k='highway' v='service'/>{2}</way>",i,i+1,
                i==2 ? "<tag k='bridge' v='yes'/><tag k='access' v='no'/><tag k='motor_vehicle' v='no'/>" : i==1 ? "<tag k='oneway' v='yes'/>" :
                i==3 || i==4 ? "<tag k='access' v='private'/>" : i==6 ? "<tag k='motor_vehicle:conditional' v='no @ (Mo 09:00-11:00)'/>" : "");
            writer.WriteLine("<relation id='55'><member type='way' role='from' ref='2'/><member type='way' role='to' ref='2'/><member type='node' role='via' ref='3'/><tag k='type' v='restriction'/><tag k='restriction' v='only_u_turn'/></relation></osm>");
        }
        try {
            Realism.Clock=new GameClock(new DateTimeOffset(2026,1,5,10,0,0,TimeSpan.Zero));
            MapImport.Load(new[]{file},0,0,_=>{},addressIndex:index,spoolThreshold:0);
            string cache=index+MapImport.PreparedMapSuffix+WorldCache.Suffix;
            var stamp=File.GetLastWriteTimeUtc(cache);
            var world=MapImport.Load(new[]{file},0,0,_=>{},addressIndex:index);
            var nodes=world.Junctions.OrderBy(p=>p.Y).ToArray();
            var start=nodes[0].Roads.Single();
            Check(!nodes[6].Roads.Single().Allowed,"conditional restriction in game time");
            Realism.Clock.JumpTo(Realism.Clock.Now.AddHours(2));
            Check(nodes[6].Roads.Single().Allowed,"conditional restriction expired");
            Check(RoutePlan.Alternatives(world,start,0,nodes[6],null,0,172).Length==0,"bridge closed by default");
            Realism.IgnoreClosures=true;
            var routes=RoutePlan.Alternatives(world,start,0,nodes[6],null,0,172);
            Check(routes.Length==2 && !routes[0].Roads[0].Back.Allowed,"cached closure override keeps one-way direction");
            var car=new Drive(world); car.SetStart(start,0); car.SetRoute(routes[0]);
            Check(car.EnableAutopilot()==null,"permit route autopilot");
            for(int i=0;i<8000 && car.AutopilotActive && !car.AtPermit;i++) car.Tick(0.03,false,false,false);
            Check(car.AtPermit && car.Lane.WayId==2,"permit needed even with closure override");
            for(int i=0;i<350;i++) car.Tick(0.03,false,false,false);
            Check(car.AtPermit && car.AutopilotActive && car.Speed<0.1,"wait for permission");
            car.ApprovePermit();
            for(int i=0;i<8000 && car.AutopilotActive;i++) car.Tick(0.03,false,false,false);
            Check(car.Arrived && !car.AtPermit,"continuous private roads need one request");
            var taxi=new TaxiOrder {Fare="200",PickupExperience=10,ReducedExperience=5};
            var food=new FoodOrder {Fare="200",PickupExperience=10,ReducedExperience=5};
            Check(taxi.Payment==100 && food.Payment==100 && taxi.AwardedExperience==5 && food.PickupReward==5,"existing orders use active penalty");
            Check(RoadAccess.Gate(new Dictionary<string,string>{{"barrier","block"},{"access","no"}})==EntranceGate.Closed &&
                RoadAccess.Gate(new Dictionary<string,string>{{"barrier","gate"},{"access","customers"}})==EntranceGate.Permit &&
                RoadAccess.RestrictionFor("permit")==RoadRestriction.Permit && RoadAccess.RestrictionFor("delivery")==RoadRestriction.Delivery,"physical and private access are separate");
            Check(Realism.Payment(200)==100 && Skills.ExperienceQuote(null,new DriverNeeds{Hunger=70,Alertness=100},100)==35 &&
                Skills.Reputation(null,100,25,false)==25 && Drive.AppearanceReputation(100,10)==0,"additive penalties");
            Realism.IgnoreClosures=false;
            Check(taxi.Payment==200 && food.Payment==200 && taxi.AwardedExperience==10 && food.PickupReward==10,"no duplicate penalty after toggle");
            Check(!routes[0].Roads[1].Allowed && File.GetLastWriteTimeUtc(cache)==stamp &&
                RoutePlan.Alternatives(world,start,0,nodes[6],null,0,172).Length==0,"disable without rebuilding cache");
            Console.WriteLine("PASS closures, conditional access, permit stop and stacked penalties.");
        } finally { Realism.IgnoreClosures=false; Realism.Clock=null; }
    }
    static void CheckImportEdgeBuffer() {
        using var store=new ImportRoadStore();
        var nodes=Enumerable.Range(0,6).Select(i=>new Spot {X=i*50}).ToArray();
        Road Segment(int index,int direction,RoadImpact impact=RoadImpact.None) {
            var way=new MapImport.Way {Id=10+index,Name="Way "+index,Surface="concrete",Direction=direction,HalfWidth=3.25};
            var edge=MapImport.Connect(nodes[index],nodes[index+1],way.Name,way.Surface,direction,
                way:way.Id,atB:impact,attach:false);
            int style=-1;
            store.Add(edge,way,ref style);
            return edge;
        }
        Segment(0,1);
        var pinned=Segment(2,0,RoadImpact.Railway);
        Segment(4,-1);
        Check(nodes.Select(p=>p.Link.Value.HasExit).SequenceEqual(new[]{true,false,true,true,false,true}) &&
            nodes.Select(p=>p.Link.Value.RequiresRules(new())).SequenceEqual(new[]{false,false,true,true,false,false}),
            "per-junction flags distinguish exit direction and special rules");
        int serial=0;
        foreach(var p in nodes) serial=p.Link.Value.Assign(serial);
        var buffer=new ImportRoadStore.EdgeBuffer();
        Road Get(int i) => nodes[i].Link.Value.ReadEdges(buffer).Single();
        var first=Get(0);
        Check(first.Allowed && !first.Back.Allowed && Get(1)==first.Back && Get(2)==pinned,"directed pair and pinned identity");
        first.AxisStart=2;
        first.Back.ReversibleForward=true;
        buffer.Clear();
        var reverse=Get(5);
        Check(reverse==first.Back && Get(4)==reverse.Back && reverse.Allowed && !reverse.Back.Allowed &&
            reverse.WayId==14 && reverse.Name=="Way 4" && reverse.To==nodes[4] && reverse.CacheId==6 &&
            !reverse.ReversibleForward && reverse.Back.AxisStart==0 && reverse.Back.PlainSegment,"reset both ends of a reused pair");
        Check(Get(3)==pinned.Back && pinned.EndImpact==RoadImpact.Railway,"never recycle a pinned road");
        var permanent=nodes[0].Roads.Single();
        buffer.Clear();
        Check(Get(1)==permanent.Back && permanent!=first && permanent.WayId==10,"materialized pair survives scratch reuse");
        Console.WriteLine("PASS temporary road pairs, direction changes, pinned edges and permanent references.");
    }
    static void CheckDiskJunctions() {
        string root=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"dense-roads")).FullName;
        string file=Path.Combine(root,"grid.osm");
        const int side=36;
        using(var writer=new StreamWriter(file)) {
            writer.WriteLine("<osm version='0.6'>");
            for(int i=1;i<=side*side;i++) {
                string tag=i switch {
                    41=>"<tag k='highway' v='traffic_signals'/>",
                    63=>"<tag k='highway' v='speed_camera'/>",
                    501=>"<tag k='barrier' v='gate'/>",
                    739=>"<tag k='highway' v='crossing'/>",
                    _=>""
                };
                writer.WriteLine(FormattableString.Invariant($"<node id='{i}' lat='{(i-1)/side*0.0004}' lon='{(i-1)%side*0.0004}'>{tag}</node>"));
            }
            void Write(long id,int a,int b,string extra) {
                writer.WriteLine($"<way id='{id}'><nd ref='{a}'/><nd ref='{b}'/><tag k='name' v='Grid {id}'/>"+
                    $"<tag k='highway' v='primary'/><tag k='lanes' v='4'/>{extra}</way>");
            }
            for(int i=1;i<=side*side;i++) {
                if(i%side!=0) Write(2*i,i,i+1,(i%113) switch {
                    13=>"<tag k='oneway' v='-1'/>",
                    14=>"<tag k='toll' v='yes'/>",
                    15=>"<tag k='bridge' v='yes'/><tag k='layer' v='1'/>",
                    16=>"<tag k='access' v='private'/>",
                    17=>"<tag k='placement' v='right_of:1'/>",
                    18=>"<tag k='oneway' v='reversible'/>",
                    _=>""
                });
                if(i<=side*(side-1)) Write(2*i+1,i,i+side,i%29==0 ? "<tag k='oneway' v='yes'/>" : "");
            }
            // Reuse a plain way style, then encounter a traffic light, a
            // zero-length segment, a toll booth, and ordinary segments again.
            writer.WriteLine(@"<node id='9001' lat='0.001' lon='0.0011'><tag k='barrier' v='toll_booth'/></node>
                <way id='8000'><nd ref='38'/><nd ref='39'/><nd ref='40'/><nd ref='41'/><nd ref='42'/>
                <nd ref='42'/><nd ref='43'/><nd ref='9001'/><nd ref='44'/><nd ref='45'/><nd ref='46'/>
                <tag k='highway' v='residential'/><tag k='oneway' v='-1'/><tag k='maxspeed:advisory' v='30'/></way>");
            writer.WriteLine(@"<relation id='8001'><member type='way' ref='2' role='from'/>
                <member type='node' ref='2' role='via'/><member type='way' ref='5' role='to'/>
                <tag k='type' v='restriction'/><tag k='restriction' v='no_left_turn'/></relation>
                <relation id='8002'><member type='way' ref='6' role='from'/>
                <member type='node' ref='4' role='via'/><member type='way' ref='8' role='to'/>
                <tag k='type' v='connectivity'/><tag k='connectivity' v='2:1'/></relation></osm>");
        }
        var a=Path.Combine(root,"direct.bin");
        var b=Path.Combine(root,"disk.bin");
        World Load(string index,long threshold) => MapImport.Load(new[]{file},0,0,_=>{},addressIndex:index,spoolThreshold:threshold);
        var direct=Load(a,long.MaxValue);
        var disk=Load(b,0);
        string snapshot=MapImport.PreparedMapSuffix+WorldCache.Suffix;
        foreach(var suffix in new[]{snapshot,".roads-v1.bin"})
            Check(File.ReadAllBytes(a+suffix).SequenceEqual(File.ReadAllBytes(b+suffix)),"dense graph and road index match "+suffix);
        long[][] Routes(World map) {
            var start=map.Junctions.Single(p=>p.NetworkId==1).Roads.Single(r=>r.WayId==2);
            var target=map.Junctions.Single(p=>p.NetworkId==side*side);
            Check(start.Turns!=null && map.Junctions.Single(p=>p.NetworkId==3).Roads.Single(r=>r.WayId==6).Connections!=null,
                "turn restrictions and lane links retained");
            foreach(var p in map.Junctions)
                foreach(var e in p.Roads)
                    Check(e.Back.Back==e && e.Back.To==p && e.To.Roads.Contains(e.Back),"both endpoints share a road pair");
            return RoutePlan.Alternatives(map,start,0,target,null,0,172)
                .Select(plan=>plan.Roads.Select(edge=>edge.WayId).ToArray()).ToArray();
        }
        var extended=disk.Junctions.SelectMany(n=>n.Roads).Where(e=>e.WayId==8000 && e.MappedForward).ToArray();
        Check(extended.Length==9 && extended.All(e=>!e.Allowed && e.Back.Allowed) &&
            extended.Single(e=>e.To.NetworkId==41).Control!=null &&
            extended.Single(e=>e.To.NetworkId==9001).TollAtEnd!=null &&
            extended.Single(e=>e.WayEnd).To.NetworkId==46,"plain runs preserve controls, tolls, direction and way ends");
        var reference=Routes(direct);
        Check(reference.Length==2,"two route modes");
        foreach(var map in new[]{disk,Load(b,0)}) {
            var plans=Routes(map);
            Check(plans.Length==2 && plans[0].SequenceEqual(reference[0]) && plans[1].SequenceEqual(reference[1]),
                "fastest and shortest route unchanged after disk import and reopen");
        }
        string managed=AddressStore.CachePath(root,new[]{file},null);
        string frame=managed+MapImport.PreparedMapSuffix+WorldCache.Suffix;
        Load(managed,0);
        byte[] expectedFrame=File.ReadAllBytes(frame);
        File.Delete(frame);
        bool interrupted=false,retried=false;
        var recovered=MapImport.Load(new[]{file},0,0,message=>{
            if(message=="Восстанавливаю индекс карты…") retried=true;
            if(!interrupted && message.StartsWith("Запись дорожных блоков.")) {
                interrupted=true;
                throw new IOException("Simulated staging drive failure");
            }
        },addressIndex:managed,spoolThreshold:0);
        Check(interrupted && retried && !Realism.Building && expectedFrame.SequenceEqual(File.ReadAllBytes(frame)) &&
            !Directory.GetFiles(Path.GetDirectoryName(frame),"*.tmp").Any() && Routes(recovered).Length==2,
            "a failed fused pass can be replayed without staging, preserving the complete snapshot");
        Console.WriteLine("PASS compact graph retry without staging after interrupted tile encoding.");
        Console.WriteLine("PASS dense junctions, mixed road segments, identical snapshots, lane links, restrictions, routes and warm reopen.");
    }
    static void CheckCompactRuns() {
        string root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"runs")).FullName;
        string file=Path.Combine(root,"line.osm");
        using(var writer=new StreamWriter(file)) {
            writer.WriteLine("<osm version='0.6'>");
            for(int i=1;i<=610;i++) writer.WriteLine("<node id='{0}' lat='{1}' lon='{2}'/>",i,
                (i*0.0006).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ((i%7)*0.00001).ToString(System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteLine("<node id='701' lat='0.027' lon='0.002'/>");
            writer.WriteLine("<node id='702' lat='0.128' lon='0.0001'><tag k='highway' v='speed_camera'/></node>");
            writer.Write("<way id='800'>");
            for(int i=1;i<=610;i++) writer.Write("<nd ref='{0}'/>",i);
            writer.WriteLine("<tag k='highway' v='primary'/><tag k='lanes' v='4'/><tag k='maxspeed' v='80'/></way>");
            writer.WriteLine("<way id='801'><nd ref='45'/><nd ref='701'/><tag k='highway' v='secondary'/></way></osm>");
        }
        var messages=new List<string>();
        string a=Path.Combine(root,"plain.bin"),b=Path.Combine(root,"compact.bin");
        var plain=MapImport.Load(new[]{file},0,0,_=>{},addressIndex:a);
        var compact=MapImport.Load(new[]{file},0,0,messages.Add,addressIndex:b,spoolThreshold:0);
        Check(messages.Any(m=>m.Contains("610") && (m.StartsWith("Записано участков") || m.StartsWith("Road segments written"))) && compact.Junctions.Count==611,"temporary road storage enabled");
        string suffix=MapImport.PreparedMapSuffix+WorldCache.Suffix;
        Check(File.ReadAllBytes(a+suffix).SequenceEqual(File.ReadAllBytes(b+suffix)),"compact and full graph produce identical bytes");
        var stamp=File.GetLastWriteTimeUtc(b+suffix);
        var acousticStamp=File.GetLastWriteTimeUtc(b+".acoustic-v1.bin");
        World reopened=null;
        foreach(string index in new[]{".roads-v1.bin",".tracks-v2.bin"}) {
            File.WriteAllBytes(b+index,new byte[]{1});
            reopened=MapImport.Load(new[]{file},0,0,messages.Add,addressIndex:b,spoolThreshold:0);
            Check(File.GetLastWriteTimeUtc(b+suffix)==stamp && File.GetLastWriteTimeUtc(b+".acoustic-v1.bin")==acousticStamp && new FileInfo(b+index).Length>1,"repair spatial index without replacing world");
        }
        foreach(var world in new[]{plain,compact,reopened}) {
            var start=world.Junctions.OrderBy(n=>n.Y).First().Roads.Single();
            var end=world.Junctions.OrderByDescending(n=>n.Y).First();
            var routes=RoutePlan.Alternatives(world,start,0,end,null,0,172);
            Check(routes.Length==2 && routes.All(plan=>plan.Roads.Length==609 &&
                plan.Roads.All(e=>e.Back.Back==e && e.To.Roads.Contains(e.Back)) &&
                plan.Roads.Any(e=>e.Cameras!=null)),"compact chain lane, camera and reverse references");
            var branch=world.Junctions.OrderByDescending(n=>n.X).First();
            Check(RoutePlan.Build(world,start,0,branch).Roads.Last().WayId==801,"late intersection links to the main road");
        }
        using(var stream=File.Open(b+suffix,FileMode.Open,FileAccess.ReadWrite)) {
            using var reader=new BinaryReader(stream);
            stream.Position=56;
            var firstPage=reader.ReadInt64();
            stream.Position=firstPage;
            var value=stream.ReadByte();
            stream.Position=firstPage;
            stream.WriteByte((byte)(value^1));
        }
        var damaged=WorldCache.Load(b+suffix);
        bool rejected=false;
        try {
            var bounds=damaged.Start.Pages.Bounds(CancellationToken.None);
            bounds.Calculate(new Dictionary<int,double>{{1,0}},false,false,false,CancellationToken.None);
        } catch(InvalidDataException) { rejected=true; }
        Check(rejected && File.Exists(b+suffix+".invalid"),"late routing page corruption marked for repair");
        var repaired=MapImport.Load(new[]{file},0,0,messages.Add,addressIndex:b,spoolThreshold:0);
        Check(!File.Exists(b+suffix+".invalid") && repaired.Junctions.Count==611 && File.ReadAllBytes(a+suffix).SequenceEqual(File.ReadAllBytes(b+suffix)),"damaged route page rebuilt on reopening");
        Console.WriteLine("PASS disk-backed roads, late branch, camera and identical 40 km routing snapshots.");
    }
    static void CheckStreamingSave() {
        var folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"write-check")).FullName;
        string path=Path.Combine(folder,"test"+WorldCache.Suffix);
        var graph=new World {Start=new Spot(),Location=new MapLocation(0,0,111195)};
        var last=graph.Start;
        for(int i=1;i<=48;i++) {
            var point=new Spot {X=i*2200};
            var road=Edge(graph,last,point,200+i,1);
            if(i==25) {
                road.AxisStart=0.75; road.AxisEnd=-0.25;
                road.ReversibleGroup=44;
                road.Cameras=new List<SpeedCamera>{new SpeedCamera {Id=345,Offset=31}};
                point.ExitSign="Junction"; point.ExitRef="55"; point.Gate=EntranceGate.Timed;
                point.ChokeWidth=3.7; point.Voice=PlaceVoice.School; point.VoiceRadius=70;
            }
            last=point;
        }
        graph.Index();
        bool partial=false;
        WorldCache.Save(path,graph,message=>{
            if(message.StartsWith("Запись дорожных блоков.") && !graph.Start.HasRoads && last.HasRoads) partial=true;
        },1);
        Check(partial && graph.Start.HasRoads && last.HasRoads,"release early tiles and reattach complete snapshot");
        var ready=WorldCache.Load(path);
        var edge=ready.Junctions[24].Roads.Single(e=>e.WayId==225);
        Check(edge.AxisStart==0.75 && edge.AxisEnd==-0.25 && edge.ReversibleGroup==44 &&
            edge.Cameras.Single().Id==345 && edge.To.ExitSign=="Junction" && edge.To.ExitRef=="55" &&
            edge.To.Gate==EntranceGate.Timed && edge.To.ChokeWidth==3.7 &&
            edge.To.Voice==PlaceVoice.School && edge.To.VoiceRadius==70,"optional attributes persist");
        string source=Path.Combine(folder,"road.osm");
        File.WriteAllText(source,@"<osm version='0.6'><node id='1' lat='0' lon='0'/>
            <node id='2' lat='0' lon='0.001'/><way id='9'><nd ref='1'/><nd ref='2'/>
            <tag k='highway' v='primary'/></way></osm>");
        string index=source+".bin";
        bool failed=false;
        var fallback=MapImport.Load(new[]{source},0,0,message=>{
            if(!failed && message.StartsWith("Запись дорожных блоков.")) {
                failed=true;
                throw new IOException("Interrupted after releasing tiles");
            }
        },addressIndex:index);
        Check(failed && fallback.Junctions.Count==2 && fallback.Junctions.All(n=>n.Roads.Count==1) &&
            !File.Exists(index+MapImport.PreparedMapSuffix+WorldCache.Suffix) &&
            !Directory.GetFiles(folder,"ad-cache-*.tmp").Any(),"no partially released map on write failure");
        Console.WriteLine("PASS incremental road release, optional metadata and failed write recovery.");
    }
    static void CheckTileReuse() {
        string dir=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"reuse")).FullName;
        var messages=new List<string>();
        for(int pass=0;pass<3;pass++) {
            var graph=new World {Start=new Spot(),Location=new MapLocation(0,0,111195)};
            if(pass!=0) Edge(graph,new Spot {X=-4000},new Spot {X=-3900},700,1);
            var point=graph.Start;
            for(int i=1;i<=32;i++) {
                var next=new Spot {X=i*2100};
                var edge=Edge(graph,point,next,100+i,1);
                if(pass!=0 && i==13) edge.Allowed=false;
                point=next;
            }
            graph.Index();
            messages.Clear();
            string path=Path.Combine(dir,"graph"+pass+WorldCache.Suffix);
            WorldCache.Save(path,graph,messages.Add);
            var ready=WorldCache.Load(path);
            var current=ready.Start;
            for(int i=1;i<=32;i++) {
                var edge=current.Roads.Single(e=>e.WayId==100+i);
                Check(edge.Allowed==(pass==0 || i!=13) && edge.To.X==i*2100 &&
                    edge.To.Roads.Contains(edge.Back) && edge.Back.Back==edge,"relocated road and changed access");
                current=edge.To;
            }
            if(pass==1) {
                Check(messages.Any(m=>m.EndsWith("блоков: 31.")),"only two adjacent changed tiles rebuilt");
                using(var stream=File.Open(path,FileMode.Open,FileAccess.ReadWrite)) {
                    stream.Position=44;
                    long firstPayload=56+new BinaryReader(stream).ReadInt64();
                    stream.Position=firstPayload;
                    int b=stream.ReadByte(); stream.Position=firstPayload; stream.WriteByte((byte)(b^1));
                }
                File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddSeconds(10));
            }
            if(pass==2) Check(messages.Any(m=>m.EndsWith("блоков: 33.")) &&
                ready.Junctions[0].Roads.Single().WayId==700,"damaged source tile cannot propagate");
        }
        Console.WriteLine("PASS portable tiles, shifted road and node IDs, changed access and damaged prior snapshot.");
    }
    static void CheckCompression() {
        static void RoundTrip(int length) {
            using var source=new MemoryStream();
            var bytes=new byte[length];
            new Random(length).NextBytes(bytes);
            source.Write(bytes);
            var packed=RoadCompression.Pack(source);
            bool zstd=length>=16384 && length<=4194304;
            Check((BitConverter.ToUInt32(packed)==0x315A4441)==zstd,"road codec choice");
            var decoded=RoadCompression.Open(packed,0,packed.Length,out var scratch);
            try {
                using var input=decoded;
                var copy=new byte[length];
                input.ReadExactly(copy);
                Check(input.ReadByte()==-1 && copy.SequenceEqual(bytes),"road codec round trip");
            } finally { if(scratch!=null) System.Buffers.ArrayPool<byte>.Shared.Return(scratch); }
            if(!zstd) return;
            foreach(int replacement in new[]{-1,int.MaxValue,length-1,length}) {
                BitConverter.GetBytes(replacement).CopyTo(packed,4);
                if(replacement==length) packed[8]^=1;
                bool rejected=false;
                try { using var bad=RoadCompression.Open(packed,0,packed.Length,out _); }
                catch(InvalidDataException) { rejected=true; }
                Check(rejected,"reject invalid zstd length or frame");
            }
        }
        foreach(int size in new[]{1,16383,16384,16385,4194304,4194305}) RoundTrip(size);
        System.Threading.Tasks.Parallel.For(0,32,i=>RoundTrip(20000+i));
        Console.WriteLine("PASS mixed road compression, size limits, damaged frames and concurrent reuse.");
    }
    static void CheckRoutingTiles() {
        CheckCompression();
        var map=new World {Start=new Spot(),Location=new MapLocation(0,0,111195)};
        var node=map.Start;
        var chain=new List<Road>();
        for(int i=1;i<=3000;i++) {
            var next=new Spot {Y=i*100};
            chain.Add(Edge(map,node,next,i,1));
            node=next;
        }
        int count=0;
        foreach(var point in map.Junctions) foreach(var edge in point.Roads) edge.CacheId=++count;
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"route-tiles.bin");
        chain[1523].To.Gate=EntranceGate.Closure;
        using(var output=new BinaryWriter(File.Create(path))) RouteBounds.Write(output,map.Junctions,count);
        var original=File.ReadAllBytes(path);
        Check(original.Length<count*12 && BitConverter.ToInt32(original,checked((int)BitConverter.ToInt64(original,12)))==-1,
            "large routing pages compress independently");
        foreach(int workers in new[]{2,4}) {
            using var buffer=new MemoryStream();
            using var output=new BinaryWriter(buffer);
            RouteBounds.Write(output,map.Junctions,count,workers);
            Check(buffer.ToArray().SequenceEqual(original) && !Realism.Building,
                "parallel transitions preserve page breaks and closure policy");
        }
        bool shortIndex=false;
        try {
            using var output=new BinaryWriter(Stream.Null);
            RouteBounds.Write(output,map.Junctions,count+1,4);
        } catch(InvalidDataException) { shortIndex=true; }
        Check(shortIndex && !Realism.Building,"avoid writing a truncated routing directory");
        RouteBounds index;
        using(var input=new BinaryReader(File.OpenRead(path))) index=new RouteBounds(path,input,CancellationToken.None,1);
        var goals=new Dictionary<int,double>{{chain.Last().CacheId,50}};
        try {
            MapMemory.Enabled=false;
            var all=index.Calculate(goals,false,false,false,CancellationToken.None);
            Check(all.Visits==3000 && index.Resident>1,"unrestricted reverse search crosses the normal page budget");
        } finally { MapMemory.Enabled=true; }
        Check(index.Resident==1,"restoring protection trims an existing reverse index");
        foreach(bool fastest in new[]{false,true}) {
            var partial=index.Calculate(goals,fastest,false,false,CancellationToken.None,chain[2500].CacheId);
            Check(index.Resident==1 && partial.Visits==500,"reverse search stops at the start road");
            var full=index.Calculate(goals,fastest,false,false,CancellationToken.None);
            Check(index.Resident==1 && full.Visits==3000,"reverse search crosses evicted tiles");
            var multi=new Dictionary<int,double>(goals) {[chain[500].CacheId]=1e9};
            var improved=index.Calculate(multi,fastest,false,false,CancellationToken.None);
            Check(improved.Visits==full.Visits && improved.Remaining(chain[0])==full.Remaining(chain[0]),
                "discard a superseded reverse priority before settling its road");
            foreach(var edge in chain) {
                Check(partial.Remaining(edge)<=full.Remaining(edge),"unsettled bounds never overestimate detours");
                if(edge.WayId>2500) Check(partial.Remaining(edge)==full.Remaining(edge),"settled bounds match full search");
            }
            Check(double.IsPositiveInfinity(full.Remaining(chain[0].Back)),"unreachable direction");
        }
        RouteBounds shared;
        using(var input=new BinaryReader(File.OpenRead(path))) shared=new RouteBounds(path,input,CancellationToken.None);
        var first=shared.Calculate(goals,false,false,false,CancellationToken.None);
        using(var exclusive=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
            var warm=shared.Calculate(goals,true,false,false,CancellationToken.None);
            Check(warm.Visits==first.Visits && warm.Remaining(chain[0])<first.Remaining(chain[0]),"warm search needs no disk access and recalculates costs");
            using var reader=new BinaryReader(exclusive,System.Text.Encoding.UTF8,true);
            var damaged=new RouteBounds(path,reader,CancellationToken.None);
            exclusive.Position=12;
            long page=reader.ReadInt64();
            exclusive.Position=page;
            exclusive.Write(BitConverter.GetBytes(float.NaN));
            exclusive.Close();
            bool rejected=false;
            try { damaged.Calculate(goals,false,false,false,CancellationToken.None); }
            catch(InvalidDataException) { rejected=true; }
            Check(rejected,"invalid reverse costs rejected before entering queue");
        }
        Console.WriteLine("PASS reverse routing tiles, eviction, lower bounds and early stopping (500 of 3000).");
    }
    static void CheckJunctionPages() {
        const int count=36*1024+7;
        var map=new World {Location=new MapLocation(0,0,111195)};
        var points=Enumerable.Range(0,count).Select(i=>new Spot {
            X=i*12.375,Y=Math.Sin(i*0.1),NetworkId=i+10000000000L
        }).ToArray();
        // Spatial order deliberately differs from the ordinal index.
        map.JunctionData.AddRange(points.Reverse());
        map.Start=points[3];
        map.Places.Add(points[2700]);
        map.Places.Add(new Spot {Name="Not a road",X=points[3].X});
        points[5].LoweredKerb=true;
        points[6].Gate=EntranceGate.Timed;
        points[7].Name="Station";
        points[7].Tags=new(){{"railway","station"}};
        points[8].HasLevel=true;
        points[9].NoRailCrossing=true;
        points[10].Voice=PlaceVoice.School;
        points[11].Choke=true;
        points[12].NarrowsAhead=true;
        points[13].GateSideOnly=true;
        points[14].Entrance=true;
        points[15].IndexKinds=1;
        points[16].NetworkId=-123;
        for(int i=1;i<count;i++) MapImport.Connect(points[i-1],points[i],"Street","asphalt",0,way:100+i);
        string path=Path.Combine(AppContext.BaseDirectory,"junctions"+WorldCache.Suffix);
        WorldCache.Save(path,map);
        var ready=WorldCache.Load(path);
        var table=(JunctionTable)ready.Junctions;
        Spot At(int i) => table[count-i-1];
        Check(table.Count==count && table.Resident==0 && table.Pinned==13 &&
            ready.Start==At(3) && ready.Places[0]==At(2700) && ready.Places[1].Pages==null &&
            At(5).LoweredKerb && At(6).Gate==EntranceGate.Timed && At(7).Name=="Station" &&
            At(7).Tags["railway"]=="station" && At(8).HasLevel && At(9).NoRailCrossing &&
            At(10).Voice==PlaceVoice.School && At(11).Choke && At(12).NarrowsAhead &&
            At(13).GateSideOnly && At(14).Entrance && At(15).IndexKinds==1 && table.Resident==0,
            "only special and referenced junctions loaded with the header");
        using(ready.Start.Pages.Search()) {
            using(ready.Start.Pages.Search()) {
                for(int i=1;i<count && table.Resident<36;i++) _=At(i);
            }
            Check(table.Resident==36,"nested search keeps the active junction set: "+table.Resident);
        }
        Check(table.Resident<=32,"ending the last search shrinks the junction cache");
        try {
            MapMemory.Enabled=false;
            // Scan the actual pages. Indexed lookups can bypass them via live Spot references.
            Check(table.Scan(false,null).Count()==count && table.Resident>32,
                "junction cache can grow beyond the normal driving limit");
        } finally { MapMemory.Enabled=true; }
        Check(table.Resident==32,"restoring protection trims live junctions");
        using(var unlocked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))
            Check(unlocked.Length>0,"junction reader released after the final scope");
        var held=At(37);
        var edge=held.Roads.First(r=>r.WayId==138);
        Check(edge.To==At(38) && edge.Back.To==held,"cross-page endpoint identity");
        for(int i=0;i<count;i++) {
            var node=At(i);
            Check(node.NetworkId==points[i].NetworkId && node.Page==points[i].Page &&
                node.X==points[i].X && node.Y==points[i].Y && node.Ordinal==count-i-1,
                "every junction has the exact original ordinal, page and coordinates");
            if(i%520==0) Check(node.Roads.Count==(i==0 ? 1 : 2),"road page has the requested node");
        }
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Check(table.Resident<=32 && held==At(37) && edge.To==At(38) && held.Roads.Contains(edge) &&
            table.Scan(true,null).Count(p=>p.NetworkId<0)==1,"node identity survives both LRU evictions and GC");
        var seen=new Spot[64];
        System.Threading.Tasks.Parallel.For(0,seen.Length,i=>{
            seen[i]=At(12551);
            var p=At(1000+(i*1747)%32500);
            Check(p.Roads.All(r=>r.Back.To==p),"parallel endpoint resolution");
        });
        Check(seen.All(p=>p==seen[0]) && table.Resident<=32,"concurrent requests share a single instance");
        long position;
        using(var reader=new BinaryReader(File.OpenRead(path))) {
            var s=reader.BaseStream;
            s.Position=4;
            s.Position=reader.ReadInt64();
            int pages=reader.ReadInt32()-1;
            s.Position+=8L*pages;
            position=reader.ReadInt64();
        }
        void Flip() {
            using var file=File.Open(path,FileMode.Open,FileAccess.ReadWrite);
            file.Position=position;
            int value=file.ReadByte();
            file.Position=position;
            file.WriteByte((byte)(value^1));
        }
        Flip();
        try {
            var damaged=WorldCache.Load(path);
            Check(damaged.Junctions[0].NetworkId==points[^1].NetworkId,"healthy junction blocks remain available");
            bool rejected=false;
            try { _=damaged.Junctions[^1]; } catch(InvalidDataException error) { rejected=error.Data.Contains(typeof(WorldCache)); }
            Check(rejected && File.Exists(path+".invalid"),"lazy junction checksum invalidates only its snapshot");
        } finally { Flip(); File.Delete(path+".invalid"); }
        Check(WorldCache.Load(path).Junctions[^1].NetworkId==points[0].NetworkId,"intact junction page restored");
        Console.WriteLine("PASS 36,871 lazy junctions, special fields, concurrent access, eviction, GC, corruption and recovery.");
    }
    static void CheckLayerPacking() {
        var ids=new long[]{1,2,-30000000001,0,long.MinValue,long.MaxValue,128,-1};
        using(var raw=new MemoryStream()) {
            using(var output=new BinaryWriter(raw,System.Text.Encoding.UTF8,true))
                WorldCache.WriteWays(output,new List<MapImport.Way>{
                    new() {Id=92,Nodes=ids,Name="Линия",Tags=new(){{"bridge","yes"}}},
                    new() {Id=-93,Nodes=new long[]{7,7,-90},Name="A"}});
            raw.Position=0;
            using var r=new BinaryReader(raw);
            var ways=WorldCache.ReadWays(r,r.ReadInt32(),true);
            Check(ways.Length==2 && ways[0].Nodes.SequenceEqual(ids) && ways[0].Tags["bridge"]=="yes" &&
                ways[0].Name=="Линия" && ways[1].Nodes.SequenceEqual(new long[]{7,7,-90}) && raw.Position==raw.Length,
                "regional node differences reset per way and preserve all signed IDs");
        }
        var cells=new Dictionary<long,List<int>>();
        for(int i=0;i<800;i++) cells[World.GridKey(i,-i)]=Enumerable.Range(i,128).ToList();
        string path=Path.Combine(AppContext.BaseDirectory,"cells-"+Guid.NewGuid().ToString("N")+".bin");
        try {
            void Save() => SpatialCellStore<int>.Save(path,cells,(output,value)=>output.Write(value));
            SpatialCellStore<int> Open() => new(path,r=>r.ReadInt32());
            Save();
            Check(new FileInfo(path).Length<800*128*4,"compressed spatial directory and entries");
            var store=Open();
            System.Threading.Tasks.Parallel.For(0,4,i=>{
                for(int j=i;j<800;j+=4) {
                    var key=World.GridKey(j,-j);
                    Check(store.TryGet(key,out var items) && items.SequenceEqual(cells[key]),"concurrent cell reads");
                }
            });
            var first=World.GridKey(0,0);
            Check(store.TryGet(first,out var cached),"prime spatial cache");
            try {
                MapMemory.Enabled=false;
                for(int j=1;j<=80;j++) Check(store.TryGet(World.GridKey(j,-j),out _),"read spatial cells");
                Check(store.TryGet(first,out var hit) && hit==cached,"unrestricted spatial cache");
            } finally { MapMemory.Enabled=true; }
            Check(store.TryGet(first,out var reloaded) && reloaded!=cached && reloaded.SequenceEqual(cached),
                "restoring protection trims spatial cells and preserves their contents");
            Check(Open().TryGet(first,out var saved) && saved.SequenceEqual(cells[first]),"prime shared decoded block");
            using(var file=File.Open(path,FileMode.Open,FileAccess.ReadWrite)) {
                file.Position=80;
                int value=file.ReadByte();
                file.Position=80;
                file.WriteByte((byte)(value^1));
            }
            Check(!Open().TryGet(first,out _,optional:true) && CacheReadGuard.Invalid(path),
                "decoded block reuse must not hide damaged data");
            cells[first][4]=-500;
            Save();
            Check(!CacheReadGuard.Invalid(path) && Open().TryGet(first,out var fresh) && fresh[4]==-500,
                "replaced spatial data at same path");
            File.Delete(path);
            using(var output=new BinaryWriter(File.Create(path))) {
                output.Write(0x41444331); output.Write(20L);
                output.Write(1); output.Write(185);
                output.Write(first); output.Write(12L);
            }
            Check(Open().TryGet(first,out var old) && old.Single()==185,"uncompressed spatial cache");
            Console.WriteLine("PASS regional way IDs, legacy spatial tables, compressed cells, concurrent access, integrity and replacement.");
        } finally { File.Delete(path); CacheReadGuard.Replaced(path); }
    }
    static void CheckPackedCache() {
        string path=Path.Combine(AppContext.BaseDirectory,"packed-test-"+Guid.NewGuid().ToString("N")+".bin");
        var random=new Random(846);
        try {
            foreach(int length in new[]{0,7,24,16384+24,16384+25,32768+24,1050000,2097176}) {
                bool region=length>1000000;
                var bytes=new byte[length];
                for(int i=0;i<length;i++) bytes[i]=(byte)(i%101);
                using(var output=region?PackedCache.CreateRegion(path):PackedCache.Create(path)) {
                    output.Write(bytes,0,bytes.Length);
                    output.Flush();
                    Check(output.Length==length && output.Position==length,"logical writer size");
                    if(length>=24) {
                        output.Seek(4,SeekOrigin.Begin);
                        random.NextBytes(bytes.AsSpan(4,20));
                        output.Write(bytes,4,20);
                        output.Seek(0,SeekOrigin.End);
                    }
                }
                Check(length<=16408?new FileInfo(path).Length==length:new FileInfo(path).Length<length,"raw or packed size");
                using(var input=region?PackedCache.OpenRegion(path):PackedCache.Open(path)) {
                    var copy=new byte[length];
                    input.ReadExactly(copy);
                    Check(input.Length==length && input.ReadByte()==-1 && bytes.SequenceEqual(copy),"cache round trip");
                    for(int i=0;i<90;i++) {
                        int start=random.Next(length+1),count=Math.Min(random.Next(40000),length-start);
                        input.Seek(start-length,SeekOrigin.End);
                        input.ReadExactly(copy.AsSpan(0,count));
                        Check(bytes.AsSpan(start,count).SequenceEqual(copy.AsSpan(0,count)) &&
                            input.Position==start+count,"random reads and block boundaries");
                    }
                }
                File.Delete(path);
            }
            var large=new byte[1100000];
            random.NextBytes(large);
            File.WriteAllBytes(path,large);
            using(var old=PackedCache.Open(path)) {
                var copy=new byte[large.Length];
                old.ReadExactly(copy);
                Check(copy.SequenceEqual(large),"legacy uncompressed cache");
            }
            File.Delete(path);
            using(var output=PackedCache.Create(path)) output.Write(large);
            byte[] original=File.ReadAllBytes(path);
            foreach(int offset in new[]{23,80,original.Length-1,-1}) {
                var bytes=(byte[])original.Clone();
                if(offset<0) Array.Resize(ref bytes,bytes.Length-7); else bytes[offset]^=128;
                File.WriteAllBytes(path,bytes);
                bool rejected=false;
                try { using var damaged=PackedCache.Open(path); damaged.CopyTo(Stream.Null); }
                catch(Exception error) when(error is InvalidDataException or EndOfStreamException) { rejected=true; }
                Check(rejected,"reject damaged packed cache");
                if(offset==80) Check(CacheReadGuard.Invalid(path),"damaged payload flagged for rebuild");
                CacheReadGuard.Replaced(path);
            }
            using(var output=File.Create(path))
            using(var legacy=new System.IO.Compression.GZipStream(output,System.IO.Compression.CompressionLevel.Fastest))
                legacy.Write(large);
            using(var legacy=PackedCache.OpenRegion(path)) {
                var copy=new byte[large.Length];
                legacy.ReadExactly(copy);
                Check(copy.SequenceEqual(large) && legacy.ReadByte()==-1,"legacy gzip region");
            }
            File.Delete(path);
            void Tags() {
                using var store=new RoadTagStore(path);
                Check(store.IsBuilding,"building or repairing road tags");
                for(int i=1;i<=2000;i++)
                    store.Add(-i,new Dictionary<string,string>{{"ref","A "+i},{"name","Мост "+i}});
                store.Complete();
            }
            Tags();
            using(var store=new RoadTagStore(path)) {
                Check(!store.IsBuilding && store.Read(-1)["ref"]=="A 1" && store.Read(-2000)["name"]=="Мост 2000"
                    && store.Read(5)==null,"packed tag offsets, sorted lookup and missing keys");
                using(var file=File.Open(path,FileMode.Open,FileAccess.ReadWrite)) {
                    file.Position=80;
                    int previous=file.ReadByte();
                    file.Position=80;
                    file.WriteByte((byte)(previous^1));
                }
                bool rejected=false;
                try { store.Read(-1); } catch(InvalidDataException) { rejected=true; }
                Check(rejected && CacheReadGuard.Invalid(path),"late corruption of road tags");
            }
            Tags();
            using(var repaired=new RoadTagStore(path))
                Check(!repaired.IsBuilding && !CacheReadGuard.Invalid(path) && repaired.Read(-1)["ref"]=="A 1","repaired tags reused");
            using(var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)) {
                bool busy=false;
                try { using var other=new RoadTagStore(path); } catch(CacheBusyException) { busy=true; }
                Check(busy && !CacheReadGuard.Invalid(path),"a locked tag cache must not be overwritten");
            }
            var points=new[]{(0d,0d),(-0d,0d),(90d,-180d),(-90d,180d),(12.34567890123,-0.00000000001),
                (12345678900L*1e-9,-179999999900L*1e-9)};
            using var memory=new MemoryStream();
            var encoder=new MapImport.CoordinateDelta();
            using(var writer=new BinaryWriter(memory,System.Text.Encoding.UTF8,true))
                foreach(var (a,b) in points) encoder.Write(writer,a,b);
            var decoder=new MapImport.CoordinateDelta();
            memory.Position=0;
            using var reader=new BinaryReader(memory);
            foreach(var (a,b) in points) {
                var (lat,lon)=decoder.Read(reader);
                Check(BitConverter.DoubleToInt64Bits(lat)==BitConverter.DoubleToInt64Bits(a) &&
                    BitConverter.DoubleToInt64Bits(lon)==BitConverter.DoubleToInt64Bits(b),"lossless coordinate encoding");
            }
            Check(memory.Position==memory.Length,"coordinate payload length");
            Console.WriteLine("PASS seekable cache blocks, corruption, compatibility and lossless regional coordinates.");
        } finally { File.Delete(path); CacheReadGuard.Replaced(path); }
    }
    static void CheckPaging() {
        var map=new World {Start=new Spot(),Location=new MapLocation(0,0,111195)};
        var last=map.Start;
        for(int i=1;i<=85;i++) {
            var next=new Spot {Y=i*2100};
            Edge(map,last,next,i,1);
            last=next;
        }
        var first=map.Start.Roads[0];
        var second=first.To.Roads.First(r=>r.Allowed);
        first.Connections=new Dictionary<Road,LaneConnections>{{second,LaneConnections.Parse("1:1")}};
        map.Index();
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"pages.bin");
        WorldCache.Save(path,map);
        var ready=WorldCache.Load(path);
        var pages=ready.Start.Pages;
        Check(pages!=null && pages.Resident==0,"no road blocks loaded at startup");
        var held=ready.Start.Roads.Single();
        foreach(var node in ready.Junctions)
            foreach(var edge in node.Roads) Check(edge.To.Roads.Contains(edge.Back),"reciprocal roads across page boundaries");
        Check(pages.Resident<=48,"bounded road cache");
        try {
            MapMemory.Enabled=false;
            foreach(var node in ready.Junctions) _=node.Roads.Count;
            Check(pages.Resident>48,"unrestricted road cache");
        } finally { MapMemory.Enabled=true; }
        Check(pages.Resident<=48,"restoring protection trims live road pages");
        GC.Collect();
        Check(held==ready.Start.Roads.Single() && held.Back.Back==held &&
            held.Connections.ContainsKey(held.To.Roads.First(r=>r.Allowed)),"preserve live edges after eviction");
        var route=RoutePlan.Build(ready,held,0,ready.Junctions.Last());
        Check(route!=null && route.Roads.Length==85 && Math.Abs(route.Meters-178500)<1,"route across 85 tiles");
        var variants=RoutePlan.Alternatives(ready,held,0,ready.Junctions.Last(),null,0,172);
        Check(variants.Length==2 && variants.All(r=>Math.Abs(r.Meters-178500)<1 && r.Roads.SequenceEqual(route.Roads)),"long indexed paths match full graph");
        Check(pages.Resident<=48 && !pages.HoldingBounds,"route calculation releases temporary pages");
        using(var outer=pages.Search()) {
            var index=pages.Bounds(CancellationToken.None);
            using(var inner=pages.Search())
                Check(pages.Bounds(CancellationToken.None)==index,"nested search shares bounds");
            Check(pages.HoldingBounds,"outer search retains index");
        }
        Check(!pages.HoldingBounds,"outer search releases index");
        using(var stop=new CancellationTokenSource()) {
            int stage=0;
            bool stopped=false;
            try {
                RoutePlan.Alternatives(ready,held,0,ready.Junctions.Last(),null,0,172,false,cancel:stop.Token,
                    progress:_=>{ if(++stage==3) stop.Cancel(); });
            } catch(OperationCanceledException) { stopped=true; }
            Check(stopped && !pages.HoldingBounds && pages.Resident<=48,"cancel second alternative releases shared index");
        }
        var car=new Drive(ready);
        car.SetRoute(route);
        Check(car.EnableAutopilot()==null,"autopilot starts on paged route");
        for(int i=0;i<200000 && car.AutopilotActive;i++) car.Tick(0.1,false,false,false);
        Check(car.Arrived && !car.OffRoute,"autopilot reaches final tile");
        long tileEnd;
        using(var reader=new BinaryReader(File.OpenRead(path))) {
            reader.BaseStream.Position=4;
            reader.BaseStream.Position=reader.ReadInt64()+12;
            tileEnd=reader.ReadInt64();
        }
        void Flip(long position) {
            using var file=File.Open(path,FileMode.Open,FileAccess.ReadWrite);
            file.Position=position;
            byte value=(byte)(file.ReadByte()^1);
            file.Position=position;
            file.WriteByte(value);
        }
        Flip(tileEnd-1);
        var lazy=WorldCache.Load(path);
        bool badPage=false;
        try { _=lazy.Start.Roads.Count; } catch(InvalidDataException) { badPage=true; }
        Check(badPage,"damaged references detected only on first access");
        Flip(tileEnd-1);
        using(var s=File.Open(path,FileMode.Open,FileAccess.ReadWrite)) {
            s.Position=80; int original=s.ReadByte(); s.Position=80; s.WriteByte((byte)(original^1));
        }
        bool rejected=false;
        try { WorldCache.Load(path); } catch(InvalidDataException) { rejected=true; }
        Check(rejected,"damaged road block rejected before departure");
        Console.WriteLine("PASS paged map, cross-block routing, eviction, lane links and corruption detection.");
    }
    static void CheckRecovery() {
        var folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"recovery");
        Directory.CreateDirectory(folder);
        var profiles=new DriverProfiles();
        var driver=profiles.Add("First","М","RU");
        var account=new TaxiAccount();
        driver.TaxiApps["RU"]=account;
        OrderPool.Store(account,"expired",new OrderPool {Slot=1},()=>{});
        profiles.Save(folder);
        Check(account.OfferPools.Count==0,"expired offers removed");
        driver.Name=new string('x',2100000);
        profiles.Save(folder);
        Check(DriverProfiles.Load(folder).Active.Name.Length==2100000,"large save");
        driver.Name="Third"; profiles.Save(folder);
        driver.Name="Fourth"; profiles.Save(folder);
        driver.Name="Last"; profiles.Save(folder);
        string path=Path.Combine(folder,ProfileStore.Name);
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+path)) {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="SELECT count(*) FROM revisions";
            Check((long)cmd.ExecuteScalar()==4,"current revision and three backups");
            cmd.CommandText="UPDATE revisions SET manifest=x'FF' WHERE id IN (SELECT id FROM revisions ORDER BY id DESC LIMIT 2)";
            cmd.ExecuteNonQuery();
        }
        var recovered=DriverProfiles.Load(folder);
        Check(recovered.Recovered && recovered.Active.Name=="Third","falls back to second backup");
        recovered.Save(folder);
        var task=recovered.AutoSave(folder);
        recovered.Active.Name="Latest"; recovered.Save(folder); task.Wait();
        Check(DriverProfiles.Load(folder).Active.Name=="Latest","older autosave cannot overwrite new snapshot");
        CheckProfileStore(folder,recovered);
        System.Threading.Tasks.Task delayed;
        lock(ProfileStore.Gate) {
            delayed=DriverProfiles.Load(folder).AutoSave(folder);
            GameData.Clear(folder,DataCategory.Profiles);
        }
        delayed.GetAwaiter().GetResult();
        Check(!Directory.GetFiles(folder,"Drivers*").Any(),"profile cleanup includes backups");
        var cache=Directory.CreateDirectory(Path.Combine(folder,"MapCache")).FullName;
        var old=Path.Combine(cache,"addresses-v8-abc.bin");
        var current=Path.Combine(cache,"addresses-v8-def.bin");
        foreach(var name in new[]{old,current}) { File.WriteAllText(name,"test"); File.SetLastWriteTimeUtc(name,DateTime.UtcNow.AddDays(-40)); }
        string oldTypes=current+".places-v1.bin.types-v8.bin";
        string newTypes=current+".places-v1.bin"+PlaceSearchIndex.Suffix;
        File.WriteAllText(oldTypes,"previous");
        GameData.RetireIndexes(current);
        Check(File.Exists(oldTypes),"retain old places until replacement exists");
        File.WriteAllText(newTypes,"new");
        File.WriteAllText(current+".text-v1.bin","previous");
        File.WriteAllText(current+TextSearchIndex.Suffix,"new");
        File.WriteAllText(current+".places-v1.bin"+TextSearchIndex.NameSuffix,"names");
        GameData.RetireIndexes(current);
        Check(!File.Exists(current+".text-v1.bin") && File.Exists(current+TextSearchIndex.Suffix) &&
            File.Exists(current+".places-v1.bin"+TextSearchIndex.NameSuffix),"keep place names on address index upgrade");
        Check(!File.Exists(oldTypes) && File.Exists(newTypes),"only prior places index retired");
        Check(File.Exists(current) && !File.Exists(old),"only unused expired indexes removed");
        var keep=new[]{"addresses-v10-abc.bin","region-v6-abc-0.bin.gz","unknown.txt","region-v7-abc-0.bin.gz","test.osm"};
        foreach(var name in keep.Concat(new[]{"region-v4-abc-0.bin.gz"})) File.WriteAllText(Path.Combine(cache,name),"test");
        GameData.RemoveLegacyIndexes(folder);
        Check(!File.Exists(current) && !File.Exists(Path.Combine(cache,"region-v4-abc-0.bin.gz")) &&
            keep.All(name=>File.Exists(Path.Combine(cache,name))),"legacy cleanup only deletes known obsolete data");
        Console.WriteLine("PASS large saves, ordered background writes, recovery, backup rotation and stale cache cleanup.");
    }
    static void CheckOrderPools() {
        var account=new TaxiAccount();
        var now=new DateTimeOffset(2026,1,1,12,4,59,TimeSpan.Zero);
        var pool=new OrderPool {Slot=OrderPool.Period(now),Taxi=new[]{new TaxiOrder()}};
        OrderPool.Store(account,"taxi-0",pool,()=>{});
        Check(OrderPool.Find(account,"taxi-0",now)==pool && OrderPool.Find(account,"taxi-0",now.AddSeconds(1))==null,"orders change at five-minute boundary");
        Check(OrderPool.Next(now).Contains("12:05"),"next pool timestamp");
        Check(OrderPool.Next(now,true,true).Contains("12:05:00 после полудня") &&
            OrderPool.Next(DateTimeOffset.MaxValue,true).Contains("12:00 до полудня") &&
            GameLanguage.ClockTime(now,false,hourOnly:true)=="12","order clock and alarm in Russian");
        var restored=JsonSerializer.Deserialize<TaxiAccount>(JsonSerializer.Serialize(account,DriverProfiles.SaveFormat),DriverProfiles.SaveFormat);
        Check(OrderPool.Find(restored,"taxi-0",now).Taxi.Length==1,"pool persists across restart");
        var driver=new DriverProfile {Country="UA"};
        var first=GroceryBrand.Find("UA/Q4491805");
        var second=GroceryBrand.Find("UA/Q12165977");
        Check(first==second && GroceryBrand.For("UA").Count(brand=>brand.Brand=="Фора")==1,"merged duplicate brands");
        driver.BrandApps["UA/Q12165977"]=new TaxiAccount {Registered=true,Reputation=500};
        GroceryBrand.Migrate(driver);
        Check(first.Account(driver).Registered && first.Account(driver).Reputation==500,"merged brand retains reputation");
        Check(GroceryBrand.Discount(0)==0 && GroceryBrand.Discount(99)==0 && GroceryBrand.Discount(100)==5 && GroceryBrand.Discount(250)==10 && GroceryBrand.Discount(500)==15 && GroceryBrand.Discount(900)==20 && GroceryBrand.Discount(1500)==25,"six brand tiers");
        Check(GroceryBrand.DiscountFor(driver,"UA",new Spot {Tags=new Dictionary<string,string>{{"brand:wikidata","Q12165977"}}})==15,"discount applies to merged brand ID");
        Console.WriteLine("PASS five-minute order pools, merged brand migration and six discount levels.");
    }
    static void CheckStartingActivities(string game) {
        var bank=GameCurrencies.Load(game);
        var normal=new DriverProfile {Country="RU"};
        bank.GrantStartingMoney(normal);
        var expected=new[]{
            new[]{SkillKind.Passenger},new[]{SkillKind.Courier},new[]{SkillKind.Professional,SkillKind.Modesty},
            new[]{SkillKind.Stamina,SkillKind.Modesty,SkillKind.Capacity},new[]{SkillKind.Fuel,SkillKind.CarCare},
            new[]{SkillKind.Trade,SkillKind.Economy},new SkillKind[0]
        };
        var profiles=new DriverProfiles();
        Check(StartingActivity.All.Length==expected.Length,"seven activities");
        for(int i=0;i<expected.Length;i++) {
            var driver=profiles.Add("Имя","Мужской","RU","Фамилия");
            StartingActivity.All[i].Grant(driver,bank);
            foreach(SkillKind skill in Enum.GetValues(typeof(SkillKind)))
                Check(Skills.Level(driver,skill)==(expected[i].Contains(skill) ? 2 : 0),"correct initial skill");
            Check(driver.InventoryCapacity==(i==3 ? 14 : 10),"initial capacity");
            Check(driver.TaxiApps.Count==(i==0 ? 1 : 0) && driver.FoodApps.Count==(i==1 ? 1 : 0),"only relevant app installed");
            if(i==0) Check(driver.TaxiApps["RU"].Registered && TaxiRank.Current(driver.TaxiApps["RU"].Reputation).Tariff==TaxiTariff.Comfort,"taxi rank three");
            if(i==1) Check(driver.FoodApps["RU"].Registered && FoodRank.Current(driver.FoodApps["RU"].Reputation)==FoodRank.For(FoodCategory.Cafe),"food rank three");
            Check(driver.LibraryNumber==null && driver.EducationNumber==null,"no education registration");
            var balance=bank.Balance(normal,"RUB");
            Check(bank.Balance(driver,"RUB")== (i==6 ? balance+balance/2 : balance) && !bank.GrantStartingMoney(driver),"starting money once");
        }
        string root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"activity-test")).FullName;
        profiles.Save(root);
        var loaded=DriverProfiles.Load(root);
        Check(loaded.Drivers.Count==7 && loaded.Drivers[3].InventoryCapacity==14 && loaded.Drivers[0].TaxiApps["RU"].Registered,"advantages survive reload");
        Check(!JsonSerializer.Serialize(loaded,DriverProfiles.SaveFormat).Contains("StartingActivity"),"activity choice itself is not persisted");
        Console.WriteLine("PASS seven initial activities, exact skill levels, app ranks, starting money, inventory and persistence.");
    }
    static void CheckMapMigration() {
        string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"map-migration");
        var legacy=Directory.CreateDirectory(Path.Combine(root,"Карты"));
        var current=Directory.CreateDirectory(Path.Combine(root,"Maps"));
        string external=Path.Combine(root,"Внешний регион.osm");
        File.WriteAllText(external,"external");
        File.WriteAllText(Path.Combine(legacy.FullName,"region.pbf"),"legacy region");
        File.WriteAllText(Path.Combine(legacy.FullName,"район.osm.pbf"),"legacy unicode");
        File.WriteAllText(Path.Combine(current.FullName,"region.pbf"),"current region");
        File.WriteAllLines(Path.Combine(legacy.FullName,"Внешние карты.txt"),new[] { external });
        var maps=new MapManager(root);
        Check(!Directory.Exists(legacy.FullName),"old folder removed");
        Check(maps.Files.Length==4 && maps.Files.Contains(external),"all installed and registered maps remain available");
        Check(Directory.GetFiles(current.FullName).All(file=>Path.GetFileName(file).All(c=>c<128)),
            "managed map and registry filenames are ASCII");
        Check(maps.Files.Select(File.ReadAllText).Contains("legacy region"),"migration preserves a map on name collision");
        Check(new MapManager(root).Files.SequenceEqual(maps.Files),"map migration can run repeatedly");
        Console.WriteLine("PASS migration to Maps, collisions, ASCII names and external registry.");
    }

    static void CheckInstalledMapManagement() {
        string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"map-management");
        string folder=Directory.CreateDirectory(Path.Combine(root,"Maps")).FullName;
        string managed=Path.Combine(folder,"region.pbf");
        string external=Path.Combine(root,"region.pbf");
        File.WriteAllText(managed,"downloaded map");
        File.WriteAllText(external,"external map");
        var maps=new MapManager(root);
        Check(maps.Register(new[] {external})==1 && maps.Files.Length==2,"registered maps default to enabled");
        maps.SetEnabled(managed,false);
        maps.SetEnabled(external,false);
        maps=new MapManager(root);
        Check(maps.InstalledCount==2 && maps.Files.Length==0 && maps.Labels().Count==0 && maps.DrivingSides().Count==0,
            "disabled maps are absent from the active map set after restart");
        Check(File.Exists(managed) && File.Exists(external),"disable preserves files");
        maps.SetEnabled(managed,true);
        Check(new MapManager(root).Files.SequenceEqual(new[] {managed}),"enabling one map preserves the other map's state");
        maps.Remove(external);
        Check(File.Exists(external) && new MapManager(root).InstalledCount==1,"external removal only removes registration");
        Check(maps.Register(new[] {external})==1 && maps.Files.Contains(external),"removed external map can be registered again");
        maps.SetEnabled(managed,false);
        maps.Remove(managed);
        Check(!File.Exists(managed) && new MapManager(root).InstalledCount==1,"managed deletion removes the file");
        File.WriteAllText(managed,"downloaded again");
        Check(new MapManager(root).Files.Length==2,"a deleted map does not keep a stale disabled entry");
        Console.WriteLine("PASS installed maps can be disabled, re-enabled and removed without deleting external data.");
    }

    static void CheckTransitMapAndAudio() {
        var sample=new[]{new TransitLine {Network="A; B; a",Operator="Carrier"},new TransitLine {Network="B"},
            new TransitLine {Operator="Carrier"},new TransitLine()};
        var trolley=TransitSpec.All.Single(s=>s.Mode=="trolleybus");
        Check(trolley.PowerSound(true)==Cue.TrolleyOn && trolley.PowerSound(false)==Cue.TrolleyOff,"trolley power cues");
        var nets=GameWindow.TransitGroups(sample,0).ToArray();
        Check(nets.Length==2&&nets.Single(g=>g.Key=="B").Count()==2&&nets.Sum(g=>g.Count())==3,"network groups and aliases");
        Check(GameWindow.TransitGroups(sample,1).Single().Count()==2&&GameWindow.TransitGroups(sample,2).Single().Single()==sample[3],"separate operators and unassigned lines");
        Check(TransitSpec.All.Select(s=>s.PowerSound(true)).Distinct().Count()==7&&TransitSpec.All.All(s=>s.PowerSound(true)!=Cue.EngineStart),"distinct startup");
        Check(TransitSpec.All.Where(s=>s.Rail).All(s=>s.PowerSound(false)==(s.Mode=="subway"?Cue.MetroOff:s.Mode=="tram"?Cue.TramOff:Cue.PowerOff)),"electric shutdown");
        var map=new World {Location=new MapLocation(0,0,111195)};
        Edge(map,new Spot(),new Spot{X=200},51,1,null,null);
        map.Start=map.Junctions[0];
        map.AddRoadTags(42,new Dictionary<string,string>{{"railway","subway"},{"layer","-2"},{"tunnel","yes"}});
        var rect=new[]{new GeoPoint{X=40,Y=-10},new GeoPoint{X=180,Y=-10},new GeoPoint{X=180,Y=10},new GeoPoint{X=40,Y=10},new GeoPoint{X=40,Y=-10}};
        map.Administration.Add(new AdministrativeArea("Район",8,new[]{rect},new GeoPoint[0][]));
        var path=new TransitPath();
        path.Add(new TransitStop());path.Add(new TransitStop {Lon=.001},0,1,"Перегон",42);
        var obs=new Drive(map,false);
        obs.ObserveTransit(map,path,0,path.Position(0));
        var notice=new JourneyAnnouncements(map,obs);
        obs.ObserveTransit(map,path,60,path.Position(60));
        Check(!notice.Observe(obs,.3)&&notice.Observe(obs,.5)&&notice.TakeBoundary().Contains("Район"),"boundary while in transit");
        Check(Math.Abs(obs.X-60)<.01&&Math.Abs(obs.Heading-Math.PI/2)<.01&&RoadLinks.Level(obs.Lane)==-2&&
            obs.Lane.WayId==42&&map.Start.X==0,"map position, heading, level and unchanged graph");
        Console.WriteLine("PASS transport menus, power sounds, map position, underground level and boundary announcements.");
    }
    static void CheckTransitOperations() {
        var date=new DateTimeOffset(2026,12,21,8,0,0,TimeSpan.Zero);
        var line=new TransitLine {Id=712,LeftTraffic=true,Calls=new[] {
            new TransitCall {Stop=new TransitStop {Lat=51,Lon=20}},
            new TransitCall {Stop=new TransitStop {Lat=51.001,Lon=20},Platform=new TransitStop {Lat=51.001,Lon=20.0001}},
            new TransitCall {Stop=new TransitStop {Lat=51.002,Lon=20}}
        }};
        var path=new TransitPath();
        foreach(var c in line.Calls)path.Add(c.Stop);
        Check(path.Project(line)&&path.Side[0]==-1&&path.Side[1]==1,"left traffic and right platform");
        var profiles=new DriverProfiles();
        var d=profiles.Add("Test","Мужской","RU");
        d.Base=new DriverBase {Address="Home",Latitude=51,Longitude=20};
        string folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"transit-profile")).FullName;
        foreach(var spec in TransitSpec.All) {
            var job=TransitRun.Start(line,spec,path,"RU",1234);
            job.Auto=job.Power=true;
            for(int i=0;i<3;i++) {
                job.Approach(line,spec,date);
                int ticks=0;
                while(!job.Move(spec,path.At[i]-job.Distance,.03,false,false,3)&&++ticks<10000){}
                Check(ticks<10000&&job.Speed==0&&Math.Abs(path.At[i]-job.Distance)<.03,spec.Mode+" braking");
                job.Open(line,spec,0);
                Check(job.Doors&&job.Onboard<=job.Capacity&&job.Exits[i]==0&&job.Wait>=spec.Dwell,"boarding");
                int count=job.Boarded;
                job.Open(line,spec,0);
                Check(job.Boarded==count&&!job.Move(spec,5,.03,true,false,3)&&job.Speed==0,"interlocks");
                if(i==1){
                    d.TransitJob=job;profiles.Save(folder);
                    job=DriverProfiles.Load(folder).Active.TransitJob;
                    Check(job.Doors&&job.Index==1&&job.Boarded==count&&job.Exits.Length==3,"resume boarding");
                }
                job.Ready=true;
                if(i<2)job.Next(false);
            }
            Check(job.Success&&job.Onboard==0&&job.Perfect==3&&job.Served==3,"finished "+spec.Mode);
            Check(job.Cents(spec)>0&&job.Experience(true)>job.Experience(false),"reward");
            job.Missed=1;
            Check(!job.Success,"minimum 80 percent");
            var manual=TransitRun.Start(line,spec,path,"RU",42);
            manual.Auto=manual.Power=true;manual.Notified=true;
            manual.Move(spec,45,.03,false,false,0);
            Check(manual.Speed==0,"assistant hands off");
            manual.Move(spec,45,.03,true,false,0);
            manual.Open(line,spec,0);
            Check(manual.Speed>0&&!manual.Doors,"no opening in motion");
        }
        var settings=new SpeechSettings {TransitLevel=3,TransitBeacon=false,ShowCompleted=true,TransitRate=150,TransitVolume=70};
        var file=Path.Combine(folder,"options.ini");settings.Save(file);
        var loaded=SpeechSettings.Load(file);
        Check(loaded.TransitLevel==3&&!loaded.TransitBeacon&&loaded.ShowCompleted&&loaded.TransitRate==150&&loaded.TransitVolume==70,"transport preferences");
        Console.WriteLine("PASS all seven transit modes, braking, door locks, boarding, resume, payout thresholds and settings.");
    }
    static void CheckTransit() {
        string root=AppDomain.CurrentDomain.BaseDirectory, source=Path.Combine(root,"transit.osm"), index=source+".bin";
        File.WriteAllText(source,@"<osm version='0.6'>
          <node id='1' lat='53' lon='27'/><node id='2' lat='53.1' lon='27'/>
          <node id='3' lat='54' lon='27'/><node id='4' lat='53' lon='27.0001'><tag k='name' v='Platform'/></node>
          <way id='11'><nd ref='2'/><nd ref='1'/><tag k='highway' v='residential'/></way>
          <way id='12'><nd ref='2'/><nd ref='3'/><tag k='highway' v='residential'/></way>
          <relation id='21'><member type='node' ref='1' role='stop_entry_only'/><member type='node' ref='4' role='platform_entry_only'/>
          <member type='node' ref='3' role='stop'/><member type='node' ref='1' role='stop'/>
          <tag k='type' v='route'/><tag k='route' v='bus'/></relation>
          <relation id='22'><member type='relation' ref='21' role=''/><tag k='type' v='route_master'/>
          <tag k='route_master' v='bus'/><tag k='network' v='Test'/></relation>
          <relation id='23'><member type='way' ref='11' role=''/><member type='way' ref='12' role=''/>
          <tag k='type' v='route'/><tag k='route' v='tram'/></relation>
          <relation id='24'><member type='way' ref='12' role=''/><member type='way' ref='99' role=''/>
          <tag k='type' v='route'/><tag k='route' v='subway'/></relation>
          <relation id='26'><member type='way' ref='777' role=''/><tag k='type' v='route'/><tag k='route' v='bus'/></relation>
          <relation id='25'><member type='way' ref='11' role=''/><tag k='type' v='route'/><tag k='route' v='funicular'/></relation>
          <node id='31' lat='53' lon='27'><tag k='name' v='Alpha'/></node>
          <relation id='41'><member type='node' ref='31' role='stop'/><tag k='type' v='route'/><tag k='route' v='subway'/><tag k='ref' v='1'/></relation>
          <node id='32' lat='53' lon='27'><tag k='name' v='Beta'/></node>
          <relation id='42'><member type='node' ref='32' role='stop'/><tag k='type' v='route'/><tag k='route' v='subway'/><tag k='ref' v='2'/></relation>
          <node id='33' lat='53' lon='27'><tag k='name' v='Gamma'/></node>
          <relation id='43'><member type='node' ref='33' role='stop'/><tag k='type' v='route'/><tag k='route' v='subway'/><tag k='ref' v='3'/></relation>
          <relation id='51'><member type='node' ref='31' role=''/><tag k='type' v='public_transport'/><tag k='public_transport' v='stop_area'/></relation>
          <relation id='52'><member type='node' ref='32' role=''/><tag k='type' v='public_transport'/><tag k='public_transport' v='stop_area'/></relation>
          <relation id='53'><member type='relation' ref='51' role=''/><member type='relation' ref='52' role=''/><tag k='type' v='public_transport'/><tag k='public_transport' v='stop_area_group'/></relation>
          </osm>");
        for(int i=0;i<3;i++) {
            var messages=new List<string>();
            var t=MapImport.Load(new[]{source},double.NaN,0,messages.Add,addressIndex:index,spoolThreshold:0).Transit;
            Check(t.Lines.Length==6 && t.Geometry.Count==2,"shared transit geometry");
            var bus=t.Lines[0];
            Check(bus.Network=="Test" && bus.Calls.Length==3 && bus.Calls[0].EntryOnly &&
                bus.Calls[0].Platform.Name=="Platform" && bus.Near(53,27) && !bus.Near(54,27),"loop and endpoint radius");
            Check(t.Lines[1].Inferred && t.Lines[1].Calls[0].Stop.Lat==53 && t.Lines[1].Calls[1].Stop.Lat==54,"reverse first way");
            Check(t.Lines[2].MissingWays && !t.Lines[2].Inferred,"no false endpoints on partial routes");
            var alpha=t.Lines.Single(l=>l.Mode=="subway" && l.Number=="1");
            var gamma=t.Lines.Single(l=>l.Mode=="subway" && l.Number=="3");
            Check(GameWindow.MetroTransfers(t,alpha).Single()==". Пересадка: Beta (линия 2).",
                "explicit metro transfer from a stop area group");
            Check(GameWindow.MetroTransfers(t,gamma).Single()=="","no metro transfer by proximity");
            if(i==0) File.Move(source,source+".bak");
            if(i==1) { Check(messages.Count==1,"transit snapshot"); File.Delete(index); }
        }
        foreach(bool spill in new[]{false,true}) {
            using var storage=new MapImport.ImportNodes(spill);
            var builder=new TransitBuilder(storage);
            builder.Relation(1,new OsmMember[]{
                new(){Type=0,Id=-1,Role="stop"},
                new(){Type=1,Id=10,Role="platform"},
                new(){Type=1,Id=11},new(){Type=1,Id=12}
            },new(){{"type","route"},{"route","bus"}});
            const long high=1L<<40;
            builder.Way(10,new[]{-1L,high,-1L},new(){{"public_transport","platform"}});
            builder.Way(11,new[]{-1L,high},new());
            builder.Way(12,new[]{high,high+1},new());
            Check(builder.UsesNode(-1) && !builder.UsesNode(3),"transit id set with negative ids");
            builder.Node(-1,0,0,new(){{"name","Origin"}});
            builder.Node(high,0.00010001,-0.00020002,null);
            var result=builder.Finish();
            var line=result.Lines.Single();
            var call=line.Calls.Single();
            Check(line.MissingWays && !result.Geometry.ContainsKey(12) &&
                result.Geometry[11].SequenceEqual(new[]{0,0,1000,-2000}) && call.Stop.Name=="Origin" &&
                call.Platform.Lat==0.00010001/2 && call.Platform.Lon==-0.00020002/2,
                "transit precision, origin, closed platform and missing coordinates");
        }
        Console.WriteLine("PASS transit XML, prepared replay, warm snapshot, platforms, loops and gaps.");
    }
    static void CheckDiskAddresses(string map) {
        string index=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"address-test.bin");
        var original=MapImport.Load(map,0,0,_=>{});
        for(int run=0;run<2;run++) {
            var cached=MapImport.Load(new[]{map},0,0,_=>{},addressIndex:index);
            Check(cached.Addresses.Count==0 && cached.AllAddresses.Count()==original.Addresses.Count,
                "address records are loaded from disk during search");
            var hit=RoutePlan.SearchStart(cached,"Финишная улица 1").First();
            var expected=RoutePlan.SearchStart(original,"Финишная улица 1").First();
            Check(hit.Address==expected.Address && hit.X==expected.X && hit.Y==expected.Y &&
                hit.Tags["addr:housenumber"]==expected.Tags["addr:housenumber"],"address lookup and tags match memory mode");
            Check(cached.Around(hit.X,hit.Y,5,false).Any(point=>point.OsmId==hit.OsmId),"nearby lookup uses disk cell index");
            Check(RoutePlan.StartAt(cached,hit)!=null,"disk result can be used as a trip start");
        }
        Console.WriteLine("PASS persistent address index, text search, nearby lookup and road snapping.");
    }

    static void CheckAcousticOutlines() {
        string folder=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"geometry")).FullName;
        string file=Path.Combine(folder,"outline.osm"),index=file+".bin";
        File.WriteAllText(file,@"<osm version='0.6'>
            <node id='1' lat='0' lon='0'/><node id='2' lat='0.001' lon='0'/>
            <node id='3' lat='0.001' lon='0.001'/><node id='4' lat='0' lon='0.001'/>
            <node id='5' lat='0.002' lon='0'/><node id='6' lat='0.002' lon='0.001'/>
            <node id='7' lat='0.01' lon='0.01'/><node id='8' lat='0.01' lon='0.11'/>
            <node id='9' lat='0.11' lon='0.11'/><node id='10' lat='0.11' lon='0.01'/>
            <way id='30'><nd ref='1'/><nd ref='2'/><nd ref='3'/><nd ref='4'/><nd ref='1'/>
              <tag k='name' v='West'/><tag k='amenity' v='school'/><tag k='leisure' v='park'/>
              <tag k='addr:street' v='West Street'/><tag k='addr:housenumber' v='10'/></way>
            <way id='31'><nd ref='1'/><nd ref='2'/><nd ref='22'/><nd ref='4'/><nd ref='1'/>
              <tag k='amenity' v='school'/><tag k='name' v='East'/><tag k='landuse' v='industrial'/></way>
            <way id='32'><nd ref='5'/><nd ref='6'/><tag k='waterway' v='river'/></way>
            <way id='33'><nd ref='7'/><nd ref='8'/><nd ref='9'/><nd ref='10'/><nd ref='7'/>
              <tag k='landuse' v='residential'/></way>
            <way id='34'><nd ref='1'/><nd ref='2'/><nd ref='5'/><tag k='highway' v='primary'/></way>
            </osm>");
        for(int pass=0;pass<3;pass++) {
            var map=MapImport.Load(new[]{file},0,0,_=>{},addressIndex:pass==0 ? null : index,spoolThreshold:pass==0 ? long.MaxValue : 0);
            Surrounding At(double lat,double lon) {
                var p=map.Location.Point(lat,lon);
                return map.Acoustics.Here(p.X,p.Y,false);
            }
            Check(At(0.0004,0.0004)==Surrounding.Woodland && At(0.002,0.0005)==Surrounding.Waterfront &&
                At(0.05,0.05)==Surrounding.Residential,"small, incomplete, linear and oversized acoustic outlines");
            var school=map.AllPlaces.Single(p=>p.OsmId==30);
            var expected=map.Location.Point(0.0004,0.0004);
            var corner=map.Location.Point(0.001,0.001);
            Check(MapLocation.Distance(school,expected.X,expected.Y)<0.000001 &&
                Math.Abs(school.VoiceRadius-MapLocation.Distance(school,corner.X,corner.Y)*0.27)<0.000001 &&
                map.AllAddresses.Single().X==school.X,"closed outline preserves weighted center and voice radius");
            var partial=map.AllPlaces.Single(p=>p.OsmId==31);
            var center=map.Location.Point(0.00025,0.00025);
            Check(MapLocation.Distance(partial,center.X,center.Y)<0.000001 && partial.VoiceRadius>0,
                "partial outline skips missing vertices but keeps the landmark");
        }
        Console.WriteLine("PASS shared road vertices, acoustic polygons, incomplete outlines and voice radii across cache reopen.");
    }
    static void CheckGeometrySpill() {
        var folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"geometry")).FullName;
        string source=Path.Combine(folder,"sample.osm"),index=source+".bin";
        File.WriteAllText(source,@"<osm version='0.6'>
           <node id='1' lat='0' lon='0'/><node id='2' lat='0.001' lon='0'/>
           <node id='3' lat='0.002' lon='0'/>
           <node id='4' lat='-0.001' lon='0.00005'/><node id='5' lat='0.001' lon='0.00005'/>
           <node id='6' lat='0.001' lon='0.0001'/><node id='7' lat='0.0005' lon='0.0001'/>
           <node id='8' lat='0.0005' lon='0.00005'/>
           <node id='9' lat='0' lon='0'><tag k='kerb' v='lowered'/></node>
           <node id='10' lat='0.0001' lon='0'/>
           <way id='20'><nd ref='9'/><nd ref='10'/><tag k='barrier' v='kerb'/></way>
           <way id='21'><nd ref='4'/><nd ref='5'/><tag k='barrier' v='fence'/></way>
           <way id='22'><nd ref='5'/><nd ref='6'/><nd ref='7'/><nd ref='8'/><nd ref='5'/>
           <tag k='building' v='yes'/><tag k='addr:street' v='Forest'/><tag k='addr:housenumber' v='42'/></way>
           <way id='23'><nd ref='1'/><nd ref='2'/><nd ref='3'/><tag k='highway' v='primary'/></way>
           <way id='24'><nd ref='4'/><nd ref='88888'/><tag k='barrier' v='wall'/></way>
           </osm>");
        var original=MapImport.Load(source,0,0,_=>{});
        var address=original.AllAddresses.Single();
        double limit=original.Barriers.Limit(0,10,12,0,0);
        Check(limit>0 && limit<1,"fixture fence");
        for(int i=0;i<4;i++) {
            var progress=new List<string>();
            if(i==2) File.Delete(index);
            var test=MapImport.Load(new[]{source},0,0,progress.Add,addressIndex:i==0 ? null : index,spoolThreshold:0);
            var match=test.AllAddresses.Single();
            Check(match.X==address.X && match.Y==address.Y && match.Address==address.Address &&
                test.Barriers.Limit(0,10,12,0,0)==limit && test.Junctions.Count==3,
                "geometry precision, missing nodes and shared vertices");
            Check(test.Barriers.Limit(-1,0.25,2,0,0)==1 && test.Barriers.Limit(-1,3,2,0,0)<1,
                "disk geometry preserves zero coordinates and lowered kerb");
            Check(progress.Any(t=>t.Contains("геометрии на диске"))==(i!=3),"geometry spill and warm bypass");
        }
        // The middle vertex is first seen in a non-road way. A later road
        // promotes it, and the final barrier must not demote it again.
        string shared=Path.Combine(folder,"mixed.osm");
        File.WriteAllText(shared,@"<osm version='0.6'>
            <node id='4294967297' lat='0' lon='0'/>
            <node id='-873' lat='0.01' lon='0'><tag k='highway' v='traffic_signals'/></node>
            <node id='4294967361' lat='0.02' lon='0'/>
            <node id='0' lat='0' lon='0.01'/>
            <way id='35'><nd ref='0'/><nd ref='-873'/><tag k='barrier' v='fence'/></way>
            <way id='36'><nd ref='4294967297'/><nd ref='-873'/><nd ref='4294967361'/>
            <tag k='highway' v='secondary'/></way>
            <way id='37'><nd ref='-873'/><nd ref='0'/><tag k='barrier' v='wall'/></way></osm>");
        foreach(long threshold in new[]{long.MaxValue,0L}) {
            var mixed=MapImport.Load(new[]{shared},0,0,_=>{},addressIndex:shared+threshold+".bin",spoolThreshold:threshold);
            var middle=mixed.Junctions.Single(p=>p.NetworkId==-873);
            Check(mixed.Junctions.Count==3 && middle.Roads.Count==2 &&
                middle.Roads.All(r=>r.Back.Control?.Kind==ControlKind.Signal) &&
                middle.Roads.Select(r=>r.To.NetworkId).ToHashSet().SetEquals(new[]{4294967297L,4294967361L}),
                "shared geometry, signed IDs, same shard and a promoted road node");
        }
        Console.WriteLine("PASS disk-backed geometry, reference equality, missing vertices, rebuild and warm reopen.");
    }
    static void CheckRegionSeams() {
        // Tiny uncompressed osm-cutter PBFs with the same synthetic id on both sides.
        // West, matching east, overpass, distant end, unrelated parallel way.
        var data=new[]{
            "AAAADQoJT1NNSGVhZGVyGBQKEoIBD29zbS1jdXR0ZXIvdGVzdAAAAAsKB09TTURhdGEYVwpVCiIKAAoHaGlnaHdheQoLcmVzaWRlbnRpYWwKBWxheWVyCgEwEi8KBwjKAUAASAAKDQiCsJ3C3wFAAEignAEaFQj1AxICAQMaAgIEQgjKAbiuncLfAQ==",
            "AAAADQoJT1NNSGVhZGVyGBQKEoIBD29zbS1jdXR0ZXIvdGVzdAAAAAsKB09TTURhdGEYXQpbCiIKAAoHaGlnaHdheQoLcmVzaWRlbnRpYWwKBWxheWVyCgEwEjUKDQiCsJ3C3wFAAEimnAEKCQjOAUAASMC4AhoZCPUDEgIBAxoCAgRCDIKwncLfAbOuncLfAQ==",
            "AAAADQoJT1NNSGVhZGVyGBQKEoIBD29zbS1jdXR0ZXIvdGVzdAAAAAsKB09TTURhdGEYXQpbCiIKAAoHaGlnaHdheQoLcmVzaWRlbnRpYWwKBWxheWVyCgExEjUKDQiCsJ3C3wFAAEimnAEKCQjOAUAASMC4AhoZCPUDEgIBAxoCAgRCDIKwncLfAbOuncLfAQ==",
            "AAAADQoJT1NNSGVhZGVyGBQKEoIBD29zbS1jdXR0ZXIvdGVzdAAAAAsKB09TTURhdGEYXQpbCiIKAAoHaGlnaHdheQoLcmVzaWRlbnRpYWwKBWxheWVyCgEwEjUKDQiCsJ3C3wFAAEiIpAEKCQjOAUAASMC4AhoZCPUDEgIBAxoCAgRCDIKwncLfAbOuncLfAQ==",
            "AAAADQoJT1NNSGVhZGVyGBQKEoIBD29zbS1jdXR0ZXIvdGVzdAAAAAsKB09TTURhdGEYXQpbCiIKAAoHaGlnaHdheQoLcmVzaWRlbnRpYWwKBWxheWVyCgEwEjUKDQiCsJ3C3wFAAEimnAEKCQjOAUAASMC4AhoZCPYDEgIBAxoCAgRCDIKwncLfAbOuncLfAQ=="
        };
        var dir=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"seams")).FullName;
        var files=data.Select((item,i)=>Path.Combine(dir,i+".pbf")).ToArray();
        for(int i=0;i<data.Length;i++) File.WriteAllBytes(files[i],Convert.FromBase64String(data[i]));
        for(int i=1;i<data.Length;i++) {
            var world=MapImport.Load(new[]{files[0],files[i]},0,0,_=>{},addressIndex:Path.Combine(dir,"pair"+i+".bin"));
            Check(world.Junctions.Count==(i==1 ? 3 : 4),"synthetic seam way, level and distance "+i);
        }
        for(int i=1;i<data.Length;i++) {
            var pair=new[]{files[0],files[i]};
            for(int j=0;j<2;j++) {
                string key=AddressStore.CachePath(dir,pair,null);
                var map=MapImport.Load(pair,double.NaN,0,_=>{},addressIndex:key);
                Check(map.Regions?.Length==2 && map.Junctions.Count==(i==1 ? 3 : 4),
                    "independent synthetic seam way, level, order and distance "+i);
                Array.Reverse(pair);
            }
        }
        var steps=new List<string>();
        var reverse=MapImport.Load(new[]{files[1],files[0]},0,0,steps.Add,addressIndex:Path.Combine(dir,"reverse.bin"));
        Check(reverse.Junctions.Count==3 && steps.Count(t=>t.Contains("дорожный слой"))==2,
            "cached clipped ids are scoped after reversing source order");
        string seam=Directory.GetFiles(dir,"seams-v3-*.bin.gz").First();
        File.WriteAllText(seam,"bad");
        steps.Clear();
        var repaired=MapImport.Load(files,0,0,steps.Add,addressIndex:Path.Combine(dir,"all.bin"));
        Check(steps.Any(t=>t.Contains("Восстанавливаю")) && new FileInfo(seam).Length>3 &&
            repaired.Junctions.Count==6,"damaged seam rebuilt with other regional layers intact");
        Console.WriteLine("PASS clipped PBFs, synthetic id collisions, different levels, parallel ways, distance, reorder and seam recovery.");
    }
    static void CheckMapPreparation() {
        const long m=MapMemory.MiB;
        foreach(long gb in new[]{8,16,32,64})
            Check(MapMemory.Budget(gb*1024*m,gb*900*m,gb*1600*m,100*m)==gb*384*m,"physical RAM limit");
        Check(MapMemory.ManagedHeapLimit(256*m)==192*m && MapMemory.ManagedHeapLimit(4096*m)==3072*m &&
            MapMemory.ManagedHeapLimit(12288*m)==11264*m && MapMemory.ManagedHeapLimit(32768*m)==30720*m,
            "bounded native reserve inside the unchanged map worker job limit");
        Check(MapMemory.Budget(16000*m,1900*m,8000*m,100*m)==400*m &&
            MapMemory.Budget(16000*m,12000*m,1900*m,100*m)==400*m,"both RAM and commit headroom limit growth");
        string root=AppContext.BaseDirectory;
        string folder=Directory.CreateDirectory(Path.Combine(root,"Maps")).FullName;
        string token=Guid.NewGuid().ToString("N");
        string Region(int n) {
            var path=Path.Combine(folder,token+n+".osm");
            File.WriteAllText(path,$"<osm version='0.6'><node id='{n}' lat='50' lon='{n}'/>"+
                $"<node id='{n+1}' lat='50' lon='{n+1}'><tag k='addr:street' v='Test'/><tag k='addr:housenumber' v='5'/></node><way id='{n+45}'><nd ref='{n}'/><nd ref='{n+1}'/>"+
                "<tag k='highway' v='primary'/></way></osm>");
            return path;
        }
        var a=Region(1);
        var b=Region(2);
        try {
            var manager=new MapManager(root);
            var sides=manager.DrivingSides();
            var labels=manager.Labels();
            string Index(params string[] files)=>AddressStore.CachePath(root,files,labels,sides);
            string Cache(string file)=>Index(file)+MapImport.PreparedMapSuffix+WorldCache.Suffix;
            World Open(MapPreparation prep,params string[] files)=>prep.Open(files,_=>{},sides,labels,Index(files));
            var run=new MapPreparation();
            var first=Open(run,a);
            Check(first.Junctions.Count==2 && first.LinkData==null && run.Builds==1,"prepare a missing region in the worker");
            var snapshot=File.ReadAllBytes(Cache(a));
            var stamp=File.GetLastWriteTimeUtc(Cache(a));
            Check(Open(run,a).Junctions.Count==2 && run.Builds==1,"a warm trip starts no worker");
            var limited=new MapPreparation(128*m);
            try { Open(limited,a,b); throw new Exception("low memory should stop map preparation"); }
            catch(MapMemoryException) {}
            Check(MapPreparation.Current==null && !File.Exists(Cache(b)) && snapshot.SequenceEqual(File.ReadAllBytes(Cache(a))),
                "failure leaves the previous map reusable and clears the thread guard");
            var interrupted=new MapPreparation();
            try {
                interrupted.Open(new[]{a,b},_=>throw new OperationCanceledException(),sides,labels,Index(a,b));
                throw new Exception("interruption ignored");
            } catch(OperationCanceledException) {}
            Check(interrupted.Builds==1 && MapPreparation.Current==null &&
                !Directory.EnumerateFiles(Path.GetDirectoryName(Cache(a)),"ad-cache-*.tmp").Any() &&
                snapshot.SequenceEqual(File.ReadAllBytes(Cache(a))),"interrupted worker preserves the previous cache");
            // If the tiny region won the race with cancellation, invalidate just
            // that snapshot to keep the missing-region test deterministic.
            File.Delete(Cache(b));
            var joined=Open(run,a,b);
            Check(joined.Regions?.Length==2 && run.Builds==2 && File.GetLastWriteTimeUtc(Cache(a))==stamp,
                "adding a region builds only the missing region and preserves links");
            using(var locked=new FileStream(Cache(a),FileMode.Open,FileAccess.Read,FileShare.None)) {
                try { Open(run,a); throw new Exception("cache lock ignored"); } catch(CacheBusyException) {}
            }
            Check(run.Builds==2 && snapshot.SequenceEqual(File.ReadAllBytes(Cache(a))),"a locked cache is never replaced");
            byte[] links=Enumerable.Range(0,200000).Select(i=>(byte)i).ToArray();
            var spool=run.SpoolLinks(new MemoryStream(links),links.Length);
            var copy=new byte[links.Length];
            spool.ReadExactly(copy);
            Check(copy.SequenceEqual(links) && spool.ReadByte()==-1,"streamed links preserve byte order and length");
            File.WriteAllBytes(Cache(b),new byte[]{0});
            Check(Open(run,a,b).Regions?.Length==2 && run.Builds==3 &&
                !Directory.EnumerateFiles(Path.GetDirectoryName(Cache(a)),"ad-cache-*.tmp").Any(),
                "damaged snapshot repair and cleanup");
            Check(!spool.CanRead,"temporary link file closed after import");
            string search=first.DiskAddresses.Parts.First().FilePath+TextSearchIndex.Suffix;
            File.Delete(search);
            Check(Open(run,a).AddressSearch!=null && File.Exists(search) && run.Builds==4 &&
                File.GetLastWriteTimeUtc(Cache(a))==stamp,"only repair the missing text index in the worker");
            File.Delete(Cache(b));
            try {
                MapMemory.Enabled=false;
                var free=new MapPreparation(1);
                free.Check(long.MaxValue);
                Check(Open(free,a,b).Regions?.Length==2 && free.Builds==1 && File.Exists(Cache(b)) &&
                    File.GetLastWriteTimeUtc(Cache(a))==stamp,"unrestricted worker prepares only the missing region");
                Check(Open(free,b).Junctions.Count==2 && free.Builds==1,"reuse an unrestricted import");
            } finally { MapMemory.Enabled=true; }
            Check(Open(run,a,b).Regions?.Length==2 && run.Builds==4,"re-enabling protection reuses the same map files");
            Console.WriteLine("PASS map memory budget, isolated import, reuse, merge, interruption, low memory, locks and repair.");
        } finally { File.Delete(a); File.Delete(b); }
    }

    static void CheckRegionalRoads(string directory) {
        string root=Directory.CreateDirectory(Path.Combine(directory,"region-roads")).FullName;
        string Write(string name,string data) {
            var path=Path.Combine(root,name+".osm");
            File.WriteAllText(path,"<osm version='0.6'>"+data+"</osm>");
            return path;
        }
        string a=Write("west",@"<node id='1' lat='50' lon='1'/><node id='2' lat='50.1' lon='1.2'/>
            <way id='51'><nd ref='1'/><nd ref='2'/><tag k='highway' v='primary'/></way>");
        string b=Write("middle",@"<node id='2' lat='50.1' lon='1.2'/><node id='3' lat='50.2' lon='1.4'/>
            <way id='52'><nd ref='2'/><nd ref='3'/><tag k='highway' v='primary'/><tag k='name' v='Bridge'/></way>");
        string c=Write("east",@"<node id='3' lat='50.2' lon='1.4'/><node id='4' lat='50.3' lon='1.6'/>
            <node id='5' lat='50.30001' lon='1.6'><tag k='tourism' v='hotel'/><tag k='name' v='Lodge'/></node>
            <node id='6' lat='50.301' lon='1.601'/>
            <way id='53'><nd ref='3'/><nd ref='4'/><tag k='highway' v='primary'/></way>
            <way id='54'><nd ref='5'/><nd ref='6'/><tag k='railway' v='tram'/></way>");
        string Index(params string[] files)=>AddressStore.CachePath(root,files,null);
        string Snapshot(params string[] files)=>Index(files)+MapImport.PreparedMapSuffix+WorldCache.Suffix;
        World Load(params string[] files)=>MapImport.Load(files,double.NaN,0,_=>{},addressIndex:Index(files),spoolThreshold:0);
        Spot Node(World w,long id)=>w.Junctions.Single(p=>p.NetworkId==id);
        RoutePlan[] Plans(World w,long from,long to)=>RoutePlan.Alternatives(w,Node(w,from).Roads.Single(),0,Node(w,to),null,0,180);
        void Verify(World w) {
            Check(w.Regions?.Length==3 && w.Junctions.Count==4 && w.Junctions.SelectMany(p=>p.Roads)
                .Select(r=>r.CacheId).Distinct().Count()==6,"separate global routing ids");
            foreach(var p in w.Junctions) foreach(var road in p.Roads)
                Check(road.Back.To==p && road.To.Roads.Contains(road.Back),"reciprocal regional edge");
            var routes=Plans(w,1,4);
            Check(routes.Length==2 && routes.All(r=>r.Roads.Select(e=>e.WayId).SequenceEqual(new long[]{51,52,53}) &&
                r.Meters>50000 && r.Meters<60000) && Plans(w,4,1).Length==2,"both long routes in both directions");
            var at=w.Location.Point(50.3,1.6);
            Check(w.RoadTags(52)["name"]=="Bridge" && w.PlacesFor(new[]{"transfer"},at.X,at.Y,5).Single().Name=="Lodge" &&
                w.Tracks.Nearest(TrackKind.Tram,at.X,at.Y,5,out _,out _) && w.Around(at.X,at.Y,10).Any(p=>p.OsmId==5),
                "spatial layers and tags agree across projections");
            Check(w.Regions.All(r=>!r.Pages.HoldingBounds),"release all regional search scopes");
        }
        Load(a,b);
        var pair=Index(a,b)+".links-v2.bin";
        var pairTime=File.GetLastWriteTimeUtc(pair);
        var before=new[]{a,b}.Select(f=>File.GetLastWriteTimeUtc(Snapshot(f))).ToArray();
        Verify(Load(a,b,c));
        Check(File.Exists(pair) && File.GetLastWriteTimeUtc(pair)==pairTime &&
            !File.Exists(Snapshot(a,b)) && !File.Exists(Snapshot(a,b,c)) &&
            before.SequenceEqual(new[]{a,b}.Select(f=>File.GetLastWriteTimeUtc(Snapshot(f)))),"only C is compiled when adding it to A+B");
        Check(Plans(Load(a,c),1,4).Length==0 && !File.Exists(Index(a,c)+".links-v2.bin") &&
            !File.Exists(Index(c,a)+".links-v2.bin"),"no link files or crossing for disjoint regions");
        var reordered=Load(c,b,a);
        Verify(reordered);
        Check(!File.Exists(Index(b,a)+".links-v2.bin") && !File.Exists(Index(c,b)+".links-v2.bin") &&
            File.GetLastWriteTimeUtc(pair)==pairTime,"reverse selection shares both original pair archives");
        Check(Math.Abs(Plans(reordered,1,4)[0].Meters-Plans(Load(a,b,c),1,4)[0].Meters)<0.001,
            "map order does not change route distance");
        File.WriteAllBytes(pair,new byte[47]);
        Verify(Load(a,b,c));
        Check(new FileInfo(pair).Length>47,"damaged pair directory recreated");
        Verify(Load(a,b,c));
        using(var file=File.Open(Snapshot(b),FileMode.Open,FileAccess.ReadWrite))
        using(var reader=new BinaryReader(file)) {
            file.Position=4;
            file.Position=reader.ReadInt64()+12;
            long end=reader.ReadInt64();
            file.Position=end-1;
            byte rotated=(byte)(file.ReadByte()^1);
            file.Position=end-1;
            file.WriteByte(rotated);
        }
        Verify(Load(a,b,c));
        Check(!File.Exists(Snapshot(b)+".invalid"),"broken seam tile repaired on first access");
        File.WriteAllBytes(Snapshot(b),new byte[31]);
        Verify(Load(a,b,c));
        Check(File.GetLastWriteTimeUtc(Snapshot(a))==before[0] && new FileInfo(Snapshot(b)).Length>31,
            "repair only B when its network is damaged");
        var changed=File.ReadAllText(b).Replace("Bridge","Renamed Road");
        File.WriteAllText(b,changed);
        var updated=Load(a,b,c);
        Check(updated.RoadTags(52)["name"]=="Renamed Road" && Plans(updated,1,4).Length==2 &&
            File.GetLastWriteTimeUtc(Snapshot(a))==before[0],"updating B invalidates its links, not A");
        File.WriteAllText(b,changed.Replace("Renamed Road","Bridge"));
        string middle=string.Concat(System.Xml.Linq.XElement.Load(b).Elements());
        string denied=Write("ban",middle+@"
            <relation id='77'><member type='way' ref='51' role='from'/><member type='node' ref='2' role='via'/>
            <member type='way' ref='52' role='to'/><tag k='type' v='restriction'/><tag k='restriction' v='no_straight_on'/></relation>");
        var closed=Load(a,denied,c);
        Check(Plans(closed,1,4).Length==0 && Plans(closed,4,1).Length==2,"one-way restriction spanning the boundary");
        string via=Write("via",middle+@"<relation id='78'><member type='way' ref='51' role='from'/>
            <member type='way' ref='52' role='via'/><member type='way' ref='53' role='to'/>
            <tag k='type' v='restriction'/><tag k='restriction' v='no_straight_on'/></relation>");
        var limited=Load(a,via,c);
        Check(Plans(limited,1,4).Length==0 && Plans(limited,4,1).Length==2,"turn restriction across three regions");
        string overlap=Write("overlap",@"<node id='1' lat='50' lon='1'/><node id='2' lat='50.1' lon='1.2'/>
            <node id='3' lat='50.2' lon='1.4'/>
            <way id='51'><nd ref='1'/><nd ref='2'/><tag k='highway' v='primary'/></way>
            <way id='52'><nd ref='2'/><nd ref='3'/><tag k='highway' v='primary'/><tag k='name' v='Bridge'/></way>");
        Verify(Load(a,overlap,c));
        string ferry=Write("ferry",@"<node id='2' lat='50.1' lon='1.2'/><node id='3' lat='50.2' lon='1.4'/>
            <node id='40' lat='50.19' lon='1.39'/>
            <way id='52'><nd ref='2'/><nd ref='3'/><tag k='route' v='ferry'/><tag k='duration' v='00:15'/></way>
            <way id='99'><nd ref='3'/><nd ref='40'/><tag k='highway' v='primary'/></way>");
        var island=Load(a,ferry,c);
        Check(RoutePlan.Alternatives(island,Node(island,1).Roads.Single(),0,Node(island,4),null,0,180,false,true).Length==0,
            "avoid ferries across separate networks");
        var token=new CancellationTokenSource();
        try {
            RoutePlan.Alternatives(island,Node(island,1).Roads.Single(),0,Node(island,4),null,0,180,false,false,
                token.Token,progress:_=>token.Cancel());
            Check(false,"multi-region cancellation");
        } catch(OperationCanceledException) {}
        Check(island.Regions.All(r=>!r.Pages.HoldingBounds),"cancelled multi-region search releases scopes");
        Check(Plans(island,1,4).Count(r=>r.Roads.Any(e=>e.Ferry!=null))==2 &&
            Plans(Load(a,ferry,c),4,1).Length==2,"cross-region ferry contributes both directions to routing");
        // The roads do not touch. Only the address and hotel cells overlap.
        // The extracts use different longitude origins on either side of 180 degrees.
        string Coast(string name,string x,string label) => Write(name,$@"<node id='100' lat='35' lon='{x}'/>
            <node id='101' lat='35.001' lon='{x}'/>
            <node id='102' lat='35' lon='179.9999'><tag k='addr:street' v='{label}'/><tag k='addr:housenumber' v='1'/></node>
            <node id='103' lat='35' lon='179.9998'><tag k='tourism' v='hotel'/><tag k='name' v='{label}'/></node>
            <way id='110'><nd ref='100'/><nd ref='101'/><tag k='highway' v='primary'/></way>");
        var east=Coast("coast-east","179.9","East");
        var west=Coast("coast-west","-179.9","West");
        foreach(var (first,second,label) in new[]{(east,west,"East"),(west,east,"West")}) {
            var coast=Load(first,second);
            Check(coast.Regions?.Length==2 && coast.Junctions.Count==4 &&
                coast.AllAddresses.Single().Street==label && coast.AllLandmarks.Single().Name==label,
                "disjoint roads with shared points retain the first source across the date line");
        }
        Check(File.Exists(Index(east,west)+".links-v2.bin") && !File.Exists(Index(west,east)+".links-v2.bin"),
            "reuse point-only joins with reversed source order");
        Console.WriteLine("PASS disjoint extracts, reverse pair reuse, date line and point-only overlap.");
        Console.WriteLine("PASS independent road networks, long routes, missing middle, restrictions, overlap, ferry, repair and spatial layers.");
    }

    static void CheckRegionalPoints(string directory) {
        string root=Directory.CreateDirectory(Path.Combine(directory,"region-points")).FullName;
        string a=Path.Combine(root,"a.osm"),b=Path.Combine(root,"b.osm"),c=Path.Combine(root,"c.osm");
        File.WriteAllText(a,@"<osm version='0.6'>
            <node id='1' lat='0' lon='0'/><node id='2' lat='0' lon='0.001'/>
            <node id='11' lat='0' lon='0.0004'><tag k='addr:city' v='Hillford'/><tag k='addr:street' v='River'/><tag k='addr:housenumber' v='17'/></node>
            <node id='12' lat='0' lon='0.0005'><tag k='name' v='Oak Lodge'/><tag k='tourism' v='hotel'/></node>
            <node id='13' lat='0.0005' lon='0.0005'/>
            <way id='90'><nd ref='12'/><nd ref='13'/><tag k='highway' v='footway'/></way>
            <way id='91'><nd ref='1'/><nd ref='13'/><nd ref='12'/><nd ref='1'/>
            <tag k='addr:street' v='Birch'/><tag k='addr:housenumber' v='25'/><tag k='building' v='yes'/></way>
            <way id='51'><nd ref='1'/><nd ref='2'/><tag k='highway' v='residential'/></way></osm>");
        File.WriteAllText(b,@"<osm version='0.6'>
            <node id='2' lat='0' lon='0.001'/><node id='3' lat='0' lon='0.002'/>
            <node id='21' lat='0' lon='0.0018'><tag k='addr:city' v='Hillford'/><tag k='addr:street' v='Cedar'/><tag k='addr:housenumber' v='42'/></node>
            <node id='22' lat='0' lon='0.0017'><tag k='name' v='Pine Lodge'/><tag k='tourism' v='hotel'/></node>
            <way id='52'><nd ref='2'/><nd ref='3'/><tag k='highway' v='residential'/></way>
            <relation id='999'><member type='node' ref='12' role='stop'/><member type='node' ref='13' role='stop'/>
              <member type='way' ref='90' role=''/><tag k='type' v='route'/><tag k='route' v='bus'/><tag k='ref' v='99'/></relation>
            </osm>");
        File.WriteAllText(c,@"<osm version='0.6'><node id='1' lat='0' lon='0'/><node id='4' lat='0.001' lon='0'/>
            <way id='53'><nd ref='1'/><nd ref='4'/><tag k='name' v='River'/><tag k='name:fr' v='Rivière'/><tag k='highway' v='residential'/></way></osm>");
        string Index(params string[] files)=>AddressStore.CachePath(root,files,null);
        var steps=new List<string>();
        World Load(params string[] files) {
            steps.Clear();
            return MapImport.Load(files,double.NaN,0,steps.Add,addressIndex:Index(files),spoolThreshold:0);
        }
        var first=Load(a);
        var weighted=new List<(int,IEnumerable<int>)>{(1,new[]{-1}),(99,Enumerable.Range(1,99))};
        var rng=new Random(873);
        Check(Enumerable.Range(0,500).Count(_=>AddressStore.ShuffleParts(weighted,rng).First()==-1)<25 &&
            AddressStore.ShuffleParts(weighted,rng).Distinct().Count()==100,"small address parts are not overrepresented");
        string folder=Path.GetDirectoryName(Index(a));
        Check(first.DiskAddresses.Parts.Count==2 && first.AllAddresses.Count()==2,"separate node and polygon address records");
        var saved=Directory.GetFiles(folder,"points-*.bin").ToDictionary(f=>f,File.GetLastWriteTimeUtc);
        string use=Directory.GetFiles(folder,"use-*.bin").Single();
        string damaged=Directory.GetFiles(folder,"region-v6-*-2.bin.gz").Single();
        var aFiles=Directory.GetFiles(folder,"region-v6-*.bin.gz");
        Check(!File.Exists(Index(a)+MapImport.PreparedMapSuffix),"managed single region has no redundant recovery archive");
        var pair=Load(a,b);
        Check(pair.DiskAddresses.Parts.Count==3 && first.DiskAddresses.Parts.All(old=>pair.DiskAddresses.Parts.Any(p=>p.FilePath==old.FilePath)) &&
            first.DiskPlaces.Parts.All(old=>pair.DiskPlaces.Parts.Any(p=>p.FilePath==old.FilePath)) &&
            saved.All(s=>File.GetLastWriteTimeUtc(s.Key)==s.Value),"add a region without replacing unrelated point or search files");
        Check(pair.Transit.Geometry.ContainsKey(90),"new transit relations can use a previously ignored way");
        void Verify(World map) {
            var expected=map.Regions.SelectMany(r=>r.Map.Junctions.Where(p=>!r.Aliases.ContainsKey(p.Ordinal))).ToArray();
            Check(map.JunctionData.Count==0 && map.Junctions.Count==expected.Length &&
                expected.SequenceEqual(map.Junctions) &&
                Enumerable.Range(0,expected.Length).All(i=>map.Junctions[i]==expected[i]) &&
                map.Regions.All(r=>r.Map.Transit==null) && map.Transit.Geometry.ContainsKey(90),
                "regional view skips duplicates in index and enumeration, retaining merged transit");
            Check(map.AllAddresses.Count()==3 && map.AllLandmarks.Count()==2 &&
                map.DiskAddresses.RandomAddresses(new Random(5)).Count()==3 &&
                map.AddressSearch.RandomLocality("Hillford",new Random(6),default).Count()==2 &&
                map.PlaceSearch.Near(new[]{"transfer"},0,0,double.PositiveInfinity).Count()==2 &&
                map.PlaceSearch.Near(new[]{"transfer"},0,0,80).Single().Name=="Oak Lodge" &&
                RoutePlan.SearchStart(map,"Birch 25").Any() && RoutePlan.SearchStart(map,"Cedar 42").Any() &&
                RoutePlan.SearchStart(map,"Pine Lodge").Any(),"regional addresses, locality, categories and distance");
            var nodes=map.Junctions.OrderBy(n=>n.X).ToArray();
            var route=RoutePlan.Build(map,nodes.First().Roads.Single(),0,nodes.Last());
            Check(route!=null && route.Roads.Select(r=>r.WayId).Distinct().SequenceEqual(new long[]{51,52}),
                "routing still crosses the shared node");
        }
        Verify(pair);
        var lookup=Directory.GetFiles(folder,"transport-v1-*.bin");
        Check(lookup.Length==4,"a projection for each regional way and coordinate pass");
        var combined=Index(a,b)+".transit-v1.bin";
        var expectedTransit=File.ReadAllBytes(combined);
        File.Delete(combined);
        var locks=new List<FileStream>();
        try {
            foreach(var file in Directory.GetFiles(folder,"region-v6-*.bin.gz"))
                locks.Add(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None));
            Verify(Load(a,b));
            Check(expectedTransit.SequenceEqual(File.ReadAllBytes(combined)),
                "identical transport from projections without reading regional source archives");
        } finally { foreach(var stream in locks) stream.Dispose(); }
        var original=File.ReadAllBytes(lookup[0]);
        File.Delete(combined);
        using(var locked=File.Open(lookup[0],FileMode.Open,FileAccess.Read,FileShare.None))
            Verify(Load(a,b));
        Check(original.SequenceEqual(File.ReadAllBytes(lookup[0])) && expectedTransit.SequenceEqual(File.ReadAllBytes(combined)),
            "a locked optional projection cannot invalidate a source or block a regional join");
        File.WriteAllBytes(lookup[0],original[..^1]);
        File.Delete(combined);
        Verify(Load(a,b));
        Check(original.SequenceEqual(File.ReadAllBytes(lookup[0])),"damaged projection regenerated from its pass");
        var d=Path.Combine(root,"routes.osm");
        File.WriteAllText(d,File.ReadAllText(c).Replace("</osm>",@"<relation id='1000'>
            <member type='node' ref='1' role='stop'/><member type='node' ref='2' role='stop'/>
            <member type='way' ref='51' role=''/><member type='way' ref='53' role=''/>
            <tag k='type' v='route'/><tag k='route' v='bus'/><tag k='ref' v='100'/></relation></osm>"));
        // The extra bus requires both passes of A. B also has the shared
        // stop 2, so only its way archive should remain unused.
        var bWays=Directory.GetFiles(folder,"region-v6-*-1.bin.gz").Except(aFiles).Single();
        World expanded;
        using(var locked=File.Open(bWays,FileMode.Open,FileAccess.Read,FileShare.None))
            expanded=Load(a,b,d);
        Check(expanded.Regions?.Length==3,"unrelated archives stay closed when adding a route");
        var extra=expanded.Transit.Lines.Single(l=>l.Id==1000);
        Check(!extra.MissingWays && !extra.MissingStops && expanded.Transit.Geometry.ContainsKey(51) &&
            expanded.Transit.Geometry.ContainsKey(90) && expanded.Transit.Geometry.ContainsKey(53),
            "a new region can request ways and stops omitted in earlier projections");
        var frame=Index(d)+MapImport.PreparedMapSuffix+WorldCache.Suffix;
        Check(WorldCache.Load(frame).Transit.Geometry.ContainsKey(53) && WorldCache.Load(frame,true).Transit==null &&
            Load(a,b,d).Transit.Lines.Length==2,"regional transport frame can be read separately or skipped");
        File.Delete(combined);
        Verify(Load(a,b));
        Check(expectedTransit.SequenceEqual(File.ReadAllBytes(combined)),
            "removing a region filters out its dependencies even in an expanded projection");
        Console.WriteLine("PASS regional transport projections, selective reads, new dependencies, corruption and removal.");
        var copy=Path.Combine(root,"overlap.osm");
        File.Copy(a,copy);
        var overlap=Load(a,copy,b);
        Verify(overlap);
        Check(overlap.Regions.Length==3 && overlap.Around(0,0,100).Count(p=>p.Name=="Oak Lodge")==1 &&
            RoutePlan.SearchStart(overlap,"Birch 25").Count()==1,"overlap emits a point once in nearby and text indexes");
        Verify(Load(a,b));
        Check(steps.Count==1,"warm regional point load: "+string.Join(" / ",steps));
        Check(Load(a).AllAddresses.Count()==2 && steps.Count==1,"disabled region disappears on warm return");
        var alias=Load(a,b,c);
        Check(RoutePlan.SearchStart(alias,"Rivière 17").Any() && !RoutePlan.SearchStart(Load(a,b),"Rivière 17").Any(),
            "a new street translation in the neighbouring extract is searchable only when enabled");
        var shifted=Load(b,a);
        Check(shifted.AllAddresses.Count()==3 && shifted.DiskAddresses.Longitude!=first.DiskAddresses.Longitude &&
            Math.Abs(shifted.Location.Geographic(shifted.AllAddresses.Single(p=>p.OsmId==11).X,0).Item2-0.0004)<1e-8,
            "reordered regions use the correct projection");
        // Corruption inside a point record can pass directory and length checks.
        var late=Load(a);
        var points=late.DiskPlaces.Parts.First(p=>p.All().Any(q=>q.Name=="Oak Lodge"));
        var oak=points.All().First(p=>p.Name=="Oak Lodge");
        var pointFile=points.FilePath;
        using(var locked=File.Open(pointFile,FileMode.Open,FileAccess.Read,FileShare.None))
            Check(!late.Around(oak.X,oak.Y,50).Any(p=>p.Name=="Oak Lodge"),"locked surroundings do not abort the trip");
        Check(!CacheReadGuard.Invalid(pointFile),"temporary access failure is not corruption");
        using(var locked=File.Open(pointFile,FileMode.Open,FileAccess.Read,FileShare.None)) {
            bool reported=false;
            try { Load(a); } catch(CacheBusyException) { reported=true; }
            Check(reported,"do not rebuild or overwrite a locked point store at startup");
        }
        late=Load(a);
        using(var file=File.OpenWrite(pointFile)) {
            file.Position=24; file.Write(BitConverter.GetBytes(long.MaxValue));
        }
        Check(!late.Around(oak.X,oak.Y,50).Any(p=>p.Name=="Oak Lodge") && CacheReadGuard.Invalid(pointFile),
            "a bad cell chain disables only that point file");
        var rebuilt=Load(a);
        Check(rebuilt.Around(oak.X,oak.Y,50).Any(p=>p.Name=="Oak Lodge") && !CacheReadGuard.Invalid(pointFile),
            "on the next load an invalid point file is replaced even if the size is unchanged");
        Verify(Load(a,b));
        Console.WriteLine("PASS locked and corrupt nearby places, recovery and regional reuse.");
        // Detect damaged data in a large prefetched stream. A failed reader
        // must release the producer and rebuild only this pass from its source.
        using(var large=new FileStream(damaged,FileMode.Create,FileAccess.Write)) large.SetLength(1048577);
        File.Delete(Index(a)+MapImport.PreparedMapSuffix+WorldCache.Suffix);
        var untouched=Index(b)+MapImport.PreparedMapSuffix+WorldCache.Suffix;
        var unchanged=File.GetLastWriteTimeUtc(untouched);
        var recovered=Load(a);
        Check(recovered.AllAddresses.Count()==2 && File.Exists(Index(a)+MapImport.PreparedMapSuffix+WorldCache.Suffix),
            "single region checkpoint repair");
        Verify(Load(a,b));
        Check(new FileInfo(damaged).Length<1048576 && File.Exists(untouched) && File.GetLastWriteTimeUtc(untouched)==unchanged,
            "failed compressed read replaced after retry without touching the healthy region");
        File.WriteAllBytes(use,new byte[45]);
        File.WriteAllBytes(first.DiskAddresses.Parts[0].FilePath,new byte[1]);
        Verify(Load(a,b));
        Check(File.ReadAllBytes(use).Length!=45 && !Directory.GetFiles(folder,"ad-cache-*").Any(),"recover a broken regional file and way decisions");
        File.WriteAllBytes(Index(a,b)+".transit-v1.bin",new byte[1]);
        Verify(Load(a,b));
        var orphan=Path.Combine(folder,"points-v1-"+new string('F',64)+".bin");
        File.WriteAllText(orphan,"unused");
        foreach(string file in saved.Keys.Append(orphan)) File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-40));
        GameData.RetireIndexes(Index(a,b));
        Check(!File.Exists(orphan) && saved.Keys.All(File.Exists),"retain shared point files while any selection uses them");
        Check(GameData.Clear(root,DataCategory.MapCache).Length==0 && !Directory.EnumerateFiles(folder).Any() &&
            File.Exists(a) && File.Exists(b),"manual cache cleanup removes all shared data without touching maps");
        Console.WriteLine("PASS regional address and landmark reuse, boundaries, aliases, cold and warm selection changes, repair and cleanup.");
    }
    static void CheckPreparedMap(string fixture) {
        CheckRegionalPoints(AppDomain.CurrentDomain.BaseDirectory);
        CheckRegionalRoads(AppDomain.CurrentDomain.BaseDirectory);
        string folder=AppDomain.CurrentDomain.BaseDirectory;
        Check(WorldCache.Workers(1,8000)==1 && WorldCache.Workers(16,512)==1 &&
            WorldCache.Workers(8,2048)==2 && WorldCache.Workers(16,8192)==4,"bounded worker policy");
        var serialPath=Path.Combine(folder,"serial.bin");
        var parallelPath=Path.Combine(folder,"parallel.bin");
        var report=new List<string>();
        foreach(var target in new[]{serialPath,parallelPath}) {
            var graph=new World {Start=new Spot(),Location=new MapLocation(0,0,111195)};
            var node=graph.Start;
            for(int i=1;i<=35;i++) {
                var next=new Spot {X=i*2200};
                Edge(graph,node,next,1000+i,1);
                node=next;
            }
            graph.Index();
            graph.Start=graph.JunctionData[17];
            graph.Places.Add(graph.Start);
            graph.Places.Add(graph.JunctionData[^1]);
            WorldCache.Save(target,graph,report.Add,target==serialPath ? 1 : 4);
            var restored=WorldCache.Load(target);
            Check(restored.Junctions.Count==36 && restored.Junctions.Sum(n=>n.Roads.Count)>=35,"reopen all pages");
            Check(restored.Start==restored.Junctions[17] && restored.Places[0]==restored.Start &&
                restored.Places[1]==restored.Junctions[^1],"header junction identities before and after the list");
        }
        Check(report.Any(x=>x.Contains("100 процентов")) &&
            File.ReadAllBytes(serialPath).SequenceEqual(File.ReadAllBytes(parallelPath)),"stable ordered block output");
        string source=Path.Combine(folder,"prepared-test.osm");
        string index=Path.Combine(folder,"prepared-addresses.bin");
        File.Copy(fixture,source);
        var before=MapImport.Load(new[]{source},double.NaN,0,_=>{},addressIndex:index);
        string archive=index+MapImport.PreparedMapSuffix;
        Check(File.Exists(archive),"initial import creates prepared data");
        File.Move(source,source+".bak");
        var readySteps=new List<string>();
        var ready=MapImport.Load(new[]{source},double.NaN,0,readySteps.Add,addressIndex:index);
        Check(readySteps.Count==1 && readySteps[0].Contains("готовую"),"warm map bypasses OSM replay");
        Check(ready.Junctions.Count==before.Junctions.Count && File.Exists(archive+WorldCache.Suffix),"ready graph works without source");
        Check(before.DiskAddresses.Latitude==ready.DiskAddresses.Latitude && before.DiskAddresses.Longitude==ready.DiskAddresses.Longitude &&
            before.DiskPlaces.Latitude==ready.DiskPlaces.Latitude && before.DiskPlaces.Longitude==ready.DiskPlaces.Longitude,
            "fresh and reopened stores use the same origin");
        var types=index+".places-v1.bin"+PlaceSearchIndex.Suffix;
        File.WriteAllBytes(types,new byte[4]);
        File.WriteAllBytes(index+TextSearchIndex.Suffix,new byte[2]);
        readySteps.Clear();
        var repaired=MapImport.Load(new[]{source},double.NaN,0,readySteps.Add,addressIndex:index,spoolThreshold:0);
        Check(repaired.PlaceSearch!=null && repaired.AddressSearch!=null && readySteps.Count==1 &&
            RoutePlan.SearchStart(repaired,"Финишная улица 1").Any(),"repair secondary indexes without OSM or road replay");
        File.Delete(index);
        var after=MapImport.Load(new[]{source},double.NaN,0,_=>{},addressIndex:index);
        Check(after.Junctions.Count==before.Junctions.Count &&
            after.Junctions.Sum(point=>point.Roads.Count)==before.Junctions.Sum(point=>point.Roads.Count),
            "prepared data reproduces the road graph without access to OSM");
        Check(after.Junctions.SelectMany(point=>point.Roads).Sum(road=>road.Turns==null ? 0 : road.Turns.Count)==
            before.Junctions.SelectMany(point=>point.Roads).Sum(road=>road.Turns==null ? 0 : road.Turns.Count),
            "prepared data preserves turn restrictions");
        var finish=RoutePlan.SearchStart(after,"Финишная улица 1").First();
        var originalFinish=RoutePlan.SearchStart(before,"Финишная улица 1").First();
        Check(finish.X==originalFinish.X && finish.Y==originalFinish.Y,"prepared data rebuilds the address index");
        var drive=new Drive(after);
        Check(RoutePlan.Build(after,drive.Lane,drive.Offset,finish)!=null,"route works from prepared data");
        File.Move(source+".bak",source);
        File.WriteAllText(archive,"broken archive");
        File.WriteAllText(archive+WorldCache.Suffix,"broken snapshot");
        var fallback=MapImport.Load(new[]{source},double.NaN,0,_=>{},addressIndex:index);
        Check(fallback.Junctions.Count==before.Junctions.Count && !File.Exists(archive),"broken cache falls back to OSM");
        string west=Path.Combine(folder,"prepared-west.osm"),east=Path.Combine(folder,"prepared-east.osm");
        File.WriteAllText(west,@"<osm version='0.6'><node id='101' lat='0' lon='0'/><node id='102' lat='0' lon='0.001'/>
            <way id='501'><nd ref='101'/><nd ref='102'/><tag k='highway' v='residential'/></way></osm>");
        File.WriteAllText(east,@"<osm version='0.6'><node id='102' lat='0' lon='0.001'/><node id='103' lat='0' lon='0.002'/>
            <way id='502'><nd ref='102'/><nd ref='103'/><tag k='highway' v='residential'/></way></osm>");
        var adjacent=new[]{west,east};
        string borderIndex=Path.Combine(folder,"prepared-border.bin");
        MapImport.Load(new[]{west},0,0,_=>{},addressIndex:Path.Combine(folder,"west-only.bin"));
        var regionalSteps=new List<string>();
        MapImport.Load(adjacent,0,0,regionalSteps.Add,addressIndex:borderIndex,spoolThreshold:0);
        Check(regionalSteps.Count(step=>step.Contains("кеш региона") && step.Contains("prepared-west"))==3,
            "changing the selection reuses all three independent region passes");
        Check(!File.Exists(borderIndex+MapImport.PreparedMapSuffix),"no duplicate selection archive");
        string third=Path.Combine(folder,"prepared-third.osm");
        File.WriteAllText(third,@"<osm version='0.6'><node id='103' lat='0' lon='0.002'/><node id='104' lat='0' lon='0.003'/>
            <way id='503'><nd ref='103'/><nd ref='104'/><tag k='highway' v='residential'/></way></osm>");
        var triple=new[]{west,east,third};
        var knownLayers=Directory.GetFiles(folder,"ways-v3-*.bin.gz");
        string longFolder=Directory.CreateDirectory(Path.Combine(folder,new string('x',Math.Max(1,160-folder.Length)))).FullName;
        string longIndex=AddressStore.CachePath(longFolder,adjacent,null);
        MapImport.Load(adjacent,0,0,_=>{},addressIndex:longIndex,spoolThreshold:0);
        Check(File.Exists(longIndex+MapImport.PreparedMapSuffix+WorldCache.Suffix) &&
            Directory.GetFiles(Path.GetDirectoryName(longIndex),"region-v6-*.bin.gz").Length==6,"long cache paths retain all stages");
        var existing=Directory.GetFiles(folder,"region-v6-*.bin.gz");
        regionalSteps.Clear();
        var expanded=MapImport.Load(triple,0,0,regionalSteps.Add,addressIndex:Path.Combine(folder,"three.bin"));
        Check(regionalSteps.Count(step=>step.Contains("кеш региона"))==6 && expanded.Junctions.Count==4,
            "adding C reuses six A+B passes");
        Check(regionalSteps.Count(step=>step.Contains("дорожный слой"))==2,"A+B road attributes are reused");
        string thirdLayer=Directory.GetFiles(folder,"ways-v3-*.bin.gz").Except(knownLayers).Single();
        var added=Directory.GetFiles(folder,"region-v6-*.bin.gz").Except(existing).ToArray();
        Check(added.Length==3,"only C generates regional files");
        var damaged=added.Single(f=>f.EndsWith("-1.bin.gz"));
        File.WriteAllText(damaged,"broken");
        regionalSteps.Clear();
        var fixedWorld=MapImport.Load(triple,0,0,regionalSteps.Add,addressIndex:Path.Combine(folder,"fixed.bin"));
        Check(new FileInfo(damaged).Length>6 && fixedWorld.Junctions.Count==4 &&
            regionalSteps.Any(step=>step.Contains("Восстанавливаю")),"repair individual region checkpoint");
        var across=RoutePlan.Build(fixedWorld,fixedWorld.Junctions.OrderBy(x=>x.X).First().Roads.Single(),0,
            fixedWorld.Junctions.OrderBy(x=>x.X).Last());
        Check(across!=null && across.Roads.Select(x=>x.WayId).Distinct().SequenceEqual(new long[]{501,502,503}),
            "repaired three-region route");
        File.WriteAllText(thirdLayer,"damaged");
        regionalSteps.Clear();
        var reversed=MapImport.Load(triple.Reverse().ToArray(),0,0,regionalSteps.Add,addressIndex:Path.Combine(folder,"reversed.bin"));
        var rebuilt=RoutePlan.Build(reversed,reversed.Junctions.OrderBy(x=>x.X).First().Roads.Single(),0,
            reversed.Junctions.OrderBy(x=>x.X).Last());
        Check(rebuilt!=null && rebuilt.Roads.Select(x=>x.WayId).SequenceEqual(across.Roads.Select(x=>x.WayId)) &&
            regionalSteps.Any(step=>step.Contains("Восстанавливаю")) && new FileInfo(thirdLayer).Length>7,
            "damaged layer repaired and file order remapped");
        string restricted=Path.Combine(folder,"west-rule.osm");
        File.WriteAllText(restricted,File.ReadAllText(west).Replace("</osm>",@"<relation id='1111'>
            <member type='way' ref='501' role='from'/><member type='node' ref='102' role='via'/>
            <member type='way' ref='502' role='to'/><tag k='type' v='restriction'/>
            <tag k='restriction' v='no_straight_on'/></relation></osm>"));
        regionalSteps.Clear();
        var limited=MapImport.Load(new[]{restricted,east},0,0,regionalSteps.Add,addressIndex:Path.Combine(folder,"limited.bin"));
        var inbound=limited.Junctions.OrderBy(x=>x.X).First().Roads.Single();
        var outbound=inbound.To.Roads.Single(edge=>edge.WayId==502);
        Check(regionalSteps.Count(step=>step.Contains("дорожный слой"))==1 &&
            TurnState.Empty.Advance(inbound,outbound)==null,"cross-region restriction applied to reused layer");
        string viaWay=Path.Combine(folder,"via-way.osm");
        File.WriteAllText(viaWay,File.ReadAllText(west).Replace("</osm>",@"<relation id='1112'>
            <member type='way' ref='501' role='from'/><member type='way' ref='502' role='via'/>
            <member type='way' ref='503' role='to'/><tag k='type' v='restriction'/>
            <tag k='restriction' v='no_straight_on'/></relation></osm>"));
        for(int i=0;i<2;i++) {
            var viaMap=MapImport.Load(new[]{viaWay,east,third},0,0,_=>{},addressIndex:Path.Combine(folder,"via-index.bin"));
            var firstWay=viaMap.Junctions.OrderBy(x=>x.X).First().Roads.Single();
            var middleWay=firstWay.To.Roads.Single(edge=>edge.WayId==502);
            var finalWay=middleWay.To.Roads.Single(edge=>edge.WayId==503);
            var started=TurnState.Empty.Advance(firstWay,middleWay);
            Check(started!=null && started.Advance(middleWay,finalWay)==null,"three-region via-way turn restriction");
        }
        Console.WriteLine("PASS regional road layers, reuse, reordering, corruption recovery and cross-region restrictions.");
        File.Move(west,west+".bak"); File.Move(east,east+".bak");
        var border=MapImport.Load(adjacent,0,0,_=>{},addressIndex:borderIndex);
        var start=border.Junctions.OrderBy(point=>point.X).First().Roads.Single();
        var end=border.Junctions.OrderBy(point=>point.X).Last();
        var route=RoutePlan.Build(border,start,0,end);
        Check(route!=null && route.Roads.Select(road=>road.WayId).Distinct().SequenceEqual(new long[]{501,502}),
            "prepared data connects adjacent map files");
        var spatial=new World {Start=new Spot(),Location=new MapLocation(0,0,111195)};
        var spatialRoad=Edge(spatial,spatial.Start,new Spot {Y=100},221,1);
        spatial.Barriers.Add(new GeoPoint {X=5,Y=-10},new GeoPoint {X=5,Y=10},0);
        spatial.Tracks.Add(TrackKind.Tram,-10,20,10,20);
        spatial.Acoustics.AddArea(new GeoPoint[]{new GeoPoint {X=-20,Y=-20},new GeoPoint {X=20,Y=-20},
            new GeoPoint {X=20,Y=20},new GeoPoint {X=-20,Y=20},new GeoPoint {X=-20,Y=-20}},Surrounding.Woodland,false);
        spatial.Index();
        string spatialPath=Path.Combine(folder,"spatial");
        double barrier=spatial.Barriers.Limit(0,0,10,0,0);
        spatial.UseSpatialDisk(spatialPath,true);
        WorldCache.Save(spatialPath+WorldCache.Suffix,spatial);
        var reopened=WorldCache.Load(spatialPath+WorldCache.Suffix);
        reopened.UseSpatialDisk(spatialPath,false);
        double tx,ty;
        Check(Math.Abs(reopened.Barriers.Limit(0,0,10,0,0)-barrier)<0.00001 &&
            reopened.Tracks.Nearest(TrackKind.Tram,0,0,30,out tx,out ty) && Math.Abs(ty-20)<0.001 &&
            reopened.Acoustics.Here(0,0,false)==Surrounding.Woodland &&
            reopened.RoadsNear(0,30,50).Any(node=>node.Roads.Any(edge=>edge.WayId==spatialRoad.WayId)),
            "disk spatial caches preserve barriers, rail audio, ambience and navigation approach indexes");
        var coldSpatial=WorldCache.Load(spatialPath+WorldCache.Suffix);
        coldSpatial.UseSpatialDisk(spatialPath,false);
        using(var locked=File.Open(spatialPath+".roads-v1.bin",FileMode.Open,FileAccess.Read,FileShare.None)) {
            Check(!coldSpatial.RoadsNear(0,30,50).Any(),"locked index never returns the entire road network");
            var duringLock=WorldCache.Load(spatialPath+WorldCache.Suffix);
            duringLock.UseSpatialDisk(spatialPath,false);
            Check(!duringLock.RoadsNear(0,30,50).Any(),"a sharing violation during startup must not trigger a complete rebuild");
            new RoadAcoustics().Sample(coldSpatial,spatialRoad,0,30);
        }
        string acousticFile=spatialPath+".acoustic-v1.bin";
        using(var file=File.Open(acousticFile,FileMode.Open,FileAccess.ReadWrite))
        using(var reader=new BinaryReader(file)) {
            file.Position=4;
            file.Position=reader.ReadInt64();
            while(file.Position<file.Length) {
                var cell=reader.ReadInt64(); var offset=reader.ReadInt64();
                if(cell!=World.GridKey(0,0)) continue;
                file.Position=offset+3; file.WriteByte(128); break;
            }
        }
        int beforeRevision=CacheReadGuard.Revision;
        Check(coldSpatial.Acoustics.Here(0,0,false)==Surrounding.Countryside &&
            CacheReadGuard.Invalid(acousticFile) && CacheReadGuard.Revision!=beforeRevision,
            "lazy corrupt acoustic cell uses a safe default and requests reopening");
        bool refused=false;
        try { coldSpatial.UseSpatialDisk(spatialPath,false); } catch(InvalidDataException) { refused=true; }
        Check(refused,"marked acoustic file is not reopened");
        var rebuiltAudio=new AcousticMap();
        rebuiltAudio.AddArea(new GeoPoint[]{new GeoPoint {X=-20,Y=-20},new GeoPoint {X=20,Y=-20},
            new GeoPoint {X=20,Y=20},new GeoPoint {X=-20,Y=20},new GeoPoint {X=-20,Y=-20}},Surrounding.Woodland,false);
        rebuiltAudio.UseDisk(acousticFile,true);
        Check(!CacheReadGuard.Invalid(acousticFile) && rebuiltAudio.Here(0,0,false)==Surrounding.Woodland,
            "replacement clears damaged marker and restores audio");
        Console.WriteLine("PASS spatial cache read failures and repair.");
        foreach(bool sorted in new[]{false,true}) {
            string first=null;
            foreach(int cap in new[]{5000,17}) {
                string output=Path.Combine(folder,"spill-"+sorted+cap);
                Comparison<long> order=sorted ? (Comparison<long>)((a,b)=>a.CompareTo(b)) : null;
                using(var builder=new IndexBuilder<long>(output,StringComparer.Ordinal,
                    (w,v)=>w.Write(v),reader=>reader.ReadInt64(),order,cap)) {
                    for(int n=0;n<3021;n++) builder.Add(n%3==0 ? new string('ё',100) : "common",(n*173L)%419);
                    builder.Save(123,8);
                }
                if(first==null) first=output;
                else Check(File.ReadAllBytes(first).SequenceEqual(File.ReadAllBytes(output)),"spill merge equals in-memory index");
            }
        }
        string split=Path.Combine(folder,"split-progress.bin");
        using(var store=new AddressStore(split,regional:true)) {
            var indexed=new World {DiskAddresses=store};
            var scan=new List<int>();
            foreach(int count in new[]{5,40,7}) {
                for(int i=0;i<count;i++) store.Add(new Spot {Address="London Street "+count+" "+i});
                store.EndRegion(0,0);
            }
            store.Complete(0,0,indexed);
            TextSearchIndex.Open(split+TextSearchIndex.Suffix,store,indexed,scan.Add);
            Check(store.Parts.Count==3 && scan.Count>3 && scan.First()==0 && scan.Last()==100 &&
                scan.SequenceEqual(scan.Distinct().OrderBy(n=>n)),"single monotonic scan across three regional parts");
            scan.Clear();
            TextSearchIndex.Open(split+TextSearchIndex.Suffix,store,indexed,scan.Add);
            Check(scan.Count==0,"warm regional search does not start a new scan");
        }
        string searchPath=Path.Combine(folder,"search-multiple.bin");
        using(var store=new AddressStore(searchPath)) {
            var memory=new World();
            for(int i=0;i<301;i++) {
                var item=new Spot {X=i%11,Y=i%7,Address=(i%3==0 ? "Старая" : "Новая")+" "+
                    (i%5==0 ? "Северная" : "Южная")+" "+i};
                memory.AddAddress(item); store.Add(item);
            }
            store.Complete(0,0);
            var indexed=new World {DiskAddresses=store};
            indexed.AddressSearch=TextSearchIndex.Open(searchPath+TextSearchIndex.Suffix,store,indexed);
            using(var file=File.OpenWrite(searchPath+TextSearchIndex.Suffix)) {
                file.Position=4; file.Write(new byte[4],0,4);
            }
            indexed.AddressSearch=TextSearchIndex.Open(searchPath+TextSearchIndex.Suffix,store,indexed);
            var expected=memory.Addresses.Where(x=>x.Address.StartsWith("Новая Южная"))
                .OrderBy(x=>x.X*x.X+x.Y*x.Y).Select(x=>x.Address).ToArray();
            Check(indexed.AddressSearch.Candidates(new[]{"новая","южная"}).Count()==expected.Length,
                "multi-word postings intersect before reading addresses");
            Check(RoutePlan.SearchStart(indexed,"Новая Южная").Select(x=>x.Address).SequenceEqual(expected.Take(70)) &&
                RoutePlan.Search(indexed,"Новая Южная",0,0).Select(x=>x.Address).SequenceEqual(expected.Take(35)),
                "bounded search preserves distance and stable tie order");
        }
        string placePath=Path.Combine(folder,"places-test.bin");
        using(var places=new AddressStore(placePath)) {
            var shop=new Spot {X=10,Y=20,IndexKinds=1,Name="Пятёрочка",Tags=new Dictionary<string,string>{{"brand:wikidata","Q1768969"},{"shop","supermarket"}}};
            places.Add(shop);
            places.Add(new Spot {X=10,Y=12,IndexKinds=1,Name="School",Tags=new Dictionary<string,string>{{"amenity","school"}}});
            places.Add(new Spot {X=10,Y=14,IndexKinds=1,Name="Airfield",Tags=new Dictionary<string,string>{{"aeroway","aerodrome"}}});
            places.Add(new Spot {X=10,Y=30,IndexKinds=4,Entrance=true});
            places.Complete(0,0);
            var combined=new World { DiskPlaces=places };
            var lookup=PlaceSearchIndex.Open(placePath+PlaceSearchIndex.Suffix,places,combined);
            string namesPath=placePath+TextSearchIndex.NameSuffix;
            Check(File.Exists(namesPath),"one scan builds categories and names");
            var baseline=File.ReadAllBytes(namesPath);
            File.Delete(namesPath);
            var namesIndex=TextSearchIndex.Open(namesPath,places,combined);
            Check(baseline.SequenceEqual(File.ReadAllBytes(namesPath)) &&
                namesIndex.Candidates(new[]{"пят"}).Single().Name==shop.Name &&
                !namesIndex.Candidates(new[]{"air"}).Any(p=>p.Entrance),
                "combined scan matches standalone names, no stale tags or names");
            File.SetLastWriteTimeUtc(namesPath,DateTime.UtcNow.AddDays(-1));
            var nameStamp=File.GetLastWriteTimeUtc(namesPath);
            using(var file=File.OpenWrite(placePath+PlaceSearchIndex.Suffix)) {
                file.Position=4; file.Write(new byte[4],0,4);
            }
            lookup=PlaceSearchIndex.Open(placePath+PlaceSearchIndex.Suffix,places,combined);
            Check(nameStamp==File.GetLastWriteTimeUtc(namesPath),"recover category index without rewriting names");
            Check(lookup.Near(new[]{"government-job"},0,0,50).Any(p=>p.Name=="School") &&
                lookup.Near(new[]{"aerodrome"},0,0,50).Single().Name=="Airfield","government and airport secondary index");
            Check(lookup.Near(new[]{"brand-id:Q1768969"},0,0,50).Single().Name==shop.Name &&
                lookup.Near(new[]{"entrance"},0,0,50).Single().Entrance &&
                !lookup.Near(new[]{"brand-id:Q1768969"},0,0,5).Any(),"disk app index retains tags and entrance points and filters the search radius");
        }
        Console.WriteLine("PASS prepared OSM cache, source-free replay, independent regions, disk spatial data, app indexes and recovery.");
    }

    static void CheckDriverProfiles(string catalog) {
        Check(File.ReadAllLines(catalog).Select(line=>line.Split('\t')[0]).Distinct().Count()==196,
            "citizenship catalog contains 196 distinct countries");
        string root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"drivers")).FullName;
        var world=new World {Location=new MapLocation(50,30,70000)};
        var first=new Spot {X=10,Y=1,Address="Общая улица 1",Tags=new Dictionary<string,string>{{"addr:country","BY"}}};
        var second=new Spot {X=120,Y=1,Address="Общая улица 1",Tags=new Dictionary<string,string>{{"addr:country","PL"}}};
        var border=new[]{new GeoPoint {X=-5,Y=-5},new GeoPoint {X=50,Y=-5},
            new GeoPoint {X=50,Y=5},new GeoPoint {X=-5,Y=5},new GeoPoint {X=-5,Y=-5}};
        world.Administration.Add(new AdministrativeArea("Беларусь",2,new[]{border},new GeoPoint[0][],"BY"));
        Check(!DriverProfiles.InCountry(world,new Spot {X=10,Tags=new Dictionary<string,string>{{"addr:country","PL"}}},"PL"),
            "mapped border takes precedence over conflicting address metadata");
        world.Addresses.AddRange(new[]{first,second});
        world.Start=new Spot();
        MapImport.Connect(world.Start,new Spot {X=140}, "Общая улица","asphalt",0);
        world.JunctionData.Add(world.Start);
        world.JunctionData.Add(world.Start.Roads[0].To);
        world.Index();
        var profiles=DriverProfiles.Load(root);
        var anna=profiles.Add("Анна","Женский","BY");
        profiles.Save(root);
        profiles=DriverProfiles.Load(root);
        Check(profiles.Version==1 && profiles.Active.Id==anna.Id && profiles.Active.Base==null &&
            profiles.Active.Surname==null && profiles.Active.FullName=="Анна","legacy profile without a surname still displays its name");
        foreach(var address in new[]{first,second}) {
            if(address==second) profiles.Add("Иван","Мужской","PL","Козлов");
            var driver=profiles.Active;
            Check(RoutePlan.SearchStart(world,"Общая 1",p=>DriverProfiles.InCountry(world,p,driver.Country)).Single()==address,
                "address search is filtered by citizenship");
            var coords=world.Location.Geographic(address.X,address.Y);
            driver.Base=new DriverBase {Address=address.Address,Latitude=coords.Item1,Longitude=coords.Item2};
            driver.Started=address==first;
            profiles.Save(root);
        }
        profiles=DriverProfiles.Load(root);
        Check(profiles.Drivers.Count==2 && profiles.Active.Name=="Иван" && profiles.Active.Surname=="Козлов" &&
            profiles.Active.FullName=="Иван Козлов" && !profiles.Active.Started &&
            DriverProfiles.FindBase(world,profiles.Active)==second,"second character and base survive restart");
        Check(profiles.ActiveFirst()[0]==profiles.Active,"active driver first");
        profiles.ActiveId=anna.Id;
        profiles.Active.Name="Анна Водитель";
        profiles.Save(root);
        profiles=DriverProfiles.Load(root);
        var baseAddress=DriverProfiles.FindBase(world,profiles.Active);
        Check(profiles.Active.Id==anna.Id && profiles.Active.Started && baseAddress==first &&
            RoutePlan.StartAt(world,baseAddress)!=null,"first driver keeps identity and can spawn at their own base");
        Check(GameWindow.HomeAddress(world,profiles.Active,null)==first,"navigator resolves permanent home");
        world.Addresses.Remove(first); world.Index();
        Check(DriverProfiles.FindBase(world,profiles.Active)==null && profiles.Active.Base!=null,
            "unavailable map does not erase the base");
        bool failed=false;
        try { profiles.RemoveDriver(profiles.Active,Path.Combine(root,"not-a-directory","missing")); } catch(IOException) { failed=true; }
        Check(failed && profiles.Active.Id==anna.Id && profiles.Drivers.Count==2,"failed deletion rolls back");
        profiles.RemoveDriver(profiles.Active,root);
        profiles=DriverProfiles.Load(root);
        Check(profiles.Active.Name=="Иван" && profiles.Drivers.Count==1,"active driver removed and next selected");
        profiles.RemoveDriver(profiles.Active,root);
        Check(DriverProfiles.Load(root).Drivers.Count==0 && profiles.Active==null,"remove last character");
        Console.WriteLine("PASS driver persistence, independent bases, citizenship and missing map.");
    }

    static int? FinishCitizenship(DriverProfile driver,string country,CitizenshipBank bank,int correct,DateTimeOffset now,Action save) {
        int? result=null;
        var active=CitizenshipExam.Record(driver,country).Active;
        for(int i=active.Answers.Length;i<CitizenshipBank.QuestionCount;i++) {
            var question=bank.Question(active,i);
            int chosen=i<correct ? question.Correct : (question.Correct+1)%4;
            int displayed=Array.IndexOf(active.OptionOrders[i],chosen);
            result=CitizenshipExam.Answer(driver,country,bank,i,displayed,now,save);
            if(i<9) Check(!result.HasValue,"no score is given before the last question");
        }
        return result;
    }
    static void CheckCitizenship(string game) {
        var bank=CitizenshipBank.Load(game);
        var money=GameCurrencies.Load(game);
        var countries=PhoneData.Countries(game);
        Check(countries.Length==196 && countries.All(country=>bank.Questions(country.Key).Length==10 &&
            bank.Questions(country.Key).All(q=>q.Options.Length==4 && q.Options.Distinct().Count()==4 && q.Correct>=0 && q.Correct<4)), "complete bank for 196 countries");
        using(var screen=new ChoiceScreen("Вопрос 1 из 10. Тест?",new object[]{"Первый","Второй","Третий","Четвёртый"})) {
            var list=(MenuListBox)screen.ActiveControl;
            Check(list.Items.Count==5 && list.SelectedIndex==0 && list.Items[0].ToString().StartsWith("Вопрос 1"),"question is initial accessible list item");
            list.SelectedIndex=2;
            screen.UpdateQuestion("Вопрос 2 из 10. Следующий?",new object[]{"А","Б","В","Г"});
            Check(list.Items.Count==5 && list.SelectedIndex==0 && list.Items[0].ToString().StartsWith("Вопрос 2") &&
                list.Items[4].ToString()=="Г","next question refreshes in the same native list");
        }
        Check(bank.Questions("IT").SequenceEqual(bank.Questions("VA")) &&
            bank.Questions("IT").Count(q=>q.Text.Contains("Ватикан"))>=3,"shared Italian and Vatican exam");
        string root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"citizenship")).FullName;
        var profiles=new DriverProfiles();
        var driver=profiles.Add("Анна","Женский","US");
        var now=new DateTimeOffset(2026,12,26,12,0,0,TimeSpan.Zero);
        Action save=()=>profiles.Save(root);
        driver.GovApps["IT"]=new TaxiAccount {Registered=true,Reputation=20000};
        Check(CitizenshipExam.Start(driver,"IT",bank,money,new Random(4),save)!=null,"residence required before first attempt");
        Check(CountryAccess.Effective(driver,"IT").Status==CountryStatus.Guest && CountryAccess.Apply(driver,"IT",CountryStatus.Work) &&
            CountryAccess.Apply(driver,"IT",CountryStatus.Residence),"status hierarchy");
        driver.GovApps["IT"].Reputation=2999;
        Check(CitizenshipExam.Start(driver,"VA",bank,money,new Random(4),save)!=null && CitizenshipExam.Record(driver,"IT")==null,
            "rank six applies to both Italy and Vatican");
        driver.GovApps["IT"].Reputation=20000;
        driver.SkillLevels[SkillKind.Bureaucracy.ToString()]=5;
        money.Credit(driver,"EUR",money.RequiredMinor(80000,"EUR","USD"));
        var initial=money.Balance(driver,"EUR");
        Check(CitizenshipExam.Fee(driver,"VA",money)==0,"first exam is free");
        Check(CitizenshipExam.Start(driver,"VA",bank,money,new Random(4),save)==null,"start shared exam");
        var first=CitizenshipExam.Record(driver,"IT").Active;
        Check(bank.Valid("IT",first) && first.QuestionIds.Distinct().Count()==10 &&
            first.OptionOrders.All(order=>order.Distinct().Count()==4) && money.Balance(driver,"EUR")==initial,"randomized first attempt without payment");
        Check(!CountryAccess.GrantCitizenship(driver,"IT",bank),"partial exam cannot grant citizenship");
        int firstAnswer=Array.IndexOf(first.OptionOrders[0],bank.Question(first,0).Correct);
        try {
            CitizenshipExam.Answer(driver,"IT",bank,0,firstAnswer,now,()=>{throw new IOException("test");});
            throw new Exception("answer save error was swallowed");
        } catch(IOException) {}
        Check(CitizenshipExam.Record(driver,"IT").Active.Answers.Length==0,"answer rollback");
        Check(!CitizenshipExam.Answer(driver,"IT",bank,0,firstAnswer,now,save).HasValue,"first answer saved");
        profiles=DriverProfiles.Load(root); driver=profiles.Active;
        var restored=CitizenshipExam.Record(driver,"VA");
        Check(restored.Active.Answers.Length==1 && restored.Active.QuestionIds.SequenceEqual(first.QuestionIds) &&
            restored.Active.OptionOrders.SelectMany(x=>x).SequenceEqual(first.OptionOrders.SelectMany(x=>x)),"restart preserves exact exam and answer order");
        Check(CitizenshipExam.Start(driver,"IT",bank,money,new Random(999),save)==null && CitizenshipExam.Record(driver,"IT").Attempts==1 &&
            money.Balance(driver,"EUR")==initial,"resume cannot reroll or charge twice");
        Check(FinishCitizenship(driver,"IT",bank,6,now,save)==6 && CountryAccess.Effective(driver,"IT").Status==CountryStatus.Residence &&
            CitizenshipExam.Record(driver,"IT").Active==null && CitizenshipExam.Record(driver,"IT").LastScore==6,"six answers fail without granting status");
        var fee=money.RequiredMinor(40000,"EUR","USD");
        Check(CitizenshipExam.Fee(driver,"VA",money)==fee,"repeat fee is fixed USD equivalent without skills or country multiplier");
        var balance=money.Balance(driver,"EUR");
        Check(money.Debit(driver,"EUR",balance),"empty wallet for insufficient-funds regression");
        Check(CitizenshipExam.Start(driver,"IT",bank,money,new Random(5),save)!=null && CitizenshipExam.Record(driver,"IT").Attempts==1,
            "insufficient funds do not start or consume an attempt");
        money.Credit(driver,"EUR",balance);
        try {
            CitizenshipExam.Start(driver,"IT",bank,money,new Random(5),()=>{throw new IOException("test");});
            throw new Exception("payment save error was swallowed");
        } catch(IOException) {}
        Check(money.Balance(driver,"EUR")==balance && CitizenshipExam.Record(driver,"IT").Attempts==1,"failed save refunds fee and restores attempt");
        Check(CitizenshipExam.Start(driver,"IT",bank,money,new Random(5),save)==null &&
            CitizenshipExam.Record(driver,"VA").Attempts==2 && money.Balance(driver,"EUR")==balance-fee,"second attempt charges once");
        Check(!CitizenshipExam.Record(driver,"IT").Active.QuestionIds.SequenceEqual(first.QuestionIds),"new attempt independently randomizes");
        for(int i=0;i<9;i++) {
            var active=CitizenshipExam.Record(driver,"IT").Active;
            var question=bank.Question(active,i);
            Check(!CitizenshipExam.Answer(driver,"IT",bank,i,Array.IndexOf(active.OptionOrders[i],i<7 ? question.Correct : (question.Correct+1)%4),now,save).HasValue,"answer saved");
        }
        var final=CitizenshipExam.Record(driver,"IT").Active;
        int lastAnswer=Array.IndexOf(final.OptionOrders[9],(bank.Question(final,9).Correct+1)%4);
        int mailCount=driver.Mailbox.Count;
        try {
            CitizenshipExam.Answer(driver,"IT",bank,9,lastAnswer,now,()=>{throw new IOException("test");});
            throw new Exception("completion save error was swallowed");
        } catch(IOException) {}
        Check(CountryAccess.Effective(driver,"VA").Status==CountryStatus.Residence && CitizenshipExam.Record(driver,"IT").Active.Answers.Length==9 &&
            driver.Mailbox.Count==mailCount,"failed final save rolls back status, result and letter");
        Check(CitizenshipExam.Answer(driver,"VA",bank,9,lastAnswer,now,save)==7,"exact threshold succeeds");
        profiles=DriverProfiles.Load(root); driver=profiles.Active;
        Check(CountryAccess.Effective(driver,"VA").Status==CountryStatus.Citizen &&
            CountryAccess.Effective(driver,"IT").Status==CountryStatus.Citizen &&
            driver.PrimaryCitizenship=="US" && driver.Country=="US" && Government.Level(driver,"VA")==10 &&
            CitizenshipExam.Record(driver,"IT").LastScore==7 && CitizenshipExam.Record(driver,"IT").Active==null &&
            driver.Mailbox.Count==mailCount+1,"successful grant, result and mail persist; primary citizenship stays fixed");
        Check(CitizenshipExam.Start(driver,"IT",bank,money,new Random(6),save)!=null &&
            money.Balance(driver,"EUR")==balance-fee,"citizens cannot be charged again");
        Check(CitizenshipExam.Record(driver,"FR")==null && CitizenshipExam.Fee(driver,"FR",money)==0,"attempts are independent across countries");
        var other=profiles.Add("Олег","Мужской","US");
        Check(CitizenshipExam.Record(other,"IT")==null && CitizenshipExam.Fee(other,"IT",money)==0,"attempts are independent for each character");
        Console.WriteLine("PASS 196 citizenship exams, shared Italy/Vatican, eligibility, persistence, payments, rollback, threshold and citizenship grant.");
    }
    static void CheckCountryAccess(string table) {
        CountryAccess.Load(table);
        string root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"country-access")).FullName;
        var profiles=DriverProfiles.Load(root);
        var driver=profiles.Add("Водитель","Мужской","PL");
        Check(CountryAccess.Effective(driver,"DE").Status==CountryStatus.Work,"EU work right includes entry");
        Check(CountryAccess.Effective(driver,"BR").Status==CountryStatus.None,"uncovered country starts without status");
        Check(CountryAccess.Apply(driver,"BY",CountryStatus.Guest) &&
            !CountryAccess.Apply(driver,"BY",CountryStatus.Residence),"applications preserve hierarchy");
        driver.GovApps["BY"]=new TaxiAccount {Registered=true};
        Check(CountryAccess.Apply(driver,"BY",CountryStatus.Work),"work qualification");
        Check(!CountryAccess.Apply(driver,"BY",CountryStatus.Residence),"residence requires rank four");
        driver.GovApps["BY"].Reputation=700;
        Check(CountryAccess.Apply(driver,"BY",CountryStatus.Residence),"residency qualification");
        Check(!CountryAccess.Apply(driver,"BY",CountryStatus.Citizen),"citizenship requires rank six");
        driver.GovApps["BY"].Reputation=20000;
        Check(Government.Level(driver,"BY")==6,"non-citizen rank capped");
        Check(!CountryAccess.Apply(driver,"BY",CountryStatus.Citizen) &&
            !CountryAccess.GrantPermit(driver,"BY",CountryStatus.Citizen,"Непосредственное заявление"),"citizenship requires passed exam");
        var citizenship=CitizenshipBank.Load(Path.GetDirectoryName(table));
        var bank=GameCurrencies.Load(Path.GetDirectoryName(table));
        Check(CitizenshipExam.Start(driver,"BY",citizenship,bank,new Random(1),()=>profiles.Save(root))==null,"first exam starts free");
        var now=new DateTimeOffset(2026,12,26,12,0,0,TimeSpan.Zero);
        Check(FinishCitizenship(driver,"BY",citizenship,7,now,()=>profiles.Save(root))==7 &&
            Government.Level(driver,"BY")==10,"passing exam grants citizenship and uncaps accumulated reputation");
        profiles.Save(root);
        driver=DriverProfiles.Load(root).Active;
        Check(driver.Country=="PL" && CountryAccess.Effective(driver,"BY").Status==CountryStatus.Citizen &&
            CountryAccess.Effective(driver,"DE").Status==CountryStatus.Work &&
            CountryAccess.Effective(driver,"KZ").Status==CountryStatus.Work &&
            CountryAccess.Effective(driver,"RU").Basis=="Евразийский экономический союз",
            "passports combine across agreements without changing original nationality or adding a bilateral override");
        Check(CountryAccess.Effective(new DriverProfile{Country="IN"},"GB").Status==CountryStatus.None &&
            CountryAccess.Effective(new DriverProfile{Country="VU"},"FR").Status==CountryStatus.None,
            "no Commonwealth-wide or revoked visa rights");
        var bloc=new DriverProfile {Country="PE"};
        Check(CountryAccess.Effective(bloc,"EC").Status==CountryStatus.Work,"agreement grants work automatically");

        var map=new World {Location=new MapLocation(0,0,111195)};
        var start=new Spot {X=0};
        var end=new Spot {X=100};
        MapImport.Connect(start,end,"Border road","asphalt",0);
        map.JunctionData.AddRange(new[]{start,end});
        var ring=new[]{new GeoPoint {X=50,Y=-10},new GeoPoint {X=110,Y=-10},new GeoPoint {X=110,Y=10},
            new GeoPoint {X=50,Y=10},new GeoPoint {X=50,Y=-10}};
        map.Administration.Add(new AdministrativeArea("Бразилия",2,new[]{ring},new GeoPoint[0][],"BR"));
        var edge=start.Roads[0];
        var route=RoutePlan.Build(map,edge,0,end);
        Check(RoutePlan.Build(map,edge,0,end,country:"IT")==null,"country restriction excludes foreign goal");
        bool cancelled=false;
        try { RoutePlan.Alternatives(map,edge,0,end,null,1,180,false,cancel:new CancellationToken(true)); }
        catch(OperationCanceledException) { cancelled=true; }
        Check(cancelled,"navigator cancellation");
        Check(route!=null && CountryAccess.RouteWarning(map,route,driver,edge,0).Contains("Бразилия"),"route warns at a border");
        Check(CountryAccess.Apply(driver,"BR",CountryStatus.Guest) &&
            CountryAccess.RouteWarning(map,route,driver,edge,0)=="","guest admission clears route warning");
        var origin=new[]{new GeoPoint {X=-10,Y=-10},new GeoPoint {X=50,Y=-10},new GeoPoint {X=50,Y=10},
            new GeoPoint {X=-10,Y=10},new GeoPoint {X=-10,Y=-10}};
        map.Administration.Add(new AdministrativeArea("Италия",2,new[]{origin},new GeoPoint[0][],"IT"));
        map.Start=start; map.Index();
        var car=new Drive(map);
        var waiting=new Drive(map);
        waiting.EnableBorders(map); waiting.SetRoute(route);
        Check(waiting.EnableAutopilot()==null,"border autopilot starts");
        for(int i=0;i<5000;i++) waiting.Tick(.03,false,false,false);
        Check(waiting.AtBorder && waiting.AutopilotActive,"waiting for border control does not trigger stall");
        car.EnableBorders(map);
        for(int i=0;i<2000 && !car.AtBorder;i++) car.Tick(0.03,true,false,false);
        Check(car.AtBorder && car.X<50 && car.BorderDestination=="BR","car stops before geometric country border");
        for(int i=0;i<100;i++) car.Tick(0.03,true,false,false);
        Check(car.X<50,"throttle cannot bypass border");
        car.ClearBorder();
        var cleared=ParkedVehicle.Capture(map,car).Restore(map);
        Check(cleared!=null && cleared.Clearance=="BR","border clearance survives checkpoint");
        for(int i=0;i<1000 && car.X<60;i++) car.Tick(0.03,true,false,false);
        Check(car.X>=60,"cleared border permits continued driving");

        var routes=new World {Location=map.Location,Start=new Spot {X=-300}};
        var fork=new Spot {X=-200};
        var merge=new Spot {X=200};
        var destination=new Spot {X=300};
        var leftCheckpoint=new Spot {X=-90,Y=80};
        var rightCheckpoint=new Spot {X=90,Y=80,Tags=new Dictionary<string,string>{{"barrier","border_control"}}};
        var approach=Edge(routes,routes.Start,fork,300,1);
        var ordinary=Edge(routes,fork,merge,301,1);
        Edge(routes,fork,leftCheckpoint,302,1);
        var markedCrossing=Edge(routes,leftCheckpoint,rightCheckpoint,303,1);
        Edge(routes,rightCheckpoint,merge,304,1);
        Edge(routes,merge,destination,305,1);
        foreach(int side in new[]{-1,1}) {
            var polygon=new[]{new GeoPoint {X=0,Y=-200},new GeoPoint {X=side*400,Y=-200},
                new GeoPoint {X=side*400,Y=200},new GeoPoint {X=0,Y=200},new GeoPoint {X=0,Y=-200}};
            routes.Administration.Add(new AdministrativeArea(side<0?"Italy":"Brazil",2,new[]{polygon},new GeoPoint[0][],side<0?"IT":"BR"));
        }
        routes.Index();
        var options=RoutePlan.Alternatives(routes,approach,0,destination,null,0,172);
        Check(options.Length==2 && options[0].Roads.Contains(markedCrossing) && options[1].Roads.Contains(ordinary),
            "fastest prefers a checkpoint while shortest can cross on an ordinary road");
        Check(options[0].EstimatedSeconds-options[1].EstimatedSeconds<180,
            "checkpoint preference is not included in the stated ETA");
        markedCrossing.Allowed=false;
        options=RoutePlan.Alternatives(routes,approach,0,destination,null,0,172);
        Check(options.Length==2 && options.All(plan=>plan.Roads.Contains(ordinary)),
            "unmarked crossing remains usable when the checkpoint road is closed");
        Check(CountryAccess.Effective(new DriverProfile {Country="VA"},"IT").Status==CountryStatus.Citizen,"Italy and Vatican share citizenship");
        var embassy=new Spot {Tags=new Dictionary<string,string>{{"office","diplomatic"},{"country","VA"}}};
        Check(PermitPlaces.DiplomaticCountry(embassy)=="IT","diplomatic sending country normalized");
        Check(PermitPlaces.ForeignMinistry(new Spot {Tags=new Dictionary<string,string>{{"office","government"},{"name:en","Ministry of Foreign Affairs"}}}),"foreign ministry classified");
        Check(RoadToll.ReadWay(new Dictionary<string,string>{{"toll:hgv","yes"}},"",true)==null &&
            RoadToll.ReadWay(new Dictionary<string,string>{{"toll","yes"},{"toll:motorcar","no"}},"",true)==null &&
            !RoadToll.IsPoint(new Dictionary<string,string>{{"barrier","toll_booth"},{"toll:hgv","yes"}}),"truck-only tolls excluded");
        Console.WriteLine("PASS country hierarchy, agreements, applications, multiple passports, persistence and border guidance.");
    }

    static void CheckRentalBases(string game) {
        var bank=GameCurrencies.Load(game);
        var profiles=new DriverProfiles();
        var driver=profiles.Add("Алекс","Мужской","US");
        bank.GrantStartingMoney(driver);
        var point=new Spot {Name="Hotel",OsmType="node",OsmId=123,Tags=new Dictionary<string,string>{{"tourism","hotel"}}};
        var world=new World {Start=new Spot(),Location=new MapLocation(40,-75,80000)};
        world.Places.Add(point); world.Index();
        var location=TaxiPoint.From(world,point);
        Check(GameWindow.HomeAddress(world,driver,new RentalBase {Location=location})!=null,"navigator resolves rental");
        Check(Lodging.DailyUsd(point)==160 && PointInteraction.Nearby(world,0,0).Contains(point),"hotel is an interactive lodging");
        Check(!Lodging.Matches(new Spot {Tags=new Dictionary<string,string>{{"tourism","camp_site"}}}),"ordinary campsite does not supply a room");
        var now=new DateTimeOffset(2026,1,1,15,0,0,TimeSpan.Zero);
        var start=Lodging.Midnight(now); var last=start.AddDays(2);
        var initial=bank.Balance(driver,"USD");
        var daily=bank.Price("US","USD",EconomyCategory.Restaurant,16000);
        var sleepPrice=Lodging.SleepPrice(daily);
        Check(sleepPrice==(daily+1)/3 && Lodging.SleepPrice(100)==33 && Lodging.SleepPrice(101)==34,"sleep costs one third of the actual daily rate, rounded to the minor currency unit");
        var sleepDriver=new DriverProfile {Country="US",Gender="Мужской",Needs=new DriverNeeds {Alertness=9}};
        bank.GrantStartingMoney(sleepDriver);
        var sleepBalance=bank.Balance(sleepDriver,"USD");
        var clock=now.AddHours(5);
        Check(Lodging.BuySleep(sleepDriver,bank,"USD",sleepPrice,clock,end=>{
            sleepDriver.Needs=sleepDriver.CurrentNeeds.After(end-clock,sleepDriver.Gender,NeedsActivity.Sleeping,sleepDriver);
            clock=end;
        }) && clock==now.AddHours(13) && sleepDriver.CurrentNeeds.Alertness==100 &&
            sleepDriver.CurrentNeeds.Hunger==20 && sleepDriver.CurrentNeeds.Thirst==32 &&
            bank.Balance(sleepDriver,"USD")==sleepBalance-sleepPrice && sleepDriver.Rentals.Count==0,
            "paid sleep crosses midnight, restores alertness, charges once and creates no rental");
        var paidBalance=bank.Balance(sleepDriver,"USD");
        try { Lodging.BuySleep(sleepDriver,bank,"USD",sleepPrice,clock,_=>{throw new IOException();}); } catch(IOException) {}
        Check(bank.Balance(sleepDriver,"USD")==paidBalance && !Lodging.BuySleep(sleepDriver,bank,"USD",paidBalance+1,clock,_=>{throw new Exception("must not advance");}),
            "failed or unaffordable sleep leaves the wallet intact");
        var rental=Lodging.Book(driver,location,bank,"USD",daily,start,last,()=>{});
        Check(rental!=null && rental.Active(now) && rental.Active(last.AddHours(23)) && !rental.Active(last.AddDays(1)),"inclusive calendar date and midnight expiry");
        Check(bank.Balance(driver,"USD")==initial-3*daily && Lodging.Refund(rental,now)==daily*2*70/100,"three calendar days and only unused days refunded");
        Check(Lodging.Book(driver,location,bank,"USD",daily,start,last,()=>{})==null,"overlapping booking rejected");
        rental.Storage.Add(new InventoryItem {Kind=ItemKind.HotDog});
        Check(driver.Storage.Count==0 && rental.Storage.Count==1,"independent storages");
        var balance=bank.Balance(driver,"USD");
        try { Lodging.Cancel(driver,rental,bank,now,()=>{throw new IOException();}); } catch(IOException) {}
        Check(!rental.Cancelled && bank.Balance(driver,"USD")==balance,"failed cancellation rolls back");
        Check(Lodging.Cancel(driver,rental,bank,now,()=>{}) && !Lodging.Cancel(driver,rental,bank,now,()=>{}) && rental.Storage.Count==1,"cancel once and retain belongings");
        var tomorrow=start.AddDays(1); var later=Lodging.Book(driver,location,bank,"USD",daily,tomorrow,tomorrow,()=>{});
        Check(later!=null && !later.Active(now) && later.Active(tomorrow) && Lodging.Refund(later,now)==daily*70/100,"future booking and full unused refund");
        string root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"rental-base")).FullName;
        profiles.Save(root); var loaded=DriverProfiles.Load(root).Active;
        Check(loaded.Rentals.Count==2 && loaded.Rentals[0].Cancelled && loaded.Rentals[0].Storage.Count==1 && loaded.Rentals[1].Resolve(world)==point,"bookings and stored belongings persist");
        Console.WriteLine("PASS accommodation tags, calendar rental, future booking, cancellation, refund, storage and persistence.");
    }
    static void CheckBaseAndParking() {
        var map=new World {Location=new MapLocation(50,30,70000)};
        var start=new Spot();
        map.Start=start;
        var edge=Edge(map,start,new Spot {Y=2000},921,1);
        var address=new Spot {X=8,Y=1500,Address="Базовая улица 1",Tags=new Dictionary<string,string>{{"addr:country","RU"}}};
        map.Addresses.Add(address); map.Index();
        var car=new Drive(map,false);
        car.RestoreParked(edge,240,0.4,21);
        Check(car.Appearance==100,"new cars start at full appearance");
        car.RestoreAppearance(42.5);
        Check(Drive.AppearanceReputation(12,30)==12 && Drive.AppearanceReputation(12,29.99)==9 &&
            Drive.AppearanceReputation(12,15)==9 && Drive.AppearanceReputation(12,14.99)==6,
            "appearance reputation penalties apply at the correct boundaries");
        Check(TaxiRank.For(TaxiTariff.Comfort).MinimumAppearance==30 &&
            TaxiRank.For(TaxiTariff.ComfortPlus).MinimumAppearance==50 &&
            TaxiRank.For(TaxiTariff.Business).MinimumAppearance==80 &&
            TaxiRank.For(TaxiTariff.Economy).MinimumAppearance==0,"premium taxi condition thresholds");
        var wash=new Spot {Tags=new Dictionary<string,string>{{"amenity","car_wash"}}};
        Check(PointInteraction.AppearanceService(wash),"mapped car wash is available");
        wash.Tags["access"]="private";
        Check(!PointInteraction.AppearanceService(wash),"private car wash is excluded");
        wash.Tags=new Dictionary<string,string>{{"amenity","fuel"},{"car_wash","yes"}};
        Check(PointInteraction.AppearanceService(wash) && PointInteraction.FuelStation(wash),"fuel station may also offer a wash");
        var folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"base-service")).FullName;
        var profiles=DriverProfiles.Load(folder);
        var driver=profiles.Add("Дежурный водитель","Мужской","RU");
        var baseGeo=map.Location.Geographic(address.X,address.Y);
        driver.Base=new DriverBase {Address=address.Address,Latitude=baseGeo.Item1,Longitude=baseGeo.Item2};
        driver.VehiclePosition=ParkedVehicle.Capture(map,car);
        profiles.Save(folder);
        profiles=DriverProfiles.Load(folder); driver=profiles.Active;
        var parked=driver.VehiclePosition.Restore(map);
        Check(parked!=null && parked.Lane==edge && Math.Abs(parked.Offset-240)<0.001 &&
            Math.Abs(parked.X-car.X)<0.001 && parked.FuelLiters==21 && parked.Appearance==42.5 && parked.Speed==0 && !parked.EngineRunning,
            "the parked position, direction and partial tank survive restart");
        driver.VehiclePosition.Appearance=null;
        Check(driver.VehiclePosition.Restore(map).Appearance==100,"old parked saves default to full appearance");
        var unavailable=new World {Location=map.Location};
        unavailable.Start=new Spot {Y=3000};
        Edge(unavailable,unavailable.Start,new Spot {Y=3800},922,1);
        Check(driver.VehiclePosition.Restore(unavailable)==null,"unavailable map does not teleport the car");
        var basePoint=DriverProfiles.FindBase(map,driver);
        var transfer=BaseTransfer.Plan(map,parked,basePoint);
        Check(transfer.Error==null && transfer.Seconds>0 && transfer.Liters>0 && transfer.Meters>1200 &&
            Math.Abs(transfer.Arrival.Offset-1500)<0.001 && !transfer.Arrival.EngineRunning &&
            Math.Abs(transfer.Arrival.FuelLiters-(21-transfer.Liters))<0.00001,"instant return uses the simulated road, time and fuel");
        Check(Math.Abs(transfer.Arrival.Appearance-(42.5-transfer.Meters/25000))<0.00001,
            "return trip reduces appearance in proportion to paved distance");
        Check(parked.Lane==edge && Math.Abs(parked.Offset-240)<0.001 && parked.FuelLiters==21 && parked.Appearance==42.5,
            "preview does not change the original car");
        parked.RestoreFuel(0.0001);
        var failed=BaseTransfer.Plan(map,parked,basePoint);
        Check(failed.Error!=null && Math.Abs(parked.Offset-240)<0.001 && parked.FuelLiters==0.0001,
            "failed return preserves the original position and fuel");
        var time=new GameClock(new DateTimeOffset(2026,12,9,20,0,0,TimeSpan.FromHours(3)));
        var alarm=GameClock.NextAlarm(time.Now,4,0);
        Check(alarm.Day==10 && alarm.Hour==4 && GameClock.NextAlarm(time.Now,21,0).Day==9,"alarm selects the next occurrence across midnight");
        time.JumpTo(time.Now.AddHours(8));
        Check(time.Now==alarm,"parked time crosses the scheduled alarm");
        time.JumpTo(time.Now.AddMinutes(15));
        Check(time.Now.Day==10 && time.Now.Hour==4 && time.Now.Minute==15 && parked.FuelLiters==0.0001,
            "sleep and garage time cross midnight without consuming fuel");
        Console.WriteLine("PASS parked vehicle persistence, unavailable maps, simulated trip home, fuel and base time.");
    }

    static void CheckTaxi(string game) {
        var bank=GameCurrencies.Load(game);
        var map=new World {Location=new MapLocation(48,20,75000)};
        map.Start=new Spot();
        var middle=new Spot { Y=1000 };
        Edge(map,map.Start,middle,91,1);
        Edge(map,middle,new Spot{Y=6000},92,1);
        var address=new Spot {X=10,Y=600,Address="Улица 1",OsmId=20,OsmType="node",
            Tags=new Dictionary<string,string>{{"addr:country","RU"}}};
        var venue=new Spot {X=65,Y=5000,Name="Гостиница",OsmId=21,OsmType="way",
            Tags=new Dictionary<string,string>{{"addr:country","RU"},{"tourism","hotel"},{"opening_hours","off"}}};
        var entrance=new Spot {X=10,Y=5000,Name=venue.Name,Tags=new Dictionary<string,string>{{"entrance","main"}}};
        map.Addresses.Add(address);
        map.Places.Add(venue);
        map.Entrances.Add(entrance);
        map.Index();
        var car=new Drive(map);
        var guest=new DriverProfile {Country="US"}; guest.TaxiApps.Add("RU",new TaxiAccount {Registered=true});
        CountryAccess.Apply(guest,"RU",CountryStatus.Guest);
        Check(TaxiService.Generate(map,car,guest,bank,_=>null,new Random(42),"RU").Length==0,"guest cannot receive taxi work");
        string dir=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"taxi")).FullName;
        var profiles=DriverProfiles.Load(dir);
        var driver=profiles.Add("Таксист","Мужской","RU");
        driver.TaxiApps.Add("RU",new TaxiAccount {Registered=true});
        driver.TaxiApps.Add("BY",new TaxiAccount {Registered=true,Reputation=750});
        bank.GrantStartingMoney(driver);
        var offer=TaxiService.Generate(map,car,driver,bank,_=>null,new Random(42),"RU").Single();
        Check(offer.Pickup.Address==address.Address && offer.Dropoff.Name==venue.Name && offer.Dropoff.EntranceLatitude.HasValue &&
            offer.TripMeters==4400 && offer.Currency=="RUB","order connects a routable address and a venue entrance in one country");
        Check(offer.Payment==bank.Price("RU","RUB",EconomyCategory.Taxi,740) && TaxiService.Quote(bank,2000,"USD")==500,
            "fare is fixed from passenger distance and minimum fare");
        Check(offer.ExperienceReward==7 && new TaxiOrder {TripMeters=3999}.ExperienceReward==6 &&
            new TaxiOrder {TripMeters=8000}.ExperienceReward==9 && new TaxiOrder {TripMeters=15000}.ExperienceReward==12 &&
            offer.Describe(bank).Contains("Опыт за заказ: 7"),"taxi experience is quoted from completed pairs of kilometres");
        Check(new DriverNeeds {Hunger=69.99,Thirst=69.99,Alertness=30.01}.TaxiExperience(10)==10 &&
            new DriverNeeds {Hunger=70,Alertness=30}.TaxiExperience(10)==7 &&
            new DriverNeeds {Thirst=70,Alertness=10}.TaxiExperience(10)==6 &&
            new DriverNeeds {Hunger=90,Thirst=90,Alertness=30}.TaxiExperience(12)==3 &&
            new DriverNeeds {Hunger=90,Thirst=90,Alertness=0}.TaxiExperience(12)==3,
            "taxi experience uses inclusive 70 and 90 thresholds, sums penalties, caps at 75 percent and rounds up");
        driver.Needs=new DriverNeeds {Thirst=75,Alertness=10};
        PhoneData.Account(driver,"RU").Reputation=30;
        Check(offer.Describe(bank,driver.CurrentNeeds).Contains("По текущему состоянию: 4"),"offer shows its current penalized reward");
        Check(new TaxiOrder {TripMeters=8000,OnBoard=true}.AwardedExperience==9,"an old ongoing ride retains the original reward");
        driver.TaxiOrder=offer;
        Check(TaxiService.Generate(map,car,driver,bank,_=>null,new Random(42),"RU").Length==0,
            "an active order prevents new offers");
        profiles.Save(dir);
        profiles=DriverProfiles.Load(dir); driver=profiles.Active;
        Check(PhoneData.Account(driver,"RU").Registered && !driver.TaxiOrder.OnBoard && TaxiService.Interaction(map,car,driver.TaxiOrder)==null,
            "registration and accepted offer survive restart and distant pickup is unavailable");
        car.SetStart(map.Start.Roads[0],600);
        car.ToggleSeatBelt();
        Check(!TaxiService.Complete(map,car,driver,bank,()=>profiles.Save(dir)) && !driver.TaxiOrder.OnBoard,
            "passenger cannot be picked up with the seat belt fastened");
        car.ToggleSeatBelt();
        try { TaxiService.Complete(map,car,driver,bank,()=>{ throw new IOException(); }); } catch(IOException) {}
        Check(!driver.TaxiOrder.OnBoard && !driver.TaxiOrder.PickupExperience.HasValue,
            "failed pickup save rolls back the locked reward");
        Check(TaxiService.Complete(map,car,driver,bank,()=>profiles.Save(dir)) && driver.TaxiOrder.OnBoard,
            "pickup changes stage without a credit");
        profiles=DriverProfiles.Load(dir); driver=profiles.Active;
        Check(driver.TaxiOrder.OnBoard && driver.TaxiOrder.AwardedExperience==4 && bank.Balance(driver,"RUB")==10000000 && driver.Experience==0,
            "passenger stage persists without payout or experience");
        driver.Needs=new DriverNeeds();
        car.SetStart(middle.Roads.Single(r=>r.Allowed),4000);
        map.Places.Clear();
        map.Places.Add(new Spot {X=venue.X,Y=venue.Y,Name=venue.Name,OsmId=100,OsmType="way"});
        map.Index();
        Check(!TaxiService.Complete(map,car,driver,bank,()=>profiles.Save(dir)) && driver.TaxiOrder.OnBoard,
            "unavailable map does not discard an active order");
        map.Places.Clear(); map.Places.Add(venue); map.Index();
        map.Entrances.Clear();
        Check(offer.Dropoff.Resolve(map)==venue && TaxiService.Interaction(map,car,offer)==null,
            "a removed entrance is not reused and a different same-named venue cannot replace the destination");
        map.Entrances.Add(entrance);
        try { TaxiService.Complete(map,car,driver,bank,()=>{ throw new IOException(); }); } catch(IOException) {}
        Check(driver.TaxiOrder!=null && bank.Balance(driver,"RUB")==10000000 && driver.Experience==0 &&
            PhoneData.Account(driver,"RU").Reputation==30 && driver.Mailbox.Count==0,"failed save rolls back payout, experience, reputation and rank letter");
        Check(TaxiService.Complete(map,car,driver,bank,()=>profiles.Save(dir)) &&
            !TaxiService.Complete(map,car,driver,bank,()=>profiles.Save(dir)),"drop-off at a closed venue pays exactly once");
        profiles=DriverProfiles.Load(dir);
        Check(profiles.Active.TaxiOrder==null && bank.Balance(profiles.Active,"RUB")==10000000+offer.Payment &&
            profiles.Active.Experience==4 && PhoneData.Account(profiles.Active,"RU").Reputation==40 &&
            TaxiRank.Current(PhoneData.Account(profiles.Active,"RU").Reputation).Tariff==TaxiTariff.Metro &&
            profiles.Active.Mailbox.Single().Sender=="Такси.ru" && profiles.Active.Mailbox.Single().Subject.Contains("Новый ранг") &&
            PhoneData.Account(profiles.Active,"BY").Reputation==750,
            "completed order preserves payment, locked experience, new rank and a single letter");
        CheckSettlement(bank);
        CheckOrderAcceptance();
        var skilled=new DriverProfile {Country="RU",TaxiOrder=new TaxiOrder {Pickup=offer.Pickup,Dropoff=offer.Dropoff,Country="RU",Currency="RUB",Fare=offer.Fare,QuotedExperience=100}};
        skilled.TaxiApps.Add("RU",new TaxiAccount {Registered=true});
        skilled.SkillLevels[SkillKind.Professional.ToString()]=5; skilled.SkillLevels[SkillKind.Passenger.ToString()]=5;
        car.SetStart(map.Start.Roads[0],600);
        Check(TaxiService.Complete(map,car,skilled,bank,()=>{}) && skilled.TaxiOrder.PickupExperience==125 && skilled.Experience==0,"skilled taxi driver locks the enhanced experience at pickup");
        car.SetStart(middle.Roads.Single(r=>r.Allowed),4000);
        Check(TaxiService.Complete(map,car,skilled,bank,()=>{}) && skilled.Experience==125 && skilled.TaxiApps["RU"].Reputation==12 && skilled.TaxiApps["RU"].ReputationRemainder==5000,"actual taxi order awards skilled experience and reputation");
        map.Addresses.Add(new Spot {X=10,Y=720,Address="Улица 2",Tags=address.Tags});
        map.Addresses.Add(new Spot {X=10,Y=810,Address="Улица 3",Tags=address.Tags});
        map.Addresses.Add(new Spot {X=10,Y=5000,Address="Улица 100",Tags=address.Tags});
        map.Index();
        car.SetStart(map.Start.Roads[0],0);
        for(int seed=0;seed<8;seed++)
            Check(TaxiService.Generate(map,car,profiles.Active,bank,_=>null,new Random(seed),"RU").Length==1,
                "multiple pickups and overlapping address and entrance yield only one offer");
        map.Addresses.Add(new Spot {X=10,Y=3400,Address="Улица 70",Tags=address.Tags});
        map.Addresses.Add(new Spot {X=10,Y=5800,Address="Улица 120",Tags=address.Tags});
        map.Index();
        var distinct=TaxiService.Generate(map,car,profiles.Active,bank,_=>null,new Random(42),"RU");
        Check(distinct.Length>=1 && distinct.Length<=5 && distinct.Select(order=>order.Dropoff.Label).Distinct().Count()==distinct.Length,
            "three different destinations can still be offered");
        Console.WriteLine("PASS taxi offers, work rights, entrances, fare, restart, missing maps and one-time payment.");
    }
    static void CheckPhoneData(string game) {
        var countries=PhoneData.Countries(game);
        Check(countries.Length==196 && countries.Select(country=>PhoneData.TaxiName(country.Key)).Distinct().Count()==196 &&
            PhoneData.TaxiName("RU")=="Такси.ru" && PhoneData.TaxiName("BY")=="Такси.by" &&
            PhoneData.TaxiName("LV")=="Такси.lv" && PhoneData.TaxiName("GB")=="Такси.uk" &&
            PhoneData.TaxiName("XK")=="Такси.xk","the phone catalog has a distinct service for each supported country");
        var descriptions=countries.Select(country=>PhoneData.TaxiDescription(country.Key)).ToArray();
        Check(descriptions.All(description=>!string.IsNullOrWhiteSpace(description)) &&
            descriptions.Distinct().Count()==196,"all supported countries have distinct descriptions");
        var bank=GameCurrencies.Load(game);
        var dir=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"phone")).FullName;
        var profiles=DriverProfiles.Load(dir);
        var driver=profiles.Add("Анна","Женский","RU");
        Check(driver.TaxiApps.Count==0 && driver.Mailbox.Count==0,"a new phone has an empty app list and inbox");
        bank.GrantStartingMoney(driver);
        driver.TaxiApps.Add("RU",new TaxiAccount());
        driver.TaxiApps.Add("BY",new TaxiAccount());
        var price=bank.AdministrationFee("RU",50);
        var now=new DateTimeOffset(2026,12,11,10,30,0,TimeSpan.FromHours(3));
        Check(price==300000 && bank.AdministrationFee("US",50)==5000,"registration price is rounded to one leading digit");
        Check(!PhoneData.Register(driver,"RU","BY",bank,now,()=>{}) &&
            !PhoneData.Register(driver,"RU",null,bank,now,()=>{}) &&
            !PhoneData.Register(driver,"BY","BY",bank,now,()=>{}),"no registration abroad, in unknown territory or without work rights");
        bool rolledBack=false;
        try { PhoneData.Register(driver,"RU","RU",bank,now,()=>{ throw new IOException(); }); }
        catch(IOException) { rolledBack=true; }
        Check(rolledBack && !driver.TaxiApps["RU"].Registered && driver.Mailbox.Count==0 &&
            bank.Balance(driver,"RUB")==10000000,"failed registration save rolls back the fee and letter");
        Check(PhoneData.Register(driver,"RU","RU",bank,now,()=>profiles.Save(dir)) &&
            !PhoneData.Register(driver,"RU","RU",bank,now,()=>profiles.Save(dir)),"registration can be charged only once");
        profiles=DriverProfiles.Load(dir); driver=profiles.Active;
        Check(driver.TaxiApps["RU"].Registered && !driver.TaxiApps["BY"].Registered &&
            bank.Balance(driver,"RUB")==10000000-price && driver.Mailbox.Single().Date==GameClock.Stamp(now),
            "installation, country registration, wallet and dated message survive reload");
        var mail=driver.Mailbox.Single();
        PhoneData.ChangeLetter(driver,mail,true,false,()=>profiles.Save(dir));
        Check(DriverProfiles.Load(dir).Active.Mailbox.Single().Deleted,"deleted mail survives in trash");
        PhoneData.ChangeLetter(driver,mail,false,false,()=>profiles.Save(dir));
        Check(!DriverProfiles.Load(dir).Active.Mailbox.Single().Deleted,"restored mail returns to inbox");
        PhoneData.ChangeLetter(driver,mail,true,false,()=>profiles.Save(dir));
        try { PhoneData.ChangeLetter(driver,mail,true,true,()=>{ throw new IOException(); }); } catch(IOException) {}
        Check(driver.Mailbox.Single()==mail && mail.Deleted,"failed permanent deletion preserves mail in trash");
        PhoneData.ChangeLetter(driver,mail,true,true,()=>profiles.Save(dir));
        Check(DriverProfiles.Load(dir).Active.Mailbox.Count==0,"permanent deletion removes mail");
        var guest=new DriverProfile {Country="US"};
        guest.TaxiApps.Add("RU",new TaxiAccount());
        CountryAccess.Apply(guest,"RU",CountryStatus.Guest);

        CountryAccess.Apply(guest,"RU",CountryStatus.Work);
        Check(PhoneData.CanRegister(guest,"RU","RU") && !PhoneData.Register(guest,"RU","RU",bank,now,()=>{}),
            "work permission is sufficient but the fee must be affordable in local currency");
        var legacy=new DriverProfile {Country="BY",TaxiRegistered=true,TaxiReputation=92,TaxiOrder=new TaxiOrder {Country="RU"}};
        PhoneData.Migrate(legacy);
        PhoneData.Migrate(legacy);
        Check(legacy.TaxiApps.Count==1 && legacy.TaxiApps["RU"].Reputation==92 && legacy.TaxiApps["RU"].Registered &&
            legacy.TaxiOrder.Country=="RU","legacy account is moved to the active order country exactly once");
    }
    static void CheckProfileStore(string folder,DriverProfiles profiles) {
        var path=Path.Combine(folder,ProfileStore.Name);
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+path)) {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="CREATE TRIGGER interrupted BEFORE INSERT ON revisions BEGIN SELECT RAISE(ABORT,'test'); END";
            cmd.ExecuteNonQuery();
            profiles.Active.Name="Should roll back";
            bool failed=false;
            try { profiles.Save(folder); } catch(IOException ex) when(ex.InnerException is Microsoft.Data.Sqlite.SqliteException) { failed=true; }
            Check(failed && DriverProfiles.Load(folder).Active.Name=="Latest","transaction rollback");
            cmd.CommandText="DROP TRIGGER interrupted";
            cmd.ExecuteNonQuery();
            cmd.CommandText="PRAGMA user_version=2";
            cmd.ExecuteNonQuery();
            bool future=false;
            try { DriverProfiles.Load(folder); } catch(NotSupportedException) { future=true; }
            Check(future,"future database must not silently fall back");
            cmd.CommandText="PRAGMA user_version=1";
            cmd.ExecuteNonQuery();
        }
        File.WriteAllText(path,"broken database");
        var backup=DriverProfiles.Load(folder);
        Check(backup.Recovered && backup.Active.Id==profiles.Active.Id,"independent physical backup");
        backup.Save(folder);
        Check(!DriverProfiles.Load(folder).Recovered,"repair physical corruption");
        var id=backup.Active.Id;
        var second=backup.Add("Second","М","RU");
        backup.Save(folder);
        for(int i=1;i<=6;i++) {
            second.Experience=i;
            backup.AutoSave(folder,tripOnly:true).GetAwaiter().GetResult();
        }
        var saved=DriverProfiles.Load(folder);
        Check(saved.Active.Experience==6 && saved.Drivers.Count==2 && saved.Drivers[0].Id==id,"inactive profile retained across history eviction");
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Pooling=False;Data Source="+path)) {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="SELECT max(id) FROM revisions";
            var version=(long)cmd.ExecuteScalar();
            backup.Checkpoint(folder);
            backup.Save(folder);
            Check((long)cmd.ExecuteScalar()==version,"unchanged save does not evict prior revisions");
            cmd.CommandText="SELECT count(*) FROM profiles";
            Check((long)cmd.ExecuteScalar()==5,"inactive profile stored once, four active revisions");
        }
        Console.WriteLine("PASS SQLite rollback, schema, physical recovery, deduplication and repair.");
    }
    static void CheckGovernment(string game) {
        var countries=PhoneData.Countries(game);
        Check(countries.Select(c=>Government.Name(c.Key)).Distinct().Count()==196,"unique government applications");
        var bank=GameCurrencies.Load(game);
        var fuel=new FuelPrices(game);
        var root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"government")).FullName;
        var profiles=new DriverProfiles();
        var driver=profiles.Add("Анна","Женский","RU");
        bank.GrantStartingMoney(driver);
        Check(Government.Account(driver,"RU").Registered && Government.Level(driver,"RU")==6 && Government.Account(driver,"RU").Reputation==3000,"initial citizenship account");
        driver.GovApps["DE"]=new TaxiAccount();
        var now=new DateTimeOffset(2026,1,1,12,0,0,TimeSpan.Zero);
        Check(!Government.Register(driver,"DE","RU",now,()=>{}),"registration requires presence in country");
        Check(Government.Register(driver,"DE","DE",now,()=>profiles.Save(root)) && !Government.Register(driver,"DE","DE",now,()=>{}),"free one-time registration");
        Check(Government.Level(driver,"DE")==1 && bank.Balance(driver,"RUB")==10000000,"independent reputation and free registration");
        var world=new World {Start=new Spot(),Location=new MapLocation(55,37,6000)};
        var road=Edge(world,world.Start,new Spot {Y=6000},801,1);
        world.Administration.Add(new AdministrativeArea("Россия",2,new[]{new GeoPoint[]{
            new Spot {X=-100,Y=-100},new Spot {X=100,Y=-100},new Spot {X=100,Y=6100},new Spot {X=-100,Y=6100},new Spot {X=-100,Y=-100}
        }},new GeoPoint[0][],"RU"));
        world.Places.Add(new Spot {Y=300,Name="Школа",OsmType="node",OsmId=10,Tags=new Dictionary<string,string>{{"amenity","school"},{"opening_hours","24/7"}}});
        world.Addresses.Add(new Spot {Y=4200,Address="Улица 5",OsmType="node",OsmId=20});
        world.Index();
        var car=new Drive(world);
        car.SetStart(road,0);
        var offers=Government.Generate(world,car,driver,bank,fuel,_=>"RU",new Random(12),"RU",now,CancellationToken.None);
        Check(offers.Length==1 && offers[0].IsGovernment,"government route generation uses school and address");
        var order=offers[0];
        Check(order.Payment==fuel.Cost(bank,"RU","RUB",car.Vehicle.RequiredFuel,order.DeliveryMeters*car.Vehicle.CombinedConsumption/100000.0),"only shortest delivery distance is compensated");
        int reward=Government.Reputation(order.DeliveryMeters),xp=Government.Experience(order.DeliveryMeters);
        driver.FoodOrder=order; profiles.Save(root);
        driver=DriverProfiles.Load(root).Active; order=driver.FoodOrder;
        car.SetStart(road,order.Pickup.Resolve(world).Y);
        bool mail;
        Check(FoodService.Advance(world,car,driver,bank,now,()=>{},out mail),"government pickup");
        car.SetStart(road,order.Dropoff.Resolve(world).Y);
        var before=bank.Balance(driver,"RUB");
        try { FoodService.Advance(world,car,driver,bank,now,()=>{throw new IOException();},out mail); } catch(IOException) {}
        Check(driver.FoodOrder==order && Government.Account(driver,"RU").Reputation==3000 && bank.Balance(driver,"RUB")==before,"government payout rollback");
        Check(FoodService.Advance(world,car,driver,bank,now,()=>{},out mail) && !FoodService.Advance(world,car,driver,bank,now,()=>{},out mail),"government award once");
        Check(driver.Experience==xp && Government.Account(driver,"RU").Reputation==3000+reward && bank.Balance(driver,"RUB")==before+order.Payment,"exact XP, reputation and reimbursement");
        Check(Skills.StackDiscounts(25,10)==35 && Skills.StackDiscounts(25,25)==50,"brand and skill discounts combine");
        Console.WriteLine("PASS 196 government applications, free local registration, rank cap, real route, compensation, rollback and stacked discounts.");
    }
    static void CheckFoodDelivery(string game) {
        var money=GameCurrencies.Load(game);
        var root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"food-delivery")).FullName;
        var profiles=DriverProfiles.Load(root);
        var driver=profiles.Add("Анна","Женский","RU");
        money.GrantStartingMoney(driver);
        driver.FoodApps.Add("RU",new TaxiAccount());
        driver.FoodApps.Add("BY",new TaxiAccount());
        var now=new DateTimeOffset(2026,12,13,13,0,0,TimeSpan.FromHours(3));
        Check(PhoneData.Countries(game).Select(country=>PhoneData.AppName(country.Key,true)).Distinct().Count()==196 &&
            PhoneData.AppName("GB",true)=="Еда.uk" && money.AdministrationFee("RU",35)==200000 &&
            money.AdministrationFee("US",35)==4000,"196 distinct delivery apps and the rounded local fee");
        Check(!PhoneData.Register(driver,"RU","BY",money,now,()=>{},true) &&
            !PhoneData.Register(driver,"BY","BY",money,now,()=>{},true),"courier registration checks location and work rights");
        try { PhoneData.Register(driver,"RU","RU",money,now,()=>{throw new IOException();},true); } catch(IOException) {}
        Check(!driver.FoodApps["RU"].Registered && money.Balance(driver,"RUB")==10000000 && driver.Mailbox.Count==0,
            "registration failure restores the balance and removes the letter");
        Check(PhoneData.Register(driver,"RU","RU",money,now,()=>profiles.Save(root),true) &&
            !PhoneData.Register(driver,"RU","RU",money,now,()=>{},true) &&
            money.Balance(driver,"RUB")==10000000-money.AdministrationFee("RU",35) && driver.Mailbox.Single().Sender=="Еда.ru" && driver.TaxiApps.Count==0,
            "registration charges once and its account is independent of taxi");

        var world=new World {Start=new Spot(),Location=new MapLocation(55,37,6000)};
        var road=Edge(world,world.Start,new Spot {Y=6000},801,1);
        var car=new Drive(world);
        var venues=new[]{"supermarket","fast_food","cafe","bakery","restaurant"}.Select((tag,i)=>new Spot {
            Y=300+i*100,Name=tag,OsmType="node",OsmId=i+10,Tags=new Dictionary<string,string> {
                {i==0 || i==3 ? "shop" : "amenity",tag},{"opening_hours","24/7"}
            }
        }).ToArray();
        var closed=new Spot {Y=350,Name="Закрыто",Tags=new Dictionary<string,string>{{"shop","convenience"},{"opening_hours","off"}}};
        world.Places.AddRange(venues.Concat(new[]{closed}));
        world.Addresses.Add(new Spot {Y=4200,Address="Улица, 5",OsmType="node",OsmId=20});
        world.Addresses.Add(new Spot {Y=4300,Address="Другой рынок, 7",OsmType="node",OsmId=21,
            Tags=new Dictionary<string,string>{{"addr:country","BY"}}});
        world.Addresses.Add(new Spot {Y=4400,Address="Улица, 9",Name="Банкомат",OsmType="node",OsmId=22,
            Tags=new Dictionary<string,string>{{"amenity","atm"}}});
        world.Index();
        for(int i=0;i<venues.Length;i++) Check(FoodService.Category(venues[i])==(FoodCategory)i,"order categories follow OSM");
        var excluded=new Spot {Tags=new Dictionary<string,string>{{"shop","farm"}}};
        Check(!FoodService.Category(excluded).HasValue,"farm shops are excluded");
        excluded.Tags=new Dictionary<string,string>{{"amenity","restaurant"},{"cuisine","french;fine_dining"}};
        Check(!FoodService.Category(excluded).HasValue,"fine dining is excluded");
        excluded.Tags=new Dictionary<string,string>{{"amenity","fast_food"},{"takeaway","no"}};
        Check(!FoodService.Category(excluded).HasValue,"restaurants explicitly excluding takeaway are filtered");
        Check(!FoodService.IsOpen(closed,now),"closed venues do not receive offers");
        Func<FoodCategory,bool,FoodOrder[]> search=(category,admin)=>FoodService.Generate(world,car,driver,money,_=>"RU",
            new Random(12),"RU",category,now,admin,CancellationToken.None);
        venues[0].Tags["opening_hours"]="09:00-13:15";
        Check(search(FoodCategory.Grocery,false).Length==0,"venue closing before arrival plus fifteen minutes receives no offers");
        venues[0].Tags["opening_hours"]="09:00-13:05,13:10-23:00";
        Check(search(FoodCategory.Grocery,false).Length==0,"temporary closure within pickup window excludes venue");
        venues[0].Tags["opening_hours"]="09:00-13:30";
        Check(search(FoodCategory.Restaurant,false).Length==0 && search(FoodCategory.Restaurant,true).Length==1,
            "category unlocks apply and admin can bypass rank");
        var order=search(FoodCategory.Grocery,false).Single();
        Check(order.PickupTravelSeconds.HasValue && FoodService.CanOffer(world,order,now) &&
            !FoodService.CanOffer(world,order,now.AddMinutes(16)),"cached order becomes unavailable as closing time approaches");
        var estimate=order.PickupTravelSeconds;
        order.PickupTravelSeconds=null;
        Check(FoodService.CanOffer(world,order,now),"old saved offers are checked using a fallback travel estimate");
        order.PickupTravelSeconds=estimate;
        Check(order.Pickup.OsmId==10 && order.Dropoff.OsmId==20 && order.PickupMeters==300 && order.DeliveryMeters==3900 &&
            order.Payment==FoodService.Quote(money,FoodCategory.Grocery,300,3900,"RUB","RU"),"the order has viable local routes and a quoted fare");
        var pool=new OrderPool {Slot=OrderPool.Period(now),Food=new[]{order}};
        pool.SetPosition(world,car);
        Check(pool.AtPosition(world,car,false,false) && !pool.AtPosition(world,car,true,false),"saved offers track navigation preferences");
        pool.ValidatedTurns="previous multi-way turn";
        Check(!pool.AtPosition(world,car,false,false),"same road and lane but different turn restrictions need revalidation");
        pool.SetPosition(world,car);
        car.SetStart(road,100);
        var updated=pool.Recheck(world,car,money,null,CancellationToken.None,false,false);
        var refreshed=updated.Food.Single();
        Check(updated.AtPosition(world,car,false,false) && updated.Slot==pool.Slot,"refresh keeps time slot and current position");
        bool cancelled=false;
        try { pool.Recheck(world,car,money,null,new CancellationToken(true),false,false); }
        catch(OperationCanceledException) { cancelled=true; }
        Check(cancelled && pool.Food.Single()==order,"cancelled refresh preserves original offers");
        Check(!pool.AtPosition(world,car,false,false) && refreshed!=null && refreshed.PickupMeters==200 &&
            refreshed.DeliveryMeters==3900 && order.PickupMeters==300,"moving revalidates the order without changing its original quote");
        var missing=order.Dropoff; order.Dropoff=new TaxiPoint {OsmId=99999,OsmType="node"};
        Check(!FoodService.CanOffer(world,order,now) && pool.Recheck(world,car,money,null,CancellationToken.None,false,false).Empty,"missing destination invalidates a saved offer");
        order.Dropoff=missing;
        car.SetStart(road,0);
        driver.TaxiOrder=new TaxiOrder();
        Check(search(FoodCategory.Grocery,false).Length==0,"a taxi order blocks delivery search");
        driver.TaxiOrder=null;
        driver.FoodOrder=order;
        driver.FoodApps["RU"].Reputation=20;
        profiles.Save(root);
        profiles=DriverProfiles.Load(root); driver=profiles.Active;
        Check(!driver.FoodOrder.Collected,"the accepted delivery survives restart before pickup");
        bool mail;
        Check(!FoodService.Advance(world,car,driver,money,now,()=>{},out mail),"pickup requires proximity");
        car.SetStart(road,300);
        car.ToggleSeatBelt();
        Check(!FoodService.Advance(world,car,driver,money,now,()=>{},out mail),"pickup requires an unfastened seat belt");
        car.ToggleSeatBelt();
        Check(!FoodService.IsOpen(venues[0],now.AddMinutes(31)) &&
            FoodService.Advance(world,car,driver,money,now.AddMinutes(31),()=>profiles.Save(root),out mail) && !mail,
            "accepted order can be collected after the venue closes");
        venues[0].Tags["opening_hours"]="24/7";
        profiles=DriverProfiles.Load(root); driver=profiles.Active;
        Check(driver.FoodOrder.Collected,"pickup survives restart");
        car.SetStart(road,4200);
        try { FoodService.Advance(world,car,driver,money,now,()=>{throw new IOException();},out mail); } catch(IOException) {}
        Check(driver.FoodOrder!=null && driver.Experience==0 && driver.FoodApps["RU"].Reputation==20 &&
            money.Balance(driver,"RUB")==10000000-money.AdministrationFee("RU",35) && driver.Mailbox.Count==1,"failed delivery save rolls back all rewards");
        Check(FoodService.Advance(world,car,driver,money,now,()=>profiles.Save(root),out mail) && mail &&
            !FoodService.Advance(world,car,driver,money,now,()=>{},out mail),"delivery rewards and rank unlock occur once");
        profiles=DriverProfiles.Load(root); driver=profiles.Active;
        Check(driver.FoodOrder==null && driver.Experience==5 && driver.FoodApps["RU"].Reputation==25 &&
            driver.FoodApps["BY"].Reputation==0 && driver.Mailbox.Count==2 && money.Balance(driver,"RUB")==10000000-money.AdministrationFee("RU",35)+order.Payment,
            "cash, XP, independent reputation and rank mail survive restart");
        var skilledCourier=new DriverProfile {Country="RU",FoodOrder=new FoodOrder {Pickup=order.Pickup,Dropoff=order.Dropoff,Country="RU",Currency="RUB",Fare=order.Fare,Category=order.Category,DeliveryMeters=order.DeliveryMeters}};
        skilledCourier.FoodApps.Add("RU",new TaxiAccount {Registered=true});
        skilledCourier.SkillLevels[SkillKind.Professional.ToString()]=5; skilledCourier.SkillLevels[SkillKind.Courier.ToString()]=5;
        car.SetStart(road,300);
        Check(FoodService.Advance(world,car,skilledCourier,money,now,()=>{},out mail) && skilledCourier.FoodOrder.PickupExperience==6,"skilled courier locks enhanced experience at pickup");
        car.SetStart(road,4200);
        Check(FoodService.Advance(world,car,skilledCourier,money,now,()=>{},out mail) && skilledCourier.Experience==6 && skilledCourier.SkillExperienceRemainder==0.25m && skilledCourier.FoodApps["RU"].Reputation==6 && skilledCourier.FoodApps["RU"].ReputationRemainder==2500,"actual delivery pays skill bonuses and retains both fractional remainders");

        var brands=PhoneData.Countries(game).SelectMany(country=>GroceryBrand.For(country.Key)).ToArray();
        Check(brands.Length==447 && brands.All(brand=>brand.Count>=150) &&
            brands.Select(brand=>brand.Key).Distinct().Count()==brands.Length,"offline grocery catalog is complete and has unique app keys");
        Check(GroceryBrand.For("JP").Single(brand=>brand.Id=="Q259340").Name.Contains("Япония") &&
            GroceryBrand.For("TW").Single(brand=>brand.Id=="Q259340").Name.Contains("Тайвань"),"multinational brands show country names");
        world.Administration.Add(new AdministrativeArea("Россия",2,new[]{new GeoPoint[]{
            new Spot {X=-100,Y=-100},new Spot {X=100,Y=-100},new Spot {X=100,Y=6001},new Spot {X=-100,Y=6001}
        }},new GeoPoint[0][],"RU"));
        var chain=GroceryBrand.Find("RU/Q1768969");
        var other=GroceryBrand.Find("RU/Q940518");
        driver.BrandApps.Add(chain.Key,new TaxiAccount());
        driver.BrandApps.Add(other.Key,new TaxiAccount());
        venues[0].Tags["brand:wikidata"]=chain.Id;
        venues[0].Tags["opening_hours:kitchen"]="off";
        var stationShop=new Spot {Y=170,Name="Магазин при АЗС",Tags=new Dictionary<string,string>{
            {"shop","convenience"},{"brand:wikidata",chain.Id},{"opening_hours","24/7"}
        }};
        var station=new Spot {Y=160,Tags=new Dictionary<string,string>{{"amenity","fuel"},{"shop","convenience"},{"brand:wikidata",chain.Id}}};
        world.Addresses.RemoveAll(point=>point.OsmId==21);
        world.Places.Add(stationShop);
        world.Places.Add(station);
        world.Index();
        car.SetStart(road,0);
        Check(chain.CanWork(driver,"RU") && !chain.CanWork(driver,"BY") && chain.Matches(stationShop) && chain.Matches(station), "all tagged brand locations qualify");
        world.Places.Remove(stationShop);
        world.Places.Remove(station);
        world.Index();
        Check(
            chain.Nearest(world,car,_=>"RU",CancellationToken.None).OsmId==10,
            "registration selects the closest matching non-fuel store in the right country");
        chain.Account(driver).RegistrationPoint=chain.Nearest(world,car,_=>"RU",CancellationToken.None);
        profiles.Save(root);
        profiles=DriverProfiles.Load(root); driver=profiles.Active;
        var balance=money.Balance(driver,"RUB");
        Check(chain.Account(driver).RegistrationPoint.OsmId==10 &&
            !chain.Register(world,car,driver,money,now,()=>{}),"registration persists and requires arrival");
        car.SetStart(road,300);
        try { chain.Register(world,car,driver,money,now,()=>{throw new IOException();}); } catch(IOException) {}
        Check(!chain.Account(driver).Registered && chain.Account(driver).RegistrationPoint!=null &&
            money.Balance(driver,"RUB")==balance && driver.Mailbox.Count==2,"failed registration rolls back fee and mail");
        Check(chain.Register(world,car,driver,money,now,()=>profiles.Save(root)) &&
            !chain.Register(world,car,driver,money,now,()=>{}) && !other.Account(driver).Registered &&
            money.Balance(driver,"RUB")==balance-money.AdministrationFee("RU",20),
            "brand registration charges once and is independent of other apps");
        car.SetStart(road,0);
        var branded=FoodService.Generate(world,car,driver,money,_=>"RU",new Random(12),"RU",FoodCategory.Grocery,now,
            false,CancellationToken.None,chain).Single();
        Check(branded.BrandAppKey==chain.Key && branded.Pickup.OsmId==10 && branded.Dropoff.OsmId==20 &&
            branded.Payment==(order.Payment*73+50)/100,"delivery uses the matching branch and pays 73 percent");
        driver.FoodOrder=branded;
        chain.Account(driver).Reputation=95;
        car.SetStart(road,300);
        Check(FoodService.Advance(world,car,driver,money,now,()=>profiles.Save(root),out mail) && !mail,"brand pickup");
        car.SetStart(road,4200);
        Check(FoodService.Advance(world,car,driver,money,now,()=>profiles.Save(root),out mail) && mail &&
            chain.Account(driver).Reputation==100 && other.Account(driver).Reputation==0 &&
            driver.FoodApps["RU"].Reputation==25 && driver.Mailbox.Last().Sender==chain.Name,"brand delivery advances only its own rank");
        Check(branded.Describe(money,driver.CurrentNeeds).StartsWith("Забрать: ") &&
            order.Describe(money,driver.CurrentNeeds).StartsWith("Продуктовые магазины."),"only general food orders show their category");
        var hotel=new Spot {Name="Космос",OsmType="node",OsmId=901,Y=1250};
        var entrance=new Spot {Address="Ленина 1",Y=1252};
        Check(TaxiPoint.From(world,hotel,entrance).Label=="Космос, Ленина 1","venue label includes the known entrance address");
        hotel.Tags=new Dictionary<string,string>{{"addr:street","Ленина"},{"addr:housenumber","1"}};
        Check(TaxiPoint.From(world,hotel).Label=="Космос, Ленина 1","venue label includes address from OSM tags");
        Check(new TaxiPoint {Name="Ленина 1",Address="Ленина 1"}.Label=="Ленина 1","an address used as a name is not repeated");
        string settingsPath=Path.Combine(root,"LandmarkSettings.ini");
        var settings=LandmarkSettings.Load(settingsPath);
        Check(!settings.Address && !settings.Includes("Address") && LandmarkSettings.CategoryFor(entrance)=="Address",
            "address announcements and stand-alone address points are opt-in");
        settings.Address=true;
        settings.Toggle("Address");
        settings.Save(settingsPath);
        settings=LandmarkSettings.Load(settingsPath);
        Check(settings.Address && settings.Includes("Address"),"address announcement settings survive restart");
        Console.WriteLine("PASS grocery catalog, fuel exclusion, registration, recovery, branch orders, payment, independent reputation and addresses.");
    }
    static void CheckTaxiCategories(string game) {
        var bank=GameCurrencies.Load(game);
        var world=new World {Start=new Spot(),Location=new MapLocation(48,20,75000)};
        var mid=new Spot {Y=12000};
        Edge(world,world.Start,mid,411,1);
        Edge(world,mid,new Spot {Y=220000},412,1);
        var car=new Drive(world);
        var driver=new DriverProfile {Country="RU"}; driver.TaxiApps.Add("RU",new TaxiAccount {Registered=true});
        var pickup=new Spot {Y=300,Address="Адрес подачи",OsmType="node",OsmId=900,
            Tags=new Dictionary<string,string>{{"addr:city","Первый город"}}};
        var metro=new Spot {Y=1700,X=100,Name="Ближняя",Level=-1,OsmType="node",OsmId=901,
            Tags=new Dictionary<string,string>{{"railway","station"},{"station","subway"}}};
        var entrance=new Spot {Y=1670,X=12,OsmType="node",OsmId=902,
            Tags=new Dictionary<string,string>{{"railway","subway_entrance"}}};
        var farMetro=new Spot {Y=3500,Name="Дальняя",
            Tags=new Dictionary<string,string>{{"railway","station"},{"station","subway"}}};
        var terminal=new Spot {Y=5000,Name="Терминал",Tags=new Dictionary<string,string>{
            {"aeroway","terminal"},{"passenger","yes"}}};
        var hotel=new Spot {Y=500,Name="Гостиница",Tags=new Dictionary<string,string>{{"tourism","hotel"}}};
        var city=new Spot {Y=60400,Name="Другой город",Tags=new Dictionary<string,string>{{"place","town"}}};
        var address=new Spot {Y=60500,Address="Адрес назначения",Tags=new Dictionary<string,string>{{"addr:city",city.Name}}};
        world.Addresses.AddRange(new[]{pickup,address});
        world.Places.AddRange(new[]{metro,entrance,farMetro,terminal});
        world.Localities.Add(city);
        world.Index();
        Func<string,string> country=_=>"RU";
        Func<TaxiCategory,TaxiOrder[]> search=category=>TaxiService.Generate(world,car,driver,bank,country,new Random(7),"RU",category);
        Check(search(TaxiCategory.Standard).All(item=>item.Tariff==TaxiTariff.Economy) &&
            search(TaxiCategory.Transfer).Length==0 && search(TaxiCategory.Intercity).Length==0,
            "trainees can only receive economy orders");
        PhoneData.Account(driver,"RU").Reputation=40;
        var subway=search(TaxiCategory.Standard).Single(item=>item.Tariff==TaxiTariff.Metro);
        Check(subway.Dropoff.Name==metro.Name && subway.Dropoff.Resolve(world).Level==0 &&
            Math.Abs(subway.Dropoff.Resolve(world).Y-entrance.Y)<0.001 &&
            subway.Payment==TaxiService.Quote(bank,subway.TripMeters,"RUB",TaxiTariff.Metro,"RU"),
            "metro goes to the nearest station via its street-level entrance and uses its own fare");
        metro.Y=1100; world.Index();
        Check(search(TaxiCategory.Standard).All(item=>item.Tariff!=TaxiTariff.Metro),
            "pickup closer than 1 km to the nearest station is rejected rather than routed to a farther station");
        PhoneData.Account(driver,"RU").Reputation=179;
        world.Places.Add(hotel); world.Index();
        Check(search(TaxiCategory.Transfer).Length==0,"transfer stays locked before 180 reputation");
        PhoneData.Account(driver,"RU").Reputation=180;
        var transfer=search(TaxiCategory.Transfer).Single();
        Check(transfer.Tariff==TaxiTariff.Transfer && transfer.Pickup.Name==hotel.Name && transfer.Dropoff.Name==terminal.Name,
            "transfer pairs an airport terminal with a hotel");
        terminal.X=240; terminal.Level=4;
        var terminalDoor=new Spot {X=25,Y=5000,Name="Отправление",Entrance=true};
        world.Entrances.Add(terminalDoor);
        world.Index();
        var airportTransfer=search(TaxiCategory.Transfer).Single();
        var stop=airportTransfer.Dropoff.Resolve(world);
        Check(airportTransfer.Dropoff.Name==terminal.Name && airportTransfer.Dropoff.RoadAccessLevel==0 &&
            stop!=null && stop.Level==0 && Math.Abs(stop.X)<0.001 && Math.Abs(stop.Y-terminalDoor.Y)<0.001,
            "a multilevel terminal uses a car-accessible approach to its entrance and saves that approach");
        terminal.X=0; terminal.Level=0; world.Entrances.Remove(terminalDoor); world.Index();
        var progression=new[]{TaxiTariff.Economy,TaxiTariff.Metro,TaxiTariff.Comfort,TaxiTariff.Transfer,TaxiTariff.Intercity,TaxiTariff.Child,TaxiTariff.ComfortPlus,TaxiTariff.Business};
        var thresholds=new[]{0,40,100,180,280,400,550,750};
        for(int i=0;i<progression.Length;i++) {
            Check(TaxiRank.For(progression[i]).Threshold==thresholds[i] && TaxiRank.Current(thresholds[i]).Tariff==progression[i] &&
                (i==0 || TaxiRank.Current(thresholds[i]-1).Tariff==progression[i-1]),"taxi rank boundary "+progression[i]);
        }
        Check(TaxiRank.Progress(550).Contains("Откроется «Бизнес»"),"next rank follows new order");
        PhoneData.Account(driver,"RU").Reputation=279;
        pickup.Y=7000; world.Index();
        Check(search(TaxiCategory.Intercity).Length==0,"intercity stays locked before 280 reputation");
        PhoneData.Account(driver,"RU").Reputation=280;
        var intercity=search(TaxiCategory.Intercity).Single();
        Check(intercity.Tariff==TaxiTariff.Intercity && intercity.TripMeters>=50000 && intercity.TripMeters<=200000,
            "intercity traverses the loaded road graph between different settlements");
        Check(intercity.PickupMeters==7000,"intercity pickup can exceed 3 km");
        pickup.Y=10001; world.Index();
        Check(search(TaxiCategory.Intercity).Length==0,"intercity pickup cannot exceed 10 km");
        pickup.Y=7000; world.Index();
        var administratorAccount=PhoneData.Account(driver,"RU");
        administratorAccount.Reputation=0;
        Check(TaxiService.Generate(world,car,driver,bank,country,new Random(7),"RU",TaxiCategory.Transfer,true).Any() &&
            TaxiService.Generate(world,car,driver,bank,country,new Random(7),"RU",TaxiCategory.Intercity,true).Any() &&
            TaxiRank.For(TaxiTariff.Business).Available(0,true) && administratorAccount.Reputation==0 &&
            search(TaxiCategory.Intercity).Length==0,"administrator mode unlocks orders without changing reputation");
        administratorAccount.Registered=false;
        Check(TaxiService.Generate(world,car,driver,bank,country,new Random(7),"RU",TaxiCategory.Intercity,true).Length==0,
            "administrator mode still requires registration");
        administratorAccount.Registered=true;
        administratorAccount.Reputation=550;
        address.Tags["addr:city"]="Первый город";
        Check(search(TaxiCategory.Intercity).Length==0,"intercity cannot stay in the same settlement");
        Check(TaxiService.Quote(bank,2000,"USD",TaxiTariff.Economy)==500 &&
            TaxiService.Quote(bank,2000,"USD",TaxiTariff.Metro)==550 &&
            TaxiService.Quote(bank,2000,"USD",TaxiTariff.Comfort)==650,"metro fare lies between economy and comfort");
        Check(TaxiService.PickupBonus(bank,3000,"USD")==0 &&
            TaxiService.PickupBonus(bank,4000,"USD")==50 &&
            TaxiService.PickupBonus(bank,10000,"USD")==350,"distant pickup bonus is proportional to the excess");
        var station=new Spot {Y=2700,Name="Вокзал",Tags=new Dictionary<string,string>{
            {"railway","station"},{"wikidata","Q801196"}}};
        world.Places.Add(station);
        world.Places.AddRange(Enumerable.Range(0,300).Select(i=>new Spot { X=200+i*50,Y=5000,Name="Аэродром "+i,
            Tags=new Dictionary<string,string>{{"aeroway","aerodrome"},{"passenger","yes"},{"name","Аэродром "+i}} }));
        world.Index();
        Check(Enumerable.Range(0,20).All(seed=>TaxiService.Generate(world,car,driver,bank,country,new Random(seed),"RU",
            TaxiCategory.Transfer).Any(item=>item.Pickup.Name==terminal.Name || item.Dropoff.Name==terminal.Name)),
            "transfer results reserve a reachable airport even alongside a station and hundreds of airports without road approaches");
        var club=new Spot {Y=5200,Name="Аэроклуб",Tags=new Dictionary<string,string>{
            {"aeroway","aerodrome"},{"aerodrome:type","airfield"}}};
        var cargo=new Spot {Y=5300,Name="Грузовой терминал",Tags=new Dictionary<string,string>{
            {"aeroway","terminal"},{"terminal","cargo"}}};
        var passengerAerodrome=new Spot {Y=6000,Name="Пассажирский аэропорт",Tags=new Dictionary<string,string>{
            {"aeroway","aerodrome"},{"iata","ABC"}}};
        var untaggedTerminal=new Spot {Y=6100,Name="Пассажирский терминал",Tags=new Dictionary<string,string>{{"aeroway","terminal"}}};
        world.Places.AddRange(new[]{club,cargo,passengerAerodrome,untaggedTerminal});
        world.Index();
        Check(!TaxiService.Terminal(world,club) && !TaxiService.Terminal(world,cargo) &&
            TaxiService.Terminal(world,passengerAerodrome) && TaxiService.Terminal(world,untaggedTerminal),
            "a transfer excludes aviation clubs and cargo terminals but accepts evidence of passenger aviation");
        hotel.Tags["addr:city"]="Первый город";
        var outsideStation=new Spot {Y=3800,Name="Чужой автовокзал",Tags=new Dictionary<string,string>{
            {"amenity","bus_station"},{"addr:city","Второй город"}}};
        var localStation=new Spot {Y=4700,Name="Местный автовокзал",Tags=new Dictionary<string,string>{
            {"amenity","bus_station"},{"addr:city","Первый город"}}};
        world.Places.Clear();
        world.Places.AddRange(new[]{hotel,club,cargo,outsideStation,localStation});
        world.Index();
        Check(Enumerable.Range(0,20).All(seed=>TaxiService.Generate(world,car,driver,bank,country,new Random(seed),"RU",
            TaxiCategory.Transfer).First().Dropoff.Name==localStation.Name),"transfers prioritize a station in the pickup city");
        localStation.Tags.Remove("amenity");
        localStation.Tags["building"]="train_station";
        localStation.OsmId=303; localStation.OsmType="relation"; localStation.X=120;
        world.LongDistanceStops.Add(Tuple.Create("relation",303L));
        var stationDoor=new Spot {X=19,Y=localStation.Y,Name="Вход",Entrance=true};
        world.Entrances.Add(stationDoor); world.Index();
        var stationTransfer=search(TaxiCategory.Transfer).First();
        Check(stationTransfer.Dropoff.Name==localStation.Name && stationTransfer.Dropoff.RoadAccessLevel==0 &&
            Math.Abs(stationTransfer.Dropoff.Resolve(world).X)<0.001,
            "a confirmed rail terminal building uses the road near an entrance");
        world.Entrances.Remove(stationDoor);
        world.Places.Remove(localStation); world.Index();
        Check(search(TaxiCategory.Transfer).Any(item=>item.Dropoff.Name==outsideStation.Name),
            "transfers fall back to another city when there is no suitable local station");
        using(var cancel=new System.Threading.CancellationTokenSource()) {
            cancel.Cancel();
            bool cancelled=false;
            try { TaxiService.Generate(world,car,driver,bank,country,new Random(7),"RU",TaxiCategory.Transfer,
                cancel:cancel.Token); }
            catch(OperationCanceledException) { cancelled=true; }
            Check(cancelled,"taxi generation can be interrupted");
        }
        world.Places.Clear();
        world.Addresses.Clear();
        world.Addresses.AddRange(new[]{new Spot { Y=4000,Address="Дальняя подача" },
            new Spot { Y=8500,Address="Назначение" }});
        world.Index();
        foreach(int seed in Enumerable.Range(0,30)) {
            bool extended=new Random(seed).Next(100)<15;
            var orders=TaxiService.Generate(world,car,driver,bank,country,new Random(seed),"RU",TaxiCategory.Standard);
            Check(extended ? orders.Any(item=>item.PickupMeters==4000 &&
                item.Payment==TaxiService.Quote(bank,item.TripMeters,"RUB",item.Tariff,"RU")+TaxiService.PickupBonus(bank,4000,"RUB","RU")) :
                orders.Length==0,"a standard order with a distant pickup is rare and includes the bonus in its final fare");
        }
        Check(new[]{TaxiTariff.Economy,TaxiTariff.Metro,TaxiTariff.Comfort,TaxiTariff.Child,TaxiTariff.ComfortPlus,TaxiTariff.Business}
            .Select(tariff=>new TaxiOrder {QuotedExperience=TaxiService.QuoteExperience(tariff,8000)}.ExperienceReward)
            .SequenceEqual(new[]{9,10,11,12,13,14}),"standard tariffs apply their agreed experience multipliers");
        Check(TaxiService.QuoteExperience(TaxiTariff.Transfer,60000)==29 &&
            new[]{50000,100000,150000,200000}.Select(meters=>TaxiService.QuoteExperience(TaxiTariff.Intercity,meters))
            .SequenceEqual(new[]{30m,40m,50m,60m}),"transfer and intercity experience follow route length beyond the standard cap");
        Check(new DriverNeeds {Hunger=90,Thirst=70}.TaxiExperience(TaxiService.QuoteExperience(TaxiTariff.Metro,8000))==5 &&
            new DriverNeeds {Hunger=70}.TaxiExperience(TaxiService.QuoteExperience(TaxiTariff.Intercity,100000))==34,
            "penalties apply before the only rounding operation");
        var saved=JsonSerializer.Deserialize<TaxiOrder>(JsonSerializer.Serialize(new TaxiOrder {QuotedExperience=9.9m,PickupExperience=5},DriverProfiles.SaveFormat),DriverProfiles.SaveFormat);
        Check(saved.BaseExperience==9.9m && saved.AwardedExperience==5 &&
            JsonSerializer.Deserialize<TaxiOrder>("{\"Tariff\":7,\"TripMeters\":100000}").BaseExperience==12,
            "decimal quotes survive reload and legacy orders retain their original reward");
    }
    static void CheckTransferStations() {
        string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"transfer-stations.osm");
        File.WriteAllText(file,@"<osm version='0.6'>
          <node id='1' lat='0' lon='0'/><node id='2' lat='0' lon='0.03'/>
          <node id='3' lat='0' lon='0.010'><tag k='railway' v='station'/></node>
          <node id='4' lat='0' lon='0.011'><tag k='railway' v='stop'/></node>
          <node id='5' lat='0' lon='0.012'><tag k='railway' v='station'/></node>
          <node id='6' lat='0' lon='0.013'><tag k='railway' v='station'/><tag k='station' v='subway'/></node>
          <node id='7' lat='0' lon='0.014'><tag k='railway' v='station'/><tag k='wikidata' v='Q801196'/></node>
          <node id='8' lat='0' lon='0.015'><tag k='building' v='train_station'/><tag k='name' v='Вокзал'/></node>
          <node id='9' lat='0' lon='0.016'><tag k='building' v='train_station'/><tag k='name' v='Малая станция'/></node>
          <way id='10'><nd ref='1'/><nd ref='2'/><tag k='highway' v='primary'/></way>
          <relation id='20'><member type='node' ref='3' role=''/><member type='node' ref='4' role='stop'/>
            <member type='node' ref='8' role=''/>
            <tag k='type' v='public_transport'/><tag k='public_transport' v='stop_area'/></relation>
          <relation id='21'><member type='node' ref='4' role='stop'/><member type='node' ref='5' role=''/>
            <member type='node' ref='6' role='stop'/><tag k='type' v='route'/><tag k='route' v='train'/>
            <tag k='service' v='long_distance'/></relation>
          </osm>");
        string index=file+".bin";
        for(int pass=0;pass<2;pass++) {
            var world=MapImport.Load(new[]{file},0,0,_=>{},addressIndex:index);
            var eligible=world.AllPlaces.Where(point=>TaxiService.Terminal(world,point)).Select(point=>point.OsmId).OrderBy(id=>id);
            Check(eligible.SequenceEqual(new long[]{3,7,8}),"transfer accepts linked long-distance stations and buildings, excluding metro, pass-through and unverified stations");
        }
    }
    static void CheckNewMechanics(string game) {
        string directory=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"new-mechanics")).FullName;
        string path=Path.Combine(directory,"roads.osm");
        File.WriteAllText(path,@"<osm version='0.6'>
          <node id='1' lat='0' lon='0'/><node id='2' lat='0' lon='0.01'/>
          <node id='3' lat='0' lon='0.005'><tag k='addr:street' v='Main'/><tag k='addr:housenumber' v='5'/><tag k='addr:city' v='Minneapolis'/><tag k='addr:city:ru' v='Миннеаполис'/><tag k='addr:country' v='US'/></node>
          <node id='6' lat='0.00001' lon='0.004'><tag k='amenity' v='fuel'/><tag k='name' v='Diesel'/><tag k='opening_hours' v='24/7'/><tag k='addr:country' v='US'/><tag k='fuel:diesel' v='yes'/></node>
          <node id='4' lat='0.00001' lon='0.008'><tag k='amenity' v='fuel'/><tag k='name' v='Station'/><tag k='addr:country' v='US'/><tag k='fuel:octane_92' v='yes'/></node>
          <way id='10'><nd ref='1'/><nd ref='2'/><tag k='highway' v='primary'/><tag k='lanes' v='4'/><tag k='lanes:forward' v='2'/><tag k='lanes:backward' v='2'/><tag k='name' v='Main'/><tag k='custom:test' v='keep'/></way>
        </osm>");
        string index=Path.Combine(directory,"address.bin");
        var map=MapImport.Load(new[]{path},0,0,_=>{},addressIndex:index);
        Check(map.RoadTags(10)["custom:test"]=="keep" && File.Exists(index+RoadTagStore.Suffix),"all source road tags stored on disk");
        var reopened=MapImport.Load(new[]{path},0,0,_=>{},addressIndex:index);
        Check(reopened.RoadTags(10)["lanes:forward"]=="2","road tags survive cache reload");
        Check(DriverProfiles.RandomBases(reopened,"US","Миннеаполис",new Random(3)).Count==1 &&
            DriverProfiles.RandomBases(reopened,"US","MissingCity",new Random(3)).Count==0,"random base by translated locality");
        var road=map.Junctions.SelectMany(p=>p.Roads).First(r=>r.MappedForward);
        var car=new Drive(map); car.SetStart(road,0);
        car.RestoreFuel(10);
        Check(!car.AddFuel(FuelKind.Diesel,10) && car.FuelLiters==10 &&
            car.AddFuel(FuelKind.AI92,10) && car.FuelLiters==20 &&
            !FuelPrices.Compatible(FuelKind.Diesel,FuelKind.AI92),"incompatible tank fuel is rejected");
        int opposite=road.Rules.FirstLane>1 ? road.Rules.FirstLane-1 : road.Rules.LastLane+1;
        car.RestoreParked(road,0,road.Rules.Center(opposite,road.HalfWidth),20);
        Check(car.CurrentFlow==LaneFlow.WithTraffic && car.DirectionLaneNumber>=1,"old opposing lane parking restored to own direction");
        int edgeLane=road.Rules.FirstLane>1 ? road.Rules.FirstLane : road.Rules.LastLane;
        car.RestoreParked(road,0,road.Rules.Center(edgeLane,road.HalfWidth),20);
        int side=road.Rules.FirstLane>1 ? -1 : 1;
        for(int i=0;i<100;i++) car.Tick(0.03,true,false,false,steerPressed:i%10==0 ? side : 0);
        Check(car.CurrentFlow!=LaneFlow.Oncoming && !road.Rules.Describe(car.Lateral,road.HalfWidth).Contains("Навстречу"),"opposing lane entry disabled");
        car.Speed=0; car.SetStart(road,0); car.RestoreFuel(0);
        var money=GameCurrencies.Load(game);
        var market=new FuelPrices(game);
        var fuelPlan=RoadsidePlan.Find(map,car,"US",true,_=>null);
        var towPlan=RoadsidePlan.Find(map,car,"US",false,_=>null);
        Check(fuelPlan!=null && towPlan!=null && towPlan.Station.Name=="Station","roadside services locate routable fuel station");
        var midnight=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        Check(RoadsidePlan.Find(map,car,"US",false,_=>null,midnight)==null,"no towing to closed station");
        Check(RoadsidePlan.Find(map,car,"US",false,_=>null,midnight.AddHours(12))!=null,"open fuel station available at arrival");
        var sample=new RoadsidePlan {Country="US",Meters=10000};
        Check(sample.Price(money,market,"USD",FuelKind.AI92,true)==7000+market.Cost(money,"US","USD",FuelKind.AI92,20) &&
            sample.Price(money,market,"USD",FuelKind.AI92,false)==3000,"roadside service prices use fixed distance fees");
        string settings=Path.Combine(directory,"SpeechSettings.ini");
        File.WriteAllText(settings,"Rate=10");
        var speech=SpeechSettings.Load(settings);
        Check(speech.RatePercent>300 && speech.NativeRate==10,"legacy SAPI rate migration");
        speech.RatePercent=600; speech.Save(settings);
        Check(SpeechSettings.Load(settings).RatePercent==600 && speech.ExtraRate>1.8,"accelerated SAPI settings persist");
        Check(!SpeechSettings.Load(settings).HideWeakRadioStations,"old settings show weak radio stations by default");
        speech.HideWeakRadioStations=true; speech.Save(settings);
        Check(SpeechSettings.Load(settings).HideWeakRadioStations,"radio signal filter persists");
        Check(speech.AutomaticHints && speech.EffectsEnabled && speech.EnvironmentEnabled,"legacy sound and hint defaults");
        for(int mask=0;mask<8;mask++) {
            speech.AutomaticHints=(mask&1)!=0;
            speech.EffectsEnabled=(mask&2)!=0;
            speech.EnvironmentEnabled=(mask&4)!=0;
            speech.Save(settings);
            var saved=SpeechSettings.Load(settings);
            Check(saved.AutomaticHints==speech.AutomaticHints && saved.EffectsEnabled==speech.EffectsEnabled &&
                saved.EnvironmentEnabled==speech.EnvironmentEnabled && saved.RatePercent==600 && saved.HideWeakRadioStations,
                "independent hints, effects and ambient sound choices persist");
        }
        // This exercises the fallback dispatcher without playing audio or calling NVDA.
        var context=SynchronizationContext.Current;
        try {
            var pending=new System.Windows.Forms.WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(pending);
            using var player=new FastSapiSpeech();
            int failures=0;
            foreach(int rate in new[]{100,600}) {
                int previous=failures;
                player.Say("Test",new SpeechSettings {Volume=101,RatePercent=rate},true,()=>failures++);
                var until=Environment.TickCount64+6000;
                while(failures==previous && Environment.TickCount64<until) {
                    System.Windows.Forms.Application.DoEvents(); Thread.Sleep(10);
                }
                Check(failures==previous+1,"SAPI failure must fall back exactly once");
            }
            player.Say("Interrupted",new SpeechSettings {Volume=101},true,()=>failures++);
            player.Quiet();
            Thread.Sleep(50);
            System.Windows.Forms.Application.DoEvents();
            Check(failures==2,"do not replay a cancelled utterance");
        } finally { SynchronizationContext.SetSynchronizationContext(context); }
        Console.WriteLine("PASS SAPI failure fallback and interruption.");
        var input=Enumerable.Range(0,22050).Select(n=>(short)(Math.Sin(n*2*Math.PI*180/22050)*10000)).ToArray();
        var compressed=FastSapiSpeech.Compress(input,2);
        Check(compressed.Length==11025 && compressed.Any(x=>x!=0),"fast SAPI audio time compression");
        var ending=Enumerable.Range(0,44100*4).Select(n=>(short)(n>=44100*4-441 ? 7456 : Math.Sin(n*2*Math.PI*180/44100)*10000)).ToArray();
        var accelerated=FastSapiSpeech.Compress(ending,1.9,44100);
        Check(accelerated.Length==(int)Math.Round(ending.Length/1.9) && accelerated.Skip(accelerated.Length-441).All(x=>x==7456),"accelerated SAPI preserves the complete final audio window");
        var names=new Dictionary<string,string>{{"name","Minsk"},{"name:en","Minsk"},{"name:ru","Минск"},{"addr:street:ru","Советская"},{"addr:street:en","Soviet Street"}};
        Check(GameLanguage.Code=="ru" && MapNames.First(names)=="Минск" && MapNames.Preferred(names,"addr:street")=="Советская","map names follow the Russian game language");
        names.Remove("name:ru"); names["name"]="Мінск";
        Check(MapNames.First(names)=="Minsk","English fallback when Russian translation is missing");
        MapNames.LocalNames=true;
        try { Check(MapNames.First(names)=="Мінск","local map language preference remains available"); }
        finally { MapNames.LocalNames=false; }
        var languageRoot=Path.Combine(game,"language-settings-test");
        Directory.CreateDirectory(languageRoot);
        try {
            GameLanguage.Load(languageRoot);
            Check(GameLanguage.Choice==null && GameLanguage.Code=="ru","first launch keeps Russian as the default");
            var russianBank=CitizenshipBank.Load(game);
            var russianChangeLog=GameWindow.ReadChangeLog();
            var bilingualLetter=new PhoneLetter {Subject="Регистрация завершена",Body="Ваш профиль активирован.",
                EnglishSubject="Registration complete",EnglishBody="Your profile is active."};
            var restoredLetter=System.Text.Json.JsonSerializer.Deserialize<PhoneLetter>(
                System.Text.Json.JsonSerializer.Serialize(bilingualLetter));
            Check(restoredLetter.DisplayBody==bilingualLetter.Body,"saved mail displays its Russian version");
            string languageSettings=Path.Combine(languageRoot,"SpeechSettings.ini");
            File.WriteAllText(Path.Combine(languageRoot,"Language.txt"),"en");
            File.WriteAllText(languageSettings,"Volume=42");
            GameLanguage.ReadPreference(languageRoot);
            Check(GameLanguage.Code=="en" && File.Exists(Path.Combine(languageRoot,"Language.txt")) &&
                File.ReadAllText(languageSettings)=="Volume=42","startup and updater read the language without modifying preferences");
            GameLanguage.Load(languageRoot);
            Check(GameLanguage.Choice=="en" && !File.Exists(Path.Combine(languageRoot,"Language.txt")) &&
                SpeechSettings.Load(languageSettings).Volume==42,"legacy language migrates without losing settings");
            var savedSpeech=SpeechSettings.Load(languageSettings);
            savedSpeech.Volume=56;
            savedSpeech.Save(languageSettings);
            GameLanguage.Load(languageRoot);
            Check(GameLanguage.Choice=="en" && SpeechSettings.Load(languageSettings).Volume==56,"speech settings preserve language");
            Check(UpdateOffer.FormatNotes("## ru\n- Изменение\n\n## en\n- English change")=="- English change","English release notes select only English");
            GameLanguage.Save(languageRoot,GameLanguage.English);
            GameLanguage.Load(languageRoot);
            Check(restoredLetter.DisplaySubject=="Registration complete" && restoredLetter.DisplayBody=="Your profile is active.",
                "saved bilingual mail switches to English without changing the saved message");
            Check(LaneSignals.Describe(LaneSignal.Open,false,false)=="Reversible lane. Open in your direction." &&
                new RoadControl {Kind=ControlKind.Railway,Barrier=true}.Label=="Gated railroad crossing" &&
                EnvironmentTags.Label(Surrounding.Motorway)=="Motorway",
                "English road reports use translated lane, crossing and surroundings labels");
            names["name:ru"]="Минск";
            var englishBank=CitizenshipBank.Load(game);
            var international=PhoneData.Countries(game);
            bool ContainsRussianText(string value) => System.Text.RegularExpressions.Regex.IsMatch(value,@"[А-Яа-яЁё]");
            Check(OrderPool.Next(DateTimeOffset.UnixEpoch.AddHours(23).AddMinutes(59),true,true)=="New offers at 12:00:00 AM." &&
                GameLanguage.ClockTime(DateTimeOffset.UnixEpoch.AddHours(13),true,hourOnly:true)=="1 PM" &&
                OrderPool.Next(DateTimeOffset.UnixEpoch.AddHours(12),true)=="New offers at 12:05 PM.","English midnight, noon and alarm selector");
            LocalizationSmoke.Run(game);
            var englishMoney=GameCurrencies.Load(game);
            foreach(var region in MapManager.CatalogLines(game,"Regions.tsv").Select(line=>line.Split('\t')))
                Check(!ContainsRussianText(MapManager.RegionName(region[1],region[2])),"English map name for "+region[1]);
            foreach(var region in MapManager.CatalogLines(game,"GeofabrikMaps.tsv").Select(line=>line.Split('\t')))
                Check(!ContainsRussianText(MapManager.RegionName(region[3],region[4])),"English download name for "+region[3]);
            foreach(long reputation in new long[]{0,25,40,70,100,140,180,240,280,400,550,750,1500}) {
                Check(!ContainsRussianText(TaxiRank.Progress(reputation)) && !ContainsRussianText(FoodRank.Progress(reputation)) &&
                    !ContainsRussianText(GroceryBrand.Progress(reputation)),"English reputation report at "+reputation);
            }
            foreach(string code in englishMoney.Codes)
                Check(!ContainsRussianText(englishMoney.CurrencyLabel(code)),"English currency label for "+code);
            foreach(var book in Skills.Books) {
                Check(!book.CreateCard().Any(ContainsRussianText),"English book card for "+book.Kind);
                for(int skillLevel=0;skillLevel<=5;skillLevel++)
                    Check(!ContainsRussianText(Skills.Effect(book.Kind,skillLevel)),"English skill effect for "+book.Kind);
            }
            foreach(string originalMessage in new[]{"Загрузка карт. Файлов: 3. Пробел — ход загрузки.",
                "10 USD. Начислено опыта: 4. Репутация: плюс 2.","Почта. Непрочитанных: 7", "Apps: Такси.ru, Еда.by!", "Первичное гражданство, оформлено по заявлению", "London: Назад. Настройки"}) {
                string translatedSample=InterfaceText.Translate(originalMessage);
                Check(!ContainsRussianText(translatedSample) && originalMessage.Where(char.IsDigit).SequenceEqual(translatedSample.Where(char.IsDigit)),
                    "English compound message preserves values: "+translatedSample);
            }
            foreach(var country in international) {
                var original=russianBank.Questions(country.Key);
                var translated=englishBank.Questions(country.Key);
                Check(original.Length==CitizenshipBank.QuestionCount && translated.Length==original.Length &&
                    original.Zip(translated).All(pair=>pair.First.Id==pair.Second.Id &&
                        pair.First.Correct==pair.Second.Correct && pair.Second.Options.Length==4 &&
                        !ContainsRussianText(pair.Second.Text) && !pair.Second.Options.Any(ContainsRussianText)),
                    "English citizenship questions preserve the answer key for "+country.Key);
            }
            Check(GameLanguage.LocalizedRows("TaxiDescriptions.en.tsv",2,0).Keys.ToHashSet()
                .SetEquals(international.Select(country=>country.Key)),"English taxi descriptions cover the country catalogue");
            var englishChangeLog=GameWindow.ReadChangeLog();
            Check(englishChangeLog.Length==russianChangeLog.Length &&
                englishChangeLog.Zip(russianChangeLog).All(pair=>pair.First[0].StartsWith("Version ",StringComparison.Ordinal) &&
                    pair.First[0][7..].Trim()==pair.Second[0][7..].Trim() && pair.First[1]!=pair.Second[1]),
                "the English changelog has the same releases with translated notes");
            using(var menu=new MenuListBox()) {
                menu.Items.Add("Настройки");
                Check(GameLanguage.Code=="en" && MapNames.First(names)=="Minsk" && MapNames.Preferred(names,"addr:street")=="Soviet Street" &&
                    menu.GetItemText(menu.Items[0])=="Settings" && Equals(menu.Items[0],"Настройки"),
                    "English language persists, translates menu captions and prefers English map names");
            }
            GameLanguage.Save(languageRoot,GameLanguage.Russian);
            Check(UpdateOffer.FormatNotes("## ru\n- Изменение\n\n## en\n- English change")=="- Изменение","Russian release notes select only Russian");
            GameLanguage.Load(languageRoot);
            Check(GameLanguage.Code=="ru" && MapNames.First(names)=="Минск","switching back to Russian restores map name preferences");
        } finally {
            File.Delete(Path.Combine(languageRoot,"SpeechSettings.ini"));
            GameLanguage.Load(languageRoot);
        }
        Console.WriteLine("PASS random base indexes, source road tags, opposing lane rejection, fuel compatibility, roadside quotes and SAPI speed");
    }
    static void CheckTrolleyAudio(string game) {
        var mix=new AudioMix(Path.Combine(game,"Audio"));
        var reference=new AudioMix(Path.Combine(game,"Audio"));
        var a=new short[AudioMix.Rate];
        var b=new short[a.Length];
        Action render=()=>{
            mix.Render(a,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
            reference.Render(b,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
        };
        foreach(double bend in new[]{0d,4d,15d,45d,-45d}) {
            var track=new TransitPath();
            track.Add(new TransitStop {Lat=-.001,Lon=0});
            track.Add(new TransitStop {Lat=0,Lon=0});
            track.Add(new TransitStop {Lat=.001,Lon=.001*Math.Tan(bend*Math.PI/180)});
            float curve=track.TramCurve(track.Meters[1],track.Points[1]);
            Check(Math.Abs(bend)<6?curve==0:Math.Abs(bend)>21?curve==1:curve>0 && curve<1,"tram curve angle");
            Check(track.TramCurve(20,track.Position(20))==0,"straight before bend");
        }
        mix.Vehicle=reference.Vehicle=4;
        mix.TramCurve=1;
        render();
        Check(a.SequenceEqual(b),"no wheel squeal when stopped");
        mix.Motion=reference.Motion=8;
        for(int i=0;i<10;i++) {render();if(i==2)Check(!a.SequenceEqual(b),"moving tram on curve");}
        mix.TramCurve=0;
        for(int i=0;i<3;i++)render();
        Check(a.SequenceEqual(b),"tram squeal fades on straight");
        mix=new AudioMix(Path.Combine(game,"Audio"));
        reference=new AudioMix(Path.Combine(game,"Audio"));
        var tram=TransitSpec.All.Single(s=>s.Mode=="tram");
        Check(tram.HornSound==Cue.TramBell && TransitSpec.All.Where(s=>s!=tram).All(s=>
            s.HornSound==(s.Mode=="subway"?Cue.MetroHorn:s.Rail?Cue.RailBell:Cue.Horn)),"tram-only horn");
        mix.Play(tram.HornSound,0,true);
        reference.Play(Cue.RailBell,0,true);
        render();
        Check(a.Any(x=>Math.Abs((int)x)>100) && b.Any(x=>x!=0) && !a.SequenceEqual(b),"tram bell distinct from crossing");
        for(int i=0;i<3;i++)render();
        foreach(bool opening in new[]{true,false}) {
            var cue=tram.DoorSound(opening);
            Check(cue==(opening?Cue.TramOpen:Cue.TramClose) &&
                TransitSpec.All.Where(s=>s!=tram).All(s=>s.DoorSound(opening)!=cue),"dedicated tram door sounds");
            mix.Play(cue,-1);
            reference.Play(cue,1);
            render();
            Check(a.Any(x=>x!=0) && a.Where((x,i)=>i%2==1).All(x=>x==0) &&
                b.Where((x,i)=>i%2==0).All(x=>x==0) &&
                a.Where((x,i)=>i%2==0).SequenceEqual(b.Where((x,i)=>i%2==1)),"tram doors follow platform side");
            for(int i=0;i<5;i++)render();
        }
        mix.Play(Cue.TramOpen,1);
        render();
        mix.Play(Cue.TramClose,-1);
        render();
        Check(a.Skip(2000).Where((x,i)=>i%2==1).All(x=>x==0),"accelerated closing fades opening");
        mix=new AudioMix(Path.Combine(game,"Audio"));
        reference=new AudioMix(Path.Combine(game,"Audio"));
        foreach(bool start in new[]{false,true}) {
            mix.Play(tram.PowerSound(!start),0);
            render();
            mix.Play(tram.PowerSound(start),0);
            reference=new AudioMix(Path.Combine(game,"Audio"));
            reference.Play(tram.PowerSound(start),0);
            render();
            Check(a.Skip(1000).SequenceEqual(b.Skip(1000)) && b.Any(x=>Math.Abs((int)x)>100),"tram power interruption");
        }
        mix.Vehicle=4;
        for(int i=0;i<10;i++)render();
        for(int i=0;i<30;i++) {
            render();
            Check(a.Any(x=>Math.Abs((int)x)>50) && a.All(x=>Math.Abs((int)x)<6000),"tram ventilation at rest");
        }
        mix.Vehicle=0;
        render();
        Check(a.Skip(a.Length-2000).All(x=>Math.Abs((int)x)<5),"tram ventilation fades after power off");
        mix=new AudioMix(Path.Combine(game,"Audio"));
        reference=new AudioMix(Path.Combine(game,"Audio"));
        mix.Play(Cue.TrolleyOn,0);
        render();
        mix.Play(Cue.TrolleyOff,0);
        reference.Play(Cue.TrolleyOff,0);
        render();
        Check(a.Skip(1000).SequenceEqual(b.Skip(1000)) && a.Any(x=>Math.Abs((int)x)>100),"shutdown interrupts trolley startup");
        mix.Play(Cue.TrolleyOn,0);
        reference=new AudioMix(Path.Combine(game,"Audio"));
        reference.Play(Cue.TrolleyOn,0);
        render();
        Check(a.Skip(1000).SequenceEqual(b.Skip(1000)),"restart interrupts trolley shutdown");
        mix.Vehicle=3;
        for(int i=0;i<6;i++)render();
        for(int i=0;i<20;i++) {
            render();
            Check(a.Any(x=>Math.Abs((int)x)>80) && a.All(x=>Math.Abs((int)x)<8000),"steady trolley fan");
        }
        mix.Vehicle=0;
        render();
        Check(a.Skip(a.Length-2000).All(x=>Math.Abs((int)x)<5),"trolley fan fades after power off");
        mix.Vehicle=4;
        mix.Motion=14;
        Func<float,double> energy=acceleration=>{
            mix.TrolleyAcceleration=acceleration;
            for(int i=0;i<4;i++)render();
            return a.Sum(x=>(double)x*x);
        };
        mix.Motion=6;
        for(int i=0;i<9;i++)render();
        Check(mix.TramJointCount==4,"tram joint every six metres");
        mix.Motion=12;
        for(int i=0;i<4;i++)render();
        Check(mix.TramJointCount==8,"tram cadence follows speed");
        mix.Motion=0;
        for(int i=0;i<4;i++)render();
        Check(mix.TramJointCount==8,"no new tram joints at rest");
        mix.Motion=14;
        double tramDrive=energy(1.3f), tramCoast=energy(-.18f), tramBrake=energy(-2.3f);
        Check(tramDrive>tramCoast && tramBrake>tramCoast,"tram traction and braking distinct from coasting");
        mix.Motion=0;
        energy(0);
        Check(a.All(x=>Math.Abs((int)x)<6000),"tram idle after braking");
        mix.Vehicle=3;
        mix.Motion=14;
        double drive=energy(1.3f), coast=energy(-.18f), braking=energy(-2.3f);
        Check(mix.TramJointCount==0,"tram joints reset outside tram");
        Check(drive>coast*1.1 && braking>coast*1.1,"trolley traction and regeneration distinct from coasting");
        mix.Motion=0;
        Check(energy(0)<coast,"trolley returns to ventilation at rest");
        Console.WriteLine("PASS trolleybus power, ventilation, traction, coasting and braking");
    }
    static void CheckBusAudio(string game) {
        var mix=new AudioMix(Path.Combine(game,"Audio")) {Vehicle=1};
        var buffer=new short[AudioMix.Rate*2];
        Action<float,float> render=(speed,load)=>{
            mix.Motion=speed;
            mix.BusThrottle=load;
            mix.Render(buffer,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
            Check(buffer.Any(x=>Math.Abs((int)x)>100) && buffer.All(x=>Math.Abs((int)x)<32767),"bus signal");
        };
        render(0,0);
        Check(mix.BusRate==1,"bus idle");
        for(int i=1;i<=14;i++)render(16.667f*i/14,1);
        Check(mix.BusRate>1.5 && mix.BusRate<=1.581,"bus acceleration");
        render(16.667f,.35f);
        double cruise=mix.BusRate;
        render(16.667f,0);
        Check(cruise<1.5 && mix.BusRate<cruise,"bus coasting");
        for(int i=6;i>=0;i--)render(16.667f*i/7,0);
        render(0,0);
        Check(mix.BusRate<1.01,"bus return to idle");
        Console.WriteLine("PASS bus idle, acceleration, cruise, coast and stop");
    }
    static void CheckMetroAudio(string game) {
        var mix=new AudioMix(Path.Combine(game,"Audio")) {Vehicle=5};
        Func<float,float,short[]> render=(speed,acceleration)=>{
            mix.Motion=speed;
            mix.MetroAcceleration=acceleration;
            var samples=new short[AudioMix.Rate*2];
            mix.Render(samples,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
            return samples;
        };
        foreach(int rate in new[]{1,10}) {
            mix.MetroDistance=0;
            foreach(float acceleration in new[]{1.2f,-.18f,-1.5f}) {
                for(int second=0;second<4;second++) {
                    mix.MetroDistance+=12*rate;
                    var samples=render(12,acceleration);
                    Check(samples.Any(x=>Math.Abs((int)x)>200),"metro motion remains audible");
                }
            }
            render(0,0);
            mix.Vehicle=0;
            Check(render(0,0).All(x=>x==0),"no metro sound after power off");
            mix.Vehicle=5;
        }
        mix.Motion=16;
        var buffer=new short[AudioMix.Rate*2];
        Action renderTunnel=()=>mix.Render(buffer,false,false,false,RoadSound.Asphalt,0,false,1,
            context:RoadContext.Tunnel,engineRunning:false);
        Func<bool> stereo=()=>Enumerable.Range(0,AudioMix.Rate).Any(i=>buffer[2*i]!=buffer[2*i+1]);
        for(int i=0;i<40;i++) {
            renderTunnel();
            Check(!stereo(),"no passing train on single track");
        }
        mix.MetroPassingSide=-1;
        bool passed=false;
        for(int i=0;i<42 && !passed;i++) {
            renderTunnel();
            passed=stereo();
        }
        Check(passed,"passing train in tunnel");
        mix.MetroStation=1;
        mix.Motion=0;
        renderTunnel();
        renderTunnel();
        Check(!stereo(),"passing train fades at the platform");
        mix.Vehicle=0;
        mix.Play(Cue.MetroBoard,1,delayMs:3800);
        mix.Play(Cue.MetroClose,-1);
        for(int i=0;i<9;i++) {
            var closing=render(0,0);
            Check(!closing.Where((sample,index)=>index%2==1).Any(sample=>sample!=0),
                "accelerated departure cancels pending steps");
        }
        Console.WriteLine("PASS metro traction, braking, 10x distance jumps, tunnel, single track, platform and accelerated departure.");
    }
    static void CheckClippedFerry() {
        var folder=Directory.CreateTempSubdirectory("ad-ferry-");
        try {
            var west=Path.Combine(folder.FullName,"west.osm");
            var east=Path.Combine(folder.FullName,"east.osm");
            File.WriteAllText(west,"""
                <osm><node id="1" lat="0" lon="0"/><node id="2" lat="0" lon="0.001"/><node id="91" lat="0" lon="0.03"/>
                <way id="50"><nd ref="1"/><nd ref="2"/><tag k="highway" v="residential"/></way>
                <way id="100"><nd ref="2"/><nd ref="91"/><tag k="route" v="ferry"/><tag k="ref:osm" v="100"/></way></osm>
                """);
            File.WriteAllText(east,"""
                <osm><node id="92" lat="0" lon="0.07"/><node id="4" lat="0" lon="0.1"/><node id="5" lat="0" lon="0.101"/>
                <way id="51"><nd ref="4"/><nd ref="5"/><tag k="highway" v="residential"/></way>
                <way id="100"><nd ref="92"/><nd ref="4"/><tag k="route" v="ferry"/><tag k="ref:osm" v="100"/></way></osm>
                """);
            File.WriteAllText(Path.Combine(folder.FullName,"ferry-osm-100.xml"),"""
                <osm><node id="2" lat="0" lon="0.001"/><node id="3" lat="0.01" lon="0.05"/><node id="4" lat="0" lon="0.1"/>
                <way id="100"><nd ref="2"/><nd ref="3"/><nd ref="4"/><tag k="route" v="ferry"/><tag k="motorcar" v="yes"/><tag k="duration" v="2"/></way></osm>
                """);
            var files=new[]{west,east};
            var index=AddressStore.CachePath(folder.FullName,files,null);
            File.Copy(Path.Combine(folder.FullName,"ferry-osm-100.xml"),Path.Combine(folder.FullName,"MapCache","ferry-osm-100.xml"));
            var world=MapImport.Load(files,double.NaN,0,_=>{},addressIndex:index);
            Check(world.Regions?.Length==2,"international ferry uses regional networks");
            var roads=world.Junctions.SelectMany(p=>p.Roads).ToArray();
            var ferry=roads.Single(r=>r.Ferry!=null && r.MappedForward);
            Check(ferry.Back.Allowed && ferry.Ferry.Path.Length==3 && ferry.Ferry.Path[1].Y>1000,"original geometry joins both docks");
            var approach=ferry.Back.To.Roads.Single(r=>r.Ferry==null).Back;
            var target=ferry.To.Roads.Single(r=>r.Ferry==null).To;
            Check(RoutePlan.Build(world,approach,approach.Length,target)?.Roads.Contains(ferry)==true,"routing across water");
            var reverseApproach=target.Roads.Single(r=>r.Ferry==null);
            Check(RoutePlan.Build(world,reverseApproach,reverseApproach.Length,approach.Back.To)?.Roads.Contains(ferry.Back)==true,"routing in reverse direction");
            var car=new Drive(world);
            car.SetStart(approach,approach.Length);
            Check(car.BeginFerry(ferry),"boarding reconstructed ferry");
            car.Tick(60,false,false,false);
            Check(car.RidingFerry==ferry && car.Y>1000 &&
                MapLocation.Describe(world,car,false).SequenceEqual(new[]{"Нейтральные воды"}),"simulated position in neutral waters");
            car.Tick(60,false,false,false);
            Check(car.FerryArrived && car.Lane.Back.To==ferry.To,"arrival at opposite dock");
            Console.WriteLine("PASS clipped international ferry, routing, neutral waters and arrival.");
        } finally { folder.Delete(true); }
    }

    static void CheckFerry(string game) {
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ferry.osm");
        File.WriteAllText(path,@"<osm version='0.6'>
          <node id='1' lat='0' lon='0'/><node id='2' lat='0' lon='0.001'><tag k='amenity' v='ferry_terminal'/></node>
          <node id='3' lat='0.001' lon='0.005'/><node id='4' lat='0' lon='0.010'><tag k='amenity' v='ferry_terminal'/></node>
          <node id='5' lat='0' lon='0.011'/>
          <way id='10'><nd ref='1'/><nd ref='2'/><tag k='highway' v='residential'/></way>
          <way id='11'><nd ref='2'/><nd ref='3'/><tag k='route' v='ferry'/></way>
          <way id='12'><nd ref='3'/><nd ref='4'/></way>
          <way id='13'><nd ref='4'/><nd ref='5'/><tag k='highway' v='residential'/></way>
          <relation id='20'><member type='way' ref='11' role=''/><member type='way' ref='12' role=''/><tag k='type' v='route'/><tag k='route' v='ferry'/><tag k='motorcar' v='yes'/><tag k='duration' v='00:02'/><tag k='charge' v='4 USD'/></relation>
        </osm>");
        var map=MapImport.Load(path,0,0,_=>{});
        string cache=path+".world.gz";
        WorldCache.Save(cache,map);
        var cached=WorldCache.Load(cache);
        Check(cached.Junctions.SelectMany(p=>p.Roads).Any(r=>r.Ferry!=null && r.Ferry.Seconds==120),"ferry is retained in ready world cache");
        var roads=map.Junctions.SelectMany(p=>p.Roads).ToArray();
        var ferry=roads.Single(r=>r.Ferry!=null && r.MappedForward);
        var approach=roads.Single(r=>r.WayId==10 && r.MappedForward);
        var destination=roads.Single(r=>r.WayId==13 && r.MappedForward).To;
        Check(ferry.Ferry.Seconds==120 && ferry.Ferry.Meters>ferry.Length && roads.Count(r=>r.Ferry!=null)==2,"ferry relation combines segments with duration and geometry");
        var money=GameCurrencies.Load(game);
        string currency; System.Numerics.BigInteger price;
        Check(ferry.Ferry.Price(money,"US","USD",out currency,out price) && price==400,"mapped ferry charge");
        Check(!MapImport.FreeCarFerry(new(){{"fee","no"},{"charge:motorcar","4 USD"}}) &&
            !MapImport.FreeCarFerry(new(){{"fee","no"},{"toll:motorcar","yes"}}) &&
            MapImport.FreeCarFerry(new(){{"fee","yes"},{"fee:motorcar","no"}}) &&
            MapImport.FreeCarFerry(new(){{"toll","no"}}),"specific vehicle charges override general ferry fares");
        Check(new FerryInfo {Meters=10000,Charge="",Seconds=100}.Price(money,"US","USD",out currency,out price) && price==450,"fallback ferry fare");
        var route=RoutePlan.Build(map,approach,0,destination,mode:RouteMode.Fastest);
        Check(route!=null && route.Roads.Contains(ferry) && route.EstimatedSeconds>=120,"route includes ferry duration");
        Check(RoutePlan.Build(map,approach,0,destination,avoidFerries:true)==null,"avoid ferry route preference");
        var auto=new Drive(map); auto.SetStart(approach,0); auto.SetRoute(route);
        Check(auto.EnableAutopilot()==null,"autopilot route to ferry");
        for(int i=0;i<2000 && auto.FerryOptions().Length==0;i++) auto.Tick(0.03,false,false,false);
        Check(auto.FerryOptions().Contains(ferry) && auto.Lane==approach && auto.AutopilotActive,"autopilot stops for ferry boarding");
        var car=new Drive(map); car.SetStart(approach,0); car.SetRoute(route);
        for(int i=0;i<2000 && car.FerryOptions().Length==0;i++) car.Tick(0.03,true,false,false);
        Check(car.FerryOptions().Contains(ferry) && car.Lane==approach && car.Speed<=0.1,"manual car cannot enter water");
        double fuel=car.FuelLiters;
        Check(car.BeginFerry(ferry) && !car.EngineRunning,"boarding stops engine");
        car.Tick(60,true,false,false);
        Check(car.RidingFerry==ferry && car.FerryRemaining==60 && car.FuelLiters==fuel && car.Y>10,"ferry moves in simulated time without engine or fuel");
        var parked=ParkedVehicle.Capture(map,car).Restore(map);
        Check(parked!=null && parked.RidingFerry==ferry && parked.FerryRemaining==60,"paid crossing resumes after reload");
        parked.Tick(60,true,false,false);
        Check(parked.RidingFerry==null && parked.FerryArrived && parked.Lane.WayId==13,"ferry disembarks on connected road");
        car.Tick(60,true,false,false);
        Check(car.FerryArrived && car.Lane.WayId==13 && !car.OffRoute,"route resumes after disembarkation");
        Check(PointInteraction.TypeLabel(new Spot {Tags=new Dictionary<string,string>{{"amenity","fuel"},{"car_wash","yes"}}}).Contains("АЗС, Автомойка"),"interaction labels include all services");
        var mix=new AudioMix(Path.Combine(game,"Audio"));
        var samples=new short[4096];
        mix.Render(samples,true,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false,ferry:true);
        Check(samples.Any(sample=>sample!=0),"ferry produces continuous transport ambience");
        Console.WriteLine("PASS ferry relation, route, price, avoiding, boarding, persistence and arrival");
    }
    static void CheckInventory(string game) {
        var money=GameCurrencies.Load(game);
        var driver=new DriverProfile();
        var map=new World {Start=new Spot()};
        Edge(map,map.Start,new Spot {Y=1500},1,1);
        var car=new Drive(map);
        Action save=()=>{};
        money.Credit(driver,"USD",100000);
        Check(driver.InventoryCapacity==10 && driver.StorageCapacity==10,"initial inventory capacity");
        Check(InventoryRules.Buy(driver,money,"USD",ItemKind.HotDog,2,save),"buy multiple items");
        driver.CurrentNeeds.Hunger=25;
        Check(InventoryRules.Eat(driver,driver.Inventory,driver.Inventory[0],save) && driver.CurrentNeeds.Hunger==20,"food floor");
        Check(!InventoryRules.Eat(driver,driver.Inventory,driver.Inventory[0],save),"food at floor preserved");
        Check(InventoryRules.Transfer(driver.Inventory,driver.Storage,10,driver.Inventory[0],save),"storage transfer");
        Check(InventoryRules.Buy(driver,money,"USD",ItemKind.BeltPlug,1,save),"buy plug");
        Check(InventoryRules.Install(driver,car,driver.Inventory[0],save),"install plug");
        car.ToggleSeatBelt(); car.Speed=5;
        Check(!car.SeatBeltFastened && !car.SeatBeltReminder(60),"plug suppresses belt");
        car.Speed=0;
        Check(InventoryRules.Remove(driver,car,ItemKind.BeltPlug,save),"remove plug");
        Check(InventoryRules.Buy(driver,money,"USD",ItemKind.FuelCan,1,save),"buy can");
        var can=driver.Inventory.Last();
        var fuelMarket=new FuelPrices(game);
        Check(fuelMarket.Cost(money,"US","USD",FuelKind.AI95,1)==98 && fuelMarket.Cost(money,"US","USD",FuelKind.AI95,10)==982,"fuel price scales by actual volume");
        Check(fuelMarket.Cost(money,"DE","EUR",FuelKind.AI95,10)>fuelMarket.Cost(money,"RU","EUR",FuelKind.AI95,10),"country fuel prices differ");
        Check(FuelPrices.Available(new Spot(),"RU").Length==4,"untagged station has all types");
        var station=new Spot {Tags=new Dictionary<string,string>{{"fuel:octane_95","yes"},{"fuel:diesel","yes"},{"fuel:octane_92","no"}}};
        Check(FuelPrices.Available(station,"RU").SequenceEqual(new[]{FuelKind.AI95,FuelKind.Diesel}),"station respects mapped types");
        Check(!FuelPrices.Compatible(FuelKind.AI92,FuelKind.Diesel) && FuelPrices.Compatible(FuelKind.AI92,FuelKind.AI95),"fuel compatibility");
        Check(InventoryItem.CanCapacity==200 && InventoryRules.PriceCents(ItemKind.FuelCan)==5000 &&
            InventoryRules.PriceCents(ItemKind.BeltPlug)==3000,"20 litre can and unchanged plug price");
        Check(money.Factor("US",EconomyCategory.Taxi)==1000 && money.Factor("RU",EconomyCategory.Taxi)==478 &&
            money.Factor("VA",EconomyCategory.Restaurant)==money.Factor("IT",EconomyCategory.Restaurant),"all national factors use country identity and US benchmark");
        Check(money.Price("DE","EUR",EconomyCategory.Restaurant,1200)!=money.Price("IT","EUR",EconomyCategory.Restaurant,1200),
            "countries using the same currency have different prices");
        Check(TaxiService.Quote(money,5000,"USD",TaxiTariff.Economy,"RU")<TaxiService.Quote(money,5000,"USD",TaxiTariff.Economy,"US") &&
            FoodService.Quote(money,FoodCategory.Grocery,4000,5000,"USD","BY")<FoodService.Quote(money,FoodCategory.Grocery,4000,5000,"USD","US"),
            "orders use the country-specific economic factors");
        var balanceBefore=money.Balance(driver,"USD");
        var priceForItem=InventoryRules.Price(money,"BY","USD",ItemKind.Coffee,1);
        Check(InventoryRules.Buy(driver,money,"USD",ItemKind.Coffee,1,save,"BY") &&
            balanceBefore-money.Balance(driver,"USD")==priceForItem,"purchase charges national quote");
        driver.Inventory.RemoveAt(driver.Inventory.Count-1);
        Check(InventoryRules.PriceCents(ItemKind.HotDog)==300 && InventoryRules.PriceCents(ItemKind.Coffee)==250,"revised food item prices");
        Check(FoodService.Quote(money,FoodCategory.Grocery,0,500,"USD")==400 &&
            FoodService.Quote(money,FoodCategory.Grocery,4000,5000,"USD")==750 &&
            FoodService.DeliveryPayment(money,FoodCategory.Grocery,4000,5000,"USD",true)==548,"revised delivery prices and brand discount");
        Check(InventoryRules.Fill(driver,money,"USD",can,FuelKind.AI92,85,100,save) && !InventoryRules.Fill(driver,money,"USD",can,FuelKind.AI92,116,100,save),"can capacity");
        car.RestoreFuel(10);
        Check(InventoryRules.Pour(driver,car,can,25,save) && can.FuelTenths==60 && car.FuelLiters==12.5,"partial fuel transfer");
        Check(!InventoryRules.HasChildSeat(driver,car),"child seat absent");
        Check(InventoryRules.Buy(driver,money,"USD",ItemKind.ChildSeat,1,save) && InventoryRules.HasChildSeat(driver,car),"child seat carried");
        Check(InventoryRules.Install(driver,car,driver.Inventory.Last(),save),"child seat installation");
        driver.TaxiOrder=new TaxiOrder {Tariff=TaxiTariff.Child,OnBoard=true};
        Check(!InventoryRules.Remove(driver,car,ItemKind.ChildSeat,save),"occupied seat cannot be removed");
        car.Accessories.Add(ItemKind.RadarDetector);
        car.Lane.Cameras=new List<SpeedCamera> {new SpeedCamera {Id=10,Offset=900,Limit=new SpeedRule(60,SpeedSource.Mapped)}};
        car.Speed=5;
        Check(car.ObserveRadar(1)!=null && car.ObserveRadar(1)==null,"radar warns once");
                string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"radar.osm");
        File.WriteAllText(path,@"<osm version='0.6'><node id='1' lat='55' lon='37'/><node id='2' lat='55.005' lon='37'><tag k='highway' v='speed_camera'/><tag k='maxspeed' v='60'/></node><node id='3' lat='55.01' lon='37'/><way id='4'><nd ref='1'/><nd ref='2'/><nd ref='3'/><tag k='highway' v='primary'/></way></osm>");
        var imported=MapImport.Load(path,55,37,_=>{});
        Check(imported.Junctions.SelectMany(p=>p.Roads).Any(r=>r.Cameras!=null && r.Cameras.Any(c=>c.Id==2 && c.Limit.Value.Kph==60)),"mapped camera with limit");
        Console.WriteLine("PASS inventory purchases, consumption, storage, accessories, fuel and radar");
    }
    static void CheckSeatBelt() {
        var map=new World {Start=new Spot()};
        Edge(map,map.Start,new Spot {Y=1000},1,1);
        var car=new Drive(map);
        Check(!car.SeatBeltFastened && !car.SeatBeltReminder(60),"an unbelted stationary car does not chime");
        car.Speed=5;
        Check(!car.SeatBeltReminder(59),"no chime before a minute of motion");
        car.Speed=0;
        Check(!car.SeatBeltReminder(15),"stops do not count toward the reminder");
        car.Speed=5;
        Check(car.SeatBeltReminder(1) && !car.SeatBeltReminder(59) && car.SeatBeltReminder(1),
            "chime repeats once per minute of motion");
        car.SeatBeltReminder(50);
        car.ToggleSeatBelt();
        Check(car.SeatBeltFastened && !car.SeatBeltReminder(60),"fastening stops the reminder and clears its timer");
        car.ToggleSeatBelt();
        Check(!car.SeatBeltReminder(59) && car.SeatBeltReminder(1),"unbuckling begins a fresh interval");
    }
    static void CheckDataCleanup() {
        string root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"cleanup")).FullName;
        Directory.CreateDirectory(Path.Combine(root,"Maps"));
        Directory.CreateDirectory(Path.Combine(root,"Карты"));
        Directory.CreateDirectory(Path.Combine(root,"MapCache"));
        var files=new[]{"Drivers.json","SpeechSettings.ini","LandmarkSettings.ini","Maps/managed.osm.pbf",
            "Maps/ExternalMaps.txt","Maps/DisabledMaps.txt","Карты/old.osm","MapCache/addresses-v3-aaa.bin",
            "MapCache/addresses-v3-aaa.bin.map-v2.gz","demo.osm","outside.pbf","Maps/notes.txt"};
        foreach(var file in files) File.WriteAllText(Path.Combine(root,file),"test");
        File.WriteAllText(Path.Combine(root,"Maps","ExternalMaps.txt"),Path.Combine(root,"outside.pbf"));
        Check(GameData.Clear(root,DataCategory.Profiles).Length==0 && !File.Exists(Path.Combine(root,files[0])) &&
            files.Skip(1).All(file=>File.Exists(Path.Combine(root,file))),"selective cleanup only deletes profiles");
        Check(GameData.Clear(root,DataCategory.Maps).Length==0 &&
            files.Skip(3).Take(4).All(file=>!File.Exists(Path.Combine(root,file))) &&
            files.Skip(7).All(file=>File.Exists(Path.Combine(root,file))),"maps cleanup preserves external files and cache");
        File.WriteAllText(Path.Combine(root,files[0]),"test");
        Check(GameData.Clear(root,DataCategory.Settings|DataCategory.MapCache).Length==0 &&
            new[]{1,2,7,8}.All(i=>!File.Exists(Path.Combine(root,files[i]))) && File.Exists(Path.Combine(root,files[0])),
            "multiple categories can be cleared while keeping profiles");
        foreach(var file in files.Take(9)) File.WriteAllText(Path.Combine(root,file),"test");
        Check(GameData.Clear(root,DataCategory.All).Length==0 && files.Take(9).All(file=>!File.Exists(Path.Combine(root,file))) &&
            files.Skip(9).All(file=>File.Exists(Path.Combine(root,file))),"full cleanup preserves game files and unrelated files");
        var newCaches=new[]{"seams-v2-abc.bin.gz","ways-v2-abc.bin.gz","ad-cache-1234567890abcdef1234567890abcdef.tmp","addresses-v4-aaa.bin.places-v1.bin.types-v3.bin","addresses-v4-aaa.bin.text-v1.bin",
            "addresses-v4-aaa.bin.places-v1.bin.text-v1.bin","addresses-v4-aaa.bin.map-v7.gz.world-v6.gz",
            "addresses-v4-aaa.bin.roads-v1.bin","addresses-v4-aaa.bin.acoustic-v1.bin","region-v2-aaa-1.bin.gz"};
        foreach(var file in newCaches) File.WriteAllText(Path.Combine(root,"MapCache",file),"test");
        Check(GameData.Clear(root,DataCategory.MapCache).Length==0 &&
            newCaches.All(file=>!File.Exists(Path.Combine(root,"MapCache",file))),"all new cache formats are removable");
        Console.WriteLine("PASS selective and full data cleanup.");
    }

    sealed class SkillRandom : Random {
        readonly int value;
        public int Calls;
        public SkillRandom(int value) { this.value=value; }
        public override int Next(int maximum) { Calls++; return value; }
    }
    static void CheckSkills(string game) {
        Check(Skills.Books.Length==11 && Skills.Books.Select(b=>b.Kind).Distinct().Count()==11 && Skills.Books.All(b=>b.Year>1900 && b.Description!=""),"eleven complete skill books");
        string directory=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"skills")).FullName;
        var profiles=new DriverProfiles(); var driver=profiles.Add("Анна","Женский","BY","Ковальская");
        var other=profiles.Add("Иван","Мужской","RU","Петров");
        Action save=()=>profiles.Save(directory);
        Check(driver.PrimaryCitizenship=="BY" && Skills.Level(driver,SkillKind.Fuel)==0 && driver.InventoryCapacity==10,"new profile starts without skills and keeps primary citizenship");
        string legacyDirectory=Directory.CreateDirectory(Path.Combine(directory,"legacy")).FullName;
        File.WriteAllText(Path.Combine(legacyDirectory,"Drivers.json"),"{\"Version\":1,\"ActiveId\":\"old\",\"Drivers\":[{\"Id\":\"old\",\"Name\":\"Old\",\"Country\":\"RU\"}]}");
        var oldProfiles=DriverProfiles.Load(legacyDirectory);
        Check(oldProfiles.PrimaryMigrationPending && oldProfiles.Active.PrimaryCitizenship=="RU" && Skills.Level(oldProfiles.Active,SkillKind.Fuel)==0,"legacy profile gains immutable primary citizenship and zero skills");
        oldProfiles.Save(legacyDirectory);
        Check(!DriverProfiles.Load(legacyDirectory).PrimaryMigrationPending,"primary citizenship migration is persisted");
        var now=new DateTimeOffset(2026,12,1,9,0,0,TimeSpan.Zero);
        driver.Experience=28600;
        Check(!Skills.Learn(driver,SkillKind.Fuel,LearningPlace.Library,now,"Library","BY",_=>{}),"library registration required");
        Check(Skills.Register(profiles,driver,true,save) && Skills.Register(profiles,driver,false,save) && Skills.Register(profiles,other,true,save),"independent free accounts");
        Check(driver.LibraryNumber.Length==10 && driver.EducationNumber.Length==12 && driver.LibraryNumber.All(char.IsDigit) && driver.EducationNumber.All(char.IsDigit) && driver.LibraryNumber!=other.LibraryNumber && !Skills.Register(profiles,driver,true,save),"unique immutable numeric account identifiers");
        Check(!Skills.Learn(driver,SkillKind.Fuel,LearningPlace.Advanced,now,"University","BY",_=>{}),"cannot skip study stages");
        bool failed=false;
        try { Skills.Learn(driver,SkillKind.Capacity,LearningPlace.Library,now,"Library","BY",_=>{throw new IOException();}); } catch(IOException) { failed=true; }
        Check(failed && driver.Experience==28600 && driver.InventoryCapacity==10 && driver.LearningHistory.Count==0 && Skills.Level(driver,SkillKind.Capacity)==0,"failed training rolls back experience, skill, history and capacity");
        foreach(var book in Skills.Books) for(int level=1;level<=5;level++) {
            var before=now; var place=Skills.Required(level);
            Check(Skills.Learn(driver,book.Kind,place,now,Skills.PlaceLabel(place),"BY",end=>{now=end; save();}),"sequential skill training");
            Check(now==before.AddHours(level*5) && Skills.Level(driver,book.Kind)==level,"training consumes agreed time and unlocks one level");
        }
        Check(driver.Experience==0 && driver.InventoryCapacity==20 && driver.LearningHistory.Count==55 && driver.LearningHistory.Count(r=>r.Level==1)==11 && !Skills.Learn(driver,SkillKind.Fuel,LearningPlace.Advanced,now,"University","BY",_=>{}),"all levels cost 28600 XP, capacity and history are correct");
        Check(Math.Abs(Skills.Factor(driver,SkillKind.Fuel,3)-0.85)<1e-8 && Math.Abs(Skills.Factor(driver,SkillKind.CarCare,5)-0.75)<1e-8 && Skills.BorderMinutes(driver,120)==60 && Skills.Experience(driver,100)==125,"skill multipliers");
        var needs=new DriverNeeds().After(TimeSpan.FromHours(2),driver.Gender,NeedsActivity.Awake,driver);
        Check(Math.Abs(needs.Hunger-7.225)<1e-8 && Math.Abs(needs.Thirst-11.56)<1e-8 && Math.Abs(needs.Alertness-93.2)<1e-8,"physiology and gender effects multiply");
        Check(new DriverNeeds {Hunger=90,Thirst=90,Alertness=0}.TaxiExperience(Skills.Experience(driver,100))==31,"experience skill applied before needs penalties");
        other.SkillLevels[SkillKind.Professional.ToString()]=1;
        decimal remainder;
        Check(Skills.ExperienceQuote(other,new DriverNeeds(),10,out remainder)==10 && remainder==0.5m,"small XP bonuses accumulate rather than being lost");
        other.SkillExperienceRemainder=remainder;
        Check(Skills.ExperienceQuote(other,new DriverNeeds(),10,out remainder)==11 && remainder==0,"completed fractional XP bonus awards a whole experience point");
        Check(Skills.Reputation(driver,100,100,false)==125 && Skills.Reputation(driver,100,10,true)==62,"reputation bonus and appearance penalty");
        var small=new TaxiAccount(); other.SkillLevels[SkillKind.Passenger.ToString()]=1;
        Check(Skills.Reputation(other,10,100,false,small,true)==10 && Skills.Reputation(other,10,100,false,small,true)==11,"fractional reputation bonus is accumulated per application");
        for(int level=0;level<=5;level++) {
            var rolls=Enumerable.Range(0,100).Select(roll=>Skills.DiscountRoll(level,roll)).ToArray();
            Check(rolls.Count(x=>x==10)==5*level && rolls.Count(x=>x==25)==(level==5 ? 10 : level==4 ? 3 : 0),"discount probabilities are exclusive and exact");
        }
        var location=new MapLocation(0,0,111195); var point=new Spot {OsmType="node",OsmId=55,X=10};
        var random=new SkillRandom(0); var nextRandom=new SkillRandom(99);
        Check(Skills.VisitDiscount(driver,location,point,SkillKind.Trade,random,save)==25 && Skills.VisitDiscount(driver,location,point,SkillKind.Trade,nextRandom,save)==25 && nextRandom.Calls==0,"reopening a shop cannot reroll its price");
        profiles=DriverProfiles.Load(directory); driver=profiles.Drivers[0];
        Check(driver.PrimaryCitizenship=="BY" && driver.LibraryNumber.Length==10 && driver.EducationNumber.Length==12 && driver.LearningHistory.Count==55 && Skills.Level(driver,SkillKind.Bureaucracy)==5 && Skills.VisitDiscount(driver,location,point,SkillKind.Trade,nextRandom,()=>{})==25 && nextRandom.Calls==0,"profile, learning and visit discount persist across restart");
        Skills.PruneVisits(driver,location,100,0);
        Check(Skills.VisitDiscount(driver,location,point,SkillKind.Trade,nextRandom,()=>{})==0 && nextRandom.Calls==1 && Skills.Discount(1000,25)==750,"discount can reroll only after departing the visit");
        var wallet=GameCurrencies.Load(game); wallet.Credit(driver,"USD",100000);
        var beforePurchase=wallet.Balance(driver,"USD"); var quoted=Skills.Discount(InventoryRules.Price(wallet,"US","USD",ItemKind.Coffee,2),25);
        Check(InventoryRules.Buy(driver,wallet,"USD",ItemKind.Coffee,2,()=>{},"US",25) && wallet.Balance(driver,"USD")==beforePurchase-quoted,"actual inventory debit matches discounted quote");
        var world=new World {Start=new Spot()}; Edge(world,world.Start,new Spot {Y=2000},100,1);
        var plain=new Drive(world); var skilled=new Drive(world) {SkillDriver=driver};
        for(int i=0;i<500;i++) { plain.Tick(.03,true,false,false); skilled.Tick(.03,true,false,false); }
        Check(plain.FuelUsed>0 && Math.Abs(skilled.FuelUsed/plain.FuelUsed-.85)<1e-6 && Math.Abs((100-skilled.Appearance)/(100-plain.Appearance)-.75)<1e-6,"driving applies fuel and car care skills");
        string fixture=Path.Combine(directory,"education.osm");
        File.WriteAllText(fixture,@"<osm version='0.6'><node id='1' lat='0' lon='0'/><node id='2' lat='0.001' lon='0'/><node id='3' lat='0.0001' lon='0.00003'><tag k='amenity' v='library'/><tag k='name' v='Library'/><tag k='opening_hours' v='24/7'/></node><node id='4' lat='0.0002' lon='0.00003'><tag k='amenity' v='school'/></node><node id='5' lat='0.0003' lon='0.00003'><tag k='education' v='centre'/></node><way id='10'><nd ref='1'/><nd ref='2'/><tag k='highway' v='residential'/></way></osm>");
        string index=Path.Combine(directory,"education.bin");
        var imported=MapImport.Load(new[]{fixture},0,0,_=>{},addressIndex:index);
        foreach(var place in new[]{LearningPlace.Library,LearningPlace.School,LearningPlace.Advanced}) {
            var service=PointInteraction.Services.First(s=>s.Label==(place==LearningPlace.Library ? "Библиотеки" : place==LearningPlace.School ? "Школы" : "Другие учебные заведения"));
            Check(PointInteraction.Nearby(imported,0,0,50,service).Any(p=>Skills.Classify(p)==place),"education service is indexed and reachable: "+place);
        }
        Console.WriteLine("PASS skills, learning institutions, account registration and migration, bonus arithmetic, persistent visit discounts and vehicle effects.");
    }
    static void CheckPointInteraction(string game) {
        Func<int,int,int,DateTimeOffset> time=(day,hour,minute)=>new DateTimeOffset(2026,12,day,hour,minute,0,TimeSpan.FromHours(3));
        Check(OpeningHours.Evaluate("24/7",time(6,3,0))==OpeningState.Open,"24-hour station");
        string weekly="Mo-Fr 08:00-12:00,13:00-20:00; Sa 10:00-14:00; Su off";
        Check(OpeningHours.Evaluate(weekly,time(7,8,0))==OpeningState.Open &&
            OpeningHours.Evaluate(weekly,time(7,12,0))==OpeningState.Closed &&
            OpeningHours.Evaluate(weekly,time(5,12,0))==OpeningState.Open &&
            OpeningHours.Evaluate(weekly,time(6,12,0))==OpeningState.Closed,"weekday, lunch and weekend rules");
        Check(OpeningHours.Evaluate("Fr 22:00-02:00",time(5,1,59))==OpeningState.Open &&
            OpeningHours.Evaluate("Fr 22:00-02:00",time(5,2,0))==OpeningState.Closed,"overnight schedule follows previous weekday");
        Check(OpeningHours.Evaluate("24/7; Su off",time(6,14,0))==OpeningState.Closed &&
            OpeningHours.Evaluate("24/7; PH off",time(7,14,0))==OpeningState.Open,"explicit closure and ordinary simulated days without holidays");
        var map=new World();
        Func<double,long,Spot> station=(x,id)=>new Spot {X=x,OsmId=id,OsmType="node",Name="Заправка",
            Tags=new Dictionary<string,string>{{"amenity","fuel"}}};
        var near=station(10,1); var boundary=station(50,2);
        map.Places.AddRange(new[]{station(50.01,3),boundary,near,station(10,1),new Spot {Name="Парковка"}});
        map.Index();
        Check(PointInteraction.Nearby(map,0,0).SequenceEqual(new[]{near,boundary}),"50 metre cutoff, nearest-first and duplicate removal");
        var fuelService=PointInteraction.Services.Single(service=>service.Matches(near));
        Check(PointInteraction.Nearby(map,0,0,100,fuelService).Length==3,"navigator uses the F11 service registry and its own search radius");
        var schedule=OpeningHours.Schedule(near);
        Check(new[]{"08:00-20:00","09:00-21:00","10:00-22:00","11:00-23:00"}.Contains(schedule) &&
            schedule==OpeningHours.Schedule(station(10,1)),"fallback is one stable 12-hour interval");
        var bank=GameCurrencies.Load(game);
        var driver=new DriverProfile {Country="RU"};
        var price=bank.ConvertMinor(1000,"USD","RUB");
        Check(price==81875 && !bank.Debit(driver,"RUB",price),"local fuel price and insufficient funds");
        bank.GrantStartingMoney(driver);
        var origin=new Spot();
        map.Start=origin;
        Edge(map,origin,new Spot{Y=63},21,1);
        var car=new Drive(map);
        Check(!car.Refuel(),"full tank does not get refuelled");
        for(int i=0;i<200;i++) car.Tick(0.03,true,false,false);
        Check(car.Speed>0.1 && !car.Refuel(),"refuelling while moving is blocked");
        for(int i=0;i<400 && car.Speed>0.1;i++) car.Tick(0.03,false,true,true);
        Check(car.CanRefuel && bank.Debit(driver,"RUB",price) && car.Refuel() &&
            car.FuelLiters==car.Vehicle.TankLiters && bank.Balance(driver,"RUB")==10000000-price,"one paid full fill");
        var restaurant=new Spot {X=24,Tags=new Dictionary<string,string>{
            {"amenity","restaurant"},{"opening_hours","24/7"},{"opening_hours:kitchen","Mo-Fr 12:00-19:00"}}};
        var pub=new Spot {Tags=new Dictionary<string,string>{{"amenity","pub"}}};
        Check(PointInteraction.MealPriceCents(restaurant.Tags)==2500 &&
            PointInteraction.MealPriceCents(new Dictionary<string,string>{{"amenity","fast_food"}})==1200 &&
            PointInteraction.MealPriceCents(new Dictionary<string,string>{{"amenity","cafe"}})==1600 &&
            PointInteraction.MealPriceCents(new Dictionary<string,string>{{"food","yes"}})==900 &&
            PointInteraction.MealPriceCents(new Dictionary<string,string>{{"food","no"},{"amenity","restaurant"}})==0,"meal price by type and canteen fallback");
        var washTypes=new Spot {Tags=new Dictionary<string,string>{{"amenity","car_wash"},{"self_service","yes"}}};
        Check(PointInteraction.WashPriceCents(washTypes)==10,"self service wash price");
        washTypes.Tags.Remove("self_service"); washTypes.Tags["automated"]="yes";
        Check(PointInteraction.WashPriceCents(washTypes)==15,"automatic wash price");
        washTypes.Tags["automated"]="no";
        Check(PointInteraction.WashPriceCents(washTypes)==25,"manual wash price");
        Check(PointInteraction.MealVenue(restaurant) && !PointInteraction.MealVenue(pub),"restaurants and pubs with no food tag");
        pub.Tags["food"]="yes";
        Check(PointInteraction.MealVenue(pub),"explicit food makes a pub eligible");
        pub.Tags["access"]="private";
        Check(!PointInteraction.MealVenue(pub),"staff-only venues are excluded");
        pub.Tags.Remove("access"); pub.Tags["takeaway"]="only";
        Check(!PointInteraction.MealVenue(pub),"takeaway-only venues are excluded");
        map.Places.Add(restaurant); map.Places.Add(pub); map.Index();
        Check(PointInteraction.Nearby(map,0,0).SequenceEqual(new[]{near,restaurant,boundary}),
            "meals and fuel appear together in distance order");
        Check(!PointInteraction.IsOpen(restaurant,time(7,11,59)) && PointInteraction.IsOpen(restaurant,time(7,12,0)) &&
            !PointInteraction.IsOpen(restaurant,time(6,12,0)),"meal availability follows the venue and kitchen schedules");
        var now=time(7,13,0);
        var mealDriver=new DriverProfile();
        DateTimeOffset after=now;
        Check(!PointInteraction.BuyMeal(bank,mealDriver,"RUB",price,now,end=>after=end) && after==now,
            "insufficient funds do not advance the clock");
        bank.Credit(mealDriver,"RUB",price);
        try { PointInteraction.BuyMeal(bank,mealDriver,"RUB",price,now,end=>{ throw new IOException(); }); }
        catch(IOException) {}
        Check(bank.Balance(mealDriver,"RUB")==price,"a failed save returns the meal price");
        Check(PointInteraction.BuyMeal(bank,mealDriver,"RUB",price,now,end=>after=end) &&
            after==now.AddMinutes(30) && bank.Balance(mealDriver,"RUB")==0,"a meal costs the local equivalent of 10 USD and advances exactly 30 minutes");
        Console.WriteLine("PASS point radius, opening hours, fallback schedule and paid refuelling.");
    }

    static void CheckLandmarkCatalog() {
        string folder=AppDomain.CurrentDomain.BaseDirectory;
        string map=Path.Combine(folder,"landmark-catalog.osm");
        File.WriteAllText(map,@"<osm version='0.6'>
            <node id='1' lat='0' lon='0'/><node id='2' lat='0' lon='0.02'/>
            <node id='11' lat='0' lon='0.001' version='1'><tag k='amenity' v='library'/><tag k='name' v='Biblioteka'/><tag k='name:ru' v='Библиотека Маяк'/></node>
            <node id='13' lat='0' lon='0.003'><tag k='craft' v='shoemaker'/></node>
            <node id='14' lat='0' lon='0.006'><tag k='shop' v='bakery'/><tag k='name' v='Bakery'/></node>
            <node id='15' lat='0' lon='0.009'><tag k='name' v='Named place'/><tag k='addr:street' v='Main'/><tag k='addr:housenumber' v='8'/></node>
            <way id='20'><nd ref='1'/><nd ref='2'/><tag k='highway' v='residential'/></way>
            </osm>");
        string adjacent=Path.Combine(folder,"landmarks-adjacent.osm");
        File.WriteAllText(adjacent,@"<osm version='0.6'>
            <node id='12' lat='0' lon='0.012'><tag k='amenity' v='library'/><tag k='name' v='North Library'/><tag k='name:ru' v='Северная библиотека'/></node>
            </osm>");
        var maps=new[]{map,adjacent};
        string index=Path.Combine(folder,"landmark-cache.bin");
        for(int pass=0;pass<2;pass++) {
            var world=MapImport.Load(maps,0,0,_=>{},addressIndex:index);
            var points=LandmarkCatalog.All(world);
            var libraries=LandmarkCatalog.Search(LandmarkCatalog.Candidates(world,0,0,"amenity","library",0),0,0,"","amenity","library");
            Check(LandmarkCatalog.TypesIn(world).Any(pair=>pair.Key=="amenity" && pair.Value=="library"),"category catalog opens directly from the disk index");
            Check(libraries.Select(p=>p.OsmId).SequenceEqual(new long[]{11,12}) &&
                libraries[1].MapSource=="landmarks-adjacent.osm","category is sorted by distance across both maps");
            Check(LandmarkCatalog.Search(points,0,0,"СЕВЕРНАЯ библиотека").Single().OsmId==12 &&
                LandmarkCatalog.Search(points,0,0,"Biblioteka").Single().OsmId==11,"search uses names and translations");
            Check(LandmarkCatalog.Search(points,0,0,"","amenity","library",500).Single().OsmId==11 &&
                LandmarkCatalog.Search(points,0,0,"north","amenity","library").Single().OsmId==12,"category supports combined radius and text filtering");
            Check(LandmarkCatalog.Search(points,0,0,"craft=shoemaker").Single().OsmId==13 &&
                LandmarkCatalog.Search(points,0,0,"Named place").Single().OsmId==15,"unnamed businesses and named addresses survive import");
            Check(RoutePlan.Search(world,"Северная биб",0,0).Single().OsmId==12 &&
                RoutePlan.Search(world,"Bibl",0,0).Single().OsmId==11 && world.NameSearch!=null,
                "text postings preserve multilingual prefix matching");
            Check(LandmarkCatalog.Tags(libraries[1]).Contains("name:ru = Северная библиотека") &&
                RoutePlan.Build(world,world.Start.Roads[0],0,libraries[1])!=null,"landmark tags and routing use the selected object");
        }
        Console.WriteLine("PASS all-map landmarks, name translations, distance order, categories, filters, tags and routing.");
    }

    static void CheckOrderAcceptance() {
        var now=DateTimeOffset.UtcNow;
        foreach(bool taxi in new[]{true,false}) {
            var driver=new DriverProfile();
            var account=new TaxiAccount {Registered=true};
            var pool=new OrderPool {Slot=OrderPool.Period(now)};
            if(taxi) pool.Taxi=new[]{new TaxiOrder(),new TaxiOrder()};
            else pool.Food=new[]{new FoodOrder(),new FoodOrder()};
            PickupWork selected=taxi ? pool.Taxi[1] : pool.Food[1];
            OrderPool.Store(account,"orders",pool,()=>{});
            bool failed=false;
            try { pool.Accept(driver,account,"orders",selected,now,()=>throw new IOException()); }
            catch(IOException) { failed=true; }
            Check(failed && driver.TaxiOrder==null && driver.FoodOrder==null && OrderPool.Find(account,"orders",now)==pool,"acceptance rollback");
            Check(!pool.Accept(driver,account,"orders",selected,now.AddMinutes(5),()=>{}) &&
                !pool.Accept(driver,account,"orders",new TaxiOrder(),now,()=>{}),"reject stale and unrelated offers");
            Check(pool.Accept(driver,account,"orders",selected,now,()=>{}) &&
                !pool.Accept(driver,account,"orders",selected,now,()=>{}),"reserve exactly once");
            var rest=OrderPool.Find(account,"orders",now);
            Check(taxi ? rest.Taxi.Single()==pool.Taxi[0] && driver.TaxiOrder==selected :
                rest.Food.Single()==pool.Food[0] && driver.FoodOrder==selected,"remove only accepted order");
        }
        Console.WriteLine("PASS order acceptance, stale offers, double submission and save rollback.");
    }

    static void CheckSettlement(GameCurrencies money) {
        var order=new TaxiOrder {Country="RU",Currency="RUB",Fare="101",OnBoard=true,
            PickupExperience=17,PickupExperienceRemainder=0.4m,ReducedExperience=9,ReducedRemainder=0.2m};
        var driver=new DriverProfile {Country="RU",TaxiOrder=order,Experience=12,SkillExperienceRemainder=0.9m};
        money.Credit(driver,"USD",500);
        var wallet=driver.Wallet;
        var account=new TaxiAccount {Registered=true,Reputation=15,ReputationRemainder=6000};
        driver.SkillLevels[SkillKind.Passenger.ToString()]=1;
        driver.Mailbox.Add(new PhoneLetter {Subject="Original"});
        var old=Realism.IgnoreClosures;
        try {
            Realism.IgnoreClosures=false;
            foreach(bool failBeforeSave in new[]{true,false}) {
                bool failed=false;
                try {
                    order.Settle(driver,money,account,100,(before,after)=>{
                        var letter=PhoneData.Send(driver,"RU","Promotion","Test",DateTimeOffset.UtcNow);
                        if(failBeforeSave) throw new IOException();
                        return letter;
                    },()=>{ Realism.IgnoreClosures=true; throw new IOException(); });
                } catch(IOException) { failed=true; }
                Check(failed && driver.TaxiOrder==order && driver.Wallet==wallet &&
                    money.Balance(driver,"USD")==500 && !wallet.ContainsKey("RUB") &&
                    driver.Experience==12 && driver.SkillExperienceRemainder==0.9m &&
                    account.Reputation==15 && account.ReputationRemainder==6000 &&
                    driver.Mailbox.Single().Subject=="Original","rollback mail and save errors including wallet and fractions");
            }
            Realism.IgnoreClosures=false;
            order.UsedRelaxedDriving=true;
            var receipt=order.Settle(driver,money,account,100,(_,_)=>null,()=>{});
            Check(receipt.Payment==51 && receipt.Payment==money.Balance(driver,"RUB") &&
                receipt.Experience==9 && driver.Experience==21 && driver.SkillExperienceRemainder==0.2m &&
                receipt.Reputation==account.Reputation-15 && !receipt.NewMail,"receipt matches credited rewards under penalty");
            bool duplicate=false;
            try { order.Settle(driver,money,account,100,(_,_)=>null,()=>{}); }
            catch(InvalidOperationException) { duplicate=true; }
            Check(duplicate && money.Balance(driver,"RUB")==51,"stale completion cannot award twice");
        } finally { Realism.IgnoreClosures=old; }
        Console.WriteLine("PASS order settlement, promotion and save rollback, exact receipts and duplicate rejection.");
    }

    static void CheckDrivingInput() {
        var input=new DrivingInput();
        var left=TripKeys.ControlFor(Keys.A);
        var rightTurn=TripKeys.ControlFor(Keys.Right);
        Check(left==DrivingControl.LaneLeft && rightTurn==DrivingControl.TurnRight &&
            TripKeys.ControlFor(Keys.D)==DrivingControl.LaneRight && TripKeys.ControlFor(Keys.Left)==DrivingControl.TurnLeft,"turn and lane mapping");
        Check(input.Press(left) && !input.Press(left),"raw and WinForms duplicate press");
        input.Release(left);
        input.Press(rightTurn);
        input.Release(rightTurn);
        input.Press(left);
        Check(input.Next() is {Lane:-1,Turn:0} && input.Next() is {Lane:0,Turn:1} &&
            input.Next().Lane==-1 && input.Next()==default,"rapid lane and turn presses stay ordered");
        input.Clear();
        for(int i=0;i<10;i++) {
            Check(input.Press(rightTurn)==(i<8),"bounded command queue");
            input.Release(rightTurn);
        }
        Check(input.Press(DrivingControl.Brake) && input.Next().Braking,"braking bypasses maneuver queue");
        input.Clear();
        Check(input.Next()==default,"pause discards queued turns and pedals");
        input.Press(DrivingControl.Gas);
        Check(input.Next().Gas && input.Next().Gas,"continuous throttle");
        input.BlockGasUntilRelease();
        Check(!input.Press(DrivingControl.Gas) && !input.Next().Gas,"release Shift first does not accelerate");
        input.Release(DrivingControl.Gas);
        Check(input.Press(DrivingControl.Gas) && input.Next().Gas,"fresh W press accelerates");
        Check(TripKeys.IsCommand(Keys.Shift|Keys.F3) && TripKeys.IsShortcut(Keys.Shift|Keys.F3) &&
            TripKeys.IsCommand(Keys.F3) && !TripKeys.IsShortcut(Keys.Control|Keys.F3),"named crossing shortcut and modifier filtering");
        Check(!TripKeys.IsCommand(Keys.Alt|Keys.F4) && !TripKeys.IsCommand(Keys.Control|Keys.W),"unbound keys pass through");
        Check(TripKeys.BlockedOnFerry(Keys.PageDown) && !TripKeys.BlockedOnFerry(Keys.Control|Keys.PageDown)
            && !TripKeys.BlockedOnFerry(Keys.Oemplus) && TripKeys.IsRadio(Keys.Control|Keys.PageUp),"ferry radio and time remain available");
        Console.WriteLine("PASS keyboard mappings, distinct presses, ordered maneuvers, throttle, ferry and Shift+F3.");
    }

    static void CheckTripSession() {
        CheckDrivingInput();
        var now=DateTimeOffset.UtcNow;
        int calls=0;
        var loop=new TripLoop(dt=>calls++);
        var clock=new GameClock(now);
        var trip=new TripSession(clock,loop);
        Check(!trip.TryResume(true,false,false,out _),"activation before initial base or transit is ignored");
        trip.Ready();
        Check(!trip.TryResume(false,false,false,out _) && !trip.TryResume(true,true,false,out _) &&
            !trip.TryResume(true,false,true,out _) && !clock.Running,"inactive window, menu and busy work block driving");
        Check(trip.TryResume(true,false,false,out bool first) && first && clock.Running,"first active trip");
        Check(!trip.TryResume(true,false,false,out _) && trip.Advance(0.03)==TimeSpan.FromMilliseconds(30),"duplicate activation");
        Check(trip.Pause() && !trip.Pause() && !clock.Running,"deactivate checkpoints only once");
        clock.Running=true;
        Check(!trip.Pause() && clock.Running && trip.Advance(0.1)==TimeSpan.Zero && calls==1,"public transport owns shared clock");
        clock.Running=false;
        Check(trip.TryResume(true,false,false,out first) && !first,"return without repeating introduction");
        Check(trip.BeginClose() && !trip.BeginClose() && !clock.Running,"exit stops time once");
        trip.Ready();
        Check(!trip.TryResume(true,false,false,out _) && trip.Advance(0.1)==TimeSpan.Zero,"save retry dialog cannot resume driving");
        trip.CancelClose();
        Check(!trip.TryResume(true,true,false,out _) && trip.TryResume(true,false,false,out first) && !first,"cancel exit respects open menu");
        trip.BeginClose();
        trip.End();
        trip.CancelClose();
        trip.Ready();
        Check(!trip.TryResume(true,false,false,out _) && !clock.Running,"closed session never restarts");
        var next=new TripSession(new GameClock(now),loop);
        next.Ready();
        Check(next.TryResume(true,false,false,out first) && first,"new trip has its own introduction");
        next.End();
        using var surface=new DriveField();
        using(var screen=new TripScreen(surface)) {
            screen.SetMenu(true);
            screen.ReleaseSurface();
        }
        using(var screen=new TripScreen(surface)) screen.ReleaseSurface();
        Check(surface.Visible,"drive field can receive focus after exit via trip menu");
        Console.WriteLine("PASS trip session, focus, menu, shared clock, save retries and reused driving surface.");
    }

    static void CheckGameTime() {
        CheckTripSession();
        var start=new DateTimeOffset(2026,12,9,23,59,30,TimeSpan.FromHours(3));
        var testClock=new GameClock(start) {Running=true};
        testClock.SetRate(4);
        int calls=0;
        TripLoop loop=null;
        loop=new TripLoop(dt=>{
            calls++;
            Check(loop.Advance(testClock,0.02)==TimeSpan.Zero,"no nested simulation");
            if(calls==3) testClock.Running=false;
        });
        Check(loop.Advance(testClock,0.1)==TimeSpan.FromMilliseconds(90) && calls==3,"pause interrupts accelerated tick");
        Check(loop.Advance(testClock,1)==TimeSpan.Zero,"clock stays paused");
        Check(DrivingWarnings.Combine(null,null,null)==null && DrivingWarnings.Combine("A",null,"B")=="A B","warning order");
        var failedOrder=new FoodOrder {ReducedExperience=7,ReducedRemainder=0.5m};
        try { failedOrder.ConfirmPickup(new DriverProfile(),()=>throw new IOException()); } catch(IOException) { }
        Check(!failedOrder.Collected && failedOrder.ReducedExperience==7 && failedOrder.ReducedRemainder==0.5m,"pickup rollback includes both rewards");
        var normal=new GameClock(start) {Running=true};
        var fast=new GameClock(start) {Running=true};
        fast.SetRate(4);
        var origin=new Spot();
        var stop=new Spot {Y=90,Control=new RoadControl {Kind=ControlKind.Signal}};
        var map=new World {Start=origin};
        Edge(map,origin,stop,301,1);
        Edge(map,stop,new Spot {Y=400},302,1);
        var first=Begin(map,0,280);
        var second=Begin(map,0,280);
        bool firstStopped=false,secondStopped=false;
        for(int i=0;i<3000;i++) normal.Advance(0.03,dt=>{
            first.Tick(dt,false,false,false);
            firstStopped|=first.RoadControls.Blocking;
        });
        for(int i=0;i<300;i++) fast.Advance(0.03,dt=>{
            Check(dt<=0.03,"accelerated physics uses short steps");
            second.Tick(dt,false,false,false);
            secondStopped|=second.RoadControls.Blocking;
        });
        Check(normal.Now==fast.Now && fast.Now==start.AddSeconds(90) && fast.Now.Day==10,
            "equal simulated time at x1 and x10 rolls over the date");
        Check(firstStopped && secondStopped && first.Arrived && second.Arrived &&
            Math.Abs(first.FuelLiters-second.FuelLiters)<0.00001 && Math.Abs(first.Travel-second.Travel)<0.001,
            "accelerated autopilot reaches the same destination with the same fuel use");
        fast.Running=false;
        var pausedAt=fast.Now;
        fast.Advance(600,dt=>{ throw new Exception("simulation tick while the menu is open"); });
        Check(fast.Now==pausedAt,"opening the menu pauses the game clock even at x10");
        var changed=new GameClock(start) {Running=true};
        changed.SetRate(4);
        changed.Advance(0.06,dt=>changed.SetRate(0));
        Check(Math.Abs((changed.Now-start).TotalSeconds-0.087)<0.000001,"slowing down mid-frame leaves the remaining budget at x1");
        var manual=new Drive(map);
        manual.RoadControls.Update(origin.Roads[0],10,0,6.7,false);
        Check(manual.TimeNeedsDriver(false),"manual driving returns to normal speed at a mandatory stop");
        string folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"game-clock")).FullName;
        var profiles=DriverProfiles.Load(folder);
        var firstDriver=profiles.Add("Первый водитель","Мужской","RU");
        var secondDriver=profiles.Add("Второй водитель","Мужской","BY");
        firstDriver.GameTime=GameClock.Stamp(fast.Now);
        secondDriver.GameTime=GameClock.Stamp(start);
        profiles.Save(folder);
        profiles=DriverProfiles.Load(folder);
        DateTimeOffset saved,unchanged;
        Check(GameClock.TryRead(profiles.Drivers[0].GameTime,out saved) &&
            GameClock.TryRead(profiles.Drivers[1].GameTime,out unchanged) && saved==fast.Now &&
            unchanged==start && saved.Offset==start.Offset,"independent clocks and UTC offsets survive restart");
        Check(fast.Describe(false,true,true).StartsWith("00:01:00. 10.12.2026") &&
            fast.Describe(true,false,false).StartsWith("12:01 до полудня. 10 декабря"),"time precedes date in both presentation formats");
        Console.WriteLine("PASS per-driver clock, x1/x10 physics and fuel, slowdown, date rollover and formats.");
    }

    static void CheckCurrencies(string game) {
        var bank=GameCurrencies.Load(game);
        var countries=File.ReadLines(Path.Combine(game,"Countries.tsv")).Where(line=>line.Contains("\t"))
            .Select(line=>line.Split('\t')[0]).ToArray();
        var codes=new HashSet<string>();
        foreach(string country in countries) {
            var driver=new DriverProfile {Country=country};
            string code=bank.CurrencyFor(country);
            codes.Add(code);
            Check(bank.GrantStartingMoney(driver) && !bank.GrantStartingMoney(driver),"starter payment is granted once");
            var usd=bank.ConvertMinor(bank.Balance(driver,code),code,"USD");
            Check(usd>=100000 && usd<=150000,"each country starts within the approved range");
        }
        Check(codes.Count==143 && bank.CurrencyFor("PA")=="PAB" && bank.CurrencyFor("PS")=="ILS" &&
            bank.CurrencyFor("ZW")=="ZWG" && bank.CurrencyFor("BG")=="EUR","approved one-currency mappings");
        var large=BigInteger.Pow(10,90);
        foreach(string from in codes) foreach(string to in codes) {
            var exchanged=bank.ConvertMinor(large,from,to);
            var returned=bank.ConvertMinor(exchanged,to,from);
            Check(exchanged>0 && returned<=large && (from!=to || exchanged==large),"unlimited balance and exact exchange without rounding gains");
        }

        string root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"wallet")).FullName;
        File.Copy(Path.Combine(game,"Countries.tsv"),Path.Combine(root,"Countries.tsv"));
        var embedded=GameCurrencies.Load(root);
        Check(embedded.CurrencyFor("TW")=="TWD","currency data loads after an update that did not extract the TSV");
        var profiles=DriverProfiles.Load(root);
        var russia=profiles.Add("Анна","Женский","RU");
        var usa=profiles.Add("Иван","Мужской","US");
        profiles.Save(root);
        profiles=DriverProfiles.Load(root);
        Check(profiles.Drivers.All(driver=>!driver.StartingMoneyGranted),"old profiles can load without a wallet");
        foreach(var driver in profiles.Drivers) bank.GrantStartingMoney(driver);
        russia=profiles.Drivers[0]; usa=profiles.Drivers[1];
        Check(bank.Balance(russia,"RUB")==10000000 && bank.Balance(usa,"USD")==100000,"independent starting balances");
        Check(!bank.Exchange(russia,10000001,"RUB","USD") && bank.Balance(russia,"RUB")==10000000 &&
            bank.Balance(russia,"USD")==0,"insufficient funds leave both balances intact");
        Check(bank.Exchange(russia,10000000,"RUB","USD") && bank.Balance(russia,"RUB")==0 &&
            bank.Balance(russia,"USD")==122137,"exchange debits and credits exact approved amounts");
        profiles.Save(root);
        profiles=DriverProfiles.Load(root);
        russia=profiles.Drivers[0];
        Check(!bank.GrantStartingMoney(russia) && bank.Balance(russia,"RUB")==0 &&
            bank.Balance(russia,"USD")==122137,"wallet and grant marker survive restart after spending the entire grant");
        bank.Credit(russia,"JPY",large);
        Check(bank.Exchange(russia,large/2,"JPY","EUR") && bank.Balance(russia,"JPY")==large/2 &&
            bank.Balance(russia,"EUR")>0 && bank.Balance(russia,"USD")==122137 &&
            bank.DescribeWallet(russia).Length==3,"one wallet supports several independent balances without a cap");
        Console.WriteLine("PASS 196 starting amounts, all currency pairs, unlimited integers, legacy saves and one-time grants.");
    }
}
