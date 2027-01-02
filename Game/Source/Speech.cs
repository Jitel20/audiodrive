using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Windows.Forms;

namespace AudioDrive {
    sealed class SapiInterruption : IMessageFilter,IDisposable {
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
        readonly Timer timer=new Timer {Interval=20};
        readonly Action stop;
        bool ctrlHeld;

        internal SapiInterruption(Action stop) {
            this.stop=stop;
            Application.AddMessageFilter(this);
            timer.Tick+=(s,e)=>{
                bool pressed=GetAsyncKeyState((int)Keys.ControlKey)<0;
                if(pressed && !ctrlHeld && GetActiveWindow()!=IntPtr.Zero) stop();
                ctrlHeld=pressed;
            };
            timer.Start();
        }
        public bool PreFilterMessage(ref Message message) {
            if(message.Msg!=0x100 && message.Msg!=0x101) return false;
            var key=(Keys)message.WParam.ToInt32();
            if(key!=Keys.ControlKey && key!=Keys.LControlKey && key!=Keys.RControlKey) return false;
            if(message.Msg==0x101) ctrlHeld=GetAsyncKeyState((int)Keys.ControlKey)<0;
            else if((message.LParam.ToInt64()&(1L<<30))==0 && !ctrlHeld) {
                ctrlHeld=true;
                stop();
            }
            return false;
        }
        public void Dispose() {
            Application.RemoveMessageFilter(this);
            timer.Dispose();
        }
    }
    enum SpeechGroup { Navigation, Warning, Road, Surroundings, Vehicle, Status, Requested, Maneuvers, Administration }
    enum SpeechChannel { Sapi, Nvda, Silent }
    enum SpeechResult { Sapi, Nvda, Silent, Unavailable }

    enum WarningKind { TrafficLights, PedestrianCrossings, Speeding, SpeedLimit, Junctions, Narrowing, Expansion }
    enum WarningMode { Signal, Voice, Both, Off }

