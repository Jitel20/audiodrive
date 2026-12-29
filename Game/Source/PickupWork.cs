using System;

namespace AudioDrive {
    abstract class PickupWork : RewardedWork {
        internal abstract decimal ExperienceBasis { get; }
        public int? PickupExperience {get;set;}
        public decimal? PickupExperienceRemainder {get;set;}
        public int? ReducedExperience {get;set;}
        public decimal? ReducedRemainder {get;set;}
        internal int PickupReward { get {
            int full=PickupExperience.GetValueOrDefault();
            return Reduced ? ReducedExperience??Math.Max(0,full-(int)Math.Floor(ExperienceBasis/2m)) : full;
        } }
        internal decimal? EarnedRemainder { get { return Reduced ? ReducedRemainder??PickupExperienceRemainder : PickupExperienceRemainder; } }

        internal void ConfirmPickup(DriverProfile driver,Action save) {
            var previous=(PickupExperience,PickupExperienceRemainder,ReducedExperience,ReducedRemainder);
            try {
                var needs=driver.CurrentNeeds;
                ReducedExperience=Skills.ExperienceQuote(driver,needs,ExperienceBasis,out var reduced,50);
                ReducedRemainder=reduced;
                PickupExperience=Skills.ExperienceQuote(driver,needs,ExperienceBasis,out var normal,0);
                PickupExperienceRemainder=normal;
                save();
            } catch {
                (PickupExperience,PickupExperienceRemainder,ReducedExperience,ReducedRemainder)=previous;
                throw;
            }
        }
    }
}
