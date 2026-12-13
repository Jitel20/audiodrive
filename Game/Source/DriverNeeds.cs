using System;

namespace AudioDrive {
    enum NeedsActivity { Awake, Eating, Sleeping, Resting }

    sealed class DriverNeeds {
        public double Hunger {get;set;}
        public double Thirst {get;set;}
        public double Alertness {get;set;}

        public DriverNeeds() { Alertness=100; }

        internal DriverNeeds After(TimeSpan duration,string gender,NeedsActivity activity) {
            double hours=duration.TotalHours;
            double appetite=gender=="Женский" ? 0.85 : 1;
            double fatigue=gender=="Мужской" ? 0.85 : 1;
            if(activity==NeedsActivity.Sleeping) appetite*=0.5;
            return new DriverNeeds {
                Hunger=activity==NeedsActivity.Eating ? 0 : Clamp(Hunger+5*hours*appetite),
                Thirst=activity==NeedsActivity.Eating ? 0 : Clamp(Thirst+8*hours*appetite),
                Alertness=activity==NeedsActivity.Sleeping ? 100 : Clamp(Alertness+(activity==NeedsActivity.Resting ? 12 : -4*fatigue)*hours)
            };
        }
        static double Clamp(double value) { return Math.Max(0,Math.Min(100,value)); }
        internal string Describe() {
            return "Голод: "+Math.Round(Hunger)+"%. Жажда: "+Math.Round(Thirst)+"%. Бодрость: "+Math.Round(Alertness)+"%.";
        }
        static string Threshold(double before,double after,string high,string critical) {
            if(before<90 && after>=90) return critical;
            if(before<70 && after>=70) return high;
            return "";
        }
        internal string WarningsSince(DriverNeeds previous) {
            return Threshold(previous.Hunger,Hunger,"Персонаж проголодался. ","Персонаж очень голоден. ")+
                Threshold(previous.Thirst,Thirst,"Персонаж хочет пить. ","У персонажа сильная жажда. ")+
                Threshold(100-previous.Alertness,100-Alertness,"Персонаж устал. ","Персонаж сильно устал. ");
        }
        static int ExperiencePenalty(double strain) {
            return strain>=90 ? 30 : strain>=70 ? 15 : 0;
        }
        internal int TaxiExperience(decimal baseExperience) {
            int penalty=Math.Min(75,ExperiencePenalty(Hunger)+ExperiencePenalty(Thirst)+ExperiencePenalty(100-Alertness));
            return (int)Math.Round(baseExperience*(100-penalty)/100,MidpointRounding.AwayFromZero);
        }
    }
}
