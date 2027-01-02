using System;
using System.IO;
using System.Linq;
using AudioDrive;

static class RoadWarningAudioSmoke {
    static void Check(bool condition,string message) {
        if(!condition) throw new Exception(message);
    }

    static void CheckState(ControlKind kind,Cue expected,double closedPhase,double untilClear) {
        var road=new Road { To=new Spot(), Length=80, Control=new RoadControl { Kind=kind } };
        var control=new RoadControlRun();
        control.Update(road,30,0,closedPhase,true);
        Check(control.WarningLoop==expected,"sustained warning on approach");
        control.Update(road,1,0,0.5,true);
        Check(control.WarningLoop==expected && !control.Signal.HasValue,"warning persists without a new event");
        control.Update(road,1,0,untilClear,true);
        Check(!control.WarningLoop.HasValue &&
            control.Signal==(kind==ControlKind.Signal ? Cue.SignalGreen : Cue.CrossingClear),"loop stops on clear");
        control.Update(road,1,0,closedPhase,true);
        Check(control.WarningLoop==expected,"warning starts again");
        control.Update(road,90,0,0,true);
        Check(!control.WarningLoop.HasValue,"warning stops outside approach range");
        control.Update(road,1,0,0,true);
        control.Passed(road);
        Check(!control.WarningLoop.HasValue,"warning stops at passage");
    }

