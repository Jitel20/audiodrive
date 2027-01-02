using System;
using System.Collections.Generic;
using System.Threading;

namespace AudioDrive;

// SAPI can be interrupted independently of the screen reader.
internal sealed class SpeechDucking {
    long sapiUntil,readerUntil;
    internal void Begin(int milliseconds,bool sapi=false) {
        long until=Environment.TickCount64+milliseconds;
        if(sapi) Interlocked.Exchange(ref sapiUntil,until);
        else Interlocked.Exchange(ref readerUntil,until);
    }
    internal bool Active {
        get {
            long now=Environment.TickCount64;
            return now<Interlocked.Read(ref sapiUntil) || now<Interlocked.Read(ref readerUntil);
        }
    }
    internal void StopSapi() => Interlocked.Exchange(ref sapiUntil,0);
    internal void Clear() {
        StopSapi();
        Interlocked.Exchange(ref readerUntil,0);
    }
}

// Swap all pending work at the trip boundary. New menu events must be
// applied after releasing old effects, even if both happen in one buffer.
internal sealed class AudioRequests {
    readonly object sync=new();
    readonly Queue<(Cue Cue,float Pan,bool Preview,int Delay)> cues=new(16);
    readonly Queue<(RoadContact Contact,bool Preview)> contacts=new(20);
    bool reset;
    internal void Post(Cue cue,float pan,bool preview,int delay) {
        lock(sync) if(cues.Count<16) cues.Enqueue((cue,pan,preview,delay));
    }
    internal void Post(RoadContact contact,bool preview) {
        lock(sync) if(contacts.Count<20) contacts.Enqueue((contact,preview));
    }
    internal void EndTrip() {
        lock(sync) {
            cues.Clear();
            contacts.Clear();
            reset=true;
        }
    }
    internal void Drain(AudioMix mix,bool driving,bool muted) {
        lock(sync) {
            if(reset) { mix.EndTrip(); reset=false; }
            while(cues.TryDequeue(out var cue))
                if(!muted) mix.Play(cue.Cue,cue.Pan,cue.Preview,cue.Delay);
            while(contacts.TryDequeue(out var contact))
                if(!muted && (driving || mix.RoadService || contact.Preview)) mix.Play(contact.Contact,contact.Preview);
        }
    }
}
