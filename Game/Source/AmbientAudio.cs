using System;
using System.Collections.Generic;

namespace AudioDrive {
    // One pass at a time. Use audio frames so time acceleration never speeds up the recordings.
    sealed class PassingTraffic {
        readonly short[][] clips=new short[10][];
        readonly Random random;
        double lastGap;
        int wait,previous=-1,side;
        short[] wave;
        double position,step,level,gain;
        public PassingTraffic(string folder,Random rng) {
            random=rng;
            for(int i=0;i<clips.Length;i++) clips[i]=AudioMix.ReadWave(folder,"traffic-"+i);
        }
        public void Select(EnvironmentFrame frame,double speed,int frames,bool cue) {
            if(frame==null || frame.TrafficSides==0) { wait=0; level=0; return; }
            bool busy=cue || frame.Pass!=null;
            if(wave!=null) {
                level=(frame.TrafficSides&side)==0 ? 0 : busy ? 0.23 : 1;
                return;
            }
            if(lastGap!=frame.TrafficGap) { wait=0; lastGap=frame.TrafficGap; }
            if(wait<=0) wait=(int)(AudioMix.Rate*frame.TrafficGap*(0.4+random.NextDouble()*1.25));
            wait=Math.Max(1,wait-frames);
            if(wait>1 || busy) return;
            wait=0;
            side=frame.TrafficSides==3 ? random.Next(1,3) : frame.TrafficSides;
            bool opposite=side==frame.OppositeSide;
            bool heavy=!frame.NoTrucks && random.NextDouble()<(frame.Background==Surrounding.Industrial ? 0.33 : frame.TrafficGap<4 ? 0.23 : 0.09);
            int index;
            do index=heavy ? random.Next(6,10) : random.Next(6); while(index==previous);
            previous=index;
            wave=clips[index];
            position=gain=0;
            step=0.92+random.NextDouble()*0.09+(opposite ? Math.Min(0.14,speed*0.005) : 0);
            level=1;
            strength=0.105+random.NextDouble()*0.055;
        }
        double strength;
        public void Add(ref double left,ref double right,double volume) {
            if(wave==null) return;
            int i=(int)position;
            if(i+1>=wave.Length || level==0 && gain<0.0001) { wave=null; return; }
            gain+=(level-gain)*0.001;
            double sample=(wave[i]+(wave[i+1]-wave[i])*(position-i))*gain*volume*strength;
            double phase=2*position/wave.Length-1;
            double pan=(side==1 ? -1 : 1)*(0.64-0.46*phase*phase);
            left+=sample*(1-pan);
            right+=sample*(1+pan);
            position+=step;
        }
    }

    sealed class AmbientAudio {
        internal readonly PassingTraffic Traffic;
        sealed class Player {
            public readonly short[] Samples;
            public readonly bool Loop;
            public readonly Spot Source;
            public float TargetGain,TargetPan,TargetMuffle;
            public double Gain,Pan,Muffle,Filtered;
            public int Position;
            public bool Ended;
            public Player(short[] samples,bool loop,Spot source=null) { Samples=samples; Loop=loop; Source=source; }
        }
        readonly Player[] beds;
        readonly short[][] placeSamples;
        readonly short[] tramPass,trainPass;
        Player track;
        object trackToken;
        readonly List<Player> local=new List<Player>(6);
        readonly double[] stereoDelay=new double[167];
        int delayIndex;

