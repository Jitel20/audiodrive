﻿using System;
using System.Collections.Generic;

namespace AudioDrive {
    sealed class BarrierMap {
        [NonSerialized] internal RegionalMap[] Regions;
        sealed class Segment {
            public double X,Y,DX,DY;
            public int Layer;
        }
        Dictionary<long,List<Segment>> sections=new Dictionary<long,List<Segment>>(World.GridComparer);
        SpatialCellStore<Segment> disk;
        internal void UseDisk(string path,bool build) {
            if(build) SpatialCellStore<Segment>.Save(path,sections,(w,s)=>{ w.Write(s.X); w.Write(s.Y); w.Write(s.DX); w.Write(s.DY); w.Write(s.Layer); });
            disk=new SpatialCellStore<Segment>(path,r=>new Segment {X=r.ReadDouble(),Y=r.ReadDouble(),DX=r.ReadDouble(),DY=r.ReadDouble(),Layer=r.ReadInt32()});
            sections=new Dictionary<long,List<Segment>>(World.GridComparer);
        }
        bool TryCell(long key,out List<Segment> list) { return disk==null ? sections.TryGetValue(key,out list) : disk.TryGet(key,out list); }
        bool Empty { get { return Regions==null && (disk==null ? sections.Count==0 : disk.Empty); } }
        static int Cell(double coord) { return (int)Math.Floor(coord/24); }
        public void Add(GeoPoint from,GeoPoint to,int layer) {
            double dx=to.X-from.X,dy=to.Y-from.Y;
            int pieces=Math.Max(1,(int)Math.Ceiling(Math.Max(Math.Abs(dx),Math.Abs(dy))/20));
            if(pieces>1500) return;
            dx/=pieces; dy/=pieces;
            for(int i=0;i<pieces;i++) {
                var s=new Segment {X=from.X+i*dx,Y=from.Y+i*dy,DX=dx,DY=dy,Layer=layer};
                for(int x=Cell(Math.Min(s.X,s.X+dx));x<=Cell(Math.Max(s.X,s.X+dx));x++)
                    for(int y=Cell(Math.Min(s.Y,s.Y+dy));y<=Cell(Math.Max(s.Y,s.Y+dy));y++) {
                        var cell=World.GridKey(x,y);
                        List<Segment> list;
                        if(!sections.TryGetValue(cell,out list)) sections.Add(cell,list=new List<Segment>());
                        list.Add(s);
                    }
            }
        }
        public double Limit(double x,double y,double dx,double dy,int layer,double padding=0.06) {
            if(Empty) return 1;
            double nearest=1;
            if(Regions!=null) {
                foreach(var r in Regions)
                    nearest=Math.Min(nearest,r.Map.Barriers.Limit(r.LocalX(x),r.LocalY(y),dx/r.Scale,dy,layer,padding));
                return nearest;
            }
            for(int cx=Cell(Math.Min(x,x+dx));cx<=Cell(Math.Max(x,x+dx));cx++)
                for(int cy=Cell(Math.Min(y,y+dy));cy<=Cell(Math.Max(y,y+dy));cy++) {
                    List<Segment> list;
                    if(!TryCell(World.GridKey(cx,cy),out list)) continue;
                    foreach(var s in list) {
                        if(s.Layer!=layer) continue;
                        double det=dx*s.DY-dy*s.DX;
                        if(Math.Abs(det)<0.000001) continue;
                        double rx=s.X-x,ry=s.Y-y;
                        double t=(rx*s.DY-ry*s.DX)/det;
                        double u=(rx*dy-ry*dx)/det;
                        if(t>0.0001 && t<=1 && u>=0 && u<=1) nearest=Math.Min(nearest,Math.Max(0,t-padding));
                    }
                }
            return nearest;
        }
        public bool Margins(Road road,double offset,out double left,out double right) {
            left=right=road.HalfWidth;
            if(Empty) return false;
            double nx=Math.Cos(road.Angle),ny=-Math.Sin(road.Angle),axis=road.Axis(offset);
            double x=road.Back.To.X+Math.Sin(road.Angle)*offset+nx*axis;
            double y=road.Back.To.Y+Math.Cos(road.Angle)*offset+ny*axis;
            left*=Limit(x,y,-nx*left,-ny*left,RoadLinks.Level(road),0);
            right*=Limit(x,y,nx*right,ny*right,RoadLinks.Level(road),0);
            return left<road.HalfWidth-0.10 || right<road.HalfWidth-0.10;
        }
    }

    sealed class LaneNarrowing {
        public Road Road,Next;
        public int Side;
        public double Distance;
        int Removed { get { return Road.Rules.Toward-Next.Rules.Toward; } }
        public bool Ends(int lane) {
            return Road.Rules.FlowAt(lane)==LaneFlow.WithTraffic &&
                (Side<0 ? lane<Road.Rules.FirstLane+Removed : lane>Road.Rules.LastLane-Removed);
        }
        public int Carry(int lane) {
            return Next.Rules.DrivingLane(Next.Rules.FirstLane+lane-Road.Rules.FirstLane-(Side<0 ? Removed : 0));
        }
        public static LaneNarrowing Drop(Road from,Road to,double distance) {
            if(from.Rules.FirstLane<=0 || to.Rules.FirstLane<=0 || to.Rules.Toward<1 || from.Rules.Toward<=to.Rules.Toward ||
                Math.Abs(Drive.Angle(to.Angle-from.Angle))>0.45 ||
                to.Features!=null && to.Features.Exit && (from.Features==null || !from.Features.Exit)) return null;
            bool fork=from.To.Roads.Exists(road=>road!=to && road!=from.Back && RoadLinks.Legal(from,road));
            if(fork && Drive.BranchSide(from,to)!=0) return null;
            int side=from.Features==null ? 0 : from.Features.MergeSide(from.Rules.Toward);
            if(side==0 && fork && from.Features!=null) {
                bool leavesLeft=from.Features.LaneAllows(0,from.Rules.FirstLane,from.Rules.FirstLane,from.Rules.Toward)==false;
                bool leavesRight=from.Features.LaneAllows(0,from.Rules.LastLane,from.Rules.FirstLane,from.Rules.Toward)==false;
                if(leavesLeft!=leavesRight) side=leavesLeft ? -1 : 1;
            }
            if(side==0) {
                bool left=from.TrafficSide<0 || from.TrafficSide==0 && from.Rules.FirstLane==1 && from.Rules.Away>0;
                bool exchange=SpecialRoad.TwoPlusOne(from) && SpecialRoad.TwoPlusOne(to);
                side=(left!=exchange) ? -1 : 1;
            }
            return new LaneNarrowing {Road=from,Next=to,Distance=distance,Side=side};
        }
    }
}
