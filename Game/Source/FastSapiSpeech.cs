using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;

namespace AudioDrive {
    sealed class FastSapiSpeech : IDisposable {
        sealed class Request {
            public string Text,Voice;
            public int Volume,Generation;
            public double Factor;
        }
        const int SampleRate=44100;
        [StructLayout(LayoutKind.Sequential, Pack=2)]
        struct WaveFormat {
            public ushort Format,Channels;
            public uint Rate,BytesPerSecond;
            public ushort Block,Bits,Extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct WaveHeader {
            public IntPtr Data;
            public uint Length,Recorded;
            public UIntPtr User;
            public uint Flags,Loops;
            public IntPtr Next;
            public UIntPtr Reserved;
        }
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr device,uint id,ref WaveFormat format,IntPtr callback,IntPtr instance,uint flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr device);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr device);
        readonly Queue<Request> queue=new Queue<Request>();
        readonly AutoResetEvent signal=new AutoResetEvent(false);
        readonly object sync=new object();
        readonly Thread worker;
        volatile bool disposed;
        int generation;

        internal FastSapiSpeech() {
            worker=new Thread(Run) {IsBackground=true,Name="Accelerated SAPI"};
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
        internal void Say(string text,string voice,int volume,double factor,bool interrupt) {
            lock(sync) {
                if(disposed) return;
                if(interrupt) { generation++; queue.Clear(); }
                if(queue.Count>=24) queue.Dequeue();
                queue.Enqueue(new Request {Text=text,Voice=voice,Volume=volume,Factor=factor,Generation=generation});
                signal.Set();
            }
        }
        internal void Quiet() {
            lock(sync) { generation++; queue.Clear(); }
        }
        bool Current(Request request) {
            lock(sync) return !disposed && request.Generation==generation;
        }
        void Run() {
            try { ProcessQueue(); }
            finally { lock(sync) signal.Dispose(); }
        }
        void ProcessQueue() {
            while(!disposed) {
                Request request=null;
                lock(sync) if(queue.Count>0) request=queue.Dequeue();
                if(request==null) { signal.WaitOne(); continue; }
                try { Speak(request); }
                catch(InvalidOperationException) {}
                catch(ArgumentException) {}
                catch(IOException) {}
                catch(System.Runtime.InteropServices.COMException) {}
            }
        }
        void Speak(Request request) {
            short[] input;
            int sampleRate=SampleRate;
            using(var synth=new SpeechSynthesizer())
            using(var pcm=new MemoryStream())
            using(var done=new ManualResetEvent(false)) {
                if(!string.IsNullOrEmpty(request.Voice)) synth.SelectVoice(request.Voice);
                synth.Rate=10; synth.Volume=request.Volume;
                var native=synth.Voice.SupportedAudioFormats.Where(f=>f.EncodingFormat==EncodingFormat.Pcm &&
                    f.BitsPerSample==16 && f.ChannelCount==1).OrderByDescending(f=>f.SamplesPerSecond).FirstOrDefault();
                if(native!=null) sampleRate=native.SamplesPerSecond;
                synth.SetOutputToAudioStream(pcm,new SpeechAudioFormatInfo(sampleRate,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
                synth.SpeakCompleted+=(s,e)=>{ try { done.Set(); } catch(ObjectDisposedException) {} };
                synth.SpeakAsync(request.Text);
                while(!done.WaitOne(20)) {
                    if(Current(request)) continue;
                    synth.SpeakAsyncCancelAll();
                    done.WaitOne(1000);
                    return;
                }
                synth.SetOutputToNull();
                if(!Current(request)) return;
                input=GC.AllocateUninitializedArray<short>(checked((int)pcm.Length/2));
                Buffer.BlockCopy(pcm.GetBuffer(),0,input,0,input.Length*2);
            }
            var samples=Compress(input,request.Factor,sampleRate);
            if(samples.Length==0 || !Current(request)) return;
            Play(samples,sampleRate,request);
        }
        void Play(short[] samples,int sampleRate,Request request) {
            using(var done=new AutoResetEvent(false)) {
                var format=new WaveFormat {Format=1,Channels=1,Rate=(uint)sampleRate,BytesPerSecond=(uint)sampleRate*2,Block=2,Bits=16};
                IntPtr device;
                if(waveOutOpen(out device,uint.MaxValue,ref format,done.SafeWaitHandle.DangerousGetHandle(),IntPtr.Zero,0x50000)!=0) return;
                int size=Marshal.SizeOf(typeof(WaveHeader));
                int flagsOffset=(int)Marshal.OffsetOf(typeof(WaveHeader),"Flags");
                var pinned=GCHandle.Alloc(samples,GCHandleType.Pinned);
                IntPtr header=Marshal.AllocHGlobal(size);
                bool prepared=false;
                try {
                    Marshal.StructureToPtr(new WaveHeader {Data=pinned.AddrOfPinnedObject(),Length=(uint)(samples.Length*2)},header,false);
                    if(waveOutPrepareHeader(device,header,size)!=0) return;
                    prepared=true;
                    if(!Current(request) || waveOutWrite(device,header,size)!=0) return;
                    while(Current(request) && (Marshal.ReadInt32(header,flagsOffset)&1)==0) done.WaitOne(20);
                } finally {
                    waveOutReset(device);
                    if(prepared) waveOutUnprepareHeader(device,header,size);
                    waveOutClose(device);
                    Marshal.FreeHGlobal(header);
                    pinned.Free();
                }
            }
        }

        // Overlap-add with short waveform correlation keeps the voice pitch while
        // reducing the time between phonemes beyond the native SAPI rate.
        internal static short[] Compress(short[] input,double factor,int rate=22050) {
            if(factor<=1.001 || input.Length<rate/25) return input;
            int hop=rate/100,overlap=hop,frame=hop+overlap,search=rate/100;
            int length=Math.Max(frame,(int)Math.Round(input.Length/factor));
            var output=new short[length];
            Array.Copy(input,output,Math.Min(frame,length));
            int last=length-frame;
            int offset=hop;
            while(offset<length) {
                // Place the final complete window at the end of the source and output.
                bool final=offset>=last;
                if(final) offset=Math.Max(0,last);
                int expected=final ? input.Length-frame : Math.Min(input.Length-frame,(int)Math.Round(offset*(double)(input.Length-frame)/Math.Max(1,last)));
                int start=Math.Max(0,expected-search),end=Math.Min(input.Length-frame,expected+search);
                int best=expected;
                double bestScore=double.NegativeInfinity;
                int count=Math.Min(overlap,length-offset);
                if(!final) for(int candidate=start;candidate<=end;candidate+=3) {
                    double dot=0,energy=1;
                    for(int j=0;j<count;j+=4) { double sample=input[candidate+j]; dot+=sample*output[offset+j]; energy+=sample*sample; }
                    double score=dot/Math.Sqrt(energy);
                    if(score>bestScore) { bestScore=score; best=candidate; }
                }
                for(int j=0;j<Math.Min(frame,length-offset);j++) {
                    if(j<overlap) {
                        double mix=j/(double)overlap;
                        output[offset+j]=(short)(output[offset+j]*(1-mix)+input[best+j]*mix);
                    } else output[offset+j]=input[best+j];
                }
                if(final) break;
                offset+=hop;
            }
            return output;
        }
        public void Dispose() {
            lock(sync) {
                if(disposed) return;
                disposed=true;
                generation++;
                queue.Clear();
                signal.Set();
            }
            worker.Join(500);
        }
    }
}
