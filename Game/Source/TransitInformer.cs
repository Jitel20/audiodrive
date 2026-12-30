using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed class TransitInformer : IDisposable {
        internal static readonly string[] Languages={"ru","en","be","uk","pl","de","fr","es","it","pt","tr","zh","ja","ko","ar","hi","fi","lv","lt","et"};
        internal static string[] LanguageLabels() => new[]{GameLanguage.Text("Русский","Russian"),GameLanguage.Text("Английский","English"),GameLanguage.Text("Белорусский","Belarusian"),GameLanguage.Text("Украинский","Ukrainian"),GameLanguage.Text("Польский","Polish"),GameLanguage.Text("Немецкий","German"),GameLanguage.Text("Французский","French"),GameLanguage.Text("Испанский","Spanish"),GameLanguage.Text("Итальянский","Italian"),GameLanguage.Text("Португальский","Portuguese"),GameLanguage.Text("Турецкий","Turkish"),GameLanguage.Text("Китайский","Chinese"),GameLanguage.Text("Японский","Japanese"),GameLanguage.Text("Корейский","Korean"),GameLanguage.Text("Арабский","Arabic"),GameLanguage.Text("Хинди","Hindi"),GameLanguage.Text("Финский","Finnish"),GameLanguage.Text("Латышский","Latvian"),GameLanguage.Text("Литовский","Lithuanian"),GameLanguage.Text("Эстонский","Estonian")};
        static readonly Lazy<string> runtime=new Lazy<string>(Extract);
        readonly DrivingSound sound;
        CancellationTokenSource active;
        internal TransitInformer(DrivingSound sound) {this.sound=sound;}
        static string Extract() {
            string path=Path.Combine(Path.GetTempPath(),"AudioDrive-eSpeak-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            try {
                using(var data=typeof(TransitInformer).Assembly.GetManifestResourceStream("Espeak.zip"))
                using(var zip=new ZipArchive(data,ZipArchiveMode.Read))zip.ExtractToDirectory(path);
                AppDomain.CurrentDomain.ProcessExit+=(sender,args)=>Cleanup(path);
                return path;
            } catch {Cleanup(path);throw;}
        }
        static void Cleanup(string path) {
            try {Directory.Delete(path,true);}
            catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        internal static string Language(string text,string hint,string fallback) {
            if(!string.IsNullOrEmpty(hint)) {
                string code=hint.Split('-')[0].ToLowerInvariant();
                if(code=="cmn")return "zh";
                if(Languages.Contains(code))return code;
            }
            if(text.Any(c=>c>=0x3040&&c<=0x30ff))return "ja";
            if(text.Any(c=>c>=0xac00&&c<=0xd7af))return "ko";
            if(text.Any(c=>c>=0x3400&&c<=0x9fff))return fallback=="ja"?"ja":"zh";
            if(text.Any(c=>c>=0x0600&&c<=0x06ff))return "ar";
            if(text.Any(c=>c>=0x0400&&c<=0x052f))return fallback=="be"||fallback=="uk"?fallback:"ru";
            return fallback;
        }
        static readonly Lazy<short[]> arrivalSignal=new Lazy<short[]>(()=>AudioMix.ReadWave(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Audio"),"transit-arrival"));
        internal static short[] ArrivalSignal(int volume) => arrivalSignal.Value.Select(sample=>(short)(sample*volume/125)).ToArray();
        internal static short[] Render(IEnumerable<Tuple<string,string>> parts,int rate,int volume,CancellationToken cancel,bool arrival=false) {
            string dir=runtime.Value, job=Path.Combine(dir,Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(job);
            var pcm=new List<short>();
            double low=0,dc=0;
            try {
                if(arrival) {
                    foreach(short sample in arrivalSignal.Value)pcm.Add((short)(sample*volume/125));
                }
                foreach(var part in parts.Where(p=>!string.IsNullOrWhiteSpace(p.Item1))) {
                    cancel.ThrowIfCancellationRequested();
                    string source=Path.Combine(job,"speech.txt"), output=Path.Combine(job,"speech.wav");
                    File.WriteAllText(source,part.Item1,new UTF8Encoding(false));
                    File.Delete(output);
                    string voice=part.Item2=="zh"?"cmn":Languages.Contains(part.Item2)?part.Item2:"ru";
                    // The Windows CLI cannot reliably decode Unicode paths in its arguments.
                    // .NET supplies the executable and working directory through Unicode APIs.
                    string args="--path=.. -v "+voice+" -b 1 -s "+Math.Max(80,Math.Min(450,175*rate/100))+
                        " -w speech.wav -f speech.txt";
                    using(var process=Process.Start(new ProcessStartInfo(Path.Combine(dir,"espeak-ng.exe"),args) {
                        UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=job
                    })) {
                        if(process==null)throw new IOException();
                        int elapsed=0;
                        while(!process.WaitForExit(50)) {
                            if(cancel.IsCancellationRequested||(elapsed+=50)>15000) {
                                try {process.Kill();process.WaitForExit();} catch(InvalidOperationException) {}
                                cancel.ThrowIfCancellationRequested();
                                throw new IOException();
                            }
                        }
                        if(process.ExitCode!=0)throw new IOException("eSpeak NG exited with an error.",process.ExitCode);
                    }
                    using(var wave=new BinaryReader(File.OpenRead(output))) {
                        wave.BaseStream.Position=12;
                        int hz=0;
                        while(wave.BaseStream.Position+8<=wave.BaseStream.Length) {
                            int type=wave.ReadInt32(),size=wave.ReadInt32();
                            long end=wave.BaseStream.Position+(long)size+(size&1);
                            if(size<0||end>wave.BaseStream.Length)throw new InvalidDataException();
                            if(type==0x20746d66) {
                                if(size<16||wave.ReadInt16()!=1||wave.ReadInt16()!=1)throw new InvalidDataException();
                                hz=wave.ReadInt32();
                            }
                            if(type==0x61746164) {
                                if(hz<=0||size>hz*120L)throw new InvalidDataException();
                                int start=pcm.Count;
                                int count=size/2;
                                var samples=new short[count];
                                for(int i=0;i<count;i++)samples[i]=wave.ReadInt16();
                                for(double at=0;at<count;at+=hz/(double)AudioMix.Rate) {
                                    double sample=samples[(int)at];
                                    dc+=(sample-dc)*.065;
                                    low+=(sample-dc-low)*.64;
                                    pcm.Add((short)Math.Max(-32768,Math.Min(32767,low*volume/125)));
                                }
                                // Remove the pause that the synthesizer adds at the end of each fragment.
                                while(pcm.Count>start&&Math.Abs((int)pcm[pcm.Count-1])<80)pcm.RemoveAt(pcm.Count-1);
                                pcm.AddRange(new short[AudioMix.Rate/35]);
                                break;
                            }
                            wave.BaseStream.Position=end;
                        }
                    }
                }
                return pcm.ToArray();
            } finally {Cleanup(job);}
        }
        internal async void Speak(Tuple<string,string>[] parts,int rate,int volume,bool arrival,Action failed) {
            Quiet();
            if(volume==0)return;
            var request=new CancellationTokenSource();
            active=request;
            try {
                var audio=await Task.Run(()=>Render(parts,rate,volume,request.Token,arrival));
                if(active==request) sound.PassengerAnnouncement=audio;
            } catch(OperationCanceledException) {}
              catch(Exception error) {
                  Diagnostics.Record(AppContext.BaseDirectory,"transit.announcement",error);
                  if(active==request)failed();
              }
            finally {
                if(active==request)active=null;
                request.Dispose();
            }
        }
        internal void Quiet() {
            if(active!=null)active.Cancel();
            active=null;
            sound.PassengerAnnouncement=null;
        }
        public void Dispose() {Quiet();}
    }
}
