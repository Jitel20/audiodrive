using System;
using System.Collections.Generic;
using System.Linq;

namespace AudioDrive {
    sealed class SpeedCamera {
        public long Id;
        public double Offset;
        public SpeedRule? Limit;
    }
    sealed partial class MapImport {
        readonly Dictionary<long,Tuple<SpeedRule?,string>> cameraNodes=new Dictionary<long,Tuple<SpeedRule?,string>>();
        readonly List<Tuple<long,long,long,SpeedRule?>> cameraRelations=new List<Tuple<long,long,long,SpeedRule?>>();
        void ReadCameraNode(long id,Dictionary<string,string> tags) {
            if(Get(tags,"highway")!="speed_camera" && Get(tags,"man_made")!="speed_camera") return;
            cameraNodes[id]=Tuple.Create(TrafficRules.ParseSpeed(Get(tags,"maxspeed")),Get(tags,"direction"));
            if(!nodes.ContainsKey(id)) nodes.Add(id,null);
        }
        bool ReadCameraRelation(long id,OsmMember[] members,Dictionary<string,string> tags) {
            if(Get(tags,"type")!="enforcement" || Get(tags,"enforcement")!="maxspeed") return false;
            RecordRelation(Record.Relation,id,members,tags);
            long from=members.Where(m=>m.Type==0 && m.Role=="from").Select(m=>m.Id).FirstOrDefault();
            long to=members.Where(m=>m.Type==0 && m.Role=="to").Select(m=>m.Id).FirstOrDefault();
            foreach(var device in members.Where(m=>m.Type==0 && m.Role=="device"))
                cameraRelations.Add(Tuple.Create(device.Id,from,to,TrafficRules.ParseSpeed(Get(tags,"maxspeed"))));
            foreach(var member in members.Where(m=>m.Type==0))
                if(!nodes.ContainsKey(member.Id)) nodes.Add(member.Id,null);
            return true;
        }
        void AttachCameras() {
            var related=new HashSet<long>();
            foreach(var relation in cameraRelations) {
                GeoPoint device,from,to;
                if(!nodes.TryGetValue(relation.Item1,out device) || device==null) continue;
                nodes.TryGetValue(relation.Item2,out from);
                nodes.TryGetValue(relation.Item3,out to);
                double? heading=null;
                if(from!=null) {
                    var target=to??device;
                    if(Math.Abs(target.X-from.X)+Math.Abs(target.Y-from.Y)>0.1)
                        heading=Math.Atan2(target.X-from.X,target.Y-from.Y);
                }
                Tuple<SpeedRule?,string> direct;
                cameraNodes.TryGetValue(relation.Item1,out direct);
                if(AttachCamera(relation.Item1,device,relation.Item4??(direct==null ? null : direct.Item1),"",heading))
                    related.Add(relation.Item1);
            }
            foreach(var camera in cameraNodes) {
                GeoPoint point;
                if(!related.Contains(camera.Key) && nodes.TryGetValue(camera.Key,out point) && point!=null)
                    AttachCamera(camera.Key,point,camera.Value.Item1,camera.Value.Item2,null);
            }
            cameraNodes.Clear(); cameraRelations.Clear();
        }
        bool AttachCamera(long id,GeoPoint point,SpeedRule? limit,string direction,double? heading) {
            var candidates=new List<Tuple<Road,double,double>>();
            foreach(var start in world.RoadsNear(point.X,point.Y,60)) foreach(var road in start.Roads) {
                if(!road.Allowed || road.Length<=0) continue;
                if(direction=="forward" && !road.MappedForward || direction=="backward" && road.MappedForward) continue;
                double dx=road.To.X-start.X,dy=road.To.Y-start.Y;
                double square=dx*dx+dy*dy;
                if(square==0) continue;
                if(heading.HasValue && Math.Cos(Math.Atan2(dx,dy)-heading.Value)<0.5) continue;
                double t=Math.Max(0,Math.Min(1,((point.X-start.X)*dx+(point.Y-start.Y)*dy)/square));
                double distance=Math.Sqrt(Math.Pow(start.X+t*dx-point.X,2)+Math.Pow(start.Y+t*dy-point.Y,2));
                if(distance<=60) candidates.Add(Tuple.Create(road,t*road.Length,distance));
            }
            var best=candidates.OrderBy(c=>c.Item3).FirstOrDefault();
            if(best==null) return false;
            foreach(var candidate in candidates.Where(c=>c.Item1.WayId==best.Item1.WayId && c.Item3<=best.Item3+0.5)) {
                var road=candidate.Item1;
                if(road.Cameras==null) road.Cameras=new List<SpeedCamera>();
                if(!road.Cameras.Any(c=>c.Id==id)) road.Cameras.Add(new SpeedCamera {Id=id,Offset=candidate.Item2,Limit=limit});
            }
            return true;
        }
    }
    sealed partial class Drive {
        readonly Dictionary<long,double> radarNotified=new Dictionary<long,double>();
        double radarClock;
        internal string ObserveRadar(double seconds) {
            if(!Accessories.Contains(ItemKind.RadarDetector) || Reverse || Speed<=0.1) return null;
            radarClock+=seconds;
            if(radarClock<0.5) return null;
            radarClock=0;
            var road=Lane;
            double offset=Offset,distance=0;
            int routeIndex=RouteIndex;
            var seen=new HashSet<Road>();
            while(road!=null && distance<=1000 && seen.Add(road)) {
                if(road.Cameras!=null) foreach(var camera in road.Cameras.OrderBy(c=>c.Offset)) {
                    double ahead=distance+camera.Offset-offset,previous;
                    if(camera.Offset<offset || ahead>1000 || radarNotified.TryGetValue(camera.Id,out previous) && Travel-previous<2000) continue;
                    radarNotified[camera.Id]=Travel;
                    var limit=camera.Limit??road.Rules.Standard;
                    return GameLanguage.Text($"Камера скорости через {Math.Round(ahead)} метров. ",$"Speed camera in {Math.Round(ahead)} meters. ",$"Fotoradar za {Math.Round(ahead)} metrów. ")+
                        (camera.Limit.HasValue ? GameLanguage.Text("Лимит камеры: ","Camera limit: ") : GameLanguage.Text("Лимит дороги: ","Road limit: "))+limit.Describe();
                }
                distance+=road.Length-offset;
                offset=0;
                if(AutopilotActive && Route!=null && routeIndex>=0 && routeIndex+1<Route.Roads.Length)
                    road=Route.Roads[++routeIndex];
                else road=IntendedBranch(road);
            }
            return null;
        }
    }
}
