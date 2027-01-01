using System;

namespace AudioDrive {
    enum NeedsActivity { Awake, Eating, Sleeping, Resting }

    sealed class DriverNeeds {
        public double Hunger {get;set;}
        public double Thirst {get;set;}
        public double Alertness {get;set;}

        public DriverNeeds() { Alertness=100; }

        internal DriverNeeds After(TimeSpan duration,string gender,NeedsActivity activity,DriverProfile driver=null) {
            double hours=duration.TotalHours;
            double appetite=gender=="Женский" ? 0.85 : 1;
            double fatigue=gender=="Мужской" ? 0.85 : 1;
            appetite*=Skills.Factor(driver,SkillKind.Modesty,3);
            fatigue*=Skills.Factor(driver,SkillKind.Stamina,3);
            if(activity==NeedsActivity.Sleeping) appetite*=0.5;
            return new DriverNeeds {
                Hunger=activity==NeedsActivity.Eating ? 0 : Clamp(Hunger+5*hours*appetite),
                Thirst=activity==NeedsActivity.Eating ? 0 : Clamp(Thirst+8*hours*appetite),
                Alertness=activity==NeedsActivity.Sleeping ? 100 : Clamp(Alertness+(activity==NeedsActivity.Resting ? 12 : -4*fatigue)*hours)
            };
        }
        static double Clamp(double value) { return Math.Max(0,Math.Min(100,value)); }
        internal string Describe() {
            if(GameLanguage.Code==GameLanguage.Polish)
                return "Głód: "+Math.Round(Hunger)+"%. Pragnienie: "+Math.Round(Thirst)+"%. Energia: "+Math.Round(Alertness)+"%.";
            if(GameLanguage.Code==GameLanguage.English)
                return "Hunger: "+Math.Round(Hunger)+"%. Thirst: "+Math.Round(Thirst)+"%. Energy: "+Math.Round(Alertness)+"%.";
            return string.Format(GameLanguage.Culture,GameLanguage.Text(
                "Голод: {0}%. Жажда: {1}%. Бодрость: {2}%.",
                "Hunger: {0}%. Thirst: {1}%. Energy: {2}%."),
                Math.Round(Hunger),Math.Round(Thirst),Math.Round(Alertness));
        }
        static string Threshold(double before,double after,string high,string critical) {
            if(before<90 && after>=90) return critical;
            if(before<70 && after>=70) return high;
            return "";
        }
        internal string WarningsSince(DriverNeeds previous) {
            return Threshold(previous.Hunger,Hunger,GameLanguage.Text("Персонаж проголодался. ","You are hungry. "),GameLanguage.Text("Персонаж очень голоден. ","You are very hungry. "))+
                Threshold(previous.Thirst,Thirst,GameLanguage.Text("Персонаж хочет пить. ","You are thirsty. "),GameLanguage.Text("У персонажа сильная жажда. ","You are very thirsty. "))+
                Threshold(100-previous.Alertness,100-Alertness,GameLanguage.Text("Персонаж устал. ","You are tired. "),GameLanguage.Text("Персонаж сильно устал. ","You are exhausted. "));
        }
        static int ExperiencePenalty(double strain) {
            return strain>=90 ? 30 : strain>=70 ? 15 : 0;
        }
        internal decimal ExperienceAfterNeeds(decimal baseExperience,int extraPenalty=0) {
            int penalty=Math.Min(75,ExperiencePenalty(Hunger)+ExperiencePenalty(Thirst)+ExperiencePenalty(100-Alertness));
            return baseExperience*Math.Max(0,100-penalty-extraPenalty)/100;
        }
        internal int TaxiExperience(decimal baseExperience) { return (int)Math.Round(ExperienceAfterNeeds(baseExperience),MidpointRounding.AwayFromZero); }
    }
}
