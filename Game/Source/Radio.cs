using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace AudioDrive {
    enum RadioMode { Fm, Am, Digital }
    enum RadioBand { Oirt, Japan, Vhf, Fm, Lw, Mw, Dab, DabPlus, Drm }

    sealed class RadioStation {
        internal readonly string Name,City,Url;
        internal readonly double Frequency,Latitude,Longitude;
        internal readonly RadioBand Band;
        readonly int startHour,endHour;
        internal bool OnAir(int hour) => startHour==endHour ||
            (startHour<endHour ? hour>=startHour && hour<endHour : hour>=startHour || hour<endHour);
        internal readonly string Block,Multiplex,Transmitter;
        internal RadioMode Mode { get { return Band==RadioBand.Lw || Band==RadioBand.Mw ? RadioMode.Am :
            Band>=RadioBand.Dab ? RadioMode.Digital : RadioMode.Fm; } }
        internal string MultiplexLabel { get { return Block+", "+Multiplex+", "+Transmitter; } }
        internal object MultiplexKey { get { return Tuple.Create(Block,Multiplex,Transmitter,Latitude,Longitude); } }

        internal RadioStation(string[] row) {
            City=row[0]; Frequency=double.Parse(row[1],CultureInfo.InvariantCulture); Name=row[2];
            Latitude=double.Parse(row[3],CultureInfo.InvariantCulture); Longitude=double.Parse(row[4],CultureInfo.InvariantCulture); Url=row[5].Trim();
            Band=Frequency<74.1 ? RadioBand.Oirt : Frequency<87.5 ? RadioBand.Japan : RadioBand.Fm;
            RadioBand explicitBand;
            if(row.Length>6 && Enum.TryParse(row[6],true,out explicitBand)) Band=explicitBand;
            // Scheduled FM rows have country, start hour (inclusive), end hour (exclusive).
            if(Band==RadioBand.Fm && row.Length==10) {
                startHour=int.Parse(row[8],CultureInfo.InvariantCulture);
                endHour=int.Parse(row[9],CultureInfo.InvariantCulture);
            }
            Block=row.Length>7?row[7]:Frequency.ToString(CultureInfo.InvariantCulture);
            Multiplex=row.Length>8?row[8]:Name;
            Transmitter=Mode==RadioMode.Digital && row.Length>9?row[9]:City;
        }
        internal double Distance(double latitude,double longitude) {
            double a=Latitude*Math.PI/180,b=latitude*Math.PI/180;
            double x=Math.Sin((b-a)/2),y=Math.Sin((longitude-Longitude)*Math.PI/360);
            return 12742*Math.Asin(Math.Sqrt(Math.Min(1,x*x+Math.Cos(a)*Math.Cos(b)*y*y)));
        }
        internal string BandName { get { return Band==RadioBand.Oirt || Band==RadioBand.Vhf ? GameLanguage.Text("УКВ","VHF") :
            Band==RadioBand.Japan ? GameLanguage.Text("FM Япония","Japan FM") : "FM"; } }
        internal string Description { get {
            if(Mode==RadioMode.Digital) return Name+", "+Band+" — "+MultiplexLabel;
            string format=Mode==RadioMode.Am ? "0.###" : Band==RadioBand.Oirt ? "0.00#" : "0.0##";
            string unit=Mode==RadioMode.Am ? GameLanguage.Text("кГц","kHz") : BandName;
            return Frequency.ToString(format,GameLanguage.Culture)+" "+unit+" — "+Name+", "+City;
        } }
        public override string ToString() { return Description+(Url=="" ? GameLanguage.Text(". Поток недоступен",". Stream unavailable") : ""); }
    }
    sealed class RadioReceiver : IDisposable {
        const double ClearRange=50, ScanRange=75, ReceptionRange=100;
        readonly object sync=new object();
        readonly Dictionary<int,RadioStation[]> latitudeBands;
        readonly string decoder;
        readonly StereoBuffer samples=new(44100);
        readonly Random random=new Random();
        readonly short[] staticSound,tuneSound;
        int staticIndex,tuneIndex;
        Process process;
        RadioStation selected;
        readonly RadioStation[] presets=new RadioStation[3];
        int hour,humFrame;
        internal RadioMode Mode { get; private set; }
        internal RadioStation Selected { get { return selected; } }
        internal static int AmRange(RadioBand band,int hour) {
            return band==RadioBand.Lw ? 800 : hour>=6 && hour<22 ? 300 : 700;
        }
        bool OutOfRange(RadioStation station,double kilometres) {
            if(station.Mode==RadioMode.Am)return kilometres>AmRange(station.Band,hour);
            return kilometres>=ReceptionRange;
        }
        internal void ChangeMode(RadioMode mode) {
            lock(sync) {
                if(disposed || mode==Mode)return;
                bool playing=enabled;
                Stop();
                Mode=mode;
                selected=presets[(int)mode]=CurrentProgram(presets[(int)mode]);
                enabled=playing;
                if(playing && positioned && selected!=null) {
                    distance=selected.Distance(lat,lon);
                    receptionLost=OutOfRange(selected,distance);
                    retryAfter=0;
                    if(!receptionLost)Start();
                }
            }
        }

        bool enabled, disposed, connecting, positioned, connectionFailed, failureReported, failureNotice, receptionLost, receptionNotice;
        long retryAfter, connectionDeadline;
        const int DecodeBytes=4096;
        int generation;
        double lat,lon,distance=100,noiseRemaining,noiseInterval,left,right,bassLeft,bassRight,radioGain;
        internal volatile float Volume=.35f;
        internal volatile bool HideWeakStations;
        internal RadioReceiver(string root,RadioStation[] catalogue=null) {
            staticSound=AudioMix.ReadWave(Path.Combine(root,"Audio"),"radio-static");
            tuneSound=AudioMix.ReadWave(Path.Combine(root,"Audio"),"radio-tune");
            tuneIndex=tuneSound==null ? 0 : tuneSound.Length;
            decoder=Updates.DecoderPath(root);
            string file=Path.Combine(root,"RadioStations.tsv");
            latitudeBands=(catalogue??LoadStations(file)).GroupBy(s=>(int)Math.Floor(s.Latitude)).ToDictionary(g=>g.Key,g=>g.ToArray());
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
        // Columns after the band are digital block, multiplex name and transmitter name.
        // Coordinates identify the physical site. AM frequencies use kHz, FM frequencies use MHz.
        static RadioStation[] ParseStations(string text) {
            return text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
                .Where(line=>line[0]!='#').Select(line=>new RadioStation(line.Split('\t'))).ToArray();
        }
        internal RadioStation[] Available() {
            double latitude,longitude;
            int localHour;
            RadioMode mode;
            bool hideWeak;
            lock(sync) {
                if(!positioned || disposed) return Array.Empty<RadioStation>();
                (latitude,longitude,localHour,mode,hideWeak)=(lat,lon,hour,Mode,HideWeakStations);
            }
            // The catalogue is immutable. Never hold up playback while scanning
            // distances, resolving co-channel FM stations or sorting results.
            int band=(int)Math.Floor(latitude);
            int span=mode==RadioMode.Am ? 8 : 1;
            var stations=new List<RadioStation>();
            var nearest=mode==RadioMode.Fm ?
                new Dictionary<(RadioBand,double),(RadioStation Station,double Distance)>() : null;
            for(int row=band-span;row<=band+span;row++) {
                if(!latitudeBands.TryGetValue(row,out var candidates)) continue;
                foreach(var station in candidates) {
                    if(station.Mode!=mode || !station.OnAir(localHour)) continue;
                    double range=mode==RadioMode.Am ? AmRange(station.Band,localHour) : hideWeak ? ClearRange : ScanRange;
                    double km=station.Distance(latitude,longitude);
                    if(!(km<=range)) continue;
                    if(nearest==null) { stations.Add(station); continue; }
                    var key=(station.Band,station.Frequency);
                    if(!nearest.TryGetValue(key,out var previous) || km<previous.Distance) nearest[key]=(station,km);
                }
            }
            if(nearest!=null) return nearest.Values.Select(pair=>pair.Station)
                .OrderBy(s=>s.Frequency).ThenBy(s=>s.Band).ToArray();
            return stations.OrderBy(s=>s.Frequency).ThenBy(s=>s.Transmitter,StringComparer.Ordinal)
                .ThenBy(s=>s.Name,StringComparer.Ordinal).ToArray();
        }
        internal string ListLabel(RadioStation station) {
            lock(sync) {
                double range=station.Distance(lat,lon);
                return station.ToString()+(positioned && station.Mode!=RadioMode.Am && range>ClearRange && range<=ScanRange ? WeakSignalSuffix : "");
            }
        }
        internal static string WeakSignalSuffix=>GameLanguage.Text(". Слабый сигнал",". Weak signal");
        RadioStation CurrentProgram(RadioStation station) {
            if(station==null || station.OnAir(hour)) return station;
            // Stay on the same transmitter even when a closer one uses the same frequency.
            if(latitudeBands.TryGetValue((int)Math.Floor(station.Latitude),out var stations))
                foreach(var candidate in stations)
                    if(candidate.Band==station.Band && candidate.Frequency==station.Frequency &&
                       candidate.Latitude==station.Latitude && candidate.Longitude==station.Longitude &&
                       candidate.City==station.City && candidate.OnAir(hour)) return candidate;
            return null;
        }
        internal void Position(double latitude,double longitude,int gameHour=12) {
            lock(sync) {
                if(double.IsNaN(latitude) || double.IsNaN(longitude) || Math.Abs(latitude)>90 || Math.Abs(longitude)>180) { ResetPosition(); return; }
                hour=gameHour; positioned=true; lat=latitude; lon=longitude;
                if(selected==null) return;
                if(!selected.OnAir(hour)) {
                    StopProcess();
                    selected=presets[(int)Mode]=CurrentProgram(selected);
                    retryAfter=0;
                    if(selected==null) { enabled=false; return; }
                }
                distance=selected.Distance(lat,lon);
                if(!enabled) return;
                if(OutOfRange(selected,distance)) {
                    if(!receptionLost) { StopProcess(); receptionLost=true; receptionNotice=Mode!=RadioMode.Fm; }
                    return;
                }
                if(receptionLost) {
                    if(selected.Mode==RadioMode.Fm && distance>ScanRange) return;
                    receptionLost=receptionNotice=false; retryAfter=0;
                }
                if(process==null && !connecting && Environment.TickCount64>=retryAfter) Start();
            }
        }
        int tripId;
        void ClearVehicle() {
            Stop();
            positioned=false;
            selected=null;
            Array.Clear(presets);
            distance=100;
            receptionLost=false;
            noiseInterval=noiseRemaining=0;
            tuneIndex=tuneSound?.Length??0;
        }
        internal void ResetPosition() {
            lock(sync) {
                tripId++;
                ClearVehicle();
            }
        }
        // A visit can contain another journey (base -> taxi -> service -> taxi).
        // Only the occupied vehicle may own a decoder. Save tuning, never audio.
        internal IDisposable LeaveVehicle() {
            lock(sync) {
                var parked=new ParkedRadio(this);
                ClearVehicle();
                Mode=RadioMode.Fm;
                return parked;
            }
        }
        sealed class ParkedRadio(RadioReceiver radio) : IDisposable {
            readonly int trip=radio.tripId;
            readonly RadioMode mode=radio.Mode;
            readonly bool playing=radio.enabled;
            readonly RadioStation[] stations=(RadioStation[])radio.presets.Clone();
            bool returned;
            public void Dispose() {
                lock(radio.sync) {
                    if(returned || radio.disposed || trip!=radio.tripId) return;
                    returned=true;
                    radio.ClearVehicle();
                    radio.Mode=mode;
                    stations.CopyTo(radio.presets,0);
                    radio.selected=stations[(int)mode];
                    radio.enabled=playing;
                    // Position() will recheck coverage and game time before reconnecting.
                    radio.retryAfter=0;
                }
            }
        }
        internal string Status {
            get {
                lock(sync) {
                    if(!enabled || selected==null) return GameLanguage.Text("Радио выключено","Radio off");
                    if(selected.Url=="") return selected.ToString();
                    return selected.Description+"; "+(receptionLost || OutOfRange(selected,distance) ? GameLanguage.Text("сигнал потерян","signal lost") :
                        connecting ? GameLanguage.Text("подключение","connecting") :
                        connectionFailed ? GameLanguage.Text("Не удалось подключиться к потоку","Could not connect to the stream") :
                        selected.Mode==RadioMode.Am || distance<=ClearRange ? GameLanguage.Text("уверенный сигнал","strong signal") :
                        distance<=ScanRange ? GameLanguage.Text("слабый сигнал","weak signal") : GameLanguage.Text("неустойчивый сигнал","unstable signal"));
                }
            }
        }
        internal string Tune(RadioStation station) {
            lock(sync) {
                if(disposed || !positioned) return "В этой точке нет известных станций в этом режиме.";
                station=CurrentProgram(station);
                if(station==null) return "Станция вне зоны настройки.";
                double candidateDistance=station.Distance(lat,lon);
                if(station.Mode!=Mode || candidateDistance>(Mode==RadioMode.Am ? AmRange(station.Band,hour) : ScanRange)) return "Станция вне зоны настройки.";
                StopProcess(); tuneIndex=0; noiseInterval=0; noiseRemaining=0; left=right=0; selected=presets[(int)Mode]=station; distance=candidateDistance; enabled=true; receptionLost=receptionNotice=false; retryAfter=0;
                if(station.Url=="") return "Поток недоступен";
                Start();
                if(connectionFailed) { failureNotice=false; return "Не удалось подключиться к потоку"; }
                return Status;
            }
        }
        internal string Step(int direction) {
            var list=Available();
            lock(sync) {
                if(list.Length==0) return "В этой точке нет известных станций в этом режиме.";
                if(Mode==RadioMode.Digital && selected!=null) {
                    list=list.Where(s=>Equals(s.MultiplexKey,selected.MultiplexKey)).ToArray();
                    if(list.Length==0)return "Мультиплекс вне зоны настройки.";
                }
                if(Mode!=RadioMode.Fm) {
                    int index=Array.IndexOf(list,selected);
                    if(index<0)return Tune(direction>0?list[0]:list[list.Length-1]);
                    return Tune(list[(index+direction+list.Length)%list.Length]);
                }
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
                if(selected!=null && selected.Distance(lat,lon)<=(Mode==RadioMode.Am ? AmRange(selected.Band,hour) : ScanRange)) return Tune(selected);
            }
            return Step(1);
        }
        internal void Stop() { lock(sync) { enabled=receptionNotice=false; StopProcess(); } }
        void StopProcess() {
            generation++;
            connecting=false;
            samples.Clear();
            Monitor.PulseAll(sync);
            left=right=bassLeft=bassRight=radioGain=0;
            connectionFailed=failureReported=failureNotice=false;
            if(process!=null) { try { process.Kill(); } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {} process=null; }
        }
        void FailConnection() {
            connecting=false; connectionFailed=true; retryAfter=Environment.TickCount64+15000;
            if(!failureReported) { failureReported=true; failureNotice=true; }
        }
        internal string TakeNotice() {
            lock(sync) {
                if((connecting || (process!=null && samples.Count==0)) && Environment.TickCount64>=connectionDeadline) {
                    bool reported=failureReported;
                    StopProcess(); failureReported=reported; FailConnection();
                }
                if(enabled && !disposed && selected!=null && !receptionLost && connectionFailed && !connecting &&
                    process==null && Environment.TickCount64>=retryAfter) Start();
                if(receptionNotice) { receptionNotice=false;return "Сигнал потерян"; }
                if(!failureNotice) return null;
                failureNotice=false;
                return "Не удалось подключиться к потоку";
            }
        }
        void Start() {
            if(disposed || selected==null || selected.Url=="") return;
            if(!File.Exists(decoder)) { FailConnection(); return; }
            int id=++generation; string url=selected.Url; connecting=true; connectionDeadline=Environment.TickCount64+15000;
            new Thread(()=>Decode(id,url)) { IsBackground=true }.Start();
        }
        void Decode(int id,string url) {
            Process current=null;
            try {
                lock(sync) {
                    if(id!=generation || disposed) return;
                }
                // Starting the decoder can block on disk or antivirus scans.
                // Publish the process only if the same station is still selected.
                current=new Process { StartInfo=new ProcessStartInfo(decoder,"-nostdin -loglevel error -rw_timeout 8000000 -reconnect 1 -reconnect_streamed 1 -reconnect_delay_max 5 -i \""+url.Replace("\"","")+"\" -vn -ac 2 -ar 22050 -f s16le pipe:1") {
                        CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true }};
                current.ErrorDataReceived+=(s,e)=>{};
                current.Start();
                current.BeginErrorReadLine();
                lock(sync) {
                    if(id!=generation || disposed) return;
                    process=current;
                }
                var buffer=new byte[DecodeBytes]; int carry=0;
                var stream=current.StandardOutput.BaseStream;
                while(true) {
                    int count=stream.Read(buffer,carry,buffer.Length-carry)+carry;
                    if(count==carry) break;
                    lock(sync) {
                        if(id!=generation) return;
                        carry=count%4;
                        int complete=count-carry;
                        while(samples.Free<complete/2 && id==generation) Monitor.Wait(sync);
                        if(id!=generation) return;
                        if(complete>0) {
                            samples.Write(buffer.AsSpan(0,complete));
                            connecting=connectionFailed=failureReported=failureNotice=false;
                            connectionDeadline=Environment.TickCount64+15000;
                        }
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
                if(!positioned || !enabled || disposed || receptionLost || selected==null || OutOfRange(selected,distance)) return;
                bool wasFull=samples.Free<DecodeBytes/2;
                if(muted) radioGain=0;
                double gain=muted ? 0 : Volume*(speaking ? .22 : .65)*(paused ? .5 : 1);
                for(int i=0;i+1<output.Length;i+=2) {
                    samples.TryRead(out var rawLeft,out var rawRight);
                    double l=rawLeft,r=rawRight;
                    if(Mode!=RadioMode.Am && distance>ClearRange && (l!=0 || r!=0 || samples.Count>0)) {
                        if(--noiseInterval<=0) { noiseRemaining=22050*(distance<=ScanRange ? .13 : .4); noiseInterval=22050*(distance<=ScanRange ? 9+random.NextDouble()*18 : 1+random.NextDouble()*4); }
                        if(noiseRemaining-->0) {
                            double duration=22050*(distance<=ScanRange ? .13 : .4);
                            double blend=Math.Min(1,Math.Max(0,Math.Min(duration-noiseRemaining,noiseRemaining)/220));
                            double noise=staticSound!=null && staticSound.Length>0 ? staticSound[(staticIndex++ & int.MaxValue)%staticSound.Length] : (random.NextDouble()-.5)*14000;
                            if(Mode==RadioMode.Digital) { l*=1-blend; r*=1-blend; }
                            else { l=l*(1-.65*blend)+noise*blend; r=r*(1-.65*blend)+noise*blend; }
                        }
                    }
                    if(Mode==RadioMode.Am && selected.Url!="" && !connecting && !connectionFailed) {
                        double hum=85*Math.Sin(2*Math.PI*100*humFrame++/22050);
                        if(humFrame==22050)humFrame=0;
                        l+=hum; r+=hum;
                    }
                    if(tuneSound!=null && tuneIndex<tuneSound.Length) { double tune=tuneSound[tuneIndex++]; l=l*.4+tune; r=r*.4+tune; }
                    left+=(l*.88+r*.12-left)*.68; right+=(r*.88+l*.12-right)*.68;
                    bassLeft+=(left-bassLeft)*.035; bassRight+=(right-bassRight)*.035;
                    radioGain+=(gain-radioGain)*.002;
                    output[i]=(short)Math.Max(short.MinValue,Math.Min(short.MaxValue,output[i]+(left+bassLeft*.18)*radioGain));
                    output[i+1]=(short)Math.Max(short.MinValue,Math.Min(short.MaxValue,output[i+1]+(right+bassRight*.18)*radioGain));
                }
                if(wasFull && samples.Free>=DecodeBytes/2) Monitor.PulseAll(sync);
            }
        }
        public void Dispose() { lock(sync) { disposed=true; Stop(); } }
    }
    sealed class RadioScreen : Form {
        internal readonly ListBox Frequencies=new MenuListBox { Dock=DockStyle.Fill,AccessibleName=GameLanguage.Text("Частоты и мультиплексы","Frequencies and multiplexes"),TabIndex=0 };
        readonly ListBox modes=new MenuListBox { Dock=DockStyle.Left,Width=170,AccessibleName=GameLanguage.Text("Режим радиоприёмника","Radio mode"),TabIndex=1 };
        internal static readonly string[] Names={"FM радио","AM радио","Цифровое радио"};
        internal Action<int> ActivateRow;
        internal Action<int> CopyStream;
        internal Action<RadioMode> ActivateMode;
        internal RadioScreen(RadioMode mode,IMenuSound feedback) {
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window;
            AccessibleName=InterfaceText.Translate("Радиоприёмник");
            StartPosition=FormStartPosition.CenterParent;
            Width=730;
            Height=430;
            modes.Items.AddRange(Names);
            modes.SelectedIndex=(int)mode;
            Controls.Add(Frequencies);
            Controls.Add(modes);
            ActiveControl=Frequencies;
            Frequencies.DoubleClick+=(s,e)=>ActivateRow(Frequencies.SelectedIndex);
            modes.DoubleClick+=(s,e)=>SelectMode(modes.SelectedIndex);
            MenuFeedback.Bind(Frequencies,feedback);
            MenuFeedback.Bind(modes,feedback);
        }
        void SelectMode(int index) {
            if(index<0)return;
            modes.SelectedIndex=index;
            ActivateMode((RadioMode)index);
            Frequencies.Focus();
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key>=Keys.D1 && key<=Keys.D3) { SelectMode(key-Keys.D1);return true; }
            if(key>=Keys.NumPad1 && key<=Keys.NumPad3) { SelectMode(key-Keys.NumPad1);return true; }
            if(key==Keys.Enter) {
                if(modes.Focused)SelectMode(modes.SelectedIndex);
                else ActivateRow(Frequencies.SelectedIndex);
                return true;
            }
            if(key==(Keys.Control|Keys.S) && Frequencies.Focused) { CopyStream(Frequencies.SelectedIndex);return true; }
            if(key==Keys.Escape) { Close();return true; }
            return base.ProcessCmdKey(ref message,key);
        }
    }
    sealed partial class GameWindow {
        void RadioPosition() {
            if(transitPosition!=null) {sound.Radio.Position(transitPosition.Lat,transitPosition.Lon,tripTime.Now.Hour);return;}
            if(car==null || world==null || world.Location==null) { sound.Radio.ResetPosition(); return; }
            var geo=world.Location.Geographic(car.X,car.Y);
            sound.Radio.Position(geo.Item1,geo.Item2,tripTime.Now.Hour);
        }
        void RadioMenu() {
            RadioPosition();
            var radio=sound.Radio;
            using(var dialog=new RadioScreen(radio.Mode,trip)) {
                var entries=new List<RadioStation[]>();
                var rows=new List<string>();
                Action<string,RadioStation[]> add=(label,stations)=>{rows.Add(label);entries.Add(stations);};
                Action refresh=()=>{
                    rows.Clear();
                    entries.Clear();
                    add(radio.Status,null);
                    add("Включить или выключить радио",null);
                    add(radio.HideWeakStations?"Показать станции со слабым сигналом":"Убрать станции со слабым сигналом",null);
                    var stations=radio.Available();
                    if(radio.Mode==RadioMode.Digital) {
                        foreach(var group in stations.GroupBy(s=>s.MultiplexKey)) {
                            var first=group.First();
                            string weak=radio.ListLabel(first).EndsWith(RadioReceiver.WeakSignalSuffix,StringComparison.Ordinal)?RadioReceiver.WeakSignalSuffix:"";
                            add(first.MultiplexLabel+weak,group.ToArray());
                        }
                    } else if(radio.Mode==RadioMode.Am) {
                        foreach(var band in new[]{RadioBand.Mw,RadioBand.Lw}) {
                            add(band==RadioBand.Mw?"Средние волны":"Длинные волны",null);
                            foreach(var station in stations.Where(s=>s.Band==band))
                                add(radio.ListLabel(station),new[]{station});
                        }
                    } else {
                        foreach(var station in stations)add(radio.ListLabel(station),new[]{station});
                    }
                    if(stations.Length==0)add("Здесь нет известных станций в этом режиме",null);
                    add("Назад",null);
                    var list=dialog.Frequencies;
                    int tuned=entries.FindIndex(g=>g!=null && g.Contains(radio.Selected));
                    list.BeginUpdate();
                    try {
                        list.Items.Clear();
                        list.Items.AddRange(rows.ToArray());
                        list.SelectedIndex=Math.Max(0,tuned);
                    } finally { list.EndUpdate(); }
                };
                Action<RadioStation> copy=station=>{
                    if(!administratorMode || station==null)return;
                    if(station.Url=="")SpeakStatus("Поток недоступен",SpeechGroup.Requested);
                    else try { Clipboard.SetText(station.Url); SpeakStatus("Ссылка на поток скопирована.",SpeechGroup.Requested); }
                    catch(System.Runtime.InteropServices.ExternalException) { SpeakStatus(station.Url,SpeechGroup.Requested); }
                };
                dialog.ActivateMode=mode=>{
                    radio.ChangeMode(mode);
                    refresh();
                    SpeakStatus(RadioScreen.Names[(int)mode]+". "+radio.Status,SpeechGroup.Requested);
                };
                dialog.CopyStream=index=>{
                    if(index<0 || entries[index]==null)return;
                    var group=entries[index];
                    copy(group.Length==1?group[0]:group.FirstOrDefault(s=>s==radio.Selected));
                };
                dialog.ActivateRow=index=>{
                    if(index<0)return;
                    if(index==rows.Count-1){dialog.Close();return;}
                    if(index==1){Say(radio.Toggle(),true,SpeechGroup.Requested);refresh();return;}
                    if(index==2) {
                        radio.HideWeakStations=speechSettings.HideWeakRadioStations=!radio.HideWeakStations;
                        SaveSpeechSettings();
                        refresh();
                        return;
                    }
                    var group=entries[index];
                    if(group==null)return;
                    int choice=0;
                    if(radio.Mode==RadioMode.Digital) {
                        using(var services=new ChoiceScreen(group[0].MultiplexLabel,
                            group.Select(s=>(object)radio.ListLabel(s)).ToArray(),Array.IndexOf(group,radio.Selected),trip,
                            showHeading:false,shortcut:(i,key)=>{
                                if(!administratorMode || key!=(Keys.Control|Keys.S))return false;
                                copy(group[i]);return true;
                            })) choice=services.ShowDialog(dialog)==DialogResult.OK?services.Choice:-1;
                    }
                    if(choice>=0) {
                        Say(radio.Tune(group[choice]),true,SpeechGroup.Requested);
                        refresh();
                    }
                };
                refresh();
                dialog.ShowDialog(ActiveScreen);
            }
        }
    }
}
