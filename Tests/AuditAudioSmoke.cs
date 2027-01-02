using System;
using System.IO;
using System.Linq;
using AudioDrive;

static class AuditAudioSmoke {
    static void Check(bool success,string detail) {
        if(!success) throw new InvalidOperationException("Audio audit: "+detail);
    }

    public static void Run(string game) {
        string folder=Path.Combine(game,"Audio");
        var archive=AudioArchive.Open(folder);
        Check(archive!=null,"audio archive");
        foreach(string name in archive.Names) {
            int channels=name is "bridge-air" or "menu-music" or "update-found" ? 2 : 1;
            var samples=archive.Read(name,channels,name=="menu-music" ? 900 : 30);
            for(int c=0;c<channels;c++) {
                int i=c;
                while(i<samples.Length && samples[i]==0) i+=channels;
                Check(i<samples.Length,"empty or malformed channel "+c+" in "+name);
            }
        }
        var actual=new AudioMix(folder) { Vehicle=2 };
        var baseline=new AudioMix(folder) { Vehicle=2 };
        var a=new short[AudioMix.Rate*2];
        var b=new short[a.Length];
        void Render(Cue? loop=null) {
            actual.Render(a,false,false,false,RoadSound.Asphalt,0,false,1,warningLoop:loop);
            baseline.Render(b,false,false,false,RoadSound.Asphalt,0,false,1);
        }
        Render();
        Check(a.SequenceEqual(b),"identical minibus beds");
        Render(Cue.SignalRed);
        Check(!a.SequenceEqual(b),"sustained red light in minibus");
        Render(Cue.CrossingWait);
        Check(!a.SequenceEqual(b),"sustained crossing in minibus");
        Render();
        Render();
        Check(a.SequenceEqual(b),"warning release");
        var requests=new AudioRequests();
        requests.Post(new RoadContact(RoadImpact.Railway,12),false);
        requests.Drain(actual,false,false);
        Render();
        Check(!a.SequenceEqual(b),"minibus railway crossing");
        actual=new AudioMix(folder) { Vehicle=2, PassengerTaxi=true };
        baseline=new AudioMix(folder) { Vehicle=2, PassengerTaxi=true };
        requests.Post(new RoadContact(RoadImpact.Railway,12),false);
        requests.Drain(actual,false,false);
        Render(Cue.CrossingWait);
        Check(a.SequenceEqual(b),"passenger taxi must ignore driver-only warnings");
        foreach(int id in new[]{1,2,3}) {
            actual=new AudioMix(folder) { Vehicle=id, Motion=12 };
            baseline=new AudioMix(folder) { Vehicle=id, Motion=12 };
            actual.Render(a,false,false,false,RoadSound.Asphalt,0,false,1,laneLine:1,tireSlip:1,shoulder:-1,verge:1,grassShoulder:true);
            baseline.Render(b,false,false,false,RoadSound.Asphalt,0,false,1);
            Check(a.SequenceEqual(b),"parked car tyre sounds must not spill into road service "+id);
        }
        Console.WriteLine("PASS all packed audio channels, minibus road warnings and rail crossing, passenger taxi and parked-car isolation.");
    }
}
