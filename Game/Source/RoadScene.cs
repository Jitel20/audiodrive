using System;
using System.Collections.Generic;

namespace AudioDrive {
    [Flags]
    enum RoadContext {
        Open=0, Bridge=1, Viaduct=2, Tunnel=4, Covered=8, Ford=16, EmbeddedRails=32,
        SpeedBump=64, RaisedTable=128, RumbleStrip=256, CattleGrid=512, ParkingStructure=1024
    }
    [Flags]
    enum RoadImpact {
        None=0, Railway=1, Tram=2, SpeedBump=4, RaisedTable=8, RumbleStrip=16,
        CattleGrid=32, Ford=64, BridgeJoint=128, ViaductJoint=256
    }
    [Flags]
    enum TrackKind { None=0, Railway=1, Tram=2 }

    sealed class AudibleTracks {
        [NonSerialized] internal RegionalMap[] Regions;
        const int CellSize=200;
        struct Segment {
            public float X,Y,DX,DY;
            public TrackKind Kind;
            public int Level;
            public bool Silent;
        }
        Dictionary<long,List<Segment>> cells=new Dictionary<long,List<Segment>>(World.GridComparer);
        SpatialCellStore<Segment> disk;
        internal void UseDisk(string path,bool build) {
            if(build) SpatialCellStore<Segment>.Save(path,cells,(w,s)=>{ w.Write(s.X); w.Write(s.Y); w.Write(s.DX); w.Write(s.DY); w.Write((int)s.Kind); w.Write(s.Level); w.Write(s.Silent); });
            disk=new SpatialCellStore<Segment>(path,r=>new Segment {X=r.ReadSingle(),Y=r.ReadSingle(),DX=r.ReadSingle(),DY=r.ReadSingle(),Kind=(TrackKind)r.ReadInt32(),Level=r.ReadInt32(),Silent=r.ReadBoolean()},optional:true);
            cells=new Dictionary<long,List<Segment>>(World.GridComparer);
        }
        bool TryCell(long key,out List<Segment> list) { return disk==null ? cells.TryGetValue(key,out list) : disk.TryGet(key,out list,optional:true); }
        static int Cell(double value) { return (int)Math.Floor(value/CellSize); }

        public void Add(TrackKind kind,double x,double y,double toX,double toY,int level=0,bool silent=false) {
            double dx=toX-x,dy=toY-y;
            if(dx==0 && dy==0) return;
            int steps=(int)Math.Ceiling(Math.Max(Math.Abs(dx),Math.Abs(dy))/CellSize);
            dx/=steps; dy/=steps;
            for(int step=0;step<steps;step++) {
                double sx=x+step*dx,sy=y+step*dy;
                var segment=new Segment {X=(float)sx,Y=(float)sy,DX=(float)dx,DY=(float)dy,Kind=kind,Level=level,Silent=silent};
                for(int i=Cell(Math.Min(sx,sx+dx));i<=Cell(Math.Max(sx,sx+dx));i++)
                    for(int j=Cell(Math.Min(sy,sy+dy));j<=Cell(Math.Max(sy,sy+dy));j++) {
                        long key=World.GridKey(i,j);
                        List<Segment> group;
                        if(!cells.TryGetValue(key,out group)) cells.Add(key,group=new List<Segment>());
                        group.Add(segment);
                    }
            }
        }

        internal IEnumerable<(TrackKind Kind,int Level)> LevelsNear(double x,double y,double radius) {
            var found=new HashSet<(TrackKind,int)>();
            if(Regions!=null) {
                foreach(var r in Regions) found.UnionWith(r.Map.Tracks.LevelsNear(x,y,radius,r));
                return found;
            }
            return LevelsNear(x,y,radius,null);
        }
        IEnumerable<(TrackKind,int)> LevelsNear(double x,double y,double radius,RegionalMap projection) {
            double qx=x,qy=y,range=radius;
            projection?.Local(ref x,ref y,ref radius);
            var found=new HashSet<(TrackKind,int)>();
            for(int i=Cell(x-radius);i<=Cell(x+radius);i++)
                for(int j=Cell(y-radius);j<=Cell(y+radius);j++) {
                    if(!TryCell(World.GridKey(i,j),out var group)) continue;
                    foreach(var segment in group)
                        if(RoadLevels.Passes(qx,qy,projection?.X(segment.X)??segment.X,projection?.Y(segment.Y)??segment.Y,
                            projection?.X(segment.X+segment.DX)??(segment.X+segment.DX),
                            projection?.Y(segment.Y+segment.DY)??(segment.Y+segment.DY),range))
                            found.Add((segment.Kind,segment.Level));
                }
            return found;
        }

