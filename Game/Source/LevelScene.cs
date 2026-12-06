using System;
using System.Collections.Generic;

namespace AudioDrive {
    sealed class LevelScene {
        const int CellSize=65;
        readonly Dictionary<long,List<Road>> cells=new Dictionary<long,List<Road>>(World.GridComparer);
        static int Cell(double n) { return (int)Math.Floor(n/CellSize); }
        public void Build(World world) {
            foreach(var point in world.Junctions) foreach(var road in point.Roads)
                if(road.MappedForward && RoadLinks.Level(road)!=0 && (road.Allowed || road.Back.Allowed)) Add(road,true);
            if(cells.Count==0) return;
            foreach(var point in world.Junctions) foreach(var road in point.Roads)
                if(road.MappedForward && RoadLinks.Level(road)==0 && (road.Allowed || road.Back.Allowed)) Add(road,false);
        }
        void Add(Road road,bool create) {
            var from=road.Back.To;
            double dx=road.To.X-from.X,dy=road.To.Y-from.Y;
            int count=Math.Max(1,(int)Math.Ceiling(road.Length/29));
            if(count>1500) return;
            int radius=create ? 1 : 0;
            for(int i=0;i<=count;i++) {
                int x=Cell(from.X+dx*i/count),y=Cell(from.Y+dy*i/count);
                for(int ix=x-radius;ix<=x+radius;ix++) for(int iy=y-radius;iy<=y+radius;iy++) {
                    var key=World.GridKey(ix,iy);
                    List<Road> roads;
                    if(!cells.TryGetValue(key,out roads)) {
                        if(!create) continue;
                        cells.Add(key,roads=new List<Road>());
                    }
                    if(roads.Count==0 || roads[roads.Count-1]!=road) roads.Add(road);
                }
            }
        }
        public TrafficVoice Sample(double x,double y,double heading,Road current,double clock) {
            List<Road> roads;
            if(!cells.TryGetValue(World.GridKey(Cell(x),Cell(y)),out roads)) return null;
            int layer=RoadLinks.Level(current);
            double best=72*72, side=0;
            Road nearest=null;
            foreach(var road in roads) {
                int other=RoadLinks.Level(road);
                if(other==layer) continue;
                var start=road.Back.To;
                double dx=road.To.X-start.X,dy=road.To.Y-start.Y;
                double projection=Math.Max(0,Math.Min(1,((x-start.X)*dx+(y-start.Y)*dy)/(road.Length*road.Length)));
                double rx=start.X+dx*projection-x,ry=start.Y+dy*projection-y;
                double distance=rx*rx+ry*ry+45*Math.Abs(other-layer);
                if(distance>=best) continue;
                best=distance; nearest=road; side=rx*Math.Cos(heading)-ry*Math.Sin(heading);
            }
            if(nearest==null) return null;
            double range=Math.Sqrt(best);
            bool insulated=(current.Context&RoadContext.Tunnel)!=0 || (nearest.Context&RoadContext.Tunnel)!=0;
            double strength=insulated ? 0.05 : 0.22;
            return new TrafficVoice {Id=-31,Gain=(float)(strength*(0.55+0.45*Math.Sin(clock*1.25))*(1-range/76)),
                Pan=(float)Math.Max(-0.63,Math.Min(0.63,side/(range+7))),Speed=13,Doppler=0.95f,Clarity=0.10f};
        }
    }
}

