using System;
using System.Collections.Generic;

namespace AudioDrive {
    sealed class AmbientAudio {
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
        readonly List<Player> local=new List<Player>(6);
        readonly double[] stereoDelay=new double[167];
        int delayIndex;

        public AmbientAudio(string folder) {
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
            double bed=0;
            foreach(var player in beds) bed+=Sample(player);
            double delayed=stereoDelay[delayIndex];
            stereoDelay[delayIndex]=bed;
            if(++delayIndex==stereoDelay.Length) delayIndex=0;
            double width=(bed-delayed)*0.12;
            double surroundGain=0.15*speech*openness;
            left+=(bed+width)*surroundGain;
            right+=(bed-width)*surroundGain;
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
