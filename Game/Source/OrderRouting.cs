using System;
using System.Collections.Generic;
using System.Threading;

namespace AudioDrive;

sealed partial class RoutePlan {
    // A batch belongs to one search on one map. Only projections are reusable:
    // routes depend on direction, restrictions, pickup lane and remaining budget.
    internal sealed class OrderRouting : IDisposable {
        readonly World world;
        readonly Drive car;
        readonly bool avoidTolls,avoidFerries;
        readonly CancellationToken cancel;
        readonly IDisposable scope;
        readonly Dictionary<(double X,double Y,int Level),List<Target>> approaches=new();
        internal int Lookups { get; private set; }

        internal OrderRouting(World world,Drive car,CancellationToken cancel,bool avoidTolls,bool avoidFerries) {
            cancel.ThrowIfCancellationRequested();
            this.world=world;
            this.car=car;
            this.cancel=cancel;
            this.avoidTolls=avoidTolls;
            this.avoidFerries=avoidFerries;
            scope=car.Lane?.To.Pages?.Search();
        }
        List<Target> Approach(Spot spot) {
            cancel.ThrowIfCancellationRequested();
            var key=(spot.X,spot.Y,spot.Level);
            if(approaches.TryGetValue(key,out var targets)) return targets;
            Lookups++;
            targets=Targets(world,spot,MaxApproachDistance,cancel:cancel);
            if(approaches.Count>=256 && MapMemory.Enabled) approaches.Clear();
            if(targets.Count<=64 || !MapMemory.Enabled) approaches.Add(key,targets);
            return targets;
        }
        internal bool Reachable(Spot spot) => Approach(spot).Count!=0;
        internal RoutePlan Pickup(Spot point,double limit,string country) =>
            Leg(car.Lane,car.Offset,car.Turns,car.PhysicalLane,point,limit,country);
        internal RoutePlan Delivery(RoutePlan pickup,Spot point,double limit,string country) =>
            Leg(pickup.Roads[^1],pickup.DestinationOffset,pickup.ArrivalTurns,0,point,limit,country);
        RoutePlan Leg(Road road,double offset,TurnState turns,int lane,Spot point,double limit,string country) {
            var targets=Approach(point);
            if(targets.Count==0) return null;
            return Prepared(world,road,offset,point,turns,lane,RouteMode.Shortest,car.Vehicle.MaxSpeedKph,
                limit,cancel,avoidTolls,avoidFerries,targets,LockedRoads(road,lane),country,false);
        }
        internal bool Recheck(TaxiPoint pickup,TaxiPoint dropoff,string country,int pickupLimit,int minimum,int maximum,
            out RoutePlan first,out RoutePlan second) {
            first=second=null;
            cancel.ThrowIfCancellationRequested();
            var start=pickup?.Resolve(world);
            if(start==null) return false;
            var end=dropoff?.Resolve(world);
            if(end==null) return false;
            first=Pickup(start,pickupLimit,country);
            if(first==null) return false;
            second=Delivery(first,end,maximum,country);
            return second!=null && second.Meters>=minimum && second.Meters<=maximum;
        }
        public void Dispose() => scope?.Dispose();
    }
}