    static void CheckLoop(string folder,string name,Cue cue) {
        int frames=AudioMix.ReadWave(folder,name).Length;
        Check(frames>0,"valid WAV: "+name);
        var mix=new AudioMix(folder);
        var first=new short[frames*2];
        var next=new short[first.Length];
        var released=new short[1024];
        mix.Render(first,true,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false,warningLoop:cue);
        mix.Render(next,true,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false,warningLoop:cue);
        Check(first.Any(sample=>sample!=0) && first.SequenceEqual(next),"warning clip repeats at its original length");
        mix.Render(released,true,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
        Check(released.Skip(420).All(sample=>sample==0),"warning fades out when cleared");
        mix.Play(cue,0,true);
        mix.Render(first,false,false,false,RoadSound.Asphalt,0,false,1);
        mix.Render(next,false,false,false,RoadSound.Asphalt,0,false,1);
        Check(first.Any(sample=>sample!=0) && next.All(sample=>sample==0),"lesson plays one cycle");
    }

    static void CheckJunctionChannels(string folder) {
        var mix=new AudioMix(folder);
        int clipFrames=AudioMix.ReadWave(folder,"junction").Length;
        Check(clipFrames>0,"valid junction WAV");
        int gapFrames=AudioMix.Rate*30/1000;
        var output=new short[(clipFrames*2+gapFrames)*2];
        mix.Play(Cue.JunctionBoth,0);
        mix.Render(output,true,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
        for(int i=0;i<output.Length/2;i++) {
            if(i<clipFrames) Check(output[i*2]==0,"first junction cue is right only");
            else if(i<clipFrames+gapFrames) Check(output[i*2]==0 && output[i*2+1]==0,"gap between junction cues");
            else Check(output[i*2+1]==0 && output[i*2]==output[(i-clipFrames-gapFrames)*2+1],
                "second junction cue matches the first in the left channel");
        }
        Check(output.Any(sample=>sample!=0),"junction cue is audible");
        foreach(int direction in new[] { -1,1 }) {
            mix.Play(Cue.JunctionSide,direction);
            mix.Render(output,true,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
            Check(output.Any(sample=>sample!=0),"single turn cue is audible");
            for(int i=direction<0 ? 1 : 0;i<output.Length;i+=2)
                Check(output[i]==0,"opposite channel remains silent for a single turn");
        }
    }

    static void CheckTrackPasses(string folder) {
        string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"rail-audio.osm");
        File.WriteAllText(file,@"<osm version='0.6'>
            <node id='1' lat='0' lon='0'/><node id='2' lat='0.002' lon='0'/>
            <node id='3' lat='-0.004' lon='0.0002'/><node id='4' lat='0.004' lon='0.0002'/>
            <node id='5' lat='-0.004' lon='0.004'/><node id='6' lat='0.004' lon='0.004'/>
            <node id='7' lat='-0.004' lon='-0.004'/><node id='8' lat='0.004' lon='-0.004'/>
            <way id='11'><nd ref='1'/><nd ref='2'/><tag k='highway' v='residential'/></way>
            <way id='12'><nd ref='3'/><nd ref='4'/><tag k='railway' v='tram'/></way>
            <way id='13'><nd ref='5'/><nd ref='6'/><tag k='railway' v='rail'/><tag k='bridge' v='yes'/></way>
            <way id='14'><nd ref='7'/><nd ref='8'/><tag k='railway' v='rail'/><tag k='tunnel' v='yes'/></way>
            </osm>");
        var world=MapImport.Load(file,0,0,_=>{});
        double dx,dy;
        Check(world.Tracks.Nearest(TrackKind.Tram,0,0,85,out dx,out dy) && dx>20 && Math.Abs(dy)<0.1,
            "unnamed tram track is audible at its midpoint with no shared road nodes");
        Check(world.Tracks.Nearest(TrackKind.Railway,396,0,170,out dx,out dy) && dx>40,
            "railway bridge is audible from the adjacent road");
        Check(!world.Tracks.Nearest(TrackKind.Railway,-440,0,170,out dx,out dy),"underground railway is excluded");
        foreach(var kind in new[]{TrackKind.Tram,TrackKind.Railway}) {
            double x=kind==TrackKind.Tram ? 0 : 396;
            var director=new TrackPasses();
            TrackPass first=null,last=null;
            for(int seconds=0;seconds<180;seconds++) {
                var pass=director.Sample(world.Tracks,x,0,0,1,1,false);
                if(pass==null) continue;
                Check(pass.Kind==kind && pass.Gain>0 && pass.Pan>0,"pass follows track geometry");
                if(first==null) first=pass;
                last=pass;
            }
            Check(first!=null && last.Token!=first.Token,"pass repeats when staying near the tracks");
            Check(director.Sample(world.Tracks,9000,9000,0,1,1,false)==null,"pass stops outside the audible area");
            var audio=new AmbientAudio(folder);
            audio.Select(new EnvironmentFrame(Surrounding.Motorway,new AudiblePlace[0],first));
            double leftEnergy=0,rightEnergy=0;
            for(int i=0;i<AudioMix.Rate*3;i++) {
                double left=0,right=0;
                audio.Add(ref left,ref right,1,1);
                leftEnergy+=Math.Abs(left); rightEnergy+=Math.Abs(right);
            }
            Check(rightEnergy>1000 && rightEnergy>leftEnergy,"recording renders on the corresponding side");
        }
        Check(new TrackPasses().Sample(world.Tracks,396,0,0,1,10,true)==null,"controlled crossing owns its train sound");
        Console.WriteLine("PASS track geometry, recurring audio, stereo side and crossing priority.");
    }

    static void CheckSeatBeltSounds(string folder) {
        foreach(var sample in new[]{Tuple.Create("belt-fastened",Cue.BeltFastened),Tuple.Create("belt-released",Cue.BeltReleased),
            Tuple.Create("belt-warning",Cue.BeltWarning)}) {
            int frames=AudioMix.ReadWave(folder,sample.Item1).Length;
            Check(frames>0 && frames<2*AudioMix.Rate,"valid and short seat belt WAV: "+sample.Item1);
            var mix=new AudioMix(folder);
            var clip=new short[frames*2];
            mix.Play(sample.Item2,0);
            mix.Render(clip,true,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
            Check(clip.Any(value=>Math.Abs((int)value)>500),"seat belt cue is audible in the drive mix: "+sample.Item1);
        }
    }

    static void CheckActionSounds(string folder) {
        var mix=new AudioMix(folder);
        var buffer=new short[AudioMix.Rate*10];
        foreach(Cue cue in Enum.GetValues(typeof(Cue))) {
            if(cue<Cue.StarterFailed) continue;
            mix.Play(cue,0);
            mix.Render(buffer,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
            Check(buffer.Any(value=>Math.Abs((int)value)>50),"action sound is available and audible during menus: "+cue);
        }
        // The rail traction sample lasts six seconds. A delay check needs a silent baseline.
        mix=new AudioMix(folder);
        mix.Play(Cue.Stamp,0,delayMs:250);
        var delayed=new short[AudioMix.Rate/5*2];
        mix.Render(delayed,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
        Check(delayed.All(value=>value==0),"queued action sound respects its delay");
        mix.Render(buffer,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
        Check(buffer.Any(value=>value!=0),"delayed action sound plays in menu");
        mix.Render(buffer,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false,indoor:IndoorSound.Home);
        Check(buffer.Any(value=>value!=0),"housing ambience is audible in the menu");
        mix.Render(buffer,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
        Check(buffer.Skip(AudioMix.Rate*4).All(value=>value==0),"housing ambience stops after leaving");
        foreach(var entry in new[]{Tuple.Create("metal",RoadSound.Metal,"metal-road"),Tuple.Create("wet",RoadSound.Wet,"wet-road"),
            Tuple.Create("snow",RoadSound.Snow,"snow-road"),Tuple.Create("concrete:plates",RoadSound.Concrete,"concrete-road")}) {
            Check(AudioMix.Classify(entry.Item1)==entry.Item2 && AudioMix.ReadWave(folder,entry.Item3).Any(value=>value!=0),"road surface recording: "+entry.Item1);
        }
        Check(AudioMix.ReadWave(folder,"wiper").Any(value=>value!=0),"windshield wiper recording exists");
        var world=new World();
        var start=new Spot {X=-20,Y=0}; var end=new Spot {X=20,Y=0};
        var bridge=new Road {To=end,Context=RoadContext.Bridge,Layer=1,HalfWidth=4};
        start.Roads.Add(bridge); world.JunctionData.Add(start); world.JunctionData.Add(end);
        var ground=new Road {Layer=0}; var acoustic=new RoadAcoustics();
        Check((acoustic.Sample(world,ground,0,0)&RoadContext.Covered)!=0,"acoustic cover below an elevated bridge");
        Check((acoustic.Sample(world,ground,0,20)&RoadContext.Covered)==0,"no acoustic cover beside bridge");
        Check(acoustic.Sample(world,bridge,0,0)==RoadContext.Bridge,"bridge deck avoids its own underpass echo");
        Console.WriteLine("PASS interaction sounds, delayed audio, indoor ambience, road surface recordings and underpass acoustics.");
    }

    public static void Run(string folder) {
        int mailFrames=AudioMix.ReadWave(folder,"new-mail").Length;
        var mail=new short[mailFrames*2];
        var mailMix=new AudioMix(folder);
        mailMix.Play(Cue.NewMail,0);
        mailMix.Render(mail,false,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
        Check(mail.Any(value=>value!=0),"mail notification plays while the trip is paused in the phone menu");
        int frames=AudioMix.ReadWave(folder,"lane-added").Length;
        Check(frames>0 && frames<AudioMix.Rate/2,"short lane expansion recording");
        foreach(int side in new[]{-1,1}) {
            var expansionMix=new AudioMix(folder);
            var output=new short[frames*2];
            expansionMix.Play(Cue.LaneAdded,side);
            expansionMix.Render(output,true,false,false,RoadSound.Asphalt,0,false,1,engineRunning:false);
            Check(output.Any(value=>value!=0) && output.Where((value,index)=>index%2==(side<0 ? 1 : 0)).All(value=>value==0),
                "new lane cue plays on the announced side only");
        }
        CheckSeatBeltSounds(folder);
        CheckActionSounds(folder);
        CheckTrackPasses(folder);
        CheckJunctionChannels(folder);
        CheckState(ControlKind.Signal,Cue.SignalRed,17,10.5);
        CheckState(ControlKind.Pedestrian,Cue.CrossingWait,20,7.5);
        CheckLoop(folder,"signal-red",Cue.SignalRed);
        CheckLoop(folder,"crossing-wait",Cue.CrossingWait);
        var mix=new AudioMix(folder);
        var lane=new short[AudioMix.Rate*6];
        mix.Play(Cue.LaneChange,0.72f,true);
        mix.Render(lane,false,false,false,RoadSound.Asphalt,0,false,1);
        int peakLeft=0,peakRight=0;
        for(int i=0;i<lane.Length;i+=2) {
            peakLeft=Math.Max(peakLeft,Math.Abs((int)lane[i]));
            peakRight=Math.Max(peakRight,Math.Abs((int)lane[i+1]));
        }
        Check(peakLeft>0 && peakRight>peakLeft && lane.Skip(AudioMix.Rate*4).All(sample=>sample==0),
            "lane crossing plays once with directional panning");
        Console.WriteLine("PASS repeating road warnings, directional lane cue, right-then-left and single-turn junction cues.");
    }
}
