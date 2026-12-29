using System;
using System.Diagnostics.Metrics;

namespace AudioDrive;

// One UI tick can require several simulation steps. Re-evaluate the time scale
// after each step so a stop cannot be skipped at x10.
internal sealed class TripLoop {
    static readonly Meter Metrics=new("AudioDrive.Simulation");
    static readonly Histogram<double> FrameTime=Metrics.CreateHistogram<double>("frame.interval","ms");
    static readonly Counter<long> SlowFrames=Metrics.CreateCounter<long>("frame.over_budget");
    readonly Action<double> advance;
    readonly Action<bool> checkSpeed;
    double elapsed;
    bool advancing;

    internal TripLoop(Action<double> simulate,Action<bool> checkSpeed=null) {
        this.checkSpeed=checkSpeed;
        advance=dt=>{ simulate(dt); checkSpeed?.Invoke(false); };
    }

    internal void ResetCheckpoint() => elapsed=0;
    internal bool CheckpointDue => elapsed>=30;
    internal TimeSpan Advance(GameClock clock,double seconds) {
        if(advancing || !clock.Running || !double.IsFinite(seconds) || seconds<=0) return TimeSpan.Zero;
        advancing=true;
        try {
            FrameTime.Record(seconds*1000);
            if(seconds>0.1) SlowFrames.Add(1);
            checkSpeed?.Invoke(true);
            var before=clock.Now;
            clock.Advance(seconds,advance);
            elapsed+=seconds;
            return clock.Now-before;
        } finally { advancing=false; }
    }
}
