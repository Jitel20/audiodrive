using System;
using System.Globalization;
using System.Numerics;

namespace AudioDrive {
    internal readonly record struct OrderReceipt(BigInteger Payment,int Experience,int Reputation,bool NewMail) {
        internal string Describe(GameCurrencies money,string currency) =>
            money.DescribeAmount(currency,Payment)+GameLanguage.Text(
                ". Начислено опыта: "+Experience+". Репутация: плюс "+Reputation+".",
                $". XP earned: {Experience}. Reputation gained: {Reputation}.");
    }

    abstract class PickupWork : RewardedWork {
        public TaxiPoint Pickup {get;set;}
        public TaxiPoint Dropoff {get;set;}
        public string Country {get;set;}
        public string Currency {get;set;}
        public string Fare {get;set;}
        public int PickupMeters {get;set;}
        internal abstract TaxiPoint Current {get;}
        internal BigInteger Payment => Realism.Payment(BigInteger.Parse(Fare,CultureInfo.InvariantCulture),UsedRelaxedDriving);
        internal Spot Interaction(World world,Drive car) {
            var point=Current?.Resolve(world);
            return point!=null && RoadLinks.Level(car.Lane)==point.Level &&
                MapLocation.Distance(point,car.X,car.Y)<=PointInteraction.Radius ? point : null;
        }
        internal bool CanInteract(World world,Drive car) =>
            car.Speed<=0.1 && !car.SeatBeltFastened && Interaction(world,car)!=null;

        internal abstract (int Points,int Remainder) ReputationQuote(DriverProfile driver,double appearance,TaxiAccount account);
        internal virtual int CompletionExperience => PickupReward;

        internal OrderReceipt Settle(DriverProfile driver,GameCurrencies money,TaxiAccount account,double appearance,
            Func<long,long,PhoneLetter> notify,Action save) {
            var taxi=driver.TaxiOrder;
            var food=driver.FoodOrder;
            if(this!=taxi && this!=food) throw new InvalidOperationException("Заказ уже завершён или отменён.");
            var oldWallet=driver.Wallet;
            var oldXp=(driver.Experience,driver.SkillExperienceRemainder);
            var oldRank=(account.Reputation,account.ReputationRemainder);
            int letters=driver.Mailbox?.Count??0;
            var payment=Payment;
            int xp=CompletionExperience;
            var reward=ReputationQuote(driver,appearance,account);
            long totalXp=checked(driver.Experience+xp);
            long totalRank=checked(account.Reputation+reward.Points);
            try {
                // Preserve the exact prior currency entries even if the payment
                // policy changes during a failed save. Promotions append mail.
                driver.Wallet=oldWallet==null ? new() : new(oldWallet,oldWallet.Comparer);
                money.Credit(driver,Currency,payment);
                driver.Experience=totalXp;
                driver.SkillExperienceRemainder=EarnedRemainder??oldXp.SkillExperienceRemainder;
                account.Reputation=totalRank;
                account.ReputationRemainder=reward.Remainder;
                if(this==taxi) driver.TaxiOrder=null;
                else driver.FoodOrder=null;
                var letter=notify(oldRank.Reputation,totalRank);
                save();
                return new OrderReceipt(payment,xp,reward.Points,letter!=null);
            } catch {
                driver.TaxiOrder=taxi;
                driver.FoodOrder=food;
                driver.Wallet=oldWallet;
                (driver.Experience,driver.SkillExperienceRemainder)=oldXp;
                (account.Reputation,account.ReputationRemainder)=oldRank;
                if(driver.Mailbox?.Count>letters) driver.Mailbox.RemoveRange(letters,driver.Mailbox.Count-letters);
                throw;
            }
        }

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
