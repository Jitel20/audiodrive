using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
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
        const int SampleRate=22050;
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
                if(interrupt) { generation++; queue.Clear(); }
                if(queue.Count<24) queue.Enqueue(new Request {Text=text,Voice=voice,Volume=volume,Factor=factor,Generation=generation});
            }
            signal.Set();
        }
        internal void Quiet() {
            lock(sync) { generation++; queue.Clear(); }
            signal.Set();
        }
        bool Current(Request request) {
            lock(sync) return !disposed && request.Generation==generation;
        }
        void Run() {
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
            byte[] raw;
            using(var synth=new SpeechSynthesizer())
            using(var pcm=new MemoryStream())
            using(var done=new ManualResetEvent(false)) {
                if(!string.IsNullOrEmpty(request.Voice)) synth.SelectVoice(request.Voice);
                synth.Rate=10; synth.Volume=request.Volume;
                synth.SetOutputToAudioStream(pcm,new SpeechAudioFormatInfo(SampleRate,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
                synth.SpeakCompleted+=(s,e)=>done.Set();
                synth.SpeakAsync(request.Text);
                while(!done.WaitOne(20)) {
                    if(Current(request)) continue;
                    synth.SpeakAsyncCancelAll();
                    done.WaitOne();
                    return;
                }
                synth.SetOutputToNull();
                if(!Current(request)) return;
                raw=pcm.ToArray();
            }
            var input=new short[raw.Length/2];
            Buffer.BlockCopy(raw,0,input,0,input.Length*2);
            var samples=Compress(input,request.Factor);
            if(samples.Length==0 || !Current(request)) return;
            using(var wave=Wave(samples))
            using(var player=new SoundPlayer(wave)) {
                player.Load();
                if(!Current(request)) return;
                player.Play();
                var finish=DateTime.UtcNow.AddSeconds(samples.Length/(double)SampleRate);
                while(Current(request) && DateTime.UtcNow<finish) signal.WaitOne(20);
                player.Stop();
            }
        }

        // Overlap-add with short waveform correlation keeps the voice pitch while
        // reducing the time between phonemes beyond the native SAPI rate.
        internal static short[] Compress(short[] input,double factor) {
            if(factor<=1.001 || input.Length<882) return input;
            const int hop=220,overlap=220,frame=hop+overlap,search=110;
            int length=Math.Max(frame,(int)Math.Round(input.Length/factor));
            var output=new short[length];
            Array.Copy(input,output,Math.Min(frame,length));
            for(int offset=hop;offset<length;offset+=hop) {
                int expected=Math.Min(input.Length-frame,(int)Math.Round(offset*factor));
                int start=Math.Max(0,expected-search),end=Math.Min(input.Length-frame,expected+search);
                int best=expected;
                double bestScore=double.NegativeInfinity;
                int count=Math.Min(overlap,length-offset);
                for(int candidate=start;candidate<=end;candidate+=3) {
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
            }
            return output;
        }
        static MemoryStream Wave(short[] samples) {
            var stream=new MemoryStream();
            var writer=new BinaryWriter(stream);
            writer.Write(0x46464952); writer.Write(36+samples.Length*2); writer.Write(0x45564157);
            writer.Write(0x20746d66); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(SampleRate); writer.Write(SampleRate*2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(0x61746164); writer.Write(samples.Length*2);
            foreach(short sample in samples) writer.Write(sample);
            writer.Flush(); stream.Position=0; return stream;
        }
        public void Dispose() {
            disposed=true; Quiet(); if(worker.Join(500)) signal.Dispose();
        }
    }
}
