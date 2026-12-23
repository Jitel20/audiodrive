using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using System.IO.Compression;
using AudioDrive;
static class UpdaterSmoke {
    static void Check(bool ok,string label) { if(!ok) throw new Exception(label); }
    [STAThread] static void Main(string[] args) {
        Check(UpdateProgress.ProgressText(35,100)=="Скачано 35 процентов.","known download length");
        Check(UpdateProgress.ProgressText(2*1048576,0).Contains("2"),"unknown download length");
        Check(UpdateProgress.ProgressText(-1,0).Contains("Проверяю"),"validation progress");
        Check(UpdateOffer.FormatNotes("## Версия\n- Изменение")=="Версия\r\n- Изменение","release notes");
        Check(UpdateOffer.FormatNotes("").Contains("не указал"),"release notes fallback");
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
        Updates.CleanLegacyFiles(test);
        Check(!File.Exists(Path.Combine(test,"UpdateRepository.txt")),"obsolete update configuration removed");
        var app=Path.Combine(test,"game");
        var stage=Path.Combine(app,".updates","test");
        var payload=Path.Combine(stage,"payload");
        Directory.CreateDirectory(Path.Combine(app,"Карты"));
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(app,"SpeechSettings.ini"),"old speech");
        File.WriteAllText(Path.Combine(app,"LandmarkSettings.ini"),"old landmark");
        File.WriteAllText(Path.Combine(app,"Drivers.json"),"old drivers");
        File.WriteAllText(Path.Combine(app,"Admin.key"),"existing local file");
        File.WriteAllText(Path.Combine(app,"Карты","world.pbf"),"old map");
        File.WriteAllText(Path.Combine(app,"Карты","Внешние карты.txt"),"old registry");
        var zip=Path.Combine(stage,"test.zip");
        using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create)) {
            foreach(var file in new[]{"AudioDrive.exe","nvdaControllerClient.dll","NVDA-LICENSE.txt","README.txt","Countries.tsv",
                "Regions.tsv","Economy.tsv","FuelPrices.tsv","demo.osm","junction-course.osm","UpdateRepository.txt","Audio/engine-idle.wav",
                "SpeechSettings.ini","LandmarkSettings.ini","Drivers.json","Admin.key","Карты/world.pbf","../outside.txt","Audio/../outside.txt",
                "RadioDecoder/ffmpeg.exe","RadioDecoder/avcodec-62.dll","RadioDecoder/avdevice-62.dll","RadioDecoder/avfilter-11.dll","RadioDecoder/avformat-62.dll","RadioDecoder/avutil-60.dll","RadioDecoder/swresample-6.dll","RadioDecoder/swscale-9.dll","RadioDecoder/LICENSE.txt","RadioDecoder/extra.exe"})
                using(var writer=new StreamWriter(archive.CreateEntry("AudioDrive/"+file).Open())) writer.Write("new");
        }
        string incomplete=Path.Combine(stage,"incomplete.zip");
        File.Copy(zip,incomplete);
        using(var invalid=ZipFile.Open(incomplete,ZipArchiveMode.Update)) invalid.GetEntry("AudioDrive/RadioDecoder/avcodec-62.dll").Delete();
        bool rejected=false;
        try { Updates.Extract(incomplete,Path.Combine(stage,"incomplete")); } catch(InvalidDataException) { rejected=true; }
        Check(rejected,"incomplete radio decoder rejected before installation");
        Updates.Extract(zip,payload);
        Check(!File.Exists(Path.Combine(payload,"SpeechSettings.ini")) && !Directory.Exists(Path.Combine(payload,"Карты")) &&
            !File.Exists(Path.Combine(stage,"outside.txt")) && !File.Exists(Path.Combine(payload,"RadioDecoder","extra.exe")),"whitelisted extraction");
        Check(!File.Exists(Path.Combine(payload,"Admin.key")),"local access file excluded from update payload");
        Updates.Install(app,stage);
        Check(File.ReadAllText(Path.Combine(app,"Admin.key"))=="existing local file","local access file preserved");
        Check(File.ReadAllText(Path.Combine(app,"AudioDrive.exe"))=="new" && File.ReadAllText(Path.Combine(app,"FuelPrices.tsv"))=="new" && File.ReadAllText(Path.Combine(app,"Economy.tsv"))=="new","executable and fuel prices applied");
        Check(File.ReadAllText(Path.Combine(app,"SpeechSettings.ini"))=="old speech" &&
            File.ReadAllText(Path.Combine(app,"LandmarkSettings.ini"))=="old landmark" &&
            File.ReadAllText(Path.Combine(app,"Drivers.json"))=="old drivers" &&
            File.ReadAllText(Path.Combine(app,"Карты","world.pbf"))=="old map" &&
            File.ReadAllText(Path.Combine(app,"Карты","Внешние карты.txt"))=="old registry","player data preserved");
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
        Console.WriteLine("PASS safe unzip, application replacement, data preservation and rollback");
    }
}
