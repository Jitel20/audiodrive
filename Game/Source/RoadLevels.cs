using System;
using System.Collections.Generic;
using System.Linq;

namespace AudioDrive {
    static class RoadLevels {
        internal static bool Passes(double x,double y,double ax,double ay,double bx,double by,double radius) {
            double dx=bx-ax,dy=by-ay;
            double length=dx*dx+dy*dy;
            double t=length==0 ? 0 : Math.Clamp(((x-ax)*dx+(y-ay)*dy)/length,0,1);
            double offsetX=x-ax-t*dx,offsetY=y-ay-t*dy;
            return offsetX*offsetX+offsetY*offsetY<=radius*radius;
        }

        internal static string Describe(World world,Drive vehicle) {
            var current=vehicle.Lane;
            if(current==null || vehicle.RidingFerry!=null) return "Сейчас уровень дороги определить нельзя.";
            const double radius=12;
            double x=vehicle.X,y=vehicle.Y;
            int level=RoadLinks.Level(current);
            var found=new HashSet<(int Level,string Label)>();
            foreach(var point in world.RoadsNear(x,y,radius))
                foreach(var road in point.Roads) {
                    int other=RoadLinks.Level(road);
                    if(other==level || road.Ferry!=null || road.To==null ||
                        (current.WayId!=0 && road.WayId==current.WayId)) continue;
                    if(Passes(x,y,point.X,point.Y,road.To.X,road.To.Y,radius))
                        found.Add((other,string.IsNullOrWhiteSpace(road.Name) ? GameLanguage.Text("дорога без названия","unnamed road") : InterfaceText.Translate(road.Name)));
                }
            foreach(var track in world.Tracks.LevelsNear(x,y,radius))
                if(track.Level!=level)
                    found.Add((track.Level,track.Kind==TrackKind.Tram ?
                        GameLanguage.Text("трамвайные пути","tram tracks") : GameLanguage.Text("железнодорожные пути","railroad tracks")));
            if(found.Count==0) return "Рядом нет размеченных дорог или рельсовых путей на других уровнях.";
            string Side(bool above) => string.Join(", ",found
                .Where(item=>(item.Level>level)==above)
                .OrderBy(item=>Math.Abs(item.Level-level)).ThenBy(item=>item.Label)
                .Select(item=>item.Label).Distinct());
            string upper=Side(true),lower=Side(false);
            return (upper.Length>0 ? GameLanguage.Text("Выше: ","Above: ")+upper+"." : "")+
                (lower.Length>0 ? (upper.Length>0 ? " " : "")+GameLanguage.Text("Ниже: ","Below: ")+lower+"." : "");
        }
    }
}