        public AmbientAudio(string folder) {
            Traffic=new PassingTraffic(folder,new Random());
            tramPass=AudioMix.ReadWave(folder,"tram-pass-by");
            trainPass=AudioMix.ReadWave(folder,"train-pass-by");
            var contexts=(Surrounding[])Enum.GetValues(typeof(Surrounding));
            beds=new Player[contexts.Length];
            foreach(var zone in contexts) {
                string track=zone==Surrounding.Village ? "amb-countryside" :
                    zone==Surrounding.Urban ? "amb-residential" : "amb-"+zone.ToString().ToLowerInvariant();
                var samples=zone==Surrounding.Motorway ? new short[0] : AudioMix.ReadWave(folder,track);
                beds[(int)zone]=new Player(samples,true);
            }
            var kinds=(PlaceVoice[])Enum.GetValues(typeof(PlaceVoice));
            placeSamples=new short[kinds.Length][];
            foreach(var kind in kinds)
                if(kind!=PlaceVoice.None) placeSamples[(int)kind]=AudioMix.ReadWave(folder,"poi-"+kind.ToString().ToLowerInvariant());
        }
        public void Select(EnvironmentFrame frame) {
            var pass=frame==null ? null : frame.Pass;
            if(pass!=null && pass.Token!=trackToken) {
                trackToken=pass.Token;
                track=new Player(pass.Kind==TrackKind.Tram ? tramPass : trainPass,false) {Pan=pass.Pan};
            }
            if(track!=null) track.TargetGain=pass==null ? 0 : pass.Gain;
            if(pass!=null) track.TargetPan=pass.Pan;
            for(int i=0;i<beds.Length;i++)
                beds[i].TargetGain=frame!=null && i==(int)frame.Background ? 1 : 0;
            foreach(var voice in local) voice.TargetGain=0;
            if(frame==null) return;
            foreach(var place in frame.Places) {
                var voice=local.Find(p=>p.Source==place.Spot);
                if(voice==null) {
                    var wave=placeSamples[(int)place.Spot.Voice];
                    if(wave.Length==0 || local.Count>=6) continue;
                    voice=new Player(wave,place.Loop,place.Spot);
                    local.Add(voice);
                }
                voice.TargetGain=place.Gain;
                voice.TargetPan=place.Pan;
                voice.TargetMuffle=place.Muffle;
            }
        }
        static double Sample(Player player) {
            player.Gain+=(player.TargetGain-player.Gain)*0.00018;
            if(player.Samples.Length==0 || player.Ended || player.Gain<0.000015) return 0;
            double sample=player.Samples[player.Position++];
            if(player.Position==player.Samples.Length) {
                if(player.Loop) player.Position=0;
                else player.Ended=true;
            }
            return sample*player.Gain;
        }
        public void Add(ref double left,ref double right,double speech,double openness) {
            Traffic.Add(ref left,ref right,speech*openness);
            double bed=0;
            foreach(var player in beds) bed+=Sample(player);
            double delayed=stereoDelay[delayIndex];
            stereoDelay[delayIndex]=bed;
            if(++delayIndex==stereoDelay.Length) delayIndex=0;
            double width=(bed-delayed)*0.12;
            double surroundGain=0.15*speech*openness;
            left+=(bed+width)*surroundGain;
            right+=(bed-width)*surroundGain;
            if(track!=null && !track.Ended) {
                double pass=Sample(track)*speech*openness;
                track.Pan+=(track.TargetPan-track.Pan)*0.00045;
                left+=pass*(track.Pan>0 ? 1-track.Pan : 1);
                right+=pass*(track.Pan<0 ? 1+track.Pan : 1);
            }
            for(int i=local.Count-1;i>=0;i--) {
                var voice=local[i];
                if(voice.TargetGain==0 && (voice.Gain<0.00004 || voice.Ended)) {
                    local.RemoveAt(i);
                    continue;
                }
                double sample=Sample(voice);
                voice.Pan+=(voice.TargetPan-voice.Pan)*0.00045;
                voice.Muffle+=(voice.TargetMuffle-voice.Muffle)*0.00030;
                voice.Filtered+=(sample-voice.Filtered)*(0.26-voice.Muffle*0.19);
                double value=voice.Filtered*0.25*speech;
                left+=value*(voice.Pan>0 ? 1-voice.Pan : 1);
                right+=value*(voice.Pan<0 ? 1+voice.Pan : 1);
            }
        }
    }
}
