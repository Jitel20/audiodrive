using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace AudioDrive {
    enum RadioBand { Oirt, Japan, Vhf, Fm }
    sealed class RadioStation {
        internal readonly string Name,City,Url;
        internal readonly double Frequency,Latitude,Longitude;
        internal readonly RadioBand Band;
        internal RadioStation(string[] row) {
            City=row[0]; Frequency=double.Parse(row[1],CultureInfo.InvariantCulture); Name=row[2];
            Latitude=double.Parse(row[3],CultureInfo.InvariantCulture); Longitude=double.Parse(row[4],CultureInfo.InvariantCulture); Url=row[5].Trim();
            Band=Frequency<74.1 ? RadioBand.Oirt : Frequency<87.5 ? RadioBand.Japan : RadioBand.Fm;
            RadioBand explicitBand;
            if(row.Length>6 && Enum.TryParse(row[6],true,out explicitBand)) Band=explicitBand;
        }
        internal double Distance(double latitude,double longitude) {
            double a=Latitude*Math.PI/180,b=latitude*Math.PI/180;
            double x=Math.Sin((b-a)/2),y=Math.Sin((longitude-Longitude)*Math.PI/360);
            return 12742*Math.Asin(Math.Sqrt(Math.Min(1,x*x+Math.Cos(a)*Math.Cos(b)*y*y)));
        }
        internal string BandName { get { return Band==RadioBand.Oirt || Band==RadioBand.Vhf ? "УКВ" : Band==RadioBand.Japan ? "FM Япония" : "FM"; } }
        internal string Description { get { return Frequency.ToString(Band==RadioBand.Oirt ? "0.00#" : "0.0##",CultureInfo.GetCultureInfo("ru-RU"))+" "+BandName+" — "+Name+", "+City; } }
        public override string ToString() { return Description+(Url=="" ? ". Поток недоступен" : ""); }
    }
    sealed class RadioReceiver : IDisposable {
        const double ClearRange=50, ScanRange=75, ReceptionRange=100;
        readonly object sync=new object();
        readonly Dictionary<int,RadioStation[]> latitudeBands;
        readonly string decoder;
        readonly Queue<short> samples=new Queue<short>();
        readonly Random random=new Random();
        readonly short[] staticSound,tuneSound;
        int staticIndex,tuneIndex;
        Process process;
        RadioStation selected;
        bool enabled, disposed, connecting, positioned, connectionFailed, failureReported, failureNotice, receptionLost;
        DateTime retryAfter, connectionDeadline;
        int generation;
        double lat,lon,distance=100,noiseRemaining,noiseInterval,left,right,bassLeft,bassRight,radioGain;
        internal volatile float Volume=.35f;
        internal volatile bool HideWeakStations;
        internal RadioReceiver(string root) {
            staticSound=AudioMix.ReadWave(Path.Combine(root,"Audio"),"radio-static");
            tuneSound=AudioMix.ReadWave(Path.Combine(root,"Audio"),"radio-tune");
            tuneIndex=tuneSound==null ? 0 : tuneSound.Length;
            decoder=Updates.DecoderPath(root);
            string file=Path.Combine(root,"RadioStations.tsv");
            latitudeBands=LoadStations(file).GroupBy(s=>(int)Math.Floor(s.Latitude)).ToDictionary(g=>g.Key,g=>g.ToArray());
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
            double x,y;
            lock(sync) { if(!positioned) return new RadioStation[0]; x=lat; y=lon; }
            double range=HideWeakStations ? ClearRange : ScanRange;
            // A 75 km circle spans less than one degree of latitude in either direction.
            int band=(int)Math.Floor(x);
            return Enumerable.Range(band-1,3).Where(latitudeBands.ContainsKey).SelectMany(i=>latitudeBands[i])
                .Select(s=>new {Station=s,Distance=s.Distance(x,y)}).Where(p=>p.Distance<=range)
                .GroupBy(p=>Tuple.Create(p.Station.Band,p.Station.Frequency)).Select(g=>g.OrderBy(p=>p.Distance).First().Station)
                .OrderBy(s=>s.Frequency).ThenBy(s=>s.Band).ToArray();
        }
        internal string ListLabel(RadioStation station) {
            lock(sync) {
                double range=station.Distance(lat,lon);
                return station.ToString()+(positioned && range>ClearRange && range<=ScanRange ? ". Слабый сигнал" : "");
            }
        }
        internal void Position(double latitude,double longitude) {
            lock(sync) {
                if(double.IsNaN(latitude) || double.IsNaN(longitude) || Math.Abs(latitude)>90 || Math.Abs(longitude)>180) { ResetPosition(); return; }
                positioned=true; lat=latitude; lon=longitude;
                if(selected==null) return;
                distance=selected.Distance(lat,lon);
                if(!enabled) return;
                if(distance>=ReceptionRange) {
                    if(!receptionLost) { StopProcess(); receptionLost=true; }
                    return;
                }
                if(receptionLost) {
                    if(distance>ScanRange) return;
                    receptionLost=false; retryAfter=DateTime.MinValue;
                }
                if(process==null && !connecting && DateTime.UtcNow>=retryAfter) Start();
            }
        }
        internal void ResetPosition() { lock(sync) { positioned=false; selected=null; distance=100; Stop(); } }
        internal string Status {
            get {
                lock(sync) {
                    if(!enabled || selected==null) return "Радио выключено";
                    if(selected.Url=="") return selected.ToString();
                    return selected.Description+"; "+(receptionLost || distance>=ReceptionRange ? "сигнал потерян" : connecting ? "подключение" : connectionFailed ? "Не удалось подключиться к потоку" : distance<=ClearRange ? "уверенный сигнал" : distance<=ScanRange ? "слабый сигнал" : "неустойчивый сигнал");
                }
            }
        }
        internal string Tune(RadioStation station) {
            lock(sync) {
                if(!positioned) return "В этой точке нет известных FM-станций.";
                double candidateDistance=station.Distance(lat,lon);
                if(candidateDistance>ScanRange) return "Станция вне зоны настройки.";
                StopProcess(); tuneIndex=0; noiseInterval=0; noiseRemaining=0; left=right=0; selected=station; distance=candidateDistance; enabled=true; receptionLost=false; retryAfter=DateTime.MinValue;
                if(station.Url=="") return "Поток недоступен";
                Start();
                if(connectionFailed) { failureNotice=false; return "Не удалось подключиться к потоку"; }
                return Status;
            }
        }
        internal string Step(int direction) {
            var list=Available();
            lock(sync) {
                if(list.Length==0) return "В этой точке нет известных FM-станций.";
                if(selected==null) return Tune(direction>0 ? list[0] : list[list.Length-1]);
                var next=direction>0 ? list.FirstOrDefault(s=>CompareFrequency(s,selected)>0) : list.LastOrDefault(s=>CompareFrequency(s,selected)<0);
                return Tune(next??(direction>0 ? list[0] : list[list.Length-1]));
            }
        }
        static int CompareFrequency(RadioStation a,RadioStation b) {
            int frequency=a.Frequency.CompareTo(b.Frequency);
            return frequency!=0 ? frequency : a.Band.CompareTo(b.Band);
        }
        internal string Toggle() {
            lock(sync) {
                if(enabled) { Stop(); return Status; }
                if(selected!=null && selected.Distance(lat,lon)<=ScanRange) return Tune(selected);
            }
            return Step(1);
        }
        internal void Stop() { lock(sync) { enabled=false; StopProcess(); } }
        void StopProcess() {
            generation++; connecting=false; samples.Clear(); left=right=bassLeft=bassRight=radioGain=0;
            connectionFailed=failureReported=failureNotice=false;
            if(process!=null) { try { process.Kill(); } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {} process=null; }
        }
        void FailConnection() {
            connecting=false; connectionFailed=true; retryAfter=DateTime.UtcNow.AddSeconds(15);
            if(!failureReported) { failureReported=true; failureNotice=true; }
        }
        internal string TakeNotice() {
            lock(sync) {
                if(connecting && DateTime.UtcNow>=connectionDeadline) {
                    bool reported=failureReported;
                    StopProcess(); failureReported=reported; FailConnection();
                }
                if(!failureNotice) return null;
                failureNotice=false;
                return "Не удалось подключиться к потоку";
            }
        }
        void Start() {
            if(disposed || selected==null || selected.Url=="") return;
            if(!File.Exists(decoder)) { FailConnection(); return; }
            int id=++generation; string url=selected.Url; connecting=true; connectionDeadline=DateTime.UtcNow.AddSeconds(15);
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
                        if(samples.Count>=2) { connecting=connectionFailed=failureReported=failureNotice=false; }
                        carry=count%4;
                        if(carry>0) Buffer.BlockCopy(buffer,count-carry,buffer,0,carry);
                    }
                }
            } catch(IOException) {} catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {}
            finally {
                lock(sync) if(id==generation) { process=null; FailConnection(); }
                if(current!=null) { try { if(!current.HasExited) current.Kill(); } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {} current.Dispose(); }
            }
        }
        internal void Mix(short[] output,bool speaking,bool muted,bool paused=false) {
            lock(sync) {
                if(!enabled || disposed || receptionLost || distance>=ReceptionRange) return;
                Monitor.PulseAll(sync);
                double gain=muted ? 0 : Volume*(speaking ? .22 : .65)*(paused ? .5 : 1);
                for(int i=0;i+1<output.Length;i+=2) {
                    double l=0,r=0;
                    if(samples.Count>=2) { l=samples.Dequeue(); r=samples.Dequeue(); }
                    if(distance>ClearRange && (l!=0 || r!=0 || samples.Count>0)) {
                        if(--noiseInterval<=0) { noiseRemaining=22050*(distance<=ScanRange ? .13 : .4); noiseInterval=22050*(distance<=ScanRange ? 9+random.NextDouble()*18 : 1+random.NextDouble()*4); }
                        if(noiseRemaining-->0) {
                            double duration=22050*(distance<=ScanRange ? .13 : .4);
                            double blend=Math.Min(1,Math.Max(0,Math.Min(duration-noiseRemaining,noiseRemaining)/220));
                            double noise=staticSound!=null && staticSound.Length>0 ? staticSound[(staticIndex++ & int.MaxValue)%staticSound.Length] : (random.NextDouble()-.5)*14000;
                            l=l*(1-.65*blend)+noise*blend; r=r*(1-.65*blend)+noise*blend;
                        }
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
            if(transitPosition!=null) {sound.Radio.Position(transitPosition.Lat,transitPosition.Lon);return;}
            if(car==null || world==null || world.Location==null) { sound.Radio.ResetPosition(); return; }
            var geo=world.Location.Geographic(car.X,car.Y);
            sound.Radio.Position(geo.Item1,geo.Item2);
        }
        void RadioMenu() {
            RadioPosition();
            int selected=0;
            while(trip!=null) {
                var stations=sound.Radio.Available();
                var rows=new object[]{sound.Radio.Status,"Включить или выключить радио",sound.Radio.HideWeakStations ?
                    "Показать станции со слабым сигналом" : "Убрать станции со слабым сигналом"}.Concat(stations.Select(s=>(object)sound.Radio.ListLabel(s))).Concat(new object[]{"Назад"}).ToArray();
                int choice;
                using(var dialog=new ChoiceScreen("Радиоприёмник",rows,selected,trip,shortcut:(index,key)=>{
                    if(!administratorMode || key!=(Keys.Control|Keys.S) || index<3 || index>=stations.Length+3) return false;
                    var url=stations[index-3].Url;
                    if(url=="") SpeakStatus("Поток недоступен",SpeechGroup.Requested);
                    else try { Clipboard.SetText(url); SpeakStatus("Ссылка на поток скопирована.",SpeechGroup.Requested); }
                    catch(System.Runtime.InteropServices.ExternalException) { SpeakStatus(url,SpeechGroup.Requested); }
                    return true;
                })) choice=dialog.ShowDialog(ActiveScreen)==DialogResult.OK ? dialog.Choice : -1;
                if(choice<0 || choice==rows.Length-1) return;
                selected=choice;
                if(choice==1) Say(sound.Radio.Toggle(),true,SpeechGroup.Requested);
                else if(choice==2) {
                    sound.Radio.HideWeakStations=speechSettings.HideWeakRadioStations=!sound.Radio.HideWeakStations;
                    SaveSpeechSettings();
                }
                else if(choice>=3) Say(sound.Radio.Tune(stations[choice-3]),true,SpeechGroup.Requested);
            }
        }
    }
}
