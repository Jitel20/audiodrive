using System;
using System.IO;
using System.IO.Compression;
using AudioDrive;
static class UpdaterSmoke {
    static void Check(bool ok,string label) { if(!ok) throw new Exception(label); }
    static void Main(string[] args) {
        string test=Path.Combine(args[0],Guid.NewGuid().ToString("N").Substring(0,8));
        Directory.CreateDirectory(test);
        var app=Path.Combine(test,"game");
        var stage=Path.Combine(app,".updates","test");
        var payload=Path.Combine(stage,"payload");
        Directory.CreateDirectory(Path.Combine(app,"Карты"));
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(app,"SpeechSettings.ini"),"old speech");
        File.WriteAllText(Path.Combine(app,"LandmarkSettings.ini"),"old landmark");
        File.WriteAllText(Path.Combine(app,"Карты","world.pbf"),"old map");
        File.WriteAllText(Path.Combine(app,"Карты","Внешние карты.txt"),"old registry");
        var zip=Path.Combine(stage,"test.zip");
        using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create)) {
            foreach(var file in new[]{"AudioDrive.exe","nvdaControllerClient.dll","NVDA-LICENSE.txt","README.txt","Countries.tsv",
                "Regions.tsv","demo.osm","junction-course.osm","UpdateRepository.txt","Audio/engine-idle.wav",
                "SpeechSettings.ini","LandmarkSettings.ini","Карты/world.pbf","../outside.txt","Audio/../outside.txt"})
                using(var writer=new StreamWriter(archive.CreateEntry("AudioDrive/"+file).Open())) writer.Write("new");
        }
        Updates.Extract(zip,payload);
        Check(!File.Exists(Path.Combine(payload,"SpeechSettings.ini")) && !Directory.Exists(Path.Combine(payload,"Карты")) &&
            !File.Exists(Path.Combine(stage,"outside.txt")),"whitelisted extraction");
        Updates.Install(app,stage);
        Check(File.ReadAllText(Path.Combine(app,"AudioDrive.exe"))=="new","executable applied");
        Check(File.ReadAllText(Path.Combine(app,"SpeechSettings.ini"))=="old speech" &&
            File.ReadAllText(Path.Combine(app,"LandmarkSettings.ini"))=="old landmark" &&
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
