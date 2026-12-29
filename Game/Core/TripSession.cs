using System;

namespace AudioDrive;

// The car and public transport share the driver's clock. Only stop the clock
// when suspending an active car trip, never on a repeated focus notification.
internal sealed class TripSession {
    enum Phase { Preparing, Suspended, Driving, Closing, Closed }
    readonly TripLoop loop;
    Phase phase=Phase.Preparing;
    Phase beforeClose;
    bool started;
    internal GameClock Clock { get; }
    internal bool Paused => phase!=Phase.Driving;
    internal bool Closing => phase is Phase.Closing or Phase.Closed;

    internal TripSession(GameClock clock,TripLoop simulation) {
        Clock=clock;
        Clock.Running=false;
        loop=simulation;
        loop.ResetCheckpoint();
    }

    internal void Ready() {
        if(phase==Phase.Preparing) phase=Phase.Suspended;
    }

    internal bool TryResume(bool active,bool menuOpen,bool busy,out bool firstStart) {
        firstStart=false;
        if(phase!=Phase.Suspended || !active || menuOpen || busy) return false;
        phase=Phase.Driving;
        Clock.Running=true;
        firstStart=!started;
        started=true;
        return true;
    }

    internal bool Pause() {
        if(Paused) return false;
        Clock.Running=false;
        phase=Phase.Suspended;
        return true;
    }

    internal bool BeginClose() {
        if(Closing) return false;
        Pause();
        beforeClose=phase;
        phase=Phase.Closing;
        return true;
    }

    internal void CancelClose() {
        if(phase==Phase.Closing) phase=beforeClose;
    }

    internal void End() {
        Clock.Running=false;
        phase=Phase.Closed;
    }

    internal TimeSpan Advance(double realSeconds) =>
        Paused ? TimeSpan.Zero : loop.Advance(Clock,realSeconds);
}