        public bool Nearest(TrackKind kind,double x,double y,double radius,out double dx,out double dy) {
            if(Regions==null) return Nearest(kind,x,y,radius,out dx,out dy,null);
            dx=dy=0;
            double best=radius*radius;
            foreach(var r in Regions) {
                if(!r.Map.Tracks.Nearest(kind,x,y,radius,out double sx,out double sy,r)) continue;
                if(sx*sx+sy*sy<best) { dx=sx; dy=sy; best=sx*sx+sy*sy; }
            }
            return best<radius*radius;
        }
        bool Nearest(TrackKind kind,double x,double y,double radius,out double dx,out double dy,RegionalMap projection) {
            dx=dy=0;
            if(disk==null ? cells.Count==0 : disk.Empty) return false;
            double best=radius*radius;
            double range=radius,scale=projection?.Scale??1;
            projection?.Local(ref x,ref y,ref radius);
            for(int i=Cell(x-radius);i<=Cell(x+radius);i++)
                for(int j=Cell(y-radius);j<=Cell(y+radius);j++) {
                    List<Segment> group;
                    if(!TryCell(World.GridKey(i,j),out group)) continue;
                    foreach(var segment in group) {
                        if(segment.Kind!=kind || segment.Silent) continue;
                        double fromX=(segment.X-x)*scale,fromY=segment.Y-y,sx=segment.DX*scale;
                        double length=sx*sx+(double)segment.DY*segment.DY;
                        double t=Math.Max(0,Math.Min(1,-(fromX*sx+fromY*segment.DY)/length));
                        double nearX=fromX+t*sx,nearY=fromY+t*segment.DY;
                        double distance=nearX*nearX+nearY*nearY;
                        if(distance>=best) continue;
                        best=distance; dx=nearX; dy=nearY;
                    }
                }
            return best<range*range;
        }
    }

    struct RoadContact {
        public readonly RoadImpact Impact;
        public readonly double Speed;
        public readonly bool Rear;
        public RoadContact(RoadImpact impact,double speed,bool rear=false) { Impact=impact; Speed=speed; Rear=rear; }
    }

    sealed class RoadAcoustics {
        readonly List<Tuple<Spot,Road>> bridges=new List<Tuple<Spot,Road>>();
        double lastX=double.NaN,lastY=double.NaN;
        public RoadContext Sample(World world,Road current,double x,double y) {
            double dx=x-lastX,dy=y-lastY;
            if(double.IsNaN(lastX) || dx*dx+dy*dy>=1600) {
                lastX=x; lastY=y; bridges.Clear();
                foreach(var node in world.RoadsNear(x,y,85)) foreach(var road in node.Roads) {
                    if(RoadTags.Elevated(road.Context)) bridges.Add(Tuple.Create(node,road));
                }
            }
            return RoadTags.AcousticContext(bridges,current,x,y);
        }
    }

