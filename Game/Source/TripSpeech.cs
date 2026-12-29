using System;

namespace AudioDrive;

// One short-lived pending message per automatic category. Only the UI thread
// accesses the queues. A user command never has to wait for an ambient hint.
internal sealed class TripSpeech {
    internal readonly record struct Hint(SpeechGroup Group,string Text,long Until);
    readonly Hint[] pending=new Hint[3];
    long busyUntil;
    int playing=-1;

    internal void Clear() {
        Array.Clear(pending);
        playing=-1;
        busyUntil=0;
    }

    internal void Enqueue(SpeechGroup group,string text,long now,int rate) {
        int priority=group switch {
            SpeechGroup.Navigation=>2,
            SpeechGroup.Road=>1,
            SpeechGroup.Surroundings=>0,
            _=>throw new ArgumentOutOfRangeException(nameof(group))
        };
        int lifetime=priority switch { 2=>4200, 1=>3000, _=>1500 };
        pending[priority]=new Hint(group,text,now+Math.Max(250,lifetime/Math.Max(1,rate)));
    }

    internal void Reserve(long now,int milliseconds,bool critical) {
        if(critical) Array.Clear(pending);
        playing=3;
        busyUntil=now+milliseconds;
    }

    internal bool Take(long now,out Hint hint,out bool interrupt) {
        hint=default;
        interrupt=false;
        for(int i=pending.Length-1;i>=0;i--) {
            if(pending[i].Text==null) continue;
            if(now>=pending[i].Until) { pending[i]=default; continue; }
            if(now<busyUntil) {
                if(i!=2 || playing>=i) return false;
                interrupt=true;
            }
            playing=i;
            hint=pending[i];
            pending[i]=default;
            return true;
        }
        return false;
    }

    internal void Started(long now,int milliseconds) => busyUntil=now+milliseconds;
}
