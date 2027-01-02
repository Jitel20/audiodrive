using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace AudioDrive {
    static class MapNames {
        public static bool IsName(string key) {
            if(key=="name" || key=="alt_name" || key=="official_name" || key=="loc_name" || key=="short_name")
                return true;
            if(!key.StartsWith("name:",StringComparison.Ordinal) && !key.StartsWith("alt_name:",StringComparison.Ordinal) &&
                !key.StartsWith("official_name:",StringComparison.Ordinal) && !key.StartsWith("loc_name:",StringComparison.Ordinal) &&
                !key.StartsWith("short_name:",StringComparison.Ordinal)) return false;
            int colon=key.IndexOf(':');
            // BCP 47 language subtags use hyphens. Exclude name metadata such as etymology and pronunciation.
            return key.Length-colon>2 && key.IndexOf(':',colon+1)<0 &&
                !key.EndsWith(":etymology",StringComparison.Ordinal) && !key.EndsWith(":pronunciation",StringComparison.Ordinal) &&
                !key.EndsWith(":signed",StringComparison.Ordinal) && !key.EndsWith(":prefix",StringComparison.Ordinal) &&
                !key.EndsWith(":suffix",StringComparison.Ordinal);
        }
        internal static bool LocalNames;

        internal static string CacheKey { get { return LocalNames ? "local-5" : "game-"+GameLanguage.Culture.Name+"-6"; } }
        internal static string Preferred(Dictionary<string,string> tags,string key) {
            if(tags==null || tags.Count==0) return "";
            string local=MapLocation.Tag(tags,key);
            if(!LocalNames) {
                string translated=GameLanguage.MapTranslation(tags,key,out string englishKey);
                if(!string.IsNullOrWhiteSpace(translated)) return translated;
                if(!string.IsNullOrWhiteSpace(local) && ((GameLanguage.Code==GameLanguage.Russian && string.Equals(MapLocation.Tag(tags,"addr:country"),GameLanguage.Region,StringComparison.OrdinalIgnoreCase)) ||
                    GameLanguage.Matches(MapLocation.Tag(tags,"name:language")))) return local;
                translated=MapLocation.Tag(tags,englishKey);
                if(!string.IsNullOrWhiteSpace(translated)) return translated;
            }
            return local;
        }
        public static string First(Dictionary<string,string> tags) {
            if(tags==null) return "";
            string value=Preferred(tags,"name");
            if(!string.IsNullOrWhiteSpace(value)) return value;
            foreach(var tag in tags)
                if(IsName(tag.Key) && !string.IsNullOrWhiteSpace(tag.Value)) return tag.Value;
            return "";
        }
        public static bool IsAddressPart(string key) {
            if(!key.StartsWith("addr:",StringComparison.Ordinal)) return false;
            int translation=key.IndexOf(':',5);
            if(translation>=0) key=key.Substring(0,translation);
            switch(key) {
                case "addr:street": case "addr:place": case "addr:city": case "addr:town": case "addr:village":
                case "addr:suburb": case "addr:district": case "addr:state": case "addr:province":
                case "addr:region": case "addr:postcode": case "addr:country": case "addr:hamlet":
                    return true;
                default: return false;
            }
        }
    }

    sealed class StreetNames {
        public readonly string[] Names;
        double minX=double.PositiveInfinity,minY=double.PositiveInfinity,maxX=double.NegativeInfinity,maxY=double.NegativeInfinity;

        public StreetNames(string[] names) { Names=names; }
        internal void Project(RegionalMap r) {
            minX=r.X(minX); maxX=r.X(maxX);
            minY=r.Y(minY); maxY=r.Y(maxY);
        }
        public void Include(GeoPoint point) {
            minX=Math.Min(minX,point.X); minY=Math.Min(minY,point.Y);
            maxX=Math.Max(maxX,point.X); maxY=Math.Max(maxY,point.Y);
        }
        public bool Near(Spot point) => Near(point.X,point.Y,point.X,point.Y);
        internal bool Near(double left,double bottom,double right,double top) {
            const double margin=250;
            return right>=minX-margin && left<=maxX+margin && top>=minY-margin && bottom<=maxY+margin;
        }
    }
    enum RouteMode { Existing, Fastest, Shortest }

    sealed partial class RoutePlan {
        internal RouteMode Mode { get; private set; }
        internal double Meters { get; private set; }
        internal double EstimatedSeconds { get; private set; }
        public readonly Spot Address;
        public readonly Road[] Roads;
        public readonly double DestinationOffset;
        public readonly double DestinationDistance;
        internal readonly TurnState ArrivalTurns;
        public const double MaxApproachDistance=50;
        RoutePlan(Spot address,Road[] roads,double offset,Target target,TurnState arrivalTurns) {
            Address=address; Roads=roads; DestinationOffset=offset;
            DestinationDistance=Math.Sqrt(target.DistanceSquared);
            ArrivalTurns=arrivalTurns;
        }
        public string ApproachNote {
            get { return DestinationDistance>=1 ? GameLanguage.Text("От места остановки до выбранной точки примерно ","Straight-line distance from the stopping point to the destination: ")+
                GameLanguage.Meters(DestinationDistance,shortRussian:true)+GameLanguage.Text(" по прямой.",".") : ""; }
        }

        public static IEnumerable<Spot> Search(World world,string query,double x,double y) {
            return SearchPoints(world,query,x,y,35);
        }
        public static IEnumerable<Spot> SearchStart(World world,string query,Func<Spot,bool> filter=null) {
            return SearchPoints(world,query,world.Start==null ? 0 : world.Start.X,world.Start==null ? 0 : world.Start.Y,70,true,filter);
        }
        static IEnumerable<Spot> SearchPoints(World world,string query,double x,double y,int limit,bool includeUnnamed=false,Func<Spot,bool> filter=null) {
            var words=Words(query).Distinct().ToArray();
            if(words.Length==0) return Enumerable.Empty<Spot>();
            var search=new PointSearch(world,words);
            var matches=Matches(world,search,includeUnnamed,words);
            if(filter!=null) matches=matches.Where(result=>filter(result.Item1));
            return BestMatches(matches,x,y,limit);
        }
        // Stable insertion after equal scores preserves the original map order.
        static IEnumerable<Spot> BestMatches(IEnumerable<Tuple<Spot,int>> matches,double x,double y,int limit) {
            var best=new List<Tuple<Spot,int>>(limit+1);
            foreach(var match in matches) {
                double distance=Square(match.Item1,x,y);
                int low=0,high=best.Count;
                while(low<high) {
                    int mid=(low+high)/2;
                    var candidate=best[mid];
                    if(candidate.Item2>match.Item2 || (candidate.Item2==match.Item2 &&
                        Square(candidate.Item1,x,y).CompareTo(distance)<=0)) low=mid+1;
                    else high=mid;
                }
                if(low>=limit) continue;
                best.Insert(low,match);
                if(best.Count>limit) best.RemoveAt(limit);
            }
            foreach(var result in best) yield return result.Item1;
        }
        static IEnumerable<Tuple<Spot,int>> Matches(World world,PointSearch search,bool includeUnnamed,string[] words) {
            var addresses=world.AddressSearch==null ? world.AllAddresses : world.AddressSearch.Candidates(words);
            var names=world.NameSearch==null ? world.AllNamedPlaces : world.NameSearch.Candidates(words).Where(p=>(p.IndexKinds&2)!=0);
            foreach(var point in addresses.Concat(names.Where(p=>p.Address==""))) {
                int rank=search.Rank(point);
                if(rank>0) yield return Tuple.Create(point,rank);
            }
            if(includeUnnamed) foreach(var point in world.NameSearch==null ? world.AllPlaces : world.NameSearch.Candidates(words).Where(p=>(p.IndexKinds&1)!=0))
                if(point.Address=="" && search.LabelMatches(point.Name) && MapNames.First(point.Tags)=="")
                    yield return Tuple.Create(point,1);
        }
        internal static string[] Words(string text) {
            return Regex.Split((text??"").Normalize().ToLowerInvariant().Replace('ё','е'),@"[^\p{L}\p{M}\p{N}/-]+")
                .Where(w=>w.Any(char.IsLetterOrDigit) && w!="дом" && w!="город" && w!="г" && w!="д" && w!="ул" && w!="улица").ToArray();
        }
        internal static string StreetKey(string name) {
            return string.Join(" ",Words(name).OrderBy(w=>w,StringComparer.Ordinal));
        }

        sealed class PointSearch {
            readonly World world;
            readonly string[] words;
            readonly bool[] matches;
            readonly string exactName;
            readonly Dictionary<string,List<StreetNames>> streets=new Dictionary<string,List<StreetNames>>(StringComparer.OrdinalIgnoreCase);

            public PointSearch(World world,string[] words) {
                this.world=world;
                this.words=words;
                matches=new bool[words.Length];
                exactName=string.Join(" ",words);
            }
            static bool WordCharacter(char value) {
                return char.IsLetterOrDigit(value) || value=='-' || value=='/' ||
                    CharUnicodeInfo.GetUnicodeCategory(value)==UnicodeCategory.NonSpacingMark;
            }
            static bool ContainsWord(string text,string word) {
                if(text.IndexOf('ё')>=0 || text.IndexOf('Ё')>=0) text=text.Replace('ё','е').Replace('Ё','Е');
                int start=0;
                while(start<=text.Length-word.Length) {
                    int found=text.IndexOf(word,start,StringComparison.OrdinalIgnoreCase);
                    if(found<0) return false;
                    int end=found+word.Length;
                    if((found==0 || !WordCharacter(text[found-1])) &&
                        (!char.IsDigit(word[0]) || end==text.Length || !WordCharacter(text[end]))) return true;
                    start=found+1;
                }
                return false;
            }
            bool Add(string text) {
                if(string.IsNullOrEmpty(text)) return false;
                bool all=true;
                for(int i=0;i<words.Length;i++) {
                    bool found=ContainsWord(text,words[i]);
                    matches[i]|=found;
                    all&=found;
                }
                return all;
            }
            bool Complete() {
                for(int i=0;i<matches.Length;i++) if(!matches[i]) return false;
                return true;
            }
            static int NameRank(Spot point,int rank) {
                string transit=MapLocation.Tag(point.Tags,"public_transport");
                bool stop=transit=="platform" || transit=="stop_position" ||
                    MapLocation.Tag(point.Tags,"highway")=="bus_stop" || MapLocation.Tag(point.Tags,"railway")=="tram_stop";
                return stop ? 2 : rank;
            }
            static int AddressRank(Spot point) {
                return point.Address!="" && MapLocation.Tag(point.Tags,"building")!="" ? 3 : 2;
            }
            public bool LabelMatches(string name) { return words.All(w=>ContainsWord(name,w)); }
            public int Rank(Spot point) {
                Array.Clear(matches,0,matches.Length);
                if(point.Tags!=null && point.Name!="") {
                    foreach(var tag in point.Tags) {
                        if(!MapNames.IsName(tag.Key) || !Add(tag.Value)) continue;
                        if(string.Equals(tag.Value,exactName,StringComparison.OrdinalIgnoreCase) ||
                            Words(tag.Value).SequenceEqual(words)) return NameRank(point,4);
                    }
                    if(Complete()) return NameRank(point,3);
                }
                Add(point.Address);
                if(Complete()) return AddressRank(point);
                if(point.Tags!=null) foreach(var tag in point.Tags)
                    if(MapNames.IsAddressPart(tag.Key)) Add(tag.Value);
                if(Complete()) return AddressRank(point);
                if(point.Street=="") return 0;
                List<StreetNames> aliases;
                if(!streets.TryGetValue(point.Street,out aliases)) {
                    List<StreetNames> recorded;
                    aliases=world.StreetAliases.TryGetValue(StreetKey(point.Street),out recorded)
                        ? recorded.Where(a=>a.Names.Any(n=>words.Any(w=>ContainsWord(n,w)))).ToList() : null;
                    if(streets.Count>=16384 && MapMemory.Enabled) streets.Clear();
                    streets.Add(point.Street,aliases);
                }
                if(aliases==null) return 0;
                foreach(var street in aliases) {
                    if(!street.Near(point)) continue;
                    foreach(string name in street.Names) {
                        int index=0;
                        while(index<words.Length && (matches[index] || ContainsWord(name,words[index]))) index++;
                        if(index==words.Length) return AddressRank(point);
                    }
                }
                return 0;
            }
        }
        static double Square(Spot p,double x,double y) { return (p.X-x)*(p.X-x)+(p.Y-y)*(p.Y-y); }

        sealed class Target {
            public Road Edge;
            public double Offset,DistanceSquared;
            public double Penalty { get { return Math.Sqrt(DistanceSquared)*3.4; } }
        }
        static List<Target> Targets(World world,Spot address,double radius,bool nearestOnly=false,Func<double,double,bool> allowed=null,
            IEnumerable<Spot> approachNodes=null,bool terminalAccess=false,CancellationToken cancel=default) {
            var targets=new List<Target>();
            double bound=radius*radius;
            foreach(var point in approachNodes??world.RoadsNear(address.X,address.Y,radius)) {
                cancel.ThrowIfCancellationRequested();
                foreach(var edge in point.Roads) {
                    if(edge.Ferry!=null || !edge.Allowed || edge.Back.Allowed && !edge.MappedForward) continue;
                    if(terminalAccess ? edge.Motorway || edge.Features!=null && edge.Features.Exit ||
                        edge.Access!=null && edge.Rules.FirstLane>0 && edge.Rules.Toward>0 &&
                        !Enumerable.Range(edge.Rules.FirstLane,edge.Rules.Toward)
                            .Any(lane=>edge.Access.Use(edge,lane)==LaneUse.General) :
                        RoadLinks.Level(edge)!=address.Level) continue;
                    double fromGate=RoadLinks.GateBlocks(edge.Back,null) ? Math.Min(2.8,edge.Length) : 0;
                    double toGate=RoadLinks.GateBlocks(edge,null) ? Math.Max(0,edge.Length-2.8) : edge.Length;
                    if(fromGate>toGate) continue;

                    double dx=edge.To.X-point.X,dy=edge.To.Y-point.Y;
                    double x=address.X-point.X,y=address.Y-point.Y;
                    double boxX=x-Math.Max(Math.Min(0,dx),Math.Min(Math.Max(0,dx),x));
                    double boxY=y-Math.Max(Math.Min(0,dy),Math.Min(Math.Max(0,dy),y));
                    if(boxX*boxX+boxY*boxY>bound) continue;
                    double offset=Math.Max(fromGate,Math.Min(toGate,(x*dx+y*dy)/edge.Length));
                    double fraction=offset/edge.Length;
                    x-=dx*fraction; y-=dy*fraction;
                    double distance=x*x+y*y;
                    if(distance>bound) continue;
                    if(allowed!=null && !allowed(point.X+dx*fraction,point.Y+dy*fraction)) continue;
                    if(nearestOnly) {
                        if(targets.Count>0 && distance>=bound) continue;
                        bound=distance;
                        targets.Clear();
                    }
                    targets.Add(new Target {Edge=edge,Offset=offset,DistanceSquared=distance});
                }
            }
            return targets;
        }
        internal static Tuple<Road,double> ServiceStart(World w,Spot point,long way,double heading) {
            var candidates=Targets(w,point,35);
            Road selected=null;
            double score=double.PositiveInfinity,offset=0;
            foreach(var item in candidates)foreach(var edge in new[]{item.Edge,item.Edge.Back}) {
                if(!edge.Allowed)continue;
                double at=edge==item.Edge?item.Offset:edge.Length-item.Offset;
                double cost=Math.Sqrt(item.DistanceSquared)+Math.Abs(Drive.Angle(edge.Angle-heading))*4+
                    (way!=0 && edge.WayId!=way ? 15 : 0)+(at>edge.Length-.05?1:0);
                if(cost<score){score=cost;selected=edge;offset=at;}
            }
            return selected==null?null:Tuple.Create(selected,offset);
        }
        internal static RoutePlan ServicePlan(Spot goal,List<Road> edges,double end,double start,TurnState turns) {
            return new RoutePlan(goal,edges.ToArray(),end,new Target(),turns) {
                Meters=edges.Sum(e=>e.Length)-edges.Last().Length+end-start
            };
        }
        public static Tuple<Road,double> StartAt(World world,Spot address,Func<double,double,bool> allowed=null,CancellationToken cancel=default) {
            Target Nearest(double radius) {
                cancel.ThrowIfCancellationRequested();
                return Targets(world,address,radius,true,allowed,cancel:cancel).FirstOrDefault();
            }
            var target=Nearest(50)??Nearest(500);
            // A rural address can lie well outside the first two radii. Try
            // the spatial index before loading every road page in a large map.
            if(target==null && world.Junctions.Count>10000) target=Nearest(2500)??Nearest(10000);
            target??=Nearest(double.PositiveInfinity);
            if(target==null) return null;
            if(target.Offset>=target.Edge.Length-0.05 && target.Edge.Back.Allowed)
                return Tuple.Create(target.Edge.Back,target.Edge.Length-target.Offset);
            return Tuple.Create(target.Edge,target.Offset);
        }
        internal static bool HasApproach(World world,Spot point,IEnumerable<Spot> nodes) {
            return Targets(world,point,MaxApproachDistance,approachNodes:nodes).Count>0;
        }
        internal static Spot TerminalAccess(World world,Spot door,IEnumerable<Spot> nodes) {
            var target=Targets(world,door,MaxApproachDistance,true,approachNodes:nodes,terminalAccess:true).FirstOrDefault();
            if(target==null) return null;
            var road=target.Edge;
            var from=road.Back.To;
            return new Spot {X=from.X+Math.Sin(road.Angle)*target.Offset,Y=from.Y+Math.Cos(road.Angle)*target.Offset,
                Level=RoadLinks.Level(road),HasLevel=true};
        }
        static bool Local(Road road) { return road.Access!=null && road.Access.Local; }
        static void LocalGroup(Road seed,HashSet<Road> edges,CancellationToken cancel) {
            if(!Local(seed) || !edges.Add(seed)) return;
            var queue=new Queue<Road>();
            queue.Enqueue(seed);
            while(queue.Count>0) {
                cancel.ThrowIfCancellationRequested();
                var road=queue.Dequeue();
                for(int side=0;side<2;side++) foreach(var next in (side==0 ? road.To : road.Back.To).Roads) {
                    if(Local(next) && edges.Add(next)) queue.Enqueue(next);
                }
            }
        }

        sealed class Entry {
            public double Cost;
            public bool Superseded;
            public Road Edge;
            public TurnState Turns;
            public Entry Previous;
            public Target Goal;
            public double Arrival;
        }
        internal static RoutePlan[] Alternatives(World world,Road current,double offset,Spot address,TurnState turns,int lane,double maxSpeed) {
            return Alternatives(world,current,offset,address,turns,lane,maxSpeed,false);
        }
        internal static RoutePlan[] Alternatives(World world,Road current,double offset,Spot address,TurnState turns,int lane,double maxSpeed,bool avoidTolls,bool avoidFerries=false,CancellationToken cancel=default(CancellationToken),string country=null,Action<string> progress=null) {
            cancel.ThrowIfCancellationRequested();
            var targets=Targets(world,address,MaxApproachDistance,cancel:cancel);
            if(targets.Count==0) return new RoutePlan[0];
            var locked=LockedRoads(current,lane);
            var pages=current.To.Pages;
            // Keep shared routing data alive across both searches and release
            // temporary road pages only once the menu alternatives are ready.
            using(pages==null ? null : pages.Search()) {
                if(progress!=null) progress("Проверяю дорожную сеть.");
                var plans=new List<RoutePlan>(2);
                foreach(var mode in new[]{RouteMode.Fastest,RouteMode.Shortest}) {
                    if(progress!=null) progress(mode==RouteMode.Fastest ? "Ищу быстрый маршрут." : "Быстрый маршрут найден. Ищу короткий.");
                    var plan=Prepared(world,current,offset,address,turns,lane,mode,maxSpeed,double.PositiveInfinity,cancel,
                        avoidTolls,avoidFerries,targets,locked,country,true,reachVerified:plans.Count!=0);
                    // With no cost ceiling both modes have identical reachability.
                    if(plan==null) break;
                    plans.Add(plan);
                }
                return plans.ToArray();
            }
        }
        public static RoutePlan Build(World world,Road current,double offset,Spot address,TurnState turnState=null,int startLane=0,
            IEnumerable<Spot> approachNodes=null,RouteMode mode=RouteMode.Existing,double maxSpeed=180,
            double maxCost=double.PositiveInfinity,CancellationToken cancel=default(CancellationToken),bool avoidTolls=false,bool avoidFerries=false,string country=null) {
            cancel.ThrowIfCancellationRequested();
            var targets=Targets(world,address,MaxApproachDistance,approachNodes:approachNodes,cancel:cancel);
            return Prepared(world,current,offset,address,turnState,startLane,mode,maxSpeed,maxCost,cancel,avoidTolls,avoidFerries,targets,LockedRoads(current,startLane),country,false);
        }
        static HashSet<Road> LockedRoads(Road current,int startLane) {
            var lockedLanes=new HashSet<Road>();
            for(var road=current;road!=null && !Drive.CanLeaveStartingLane(road,startLane) &&
                lockedLanes.Count<100 && lockedLanes.Add(road);road=Drive.NextLockedLaneRoad(road,startLane)) {}
            return lockedLanes;
        }
        // Prefer a mapped checkpoint when the added driving time is modest.
        // The extra cost affects route selection only, never the ETA.
        sealed class CheckpointPreference {
            readonly World world;
            readonly Dictionary<Spot,string> countries=new Dictionary<Spot,string>();
            internal CheckpointPreference(World world) { this.world=world; }
            string Country(Spot point) {
                string country;
                if(!countries.TryGetValue(point,out country))
                    countries.Add(point,country=CountryAccess.At(world,point.X,point.Y));
                return country;
            }
            static bool Marked(Spot point) {
                return MapLocation.Tag(point.Tags,"barrier")=="border_control" ||
                    MapLocation.Tag(point.Tags,"amenity")=="border_control";
            }
            internal double Penalty(Road road,double start,double end) {
                if(road.Ferry!=null || end<=start) return 0;
                var from=road.Back.To;
                var to=road.To;
                string first=Country(from),last=Country(to);
                if(first==null || last==null || first==last || Marked(from) || Marked(to)) return 0;
                if(start>0 && CountryAccess.At(world,from.X+(to.X-from.X)*start/road.Length,
                    from.Y+(to.Y-from.Y)*start/road.Length)!=first) return 0;
                if(end<road.Length && CountryAccess.At(world,from.X+(to.X-from.X)*end/road.Length,
                    from.Y+(to.Y-from.Y)*end/road.Length)!=last) return 0;
                foreach(var point in world.RoadsNear((from.X+to.X)/2,(from.Y+to.Y)/2,road.Length/2+300))
                    if(Marked(point) && Math.Min(Square(point,from.X,from.Y),Square(point,to.X,to.Y))<=300*300 &&
                        point.Roads.Any(exit=>exit.WayId==road.WayId && road.WayId!=0)) return 0;
                return 180;
            }
            internal bool HasUnmarkedCrossing(RoutePlan plan,Road current,double offset,CancellationToken cancel) {
                for(int i=0;i<plan.Roads.Length;i++) {
                    cancel.ThrowIfCancellationRequested();
                    var road=plan.Roads[i];
                    double start=i==0 ? (road==current ? offset : road.Length-offset) : 0;
                    double end=i==plan.Roads.Length-1 ? plan.DestinationOffset : road.Length;
                    if(Penalty(road,start,end)>0) return true;
                }
                return false;
            }
        }
        static RoutePlan Prepared(World world,Road current,double offset,Spot address,TurnState turnState,int startLane,RouteMode mode,
            double maxSpeed,double maxCost,CancellationToken cancel,bool avoidTolls,bool avoidFerries,List<Target> targets,HashSet<Road> lockedLanes,string country,bool compareAccess,bool reachVerified=false) {
            cancel.ThrowIfCancellationRequested();
            if(targets.Count==0) return null;
            turnState=turnState??TurnState.Empty;
            var preferred=targets;
            if(!compareAccess && targets.Count>1) {
                double threshold=Math.Sqrt(targets.Min(target=>target.DistanceSquared))+0.05;
                preferred=targets.Where(target=>target.DistanceSquared<=threshold*threshold).ToList();
            }
            Func<List<Target>,RoutePlan> search=goals=>{
                var result=FindRoute(current,offset,address,turnState,goals,lockedLanes,startLane,mode,maxSpeed,maxCost,cancel,
                    avoidTolls,avoidFerries,compareAccess,null,reachVerified:reachVerified);
                if(result==null) return null;
                if(country==null) {
                    if(mode==RouteMode.Fastest && compareAccess && world.Administration.Select(area=>area.CountryCode).Where(code=>code!="").Distinct().Take(2).Count()==2) {
                        var preference=new CheckpointPreference(world);
                        if(preference.HasUnmarkedCrossing(result,current,offset,cancel))
                            return FindRoute(current,offset,address,turnState,goals,lockedLanes,startLane,mode,maxSpeed,maxCost,
                                cancel,avoidTolls,avoidFerries,compareAccess,null,preference,reachVerified:true)??result;
                    }
                    return result;
                }
                if(TaxiService.StaysInCountry(world,result,country,current,offset)) return result;
                // Only pay the per-edge boundary lookup cost after a cross-border result.
                return FindRoute(current,offset,address,turnState,goals,lockedLanes,startLane,mode,maxSpeed,maxCost,cancel,avoidTolls,avoidFerries,compareAccess,
                    (road,start,end)=>TaxiService.InCountry(world,road,country,start,end),reachVerified:true);
            };
            var plan=search(preferred)??(preferred.Count<targets.Count ? search(targets) : null);
            if(plan!=null) {
                plan.Mode=mode;
                bool reverse=plan.Roads[0]==current.Back;
                if(reverse) plan.EstimatedSeconds=12;
                for(int i=0;i<plan.Roads.Length;i++) {
                    var road=plan.Roads[i];
                    double start=i==0 ? (reverse ? current.Length-offset : offset) : 0;
                    double end=i==plan.Roads.Length-1 ? plan.DestinationOffset : road.Length;
                    double meters=Math.Max(0,end-start);
                    plan.Meters+=road.Ferry==null ? meters : road.Ferry.Meters*meters/road.Length;
                    plan.EstimatedSeconds+=meters/TravelSpeed(road,maxSpeed);
                    if(i>0) {
                        plan.EstimatedSeconds+=TransitionSeconds(plan.Roads[i-1],road);
                        if(Drive.PermitEntry(plan.Roads[i-1],road)) plan.EstimatedSeconds+=PermitWaitSeconds;
                    }
                }
            }
            return plan;
        }
        internal static double TravelSpeed(Road road,double maxSpeed) {
            if(road.Ferry!=null) return road.Length/road.Ferry.Seconds;
            double speed=Math.Min(maxSpeed,road.Rules.Standard.Kph);
            if(Drive.AdvisoryKph(road)>0) speed=Math.Min(speed,Drive.AdvisoryKph(road));
            var surface=AudioMix.Classify(road.Surface);
            if(surface==RoadSound.Gravel || surface==RoadSound.Dirt) speed=Math.Min(speed,46.8);
            if((road.Context&RoadContext.Ford)!=0) speed=Math.Min(speed,16.2);
            return Math.Max(1,speed)/3.6;
        }
        internal static bool ConnectedLanes(Road from,Road to) {
            if(LaneConnections.Between(from,to)==null) return true;
            int last=Math.Max(0,from.Rules.Total);
            for(int lane=0;lane<=last;lane++)
                if(Drive.LockedLaneCanFollow(from,to,lane)) return true;
            return false;
        }
        internal static double TransitionSeconds(Road from,Road to) {
            double delay=0;
            if(from.Control!=null) switch(from.Control.Kind) {
                case ControlKind.Signal: delay+=6; break;
                case ControlKind.Stop: delay+=4; break;
                case ControlKind.Yield: delay+=2; break;
                case ControlKind.Pedestrian: delay+=2; break;
                case ControlKind.Railway: delay+=5; break;
            }
            if(Math.Abs(Drive.Angle(to.Angle-from.Angle))>0.35) delay+=3;
            if(from.To.Gate==EntranceGate.Timed && RoadLinks.GateAffects(from,to)) delay+=8;
            if(RoadToll.At(from,to)!=null) delay+=10;
            if(SpecialRoad.WholeReversible(to) && !SpecialRoad.SameCorridor(from,to)) delay+=8;
            return delay;
        }
        static bool Excluded(Road previous,Road edge,bool avoidTolls,bool avoidFerries) =>
            avoidFerries && edge.Ferry!=null ||
            avoidTolls && (RoadToll.At(previous,edge)!=null || edge.Toll!=null && previous.Toll==null);
        static bool MayReach(Road current,bool reverse,List<Target> targets,bool avoidTolls,bool avoidFerries,CancellationToken cancel) {
            // A small reverse search can rule out isolated roads before searching the whole network.
            const int probeLimit=4096;
            var seen=new HashSet<Road>();
            var queue=new Queue<Road>();
            foreach(var target in targets) {
                if(seen.Add(target.Edge)) queue.Enqueue(target.Edge);
                if(target.Edge.Back.Allowed && seen.Add(target.Edge.Back)) queue.Enqueue(target.Edge.Back);
            }
            while(queue.Count>0 && seen.Count<probeLimit) {
                cancel.ThrowIfCancellationRequested();
                var edge=queue.Dequeue();
                if(edge==current || reverse && edge==current.Back) return true;
                foreach(var link in edge.Back.To.Roads) {
                    var previous=link.Back;
                    if(previous==edge.Back || !previous.Allowed || seen.Contains(previous) ||
                        !RoadLinks.Legal(previous,edge) || Excluded(previous,edge,avoidTolls,avoidFerries)) continue;
                    if(previous==current || reverse && previous==current.Back) return true;
                    seen.Add(previous);
                    queue.Enqueue(previous);
                }
            }
            return seen.Count>=probeLimit;
        }
        internal const int PermitWaitSeconds=180;
        static RoutePlan FindRoute(Road current,double offset,Spot address,TurnState turnState,List<Target> targets,
            HashSet<Road> lockedLanes,int startLane,RouteMode mode,double maxSpeed,double maxCost,CancellationToken cancel,bool avoidTolls,bool avoidFerries,bool compareAccess,Func<Road,double,double,bool> permitted,CheckpointPreference checkpoint=null,bool reachVerified=false) {
            var pages=current.To.Pages;
            using(pages==null ? null : pages.Search())
                return Search(current,offset,address,turnState,targets,lockedLanes,startLane,mode,maxSpeed,maxCost,cancel,avoidTolls,avoidFerries,compareAccess,permitted,checkpoint,reachVerified);
        }
        static bool UseBounds(Road current,Spot address) {
            return current.To.Pages!=null && Square(current.To,address.X,address.Y)>=25000.0*25000;
        }
        static RoutePlan Search(Road current,double offset,Spot address,TurnState turnState,List<Target> targets,
            HashSet<Road> lockedLanes,int startLane,RouteMode mode,double maxSpeed,double maxCost,CancellationToken cancel,bool avoidTolls,bool avoidFerries,bool compareAccess,Func<Road,double,double,bool> permitted,CheckpointPreference checkpoint,bool reachVerified) {
            bool reverse=Drive.CanTurnAround(current,offset,turnState);
            RouteBounds.Estimate bounds=null;
            var pages=current.To.Pages;
            // The straight-line distance can be very short across a strait
            // even when the only way through is a distant ferry terminal.
            bool indexed=mode!=RouteMode.Existing && (UseBounds(current,address) ||
                pages?.Region!=null && targets.All(t=>t.Edge.To.Pages!=pages && t.Edge.Back.To.Pages!=pages));
            // A previous successful search proves the reverse probe would
            // pass. Always rerun the full restriction-aware forward search.
            if(!indexed && !reachVerified && !MayReach(current,reverse,targets,avoidTolls,avoidFerries,cancel)) return null;
            var starts=new HashSet<Road>(); LocalGroup(current,starts,cancel);
            var destinations=new HashSet<Road>();
            var goalRoads=new Dictionary<Road,Target>();
            foreach(var target in targets) {
                goalRoads[target.Edge]=target;
                if(target.Edge.Back.Allowed) goalRoads[target.Edge.Back]=target;
                LocalGroup(target.Edge,destinations,cancel);
            }
            double heuristicScale=mode==RouteMode.Fastest ? 3.6/Math.Max(1,maxSpeed) : 1;
            Func<Target,double> endpoint=t=>mode==RouteMode.Existing ? t.Penalty : compareAccess ? Math.Sqrt(t.DistanceSquared)*(mode==RouteMode.Fastest ? 0.8 : 5) : 0;
            Func<Road,double,double> weight=(edge,meters)=>mode==RouteMode.Fastest ? meters/TravelSpeed(edge,maxSpeed) : edge.Ferry==null ? meters : edge.Ferry.Meters*meters/edge.Length;
            bool terminalPermit=false;
            if(indexed) {
                var goals=new Dictionary<int,double>();
                foreach(var pair in goalRoads) {
                    var r=pair.Key; var t=pair.Value;
                    double arrival=r==t.Edge?t.Offset:r.Length-t.Offset;
                    // Every approach from a public road to a permit-only
                    // destination needs at least one entry. The cached reverse
                    // graph omits permit waits, so account for it once per goal.
                    bool permit=mode==RouteMode.Fastest && r.Access?.Permit==true;
                    terminalPermit|=permit;
                    goals[r.CacheId]=weight(r,arrival)+endpoint(t)+(permit ? PermitWaitSeconds : 0);
                }
                bounds=pages.Bounds(cancel).Calculate(goals,mode==RouteMode.Fastest,avoidTolls,avoidFerries,cancel,current.CacheId,reverse ? current.Back.CacheId : 0);
            }
            double minimumPenalty=targets.Min(t=>endpoint(t)-Math.Sqrt(t.DistanceSquared)*heuristicScale);
            var queue=new PriorityQueue<Entry,(double Score,long Order)>();
            var best=new Dictionary<(Road Edge,string Turns,bool Goal),Entry>();
            long order=0;
            Action<Spot,double,Road,TurnState,Entry,Target,double> visit=(p,cost,edge,turns,previous,target,arrival)=>{
                double remaining=target!=null ? 0 : bounds!=null ? bounds.Remaining(edge) : Math.Max(0,Math.Sqrt(Square(p,address.X,address.Y))*heuristicScale+minimumPenalty);
                // A vehicle already inside might reach the goal without paying
                // again. The forward transition is still the only actual charge.
                if(terminalPermit && edge.Access?.Permit==true) remaining=Math.Max(0,remaining-PermitWaitSeconds);
                if(double.IsPositiveInfinity(remaining) || cost+remaining>maxCost+0.001) return;
                if(checkpoint!=null) cost+=checkpoint.Penalty(edge,previous!=null ? 0 : edge==current ? offset : current.Length-offset,
                    target==null ? edge.Length : arrival);
                if(cost+remaining>maxCost+0.001) return;
                if(permitted!=null && !permitted(edge,previous!=null ? 0 : edge==current ? offset : current.Length-offset,target==null ? edge.Length : arrival)) return;
                var key=(edge,turns.Key,target!=null);
                Entry old;
                if(best.TryGetValue(key,out old)) {
                    if(old.Cost<=cost) return;
                    old.Superseded=true;
                }
                var entry=new Entry {Cost=cost,
                    Edge=edge,Turns=turns,Previous=previous,Goal=target,Arrival=arrival};
                best[key]=entry; queue.Enqueue(entry,(cost+remaining,order++));
            };
            Target direct;
            if(goalRoads.TryGetValue(current,out direct)) {
                double arrival=direct.Edge==current ? direct.Offset : current.Length-direct.Offset;
                if(arrival>=offset-0.01) visit(null,weight(current,Math.Max(0,arrival-offset))+endpoint(direct),current,turnState,null,direct,arrival);
            }
            if(reverse && goalRoads.TryGetValue(current.Back,out direct)) {
                double arrival=direct.Edge==current.Back ? direct.Offset : current.Length-direct.Offset;
                if(arrival>=current.Length-offset-0.01)
                    visit(null,weight(current.Back,Math.Max(0,arrival-current.Length+offset))+endpoint(direct)+(mode==RouteMode.Shortest ? 0 : 12),current.Back,TurnState.Empty,null,direct,arrival);
            }
            visit(current.To,weight(current,current.Length-offset),current,turnState,null,null,0);
            if(reverse) visit(current.Back.To,weight(current.Back,offset)+(mode==RouteMode.Shortest ? 0 : 12),current.Back,TurnState.Empty,null,null,0);
            while(queue.Count>0) {
                cancel.ThrowIfCancellationRequested();
                var next=queue.Dequeue();
                if(next.Superseded) continue;
                if(next.Goal!=null) {
                    var result=new List<Road>();
                    for(var item=next;item!=null;item=item.Previous) result.Add(item.Edge);
                    result.Reverse();
                    return new RoutePlan(address,result.ToArray(),next.Arrival,next.Goal,next.Turns);
                }
                foreach(var edge in next.Edge.To.Roads) {
                    if(edge==next.Edge.Back || !RoadLinks.Legal(next.Edge,edge)) continue;
                    if(Excluded(next.Edge,edge,avoidTolls,avoidFerries)) continue;
                    if(!ConnectedLanes(next.Edge,edge)) continue;
                    if(lockedLanes.Contains(next.Edge) && !Drive.LockedLaneCanFollow(next.Edge,edge,startLane)) continue;
                    if(Local(edge) && !starts.Contains(edge) && !destinations.Contains(edge)) continue;
                    if(Local(next.Edge) && !starts.Contains(next.Edge) && !Local(edge)) continue;
                    var turns=next.Turns.Advance(next.Edge,edge);
                    if(turns==null) continue;
                    double cost=next.Cost;
                    // Distance caps and shortest routes are measured in actual metres.
                    if(mode!=RouteMode.Shortest && Drive.PermitEntry(next.Edge,edge))
                        cost+=mode==RouteMode.Fastest ? PermitWaitSeconds : 1000;
                    if(mode==RouteMode.Fastest) cost+=TransitionSeconds(next.Edge,edge);
                    if(mode==RouteMode.Existing) {
                        if(SpecialRoad.WholeReversible(edge) && !SpecialRoad.SameCorridor(next.Edge,edge)) cost+=85;
                        if(next.Edge.To.Gate==EntranceGate.Timed && RoadLinks.GateAffects(next.Edge,edge)) cost+=75;
                        if(edge.Access!=null && edge.Access.Service) cost+=edge.Length*0.14;
                    }
                    Target target;
                    if(goalRoads.TryGetValue(edge,out target)) {
                        double arrival=edge==target.Edge ? target.Offset : edge.Length-target.Offset;
                        visit(null,cost+weight(edge,arrival)+endpoint(target),edge,turns,next,target,arrival);
                    }
                    visit(edge.To,cost+weight(edge,edge.Length),edge,turns,next,null,0);
                }
            }
            return null;
        }
    }
}


