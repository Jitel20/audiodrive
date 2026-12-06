using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace AudioDrive {
    enum RoadSound { Asphalt, Gravel, Dirt, Paving }
    enum Cue { Menu, Start, Horn, TurnLeft, TurnRight, Gear, Junction, Landmark, RoadEnd, Edge, SpeedWarning, LaneChange,
        ControlWait, ControlClear, RailBell, LaneRequest, LaneCenter, Curve, Oncoming, OwnLane, MenuMove,
        TrafficAlert, TrafficContact, DividerContact, GateOpen, SignalRed, SignalYellow, SignalGreen,
        CrossingAhead, CrossingWait, CrossingClear, SpeedLimitChange, SteeringRejected, JunctionSide, EngineStart, EngineStop }

    sealed class AudioMix {
        public const int Rate = 22050;
        sealed class Effect {
            public short[] Samples;
            public double Position,Step=1,Envelope=1;
            public float Pan, Gain;
            public bool InMenu,Infrastructure,Releasing,Preview;
        }
        sealed class TrafficEmitter {
            public int Id;
            public TrafficVoice Target;
            public double Gain,Pan,Speed,Pitch=1,Clarity=0.7,RunningPosition,IdlePosition,DetailPosition,Filtered;
            public LaneUse Use;
        }
        readonly List<TrafficEmitter> trafficEmitters=new List<TrafficEmitter>(8);
        readonly short[] bikeRoll,busRoll,tramRoll,grassRoll;
        readonly double[] vergePosition=new double[4],vergeLevels=new double[4];
        double vergePan,vergeGrass,vergeGrassPosition;
        readonly short[] engineIdle, enginePull, engineRoll, cabinWind, passingTrain;
        readonly AmbientAudio ambience;
        readonly short[][] roads;
        readonly Dictionary<Cue,short[]> clips;
        readonly Dictionary<RoadImpact,short[]> impactClips;
        readonly short[][] surroundings;
        readonly double[] surroundPosition=new double[4],surroundLevel=new double[4];
        readonly double[] reflections=new double[1633];
        int reflectionIndex;
        readonly List<Effect> effects = new List<Effect>();
        readonly double[] roadPositions = new double[4], roadLevels = new double[4];
        double idlePosition, pullPosition, rollPosition, windPosition, filteredWind;
        double trainPosition,trainLevel,roughnessLevel,filteredRoughness;
        double lineLevel,slipLevel,shoulderLevel,tireTexture;
        double lanePan,laneGain,lanePhase;
        readonly short[] menuMusic;
        int musicSample;
        double musicLevel;
        double speed, engineLevel, cabinLevel, speechLevel = 1, throttleLevel, filteredCabin, coveredLevel;

        public AudioMix(string folder) {
            ambience=new AmbientAudio(folder);
            menuMusic=ReadWave(folder,"menu-music",2,900);
            engineIdle = ReadWave(folder,"engine-idle");
            enginePull = ReadWave(folder,"engine-pull");
            engineRoll = ReadWave(folder,"engine-roll");
            cabinWind = ReadWave(folder,"cabin-wind");
            passingTrain=ReadWave(folder,"passing-train");
            bikeRoll=ReadWave(folder,"traffic-bike");
            busRoll=ReadWave(folder,"traffic-bus");
            tramRoll=ReadWave(folder,"traffic-tram");
            grassRoll=ReadWave(folder,"shoulder-grass");
            roads = new[] { ReadWave(folder,"asphalt"), ReadWave(folder,"gravel"), ReadWave(folder,"dirt"), ReadWave(folder,"paving") };
            var bridgeJoint=ReadWave(folder,"bridge-joint");
            impactClips=new Dictionary<RoadImpact,short[]> {
                {RoadImpact.Railway,ReadWave(folder,"rail-crossing")},
                {RoadImpact.Tram,ReadWave(folder,"tram-crossing")},
                {RoadImpact.BridgeJoint,bridgeJoint}, {RoadImpact.ViaductJoint,bridgeJoint},
                {RoadImpact.SpeedBump,ReadWave(folder,"speed-bump")},
                {RoadImpact.RaisedTable,ReadWave(folder,"raised-table")},
                {RoadImpact.RumbleStrip,ReadWave(folder,"rumble-strip")},
                {RoadImpact.CattleGrid,ReadWave(folder,"cattle-grid")},
                {RoadImpact.Ford,ReadWave(folder,"ford-splash")}
            };
            surroundings=new[] {ReadWave(folder,"bridge-air"),ReadWave(folder,"tunnel-bed"),
                ReadWave(folder,"embedded-rails"),ReadWave(folder,"ford-bed")};
            var turnTone = MakeCue(480,560);
            clips = new Dictionary<Cue,short[]> {
                {Cue.Menu,ReadWave(folder,"menu")}, {Cue.MenuMove,ReadWave(folder,"menu-move")}, {Cue.Start,ReadWave(folder,"start")},
                {Cue.Horn,ReadWave(folder,"horn")}, {Cue.TurnLeft,turnTone}, {Cue.TurnRight,turnTone},
                {Cue.Gear,MakeCue(460,325)},
                {Cue.Junction,MakeCue(490,650)}, {Cue.JunctionSide,MakeCue(705)}, {Cue.Landmark,MakeCue(800,1050)},
                {Cue.RoadEnd,MakeCue(410,285,205)}, {Cue.Edge,MakeCue(240,260)},
                {Cue.SpeedWarning,MakeCue(880,880,650)}, {Cue.SpeedLimitChange,MakeCue(580,580)}, {Cue.LaneChange,ReadWave(folder,"lane-crossing")},
                {Cue.ControlWait,MakeCue(392,294)}, {Cue.ControlClear,MakeCue(523,698)}, {Cue.RailBell,ReadWave(folder,"rail-bell")},
                {Cue.SignalRed,MakeCue(435,315)}, {Cue.SignalYellow,MakeCue(540,440,540)}, {Cue.SignalGreen,MakeCue(435,625)},
                {Cue.CrossingAhead,MakeCue(1150,1150)}, {Cue.CrossingWait,MakeCue(1150,1150,460)},
                {Cue.CrossingClear,MakeCue(925)},
                {Cue.LaneRequest,MakeCue(355)}, {Cue.LaneCenter,MakeCue(650,738)}, {Cue.Curve,MakeCue(560,420)},
                {Cue.Oncoming,MakeCue(380,640,380)}, {Cue.OwnLane,MakeCue(460,650)},
                {Cue.TrafficAlert,MakeCue(635,420,635)}, {Cue.TrafficContact,ReadWave(folder,"traffic-contact")},
                {Cue.DividerContact,ReadWave(folder,"divider-contact")}, {Cue.GateOpen,ReadWave(folder,"gate-open")},
                {Cue.SteeringRejected,ReadWave(folder,"steering-rejected")},
                {Cue.EngineStart,ReadWave(folder,"engine-start")}, {Cue.EngineStop,ReadWave(folder,"engine-stop")}
            };
        }
        internal static RoadSound Classify(string surface) {
            switch(surface) {
                case "gravel": case "fine_gravel": case "pebblestone": case "compacted": return RoadSound.Gravel;
                case "ground": case "dirt": case "earth": case "mud": case "sand":
                case "grass": case "unpaved": case "clay": return RoadSound.Dirt;
                case "paving_stones": case "cobblestone": case "sett":
                case "unhewn_cobblestone": case "concrete:plates": return RoadSound.Paving;
                default: return RoadSound.Asphalt;
            }
        }
        internal static short[] ReadWave(string folder,string name,int channelCount=1,int secondsLimit=30) {
            try {
                using (var r = new BinaryReader(File.OpenRead(Path.Combine(folder,name+".wav")))) {
                    if (r.ReadUInt32()!=0x46464952) return new short[0];
                    r.ReadUInt32();
                    if (r.ReadUInt32()!=0x45564157) return new short[0];
                    bool format = false;
                    while (r.BaseStream.Position+8 <= r.BaseStream.Length) {
                        uint kind = r.ReadUInt32(), length = r.ReadUInt32();
                        long end = r.BaseStream.Position+length;
                        if (end > r.BaseStream.Length) break;
                        if (kind==0x20746d66 && length>=16) {
                            ushort encoding=r.ReadUInt16(), channels=r.ReadUInt16();
                            uint rate=r.ReadUInt32();
                            r.ReadUInt32(); r.ReadUInt16();
                            format=encoding==1 && channels==channelCount && rate==Rate && r.ReadUInt16()==16;
                        } else if (kind==0x61746164 && format && length<=Rate*2L*channelCount*secondsLimit && length%(2*channelCount)==0) {
                            var samples=new short[length/2];
                            for(int i=0;i<samples.Length;i++) samples[i]=r.ReadInt16();
                            return samples;
                        }
                        r.BaseStream.Position=end+(length&1);
                    }
                }
            } catch (IOException) {} catch (UnauthorizedAccessException) {}
            return new short[0];
        }
        static short[] MakeCue(params int[] notes) {
            const int step=1650, audible=1220;
            var result = new short[step*notes.Length];
            for(int n=0;n<notes.Length;n++) for(int i=0;i<audible;i++) {
                double fade=Math.Min(1,i/80.0)*Math.Pow(1-i/(double)audible,1.6);
                result[n*step+i]=(short)(11000*fade*Math.Sin(2*Math.PI*notes[n]*i/Rate));
            }
            return result;
        }
        public void Play(Cue cue,float pan,bool preview=false,int delayMs=0) {
            short[] samples=clips[cue];
            if(samples.Length==0) return;
            if(preview) foreach(var effect in effects) if(effect.Preview) effect.Releasing=true;
            if(effects.Count>=8) return;
            float gain=cue==Cue.MenuMove ? 0.14f : cue==Cue.Horn || cue==Cue.GateOpen ? 0.27f : cue==Cue.Start ? 0.32f :
                cue==Cue.LaneRequest || cue==Cue.LaneChange || cue==Cue.LaneCenter ||
                cue==Cue.CrossingAhead || cue==Cue.CrossingClear || cue==Cue.SpeedLimitChange || cue==Cue.SteeringRejected || cue==Cue.JunctionSide ? 0.24f : 0.42f;
            effects.Add(new Effect { Samples=samples, Pan=pan, Gain=gain, Position=-delayMs*Rate/1000.0, Preview=preview, InMenu=preview || cue==Cue.Menu || cue==Cue.MenuMove });
        }
        public void Play(RoadContact contact,bool preview=false) {
            short[] samples;
            if(!impactClips.TryGetValue(contact.Impact,out samples) || samples.Length==0 || effects.Count>=7) return;
            if(preview) foreach(var effect in effects) if(effect.Preview) effect.Releasing=true;
            double velocity=Math.Max(0.4,Math.Min(29,contact.Speed));
            double step=0.72+Math.Sqrt(velocity)*0.105;
            if(contact.Impact==RoadImpact.ViaductJoint) step*=0.82;
            if(contact.Impact==RoadImpact.RumbleStrip || contact.Impact==RoadImpact.CattleGrid)
                step=Math.Max(0.58,Math.Min(1.85,velocity/9));
            bool bump=contact.Impact==RoadImpact.SpeedBump || contact.Impact==RoadImpact.RaisedTable;
            double gain=(bump ? 0.32 : 0.27)*(0.34+0.66*Math.Min(1,velocity/15));
            if(contact.Rear) { gain*=0.68; step*=0.94; }
            effects.Add(new Effect { Samples=samples, Step=step, Gain=(float)gain, Infrastructure=true, InMenu=preview, Preview=preview });
        }
        static double Loop(short[] samples,ref double position,double step) {
            if(samples.Length==0) return 0;
            int i=(int)position;
            int next=(i+1)%samples.Length;
            double value=samples[i]+(samples[next]-samples[i])*(position-i);
            position=(position+step)%samples.Length;
            return value;
        }
        static double SmoothRamp(double value) {
            double t=Math.Max(0,Math.Min(1,value));
            return t*t*(3-2*t);
        }
        double Engine() {
            double moving=SmoothRamp(speed/9);
            double load=throttleLevel*(0.35+0.65*SmoothRamp(speed/4));
            double idle=Loop(engineIdle,ref idlePosition,0.99+0.06*load);
            double pull=Loop(enginePull,ref pullPosition,0.89+0.19*SmoothRamp(speed/23)+0.07*load);
            double roll=Loop(engineRoll,ref rollPosition,0.90+0.15*SmoothRamp(speed/25));
            return idle*0.24*(1-moving)*(1-0.55*load)
                +pull*0.38*load+roll*0.26*moving*(1-0.57*load);
        }
        void SelectTraffic(TrafficVoice[] voices) {
            for(int i=trafficEmitters.Count-1;i>=0;i--) {
                var emitter=trafficEmitters[i];
                if(emitter.Target==null && emitter.Gain<0.0001) trafficEmitters.RemoveAt(i);
                else emitter.Target=null;
            }
            if(voices==null) return;
            foreach(var voice in voices) {
                var emitter=trafficEmitters.Find(e=>e.Id==voice.Id);
                if(emitter==null) {
                    if(trafficEmitters.Count>=12) continue;
                    emitter=new TrafficEmitter {Id=voice.Id,RunningPosition=engineRoll.Length==0 ? 0 :
                        Math.Abs(voice.Id*1787L)%engineRoll.Length,IdlePosition=engineIdle.Length==0 ? 0 : Math.Abs(voice.Id*913L)%engineIdle.Length,
                        Use=voice.Use};
                    trafficEmitters.Add(emitter);
                }
                emitter.Target=voice;
            }
        }
        void AddTraffic(ref double left,ref double right) {
            foreach(var e in trafficEmitters) {
                var target=e.Target;
                e.Gain+=((target==null ? 0 : target.Gain)-e.Gain)*0.00065;
                if(e.Gain<0.00004) continue;
                if(target!=null) {
                    e.Pan+=(target.Pan-e.Pan)*0.00073;
                    e.Speed+=(target.Speed-e.Speed)*0.00055;
                    e.Pitch+=(target.Doppler-e.Pitch)*0.00073;
                    e.Clarity+=(target.Clarity-e.Clarity)*0.00060;
                }
                double moving=SmoothRamp(e.Speed/8);
                double noise;
                switch(e.Use) {
                    case LaneUse.Bus: noise=Loop(busRoll,ref e.DetailPosition,e.Pitch*(0.88+0.26*moving)); break;
                    case LaneUse.Tram: noise=Loop(tramRoll,ref e.DetailPosition,e.Pitch*(0.84+0.22*moving)); break;
                    case LaneUse.Bicycle: noise=Loop(bikeRoll,ref e.DetailPosition,e.Pitch*(0.71+0.53*moving))*1.12; break;
                    default:
                        double idle=Loop(engineIdle,ref e.IdlePosition,e.Pitch*0.94);
                        double roll=Loop(engineRoll,ref e.RunningPosition,e.Pitch*(0.86+0.16*moving));
                        noise=idle*(1-moving)*0.66+roll*moving;
                        break;
                }
                e.Filtered+=(noise-e.Filtered)*(0.035+0.55*e.Clarity);
                double value=e.Filtered*e.Gain*cabinLevel*(0.22+0.78*speechLevel);
                left+=value*(1-Math.Max(0,e.Pan));
                right+=value*(1+Math.Min(0,e.Pan));
            }
        }
        public void Render(short[] output,bool running,bool muted,bool speaking,RoadSound surface,float velocity,bool gas,float volume,
            RoadContext context=RoadContext.Open,EnvironmentFrame scene=null,float roughness=0,float grade=0,float train=0,
            float laneLine=0,float tireSlip=0,float shoulder=0,TrafficVoice[] traffic=null,
            float verge=0,RoadSound vergeSurface=RoadSound.Asphalt,bool grassShoulder=false,bool engineRunning=true,float menuMusicVolume=0,float lanePosition=0) {
            ambience.Select(running && !muted ? scene : null);
            SelectTraffic(running && !muted ? traffic : null);
            if(muted) effects.Clear();
            else if(!running) foreach(var effect in effects) if(!effect.InMenu) effect.Releasing=true;
            double targetCabin=running && !muted ? 1 : 0;
            double targetLanePan=running && !muted ? Math.Max(-1,Math.Min(1,lanePosition)) : 0;
            double targetLaneGain=390*SmoothRamp((Math.Abs(targetLanePan)-0.13)/0.87);
            double targetSpeed=running ? Math.Max(0,Math.Min(31,velocity)) : 0;
            double targetThrottle=gas && running ? Math.Max(0.58,Math.Min(1.32,1+grade*4)) : 0;
            double targetSpeech=speaking ? 0.33 : 1;
            double speechRate=speaking ? 0.003 : 0.00028;
            bool exposed=RoadTags.Elevated(context),tunnel=(context&RoadContext.Tunnel)!=0;
            bool sheltered=(context&RoadContext.Covered)!=0;
            bool embedded=(context&RoadContext.EmbeddedRails)!=0,ford=(context&RoadContext.Ford)!=0;
            for(int i=0;i<output.Length;i+=2) {
                speed+=(targetSpeed-speed)*0.00055;
                cabinLevel+=(targetCabin-cabinLevel)*0.0018;
                throttleLevel+=(targetThrottle-throttleLevel)*(gas ? 0.00020 : 0.00013);
                speechLevel+=(targetSpeech-speechLevel)*speechRate;
                engineLevel+=((engineRunning && running && !muted ? 1 : 0)-engineLevel)*0.002;
                double motor=engineLevel>0.0001 ? Engine()*engineLevel : 0;
                double road=0;
                double rollingRate=0.9+0.15*SmoothRamp(speed/23);
                for(int r=0;r<roads.Length;r++) {
                    roadLevels[r]+=((r==(int)surface ? 1 : 0)-roadLevels[r])*0.00034;
                    if(roadLevels[r]>0.00001)
                        road+=roadLevels[r]*Loop(roads[r],ref roadPositions[r],rollingRate);
                }
                double rolling=road*0.38*Math.Min(1,speed/(speed*0.65+5)),roadAmbience=0;
                roughnessLevel+=(roughness-roughnessLevel)*0.00028;
                filteredRoughness+=(road-filteredRoughness)*0.047;
                rolling+=filteredRoughness*roughnessLevel*SmoothRamp(speed/13)*0.53;
                for(int layer=0;layer<surroundings.Length;layer++) {
                    bool active=layer==0 ? exposed : layer==1 ? tunnel : layer==2 ? embedded : ford;
                    surroundLevel[layer]+=((active ? 1 : 0)-surroundLevel[layer])*0.00016;
                    if(surroundLevel[layer]<0.00001) continue;
                    double gain=layer==1 ? 0.065 : layer==2 ? 0.14 : 0.12;
                    double motion=layer==1 ? Math.Min(1,(speed+2)/11) : Math.Min(1,speed/10);
                    roadAmbience+=surroundLevel[layer]*gain*motion*Loop(surroundings[layer],ref surroundPosition[layer],layer==2 ? 0.83+speed*0.02 : 1);
                }
                double wind=Loop(cabinWind,ref windPosition,1)*0.29*SmoothRamp((speed-11)/18)
                    *(1-0.66*surroundLevel[1]);
                filteredWind+=(wind-filteredWind)*0.22;
                double dry=motor+rolling;
                double reflected=reflections[reflectionIndex];
                reflections[reflectionIndex]=dry;
                if(++reflectionIndex==reflections.Length) reflectionIndex=0;
                coveredLevel+=((sheltered ? 1 : 0)-coveredLevel)*0.00016;
                double enclosure=surroundLevel[1]*0.24+coveredLevel*0.05;
                double cabin=(dry+roadAmbience+filteredWind)*cabinLevel*speechLevel;
                filteredCabin+=(cabin-filteredCabin)*0.22;
                double echo=reflected*enclosure*cabinLevel*speechLevel;
                trainLevel+=(train-trainLevel)*0.00014;
                double rail=Loop(passingTrain,ref trainPosition,1)*trainLevel*cabinLevel*speechLevel*0.68;
                double left=filteredCabin+echo+rail,right=filteredCabin+echo*0.84+rail*0.84;
                vergePan+=(verge-vergePan)*0.00088;
                double vergeNoise=0;
                for(int r=0;r<roads.Length;r++) {
                    double target=r==(int)vergeSurface ? Math.Abs(verge) : 0;
                    vergeLevels[r]+=(target-vergeLevels[r])*0.00086;
                    if(vergeLevels[r]>0.00005) vergeNoise+=Loop(roads[r],ref vergePosition[r],rollingRate)*vergeLevels[r];
                }
                vergeGrass+=((grassShoulder ? Math.Abs(verge) : 0)-vergeGrass)*0.00062;
                if(vergeGrass>0.00008) {
                    double brush=Loop(grassRoll,ref vergeGrassPosition,0.78+speed*0.024);
                    vergeNoise=vergeNoise*(1-0.56*vergeGrass)+brush*vergeGrass*0.78;
                }
                vergeNoise*=SmoothRamp(speed/8)*speechLevel*cabinLevel*0.72;
                left+=vergeNoise*(vergePan>0 ? 0.22 : 1);
                right+=vergeNoise*(vergePan<0 ? 0.22 : 1);
                lanePan+=(targetLanePan-lanePan)*0.0026;
                laneGain+=(targetLaneGain-laneGain)*0.0012;
                if(laneGain>0.1) {
                    lanePhase+=510.0/Rate;
                    if(lanePhase>=1) lanePhase-=1;
                    double tone=Math.Sin(2*Math.PI*lanePhase)*laneGain*speechLevel*cabinLevel;
                    left+=tone*(1-Math.Max(0,lanePan));
                    right+=tone*(1+Math.Min(0,lanePan));
                }
                lineLevel+=(laneLine-lineLevel)*0.0011;
                slipLevel+=(tireSlip-slipLevel)*0.00072;
                shoulderLevel+=(shoulder-shoulderLevel)*0.00072;
                tireTexture+=(road-tireTexture)*0.102;
                double noise=(road-tireTexture)*SmoothRamp(speed/10)*cabinLevel*speechLevel;
                double slide=noise*slipLevel*0.79;
                left+=slide+(lineLevel<0 ? -noise*lineLevel*0.37 : 0);
                right+=slide+(lineLevel>0 ? noise*lineLevel*0.37 : 0);
                left+=shoulderLevel<0 ? -noise*shoulderLevel*0.68 : 0;
                right+=shoulderLevel>0 ? noise*shoulderLevel*0.68 : 0;
                ambience.Add(ref left,ref right,speechLevel,1-0.77*surroundLevel[1]-0.18*coveredLevel);
                AddTraffic(ref left,ref right);
                for(int j=effects.Count-1;j>=0;j--) {
                    var effect=effects[j];
                    if(effect.Position<0) {
                        if(effect.Releasing) effects.RemoveAt(j);
                        else effect.Position++;
                        continue;
                    }
                    int sample=(int)effect.Position;
                    int after=Math.Min(sample+1,effect.Samples.Length-1);
                    double value=effect.Samples[sample]+(effect.Samples[after]-effect.Samples[sample])*(effect.Position-sample);
                    effect.Position+=effect.Step;
                    if(effect.Releasing) effect.Envelope=Math.Max(0,effect.Envelope-0.005);
                    value*=effect.Gain*effect.Envelope*(effect.Infrastructure ? 0.24+0.76*speechLevel : speaking ? 0.73 : 1);
                    left+=value*(effect.Pan>0 ? 1-effect.Pan : 1);
                    right+=value*(effect.Pan<0 ? 1+effect.Pan : 1);
                    if(effect.Position>=effect.Samples.Length || effect.Envelope<=0) effects.RemoveAt(j);
                }
                musicLevel+=(menuMusicVolume-musicLevel)*0.0008;
                double musicLeft=0,musicRight=0;
                if(menuMusic.Length>0 && musicLevel>0.00005) {
                    double gain=musicLevel*(0.28+0.72*speechLevel);
                    musicLeft=menuMusic[musicSample++]*gain;
                    musicRight=menuMusic[musicSample++]*gain;
                    if(musicSample>=menuMusic.Length) musicSample=0;
                }
                output[i]=Limit((muted ? 0 : left*volume)+musicLeft);
                output[i+1]=Limit((muted ? 0 : right*volume)+musicRight);
            }
        }
        static short Limit(double sample) { return (short)Math.Max(short.MinValue,Math.Min(short.MaxValue,sample)); }
    }

    sealed class DrivingSound : IDisposable {
        [StructLayout(LayoutKind.Sequential, Pack=2)]
        struct Format {
            public ushort Type, Channels;
            public uint Rate, BytesPerSecond;
            public ushort Block, Bits, Extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Header {
            public IntPtr Data;
            public uint Length, Recorded;
            public UIntPtr User;
            public uint Flags, Loops;
            public IntPtr Next;
            public UIntPtr Reserved;
        }
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr device,uint id,ref Format format,IntPtr callback,IntPtr instance,uint flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr device);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr device);

        sealed class Buffer : IDisposable {
            public readonly short[] Samples=new short[1024];
            public readonly IntPtr Native=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Header)));
            readonly GCHandle pinned;
            public bool Prepared, Submitted;
            public Buffer() {
                pinned=GCHandle.Alloc(Samples,GCHandleType.Pinned);
                Marshal.StructureToPtr(new Header { Data=pinned.AddrOfPinnedObject(),Length=(uint)(Samples.Length*2) },Native,false);
            }
            public void Dispose() { Marshal.FreeHGlobal(Native); pinned.Free(); }
        }

        readonly Thread worker;
        readonly string folder;
        readonly ConcurrentQueue<Tuple<Cue,float,bool,int>> pending=new ConcurrentQueue<Tuple<Cue,float,bool,int>>();
        readonly ConcurrentQueue<Tuple<RoadContact,bool>> contacts=new ConcurrentQueue<Tuple<RoadContact,bool>>();
        volatile bool stop;
        long speakingUntil;
        public volatile bool Running, Muted, Throttle, EngineRunning, MenuMusic;
        public volatile float MusicVolume;
        public volatile float Speed, Volume = 0.70f, Roughness, Grade, Train, LaneLine, TireSlip, Shoulder, LanePosition;
        public volatile RoadSound Surface;
        public volatile RoadSound VergeSurface;
        public volatile float Verge;
        public volatile bool GrassShoulder;
        public volatile RoadContext Context;
        public volatile EnvironmentFrame Environment;
        public volatile TrafficVoice[] Traffic;
        public DrivingSound() {
            folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Audio");
            worker=new Thread(Run) { IsBackground=true };
            worker.Start();
        }
        public void Play(Cue cue,float pan=0,bool preview=false,int delayMs=0) {
            if(!Muted && pending.Count<16) pending.Enqueue(Tuple.Create(cue,pan,preview,delayMs));
        }
        public void Play(RoadContact contact,bool preview=false) {
            if(!Muted && contacts.Count<20) contacts.Enqueue(Tuple.Create(contact,preview));
        }
        public void Duck(int milliseconds) {
            Interlocked.Exchange(ref speakingUntil,DateTime.UtcNow.Ticks+milliseconds*TimeSpan.TicksPerMillisecond);
        }
        public void Dispose() { stop=true; worker.Join(500); }
        void Run() {
            var mix = new AudioMix(folder);
            const int rate=AudioMix.Rate;
            var fmt=new Format { Type=1, Channels=2, Rate=rate, BytesPerSecond=rate*4, Block=4, Bits=16 };
            IntPtr device;
            if (waveOutOpen(out device,uint.MaxValue,ref fmt,IntPtr.Zero,IntPtr.Zero,0)!=0) return;
            int size=Marshal.SizeOf(typeof(Header));
            int flagsOffset=(int)Marshal.OffsetOf(typeof(Header),"Flags");
            var buffers=new[] { new Buffer(), new Buffer(), new Buffer(), new Buffer() };
            try {
                foreach(var buffer in buffers) {
                    if(waveOutPrepareHeader(device,buffer.Native,size)!=0) return;
                    buffer.Prepared=true;
                }
                int index=0;
                while(!stop) {
                    var buffer=buffers[index];
                    if(buffer.Submitted && (Marshal.ReadInt32(buffer.Native,flagsOffset)&1)==0) {
                        Thread.Sleep(2);
                        continue;
                    }
                    Tuple<Cue,float,bool,int> cue;
                    while(pending.TryDequeue(out cue)) mix.Play(cue.Item1,cue.Item2,cue.Item3,cue.Item4);
                    Tuple<RoadContact,bool> contact;
                    while(contacts.TryDequeue(out contact)) if((Running || contact.Item2) && !Muted) mix.Play(contact.Item1,contact.Item2);
                    bool speaking=DateTime.UtcNow.Ticks<Interlocked.Read(ref speakingUntil);
                    mix.Render(buffer.Samples,Running,Muted,speaking,Surface,Speed,Throttle,Volume,Context,Environment,
                        Roughness,Grade,Train,LaneLine,TireSlip,Shoulder,Traffic,Verge,VergeSurface,GrassShoulder,EngineRunning,MenuMusic ? MusicVolume : 0,LanePosition);
                    if(waveOutWrite(device,buffer.Native,size)!=0) return;
                    buffer.Submitted=true;
                    index=(index+1)%buffers.Length;
                }
            } finally {
                waveOutReset(device);
                foreach(var buffer in buffers) {
                    if(buffer.Prepared) waveOutUnprepareHeader(device,buffer.Native,size);
                    buffer.Dispose();
                }
                waveOutClose(device);
            }
        }
    }
}