    sealed class SpeechSettings {
        readonly WarningMode[] warnings=new WarningMode[Enum.GetValues(typeof(WarningKind)).Length];
        public WarningMode Warning(WarningKind kind) { return warnings[(int)kind]; }
        public void SetWarning(WarningKind kind,WarningMode mode) { warnings[(int)kind]=mode; }
        readonly SpeechChannel[] channels={SpeechChannel.Sapi,SpeechChannel.Sapi,SpeechChannel.Nvda,
            SpeechChannel.Nvda,SpeechChannel.Sapi,SpeechChannel.Nvda,SpeechChannel.Nvda,SpeechChannel.Nvda,SpeechChannel.Nvda};
        public bool AutomaticHints=true,EffectsEnabled=true,EnvironmentEnabled=true;
        public bool SpeakUnnamedJunctionRoads=true;
        public string VoiceName="";
        public int RatePercent=100;
        internal int NativeRate { get { return Math.Max(-10,Math.Min(10,(int)Math.Round(Math.Log(RatePercent/100.0)/Math.Log(1.12)))); } }
        internal double ExtraRate { get { return Math.Max(1,RatePercent/(100*Math.Pow(1.12,10))); } }
        public int Volume=100;
        public int MenuMusicVolume=15;
        public int RadioVolume=35;
        public bool HideWeakRadioStations;
        public int EffectsVolume=70;
        public bool TwelveHourClock,ClockSeconds,NumericDate;
        public bool SlowTimeForControls=true;
        public int TransitLevel=1,TransitVolume=100,TransitRate=100;
        public string TransitLanguage="ru";
        public bool TransitAutoLanguage=true;
        public bool TransitBeacon=true,TransitApproach=true,TransitReady=true,TransitCounts,TransitPrompt=true;
        public bool ShowCompleted;
        public bool AvoidTolls,AvoidFerries,LocalMapNames,IgnoreClosures;
        public bool ProtectMemory=true;
        public SpeechChannel this[SpeechGroup group] {
            get { return channels[(int)group]; }
            set { channels[(int)group]=value; }
        }
        public static SpeechSettings Load(string path) {
            var settings=new SpeechSettings();
            try {
                foreach(string line in File.ReadAllLines(path)) {
                    int separator=line.IndexOf('=');
                    if(separator<0) continue;
                    string key=line.Substring(0,separator), value=line.Substring(separator+1);
                    int number;
                    SpeechGroup group;
                    SpeechChannel channel;
                    WarningKind warning;
                    WarningMode mode;
                    bool speakUnnamed;
                    if(key.StartsWith("Warning.",StringComparison.Ordinal) &&
                        Enum.TryParse(key.Substring(8),out warning) && Enum.IsDefined(typeof(WarningKind),warning) &&
                        Enum.TryParse(value,out mode) && Enum.IsDefined(typeof(WarningMode),mode)) settings.SetWarning(warning,mode);
                    else if(key=="AutomaticHints" && bool.TryParse(value,out speakUnnamed)) settings.AutomaticHints=speakUnnamed;
                    else if(key=="EffectsEnabled" && bool.TryParse(value,out speakUnnamed)) settings.EffectsEnabled=speakUnnamed;
                    else if(key=="EnvironmentEnabled" && bool.TryParse(value,out speakUnnamed)) settings.EnvironmentEnabled=speakUnnamed;
                    else if(key=="SpeakUnnamedJunctionRoads" && bool.TryParse(value,out speakUnnamed)) settings.SpeakUnnamedJunctionRoads=speakUnnamed;
                    else if(key=="TwelveHourClock" && bool.TryParse(value,out speakUnnamed)) settings.TwelveHourClock=speakUnnamed;
                    else if(key=="ClockSeconds" && bool.TryParse(value,out speakUnnamed)) settings.ClockSeconds=speakUnnamed;
                    else if(key=="NumericDate" && bool.TryParse(value,out speakUnnamed)) settings.NumericDate=speakUnnamed;
                    else if(key=="SlowTimeForControls" && bool.TryParse(value,out speakUnnamed)) settings.SlowTimeForControls=speakUnnamed;
                    else if(key=="TransitVolume" && int.TryParse(value,out number))settings.TransitVolume=Math.Max(0,Math.Min(100,number));
                    else if(key=="TransitRate" && int.TryParse(value,out number))settings.TransitRate=Math.Max(25,Math.Min(600,number));
                    else if(key=="TransitLanguage" && TransitInformer.Languages.Contains(value))settings.TransitLanguage=value;
                    else if(key=="TransitAutoLanguage" && bool.TryParse(value,out speakUnnamed))settings.TransitAutoLanguage=speakUnnamed;
                    else if(key=="TransitBeacon" && bool.TryParse(value,out speakUnnamed))settings.TransitBeacon=speakUnnamed;
                    else if(key=="TransitApproach" && bool.TryParse(value,out speakUnnamed))settings.TransitApproach=speakUnnamed;
                    else if(key=="TransitReady" && bool.TryParse(value,out speakUnnamed))settings.TransitReady=speakUnnamed;
                    else if(key=="TransitCounts" && bool.TryParse(value,out speakUnnamed))settings.TransitCounts=speakUnnamed;
                    else if(key=="TransitPrompt" && bool.TryParse(value,out speakUnnamed))settings.TransitPrompt=speakUnnamed;
                    else if(key=="TransitLevel") { int level; if(int.TryParse(value,out level))settings.TransitLevel=Math.Max(0,Math.Min(3,level)); }
                    else if(key=="ShowCompleted" && bool.TryParse(value,out speakUnnamed))settings.ShowCompleted=speakUnnamed;
                    else if(key=="LocalMapNames" && bool.TryParse(value,out speakUnnamed)) settings.LocalMapNames=speakUnnamed;
                    else if(key=="AvoidFerries" && bool.TryParse(value,out speakUnnamed)) settings.AvoidFerries=speakUnnamed;
                    else if(key=="ProtectMemory" && bool.TryParse(value,out speakUnnamed)) settings.ProtectMemory=speakUnnamed;
                    else if(key=="IgnoreClosures" && bool.TryParse(value,out speakUnnamed)) settings.IgnoreClosures=speakUnnamed;
                    else if(key=="AvoidTolls" && bool.TryParse(value,out speakUnnamed)) settings.AvoidTolls=speakUnnamed;
                    else if(key=="Voice") settings.VoiceName=value;
                    else if(key=="Rate" && int.TryParse(value,out number) && number>=-10 && number<=10) settings.RatePercent=(int)Math.Round(100*Math.Pow(1.12,number));
                    else if(key=="RatePercent" && int.TryParse(value,out number) && number>=25 && number<=600) settings.RatePercent=number;
                    else if(key=="EffectsVolume" && int.TryParse(value,out number) && number>=0 && number<=100)
                        settings.EffectsVolume=number;
                    else if(key=="RadioVolume" && int.TryParse(value,out number) && number>=0 && number<=100) settings.RadioVolume=number;
                    else if(key=="HideWeakRadioStations" && bool.TryParse(value,out speakUnnamed)) settings.HideWeakRadioStations=speakUnnamed;
                    else if(key=="MenuMusicVolume" && int.TryParse(value,out number) && number>=0 && number<=100)
                        settings.MenuMusicVolume=number;
                    else if(key=="Volume" && int.TryParse(value,out number) && number>=0 && number<=100) settings.Volume=number;
                    else if(Enum.TryParse(key,out group) && Enum.IsDefined(typeof(SpeechGroup),group)
                        && Enum.TryParse(value,out channel) && Enum.IsDefined(typeof(SpeechChannel),channel)) settings[group]=channel;
                }
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
            return settings;
        }
        internal bool ToggleMemoryProtection(string path,Func<bool> confirmDisable) {
            if(ProtectMemory && !confirmDisable()) return false;
            ProtectMemory=!ProtectMemory;
            try { Save(path); }
            catch { ProtectMemory=!ProtectMemory; throw; }
            MapMemory.Enabled=ProtectMemory;
            return true;
        }
        public void Save(string path) {
            var lines=new[] {"AutomaticHints="+AutomaticHints,"EffectsEnabled="+EffectsEnabled,"EnvironmentEnabled="+EnvironmentEnabled,
                "SpeakUnnamedJunctionRoads="+SpeakUnnamedJunctionRoads,"Voice="+VoiceName,"RatePercent="+RatePercent.ToString(CultureInfo.InvariantCulture),
                "Volume="+Volume.ToString(CultureInfo.InvariantCulture),"MenuMusicVolume="+MenuMusicVolume,"RadioVolume="+RadioVolume,"HideWeakRadioStations="+HideWeakRadioStations,"EffectsVolume="+EffectsVolume,
                "TwelveHourClock="+TwelveHourClock,"ClockSeconds="+ClockSeconds,"NumericDate="+NumericDate,"SlowTimeForControls="+SlowTimeForControls,
                "TransitVolume="+TransitVolume,"TransitRate="+TransitRate,"TransitLanguage="+TransitLanguage,"TransitAutoLanguage="+TransitAutoLanguage,
                "TransitBeacon="+TransitBeacon,"TransitApproach="+TransitApproach,"TransitReady="+TransitReady,
                "TransitCounts="+TransitCounts,"TransitPrompt="+TransitPrompt,"TransitLevel="+TransitLevel,"ShowCompleted="+ShowCompleted,"AvoidTolls="+AvoidTolls,"AvoidFerries="+AvoidFerries,"IgnoreClosures="+IgnoreClosures,"LocalMapNames="+LocalMapNames,
                "ProtectMemory="+ProtectMemory};
            string language=File.Exists(path) ? File.ReadLines(path).LastOrDefault(line=>line.StartsWith("GameLanguage=",StringComparison.Ordinal)) : null;
            if(language!=null) lines=lines.Append(language).ToArray();
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllLines(temporary,lines.Concat(Enum.GetValues(typeof(SpeechGroup)).Cast<SpeechGroup>()
                    .Select(group=>group+"="+this[group]))
                    .Concat(Enum.GetValues(typeof(WarningKind)).Cast<WarningKind>().Select(kind=>"Warning."+kind+"="+Warning(kind))));
                if(File.Exists(path)) File.Replace(temporary,path,null);
                else File.Move(temporary,path);
            } finally { File.Delete(temporary); }
        }
    }

