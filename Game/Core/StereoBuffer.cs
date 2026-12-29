using System;
using System.Runtime.InteropServices;

namespace AudioDrive;

// Interleaved signed 16-bit PCM from the radio decoder. Access is serialized
// by the receiver. Only whole stereo frames are exposed to the mixer.
internal sealed class StereoBuffer {
    readonly short[] samples;
    int read;
    internal int Count {get;private set;}
    internal int Free => samples.Length-Count;

    internal StereoBuffer(int frames) {
        if(frames<=0) throw new ArgumentOutOfRangeException(nameof(frames));
        samples=new short[checked(frames*2)];
    }
    internal void Clear() => read=Count=0;
    internal void Write(ReadOnlySpan<byte> pcm) {
        if(pcm.Length%4!=0 || pcm.Length/2>Free) throw new ArgumentException("Invalid stereo block");
        var data=MemoryMarshal.Cast<byte,short>(pcm);
        int start=read+Count;
        if(start>=samples.Length) start-=samples.Length;
        int first=Math.Min(data.Length,samples.Length-start);
        data[..first].CopyTo(samples.AsSpan(start));
        data[first..].CopyTo(samples);
        Count+=data.Length;
    }
    internal bool TryRead(out short left,out short right) {
        if(Count==0) { left=right=0; return false; }
        left=samples[read++];
        right=samples[read++];
        if(read==samples.Length) read=0;
        Count-=2;
        return true;
    }
}
