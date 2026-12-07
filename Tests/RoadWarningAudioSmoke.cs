using System;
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

    public static void Run(string folder) {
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
