using System;
using System.Collections.Generic;
using System.Linq;

namespace AudioDrive {
    sealed class LaneConnections {
        readonly Dictionary<int,int[]> lanes=new Dictionary<int,int[]>();
        static int Local(LaneRule rules,int lane) { return rules.Total<=0 ? 1 : lane-rules.DrivingFirstLane+1; }
        internal static LaneConnections Parse(string value) {
            var result=new LaneConnections();
            foreach(var pair in value.Split('|')) {
                var parts=pair.Split(':');
                int from;
                if(parts.Length!=2 || !int.TryParse(parts[0],out from) || from<1) continue;
                var targets=parts[1].Split(',').Select(item=>item.Trim()).Where(item=>!item.StartsWith("(",StringComparison.Ordinal))
                    .Select(item=>{int lane; return int.TryParse(item,out lane) ? lane : 0;}).Where(lane=>lane>0).Distinct().ToArray();
                if(targets.Length>0) result.lanes[from]=targets;
            }
            return result.lanes.Count==0 ? null : result;
        }
        internal int? Carry(Road from,Road to,int lane) {
            int[] targets;
            if(!lanes.TryGetValue(Local(from.Rules,lane),out targets)) return null;
            var candidates=targets.Select(target=>to.Rules.DrivingFirstLane+target-1)
                .Where(target=>to.Rules.Total<=0 ? target==1 :
                    target<=to.Rules.LastLane && (to.Access==null || to.Access.Use(to,target)==LaneUse.General));
            int carried=candidates.OrderBy(target=>Math.Abs(Local(to.Rules,target)-Local(from.Rules,lane))).FirstOrDefault();
            return to.Rules.Total<=0 && carried==1 ? (int?)0 : carried!=0 ? (int?)carried : null;
        }
        internal static LaneConnections Between(Road from,Road to) {
            LaneConnections value;
            return from.Connections!=null && from.Connections.TryGetValue(to,out value) ? value : null;
        }
    }

    static class RoadRest {
        internal static string Label(Dictionary<string,string> tags) {
            switch(MapLocation.Tag(tags,"highway")) {
                case "rest_area": return "Зона отдыха";
                case "services": return "Зона обслуживания";
                case "emergency_bay": return "Аварийный карман";
            }
            return MapLocation.Tag(tags,"parking")=="layby" ? "Карман для остановки" : "";
        }
        internal static bool Bay(Spot point) { return MapLocation.Tag(point.Tags,"highway")=="emergency_bay" || MapLocation.Tag(point.Tags,"parking")=="layby"; }
        internal static IEnumerable<Spot> Near(World world,double x,double y,int radius) {
            return world.Around(x,y,radius).Where(point=>Label(point.Tags)!="" && MapLocation.Distance(point,x,y)<=radius)
                .OrderBy(point=>MapLocation.Distance(point,x,y));
        }
    }

    sealed partial class Drive {
        readonly bool hasAdvisories;
        Road advisedRoad;
        internal bool AdvisorySignal { get; private set; }
        internal static double AdvisoryKph(Road road) { return road.Features==null ? 0 : road.Features.AdvisoryKph; }
        double AdvisoryLimit() {
            AdvisorySignal=false;
            if(!hasAdvisories || Reverse) return double.PositiveInfinity;
            double limit=double.PositiveInfinity;
            var road=Lane;
            var turns=Turns;
            var distance=0.0;
            Road announced=null;
            for(int i=0;i<60 && distance<Math.Max(110,Speed*Speed/4+20);i++) {
                double advisory=AdvisoryKph(road);
                if(advisory>0) {
                    var target=BrakingTarget(advisory/3.6,distance-Math.Max(2,Speed*0.65));
                    limit=Math.Min(limit,target);
                    if(announced==null && Speed>target+0.65) announced=road;
                }
                var next=Choose(road,Choices(road,turns));
                if(next==null) break;
                distance+=road==Lane ? road.Length-Offset : road.Length;
                turns=turns.Advance(road,next);
                road=next;
            }
            if(announced!=null && (advisedRoad==null || announced!=advisedRoad &&
                (announced.WayId==0 || announced.WayId!=advisedRoad.WayId || AdvisoryKph(announced)!=AdvisoryKph(advisedRoad))))
                AdvisorySignal=true;
            advisedRoad=announced;
            return limit;
        }
    }
}
