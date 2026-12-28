using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace AudioDrive {
    enum RoadSound { Asphalt, Gravel, Dirt, Paving, Metal, Wet, Snow, Concrete }
    enum IndoorSound { None, Home, Garage, Cafe, Shop, Bank }
    enum Cue { Menu, Horn, TurnLeft, TurnRight, Gear, Junction, Landmark, RoadEnd, Edge, SpeedWarning, LaneChange,
        ControlWait, ControlClear, RailBell, Curve, MenuMove,
        DividerContact, GateOpen, SignalRed, SignalYellow, SignalGreen,
        CrossingAhead, CrossingWait, CrossingClear, SpeedLimitChange, SteeringRejected, JunctionSide, JunctionBoth, EngineStart, EngineStop, UpdateFound, AreaChanged,
        BeltFastened, BeltReleased, BeltWarning, LaneAdded, LaneAddedBoth, NewMail, PhoneMove, PhoneSelect, PhoneSearch, Narrowing, AlarmClock, RadarDetector,
        StarterFailed, Handbrake, CarDoorOpen, CarDoorClose, Boot, FuelFill, Hunger, Yawn, Eat, Drink, ItemMove, Cash, MoneyReceived,
        OrderFound, OrderAccept, OrderCancel, OrderComplete, RankUp, AppInstalled, HomeDoor, GarageDoor, Wash, Wipe, Coffee, ShopDoor, Stamp, GateClose, Atm, BootClose, PhoneRing, TransitOpen, TransitClose, RailClose, Board,
        BusOn, TaxiOn, TrolleyOn, TramOn, MetroOn, LightOn, MonoOn, MetroOff, MetroHorn, MetroRelease, MetroExit, MetroBoard, MetroOpen, MetroClose, BusOff, TrolleyOff, TramOff, DieselOff, PowerOff, AirBrake, RailBrake, RailOpen, Traction, WindowOpen, WindowClose, TramOpen, TramClose, TramBell }

    sealed class AudioMix {
        public const int Rate = 22050;
        sealed class Effect {
            public short[] Samples;
            public int Channels=1,DelayFrames;
            public double Position,Step=1,Envelope=1;
            public float Pan, Gain;
            public bool BusStart,TrolleyStart,Starting,Priority,InMenu,Infrastructure,Releasing,Preview,Repeating,Action;
        }
        readonly short[] grassRoll,ferryEngine,ferryWater;
        double ferryEnginePosition,ferryWaterPosition,ferryLevel;
        readonly double[] vergePosition=new double[(int)RoadSound.Concrete+1],vergeLevels=new double[(int)RoadSound.Concrete+1];
        double vergePan,vergeGrass,vergeGrassPosition;
        readonly short[] engineIdle, enginePull, engineRoll, cabinWind, passingTrain;
        readonly AmbientAudio ambience;
        readonly short[][] roads;
        readonly short[] wiper;
        double wiperPosition,wiperLevel;
        readonly short[][] indoorBeds;
        readonly double[] indoorPositions=new double[6],indoorLevels=new double[6];
        readonly short[] gravelTexture,roughRoad;
        double gravelTexturePosition,roughRoadPosition;
        readonly Dictionary<Cue,short[]> clips;
        readonly Dictionary<RoadImpact,short[]> impactClips;
        readonly Dictionary<RoadImpact,short[]> alternateImpacts;
        readonly Random impactVariation=new Random();
        short[] lastBump;
        readonly short[][] surroundings;
        readonly short[] bridgeRight;
        double bridgeRightPosition;
        readonly double[] surroundPosition=new double[5],surroundLevel=new double[5];
        readonly double[] reflections=new double[1633];
        int reflectionIndex;
        readonly List<Effect> effects = new List<Effect>();
        Effect roadWarning;
        Cue? roadWarningCue;
        readonly double[] roadPositions = new double[(int)RoadSound.Concrete+1], roadLevels = new double[(int)RoadSound.Concrete+1];
        double idlePosition, pullPosition, rollPosition, windPosition, filteredWind,idlePhase;
        double trainPosition,trainLevel,roughnessLevel,filteredRoughness;
        double lineLevel,slipLevel,shoulderLevel,tireTexture;
        double lanePan,laneGain,lanePhase;
        readonly short[] menuMusic;
        int musicSample;
        double musicLevel;
        double speed, engineLevel, cabinLevel, speechLevel = 1, throttleLevel, filteredCabin, coveredLevel;

        readonly short[][] fleet=new short[9][];
        internal int Vehicle;
        internal bool HasWindows,WindowsOpen;
        double outsideLevel=1,outsideLeft,outsideRight;
        internal float Motion,Beacon,BeaconDistance;
        int beaconFrame;
        double beaconTone;
        internal static double BeaconSide(double distanceInZones) {
            return .48+.52/Math.Sqrt(1+distanceInZones*distanceInZones*.16);
        }
        void MixBeacon(ref double left,ref double right) {
            if(Beacon==0) {beaconFrame=0;return;}
            var samples=clips[Cue.RadarDetector];
            double d=BeaconDistance,side=BeaconSide(d);
            int interval=(int)(Rate*(.19+.64*Math.Min(1,Math.Abs(d)/18)));
            int frame=beaconFrame++;
            if(beaconFrame>=interval)beaconFrame=0;
            int far=frame-1-(int)(side*13);
            if(frame>=samples.Length)return;
            double near=samples[frame];
            beaconTone+=(near-beaconTone)*(d< -1?.22:1);
            double opposite=far<0?0:samples[far]*(1-side);
            left+=.23*(Beacon<0?beaconTone:opposite);
            right+=.23*(Beacon>0?beaconTone:opposite);
        }
        readonly short[] trolleyFan,trolleyRegen,tramFan;
        double tramFanPos,tramFanGain;
        internal float TrolleyAcceleration;
        double trolleySpeed,trolleyDrive,trolleyBrake,trolleyRegenPos,trolleyRoadPos,trolleyWindPos;

        // Crossfade overlapping slices of the recorded run at the current speed.
        int tramPhase,tramOld,tramNew;
        double tramGain;
        readonly short[][] tramJoints=new short[3][];
        readonly double[] tramPositions=new double[3],tramRates=new double[3],tramLevels=new double[3];
        readonly int[] tramOrder={1,0,2,0,1,2,0,2,1,0,2};
        readonly double[] tramStrength={1,.85,.82,1,.95,.86,1,.94,.8,.94,.82,1,.87};
        double tramMetres;
        internal int TramJointCount { get; private set; }
        double TramJoints() {
            // Integrate at audible speed, keeping the original pair of axle impacts intact.
            tramMetres+=Math.Max(0,Motion)/Rate;
            if(tramMetres>=6) {
                tramMetres-=6;
                int index=tramOrder[TramJointCount%tramOrder.Length];
                tramPositions[index]=0;
                tramRates[index]=Math.Max(.92,Math.Min(1.19,Motion/7.5));
                tramLevels[index]=.022*tramStrength[TramJointCount%tramStrength.Length]*SmoothRamp(Motion/2);
                TramJointCount++;
            }
            double sum=0;
            for(int i=0;i<tramJoints.Length;i++) {
                if(tramLevels[i]==0)continue;
                short[] clip=tramJoints[i];
                double p=tramPositions[i];
                int j=(int)p;
                if(j+1>=clip.Length) { tramLevels[i]=0;continue; }
                if(Motion<=0)tramLevels[i]*=.994;
                sum+=(clip[j]+(clip[j+1]-clip[j])*(p-j))*tramLevels[i];
                tramPositions[i]+=tramRates[i];
            }
            return sum;
        }
        readonly short[] tramCurveClip;
        internal float TramCurve;
        double tramCurvePosition,tramCurveGain;
        double TramCurveSample() {
            double target=.033*TramCurve*SmoothRamp(Motion/5);
            tramCurveGain+=(target-tramCurveGain)/(.07*Rate);
            if(tramCurveGain<.00001 && target==0) {
                tramCurvePosition=0;
                return 0;
            }
            return RoadLoop(tramCurveClip,ref tramCurvePosition,1)*tramCurveGain;
        }
        double TramSample() {
            const int hop=Rate/3;
            short[] run=fleet[3];
            if(run.Length<2*hop)return 0;
            bool brake=TrolleyAcceleration<-.4;
            double speed=Math.Min(1,Math.Max(0,Motion/14.0));
            if(tramPhase==0) {
                tramOld=tramNew+hop;
                double seconds=brake ? 12.8-6.2*speed : 4.85*speed;
                tramNew=Math.Min(run.Length-2*hop,(int)(seconds*Rate));
            }
            double fade=SmoothRamp((double)tramPhase/hop);
            double sample=run[tramOld+tramPhase]*(1-fade)+run[tramNew+tramPhase]*fade;
            if(++tramPhase==hop)tramPhase=0;
            double target=SmoothRamp(speed*9)*(brake ? .25 : TrolleyAcceleration>.05 ? .33 : .145);
            tramGain+=(target-tramGain)/(.075*Rate);
            return sample*tramGain+TramJoints()+TramCurveSample();
        }
        double TrolleySample(double speed,double rolling) {
            if(speed==0 && trolleySpeed<.00001) {
                trolleySpeed=trolleyDrive=trolleyBrake=0;
                return 0;
            }
            trolleySpeed+=(speed-trolleySpeed)*.001;
            double rate=.42+.62*trolleySpeed;
            double motor=RoadLoop(fleet[2],ref fleetPos,rate);
            double regen=RoadLoop(trolleyRegen,ref trolleyRegenPos,rate*1.08);
            double road=RoadLoop(roads[0],ref trolleyRoadPos,.72+.45*trolleySpeed);
            double wind=RoadLoop(cabinWind,ref trolleyWindPos,.9+.14*trolleySpeed);
            // Coasting decelerates at 0.18 m/s². Only stronger braking adds regeneration.
            double load=speed==0 || TrolleyAcceleration<-.05 ? 0 : TrolleyAcceleration>.05 ? 1 : .35;
            trolleyDrive+=(load-trolleyDrive)/(.16*Rate);
            trolleyBrake+=((speed>0 && TrolleyAcceleration<-.4 ? 1 : 0)-trolleyBrake)/(.18*Rate);
            return .115*rolling*road+.075*trolleySpeed*trolleySpeed*wind+
                Math.Min(1,trolleySpeed*8)*((.04+.16*trolleyDrive)*motor+.12*trolleyBrake*regen);
        }
        double trolleyFanPos,trolleyFanGain;
        double fleetPos,idlePos,inverterPos,busIdlePos,busIdleGain;
        internal float BusThrottle;
        internal double BusRate=1;
        double busLoad,busLow,busBody,busRoadPos,busWindPos,busRumble;
        readonly double[] busDelay=new double[Rate*14/1000];
        int busTap;

        void MixBus(double ready,double speed,double rolling,double speech,ref double left,ref double right) {
            busIdleGain+=(ready-busIdleGain)*.0015;
            if(busIdleGain<.00001 && ready==0) {
                busLoad=busLow=busBody=busRumble=0;
                BusRate=1;
                return;
            }
            busLoad+=((ready>0 ? BusThrottle : 0)-busLoad)/(.28*Rate);
            BusRate+=(1+.35*speed+.23*busLoad-BusRate)/(.46*Rate);
            double x=RoadLoop(fleet[0],ref busIdlePos,BusRate);
            busLow+=.0455*(x-busLow);
            busBody+=.199*(x-busBody);
            double engine=(.68*x+.32*busBody+busLoad*(.29*busLow+.11*(x-busBody)))
                *(.76+.32*busLoad+.09*speed);
            double road=0,wind=0;
            if(speed>0) {
                road=RoadLoop(roads[0],ref busRoadPos,.72+.45*speed);
                wind=RoadLoop(cabinWind,ref busWindPos,.88+.17*speed);
            }
            busRumble+=.0357*(road-busRumble);
            double delayed=busDelay[busTap];
            busDelay[busTap]=wind;
            if(++busTap==busDelay.Length)busTap=0;
            // Match the relative RMS levels of the approved cabin recording.
            double gain=.237*busIdleGain*speech;
            double mono=engine+1.33*(.37*road+.13*busRumble)*rolling;
            double air=.28*speed*speed;
            left+=gain*(mono+air*wind);
            right+=gain*(mono+air*(.45*wind+.55*delayed));
        }
        readonly short[] metroFan,metroCompressor;
        double fanPosition;
        int compressorWait,compressorPosition;
        readonly short[] metroDrive,metroBrake,metroJoint,metroTunnel,metroPlatform,metroPassing;
        internal float MetroStation;
        internal bool MetroDoors;
        internal int MetroPassingSide;
        double tunnelPos,platformPos,tunnelGain,platformGain,passingGain;
        int passingIndex,passingWait,passingSide;

        void MetroSurroundings(bool underground,double speechLevel,ref double left,ref double right) {
            double moving=Math.Min(1,Motion/15);
            double tunnel=underground?(1-MetroStation)*moving*.22:0;
            double platform=underground?MetroStation*(MetroDoors?.23:.11):0;
            tunnelGain+=(tunnel-tunnelGain)*.00012;
            platformGain+=(platform-platformGain)*.00012;
            double bed=RoadLoop(metroTunnel,ref tunnelPos,.92+.08*moving)*tunnelGain
                +RoadLoop(metroPlatform,ref platformPos,1)*platformGain;
            left+=bed*speechLevel;
            right+=bed*speechLevel;

            bool eligible=underground && MetroPassingSide!=0 && MetroStation==0 && Motion>5;
            if(passingIndex>=metroPassing.Length) {
                if(!eligible || --passingWait>0)return;
                passingSide=MetroPassingSide;
                passingIndex=0;
                passingWait=Rate*impactVariation.Next(45,121);
            }
            bool audible=eligible && passingSide==MetroPassingSide;
            passingGain+=((audible?.45:0)-passingGain)*.0006;
            double train=metroPassing[passingIndex++]*passingGain*speechLevel;
            left+=train*(passingSide<0?1:.3);
            right+=train*(passingSide>0?1:.3);
            if(!audible && passingGain<.001)passingIndex=metroPassing.Length;
        }
        internal float MetroAcceleration,MetroDistance;
        double drivePosition,brakePosition,driveGain,brakeGain,rollingGain;
        int lastJoint=-1,jointPosition;

        double MetroSample() {
            double speed=Math.Min(1,Motion/22.2);
            double moving=Math.Min(1,Motion/2);
            double rate=.78+.36*speed;
            driveGain+=((MetroAcceleration>.05?moving:0)-driveGain)*.00025;
            brakeGain+=((MetroAcceleration<-.4?moving:0)-brakeGain)*.00035;
            rollingGain+=(moving-rollingGain)*.0004;
            double result=RoadLoop(fleet[8],ref inverterPos,1)*(.095-.07*moving);
            result+=RoadLoop(metroFan,ref fanPosition,1)*.06;
            if(compressorWait>0)compressorWait--;
            else {
                result+=metroCompressor[compressorPosition++]*.11;
                if(compressorPosition==metroCompressor.Length) {
                    compressorPosition=0;
                    compressorWait=Rate*impactVariation.Next(55,101);
                }
            }
            result+=RoadLoop(fleet[4],ref fleetPos,rate)*rollingGain*(.21+.18*speed)*(1-.65*brakeGain);
            if(driveGain>.001)result+=RoadLoop(metroDrive,ref drivePosition,.85+.25*speed)*driveGain*.32;
            else drivePosition=0;
            if(brakeGain>.001) {
                result+=RoadLoop(metroBrake,ref brakePosition,1)*brakeGain*.39;
            } else brakePosition=(1-speed)*metroBrake.Length*.88;

            // Skip intervening joints during fast-forward while a previous strike is audible.
            int joint=(int)(MetroDistance/50);
            if(lastJoint>=0 && joint>lastJoint && Motion>0 && jointPosition>=metroJoint.Length)
                jointPosition=0;
            lastJoint=joint;
            if(jointPosition<metroJoint.Length)
                result+=metroJoint[jointPosition++]*rollingGain*.23;
            return result;
        }
        int previousVehicle;
        public AudioMix(string folder) {
            var names=new[]{"bus-idle","taxi","trolley","tram","metro","light","mono","idle","inverter"};
            for(int j=0;j<names.Length;j++)fleet[j]=ReadWave(folder,"transit-"+names[j]);
            ambience=new AmbientAudio(folder);
            trolleyRegen=ReadWave(folder,"transit-trolley-regen");
            trolleyFan=ReadWave(folder,"transit-trolley-fan");
            tramCurveClip=ReadWave(folder,"transit-tram-curve");
            tramFan=ReadWave(folder,"transit-tram-fan");
            for(int i=0;i<tramJoints.Length;i++)tramJoints[i]=ReadWave(folder,"transit-tram-joint"+i);
            metroFan=ReadWave(folder,"transit-metro-fan");
            metroCompressor=ReadWave(folder,"transit-metro-compressor");
            metroTunnel=ReadWave(folder,"transit-metro-tunnel");
            metroPlatform=ReadWave(folder,"transit-metro-platform");
            metroPassing=ReadWave(folder,"transit-metro-passing");
            metroDrive=ReadWave(folder,"transit-metro-drive");
            metroBrake=ReadWave(folder,"transit-metro-brake");
            metroJoint=ReadWave(folder,"transit-metro-joint");
            menuMusic=ReadWave(folder,"menu-music",2,900);
            engineIdle = ReadWave(folder,"engine-idle");
            enginePull = ReadWave(folder,"engine-pull");
            engineRoll = ReadWave(folder,"engine-roll");
            cabinWind = ReadWave(folder,"cabin-wind");
            passingTrain=ReadWave(folder,"passing-train");
            grassRoll=ReadWave(folder,"shoulder-grass");
            ferryEngine=ReadWave(folder,"ferry-engine"); ferryWater=ReadWave(folder,"ferry-water");
            roads = new[] { ReadWave(folder,"asphalt"), ReadWave(folder,"gravel"), ReadWave(folder,"dirt"), ReadWave(folder,"paving"),
                ReadWave(folder,"metal-road"),ReadWave(folder,"wet-road"),ReadWave(folder,"snow-road"),ReadWave(folder,"concrete-road") };
            wiper=ReadWave(folder,"wiper");
            indoorBeds=new[] { new short[0],ReadWave(folder,"home-room"),ReadWave(folder,"home-room"),
                ReadWave(folder,"indoor-cafe"),ReadWave(folder,"indoor-shop"),ReadWave(folder,"home-room") };
            gravelTexture=ReadWave(folder,"gravel-texture");
            roughRoad=ReadWave(folder,"rough-road");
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
            alternateImpacts=new Dictionary<RoadImpact,short[]> {
                {RoadImpact.SpeedBump,ReadWave(folder,"speed-bump-alt")},
                {RoadImpact.Railway,ReadWave(folder,"rail-crossing-alt")}
            };
            var bridgeStereo=ReadWave(folder,"bridge-air",2);
            var bridgeLeft=new short[bridgeStereo.Length/2];
            bridgeRight=new short[bridgeLeft.Length];
            for(int i=0;i<bridgeLeft.Length;i++) { bridgeLeft[i]=bridgeStereo[i*2]; bridgeRight[i]=bridgeStereo[i*2+1]; }
            surroundings=new[] {bridgeLeft.Length>0 ? bridgeLeft : ReadWave(folder,"bridge-air"),ReadWave(folder,"tunnel-bed"),
                ReadWave(folder,"embedded-rails"),ReadWave(folder,"ford-bed"),ReadWave(folder,"parking-bed")};
            var turnTone = MakeCue(480,560);
            var junction=ReadWave(folder,"junction");
            clips = new Dictionary<Cue,short[]> {
                {Cue.Menu,ReadWave(folder,"menu")}, {Cue.MenuMove,ReadWave(folder,"menu-move")},
                {Cue.Horn,ReadWave(folder,"horn")}, {Cue.TurnLeft,turnTone}, {Cue.TurnRight,turnTone},
                {Cue.Gear,ReadWave(folder,"gear")},
                {Cue.Junction,junction}, {Cue.JunctionSide,junction}, {Cue.JunctionBoth,RightThenLeft(junction)},
                {Cue.Landmark,MakeCue(800,1050)},
                {Cue.RoadEnd,MakeCue(410,285,205)}, {Cue.Edge,MakeCue(240,260)},
                {Cue.SpeedWarning,MakeCue(880,880,650)}, {Cue.SpeedLimitChange,MakeCue(580,580)}, {Cue.LaneChange,ReadWave(folder,"lane-crossing")},
                {Cue.ControlWait,MakeCue(392,294)}, {Cue.ControlClear,MakeCue(523,698)}, {Cue.RailBell,ReadWave(folder,"rail-bell")},
                {Cue.SignalRed,ReadWave(folder,"signal-red")}, {Cue.SignalYellow,MakeCue(540,440,540)}, {Cue.SignalGreen,MakeCue(435,625)},
                {Cue.CrossingAhead,MakeCue(1150,1150)}, {Cue.CrossingWait,ReadWave(folder,"crossing-wait")},
                {Cue.CrossingClear,MakeCue(925)},
                {Cue.Curve,MakeCue(560,420)},

                {Cue.DividerContact,ReadWave(folder,"divider-contact")}, {Cue.GateOpen,ReadWave(folder,"gate-open")},
                {Cue.SteeringRejected,ReadWave(folder,"steering-rejected")},
                {Cue.EngineStart,ReadWave(folder,"engine-start")}, {Cue.EngineStop,ReadWave(folder,"engine-stop")},
                {Cue.UpdateFound,ReadWave(folder,"update-found",2)}, {Cue.AreaChanged,ReadWave(folder,"area-changed")},
                {Cue.BeltFastened,ReadWave(folder,"belt-fastened")}, {Cue.BeltReleased,ReadWave(folder,"belt-released")},
                {Cue.BeltWarning,ReadWave(folder,"belt-warning")}, {Cue.LaneAdded,ReadWave(folder,"lane-added")},
                {Cue.LaneAddedBoth,RightThenLeft(ReadWave(folder,"lane-added"))},
                {Cue.NewMail,ReadWave(folder,"new-mail")}, {Cue.PhoneMove,ReadWave(folder,"phone-move")},
                {Cue.PhoneSelect,ReadWave(folder,"phone-select")}, {Cue.PhoneSearch,ReadWave(folder,"phone-search")},
                {Cue.Narrowing,ReadWave(folder,"road-narrowing")}, {Cue.AlarmClock,ReadWave(folder,"alarm-clock")}, {Cue.RadarDetector,ReadWave(folder,"radar-beep")},
                {Cue.StarterFailed,ReadWave(folder,"starter-failed")}, {Cue.Handbrake,ReadWave(folder,"handbrake")},
                {Cue.CarDoorOpen,ReadWave(folder,"car-door-open")}, {Cue.CarDoorClose,ReadWave(folder,"car-door-close")}, {Cue.Boot,ReadWave(folder,"boot")},
                {Cue.FuelFill,ReadWave(folder,"poi-fuel")}, {Cue.Hunger,ReadWave(folder,"hunger")}, {Cue.Yawn,ReadWave(folder,"yawn")},
                {Cue.Eat,ReadWave(folder,"eat")}, {Cue.Drink,ReadWave(folder,"drink")}, {Cue.ItemMove,ReadWave(folder,"item-move")},
                {Cue.Cash,ReadWave(folder,"cash")}, {Cue.MoneyReceived,ReadWave(folder,"money-received")},
                {Cue.OrderFound,ReadWave(folder,"order-found")}, {Cue.OrderAccept,ReadWave(folder,"order-accept")},
                {Cue.OrderCancel,ReadWave(folder,"order-cancel")}, {Cue.OrderComplete,ReadWave(folder,"order-complete")},
                {Cue.RankUp,ReadWave(folder,"rank-up")}, {Cue.AppInstalled,ReadWave(folder,"app-installed")},
                {Cue.HomeDoor,ReadWave(folder,"home-door")}, {Cue.GarageDoor,ReadWave(folder,"garage-door")}, {Cue.Wash,ReadWave(folder,"wash")},
                {Cue.Wipe,ReadWave(folder,"wipe")}, {Cue.Coffee,ReadWave(folder,"coffee")}, {Cue.ShopDoor,ReadWave(folder,"shop-door")},
                {Cue.Stamp,ReadWave(folder,"stamp")}, {Cue.GateClose,ReadWave(folder,"gate-close")}, {Cue.Atm,ReadWave(folder,"poi-atm")},
                {Cue.BusOn,ReadWave(folder,"transit-bus-on")},
                {Cue.TaxiOn,ReadWave(folder,"transit-taxi-on")},
                {Cue.TrolleyOn,ReadWave(folder,"transit-trolley-on")},
                {Cue.TramOn,ReadWave(folder,"transit-tram-on")},
                {Cue.TramOff,ReadWave(folder,"transit-tram-off")},
                {Cue.MetroOn,ReadWave(folder,"transit-metro-on")},
                {Cue.LightOn,ReadWave(folder,"transit-light-on")},
                {Cue.MonoOn,ReadWave(folder,"transit-mono-on")},
                {Cue.BusOff,ReadWave(folder,"transit-bus-off")},
                {Cue.DieselOff,ReadWave(folder,"transit-diesel-off")},
                {Cue.MetroHorn,ReadWave(folder,"transit-metro-horn")},
                {Cue.MetroRelease,ReadWave(folder,"transit-metro-release")},
                {Cue.MetroExit,ReadWave(folder,"transit-metro-exit")},
                {Cue.MetroBoard,ReadWave(folder,"transit-metro-board")},
                {Cue.MetroOff,ReadWave(folder,"transit-metro-off")},
                {Cue.MetroOpen,ReadWave(folder,"transit-metro-open")},
                {Cue.MetroClose,ReadWave(folder,"transit-metro-close")},
                {Cue.TrolleyOff,ReadWave(folder,"transit-trolley-off")},
                {Cue.PowerOff,ReadWave(folder,"transit-power-off")},
                {Cue.AirBrake,ReadWave(folder,"transit-air-brake")},
                {Cue.RailBrake,ReadWave(folder,"transit-rail-brake")},
                {Cue.TramBell,ReadWave(folder,"transit-tram-bell")},
                {Cue.TramOpen,ReadWave(folder,"transit-tram-open")},
                {Cue.TramClose,ReadWave(folder,"transit-tram-close")},
                {Cue.RailOpen,ReadWave(folder,"transit-rail-open")},
                {Cue.Traction,ReadWave(folder,"transit-traction")},
                {Cue.WindowOpen,ReadWave(folder,"window-open")},{Cue.WindowClose,ReadWave(folder,"window-close")},
                {Cue.TransitOpen,ReadWave(folder,"transit-open")},{Cue.TransitClose,ReadWave(folder,"transit-close")},
                {Cue.RailClose,ReadWave(folder,"transit-rail-close")},{Cue.Board,ReadWave(folder,"transit-steps")},
                {Cue.BootClose,ReadWave(folder,"boot-close")}, {Cue.PhoneRing,ReadWave(folder,"phone-ring")}
            };
        }
        internal static RoadSound Classify(string surface) {
            switch(surface) {
                case "gravel": case "fine_gravel": case "pebblestone": case "compacted": return RoadSound.Gravel;
                case "ground": case "dirt": case "earth": case "mud": case "sand":
                case "grass": case "unpaved": case "clay": return RoadSound.Dirt;
                case "paving_stones": case "cobblestone": case "sett":
                case "unhewn_cobblestone": return RoadSound.Paving;
                case "concrete:plates": return RoadSound.Concrete;
                case "metal": case "metal_grid": return RoadSound.Metal;
                case "wet": case "wet_asphalt": return RoadSound.Wet;
                case "snow": case "ice": return RoadSound.Snow;
                default: return RoadSound.Asphalt;
            }
        }
        internal static short[] ReadWave(string folder,string name,int channelCount=1,int secondsLimit=30) {
            var archive=AudioArchive.Open(folder);
            if(archive!=null) return archive.Read(name,channelCount,secondsLimit);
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
        static short[] RightThenLeft(short[] mono) {
            if(mono.Length==0) return mono;
            int leftStart=mono.Length+Rate*30/1000;
            var stereo=new short[(leftStart+mono.Length)*2];
            for(int i=0;i<mono.Length;i++) {
                stereo[i*2+1]=mono[i];
                stereo[(leftStart+i)*2]=mono[i];
            }
            return stereo;
        }
        public void Play(Cue cue,float pan,bool preview=false,int delayMs=0) {
            short[] samples=clips[cue];
            if(samples.Length==0) return;
            if(preview) foreach(var effect in effects) if(effect.Preview) effect.Releasing=true;
            if(effects.Count>=(cue>=Cue.StarterFailed ? 16 : 8) && cue!=Cue.AlarmClock) return;
            // Don't let an acceleration tail overlap the next stop at 5x or 10x speed.
            if(cue==Cue.RailBrake||cue==Cue.RailOpen||cue==Cue.PowerOff||cue==Cue.TramOff||cue==Cue.Traction)
                foreach(var effect in effects)if(effect.Samples==clips[Cue.Traction])effect.Releasing=true;
            if(cue==Cue.TramOpen || cue==Cue.TramClose) {
                foreach(var effect in effects)
                    if(effect.Samples==clips[Cue.TramOpen] || effect.Samples==clips[Cue.TramClose])
                        effect.Releasing=true;
            }
            if(cue==Cue.MetroClose || cue==Cue.MetroOff) {
                foreach(var effect in effects) {
                    if(effect.Samples==clips[Cue.MetroExit] || effect.Samples==clips[Cue.MetroBoard]) {
                        if(effect.DelayFrames>0)effect.Envelope=0;
                        effect.DelayFrames=0;
                        effect.Releasing=true;
                    }
                }
            }
            if(cue==Cue.TrolleyOn)
                foreach(var effect in effects)if(effect.Samples==clips[Cue.TrolleyOff])effect.Releasing=true;
            if(cue==Cue.TramOn)
                foreach(var effect in effects)if(effect.Samples==clips[Cue.TramOff])effect.Releasing=true;
            if(cue==Cue.PowerOff||cue==Cue.TramOff||cue==Cue.TrolleyOff||cue==Cue.MetroOff||cue==Cue.BusOff||cue==Cue.DieselOff)
                foreach(var effect in effects)if(effect.Starting)effect.Releasing=true;
            bool update=cue==Cue.UpdateFound;
            bool phone=cue==Cue.PhoneMove || cue==Cue.PhoneSelect || cue==Cue.PhoneSearch;
            bool action=cue>=Cue.StarterFailed;
            float gain=cue==Cue.TramOpen || cue==Cue.TramClose ? .197f : cue==Cue.AirBrake && Vehicle==3 ? .18f : cue==Cue.MetroBoard || cue==Cue.MetroExit ? .13f : cue==Cue.MetroRelease ? .16f :
                cue==Cue.AlarmClock ? 0.38f : cue==Cue.Narrowing ? 0.20f : phone ? (cue==Cue.PhoneMove ? 0.14f : 0.20f) : update ? 0.20f : cue==Cue.AreaChanged ? 0.32f : cue==Cue.MenuMove ? 0.14f : cue==Cue.Horn || cue==Cue.TramBell || cue==Cue.GateOpen ? 0.27f :
                cue==Cue.LaneChange ||
                cue==Cue.CrossingAhead || cue==Cue.CrossingClear || cue==Cue.SpeedLimitChange || cue==Cue.SteeringRejected ||
                cue==Cue.JunctionSide || cue==Cue.JunctionBoth ? 0.24f : action ? 0.25f : cue==Cue.Gear ? 0.25f : 0.42f;
            effects.Add(new Effect { Samples=samples,BusStart=cue==Cue.BusOn,TrolleyStart=cue==Cue.TrolleyOn,Starting=cue>=Cue.BusOn&&cue<=Cue.MonoOn,Channels=update || cue==Cue.JunctionBoth || cue==Cue.LaneAddedBoth ? 2 : 1,Pan=pan,Gain=gain,
                Priority=cue!=Cue.Gear && cue!=Cue.Landmark && !action,DelayFrames=Math.Max(0,delayMs)*Rate/1000,Preview=preview,Infrastructure=action,Action=action,
                InMenu=preview || action || update || phone || cue==Cue.NewMail || cue==Cue.AlarmClock || cue==Cue.Menu || cue==Cue.MenuMove });
        }
        public void ClearActionSounds() {
            effects.RemoveAll(effect=>effect.Action && effect.DelayFrames>0);
            foreach(var effect in effects) if(effect.Action) effect.Releasing=true;
        }
        public void Play(RoadContact contact,bool preview=false) {
            short[] samples;
            if(!impactClips.TryGetValue(contact.Impact,out samples) || samples.Length==0 || effects.Count>=7) return;
            short[] alternate;
            if(alternateImpacts.TryGetValue(contact.Impact,out alternate) && alternate.Length>0) {
                if(contact.Impact==RoadImpact.SpeedBump && contact.Rear && lastBump!=null) samples=lastBump;
                else if(impactVariation.Next(2)==0) samples=alternate;
                if(contact.Impact==RoadImpact.SpeedBump && !contact.Rear) lastBump=samples;
            }
            if(preview) foreach(var effect in effects) if(effect.Preview) effect.Releasing=true;
            double velocity=Math.Max(0.4,Math.Min(29,contact.Speed));
            double step=0.72+Math.Sqrt(velocity)*0.105;
            if(!preview) step*=0.96+impactVariation.NextDouble()*0.08;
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
        static double FerryLoop(short[] samples,ref double position) {
            if(samples.Length<4410) return Loop(samples,ref position,1);
            const int overlap=2205;
            int index=(int)position;
            double value=samples[index];
            if(index>=samples.Length-overlap) {
                int start=index-(samples.Length-overlap);
                double portion=start/(double)overlap;
                value=value*(1-portion)+samples[start]*portion;
            }
            position=index+1>=samples.Length ? overlap : index+1;
            return value;
        }
        static double RoadLoop(short[] samples,ref double position,double step) {
            const int overlap=2205;
            if(samples.Length<overlap*2) return Loop(samples,ref position,step);
            int index=(int)position;
            double fraction=position-index;
            double value=samples[index]+(samples[Math.Min(index+1,samples.Length-1)]-samples[index])*fraction;
            int start=index-(samples.Length-overlap);
            if(start>=0) {
                double blend=(start+fraction)/overlap;
                double head=samples[start]+(samples[start+1]-samples[start])*fraction;
                value=value*(1-blend)+head*blend;
            }
            position+=step;
            if(position>=samples.Length) position=overlap+position-samples.Length;
            return value;
        }
        void UpdateRoadWarning(Cue? cue) {
            if(roadWarningCue==cue) return;
            if(roadWarning!=null) roadWarning.Releasing=true;
            roadWarningCue=cue;
            roadWarning=null;
            if(!cue.HasValue) return;
            short[] samples=clips[cue.Value];
            if(samples.Length==0) return;
            roadWarning=new Effect { Samples=samples, Gain=0.30f, Priority=true, Repeating=true, Infrastructure=true };
            effects.Add(roadWarning);
        }
        static double SmoothRamp(double value) {
            double t=Math.Max(0,Math.Min(1,value));
            return t*t*(3-2*t);
        }
        double Engine() {
            double moving=SmoothRamp(speed/9);
            double load=throttleLevel*(0.35+0.65*SmoothRamp(speed/4));
            idlePhase+=2*Math.PI*0.37/Rate;
            if(idlePhase>=2*Math.PI) idlePhase-=2*Math.PI;
            double idle=RoadLoop(engineIdle,ref idlePosition,0.99+0.06*load+Math.Sin(idlePhase)*0.014*(1-moving));
            double pull=Loop(enginePull,ref pullPosition,0.89+0.19*SmoothRamp(speed/23)+0.07*load);
            double roll=Loop(engineRoll,ref rollPosition,0.90+0.15*SmoothRamp(speed/25));
            return idle*0.24*(1-moving)*(1-0.55*load)
                +pull*0.38*load+roll*0.26*moving*(1-0.57*load);
        }
        public void Render(short[] output,bool running,bool muted,bool speaking,RoadSound surface,float velocity,bool gas,float volume,
            RoadContext context=RoadContext.Open,EnvironmentFrame scene=null,float roughness=0,float grade=0,float train=0,
            float laneLine=0,float tireSlip=0,float shoulder=0,
            float verge=0,RoadSound vergeSurface=RoadSound.Asphalt,bool grassShoulder=false,bool engineRunning=true,float menuMusicVolume=0,float lanePosition=0,bool suppressMenuMusic=false,
            Cue? warningLoop=null,bool ferry=false,IndoorSound indoor=IndoorSound.None,bool wipers=false) {
            bool serviceRunning=Vehicle==1 || Vehicle==3;
            UpdateRoadWarning((running || serviceRunning) && !muted ? warningLoop : null);
            var outside=(running||Vehicle>0) && !muted && !ferry && (context&RoadContext.Tunnel)==0 ? scene : null;
            ambience.Select(outside);
            ambience.Traffic.Select(outside,Vehicle>0?Motion:velocity,output.Length/2,speaking || effects.Exists(e=>e.Priority && !e.Releasing));
            if(muted) effects.Clear();
            else if(!running && !serviceRunning) foreach(var effect in effects) if(!effect.InMenu) effect.Releasing=true;
            if(suppressMenuMusic) { musicLevel=0; menuMusicVolume=0; }
            double targetCabin=(running || serviceRunning) && !muted && !ferry ? 1 : 0;
            double targetLanePan=running && !muted && !ferry ? Math.Max(-1,Math.Min(1,lanePosition)) : 0;
            double targetLaneGain=390*SmoothRamp((Math.Abs(targetLanePan)-0.13)/0.87);
            double targetSpeed=serviceRunning?Math.Max(0,Motion):running && !ferry ? Math.Max(0,velocity) : 0;
            double targetThrottle=gas && running ? Math.Max(0.58,Math.Min(1.32,1+grade*4)) : 0;
            double targetSpeech=speaking ? 0.33 : 1;
            double speechRate=speaking ? 0.003 : 0.00028;
            bool exposed=RoadTags.Elevated(context),tunnel=(context&RoadContext.Tunnel)!=0;
            bool sheltered=(context&RoadContext.Covered)!=0;
            bool embedded=(context&RoadContext.EmbeddedRails)!=0,ford=(context&RoadContext.Ford)!=0;
            bool parking=(context&RoadContext.ParkingStructure)!=0;
            double roadVehicleSpeed=Vehicle==1 || Vehicle==3?Math.Min(1,Math.Max(0,Motion*.06)):0;
            double roadVehicleRolling=Math.Pow(roadVehicleSpeed,.72);
            for(int i=0;i<output.Length;i+=2) {
                speed+=(targetSpeed-speed)*0.00055;
                cabinLevel+=(targetCabin-cabinLevel)*0.0018;
                throttleLevel+=(targetThrottle-throttleLevel)*(gas ? 0.00020 : 0.00013);
                speechLevel+=(targetSpeech-speechLevel)*speechRate;
                engineLevel+=((engineRunning && running && !muted && !ferry ? 1 : 0)-engineLevel)*0.002;
                double motor=engineLevel>0.0001 ? Engine()*engineLevel : 0;
                double road=0;
                double rollingRate=0.9+0.15*SmoothRamp(speed/23);
                for(int r=0;r<roads.Length;r++) {
                    roadLevels[r]+=((r==(int)surface ? 1 : 0)-roadLevels[r])*0.00034;
                    if(roadLevels[r]>0.00001)
                        road+=roadLevels[r]*RoadLoop(roads[r],ref roadPositions[r],rollingRate);
                }
                if(roadLevels[(int)RoadSound.Gravel]>0.00001)
                    road+=RoadLoop(gravelTexture,ref gravelTexturePosition,rollingRate)*roadLevels[(int)RoadSound.Gravel]*0.22;
                double rolling=road*0.38*Math.Min(1,speed/(speed*0.65+5)),roadAmbience=0,bridgeDifference=0;
                roughnessLevel+=(roughness-roughnessLevel)*0.00028;
                filteredRoughness+=(road-filteredRoughness)*0.047;
                rolling+=filteredRoughness*roughnessLevel*SmoothRamp(speed/13)*0.53;
                if(roughnessLevel>0.00001)
                    rolling+=RoadLoop(roughRoad,ref roughRoadPosition,rollingRate)*roughnessLevel*SmoothRamp(speed/13)*0.14;
                for(int layer=0;layer<surroundings.Length;layer++) {
                    bool active=layer==0 ? exposed : layer==1 ? tunnel : layer==2 ? embedded : layer==3 ? ford : parking;
                    surroundLevel[layer]+=((active ? 1 : 0)-surroundLevel[layer])*0.00016;
                    if(surroundLevel[layer]<0.00001) continue;
                    double gain=layer==1 || layer==4 ? 0.065 : layer==2 ? 0.14 : 0.12;
                    double motion=layer==1 ? Math.Min(1,(speed+2)/11) : Math.Min(1,speed/10);
                    double step=layer==2 ? 0.83+speed*0.02 : layer==0 ? 0.85+0.20*SmoothRamp(speed/25) : 1;
                    double sample=RoadLoop(surroundings[layer],ref surroundPosition[layer],step);
                    if(layer==0 && bridgeRight.Length>0) {
                        double rightSample=RoadLoop(bridgeRight,ref bridgeRightPosition,step);
                        bridgeDifference=(sample-rightSample)*surroundLevel[layer]*gain*motion*0.5;
                        sample=(sample+rightSample)*0.5;
                    }
                    roadAmbience+=surroundLevel[layer]*gain*motion*sample;
                }
                double wind=Loop(cabinWind,ref windPosition,1)*0.29*SmoothRamp((speed-11)/18)
                    *(1-0.66*surroundLevel[1]);
                filteredWind+=(wind-filteredWind)*0.22;
                // Service motors and airflow are mixed separately. Retain the quieter asphalt bed.
                double dry=serviceRunning ? rolling*.42*(1-roadLevels[0]) : motor+rolling;
                double reflected=reflections[reflectionIndex];
                reflections[reflectionIndex]=dry;
                if(++reflectionIndex==reflections.Length) reflectionIndex=0;
                coveredLevel+=((sheltered ? 1 : 0)-coveredLevel)*0.00016;
                double enclosure=surroundLevel[1]*0.24+coveredLevel*0.12+surroundLevel[4]*0.16;
                double cabin=(dry+roadAmbience+(serviceRunning?0:filteredWind))*cabinLevel*speechLevel;
                filteredCabin+=(cabin-filteredCabin)*0.22;
                double echo=reflected*enclosure*cabinLevel*speechLevel;
                trainLevel+=(train-trainLevel)*0.00014;
                double rail=outsideLevel*Loop(passingTrain,ref trainPosition,1)*trainLevel*cabinLevel*speechLevel*0.68;
                double stereoBridge=bridgeDifference*cabinLevel*speechLevel;
                double left=filteredCabin+echo+rail+stereoBridge,right=filteredCabin+echo*0.84+rail*0.84-stereoBridge;
                wiperLevel+=((running && engineRunning && !muted && !ferry && wipers ? 1 : 0)-wiperLevel)*0.0007;
                if(wiperLevel>0.00001) {
                    double sweep=RoadLoop(wiper,ref wiperPosition,1)*wiperLevel*speechLevel*0.16;
                    left+=sweep; right+=sweep*0.92;
                }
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
                ferryLevel+=((running && !muted && ferry ? 1 : 0)-ferryLevel)*0.0007;
                double ship=ferryLevel>0.00001 ? FerryLoop(ferryEngine,ref ferryEnginePosition)*0.42*ferryLevel*speechLevel : 0;
                double wake=ferryLevel>0.00001 ? FerryLoop(ferryWater,ref ferryWaterPosition)*0.24*ferryLevel*speechLevel : 0;
                left+=ship+wake; right+=ship+wake*0.86;
                double streetLeft=0,streetRight=0;
                ambience.Add(ref streetLeft,ref streetRight,speechLevel,1-0.77*surroundLevel[1]-0.18*coveredLevel);
                outsideLevel+=((!HasWindows||WindowsOpen?1:.18)-outsideLevel)*.001;
                double cutoff=.07+.93*outsideLevel;
                outsideLeft+=(streetLeft-outsideLeft)*cutoff;
                outsideRight+=(streetRight-outsideRight)*cutoff;
                left+=outsideLeft*outsideLevel;
                right+=outsideRight*outsideLevel;
                for(int layer=1;layer<indoorBeds.Length;layer++) {
                    double target=!running && !muted && (int)indoor==layer ? 1 : 0;
                    indoorLevels[layer]+=(target-indoorLevels[layer])*0.00022;
                    if(indoorLevels[layer]<0.00001) continue;
                    double room=RoadLoop(indoorBeds[layer],ref indoorPositions[layer],1)*indoorLevels[layer]*0.10*speechLevel;
                    left+=room; right+=room;
                }
                double busReady=1,trolleyReady=1,tramReady=1;
                for(int j=effects.Count-1;j>=0;j--) {
                    var effect=effects[j];
                    if(effect.DelayFrames>0) { effect.DelayFrames--; continue; }
                    int frame=(int)effect.Position;
                    int frames=effect.Samples.Length/effect.Channels;
                    if(effect.TrolleyStart && !effect.Releasing)
                        trolleyReady=Math.Max(0,1-(frames-frame)/(.32*Rate));
                    if(effect.Starting && effect.Samples==clips[Cue.TramOn] && !effect.Releasing)
                        tramReady=Math.Max(0,1-(frames-frame)/(.47*Rate));
                    if(effect.BusStart && !effect.Releasing)
                        busReady=Math.Max(0,1-(frames-frame)/(.20*Rate));
                    int sample=frame*effect.Channels;
                    int after=Math.Min(frame+1,frames-1)*effect.Channels;
                    double fraction=effect.Position-frame;
                    double leftValue=effect.Samples[sample]+(effect.Samples[after]-effect.Samples[sample])*fraction;
                    double rightValue=effect.Channels==1 ? leftValue :
                        effect.Samples[sample+1]+(effect.Samples[after+1]-effect.Samples[sample+1])*fraction;
                    effect.Position+=effect.Step;
                    if(effect.Repeating && effect.Position>=frames) effect.Position=0;
                    if(effect.Releasing) effect.Envelope=Math.Max(0,effect.Envelope-0.005);
                    double gain=effect.Gain*effect.Envelope*(effect.Infrastructure ? 0.24+0.76*speechLevel : speaking ? 0.73 : 1);
                    left+=leftValue*gain*(effect.Pan>0 ? 1-effect.Pan : 1);
                    right+=rightValue*gain*(effect.Pan<0 ? 1+effect.Pan : 1);
                    if(effect.Position>=frames || effect.Envelope<=0) effects.RemoveAt(j);
                }
                MixBeacon(ref left,ref right);
                if(Vehicle==4 || tramFanGain>.00001) {
                    double target=Vehicle==4 ? .095*tramReady : 0;
                    tramFanGain+=(target-tramFanGain)*.00065;
                    double fan=RoadLoop(tramFan,ref tramFanPos,1)*tramFanGain*speechLevel;
                    left+=fan;right+=fan;
                }
                if(Vehicle==3 || trolleyFanGain>.00001) {
                    double target=Vehicle==3 ? .095*trolleyReady : 0;
                    trolleyFanGain+=(target-trolleyFanGain)*.00065;
                    double fan=RoadLoop(trolleyFan,ref trolleyFanPos,1)*trolleyFanGain*speechLevel;
                    left+=fan;right+=fan;
                }
                if(Vehicle==1 || busIdleGain>=.00001)
                    MixBus(Vehicle==1?busReady:0,Vehicle==1?roadVehicleSpeed:0,Vehicle==1?roadVehicleRolling*roadLevels[0]:0,speechLevel,ref left,ref right);
                if(previousVehicle!=Vehicle) {
                    fleetPos=drivePosition=brakePosition=driveGain=brakeGain=rollingGain=0;
                    lastJoint=-1;
                    jointPosition=metroJoint.Length;
                    tunnelGain=platformGain=passingGain=0;
                    passingIndex=metroPassing.Length;
                    compressorPosition=0;
                    if(Vehicle==5)compressorWait=Rate*impactVariation.Next(18,41);
                    if(Vehicle==5 && passingWait<=0)passingWait=Rate*impactVariation.Next(12,36);
                    trolleySpeed=trolleyDrive=trolleyBrake=0;
                    tramPhase=tramNew=0;
                    tramGain=tramMetres=tramCurvePosition=tramCurveGain=0;
                    TramJointCount=0;
                    Array.Clear(tramLevels,0,tramLevels.Length);
                    previousVehicle=Vehicle;
                }
                if(Vehicle==5) {
                    double metro=MetroSample()*speechLevel;
                    MetroSurroundings((context&RoadContext.Tunnel)!=0,speechLevel,ref left,ref right);
                    left+=metro;
                    right+=metro;
                } else if(Vehicle==3) {
                    double traction=TrolleySample(roadVehicleSpeed,roadVehicleRolling*roadLevels[0])*speechLevel;
                    left+=traction;right+=traction;
                } else if(Vehicle==4) {
                    double tram=TramSample()*speechLevel;
                    left+=tram;right+=tram;
                } else if(Vehicle>=2 && Vehicle<=7) {
                    double v=Math.Min(1,Motion/15.0), mix=Math.Min(1,Motion/3.0);
                    double vehicleBed=RoadLoop(fleet[Vehicle-1],ref fleetPos,.78+.36*v)*(.04+.47*mix);

                    if(Vehicle==2)vehicleBed+=RoadLoop(fleet[7],ref idlePos,1)*.27*(1-mix);
                    left+=vehicleBed*speechLevel;right+=vehicleBed*speechLevel;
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

        internal readonly RadioReceiver Radio=new RadioReceiver(AppDomain.CurrentDomain.BaseDirectory);
        readonly Thread worker;
        readonly string folder;
        readonly ConcurrentQueue<Tuple<Cue,float,bool,int>> pending=new ConcurrentQueue<Tuple<Cue,float,bool,int>>();
        readonly ConcurrentQueue<Tuple<RoadContact,bool>> contacts=new ConcurrentQueue<Tuple<RoadContact,bool>>();
        volatile bool stop;
        long speakingUntil;
        internal volatile short[] PassengerAnnouncement;
        short[] currentAnnouncement;
        int announcementFrame;
        volatile int warningLoop=-1;
        int clearActions;
        public volatile int TransitVehicle;
        public volatile bool WindowsOpen,TransitWindows;
        public volatile bool MetroDoors;
        public volatile int MetroPassingSide;
        public volatile float BusThrottle,TrolleyAcceleration;
        public volatile float TramCurve,MetroStation,MetroAcceleration,MetroDistance,TransitSpeed,Beacon,BeaconDistance;
        public volatile bool Running, Muted, Throttle, EngineRunning, MenuMusic, SuppressMenuMusic, Ferry, Wipers;
        public volatile float MusicVolume,MusicScale=1;
        public volatile float Speed, Volume = 0.70f, Roughness, Grade, Train, LaneLine, TireSlip, Shoulder, LanePosition;
        public volatile RoadSound Surface;
        public volatile RoadSound VergeSurface;
        public volatile float Verge;
        public volatile bool GrassShoulder;
        public volatile RoadContext Context;
        public volatile IndoorSound Indoor;
        public volatile EnvironmentFrame Environment;
        public DrivingSound() {
            folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Audio");
            try { File.Delete(Path.Combine(folder,"start.wav")); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            worker=new Thread(Run) { IsBackground=true };
            worker.Start();
        }
        public void Play(Cue cue,float pan=0,bool preview=false,int delayMs=0) {
            if(!Muted && pending.Count<16) pending.Enqueue(Tuple.Create(cue,pan,preview,delayMs));
        }
        public void Play(RoadContact contact,bool preview=false) {
            if(!Muted && contacts.Count<20) contacts.Enqueue(Tuple.Create(contact,preview));
        }
        public void SetRoadWarning(Cue? cue) {
            warningLoop=cue.HasValue ? (int)cue.Value : -1;
        }
        public void EndTripAudio() {
            Radio.ResetPosition(); Indoor=IndoorSound.None; Wipers=false;
            Tuple<Cue,float,bool,int> cue;
            while(pending.TryDequeue(out cue)) {}
            Interlocked.Exchange(ref clearActions,1);
        }
        public void Duck(int milliseconds) {
            Interlocked.Exchange(ref speakingUntil,DateTime.UtcNow.Ticks+milliseconds*TimeSpan.TicksPerMillisecond);
        }
        public void Dispose() { Radio.Dispose(); stop=true; worker.Join(500); }
        internal volatile bool DeviceReady;
        void Run() {
            var mix = new AudioMix(folder);
            while(!stop) {
                try { Output(mix); }
                finally { DeviceReady=false; }
                for(int i=0;i<20 && !stop;i++) Thread.Sleep(100);
            }
        }
        void Output(AudioMix mix) {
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
                var stalled=System.Diagnostics.Stopwatch.StartNew();
                while(!stop) {
                    var buffer=buffers[index];
                    if(buffer.Submitted && (Marshal.ReadInt32(buffer.Native,flagsOffset)&1)==0) {
                        if(stalled.ElapsedMilliseconds>2000) return;
                        Thread.Sleep(2);
                        continue;
                    }
                    Tuple<Cue,float,bool,int> cue;
                    while(pending.TryDequeue(out cue)) mix.Play(cue.Item1,cue.Item2,cue.Item3,cue.Item4);
                    if(Interlocked.Exchange(ref clearActions,0)!=0) mix.ClearActionSounds();
                    Tuple<RoadContact,bool> contact;
                    while(contacts.TryDequeue(out contact)) if((Running || TransitVehicle==1 || TransitVehicle==3 || contact.Item2) && !Muted) mix.Play(contact.Item1,contact.Item2);
                    var announcement=PassengerAnnouncement;
                    if(announcement!=currentAnnouncement) {currentAnnouncement=announcement;announcementFrame=0;}
                    bool passengerSpeaking=announcement!=null&&announcementFrame<announcement.Length;
                    bool speaking=passengerSpeaking||DateTime.UtcNow.Ticks<Interlocked.Read(ref speakingUntil);
                    int warning=warningLoop;
                    mix.Beacon=Beacon;mix.BeaconDistance=BeaconDistance;mix.Vehicle=TransitVehicle; mix.Motion=TransitSpeed; mix.BusThrottle=BusThrottle; mix.TrolleyAcceleration=TrolleyAcceleration;
                    mix.MetroAcceleration=MetroAcceleration;
                    mix.TramCurve=TramCurve;
                    mix.MetroDistance=MetroDistance;
                    mix.MetroStation=MetroStation;
                    mix.MetroDoors=MetroDoors;
                    mix.MetroPassingSide=MetroPassingSide;
                    mix.HasWindows=Running&&!Ferry || TransitWindows; mix.WindowsOpen=WindowsOpen;
                    mix.Render(buffer.Samples,Running,Muted,speaking,Surface,Speed,Throttle,Volume,Context,Environment,
                        Roughness,Grade,Train,LaneLine,TireSlip,Shoulder,Verge,VergeSurface,GrassShoulder,EngineRunning,MenuMusic ? MusicVolume*MusicScale : 0,LanePosition,SuppressMenuMusic,
                        warning<0 ? (Cue?)null : (Cue)warning,Ferry,Indoor,Wipers);
                    Radio.Mix(buffer.Samples,speaking,Muted,!Running && TransitVehicle==0);
                    if(passengerSpeaking) for(int i=0;i<buffer.Samples.Length&&announcementFrame<announcement.Length;i+=2) {
                        int sample=announcement[announcementFrame++];
                        buffer.Samples[i]=(short)Math.Max(short.MinValue,Math.Min(short.MaxValue,buffer.Samples[i]+sample));
                        buffer.Samples[i+1]=(short)Math.Max(short.MinValue,Math.Min(short.MaxValue,buffer.Samples[i+1]+sample));
                    }
                    if(waveOutWrite(device,buffer.Native,size)!=0) return;
                    buffer.Submitted=true; DeviceReady=true; stalled.Restart();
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






