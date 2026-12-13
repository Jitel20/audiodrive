using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace AudioDrive {
    sealed class RoadToll {
        internal readonly string Charge,Source,Country;
        internal readonly long Node;
        internal bool HasPlaza;
        RoadToll(string charge,string source,string country,long node=0) {
            Charge=charge; Source=source; Country=country; Node=node;
        }
        static string Tag(Dictionary<string,string> tags,string name) { return MapLocation.Tag(tags,name); }
        internal static bool IsPoint(Dictionary<string,string> tags) {
            return Tag(tags,"toll")!="no" && (Tag(tags,"barrier")=="toll_booth" || Tag(tags,"highway")=="toll_gantry");
        }
        internal static RoadToll ReadPoint(Spot point,bool forward) {
            string direction=Tag(point.Tags,"direction");
            string charge=Tag(point.Tags,"charge:motorcar");
            if(charge=="") charge=Tag(point.Tags,"charge");
            return IsPoint(point.Tags) && (direction!="forward" || forward) && (direction!="backward" || !forward) ?
                new RoadToll(charge,point.MapSource,Tag(point.Tags,"addr:country"),point.OsmId) : null;
        }
        internal static RoadToll ReadWay(Dictionary<string,string> tags,string source,bool forward) {
            string direction=forward ? ":forward" : ":backward";
            string toll=Tag(tags,"toll"+direction);
            if(toll=="") toll=Tag(tags,"toll:motorcar");
            if(toll=="") toll=Tag(tags,"toll");
            string charge=Tag(tags,"charge"+direction);
            if(charge=="") charge=Tag(tags,"charge:motorcar");
            if(charge=="") charge=Tag(tags,"charge");
            return toll=="yes" ? new RoadToll(charge,source,Tag(tags,"addr:country")) : null;
        }
        internal static void LinkCorridors(World world) {
            var seen=new HashSet<Road>();
            foreach(var road in world.Junctions.SelectMany(node=>node.Roads)) {
                if(!road.Allowed || road.Toll==null || !seen.Add(road)) continue;
                var component=new List<Road>{road};
                bool plaza=false;
                for(int i=0;i<component.Count;i++) {
                    var link=component[i];
                    plaza|=link.TollAtEnd!=null;
                    foreach(var next in link.To.Roads)
                        if(next!=link.Back && RoadLinks.Legal(link,next)) {
                            if(next.Toll!=null && seen.Add(next)) component.Add(next);
                        }
                    foreach(var back in link.Back.To.Roads) {
                        var previous=back.Back;
                        if(previous==link.Back || !RoadLinks.Legal(previous,link)) continue;
                        plaza|=previous.TollAtEnd!=null;
                        if(previous.Toll!=null && seen.Add(previous)) component.Add(previous);
                    }
                }
                if(plaza) foreach(var link in component) link.Toll.HasPlaza=true;
            }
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
            return to.Toll!=null && from.Toll==null && !to.Toll.HasPlaza ? to.Toll : null;
        }
        internal string Key(Road from,Road to) {
            return Node!=0 ? "node/"+Node : "way/"+to.WayId+"/"+from.WayId+"/"+(to.MappedForward ? "f" : "b");
        }
        static readonly Regex amount=new Regex(@"^([0-9]+(?:[.,][0-9]+)?)\s*([A-Z]{3})?(?:\s*/\s*motorcar)?$",RegexOptions.CultureInvariant);
        internal bool Price(GameCurrencies money,string local,out string currency,out BigInteger value) {
            var match=amount.Match((Charge??"").Trim());
            if(match.Success && money.TryAmount(match.Groups[2].Success ? match.Groups[2].Value : local,match.Groups[1].Value,out value)) {
                currency=match.Groups[2].Success ? match.Groups[2].Value : local;
                return true;
            }
            currency=local;
            value=local==null ? BigInteger.Zero : money.ConvertMinor(10,"USD",local);
            return local!=null;
        }
    }

    sealed partial class Drive {
        readonly bool hasTolls;
        internal RoadToll UpcomingToll { get; private set; }
        internal Road TollApproach { get; private set; }
        internal string UpcomingTollKey { get; private set; }
        internal string PaidTollKey { get; set; }
        string announcedToll;
        double tollDistance;
        internal bool AtToll { get { return UpcomingToll!=null && PaidTollKey!=UpcomingTollKey &&
            TollApproach==Lane && !Reverse && tollDistance<=4 && Speed<=0.1; } }
        internal bool PayToll(DriverProfile driver,GameCurrencies money,string currency,BigInteger amount,Action save) {
            if(!AtToll || !money.Debit(driver,currency,amount)) return false;
            string previous=PaidTollKey;
            PaidTollKey=UpcomingTollKey;
            try { save(); }
            catch {
                PaidTollKey=previous;
                money.Credit(driver,currency,amount);
                throw;
            }
            return true;
        }
        void ObserveTolls() {
            if(!hasTolls) return;
            UpcomingToll=null; TollApproach=null; UpcomingTollKey=null;
            if(!Reverse && !Arrived) {
                var road=Lane;
                var turns=Turns;
                double distance=road.Length-Offset;
                for(int i=0;i<80 && distance<Math.Max(105,Speed*Speed/6.4+30);i++) {
                    if(Route!=null && !OffRoute && Route.Roads.Last()==road && Route.DestinationOffset<road.Length) break;
                    var next=Choose(road,Choices(road,turns));
                    if(next==null) break;
                    var toll=RoadToll.At(road,next);
                    if(toll!=null && PaidTollKey!=toll.Key(road,next)) {
                        UpcomingToll=toll; TollApproach=road; UpcomingTollKey=toll.Key(road,next); tollDistance=distance;
                        if(distance<gateDistance) { gateRoad=null; gateDistance=distance; }
                        if(announcedToll!=UpcomingTollKey)
                            SpecialMessage("Пункт оплаты через "+Math.Round(distance)+" метров. Автомобиль остановится. Для оплаты нажмите F11.");
                        break;
                    }
                    turns=turns.Advance(road,next);
                    road=next; distance+=next.Length;
                }
            }
            announcedToll=UpcomingTollKey;
        }
        bool TollBlocks(Road from,Road to) {
            var toll=RoadToll.At(from,to);
            return toll!=null && PaidTollKey!=toll.Key(from,to);
        }
        void PassToll(Road from,Road to) {
            var toll=RoadToll.At(from,to);
            if(toll!=null && PaidTollKey==toll.Key(from,to)) PaidTollKey=null;
        }
    }
}
