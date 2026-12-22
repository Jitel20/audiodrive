using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace AudioDrive {
    sealed class RadioStation {
        internal readonly string Name,City,Url;
        internal readonly double Frequency,Latitude,Longitude;
        internal RadioStation(string[] row) {
            City=row[0]; Frequency=double.Parse(row[1],CultureInfo.InvariantCulture); Name=row[2];
            Latitude=double.Parse(row[3],CultureInfo.InvariantCulture); Longitude=double.Parse(row[4],CultureInfo.InvariantCulture); Url=row[5];
        }
        internal double Distance(double latitude,double longitude) {
            double a=Latitude*Math.PI/180,b=latitude*Math.PI/180;
            double x=Math.Sin((b-a)/2),y=Math.Sin((longitude-Longitude)*Math.PI/360);
            return 12742*Math.Asin(Math.Sqrt(Math.Min(1,x*x+Math.Cos(a)*Math.Cos(b)*y*y)));
        }
        public override string ToString() { return Frequency.ToString("0.0",CultureInfo.GetCultureInfo("ru-RU"))+" FM — "+Name+", "+City+(Url=="" ? ". Поток отсутствует" : ""); }
    }
    sealed class RadioReceiver : IDisposable {
        readonly object sync=new object();
        readonly RadioStation[] stations;
        readonly string decoder;
        readonly Queue<short> samples=new Queue<short>();
        readonly Random random=new Random();
        readonly short[] staticSound,tuneSound;
        int staticIndex,tuneIndex;
        Process process;
        RadioStation selected;
        bool enabled, disposed, connecting, positioned;
        DateTime retryAfter;
        int generation;
        double lat,lon,distance=100,noiseRemaining,noiseInterval,left,right,bassLeft,bassRight,radioGain;
        internal volatile float Volume=.35f;
        internal RadioReceiver(string root) {
            staticSound=AudioMix.ReadWave(Path.Combine(root,"Audio"),"radio-static");
            tuneSound=AudioMix.ReadWave(Path.Combine(root,"Audio"),"radio-tune");
            tuneIndex=tuneSound==null ? 0 : tuneSound.Length;
            decoder=Path.Combine(root,"RadioDecoder","ffmpeg.exe");
            string file=Path.Combine(root,"RadioStations.tsv");
            stations=LoadStations(file);
        }
        static RadioStation[] LoadStations(string file) {
            // The updater of older releases omitted new top-level files.
            using(var embedded=typeof(RadioReceiver).Assembly.GetManifestResourceStream("RadioStations.tsv")) {
                if(embedded!=null) {
                    using(var reader=new StreamReader(embedded)) return ParseStations(reader.ReadToEnd());
                }
            }
            return File.Exists(file) ? ParseStations(File.ReadAllText(file)) : new RadioStation[0];
        }
        static RadioStation[] ParseStations(string text) {
            return text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
                .Where(line=>line[0]!='#').Select(line=>new RadioStation(line.Split('\t'))).ToArray();
        }
        internal RadioStation[] Available() {
            lock(sync) return stations.Where(s=>positioned && s.Distance(lat,lon)<100)
                .GroupBy(s=>s.Frequency).Select(g=>g.OrderBy(s=>s.Distance(lat,lon)).First()).OrderBy(s=>s.Frequency).ToArray();
        }
        internal void Position(double latitude,double longitude) {
            lock(sync) {
                if(double.IsNaN(latitude) || double.IsNaN(longitude) || Math.Abs(latitude)>90 || Math.Abs(longitude)>180) { ResetPosition(); return; }
                positioned=true; lat=latitude; lon=longitude;
                if(selected==null) return;
                double before=distance; distance=selected.Distance(lat,lon);
                if(enabled && before<100 && distance>=100) StopProcess();
                else if(enabled && distance<100 && (before>=100 || process==null && !connecting && DateTime.UtcNow>=retryAfter)) Start();
            }
        }
        internal void ResetPosition() { lock(sync) { positioned=false; selected=null; distance=100; Stop(); } }
        internal string Status {
            get {
                lock(sync) {
                    if(!enabled || selected==null) return "Радио выключено";
                    return selected+"; "+(distance>=100 ? "сигнал потерян" : samples.Count>0 ? (distance<=50 ? "уверенный сигнал" : distance<=75 ? "слабый сигнал" : "неустойчивый сигнал") : connecting ? "подключение" : "поток недоступен");
                }
            }
        }
        internal string Tune(RadioStation station) {
            lock(sync) {
                if(!positioned) return "В этой точке нет известных FM-станций.";
                StopProcess(); tuneIndex=0; noiseInterval=0; noiseRemaining=0; left=right=0; selected=station; distance=station.Distance(lat,lon); enabled=true; retryAfter=DateTime.MinValue;
                if(distance<100) Start();
                return Status;
            }
        }
        internal string Step(int direction) {
            lock(sync) {
                var list=Available();
                if(list.Length==0) return "В этой точке нет известных FM-станций.";
                int index=Array.IndexOf(list,selected);
                if(index<0) index=direction>0 ? -1 : 0;
                return Tune(list[(index+direction+list.Length)%list.Length]);
            }
        }
        internal string Toggle() {
            lock(sync) {
                if(enabled) { Stop(); return Status; }
                if(selected!=null && selected.Distance(lat,lon)<100) return Tune(selected);
                return Step(1);
            }
        }
        internal void Stop() { lock(sync) { enabled=false; StopProcess(); } }
        void StopProcess() {
            generation++; connecting=false; samples.Clear(); left=right=bassLeft=bassRight=radioGain=0;
            if(process!=null) { try { process.Kill(); } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {} process=null; }
        }
        void Start() {
            if(disposed || selected==null || selected.Url=="" || !File.Exists(decoder)) return;
            int id=++generation; string url=selected.Url; connecting=true;
            new Thread(()=>Decode(id,url)) { IsBackground=true }.Start();
        }
        void Decode(int id,string url) {
            Process current=null;
            try {
                lock(sync) {
                    if(id!=generation || disposed) return;
                    current=new Process { StartInfo=new ProcessStartInfo(decoder,"-nostdin -loglevel error -rw_timeout 8000000 -reconnect 1 -reconnect_streamed 1 -reconnect_delay_max 5 -i \""+url.Replace("\"","")+"\" -vn -ac 2 -ar 22050 -f s16le pipe:1") {
                        CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true }};
                    current.ErrorDataReceived+=(s,e)=>{};
                    current.Start(); current.BeginErrorReadLine(); process=current;
                }
                var buffer=new byte[4096]; int carry=0;
                var stream=current.StandardOutput.BaseStream;
                while(true) {
                    int count=stream.Read(buffer,carry,buffer.Length-carry)+carry;
                    if(count==carry) break;
                    lock(sync) {
                        if(id!=generation) return;
                        // Keep network bursts buffered without cutting the audio stream.
                        while(samples.Count>=85000 && id==generation) Monitor.Wait(sync,100);
                        if(id!=generation) return;
                        for(int i=0;i+3<count;i+=4) {
                            if(samples.Count>=88200) { samples.Dequeue(); samples.Dequeue(); }
                            samples.Enqueue((short)(buffer[i]|buffer[i+1]<<8)); samples.Enqueue((short)(buffer[i+2]|buffer[i+3]<<8));
                        }
                        carry=count%4;
                        if(carry>0) Buffer.BlockCopy(buffer,count-carry,buffer,0,carry);
                    }
                }
            } catch(IOException) {} catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {}
            finally {
                lock(sync) if(id==generation) { process=null; connecting=false; retryAfter=DateTime.UtcNow.AddSeconds(15); }
                if(current!=null) { try { if(!current.HasExited) current.Kill(); } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {} current.Dispose(); }
            }
        }
        internal void Mix(short[] output,bool speaking,bool muted,bool paused=false) {
            lock(sync) {
                if(!enabled || disposed || distance>=100) return;
                Monitor.PulseAll(sync);
                double gain=muted ? 0 : Volume*(speaking ? .22 : .65)*(paused ? .5 : 1);
                for(int i=0;i+1<output.Length;i+=2) {
                    double l=0,r=0;
                    if(samples.Count>=2) { l=samples.Dequeue(); r=samples.Dequeue(); }
                    if(distance>50 && (l!=0 || r!=0 || samples.Count>0)) {
                        if(--noiseInterval<=0) { noiseRemaining=22050*(distance<=75 ? .13 : .4); noiseInterval=22050*(distance<=75 ? 9+random.NextDouble()*18 : 1+random.NextDouble()*4); }
                        if(noiseRemaining-->0) { double noise=staticSound!=null && staticSound.Length>0 ? staticSound[(staticIndex++ & int.MaxValue)%staticSound.Length] : (random.NextDouble()-.5)*14000; l=l*.4+noise; r=r*.4+noise; }
                    }
                    if(tuneSound!=null && tuneIndex<tuneSound.Length) { double tune=tuneSound[tuneIndex++]; l=l*.4+tune; r=r*.4+tune; }
                    left+=(l*.88+r*.12-left)*.68; right+=(r*.88+l*.12-right)*.68;
                    bassLeft+=(left-bassLeft)*.035; bassRight+=(right-bassRight)*.035;
                    radioGain+=(gain-radioGain)*.002;
                    output[i]=(short)Math.Max(short.MinValue,Math.Min(short.MaxValue,output[i]+(left+bassLeft*.18)*radioGain));
                    output[i+1]=(short)Math.Max(short.MinValue,Math.Min(short.MaxValue,output[i+1]+(right+bassRight*.18)*radioGain));
                }
            }
        }
        public void Dispose() { lock(sync) { disposed=true; Stop(); } }
    }
    sealed partial class GameWindow {
        void RadioPosition() {
            if(car==null || world==null || world.Location==null) { sound.Radio.ResetPosition(); return; }
            var geo=world.Location.Geographic(car.X,car.Y);
            sound.Radio.Position(geo.Item1,geo.Item2);
        }
        void RadioMenu() {
            RadioPosition();
            while(trip!=null) {
                var stations=sound.Radio.Available();
                var rows=new object[]{sound.Radio.Status,"Включить или выключить радио"}.Concat(stations.Cast<object>()).Concat(new object[]{"Назад"}).ToArray();
                int choice=ChoiceScreen.Choose(trip,"Радиоприёмник",rows);
                if(choice<0 || choice==rows.Length-1) return;
                if(choice==1) Say(sound.Radio.Toggle(),true,SpeechGroup.Requested);
                else if(choice>=2) Say(sound.Radio.Tune(stations[choice-2]),true,SpeechGroup.Requested);
            }
        }
    }
}