    sealed class Speech : IDisposable {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibrary(string file);
        [DllImport("nvdaControllerClient.dll", CallingConvention=CallingConvention.StdCall)] static extern int nvdaController_testIfRunning();
        [DllImport("nvdaControllerClient.dll", CallingConvention=CallingConvention.StdCall)] static extern int nvdaController_cancelSpeech();
        [DllImport("nvdaControllerClient.dll", CharSet=CharSet.Unicode, CallingConvention=CallingConvention.StdCall)] static extern int nvdaController_speakText(string text);
        readonly SpeechSettings settings;
        SpeechSynthesizer voice;
        FastSapiSpeech fastSpeech;
        internal Action<string> Unavailable;
        bool missingLibrary;
        IntPtr nvdaLibrary;

        public Speech(SpeechSettings settings) {
            this.settings=settings;
            string library=Updates.NvdaPath(AppDomain.CurrentDomain.BaseDirectory);
            if(File.Exists(library)) nvdaLibrary=LoadLibrary(library);
            missingLibrary=nvdaLibrary==IntPtr.Zero;
        }

        public SpeechResult Say(SpeechGroup group,string text,bool interrupt) {
            switch(settings[group]) {
                case SpeechChannel.Silent: return SpeechResult.Silent;
                case SpeechChannel.Nvda:
                    if(SayNvda(text,interrupt)) return SpeechResult.Nvda;
                    return SaySapi(text,interrupt) ? SpeechResult.Sapi : SpeechResult.Unavailable;
                default:
                    if(SaySapi(text,interrupt)) return SpeechResult.Sapi;
                    return SayNvda(text,interrupt) ? SpeechResult.Nvda : SpeechResult.Unavailable;
            }
        }
        internal void QuietNvda() {
            if(!missingLibrary) try {
                if(nvdaController_testIfRunning()==0) nvdaController_cancelSpeech();
            } catch(DllNotFoundException) { missingLibrary=true; }
              catch(EntryPointNotFoundException) { missingLibrary=true; }
              catch(BadImageFormatException) { missingLibrary=true; }
        }
        public bool SayNvda(string text,bool interrupt) {
            text=InterfaceText.Translate(text);
            if(!missingLibrary) try {
                if(nvdaController_testIfRunning()==0) {
                    if(interrupt) nvdaController_cancelSpeech();
                    return nvdaController_speakText(text)==0;
                }
            } catch(DllNotFoundException) { missingLibrary=true; }
              catch(EntryPointNotFoundException) { missingLibrary=true; }
              catch(BadImageFormatException) { missingLibrary=true; }
            return false;
        }
        SpeechSynthesizer Synthesizer() {
            if(voice==null) voice=new SpeechSynthesizer();
            return voice;
        }
        internal static VoiceInfo[] UsableVoices(SpeechSynthesizer synth) =>
            synth.GetInstalledVoices().Where(v=>v.Enabled).Select(v=>v.VoiceInfo)
                .Where(v=>v?.Culture!=null && !string.IsNullOrWhiteSpace(v.Name))
                .OrderBy(v=>v.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        public VoiceInfo[] Voices() {
            try { return UsableVoices(Synthesizer()); }
            catch(Exception error) when(error is not OutOfMemoryException) {
                Diagnostics.Record(AppContext.BaseDirectory,"speech.voices",error);
                return Array.Empty<VoiceInfo>();
            }
        }
        public bool SaySapi(string text,bool interrupt,Action previewFailed=null) {
            text=InterfaceText.Translate(text);
            if(string.IsNullOrWhiteSpace(text)) return false;
            try {
                fastSpeech??=new FastSapiSpeech();
                fastSpeech.Say(text,settings,interrupt,()=>{
                    if(previewFailed!=null) previewFailed();
                    else if(!SayNvda(text,false)) Unavailable?.Invoke(text);
                });
                return true;
            } catch(Exception error) when(error is not OutOfMemoryException) {
                Diagnostics.Record(AppContext.BaseDirectory,"speech.queue",error);
                return false;
            }
        }
        public void Quiet() => fastSpeech?.Quiet();
        public void Dispose() {
            ResetSapi();
            if(nvdaLibrary!=IntPtr.Zero) {
                NativeLibrary.Free(nvdaLibrary);
                nvdaLibrary=IntPtr.Zero;
                missingLibrary=true;
            }
        }
        void ResetSapi() {
            if(fastSpeech!=null) { fastSpeech.Dispose(); fastSpeech=null; }
            if(voice==null) return;
            try { voice.Dispose(); }
            catch(Exception error) { Diagnostics.Record(AppContext.BaseDirectory,"speech.dispose",error); }
            voice=null;
        }
    }
}

