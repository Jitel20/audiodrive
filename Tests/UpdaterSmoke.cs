using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using System.IO.Compression;
using AudioDrive;
static class UpdaterSmoke {
    static void Check(bool ok,string label) { if(!ok) throw new Exception(label); }
    static void CheckInterruptedUpdates(string test,string zip) {
        for(int stop=0;stop<=12;stop++) {
            string app=Path.Combine(test,"interrupt "+stop);
            string stage=Path.Combine(app,".updates","112233aabbcc");
            Directory.CreateDirectory(stage);
            Updates.Extract(zip,Path.Combine(stage,"payload"));
            File.WriteAllText(Path.Combine(app,"Drivers.sqlite"),"profile");
            File.WriteAllText(Path.Combine(app,"AudioDrive.exe"),"old app");
            File.WriteAllText(Path.Combine(app,"README.txt"),"old readme");
            Directory.CreateDirectory(Path.Combine(app,"Support"));
            File.WriteAllText(Path.Combine(app,"Support","Leg.txt"),"old license");
            var changes=Updates.PrepareInstall(app,stage);
            Check(changes.Length==12 && changes[^1].Name=="AudioDrive.exe","executable is last");
            for(int i=0;i<stop;i++) Updates.ApplyChange(app,stage,changes[i]);
            // Lost staging files do not mean the last replacement succeeded.
            if(stop==7) File.Delete(Path.Combine(stage,"payload","AudioDrive.exe"));
            if(stop==11) {
                string backup=Path.Combine(stage,"backup","README.txt");
                File.WriteAllText(backup,"broken");
                bool rejected=false;
                try { Updates.RecoverInstall(app); } catch(InvalidDataException) { rejected=true; }
                Check(rejected && File.Exists(Path.Combine(stage,"install.pending")),"damaged backup blocks incomplete recovery");
                File.WriteAllText(backup,"old readme");
            }
            Updates.RecoverInstall(app);
            Updates.RecoverInstall(app);
            Check(File.Exists(Path.Combine(stage,"installed")) && File.ReadAllText(Path.Combine(app,"Drivers.sqlite"))=="profile","finish once, preserve database");
            foreach(var file in changes) {
                var name=Path.Combine(app,file.Name);
                string expected=stop==12 ? "new" : file.Name switch {
                    "AudioDrive.exe"=>"old app", "README.txt"=>"old readme", "Support/Leg.txt"=>"old license", _=>null
                };
                Check(expected==null ? !File.Exists(name) : File.ReadAllText(name)==expected,"interrupted install after "+stop+" files: "+file.Name);
            }
        }
        var folder=Path.Combine(test,"invalid recovery");
        var bad=Path.Combine(folder,".updates","abc123abc123");
        Directory.CreateDirectory(bad);
        File.WriteAllText(Path.Combine(folder,"Drivers.sqlite"),"original");
        File.WriteAllText(Path.Combine(bad,"install.pending"),"- "+new string('A',64)+" Drivers.sqlite");
        bool blocked=false;
        try { Updates.RecoverInstall(folder); } catch(InvalidDataException) { blocked=true; }
        Check(blocked && File.ReadAllText(Path.Combine(folder,"Drivers.sqlite"))=="original","invalid recovery plan leaves user files alone");
        using var owner=Program.InstanceLock(folder);
        Check(Program.TryEnter(owner),"obtain game lock");
        try {
            bool entered=false;
            var other=new System.Threading.Thread(()=>{
                using var worker=Program.InstanceLock(folder+Path.DirectorySeparatorChar);
                entered=Program.TryEnter(worker);
                if(entered) worker.ReleaseMutex();
            });
            other.Start(); other.Join();
            Check(!entered,"worker and game use the same lock");
        } finally { owner.ReleaseMutex(); }
        Console.WriteLine("PASS interrupted updates at 13 boundaries, recovery retry, invalid journal and shared lock.");
    }
    static void CheckDiagnostics(string root) {
        var path=Path.Combine(root,"Diagnostics","errors.log");
        Check(!File.Exists(path),"no log before first error");
        try { throw new IOException("secret-profile-and-address"); }
        catch(IOException error) { Diagnostics.Record(root,"update.check",error); }
        var log=File.ReadAllText(path);
        Check(log.Contains("IOException") && log.Contains("CheckDiagnostics") && log.Contains(Updates.VersionText)
            && !log.Contains("secret-profile") && !log.Contains(root),"diagnostic metadata excludes messages and paths");
        File.WriteAllText(path,new string('x',128*1024));
        Diagnostics.Record(root,"test",new IOException());
        Check(File.Exists(path+".old") && new FileInfo(path).Length<1024,"bounded diagnostic log");
        Diagnostics.Record(path,"test",new IOException());
        Console.WriteLine("PASS private error log, rotation and unavailable diagnostic directory.");
    }
    internal static void Run(string[] args) {
        Check(UpdateProgress.ProgressText(35,100)=="Скачано 35 процентов.","known download length");
        Check(UpdateProgress.ProgressText(2*1048576,0).Contains("2"),"unknown download length");
        Check(UpdateProgress.ProgressText(-1,0).Contains("Проверяю"),"validation progress");
        Check(UpdateOffer.FormatNotes("## Версия\n- Изменение")=="Версия\r\n- Изменение","release notes");
        Check(UpdateOffer.FormatNotes("").Contains("не указал"),"release notes fallback");
        Check(!Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.128",published_at="2026-12-23T17:14:47Z"}),"last development release ignored after the version reset");
        Check(!Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.1",published_at="2026-12-24T00:00:00Z"}) &&
            !Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.1.1",published_at="2026-12-24T00:00:00Z"}) &&
            !Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.1.2",published_at="2026-12-24T00:00:00Z"}) &&
            !Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.1.3",published_at="2026-12-24T00:00:00Z"}) &&
            !Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.1.3.1",published_at="2026-12-24T00:00:00Z"}) &&
            !Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.1.3.2",published_at="2026-12-24T00:00:00Z"}) &&
            !Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.1.3.3",published_at="2026-12-24T00:00:00Z"}) &&
            !Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.1.3.4",published_at="2026-12-24T00:00:00Z"}) &&
            !Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.1.3.5",published_at="2026-12-24T00:00:00Z"}) &&
            !Updates.IsNewPublicRelease(new Updates.Release {tag_name="v0.2",published_at="2026-12-24T00:00:00Z"}) &&
            !Updates.IsNewPublicRelease(new Updates.Release {tag_name="v"+Updates.VersionText,published_at="2026-12-24T00:00:00Z"}) &&
            Updates.IsNewPublicRelease(new Updates.Release {tag_name="v99.0",published_at="2026-12-24T00:00:00Z"}),"only newer public versions are offered");
        var stable=new Updates.Asset {name="AudioDrive-Windows-x64.zip"};
        var legacy=new Updates.Asset {name="AudioDrive-0.2.1-Windows-x64.zip"};
        var release=new Updates.Release {tag_name="v0.2.1",assets=new[]{legacy,stable}};
        Check(Updates.FindArchive(release)==stable,"stable archive is selected when both aliases are present");
        release.assets=new[]{stable};
        Check(Updates.FindArchive(release)==stable,"single stable release archive is supported");
        release.assets=new[]{legacy};
        Check(Updates.FindArchive(release)==legacy,"older versioned archive remains supported");
        release.assets=new Updates.Asset[0];
        Check(Updates.FindArchive(release)==null,"missing archive is rejected");
        string announced=null;
        var instance=BindingFlags.NonPublic|BindingFlags.Instance;
        using(var offer=(UpdateOffer)Activator.CreateInstance(typeof(UpdateOffer),instance,null,
            new object[]{new Updates.Release {tag_name="v100.0",body="Первое изменение\nВторое изменение"},false},null)) {
            var controls=(Control[])typeof(UpdateOffer).GetField("stops",instance).GetValue(offer);
            Check(controls.Length==4 && controls[0] is ListBox && controls[1] is ListBox && controls[2] is Button && controls[3] is Button,
                "version line and native confirmation and decline buttons");
            Check(((ListBox)controls[0]).Items[0].ToString().Contains("v100.0"),"version line contains offered version");
            Check(((Button)controls[2]).DialogResult==DialogResult.OK && ((Button)controls[3]).DialogResult==DialogResult.Cancel,
                "confirmation and decline results");
            offer.ActiveControl=controls[0];
            var handler=typeof(UpdateOffer).GetMethod("ProcessCmdKey",instance);
            var message=Message.Create(IntPtr.Zero,0x100,(IntPtr)Keys.Down,IntPtr.Zero);
            Check((bool)handler.Invoke(offer,new object[]{message,Keys.Down}) && offer.ActiveControl==controls[1],"down to visible release notes");
            Check((bool)handler.Invoke(offer,new object[]{message,Keys.Down}) && offer.ActiveControl==controls[1] && ((ListBox)controls[1]).SelectedIndex==1,"down reads next change");
            Check((bool)handler.Invoke(offer,new object[]{message,Keys.Down}) && offer.ActiveControl==controls[2],"down to confirm");
            Check((bool)handler.Invoke(offer,new object[]{message,Keys.Down}) && offer.ActiveControl==controls[3],"down to decline");
            Check((bool)handler.Invoke(offer,new object[]{message,Keys.Down}) && offer.ActiveControl==controls[0],"down wraps to version");
            Check((bool)handler.Invoke(offer,new object[]{message,Keys.Up}) && offer.ActiveControl==controls[3],"up wraps to decline");
        }
        using(var dialog=(UpdateProgress)Activator.CreateInstance(typeof(UpdateProgress),instance,null,
            new object[]{args[0],new Updates.Release(),(Action<string>)(message=>announced=message)},null)) {
            typeof(UpdateProgress).GetMethod("Record",instance).Invoke(dialog,new object[]{42L,100L});
            var key=Message.Create(IntPtr.Zero,0x100,(IntPtr)Keys.Space,IntPtr.Zero);
            Check((bool)typeof(UpdateProgress).GetMethod("ProcessCmdKey",instance).Invoke(dialog,new object[]{key,Keys.Space})
                && announced=="Скачано 42 процентов.","Space announces current download progress");
        }
        string test=Path.Combine(args[0],Guid.NewGuid().ToString("N").Substring(0,8));
        Directory.CreateDirectory(test);
        Check(Updates.Repository(test)=="Jitel20/audiodrive","missing repository falls back to official source");
        File.WriteAllText(Path.Combine(test,"UpdateRepository.txt"),"");
        Check(Updates.Repository(test)=="Jitel20/audiodrive","empty repository falls back to official source");
        File.WriteAllText(Path.Combine(test,"UpdateRepository.txt"),"owner/example");
        Check(Updates.Repository(test)=="Jitel20/audiodrive","official repository embedded regardless of old configuration");
        string Stage(string id)=>Directory.CreateDirectory(Path.Combine(test,".updates",id)).FullName;
        string abandoned=Stage("abc000000001"),pending=Stage("abc000000002"),unknown=Stage("abc000000003");
        File.WriteAllText(Path.Combine(abandoned,"release.zip"),"partial");
        File.WriteAllText(Path.Combine(pending,"install.pending"),"journal");
        File.WriteAllText(Path.Combine(unknown,"other.txt"),"unrelated");
        Updates.CleanLegacyFiles(test);
        Check(!Directory.Exists(abandoned) && Directory.Exists(pending) && Directory.Exists(unknown),"clean only unfinished downloads");
        Check(!File.Exists(Path.Combine(test,"UpdateRepository.txt")),"obsolete update configuration removed");
        var app=Path.Combine(test,"game");
        var stage=Path.Combine(app,".updates","test");
        var payload=Path.Combine(stage,"payload");
        Directory.CreateDirectory(Path.Combine(app,"Карты"));
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(app,"SpeechSettings.ini"),"old speech");
        File.WriteAllText(Path.Combine(app,"LandmarkSettings.ini"),"old landmark");
        File.WriteAllText(Path.Combine(app,"Drivers.json"),"old drivers");
        File.WriteAllText(Path.Combine(app,"Drivers.sqlite"),"current");
        File.WriteAllText(Path.Combine(app,"Drivers.sqlite.bak"),"backup");
        File.WriteAllText(Path.Combine(app,"Admin.key"),"existing local file");
        File.WriteAllText(Path.Combine(app,"Карты","world.pbf"),"old map");
        File.WriteAllText(Path.Combine(app,"Карты","Внешние карты.txt"),"old registry");
        var zip=Path.Combine(stage,"test.zip");
        using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create)) {
            foreach(var file in new[]{"AudioDrive.exe","Support/nvdaControllerClient.dll","Support/Leg.txt","README.txt","Countries.tsv",
                "Regions.tsv","Economy.tsv","FuelPrices.tsv","demo.osm","junction-course.osm","UpdateRepository.txt","Audio/engine-idle.wav",
                "SpeechSettings.ini","LandmarkSettings.ini","Drivers.json","Drivers.sqlite","Drivers.sqlite.bak","Admin.key","Карты/world.pbf","../outside.txt","Audio/../outside.txt",
                "Support/ffmpeg.exe","Support/avcodec-62.dll","Support/avdevice-62.dll","Support/avfilter-11.dll","Support/avformat-62.dll","Support/avutil-60.dll","Support/swresample-6.dll","Support/swscale-9.dll","Support/extra.exe"})
                using(var writer=new StreamWriter(archive.CreateEntry("AudioDrive/"+file).Open())) writer.Write("new");
        }
        string incomplete=Path.Combine(stage,"incomplete.zip");
        File.Copy(zip,incomplete);
        using(var invalid=ZipFile.Open(incomplete,ZipArchiveMode.Update)) invalid.GetEntry("AudioDrive/Support/avcodec-62.dll").Delete();
        bool rejected=false;
        try { Updates.Extract(incomplete,Path.Combine(stage,"incomplete")); } catch(InvalidDataException) { rejected=true; }
        Check(rejected,"incomplete radio decoder rejected before installation");
        Updates.Extract(zip,payload);
        Check(!File.Exists(Path.Combine(payload,"SpeechSettings.ini")) && !Directory.Exists(Path.Combine(payload,"Карты")) &&
            !File.Exists(Path.Combine(stage,"outside.txt")) && !File.Exists(Path.Combine(payload,"Support","extra.exe")) &&
            !File.Exists(Path.Combine(payload,"FuelPrices.tsv")) && !File.Exists(Path.Combine(payload,"Economy.tsv")),"whitelisted extraction");
        Check(!File.Exists(Path.Combine(payload,"Admin.key")),"local access file excluded from update payload");
        Updates.Install(app,stage);
        Check(File.ReadAllText(Path.Combine(app,"Admin.key"))=="existing local file","local access file preserved");
        Check(File.ReadAllText(Path.Combine(app,"AudioDrive.exe"))=="new" && File.ReadAllText(Path.Combine(app,"Support","Leg.txt"))=="new" &&
            File.ReadAllText(Path.Combine(app,"Support","ffmpeg.exe"))=="new","executable and support files applied");
        Check(File.ReadAllText(Path.Combine(app,"SpeechSettings.ini"))=="old speech" &&
            File.ReadAllText(Path.Combine(app,"LandmarkSettings.ini"))=="old landmark" &&
            File.ReadAllText(Path.Combine(app,"Drivers.json"))=="old drivers" &&
            File.ReadAllText(Path.Combine(app,"Drivers.sqlite"))=="current" &&
            File.ReadAllText(Path.Combine(app,"Drivers.sqlite.bak"))=="backup" &&
            File.ReadAllText(Path.Combine(app,"Карты","world.pbf"))=="old map" &&
            File.ReadAllText(Path.Combine(app,"Карты","Внешние карты.txt"))=="old registry","player data preserved");
        Directory.CreateDirectory(Path.Combine(app,"RadioDecoder"));
        Directory.CreateDirectory(Path.Combine(app,"Audio"));
        File.WriteAllText(Path.Combine(app,"RadioDecoder","ffmpeg.exe"),"old decoder");
        File.WriteAllText(Path.Combine(app,"RadioDecoder","avcodec-62.dll"),"old codec");
        File.WriteAllText(Path.Combine(app,"Audio","SOURCES.txt"),"old notices");
        File.WriteAllText(Path.Combine(app,"nvdaControllerClient.dll"),"old nvda");
        File.WriteAllText(Path.Combine(app,"NVDA-LICENSE.txt"),"old license");
        Updates.CleanLegacyFiles(app);
        Check(!File.Exists(Path.Combine(app,"README.txt")) &&
            File.ReadAllText(Path.Combine(app,"Readme-Ru.txt")).Contains("Портативная аудиоигра") &&
            File.ReadAllText(Path.Combine(app,"Readme-eng.txt")).Contains("A portable audio game"),
            "bilingual readmes replace legacy readme after an update");
        Check(!Directory.Exists(Path.Combine(app,"RadioDecoder")) && !Directory.Exists(Path.Combine(app,"Audio")) &&
            !File.Exists(Path.Combine(app,"nvdaControllerClient.dll")) && !File.Exists(Path.Combine(app,"NVDA-LICENSE.txt")) &&
            File.Exists(Path.Combine(app,"Support","Leg.txt")) && File.Exists(Path.Combine(app,"Drivers.json")),
            "obsolete runtime and legal files removed after full Support folder is installed");
        stage=Path.Combine(app,".updates","failure");
        payload=Path.Combine(stage,"payload");
        Updates.Extract(zip,payload);
        var readme=Path.Combine(app,"README.txt");
        File.WriteAllText(readme,"before update");
        using(var locked=File.Open(Path.Combine(app,"AudioDrive.exe"),FileMode.Open,FileAccess.Read,FileShare.None)) {
            bool failed=false;
            try { Updates.Install(app,stage); } catch(IOException) { failed=true; }
            Check(failed,"locked executable fails");
            Check(File.ReadAllText(readme)=="before update","rollback restores updated files");
        }
        CheckInterruptedUpdates(test,zip);
        CheckDiagnostics(test);
        Console.WriteLine("PASS safe unzip, application replacement, data preservation and rollback");
    }
}