    static class RoadTags {
        static string Get(Dictionary<string,string> tags,string key) {
            string value;
            return tags!=null && tags.TryGetValue(key,out value) ? value : "";
        }
        static bool Active(string value) { return value!="" && value!="no" && value!="proposed" && value!="construction"; }
        public static int Layer(Dictionary<string,string> tags) {
            int layer;
            return int.TryParse(Get(tags,"layer"),out layer) ? layer : 0;
        }
        public static TrackKind Track(Dictionary<string,string> tags,bool includeBridges=false,bool includeUnderground=false) {
            if((!includeBridges && Active(Get(tags,"bridge"))) || (!includeUnderground && (Active(Get(tags,"tunnel")) ||
                Get(tags,"location")=="underground"))) return TrackKind.None;
            switch(Get(tags,"railway")) {
                case "tram": return TrackKind.Tram;
                case "subway" when includeUnderground: return TrackKind.Railway;
                case "rail": case "light_rail": case "narrow_gauge": return TrackKind.Railway;
                default: return TrackKind.None;
            }
        }
        public static RoadImpact AtNode(Dictionary<string,string> tags) {
            RoadImpact impact=RoadImpact.None;
            switch(Get(tags,"railway")) {
                case "level_crossing": impact|=RoadImpact.Railway; break;
                case "tram_level_crossing": impact|=RoadImpact.Tram; break;
            }
            if(Get(tags,"crossing")=="no") impact&=~(RoadImpact.Tram|RoadImpact.Railway);
            if(Get(tags,"barrier")=="cattle_grid") impact|=RoadImpact.CattleGrid;
            if(Active(Get(tags,"ford")) || Get(tags,"highway")=="ford") impact|=RoadImpact.Ford;
            return impact|Calming(Get(tags,"traffic_calming"));
        }
        static bool UndergroundRail(Dictionary<string,string> tags) {
            return Get(tags,"location")=="underground" && Get(tags,"railway")!="";
        }
        public static RoadContext AlongWay(Dictionary<string,string> tags) {
            RoadContext context=RoadContext.Open;
            string bridge=Get(tags,"bridge"),tunnel=Get(tags,"tunnel");
            if(Active(bridge)) context|=bridge=="viaduct" || bridge=="flyover" ? RoadContext.Viaduct : RoadContext.Bridge;
            if((Active(tunnel) && tunnel!="culvert" && tunnel!="building_passage") || UndergroundRail(tags)) context|=RoadContext.Tunnel;
            else if(tunnel=="building_passage" || Active(Get(tags,"covered"))) context|=RoadContext.Covered;
            string parking=Get(tags,"parking"),location=Get(tags,"location");
            if(parking=="multi-storey" || parking=="underground" || Get(tags,"building")=="parking" ||
                (Get(tags,"highway")=="service" && (location=="underground" || Get(tags,"indoor")=="yes"))) context|=RoadContext.ParkingStructure;
            if(Active(Get(tags,"ford")) || Get(tags,"highway")=="ford") context|=RoadContext.Ford;
            if(Active(Get(tags,"embedded_rails")) || Get(tags,"railway")=="tram") context|=RoadContext.EmbeddedRails;
            if(Get(tags,"barrier")=="cattle_grid") context|=RoadContext.CattleGrid;
            switch(Calming(Get(tags,"traffic_calming"))) {
                case RoadImpact.SpeedBump: context|=RoadContext.SpeedBump; break;
                case RoadImpact.RaisedTable: context|=RoadContext.RaisedTable; break;
                case RoadImpact.RumbleStrip: context|=RoadContext.RumbleStrip; break;
            }
            return context;
        }
        static RoadImpact Calming(string value) {
            switch(value) {
                case "bump": case "hump": case "cushion": case "dip": case "double_dip": return RoadImpact.SpeedBump;
                case "table": return RoadImpact.RaisedTable;
                case "rumble_strip": case "rumble_strips": return RoadImpact.RumbleStrip;
                default: return RoadImpact.None;
            }
        }
        public static bool Elevated(RoadContext context) {
            return (context&(RoadContext.Bridge|RoadContext.Viaduct))!=0;
        }
        internal static RoadContext AcousticContext(IEnumerable<Tuple<Spot,Road>> bridges,Road current,double x,double y) {
            var context=current.Context;
            if((context&(RoadContext.Tunnel|RoadContext.Covered|RoadContext.ParkingStructure))!=0) return context;
            int level=RoadLinks.Level(current);
            foreach(var bridge in bridges) {
                var node=bridge.Item1; var road=bridge.Item2;
                if(RoadLinks.Level(road)<=level) continue;
                double dx=road.To.X-node.X,dy=road.To.Y-node.Y;
                double length=dx*dx+dy*dy;
                if(length<=0) continue;
                double projection=Math.Max(0,Math.Min(1,((x-node.X)*dx+(y-node.Y)*dy)/length));
                double distanceX=x-node.X-projection*dx,distanceY=y-node.Y-projection*dy;
                double width=Math.Max(3,road.HalfWidth)+2;
                if(distanceX*distanceX+distanceY*distanceY<=width*width) return context|RoadContext.Covered;
            }
            return context;
        }
        public static RoadImpact Boundary(RoadContext previous,RoadContext next) {
            RoadImpact impact=RoadImpact.None;
            if(Elevated(previous)!=Elevated(next))
                impact|=((previous|next)&RoadContext.Viaduct)!=0 ? RoadImpact.ViaductJoint : RoadImpact.BridgeJoint;
            var entering=next&~previous;
            if((entering&RoadContext.Ford)!=0) impact|=RoadImpact.Ford;
            if((entering&RoadContext.SpeedBump)!=0) impact|=RoadImpact.SpeedBump;
            if(((next^previous)&RoadContext.RaisedTable)!=0) impact|=RoadImpact.RaisedTable;
            if((entering&RoadContext.RumbleStrip)!=0) impact|=RoadImpact.RumbleStrip;
            if((entering&RoadContext.CattleGrid)!=0) impact|=RoadImpact.CattleGrid;
            return impact;
        }
        public static double ComfortSpeed(RoadImpact impact) {
            if((impact&RoadImpact.Ford)!=0) return 4.5;
            if((impact&RoadImpact.SpeedBump)!=0) return 5.5;
            if((impact&(RoadImpact.CattleGrid|RoadImpact.RaisedTable))!=0) return 8;
            if((impact&RoadImpact.Railway)!=0) return 10;
            if((impact&RoadImpact.Tram)!=0) return 13;
            return double.PositiveInfinity;
        }
    }
}

