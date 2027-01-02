using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace AudioDrive {
    sealed class RoadToll {
        internal readonly string Charge,Source,Country;
        internal readonly long Node;
        RoadToll(string charge,string source,string country,long node=0) {
            Charge=charge; Source=source; Country=country; Node=node;
        }
        static string Tag(Dictionary<string,string> tags,string name) { return MapLocation.Tag(tags,name); }
        static bool PassengerToll(Dictionary<string,string> tags,bool point) {
            string toll=Tag(tags,"toll:motorcar");
            if(toll=="") toll=Tag(tags,"toll:motor_vehicle");
            if(toll=="") toll=Tag(tags,"toll");
            return toll=="yes" || point && toll=="" && Tag(tags,"toll:hgv")!="yes";
        }
        internal static bool IsPoint(Dictionary<string,string> tags) {
            return PassengerToll(tags,true) && (Tag(tags,"barrier")=="toll_booth" || Tag(tags,"highway")=="toll_gantry");
        }
        internal static RoadToll ReadPoint(Spot point,bool forward) {
            if(point.Tags==null) return null;
            string direction=Tag(point.Tags,"direction");
            string charge=Tag(point.Tags,"charge:motorcar");
            if(charge=="") charge=Tag(point.Tags,"charge");
            return PassengerToll(point.Tags,true) && (Tag(point.Tags,"barrier")=="toll_booth" || Tag(point.Tags,"highway")=="toll_gantry") && (direction!="forward" || forward) && (direction!="backward" || !forward) ?
                new RoadToll(charge,point.MapSource,Tag(point.Tags,"addr:country"),point.OsmId) : null;
        }
        internal static RoadToll ReadWay(Dictionary<string,string> tags,string source,bool forward) {
            string direction=forward ? ":forward" : ":backward";
            string toll=Tag(tags,"toll:motorcar"+direction);
            if(toll=="") toll=Tag(tags,"toll:motorcar");
            if(toll=="") toll=Tag(tags,"toll:motor_vehicle"+direction);
            if(toll=="") toll=Tag(tags,"toll:motor_vehicle");
            if(toll=="") toll=Tag(tags,"toll"+direction);
            if(toll=="") toll=Tag(tags,"toll");
            string charge=Tag(tags,"charge"+direction);
            if(charge=="") charge=Tag(tags,"charge:motorcar");
            if(charge=="") charge=Tag(tags,"charge");
            return toll=="yes" ? new RoadToll(charge,source,Tag(tags,"addr:country")) : null;
        }
        internal static RoadToll At(Road from,Road to) {
            if(to==null) return null;
            var point=from.TollAtEnd;
            if(point!=null) {
                var section=to.Toll??from.Toll;
                if(point.Charge=="" && section!=null && section.Charge!="")
                    return new RoadToll(section.Charge,point.Source??section.Source,
                        point.Country=="" ? section.Country : point.Country,point.Node);
                return point;
            }
            return to.Toll!=null && from.Toll==null ? to.Toll : null;
        }
        internal string Key(Road from,Road to) {
            return Node!=0 ? "node/"+Node : "way/"+to.WayId+"/"+from.WayId+"/"+(to.MappedForward ? "f" : "b");
        }
        static readonly Regex amount=new Regex(@"^([0-9]+(?:[.,][0-9]+)?)\s*([A-Z]{3})?(?:\s*/\s*(?:motorcar|km))?$",RegexOptions.CultureInvariant);
        internal bool Price(GameCurrencies money,string local,out string currency,out BigInteger value,string country="US") {
            var match=amount.Match((Charge??"").Trim());
            if(match.Success && money.TryAmount(match.Groups[2].Success ? match.Groups[2].Value : local,match.Groups[1].Value,out value)) {
                currency=match.Groups[2].Success ? match.Groups[2].Value : local;
                return true;
            }
            currency=local;
            value=local==null ? BigInteger.Zero : money.Price(country,local,EconomyCategory.Toll,10);
            return local!=null;
        }
    }

    sealed class TollJourney {
        public string Currency {get;set;}
        public string Rate {get;set;}
        public double Meters {get;set;}
        public string SettledBalance {get;set;}
        // Persist the pending exit with its balance. A Road object is valid only on the current map.
        public bool ExitPending {get;set;}
        public string ExitKey {get;set;}
        internal BigInteger PerKilometer { get { return BigInteger.Parse(Rate,System.Globalization.CultureInfo.InvariantCulture); } }
        internal BigInteger BalanceAt(double meters) {
            long extraMillimeters=(long)Math.Round(Math.Max(0,meters-1000)*1000);
            BigInteger settled;
            BigInteger.TryParse(SettledBalance,out settled);
            return BigInteger.Max(BigInteger.Zero,(PerKilometer*extraMillimeters+500000)/1000000-settled);
        }
        internal BigInteger Balance { get { return BalanceAt(Meters); } }
        internal void MarkSettled() {
            BigInteger settled;
            BigInteger.TryParse(SettledBalance,out settled);
            SettledBalance=(settled+Balance).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        internal void LeaveExit() { ExitPending=false; ExitKey=null; }
        internal TollJourney Copy() { return new TollJourney {Currency=Currency,Rate=Rate,Meters=Meters,SettledBalance=SettledBalance,
            ExitPending=ExitPending,ExitKey=ExitKey}; }
    }

    sealed partial class Drive {
        readonly bool hasTolls;
        internal RoadToll UpcomingToll { get; private set; }
        internal Road TollApproach { get; private set; }
        internal string UpcomingTollKey { get; private set; }
        internal string PaidTollKey { get; set; }
        internal TollJourney TollJourney { get; set; }
        internal Func<TollJourney,bool> SettleToll { get; set; }
        internal bool TollExitPending => TollJourney?.ExitPending==true;
        bool tollStartsSection;
        string announcedToll;
        double tollDistance;
        internal bool AtToll { get { return UpcomingToll!=null && PaidTollKey!=UpcomingTollKey &&
            TollApproach==Lane && !Reverse && tollDistance<=4 && Speed<=0.1; } }
        internal bool PayToll(DriverProfile driver,GameCurrencies money,string currency,BigInteger amount,Action save) =>
            PayToll(driver,money,currency,amount,save,out _);
        internal bool PayToll(DriverProfile driver,GameCurrencies money,string currency,BigInteger amount,Action save,out string receipt) {
            receipt="";
            if(!AtToll || driver==null) return false;
            var wallet=driver.Wallet;
            if(!money.PayRoadFee(driver,currency,amount,out receipt)) return false;
            string previous=PaidTollKey;
            var previousJourney=TollJourney;
            AcceptToll(currency,amount);
            try { save(); }
            catch {
                PaidTollKey=previous;
                TollJourney=previousJourney;
                driver.Wallet=wallet;
                throw;
            }
            return true;
        }
        internal void AcceptToll(string currency,BigInteger amount) {
            PaidTollKey=UpcomingTollKey;
            if(tollStartsSection) TollJourney=new TollJourney {Currency=currency,
                Rate=amount.ToString(System.Globalization.CultureInfo.InvariantCulture)};
        }
        internal bool FinishToll(Road next=null) {
            if(TollJourney==null) return true;
            var trip=TollJourney;
            if(next!=null) trip.ExitKey=next==Lane.Back ? null : RoadToll.At(Lane,next)?.Key(Lane,next);
            string previousKey=PaidTollKey;
            if(trip.ExitKey!=null) PaidTollKey=trip.ExitKey;
            // The callback saves the vehicle together with the debit. Snapshot only
            // the paid state, and restore both the meter and booth key on failure.
            TollJourney=null;
            bool paid=false;
            try {
                paid=trip.Balance<=0 || SettleToll?.Invoke(trip)==true;
                return paid;
            } finally {
                if(!paid) {
                    trip.ExitPending=true;
                    TollJourney=trip;
                    PaidTollKey=previousKey;
                }
            }
        }
        void ObserveTolls() {
            if(!hasTolls || Service!=null) return;
            UpcomingToll=null; TollApproach=null; UpcomingTollKey=null;
            if(!Reverse && !Arrived) {
                var road=Lane;
                var turns=Turns;
                double distance=road.Length-Offset;
                for(int i=0;i<80 && distance<Math.Max(105,Speed*Speed/6.4+30);i++) {
                    if(Route!=null && !OffRoute && Route.Roads.Last()==road && Route.DestinationOffset<road.Length) break;
                    var next=Choose(road,Choices(road,turns));
                    if(next==null) break;
                    var toll=ActiveTollAt(road,next);
                    if(toll!=null && PaidTollKey!=toll.Key(road,next)) {
                        UpcomingToll=toll; TollApproach=road; UpcomingTollKey=toll.Key(road,next); tollDistance=distance;
                        tollStartsSection=next.Toll!=null;
                        if(distance<gateDistance) { gateRoad=null; gateDistance=distance; }
                        if(announcedToll!=UpcomingTollKey)
                            SpecialMessage(GameLanguage.Text("Пункт оплаты через ","Toll booth in ")+GameLanguage.Meters(distance)+
                                GameLanguage.Text(". Автомобиль остановится. Для оплаты нажмите F11.",". The car will stop. Press F11 to pay."));
                        break;
                    }
                    turns=turns.Advance(road,next);
                    road=next; distance+=next.Length;
                }
            }
            announcedToll=UpcomingTollKey;
        }
        RoadToll ActiveTollAt(Road from,Road to) {
            return Service!=null || TollJourney!=null && from.Toll!=null ? null : RoadToll.At(from,to);
        }
        bool TollBlocks(Road from,Road to) {
            var toll=ActiveTollAt(from,to);
            return toll!=null && PaidTollKey!=toll.Key(from,to);
        }
        void PassToll(Road from,Road to) {
            var toll=RoadToll.At(from,to);
            if(toll!=null && PaidTollKey==toll.Key(from,to)) PaidTollKey=null;
        }
    }
}
