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
            public string Text,Voice,Language;
            public Action Failed;
            public SynchronizationContext Context;
            public int Volume,Generation,Rate;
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
            worker=new Thread(Run) {IsBackground=true,Name="AudioDrive SAPI"};
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
        internal void Say(string text,SpeechSettings settings,bool interrupt,Action failed) {
            lock(sync) {
                if(disposed) return;
                if(interrupt) { generation++; queue.Clear(); }
                if(queue.Count>=24) queue.Dequeue();
                queue.Enqueue(new Request {
                    Text=text, Voice=settings.VoiceName, Language=GameLanguage.Code, Volume=settings.Volume,
                    Rate=settings.NativeRate, Factor=settings.ExtraRate, Generation=generation,
                    Failed=failed, Context=SynchronizationContext.Current
                });
                signal.Set();
            }
        }
        internal void Quiet() {
            lock(sync) { generation++; queue.Clear(); }
        }
        bool Current(Request request) {
            lock(sync) return !disposed && request.Generation==generation;
        }
        SpeechSynthesizer native;
        string preference;
        void ResetNative() {
            var old=native;
            native=null;
            try { old?.Dispose(); }
            catch(Exception error) { Diagnostics.Record(AppContext.BaseDirectory,"speech.dispose",error); }
        }
        void Run() {
            try { ProcessQueue(); }
            finally {
                ResetNative();
                lock(sync) signal.Dispose();
            }
        }
        void ProcessQueue() {
            while(!disposed) {
                Request request=null;
                lock(sync) if(queue.Count>0) request=queue.Dequeue();
                if(request==null) { signal.WaitOne(); continue; }
                try {
                    if(!Current(request)) continue;
                    if(request.Factor>1.001) Accelerated(request);
                    else Native(request);
                } catch(Exception error) {
                    ResetNative();
                    if(!Current(request)) continue;
                    Diagnostics.Record(AppContext.BaseDirectory,"speech.play",error);
                    // The NVDA controller and controls belong to the UI thread.
                    // Ctrl or a newer warning may have superseded the failed request.
                    try {
                        request.Context?.Post(_=>{
                            if(Current(request)) request.Failed?.Invoke();
                        },null);
                    } catch(InvalidOperationException) {} // Window already closed.
                }
            }
        }
        static void Select(SpeechSynthesizer synth,Request request) {
            var voices=Speech.UsableVoices(synth);
            var chosen=voices.FirstOrDefault(v=>v.Name==request.Voice)
                ?? voices.FirstOrDefault(v=>v.Culture.TwoLetterISOLanguageName==request.Language)
                ?? voices.FirstOrDefault();
            if(chosen==null) throw new InvalidOperationException("No usable SAPI voice.");
            synth.SelectVoice(chosen.Name);
        }
        // Both normal and accelerated speech stay off the UI thread. Cancelling
        // a native prompt can block until the audio driver releases its buffers.
        void Native(Request request) {
            var key=request.Language+"|"+request.Voice;
            if(native==null || key!=preference) {
                ResetNative();
                native=new SpeechSynthesizer();
                Select(native,request);
                preference=key;
            }
            native.Rate=request.Rate;
            native.Volume=request.Volume;
            Synthesize(native,request);
        }
        bool Synthesize(SpeechSynthesizer synth,Request request) {
            if(!Current(request)) return false;
            var completed=new System.Threading.Tasks.TaskCompletionSource<SpeakCompletedEventArgs>();
            void Complete(object sender,SpeakCompletedEventArgs e) => completed.TrySetResult(e);
            synth.SpeakCompleted+=Complete;
            try {
                synth.SpeakAsync(request.Text);
                while(!completed.Task.Wait(20)) {
                    if(Current(request)) continue;
                    synth.SpeakAsyncCancelAll();
                    if(!completed.Task.Wait(1000)) throw new TimeoutException("SAPI cancellation");
                    return false;
                }
                if(!Current(request)) return false;
                var result=completed.Task.Result;
                if(result.Error!=null) throw result.Error;
                if(result.Cancelled) throw new IOException("SAPI stopped unexpectedly.");
                return true;
            } finally { synth.SpeakCompleted-=Complete; }
        }
        void Accelerated(Request request) {
            short[] input;
            int sampleRate=SampleRate;
            using(var synth=new SpeechSynthesizer())
            using(var pcm=new MemoryStream()) {
                Select(synth,request);
                synth.Rate=10; synth.Volume=request.Volume;
                var format=synth.Voice?.SupportedAudioFormats?.Where(f=>f!=null && f.EncodingFormat==EncodingFormat.Pcm &&
                    f.BitsPerSample==16 && f.ChannelCount==1).OrderByDescending(f=>f.SamplesPerSecond).FirstOrDefault();
                if(format!=null) sampleRate=format.SamplesPerSecond;
                synth.SetOutputToAudioStream(pcm,new SpeechAudioFormatInfo(sampleRate,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
                if(!Synthesize(synth,request)) return;
                synth.SetOutputToNull();
                if(!Current(request)) return;
                input=GC.AllocateUninitializedArray<short>(checked((int)pcm.Length/2));
                Buffer.BlockCopy(pcm.GetBuffer(),0,input,0,input.Length*2);
            }
            var samples=Compress(input,request.Factor,sampleRate);
            if(!Current(request)) return;
            if(samples.Length==0) throw new IOException("Empty SAPI output.");
            Play(samples,sampleRate,request);
        }
        void Play(short[] samples,int sampleRate,Request request) {
            using(var done=new AutoResetEvent(false)) {
                var format=new WaveFormat {Format=1,Channels=1,Rate=(uint)sampleRate,BytesPerSecond=(uint)sampleRate*2,Block=2,Bits=16};
                IntPtr device;
                if(waveOutOpen(out device,uint.MaxValue,ref format,done.SafeWaitHandle.DangerousGetHandle(),IntPtr.Zero,0x50000)!=0) throw new IOException("waveOutOpen");
                int size=Marshal.SizeOf(typeof(WaveHeader));
                int flagsOffset=(int)Marshal.OffsetOf(typeof(WaveHeader),"Flags");
                var pinned=GCHandle.Alloc(samples,GCHandleType.Pinned);
                IntPtr header=Marshal.AllocHGlobal(size);
                bool prepared=false;
                try {
                    Marshal.StructureToPtr(new WaveHeader {Data=pinned.AddrOfPinnedObject(),Length=(uint)(samples.Length*2)},header,false);
                    if(waveOutPrepareHeader(device,header,size)!=0) throw new IOException("waveOutPrepareHeader");
                    prepared=true;
                    if(!Current(request)) return;
                    if(waveOutWrite(device,header,size)!=0) throw new IOException("waveOutWrite");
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
