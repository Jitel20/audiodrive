using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;
using System.Xml;

namespace AudioDrive {
    class GeoPoint {
        public double X,Y;
        public bool LoweredKerb;
    }
    // Report only whole percentage changes on long passes. No division,
    // formatting or IPC per junction and no progress during normal driving.
    struct NodeProgress {
        readonly Action<string> report;
        readonly int total;
        readonly string label;
        int next;
        internal NodeProgress(Action<string> report,int total,string label) {
            this.report=report; this.total=total; this.label=label;
            next=report==null || total<50000 ? int.MaxValue : 0;
        }
        internal void Update(int processed) {
            if(processed<next) return;
            int percent=(int)(processed*100L/total);
            next=(int)(((percent+1L)*total+99)/100);
            report(label+". "+percent+"%.");
        }
    }
    sealed class Spot : GeoPoint {
        sealed class PlaceData {
            public string Name,Address,Street,MapSource,OsmType;
            public Dictionary<string,string> Tags;
            public long OsmId;
        }
        PlaceData place;
        PlaceData Details { get { return place??(place=new PlaceData()); } }
        public string Name { get { return place==null ? "" : place.Name??""; } set { if(!string.IsNullOrEmpty(value)) Details.Name=value; else if(place!=null) place.Name=value; } }
        public string DisplayName => LandmarkCatalog.DisplayName(Name);
        public string Address { get { return place==null ? "" : place.Address??""; } set { if(!string.IsNullOrEmpty(value)) Details.Address=value; else if(place!=null) place.Address=value; } }
        public string Street { get { return place==null ? "" : place.Street??""; } set { if(!string.IsNullOrEmpty(value)) Details.Street=value; else if(place!=null) place.Street=value; } }
        public string MapSource { get { return place==null ? null : place.MapSource; } set { if(value!=null) Details.MapSource=value; else if(place!=null) place.MapSource=null; } }
        public Dictionary<string,string> Tags { get { return place==null ? null : place.Tags; } set { if(value!=null) Details.Tags=value; else if(place!=null) place.Tags=null; } }
        public long OsmId { get { return place==null ? 0 : place.OsmId; } set { if(value!=0) Details.OsmId=value; else if(place!=null) place.OsmId=0; } }
        public string OsmType { get { return place==null ? null : place.OsmType; } set { if(value!=null) Details.OsmType=value; else if(place!=null) place.OsmType=null; } }
        internal byte IndexKinds;
        public bool Choke,NarrowsAhead,Entrance,GateSideOnly,HasLevel,NoRailCrossing;
        sealed class PointOptions {
            internal RoadImpact Impact;
            internal RoadControl Control;
            internal string ExitSign;
            internal string ExitRef;
            internal double ChokeWidth;
            internal int PassingPriority;
            internal EntranceGate Gate;
            internal int Level;
            internal PlaceVoice Voice;
            internal double VoiceRadius;
        }
        PointOptions extra;
        PointOptions Extra { get { return extra??(extra=new PointOptions()); } }
        public RoadImpact Impact {
            get { return extra==null ? RoadImpact.None : extra.Impact; }
            set { if(extra!=null || value!=RoadImpact.None) Extra.Impact=value; }
        }
        public RoadControl Control {
            get { return extra==null ? null : extra.Control; }
            set { if(extra!=null || value!=null) Extra.Control=value; }
        }
        public string ExitSign {
            get { return extra==null ? null : extra.ExitSign; }
            set { if(extra!=null || value!=null) Extra.ExitSign=value; }
        }
        public string ExitRef {
            get { return extra==null ? null : extra.ExitRef; }
            set { if(extra!=null || value!=null) Extra.ExitRef=value; }
        }
        public double ChokeWidth {
            get { return extra==null ? 0 : extra.ChokeWidth; }
            set { if(extra!=null || value!=0) Extra.ChokeWidth=value; }
        }
        public int PassingPriority {
            get { return extra==null ? 0 : extra.PassingPriority; }
            set { if(extra!=null || value!=0) Extra.PassingPriority=value; }
        }
        public EntranceGate Gate {
            get { return extra==null ? EntranceGate.None : extra.Gate; }
            set { if(extra!=null || value!=EntranceGate.None) Extra.Gate=value; }
        }
        public int Level {
            get { return extra==null ? 0 : extra.Level; }
            set { if(extra!=null || value!=0) Extra.Level=value; }
        }
        public PlaceVoice Voice {
            get { return extra==null ? PlaceVoice.None : extra.Voice; }
            set { if(extra!=null || value!=PlaceVoice.None) Extra.Voice=value; }
        }
        public double VoiceRadius {
            get { return extra==null ? 0 : extra.VoiceRadius; }
            set { if(extra!=null || value!=0) Extra.VoiceRadius=value; }
        }
        internal long NetworkId;
        // The disk directory stores only coordinates, network ID and road page.
        // Preserve every other populated field in the ordinary object graph.
        internal bool HasJunctionDetails => place!=null || extra!=null || IndexKinds!=0 ||
            LoweredKerb || Choke || NarrowsAhead || Entrance || GateSideOnly || HasLevel || NoRailCrossing;
        // Most points are backed by exactly one of a list, an import store
        // or a page directory. Only regional joins and docks need both the
        // original directory and an override that survives page eviction.
        sealed record JoinedRoads(WorldCache.Pages Owner,List<Road> Edges);
        internal WorldCache.Pages Pages => roads as WorldCache.Pages ?? (roads as JoinedRoads)?.Owner;
        [NonSerialized] internal int Ordinal;
        internal int Page;
        internal void Attach(WorldCache.Pages pages,int ordinal) {
            roads=pages; Ordinal=ordinal;
        }
        internal void ReleaseImportedRoads(int page) { roads=null; Page=page; }
        [NonSerialized] object roads;
        internal void Restore(List<Road> list) {
            roads=Pages is {} owner ? new JoinedRoads(owner,list) : list;
        }
        // Page is unused until the tile is written. While roads refers to an
        // import store it holds the slot index instead of the persistent page.
        internal ImportRoadStore.Links? Link => roads is ImportRoadStore store ? new ImportRoadStore.Links(store,Page) : null;
        internal void Compact(ImportRoadStore store,int index) { roads=store; Page=index; }
        public bool HasRoads => Pages!=null ? Page>0 : roads is ImportRoadStore or List<Road> { Count:>0 };
        public List<Road> Roads {
            get {
                if(roads is WorldCache.Pages pages) return pages.At(this);
                if(roads is JoinedRoads joined) return joined.Edges;
                if(Link is {} link) roads=link.ReadEdges();
                return (List<Road>)(roads??(roads=new List<Road>(2)));
            }
        }
    }

    sealed class Road {
        [NonSerialized] internal int CacheId;
        public Spot To;
        public string Name, Surface;
        public bool NameIsReference;
        public long WayId;
        public double Length, Angle, HalfWidth;
        public double Axis(double offset) { return AxisStart+(AxisEnd-AxisStart)*Math.Max(0,Math.Min(1,offset/Length)); }
        internal bool DirectionAllowed;
        public bool Allowed {
            get { return DirectionAllowed && (Access==null || Access.Available); }
            set { DirectionAllowed=value; }
        }
        public bool Motorway, ResidentialStreet;
        public bool MappedForward;
        public bool ReversibleForward;
        public int TrafficSide,Layer;
        public bool AtWayStart,WayEnd,HasLayer;
        public RoadAccess Access;
        public RoadContext Context;
        public RoadImpact EndImpact;
        public LaneRule Rules;
        public Road Back;
        public RoadFeatures Features;
        sealed class RoadOptions {
            internal double AxisStart;
            internal double AxisEnd;
            internal long ReversibleGroup;
            internal FerryInfo Ferry;
            internal List<SpeedCamera> Cameras;
            internal RoadControl Control;
            internal List<TurnPath> Turns;
            internal Dictionary<Road,LaneConnections> Connections;
            internal RoadToll Toll;
            internal RoadToll TollAtEnd;
        }
        RoadOptions extra;
        // Only detached, temporary import pairs are ever reset. Their two
        // endpoints are filled in again by Connect and Style.Restore.
        internal void ResetImportState() {
            extra=null;
            MappedForward=ReversibleForward=HasLayer=NameIsReference=false;
            Access=null;
            CacheId=0;
        }
        internal bool PlainSegment {
            get { return extra==null && EndImpact==RoadImpact.None && RoadLinks.Level(this)==0 &&
                !SpecialRoad.Reversible(this); }
        }
        RoadOptions Extra { get { return extra??(extra=new RoadOptions()); } }
        public double AxisStart {
            get { return extra==null ? 0 : extra.AxisStart; }
            set { if(extra!=null || value!=0) Extra.AxisStart=value; }
        }
        public double AxisEnd {
            get { return extra==null ? 0 : extra.AxisEnd; }
            set { if(extra!=null || value!=0) Extra.AxisEnd=value; }
        }
        public long ReversibleGroup {
            get { return extra==null ? 0 : extra.ReversibleGroup; }
            set { if(extra!=null || value!=0) Extra.ReversibleGroup=value; }
        }
        public FerryInfo Ferry {
            get { return extra==null ? null : extra.Ferry; }
            set { if(extra!=null || value!=null) Extra.Ferry=value; }
        }
        public List<SpeedCamera> Cameras {
            get { return extra==null ? null : extra.Cameras; }
            set { if(extra!=null || value!=null) Extra.Cameras=value; }
        }
        public RoadControl Control {
            get { return extra==null ? null : extra.Control; }
            set { if(extra!=null || value!=null) Extra.Control=value; }
        }
        public List<TurnPath> Turns {
            get { return extra==null ? null : extra.Turns; }
            set { if(extra!=null || value!=null) Extra.Turns=value; }
        }
        public Dictionary<Road,LaneConnections> Connections {
            get { return extra==null ? null : extra.Connections; }
            set { if(extra!=null || value!=null) Extra.Connections=value; }
        }
        public RoadToll Toll {
            get { return extra==null ? null : extra.Toll; }
            set { if(extra!=null || value!=null) Extra.Toll=value; }
        }
        public RoadToll TollAtEnd {
            get { return extra==null ? null : extra.TollAtEnd; }
            set { if(extra!=null || value!=null) Extra.TollAtEnd=value; }
        }
    }
    sealed class World {
        public World() {}
        // The worker never drives on its temporary graph. Share only what
        // the text and place builders read, without cloning alias lists.
        World(World source) {
            DiskAddresses=source.DiskAddresses;
            DiskPlaces=source.DiskPlaces;
            StreetAliases=source.StreetAliases;
        }
        internal World SearchView() => new World(this);
        [NonSerialized] internal RegionalMap[] Regions;
        [NonSerialized] internal byte[] LinkData;
        [NonSerialized] internal Stream LinkStream;
        public TransitIndex Transit=new TransitIndex();
        // Keep the List in its original field order for existing world snapshots.
        internal readonly List<Spot> JunctionData=new();
        [NonSerialized] internal IReadOnlyList<Spot> JoinedJunctions;
        public IReadOnlyList<Spot> Junctions => JoinedJunctions??JunctionData;
        public readonly List<Spot> Places=new List<Spot>();
        internal readonly HashSet<Tuple<string,long>> LongDistanceStops=new HashSet<Tuple<string,long>>();
        public readonly List<Spot> Addresses=new List<Spot>();
        public readonly List<Spot> NamedPlaces=new List<Spot>();
        public readonly Dictionary<string,List<StreetNames>> StreetAliases=new Dictionary<string,List<StreetNames>>(StringComparer.Ordinal);

        public void AddStreetNames(StreetNames street) {
            foreach(var key in street.Names.Select(RoutePlan.StreetKey).Where(k=>k!="").Distinct()) {
                List<StreetNames> entries;
                if(!StreetAliases.TryGetValue(key,out entries)) StreetAliases.Add(key,entries=new List<StreetNames>());
                entries.Add(street);
            }
        }
        public readonly List<Spot> Entrances=new List<Spot>();
        public Spot Start;
        public MapLocation Location;
        public readonly List<Spot> Localities=new List<Spot>();
        public readonly List<AdministrativeArea> Administration=new List<AdministrativeArea>();
        public readonly BarrierMap Barriers=new BarrierMap();
        public readonly AcousticMap Acoustics=new AcousticMap();
        public readonly AudibleTracks Tracks=new AudibleTracks();
        internal bool HasTolls,HasAdvisories;
        readonly Dictionary<long,List<Spot>> cells=new Dictionary<long,List<Spot>>(GridComparer);
        Dictionary<long,List<int>> roadCells=new Dictionary<long,List<int>>(GridComparer);
        SpatialCellStore<int> diskRoadCells;
        readonly List<Spot> longRoadNodes=new List<Spot>();
        readonly Dictionary<long,List<AdministrativeArea>> areaCells=new Dictionary<long,List<AdministrativeArea>>(GridComparer);
        readonly List<AdministrativeArea> largeAreas=new List<AdministrativeArea>();
        [NonSerialized] Dictionary<AdministrativeArea,int> areaOrder;
        int indexedAreas=-1;
        bool roadsIndexed;
        readonly Dictionary<long,List<Spot>> addressCells=new Dictionary<long,List<Spot>>(GridComparer);
        internal RoadTagStore DiskRoadTags;
        readonly Dictionary<long,Dictionary<string,string>> roadTags=new Dictionary<long,Dictionary<string,string>>();
        internal void AddRoadTags(long id,Dictionary<string,string> tags) {
            if(DiskRoadTags!=null) DiskRoadTags.Add(id,tags);
            else if(!roadTags.ContainsKey(id)) roadTags.Add(id,new Dictionary<string,string>(tags));
        }
        internal Dictionary<string,string> RoadTags(long id) {
            if(DiskRoadTags!=null) return DiskRoadTags.Read(id);
            if(Regions!=null) foreach(var region in Regions) {
                var result=region.Tags(id);
                if(result!=null) return result;
            }
            Dictionary<string,string> tags;
            return roadTags.TryGetValue(id,out tags) ? tags : null;
        }
        internal AddressStore DiskAddresses,DiskPlaces;
        internal PlaceSearchIndex PlaceSearch;
        internal TextSearchIndex AddressSearch,NameSearch;
        internal void OpenSearchIndexes(string path,bool parallel=false,Action<string> progress=null) {
            if(DiskAddresses==null || DiskPlaces==null) return;
            // Both builders can report from their own threads. Keep a single
            // coherent status for Space, and serialize writes to the worker pipe.
            var status=new string[2];
            Action<int> Track(int index,string label) {
                if(progress==null) return null;
                return percent=>{
                    lock(status) {
                        status[index]=label+(percent==100 ? GameLanguage.Text(" — запись индекса"," — writing index")
                            : GameLanguage.Text($" — прочитано {percent}%",$" — {percent}% read"));
                        progress(string.Join(". ",status.Where(s=>s!=null))+".");
                    }
                };
            }
            void Finished(int index) { lock(status) status[index]=null; }
            void Addresses() {
                try { AddressSearch=TextSearchIndex.Open(path+TextSearchIndex.Suffix,DiskAddresses,this,
                    Track(0,GameLanguage.Text("Адреса","Addresses"))); }
                catch(IOException) {} catch(UnauthorizedAccessException) {} catch(InvalidDataException) {}
                finally { Finished(0); }
            }
            // Only independent files may be built concurrently. PlaceSearch
            // also writes names on a cold scan, so open that directory last.
            // Cache-miss tracking in the parent belongs to the calling thread.
            var task=parallel && MapPreparation.Current==null ? System.Threading.Tasks.Task.Run(Addresses) : null;
            try {
                try { PlaceSearch=PlaceSearchIndex.Open(path+".places-v1.bin"+PlaceSearchIndex.Suffix,DiskPlaces,this,
                    Track(1,GameLanguage.Text("Объекты карты","Map features"))); }
                catch(IOException) {} catch(UnauthorizedAccessException) {} catch(InvalidDataException) {}
                finally { Finished(1); }
                if(task==null) Addresses();
                try { NameSearch=TextSearchIndex.Open(path+".places-v1.bin"+TextSearchIndex.NameSuffix,DiskPlaces,this,
                    Track(1,GameLanguage.Text("Названия","Place names"))); }
                catch(IOException) {} catch(UnauthorizedAccessException) {} catch(InvalidDataException) {}
                finally { Finished(1); }
            } finally { task?.GetAwaiter().GetResult(); }
        }
        internal IEnumerable<Spot> PlacesFor(IEnumerable<string> keys,double x,double y,double radius,System.Threading.CancellationToken cancel=default) {
            cancel.ThrowIfCancellationRequested();
            return PlaceSearch==null ? Around(x,y,radius) : PlaceSearch.Near(keys,x,y,radius,cancel);
        }
        internal IEnumerable<Spot> AllPlaces { get { return DiskPlaces==null ? Places : DiskPlaces.All().Where(p=>(p.IndexKinds&1)!=0); } }
        internal IEnumerable<Spot> AllLandmarks { get { return DiskPlaces==null ? Places.Concat(NamedPlaces).Distinct() : DiskPlaces.All().Where(p=>(p.IndexKinds&3)!=0); } }
        internal IEnumerable<Spot> AllNamedPlaces { get { return DiskPlaces==null ? NamedPlaces : DiskPlaces.All().Where(p=>(p.IndexKinds&2)!=0); } }
        internal IEnumerable<Spot> AllEntrances { get { return DiskPlaces==null ? Entrances : DiskPlaces.All().Where(p=>(p.IndexKinds&4)!=0); } }
        internal IEnumerable<Spot> EntrancesNear(double x,double y,double radius) {
            if(DiskPlaces==null) return Entrances.Where(p=>MapLocation.Distance(p,x,y)<=radius);
            if(PlaceSearch!=null) return PlaceSearch.Near(new[]{"entrance"},x,y,radius);
            return DiskPlaces.Around(x,y,radius).Where(p=>(p.IndexKinds&4)!=0 && MapLocation.Distance(p,x,y)<=radius);
        }
        public IEnumerable<Spot> AllAddresses { get { return DiskAddresses==null ? Addresses : DiskAddresses.All(); } }
        internal void AddAddress(Spot point) {
            if(DiskAddresses==null) Addresses.Add(point); else DiskAddresses.Add(point);
        }
        sealed class GridKeyComparer : IEqualityComparer<long> {
            public bool Equals(long a,long b) { return a==b; }
            public int GetHashCode(long key) {
                // The default long hash XORs the coordinates, clustering large grids into very few buckets.
                unchecked {
                    ulong value=(ulong)key;
                    value=(value^(value>>33))*0xff51afd7ed558ccdUL;
                    return (int)(value^(value>>33));
                }
            }
        }
        internal static readonly IEqualityComparer<long> GridComparer=new GridKeyComparer();
        internal static long GridKey(int x,int y) { return ((long)x<<32)|(uint)y; }
        static int Cell(double value) { return (int)Math.Floor(value/250); }
        readonly Dictionary<long,List<Spot>> localityCells=new Dictionary<long,List<Spot>>(GridComparer);
        internal IEnumerable<Spot> NearbyLocalities(double x,double y) {
            for(int i=(int)Math.Floor((x-5000)/5000);i<=(int)Math.Floor((x+5000)/5000);i++)
                for(int j=(int)Math.Floor((y-5000)/5000);j<=(int)Math.Floor((y+5000)/5000);j++) {
                    List<Spot> points;
                    if(localityCells.TryGetValue(GridKey(i,j),out points)) foreach(var point in points) yield return point;
                }
        }
        public void Index() => Index(null);
        internal void Index(Action<string> progress) {
            cells.Clear();
            addressCells.Clear();
            foreach(var spot in Places) AddTo(cells,spot);
            foreach(var spot in Addresses) AddTo(addressCells,spot);
            localityCells.Clear();
            foreach(var point in Localities.Where(p=>MapLocation.Tag(p.Tags,"place") is "city" or "town" or "village" or "hamlet" or "isolated_dwelling")) {
                long key=GridKey((int)Math.Floor(point.X/5000),(int)Math.Floor(point.Y/5000));
                List<Spot> points; if(!localityCells.TryGetValue(key,out points)) localityCells.Add(key,points=new List<Spot>());
                points.Add(point);
            }
            if(Regions==null) IndexRoads(progress);
            IndexAreas();
        }
        static int AreaCell(double coordinate) { return (int)Math.Floor(coordinate/20000); }
        void IndexAreas() {
            areaOrder=null;
            areaCells.Clear(); largeAreas.Clear();
            foreach(var area in Administration) {
                int left=AreaCell(area.Left),right=AreaCell(area.Right),bottom=AreaCell(area.Bottom),top=AreaCell(area.Top);
                if((long)(right-left+1)*(top-bottom+1)>64) { largeAreas.Add(area); continue; }
                for(int i=left;i<=right;i++) for(int j=bottom;j<=top;j++) {
                    long key=GridKey(i,j);
                    List<AdministrativeArea> group;
                    if(!areaCells.TryGetValue(key,out group)) areaCells.Add(key,group=new List<AdministrativeArea>());
                    group.Add(area);
                }
            }
            indexedAreas=Administration.Count;
        }
        Dictionary<AdministrativeArea,int> AreaOrder() {
            var order=new Dictionary<AdministrativeArea,int>(Administration.Count);
            for(int i=0;i<Administration.Count;i++) order.TryAdd(Administration[i],i);
            return order;
        }
        internal IEnumerable<AdministrativeArea> AreasAt(double x,double y,bool countriesOnly=false) {
            bool Matches(AdministrativeArea area) => (!countriesOnly || area.CountryCode!="") && area.Contains(x,y);
            if(indexedAreas!=Administration.Count) return Administration.Where(Matches);
            if(!areaCells.TryGetValue(GridKey(AreaCell(x),AreaCell(y)),out var nearby)) return largeAreas.Where(Matches);
            if(largeAreas.Count==0) return nearby.Where(Matches);
            // Both inputs are in source order. Restore that order on overlaps
            // without a linear search through every district for each match.
            var order=System.Threading.LazyInitializer.EnsureInitialized(ref areaOrder,AreaOrder);
            return largeAreas.Concat(nearby).Where(Matches).OrderBy(area=>order[area]);
        }
        void IndexRoads(Action<string> progress=null) {
            roadCells.Clear(); longRoadNodes.Clear();
            var visited=new HashSet<long>();
            var report=new NodeProgress(progress,Junctions.Count,
                GameLanguage.Text("Индексирую дороги для поиска поблизости","Indexing nearby roads"));
            for(int ordinal=0;ordinal<Junctions.Count;ordinal++) {
                report.Update(ordinal);
                var node=Junctions[ordinal];
                visited.Clear();
                var link=node.Link;
                var edges=link==null ? node.Roads : null;
                int arc=link?.First??0;
                for(int n=0;link==null ? n<edges.Count : arc!=0;n++) {
                    if(link==null && edges[n].Ferry!=null) continue;
                    var end=link==null ? edges[n].To : link.Value.NextPoint(ref arc);
                    int left=Cell(Math.Min(node.X,end.X)),right=Cell(Math.Max(node.X,end.X));
                    int bottom=Cell(Math.Min(node.Y,end.Y)),top=Cell(Math.Max(node.Y,end.Y));
                    if((long)(right-left+1)*(top-bottom+1)>16) { longRoadNodes.Add(node); longRoadNodes.Add(end); continue; }
                    for(int i=left;i<=right;i++) for(int j=bottom;j<=top;j++) {
                        long key=GridKey(i,j);
                        if(!visited.Add(key)) continue;
                        List<int> list;
                        if(!roadCells.TryGetValue(key,out list)) roadCells.Add(key,list=new List<int>());
                        list.Add(ordinal);
                    }
                }
            }
            roadsIndexed=true;
        }
        internal IEnumerable<Spot> RoadsNear(double x,double y,double radius,RegionalMap projection=null) {
            if(Regions!=null && radius<=50000)
                return Regions.SelectMany(r=>r.RoadsNear(x,y,radius)).Distinct();
            if(!roadsIndexed || radius>50000 || double.IsInfinity(radius)) return Junctions;
            var found=new HashSet<Spot>();
            for(int i=Cell(x-radius);i<=Cell(x+radius);i++) for(int j=Cell(y-radius);j<=Cell(y+radius);j++) {
                List<int> list;
                long key=GridKey(i,j);
                // Never expand a failed local lookup into a scan of every road page.
                bool present=diskRoadCells==null ? roadCells.TryGetValue(key,out list) :
                    diskRoadCells.TryGet(key,out list,optional:true);
                if(present) foreach(int ordinal in list) {
                    if((uint)ordinal>=(uint)Junctions.Count) {
                        diskRoadCells?.InvalidReference();
                        return Array.Empty<Spot>();
                    }
                    found.Add(Junctions[ordinal]);
                }
            }
            // Long road endpoints are already in the selection's coordinate system.
            if(projection!=null) { x=projection.X(x); y=projection.Y(y); radius*=Math.Max(1,projection.Scale); }
            // Check endpoint bounds without pulling remote road blocks into the local cache.
            for(int i=0;i<longRoadNodes.Count;i+=2) {
                var node=longRoadNodes[i]; var end=longRoadNodes[i+1];
                if(Math.Min(node.X,end.X)<=x+radius && Math.Max(node.X,end.X)>=x-radius &&
                   Math.Min(node.Y,end.Y)<=y+radius && Math.Max(node.Y,end.Y)>=y-radius) found.Add(node);
            }
            return found;
        }
        internal void UseSpatialDisk(string path,bool build,bool repair=false,Action<string> progress=null) {
            string roadsPath=path+".roads-v1.bin";
            if(build) SpatialCellStore<int>.Save(roadsPath,roadCells,(writer,ordinal)=>writer.Write(ordinal));
            try { diskRoadCells=new SpatialCellStore<int>(roadsPath,reader=>reader.ReadInt32(),optional:true); }
            catch(Exception error) when(!build && (error is IOException or InvalidDataException)) {
                if(MapPreparation.Current!=null) throw;
                IndexRoads();
                SpatialCellStore<int>.Save(roadsPath,roadCells,(writer,ordinal)=>writer.Write(ordinal));
                diskRoadCells=new SpatialCellStore<int>(roadsPath,reader=>reader.ReadInt32(),optional:true);
            }
            roadCells=new Dictionary<long,List<int>>(GridComparer);
            // The layers have separate cell stores. Keep the two largest temporary
            // dictionaries sequential on machines with limited free memory.
            void SaveBarriers() => OpenLayer(Barriers.UseDisk,path+".barriers-v1.bin");
            void SaveAcoustics() => OpenLayer(Acoustics.UseDisk,path+".acoustic-v1.bin");
            if(build && Environment.ProcessorCount>=4 && WorldCache.CanBuildLayersInParallel()) {
                progress?.Invoke(GameLanguage.Text("Сохраняю препятствия и звуковые зоны.","Saving barriers and ambient sound zones."));
                var acoustic=System.Threading.Tasks.Task.Run(SaveAcoustics);
                try { SaveBarriers(); }
                finally { acoustic.GetAwaiter().GetResult(); }
            } else {
                if(build) progress?.Invoke(GameLanguage.Text("Сохраняю препятствия.","Saving barriers."));
                SaveBarriers();
                if(build) progress?.Invoke(GameLanguage.Text("Сохраняю звуковые зоны.","Saving ambient sound zones."));
                SaveAcoustics();
            }
            if(build) progress?.Invoke(GameLanguage.Text("Сохраняю рельсовые пути.","Saving rail and tram tracks."));
            OpenLayer(Tracks.UseDisk,path+".tracks-v2.bin");
            void OpenLayer(Action<string,bool> open,string layer) {
                try { open(layer,build); }
                catch(Exception error) when(repair && (error is IOException or InvalidDataException)) {
                    open(layer,true);
                }
            }
        }
        internal void ImportPlace(Spot point,bool place,bool named,bool entrance=false) {
            if(!place && !named && !entrance) return;
            if(DiskPlaces!=null) {
                point.IndexKinds=(byte)((place ? 1 : 0)|(named ? 2 : 0)|(entrance ? 4 : 0));
                DiskPlaces.Add(point);
                return;
            }
            if(place) Places.Add(point);
            if(named) NamedPlaces.Add(point);
            if(entrance) Entrances.Add(point);
        }
        internal void MovePlacesToDisk(AddressStore store) {
            if(store==null) return;
            if(store.IsBuilding) {
                foreach(var point in Places) point.IndexKinds|=1;
                foreach(var point in NamedPlaces) point.IndexKinds|=2;
                foreach(var point in Entrances) point.IndexKinds|=4;
                foreach(var point in Places.Concat(NamedPlaces).Concat(Entrances).Distinct()) store.Add(point);
                store.Complete(DiskAddresses.Latitude,DiskAddresses.Longitude,this);
            }
            DiskPlaces=store;
            Places.Clear(); NamedPlaces.Clear(); Entrances.Clear(); cells.Clear();
        }
        static void AddTo(Dictionary<long,List<Spot>> cells,Spot spot) {
            var key=GridKey(Cell(spot.X),Cell(spot.Y));
            List<Spot> group;
            if(!cells.TryGetValue(key,out group)) cells.Add(key,group=new List<Spot>());
            group.Add(spot);
        }
        public IEnumerable<Spot> Around(double x,double y,double radius=250,bool placesOnly=true) {
            if(placesOnly && DiskPlaces!=null) {
                foreach(var point in DiskPlaces.AroundCached(x,y,radius)) if((point.IndexKinds&1)!=0) yield return point;
                yield break;
            }
            if(!placesOnly && DiskAddresses!=null) {
                foreach(var point in DiskAddresses.Around(x,y,radius)) yield return point;
                yield break;
            }
            var index=placesOnly ? cells : addressCells;
            for(int i=Cell(x-radius);i<=Cell(x+radius);i++)
                for(int j=Cell(y-radius);j<=Cell(y+radius);j++) {
                    List<Spot> group;
                    if(index.TryGetValue(GridKey(i,j),out group))
                        foreach(var p in group) yield return p;
                }
        }
    }

    sealed class MapFileException : IOException {
        public readonly string FilePath;
        public MapFileException(string file,Exception cause) : base(Path.GetFileName(file)+": "+cause.Message,cause) { FilePath=file; }
    }

    sealed partial class MapImport {
        internal sealed class Way {
            public long Id;
            public Dictionary<string,string> Tags;
            public int File;
            public long[] Nodes;
            public string Name,Surface,Place,Address,Street,SearchName;
            public StreetNames Aliases;
            public bool NameIsReference;
            public int Direction, Layer,TrafficSide;
            public RoadContext Context;
            public TrackKind Track;
            public int TrackLevel;
            public bool TrackSilent;
            public WayTraffic Traffic;
            public RoadToll ForwardToll,BackwardToll;
            public RoadFeatures Forward, Backward;
            public double HalfWidth;
            public bool Drive,Motorway,LinearZone,ResidentialStreet,Barrier;
            public bool BarrierKerb,HasLayer,HasClippedNodes;
            public RoadAccess ForwardAccess,BackwardAccess;
            public PlaceVoice Voice;
            public Surrounding? Zone;
        }
        readonly List<Way> ways=new List<Way>();
        FileStream waySpool;
        BinaryWriter wayWriter,joinWriter;
        static void WriteSpoolWay(BinaryWriter output,int file,string side,long id,long[] refs,Dictionary<string,string> tags) {
            output.Write(file);
            output.Write(side??"");
            output.Write(id);
            output.Write(refs.Length);
            long previous=0;
            foreach(long reference in refs) { Delta(output,reference,previous); previous=reference; }
            WriteTags(output,tags);
        }
        Way replayedWay;
        bool replayingWays;

        internal static FileStream OpenWaySpool(int bufferSize=262144) {
            string path=Path.Combine(Path.GetTempPath(),"AudioDrive-ways-"+Guid.NewGuid().ToString("N")+".bin");
            return new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,bufferSize,FileOptions.DeleteOnClose);
        }
        IEnumerable<Way> ReadWays(bool consume=false) {
            if(!consume && layers!=null) {
                for(int i=0;i<layers.Length;i++)
                    foreach(var way in ReadSeams(SeamPath(layers[i]),i)) yield return way;
                yield break;
            }
            if(consume && layers!=null) {
                for(int i=0;i<layers.Length;i++) {
                    foreach(var way in LayerWays(layers[i],i)) yield return way;
                    EndRegion();
                }
                yield break;
            }
            if(waySpool==null && layers==null) {
                for(int i=0;i<ways.Count;i++) {
                    var way=ways[i];
                    if(consume) ways[i]=null;
                    yield return way;
                }
                yield break;
            }
            var writer=consume ? wayWriter : joinWriter;
            writer.Flush();
            var spool=writer.BaseStream;
            spool.Position=0;
            int previousFile=fileIndex;
            string previousSide=drivingSide;
            replayingWays=true;
            try {
                using(var input=new BinaryReader(spool,Encoding.UTF8,true)) {
                    while(spool.Position<spool.Length) {
                        fileIndex=input.ReadInt32();
                        drivingSide=input.ReadString();
                        long id=input.ReadInt64();
                        var refs=new long[ReadCount(input,10000000)];
                        for(int i=0;i<refs.Length;i++) refs[i]=Delta(input,i==0 ? 0 : refs[i-1]);
                        replayedWay=null;
                        AddWay(id,refs,ReadTags(input));
                        if(replayedWay!=null) yield return replayedWay;
                    }
                }
            } finally {
                replayingWays=false;
                replayedWay=null;
                fileIndex=previousFile;
                drivingSide=previousSide;
            }
        }
        // References are partitioned while ways are read. Only one partition
        // needs a full dictionary at a time, including on the very first import.
        // Keep each hash bucket contiguous in the temporary file. The slot
        // is independent of bucket order and preserves OSM insertion order.
        sealed class NodeShard : IDisposable {
            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack=4)]
            struct Entry { internal long Id; internal int Slot; }
            const int EntrySize=12;
            readonly MemoryMappedViewAccessor entries;
            readonly int[] starts;
            readonly int offsetMask;
            internal readonly GeoPoint[] Roads;
            int Bin(long id,out int bit) {
                ulong x=unchecked((ulong)id);
                x=unchecked((x^(x>>32))*11400714819323198485UL);
                // Small shards use the high byte for a membership filter.
                // A hit still requires the exact 64-bit ID on disk.
                bit=(1<<(24+(int)((x>>26)&7))) & ~offsetMask;
                return (int)((x>>32)%(uint)(starts.Length-1));
            }
            internal NodeShard(FileStream file,Dictionary<long,GeoPoint> source,ref int geometry) {
                int n=source.Count;
                offsetMask=n<=0x00ffffff ? 0x00ffffff : -1;
                starts=new int[2+(n-1)/2];
                int roadCount=0;
                foreach(var pair in source) {
                    if(pair.Value!=null) roadCount++;
                    starts[Bin(pair.Key,out _)]++;
                }
                int end=0;
                for(int i=0;i<starts.Length;i++) starts[i]=end+=starts[i];
                Roads=new GeoPoint[roadCount];
                Array.Fill(Roads,RoadPending);
                int firstGeometry=geometry;
                geometry=checked(geometry+(n-roadCount));
                long bytes=(long)n*EntrySize;
                file.Position=0;
                file.SetLength(bytes);
                using var map=MemoryMappedFile.CreateFromFile(file,null,bytes,MemoryMappedFileAccess.ReadWrite,
                    HandleInheritability.None,true);
                using(var output=map.CreateViewAccessor(0,bytes,MemoryMappedFileAccess.Write)) {
                    // Preserve the original insertion order for road junctions.
                    int road=0,other=firstGeometry;
                    foreach(var pair in source) {
                        int slot=pair.Value!=null ? road++ : ~other++;
                        int bin=Bin(pair.Key,out int bit);
                        int i=(--starts[bin])&offsetMask;
                        starts[bin]|=bit;
                        long offset=(long)i*EntrySize;
                        var entry=new Entry {Id=pair.Key,Slot=slot};
                        output.Write(offset,ref entry);
                    }
                }
                entries=map.CreateViewAccessor(0,bytes,MemoryMappedFileAccess.Read);
            }
            public void Dispose() => entries.Dispose();
            internal bool Find(long id,out int slot) {
                int bin=Bin(id,out int bit);
                int start=starts[bin];
                if((start&bit)==bit) {
                    int end=starts[bin+1]&offsetMask;
                    for(int i=start&offsetMask;i<end;i++) {
                        long pos=(long)i*EntrySize;
                        entries.Read(pos,out Entry entry);
                        if(entry.Id!=id) continue;
                        slot=entry.Slot;
                        return true;
                    }
                }
                slot=0; return false;
            }
        }
        internal sealed class ImportNodes : IDisposable {
            BinaryWriter[] references;
            NodeShard[] frozen;
            FileStream scratch;
            MemoryMappedFile mapping;
            MemoryMappedViewAccessor view;
            // Never depend on the initial contents of a newly extended file.
            // The two bitmaps distinguish missing nodes, (0,0), and lowered kerbs.
            System.Collections.BitArray present,loweredKerbs;
            struct Coordinate { internal double X,Y; }
            const int Stride=16;
            const int ReferenceSize=9;
            internal ImportNodes(bool spill=false) {
                if(spill) references=new BinaryWriter[buckets.Length];
            }
            void Record(long id,bool road) {
                // IDs can be negative in clipped extracts. Keep all 64 bits.
                var output=references[Shard(id)]??=new BinaryWriter(OpenWaySpool(32768));
                Span<byte> record=stackalloc byte[ReferenceSize];
                BinaryPrimitives.WriteInt64LittleEndian(record,id);
                record[8]=road ? (byte)1 : (byte)0;
                output.Write(record);
            }
            static int Shard(long id) { return (int)((id^(id>>32))&63); }
            internal void Freeze(Action<string> progress) {
                if(references==null) return;
                int count=0;
                frozen=new NodeShard[buckets.Length];
                var unique=new Dictionary<long,GeoPoint>();
                var records=new byte[ReferenceSize*8192];
                int completed=0,total=references.Count(r=>r!=null);
                for(int i=0;i<references.Length;i++) {
                    if(references[i]==null) continue;
                    using var output=references[i];
                    output.Flush();
                    var file=(FileStream)output.BaseStream;
                    file.Position=0;
                    unique.Clear();
                    long remaining=file.Length;
                    if(remaining%ReferenceSize!=0) throw new InvalidDataException("Node reference size");
                    while(remaining>0) {
                        int used=(int)Math.Min(remaining,records.Length);
                        file.ReadExactly(records,0,used);
                        for(int offset=0;offset<used;offset+=ReferenceSize) {
                            long id=BinaryPrimitives.ReadInt64LittleEndian(records.AsSpan(offset));
                            if(records[offset+8]!=0) unique[id]=RoadPending;
                            else unique.TryAdd(id,null);
                        }
                        remaining-=used;
                    }
                    frozen[i]=new NodeShard(file,unique,ref count);
                    references[i]=null;
                    completed++;
                    if(total>=8) progress?.Invoke(GameLanguage.Text(
                        $"Подготовка индекса координат. Обработано блоков: {completed} из {total}.",
                        $"Building the coordinate index. {completed} of {total} blocks processed."));
                }
                references=null;
                if(count==0) return;
                scratch=OpenWaySpool();
                long bytes=(long)count*Stride;
                scratch.SetLength(bytes);
                mapping=MemoryMappedFile.CreateFromFile(scratch,null,bytes,MemoryMappedFileAccess.ReadWrite,
                    HandleInheritability.None,true);
                view=mapping.CreateViewAccessor(0,bytes,MemoryMappedFileAccess.ReadWrite);
                present=new System.Collections.BitArray(count);
                loweredKerbs=new System.Collections.BitArray(count);
                progress?.Invoke("Временное хранение геометрии на диске. Точек: "+count+".");
            }
            public void Dispose() {
                Array.Clear(buckets);
                if(references!=null) foreach(var file in references) file?.Dispose();
                if(frozen!=null) foreach(var shard in frozen) shard?.Dispose();
                references=null; frozen=null;
                present=null; loweredKerbs=null;
                if(view!=null) { view.Dispose(); view=null; }
                if(mapping!=null) { mapping.Dispose(); mapping=null; }
                if(scratch!=null) { scratch.Dispose(); scratch=null; }
            }
            bool Lookup(long id,out NodeShard shard,out int slot) {
                shard=frozen==null ? null : frozen[Shard(id)];
                slot=0;
                return shard!=null && shard.Find(id,out slot);
            }
            GeoPoint Read(NodeShard shard,int slot) {
                if(slot>=0) return shard.Roads[slot];
                int index=~slot;
                if(!present[index]) return null;
                long pos=(long)index*Stride;
                view.Read(pos,out Coordinate pair);
                return new GeoPoint {X=pair.X,Y=pair.Y,LoweredKerb=loweredKerbs[index]};
            }
            // The frozen table cannot change while the coordinate pass runs.
            // Carry the slot to the writer so it avoids another random disk lookup.
            internal void SetGeometry(long id,int? slot,double x,double y,bool lowered=false) {
                if(slot is <0) {
                    int index=~slot.Value;
                    long pos=(long)index*Stride;
                    var pair=new Coordinate {X=x,Y=y};
                    view.Write(pos,ref pair);
                    present[index]=true;
                    if(lowered) loweredKerbs[index]=true;
                } else SetPoint(id,slot,new GeoPoint {X=x,Y=y,LoweredKerb=lowered});
            }
            internal void SetPoint(long id,int? slot,GeoPoint value) {
                if(slot==null) Bucket(id)[id]=value;
                else if(slot>=0) frozen[Shard(id)].Roads[slot.Value]=value;
                else SetGeometry(id,slot,value.X,value.Y,value.LoweredKerb);
            }
            readonly Dictionary<long,GeoPoint>[] buckets=new Dictionary<long,GeoPoint>[64];
            Dictionary<long,GeoPoint> Bucket(long id) {
                int index=Shard(id);
                return buckets[index]??(buckets[index]=new Dictionary<long,GeoPoint>());
            }
            internal GeoPoint this[long id] {
                get {
                    GeoPoint result;
                    if(!TryGetValue(id,out result)) throw new KeyNotFoundException();
                    return result;
                }
                set {
                    if(references!=null && value==RoadPending) { Record(id,true); return; }
                    SetPoint(id,Lookup(id,out _,out int slot) ? slot : null,value);
                }
            }
            internal bool TryGetValue(long id,out GeoPoint point) => TryGetValue(id,out point,out _);
            internal bool TryGetValue(long id,out GeoPoint point,out int? frozenSlot) {
                if(Lookup(id,out var shard,out int slot)) {
                    frozenSlot=slot;
                    point=Read(shard,slot);
                    return true;
                }
                frozenSlot=null;
                var bucket=buckets[Shard(id)];
                if(bucket!=null) return bucket.TryGetValue(id,out point);
                point=null; return false;
            }
            internal bool ContainsKey(long id) {
                NodeShard shard; int slot;
                var bucket=buckets[Shard(id)];
                return Lookup(id,out shard,out slot) || (bucket!=null && bucket.ContainsKey(id));
            }
            // The transit pass stores raw latitude and longitude, never a road
            // object. Read both doubles without allocating a GeoPoint per vertex.
            internal bool WriteCoordinate(long id,double lat,double lon) {
                if(Lookup(id,out _,out int slot)) {
                    SetGeometry(id,slot,lat,lon);
                    return true;
                }
                var bucket=buckets[Shard(id)];
                if(bucket==null || !bucket.ContainsKey(id)) return false;
                bucket[id]=new GeoPoint {X=lat,Y=lon};
                return true;
            }
            // Building outlines may share vertices with roads. Read either
            // representation without materializing geometry-only GeoPoints.
            internal bool ReadCoordinate(long id,out double x,out double y) => ReadCoordinate(id,out x,out y,false);
            internal bool ReadCoordinate(long id,out double x,out double y,bool required) {
                GeoPoint point=null;
                if(Lookup(id,out var shard,out int slot)) {
                    if(slot>=0) point=shard.Roads[slot];
                    else if(present[~slot]) {
                        view.Read((long)(~slot)*Stride,out Coordinate pair);
                        x=pair.X; y=pair.Y;
                        return true;
                    }
                } else if(buckets[Shard(id)]?.TryGetValue(id,out point)!=true && required)
                    throw new KeyNotFoundException();
                if(point!=null && point!=RoadPending) {
                    x=point.X; y=point.Y;
                    return true;
                }
                x=y=0; return false;
            }
            internal void AddGeometry(long id) {
                if(references!=null) { Record(id,false); return; }
                if(frozen!=null && Lookup(id,out _,out _)) return;
                Bucket(id).TryAdd(id,null);
            }
            internal IEnumerable<GeoPoint> Drain() {
                for(int i=0;i<buckets.Length;i++) {
                    if(frozen!=null && frozen[i]!=null) {
                        var roads=frozen[i].Roads;
                        frozen[i].Dispose();
                        frozen[i]=null;
                        foreach(var road in roads) yield return road;
                    }
                    var bucket=buckets[i];
                    buckets[i]=null;
                    if(bucket!=null) foreach(var point in bucket.Values) yield return point;
                }
            }
        }
        ImportNodes nodes;
        // Road nodes need controls and connections. Unused geometry only needs coordinates.
        static readonly GeoPoint RoadPending=new GeoPoint();
        readonly HashSet<long> extraNodes=new HashSet<long>();
        readonly World world=new World();
        readonly Dictionary<(long Id,int Layer),TrackKind> trackNodes=new();
        readonly HashSet<(long A,long B,int Layer)> tramSegments=new();
        readonly Dictionary<long,List<TurnRelation>> restrictions=new Dictionary<long,List<TurnRelation>>();
        TransitBuilder transit;
        readonly HashSet<long> privateAccessNodes=new HashSet<long>();
        double lat0,lon0,lonScale;
        bool originSet;
        int fileIndex;
        string drivingSide;
        string[] mapNames;

        public static World Load(string file,double lat,double lon,Action<string> progress) {
            return Load(new[] {file},lat,lon,progress);
        }
        public static World Load(string[] files,double lat,double lon,Action<string> progress,Dictionary<string,string> drivingSides=null,Dictionary<string,string> labels=null,string addressIndex=null,long spoolThreshold=128L*1024*1024) {
            if(double.IsNaN(lat) && files.Length>1 && AddressStore.IsManaged(addressIndex)) {
                files=files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if(files.Length>1) {
                    for(int attempt=0;attempt<=files.Length;attempt++) {
                        try {
                            var joined=JoinRegions(files,progress,drivingSides,labels,addressIndex,spoolThreshold);
                            if(joined!=null) return joined;
                            break;
                        } catch(InvalidDataException error) when(attempt<files.Length && error.Data.Contains(typeof(WorldCache))) {
                            // A join may be the first access to a damaged tile.
                            // The reader has marked its owner for isolated repair.
                            progress("Восстанавливаю индекс карты…");
                        }
                    }
                }
            }
            return LoadFlat(files,lat,lon,progress,drivingSides,labels,addressIndex,spoolThreshold);
        }
        internal static World LoadFlat(string[] files,double lat,double lon,Action<string> progress,Dictionary<string,string> drivingSides,
            Dictionary<string,string> labels,string addressIndex,long spoolThreshold,bool skipTransport=false,bool prepareOnly=false) {
            string preparedPath=addressIndex==null ? null : addressIndex+PreparedMapSuffix;
            if(MapPreparation.Current is MapPreparation preparation) {
                try { return LoadCore(files,lat,lon,progress,drivingSides,labels,addressIndex,preparedPath,spoolThreshold,skipTransport); }
                catch(MapPreparation.CacheMiss) { preparation.Build(files,addressIndex,progress); }
                // Retry the read exactly once. Never fall back to a full graph in the game.
                try { return LoadCore(files,lat,lon,progress,drivingSides,labels,addressIndex,preparedPath,spoolThreshold,skipTransport); }
                catch(MapPreparation.CacheMiss error) {
                    throw new IOException(GameLanguage.Text("Не удалось открыть подготовленный кеш карты.",
                        "Could not open the newly prepared map cache."),error);
                }
            }
            if(preparedPath!=null) try {
                return LoadCore(files,lat,lon,progress,drivingSides,labels,addressIndex,preparedPath,spoolThreshold,skipTransport,prepareOnly:prepareOnly);
            } catch(PreparedMapException) {
                if(files.Length>1 || AddressStore.IsManaged(addressIndex)) {
                    // Discard partially replayed objects. Completed passes remain reusable.
                    progress("Восстанавливаю индекс карты…");
                    // A temporary volume can fill up during tile encoding. Never
                    // require the optional staging file on the recovery pass.
                    try { return LoadCore(files,lat,lon,progress,drivingSides,labels,addressIndex,preparedPath,spoolThreshold,skipTransport,stageTiles:false,prepareOnly:prepareOnly); }
                    catch(PreparedMapException) {}
                }
                if(MapMemory.IsWorker) throw;
                progress("Индекс карты недоступен. Читаю исходный файл OSM…");
            }
            return LoadCore(files,lat,lon,progress,drivingSides,labels,addressIndex,null,spoolThreshold,skipTransport);
        }
        static World LoadCore(string[] files,double lat,double lon,Action<string> progress,Dictionary<string,string> drivingSides,
            Dictionary<string,string> labels,string addressIndex,string preparedPath,long spoolThreshold,bool skipTransport,bool stageTiles=true,bool prepareOnly=false) {
            files=files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            bool regional=AddressStore.IsManaged(addressIndex);
            using(var store=addressIndex==null ? null : new AddressStore(addressIndex,regional))
            using(var places=addressIndex==null ? null : new AddressStore(addressIndex+".places-v1.bin",regional))
            using(var roadTags=addressIndex==null ? null : new RoadTagStore(addressIndex+RoadTagStore.Suffix)) {
                string snapshot=preparedPath==null ? null : preparedPath+WorldCache.Suffix;
                bool repairSpatial=false;
                if(snapshot!=null && store!=null && !store.IsBuilding && places!=null && !places.IsBuilding && roadTags!=null && !roadTags.IsBuilding && File.Exists(snapshot)) {
                    try {
                        progress("Открываю готовую дорожную сеть…");
                        return OpenSnapshot();
                    } catch(Exception error) {
                        if(error is OutOfMemoryException or CacheBusyException or MapMemoryException) throw;
                        if(CacheBusyException.Locked(error)) throw new CacheBusyException(error);
                        if(MapPreparation.Current!=null) throw new MapPreparation.CacheMiss(error);
                        if(repairSpatial) progress("Восстанавливаю вспомогательные индексы карты…");
                        else TryDeleteIndex(snapshot);
                    }
                }
                if(MapPreparation.Current!=null) throw new MapPreparation.CacheMiss();
                var result=ImportSources(files,lat,lon,progress,drivingSides,labels,addressIndex,preparedPath,spoolThreshold,
                    snapshot,store,places,roadTags,repairSpatial,stageTiles,prepareOnly);
                if(repairSpatial) return OpenSnapshot();
                // ImportSources has returned, so the reader, temporary graph,
                // tile buffers and mapping handles need not overlap index builds.
                if(places!=null) {
                    progress("Создаю индекс поиска адресов и названий…");
                    result.OpenSearchIndexes(addressIndex,MapMemory.IsWorker &&
                        Environment.ProcessorCount>=4 && MapMemory.AvailableMiB()>=1024,progress);
                }
                return prepareOnly ? null : result;

                World OpenSnapshot() {
                    var ready=WorldCache.Load(snapshot,skipTransport);
                    ready.DiskAddresses=store;
                    ready.DiskPlaces=places;
                    ready.DiskRoadTags=roadTags;
                    repairSpatial=true;
                    ready.UseSpatialDisk(addressIndex,false);
                    repairSpatial=false;
                    ready.OpenSearchIndexes(addressIndex);
                    return ready;
                }
            }
        }

        static World ImportSources(string[] files,double lat,double lon,Action<string> progress,Dictionary<string,string> drivingSides,
            Dictionary<string,string> labels,string addressIndex,string preparedPath,long spoolThreshold,
            string snapshot,AddressStore store,AddressStore places,RoadTagStore roadTags,bool repairSpatial,bool stageTiles,bool prepareOnly) {
            bool spill=files.Where(File.Exists).Sum(file=>new FileInfo(file).Length)>=spoolThreshold;
            using var coordinates=new ImportNodes(spill);
            var map=new MapImport {nodes=new ImportNodes(spill),transit=new TransitBuilder(coordinates)};
            using(var links=MapMemory.IsWorker && files.Length==1 && snapshot!=null && AddressStore.IsManaged(addressIndex)
                ? OpenWaySpool() : null)
            using(var roadStore=spill && snapshot!=null ? new ImportRoadStore() : null)
            using(var originalNodes=map.nodes)
            using(map.waySpool=spill &&
                (preparedPath==null || (files.Length==1 && File.Exists(preparedPath))) ? OpenWaySpool() : null)
            using(map.wayWriter=map.waySpool==null ? null : new BinaryWriter(map.waySpool,Encoding.UTF8,true))
            using(var joinSpool=map.waySpool==null ? null : OpenWaySpool())
            using(map.joinWriter=joinSpool==null ? null : new BinaryWriter(joinSpool,Encoding.UTF8,true)) {
                map.world.DiskAddresses=store;
                map.world.DiskPlaces=places;
                map.world.DiskRoadTags=roadTags;
                map.mapNames=files.Select(file=>{
                    string label;
                    return labels!=null && labels.TryGetValue(file,out label) ? label : Path.GetFileName(file);
                }).ToArray();
                bool auto=double.IsNaN(lat);
                if(store!=null && !store.IsBuilding) map.Origin(store.Latitude,store.Longitude);
                else if(!auto) map.Origin(lat,lon);
                if(files.Length==1 && snapshot!=null && AddressStore.IsManaged(addressIndex))
                    map.linkRecords=links==null ? new BinaryWriter(new MemoryStream()) : new BinaryWriter(links,Encoding.UTF8,true);
                map.Import(files,drivingSides,progress,preparedPath);
                // Only Node consumes these sets. A plain Clear would retain
                // all their buckets throughout transit, linking and encoding.
                map.extraNodes.Clear();
                map.extraNodes.TrimExcess();
                map.privateAccessNodes.Clear();
                map.privateAccessNodes.TrimExcess();
                map.nodes.Freeze(progress);
                map.EndRegion();
                map.world.Transit=map.transit.Finish();
                map.RecordTransitGaps();
                coordinates.Dispose();
                map.transit=null;
                progress("Соединяю дорожную сеть и адреса…");
                World result;
                Realism.Building=true;
                try { result=map.Build(auto,roadStore,progress,snapshot!=null); }
                finally { Realism.Building=false; }
                bool rebuildAddresses=store!=null && store.IsBuilding;
                if(store!=null) store.Complete(map.lat0,map.lon0,result);
                if(roadTags!=null) roadTags.Complete();
                if(rebuildAddresses) TryDeleteIndex(addressIndex+TextSearchIndex.Suffix);
                if(places!=null) {
                    bool rebuildPlaces=places.IsBuilding;
                    result.MovePlacesToDisk(places);
                    if(rebuildPlaces) {
                        TryDeleteIndex(addressIndex+".places-v1.bin"+PlaceSearchIndex.Suffix);
                        TryDeleteIndex(addressIndex+".places-v1.bin"+TextSearchIndex.NameSuffix);
                    }
                }
                if(snapshot!=null) {
                    if(!repairSpatial) progress("Сохраняю готовую дорожную сеть…");
                    try {
                        result.UseSpatialDisk(addressIndex,!repairSpatial,repairSpatial,progress);
                        if(repairSpatial) return null;
                        WorldCache.Save(snapshot,result,progress,links:links,roadStore:roadStore,stageTiles:stageTiles);
                    } catch(InvalidDataException error) { throw new PreparedMapException(error); }
                      catch(IOException error) { throw new PreparedMapException(error); }
                      catch(UnauthorizedAccessException error) { throw new PreparedMapException(error); }
                }
                return prepareOnly ? result.SearchView() : result;
            }
        }
        void ReadSources(string[] files,Dictionary<string,string> drivingSides,Action<string> progress) {
            var clipped=new bool[files.Length];
            if(regionFolder!=null) layers=new string[files.Length];
            // The first pass records block types so later passes can skip unrelated compressed data.
            var indexes=new Dictionary<long,int>[files.Length];
            for(int pass=-1;pass<2;pass++) for(int i=0;i<files.Length;i++) {
                if(pass==1 && i==0) nodes.Freeze(progress);
                if(pass==1 && i>0) EndRegion();
                string file=files[i];
                string stage=ReadStage(pass,i+1,files.Length,Path.GetFileName(file));
                progress(stage);
                void Percent(int percent) => progress(stage+GameLanguage.Text($" Выполнено {percent}% этапа чтения.",$" {percent}% of this reading step complete."));
                SelectFile(files,i,drivingSides);
                try {
                    if(pass==0 && layers!=null) {
                        int region=i;
                        ImportLayer(file,region,clipped[i],()=>ImportRegion(file,0,clipped[region],()=>{
                            if(indexes[region]!=null) ReadPbfFile(file,0,clipped[region],indexes[region],Percent);
                            else Xml(file,0);
                        },progress),progress);
                        continue;
                    }
                    if(file.EndsWith(".pbf",StringComparison.OrdinalIgnoreCase)) {
                        if(pass<0) {
                            clipped[i]=Pbf.IsClipped(file);
                            indexes[i]=new Dictionary<long,int>();
                        }
                        ImportRegion(file,pass,clipped[i],()=>ReadPbfFile(file,pass,clipped[i],indexes[i],Percent),progress);
                    } else ImportRegion(file,pass,false,()=>Xml(file,pass),progress);
                } catch(IOException ex) { throw new MapFileException(file,ex); }
                  catch(InvalidDataException ex) { throw new MapFileException(file,ex); }
                  catch(XmlException ex) { throw new MapFileException(file,ex); }
                  catch(FormatException ex) { throw new MapFileException(file,ex); }
                  catch(OverflowException ex) { throw new MapFileException(file,ex); }
                  catch(ArgumentException ex) { throw new MapFileException(file,ex); }
                  catch(IndexOutOfRangeException ex) { throw new MapFileException(file,ex); }
                  catch(UnauthorizedAccessException ex) { throw new MapFileException(file,ex); }
            }
        }
        internal static string ReadStage(int pass,int number,int total,string file) {
            string action=pass<0 ? GameLanguage.Text("Читаю границы и ориентиры.","Reading boundaries and points of interest.") :
                pass==0 ? GameLanguage.Text("Читаю дороги.","Reading roads.") : GameLanguage.Text("Читаю координаты.","Reading coordinates.");
            return action+GameLanguage.Text($" Файл {number} из {total}. ",$" File {number} of {total}. ")+file+".";
        }
        // A way callback owns the scratch tags only until it returns. Keep
        // independent snapshots for features that outlive the callback.
        readonly Dictionary<string,string> wayBuffer=new();
        Dictionary<string,string> RetainWayTags(Dictionary<string,string> tags) =>
            ReferenceEquals(tags,wayBuffer) ? new Dictionary<string,string>(tags) : tags;

        void ReadPbfFile(string file,int pass,bool clipped,Dictionary<long,int> index,Action<int> percent) {
            if(pass<0) Pbf.Read(file,null,null,(id,members,tags)=>
                RegionRelation(id,members,tags,clipped,Get(tags,"type")=="restriction"),index,percent:percent);
            else if(pass==0) Pbf.Read(file,null,(id,refs,tags)=>RegionWay(id,refs,tags,clipped),index:index,percent:percent,wayBuffer:wayBuffer);
            else Pbf.Read(file,(id,a,b,tags)=>RegionNode(id,a,b,tags,clipped),null,index:index,reuseNodeTags:true,percent:percent);
        }

        // osm-cutter reserves separate numeric ranges for locally generated boundary IDs.
        static long Scope(long id,int file,long firstSynthetic) {
            return id<firstSynthetic ? id : -((file+1)*100000000000L+id);
        }
        void EndRegion() {
            world.DiskAddresses?.EndRegion(lat0,lon0);
            world.DiskPlaces?.EndRegion(lat0,lon0);
        }
        void Origin(double lat,double lon) {
            lat0=lat; lon0=lon; lonScale=Math.Max(0.01,Math.Cos(lat*Math.PI/180))*111195; originSet=true;
            world.Location=new MapLocation(lat0,lon0,lonScale);
        }
        static string Get(Dictionary<string,string> tags,string key) {
            string value;
            return tags!=null && tags.TryGetValue(key,out value) ? value : "";
        }
        static string Name(Dictionary<string,string> tags) {
            return MapNames.First(tags);
        }
        static string Street(Dictionary<string,string> tags) {
            string street=MapNames.Preferred(tags,"addr:street");
            if(street=="") street=MapNames.Preferred(tags,"addr:place");
            if(street=="") street=Get(tags,"addr:street:ru");
            if(street=="") street=Get(tags,"addr:place:ru");
            if(street=="" && tags!=null) foreach(var tag in tags)
                if((tag.Key.StartsWith("addr:street:",StringComparison.Ordinal) ||
                    tag.Key.StartsWith("addr:place:",StringComparison.Ordinal)) && !string.IsNullOrWhiteSpace(tag.Value))
                    return tag.Value;
            return street;
        }
        internal static string Address(Dictionary<string,string> tags) => Address(tags,out _);
        static string Address(Dictionary<string,string> tags,out string street) {
            street=null;
            string number=Get(tags,"addr:housenumber");
            if(number=="") return "";
            street=Street(tags);
            if(street=="") return "";
            string city=MapLocation.TaggedLocality(tags);
            return street+" "+number+(city=="" ? "" : ", "+city);
        }
        static readonly string[] PlaceKeys={"amenity","shop","tourism","leisure","historic","natural","railway","aeroway","building"};
        static string Place(Dictionary<string,string> tags,PlaceVoice voice,string name) {
            if(Get(tags,"amenity")!="" || Get(tags,"education")!="" || Get(tags,"building")!="") {
                var learning=Skills.Classify(tags);
                if(learning!=LearningPlace.None) return name=="" ? Skills.PlaceLabel(learning) : name;
            }
            var institution=Get(tags,"office")!="" || Get(tags,"government")!="" || Get(tags,"building")=="government" || Get(tags,"amenity")!="" || Get(tags,"diplomatic")!="" ? new Spot {Tags=tags} : null;
            if(institution!=null && (PermitPlaces.Government(institution) || PermitPlaces.DiplomaticCountry(institution)!=null)) {
                return name!="" ? name : PermitPlaces.Government(institution) ? "Государственное учреждение" : "Дипломатическое учреждение";
            }
            if(PointInteraction.MealPriceCents(tags)>0 && Get(tags,"amenity")=="") return name=="" ? "Столовая" : name;
            string rest=RoadRest.Label(tags);
            if(rest!="") return name=="" ? rest : name;
            if(Get(tags,"brand:wikidata")!="" || Get(tags,"brand")!="") {
                return name!="" ? name : Get(tags,"brand")!="" ? Get(tags,"brand") : Get(tags,"brand:wikidata");
            }
            string type="";
            foreach(var key in PlaceKeys) {
                type=Get(tags,key);
                if(type!="") break;
            }
            if(type=="" && voice==PlaceVoice.None) {
                if(Get(tags,"place")=="" && Get(tags,"man_made")=="" && Get(tags,"office")=="" &&
                    Get(tags,"public_transport")=="" && Get(tags,"sport")=="") return "";
                return name;
            }
            if(name!="") return name;
            if(voice!=PlaceVoice.None) return EnvironmentTags.Label(voice);
            switch(type) {
                case "fuel": return "Заправка";
                case "crossing": return "Переезд";
                case "parking": return "Парковка";
                case "park": return "Парк";
                case "station": return "Станция";
                case "subway_entrance": return "Вход в метро";
                case "terminal": return "Терминал аэропорта";
                case "bus_station": return "Автовокзал";
                case "hotel": return "Отель";
                case "cafe": return "Кафе";
                case "fast_food": return "Фастфуд";
                case "canteen": return "Столовая";
                case "ice_cream": return "Кафе-мороженое";
                case "bar": return "Бар";
                case "biergarten": return "Пивной сад";
                default: return "";
            }
        }
        void Node(long id,double lat,double lon,Dictionary<string,string> tags) {
            if(!(Math.Abs(lat)<=90 && Math.Abs(lon)<=180))
                throw new InvalidDataException("Некорректные координаты узла "+id+".");
            bool transport=transit.Node(id,lat,lon,tags);
            if(transport) RecordNode(id,lat,lon,tags);
            if(tags!=null && tags.Count>0) ReadCameraNode(id,tags);
            GeoPoint previous;
            bool known=nodes.TryGetValue(id,out previous,out var slot);
            bool roadNode=previous==RoadPending;
            if(previous!=null && !roadNode) return;
            if(tags==null || tags.Count==0) {
                if(!known) return;
                if(!transport) RecordNode(id,lat,lon,tags);
                if(!originSet) Origin(lat,lon);
                double longitude=lon-lon0;
                longitude-=360*Math.Floor((longitude+180)/360);
                double x=longitude*lonScale,y=(lat-lat0)*111195;
                if(roadNode) nodes.SetPoint(id,slot,new Spot {NetworkId=id,X=x,Y=y,GateSideOnly=privateAccessNodes.Contains(id)});
                else nodes.SetGeometry(id,slot,x,y);
                return;
            }
            var voice=EnvironmentTags.Voice(tags);
            string searchName=MapNames.First(tags);
            string place=Place(tags,voice,searchName),address=Address(tags,out var street);
            if(searchName=="" && place=="") searchName=LandmarkCatalog.Unnamed(tags);
            Surrounding kind;
            double radius=EnvironmentTags.Settlement(tags,out kind);
            bool locality=MapLocation.IsLocality(tags);
            string entrance=Get(tags,"entrance");
            bool doorway=entrance!="" && entrance!="no" && entrance!="exit" && !RoadAccess.Restricted(RoadAccess.Access(tags));
            bool cachedAddress=prepared==null && world.DiskAddresses!=null && !world.DiskAddresses.IsBuilding && address!="" &&
                !roadNode && place=="" && searchName=="" && radius==0 && !locality && !doorway;
            if(cachedAddress) {
                if(!originSet) Origin(lat,lon);
                if(known) {
                    double dx=lon-lon0;
                    dx-=360*Math.Floor((dx+180)/360);
                    nodes.SetGeometry(id,slot,dx*lonScale,(lat-lat0)*111195,RoadAccess.Lowered(tags));
                }
                return;
            }
            if(!known && (place=="" && searchName=="" && address=="" && radius==0 && !locality && !doorway || !extraNodes.Add(id))) return;
            if(!transport) RecordNode(id,lat,lon,tags);
            if(!originSet) Origin(lat,lon);
            double delta=lon-lon0;
            delta-=360*Math.Floor((delta+180)/360);
            if(!roadNode && place=="" && searchName=="" && address=="" && radius==0 && !locality && !doorway) {
                nodes.SetGeometry(id,slot,delta*lonScale,(lat-lat0)*111195,RoadAccess.Lowered(tags));
                return;
            }
            bool tagged=place!="" || searchName!="" || address!="" || locality || RoadToll.IsPoint(tags) || Get(tags,"barrier")=="border_control" || Get(tags,"amenity")=="border_control";
            var spot=new Spot { NetworkId=id,X=delta*lonScale,Y=(lat-lat0)*111195,Name=searchName=="" ? place : searchName,Address=address,Street=tagged ? street??Street(tags) : "",Voice=voice,
                Tags=tagged ? new Dictionary<string,string>(tags) : null,
                OsmId=tagged ? id : 0,OsmType=tagged ? "node" : null,
                MapSource=tagged ? mapNames[fileIndex] : null,
                Impact=tags==null ? RoadImpact.None : RoadTags.AtNode(tags),NoRailCrossing=Get(tags,"crossing")=="no",
                Choke=Get(tags,"traffic_calming")=="choker" || Get(tags,"traffic_calming")=="chicane" ||
                    Get(tags,"traffic_calming")=="island" || Get(tags,"narrow")=="yes",
                NarrowsAhead=Get(tags,"hazard")=="road_narrows",ChokeWidth=RoadFeatures.Width(tags),
                PassingPriority=RoadFeatures.Priority(tags),
                Gate=RoadAccess.Gate(tags),Entrance=doorway,LoweredKerb=RoadAccess.Lowered(tags),
                GateSideOnly=privateAccessNodes.Contains(id),Level=RoadTags.Layer(tags),HasLevel=Get(tags,"layer")!="",
                ExitRef=Get(tags,"highway")=="motorway_junction" ? Get(tags,"ref") : "",
                Control=RoadControl.Read(tags),ExitSign=Get(tags,"highway")=="motorway_junction" ?
                    string.Join(", ",new[] {Get(tags,"ref"),Get(tags,"destination"),Name(tags)}.Where(s=>s!="").Distinct()) : null };
            if(known) nodes.SetPoint(id,slot,spot);
            if(locality) world.Localities.Add(spot);
            if(radius>0) world.Acoustics.AddSettlement(spot,kind,radius);
            world.ImportPlace(spot,place!="",searchName!="",doorway);
            if(address!="") world.AddAddress(spot);
        }
        void RegisterWay(long id,long[] refs,Dictionary<string,string> tags,bool drive,bool transport,bool physical) {
            RecordWay(id,refs,tags);
            if(drive && !transport) world.AddRoadTags(id,tags);
            foreach(long reference in refs) {
                if(drive) nodes[reference]=RoadPending;
                else nodes.AddGeometry(reference);
            }
            if(joinWriter!=null && layers==null &&
                (physical || (drive && id>0 && refs.Any(n=>n<0))))
                WriteSpoolWay(joinWriter,fileIndex,drivingSide,id,refs,tags);
        }
        // Ordinary building outlines can still supply addresses or belong
        // to relations. Only bypass the POI classifiers for this narrow set.
        static bool PlainBuilding(Dictionary<string,string> tags) {
            if(Get(tags,"building") is not ("yes" or "house" or "detached" or "residential" or
                "apartments" or "terrace" or "garage" or "garages" or "roof" or "shed")) return false;
            foreach(string key in tags.Keys) {
                if(key is "building" or "building:levels" or "roof:shape" or "roof:levels" or "height" or "source") continue;
                if(!key.StartsWith("addr:",StringComparison.Ordinal)) return false;
            }
            return true;
        }
        void AddWay(long id,long[] refs,Dictionary<string,string> tags,WayUse usage=WayUse.Full) {
            bool transport=!replayingWays && transit.Way(id,refs,tags);
            if(transport && tags!=null)world.AddRoadTags(id,tags);
            if(!replayingWays) {
                if(ReadFerryWay(id,refs,tags)) return;
                CaptureGeometry(id,refs,tags);
                if(usage!=WayUse.Full) {
                    if(usage==WayUse.Ignore) {
                        if(prepared!=null && (transport || geometry.ContainsKey((fileIndex,id)))) RecordWay(id,refs,tags);
                    } else RegisterWay(id,refs,tags,usage==WayUse.Road,transport,false);
                    return;
                }
            }
            string highway=Get(tags,"highway");
            string barrier=Get(tags,"barrier"),kerb=Get(tags,"kerb");
            bool physical=barrier=="guard_rail" || barrier=="wall" || barrier=="fence" || barrier=="concrete_barrier" ||
                barrier=="jersey_barrier" || barrier=="kerb" && kerb!="lowered" && kerb!="flush" && kerb!="no";
            TrackKind track=RoadTags.Track(tags);
            TrackKind audibleTrack=track==TrackKind.None ? RoadTags.Track(tags,true,true) : track;
            int layer=RoadTags.Layer(tags);
            if(!replayingWays && track!=TrackKind.None) {
                for(int i=0;i<refs.Length;i++) {
                    var key=(refs[i],layer);
                    TrackKind old;
                    trackNodes.TryGetValue(key,out old);
                    trackNodes[key]=old|track;
                    if(i>0 && track==TrackKind.Tram) tramSegments.Add(Segment(refs[i-1],refs[i],layer));
                }
            }
            if(highway=="construction" && (Get(tags,"construction:reason")=="maintenance" || Get(tags,"construction:reason")=="reconstruction" ||
                Get(tags,"construction:reason")=="repair" || Get(tags,"construction:reason")=="resurfacing")) highway=Get(tags,"construction");
            bool drive=highway!="" && ("|motorway|trunk|primary|secondary|tertiary|unclassified|residential|living_street|service|road|track|motorway_link|trunk_link|primary_link|secondary_link|tertiary_link|".Contains("|"+highway+"|") ||
                highway=="emergency_bay" && Get(tags,"area")!="yes");
            string access=RoadAccess.Access(tags);
            if(drive && RoadAccess.Restricted(access)) {
                drive=RoadAccess.RestrictionFor(access)!=RoadRestriction.Open;
                if(!replayingWays && highway=="service" && refs.Length>0) { privateAccessNodes.Add(refs[0]); privateAccessNodes.Add(refs[refs.Length-1]); }
            }
            if(Get(tags,"smoothness")=="impassable" || Get(tags,"bridge")=="collapsed" || Get(tags,"destroyed")=="yes") drive=false;
            bool simple=track==TrackKind.None && highway!="service" && !geometry.ContainsKey((fileIndex,id));
            if(drive && refs.Length>0 && !replayingWays && layers!=null && layerOutput==null) {
                if(simple) classified=WayUse.Road;
                RegisterWay(id,refs,tags,true,transport,physical);
                return;
            }
            bool plain=PlainBuilding(tags);
            var voice=plain ? PlaceVoice.None : EnvironmentTags.Voice(tags);
            string name=plain ? "" : MapNames.First(tags);
            string place=plain ? "" : Place(tags,voice,name);
            string address=Address(tags,out var street);
            string searchName=highway=="" || place!="" || Get(tags,"area")=="yes" ? name : "";
            if(!plain && searchName=="" && place=="" && !drive) searchName=LandmarkCatalog.Unnamed(tags);
            bool linear=false;
            var zone=plain ? null : EnvironmentTags.Zone(tags,out linear);
            if(zone.HasValue && !linear && (refs.Length<4 || refs[0]!=refs[refs.Length-1])) zone=null;
            if(!replayingWays && layers==null && prepared==null && !drive && !physical && place=="" && !zone.HasValue && audibleTrack==TrackKind.None &&
                searchName=="" && address!="" && world.DiskAddresses!=null && !world.DiskAddresses.IsBuilding) return;
            if((!drive && !physical && place=="" && searchName=="" && address=="" && !zone.HasValue &&
                audibleTrack==TrackKind.None) || refs.Length==0) {
                if(simple) classified=WayUse.Ignore;
                if(prepared!=null && (transport || geometry.ContainsKey((fileIndex,id)) || highway=="service")) RecordWay(id,refs,tags);
                return;
            }
            if(!replayingWays) {
                if(simple) classified=drive ? WayUse.Road : WayUse.Geometry;
                RegisterWay(id,refs,tags,drive,transport,physical);
                if(layers!=null) {
                    if(layerOutput==null) return;
                } else if(waySpool!=null) {
                    WriteSpoolWay(wayWriter,fileIndex,drivingSide,id,refs,tags);
                    return;
                }
            }
            string one=Get(tags,"oneway");
            int direction=one=="-1" ? -1 : one=="yes" || one=="1" || one=="true" ||
                (one=="" && (highway=="motorway" || Get(tags,"junction")=="roundabout")) ? 1 : 0;
            bool nameIsReference=name=="";
            if(nameIsReference) name=Get(tags,"ref");
            var forward=drive ? RoadFeatures.Read(tags,direction,true,drivingSide) : null;
            var backward=drive ? RoadFeatures.Read(tags,direction,false,drivingSide) : null;
            var traffic=drive ? TrafficRules.Read(tags,highway,direction,forward==null ? 0 : forward.LaneCount,
                backward==null ? 0 : backward.LaneCount,drivingSide) : null;
            string side=Get(tags,"driving_side");
            if(side=="") side=drivingSide;
            double width=RoadFeatures.Width(tags);
            if(width<=0) {
                int lanes=traffic==null ? 0 : traffic.Forward.Total;
                if(lanes<1)
                    lanes=direction==0 && highway!="service" && highway!="track" ? 2 : 1;
                width=lanes*3.25;
            }
            var context=RoadTags.AlongWay(tags);
            bool hasLayer=Get(tags,"layer")!="";
            if(!hasLayer && physical && layer==0) layer=(context&RoadContext.Tunnel)!=0 ? -1 : RoadTags.Elevated(context) ? 1 : 0;
            bool hasClippedNodes=drive && refs.Any(reference=>reference<0);
            StreetNames aliases=null;
            if(drive && !nameIsReference && tags.Keys.Any(k=>k!="name" && MapNames.IsName(k))) {
                var names=tags.Where(t=>MapNames.IsName(t.Key)).SelectMany(t=>t.Value.Split(';'))
                    .Select(n=>n.Trim()).Where(n=>n.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if(names.Length>1) aliases=new StreetNames(names);
            }
            var imported=new Way { Id=id,HasClippedNodes=hasClippedNodes,Aliases=aliases,SearchName=searchName,
                Tags=place!="" || searchName!="" || address!="" ? RetainWayTags(tags) : null,File=fileIndex,Nodes=refs,Drive=drive,Barrier=physical,BarrierKerb=barrier=="kerb",HasLayer=hasLayer,
                ForwardToll=drive ? RoadToll.ReadWay(tags,mapNames[fileIndex],true) : null,
                BackwardToll=drive ? RoadToll.ReadWay(tags,mapNames[fileIndex],false) : null,
                ForwardAccess=drive ? RoadAccess.Read(tags,direction,true,traffic.Forward,side) : null,
                BackwardAccess=drive ? RoadAccess.Read(tags,direction,false,traffic.Backward,side) : null,
                TrafficSide=side=="right" ? 1 : side=="left" ? -1 : 0,
                Name=name=="" ? "Безымянная дорога" : name,NameIsReference=nameIsReference && name!="",
                Place=place,Address=address,Street=place!="" || searchName!="" || address!="" ? street??Street(tags) : "",Direction=direction,Surface=Get(tags,"surface"),HalfWidth=width/2,Layer=layer,Context=context,Voice=voice,Zone=zone,
                Traffic=traffic==null ? null : new WayTraffic(ReuseRule(traffic.Forward),ReuseRule(traffic.Backward)),Forward=forward,Backward=backward,Motorway=EnvironmentTags.IsMotorway(tags),
                ResidentialStreet=EnvironmentTags.IsResidentialStreet(tags),LinearZone=linear,Track=audibleTrack,
                TrackLevel=hasLayer ? layer : (context&RoadContext.Tunnel)!=0 || Get(tags,"location")=="underground" ? -1 : RoadTags.Elevated(context) ? 1 : 0,
                TrackSilent=RoadTags.Track(tags,true)==TrackKind.None };
            if(replayingWays) replayedWay=imported;
            else if(layerOutput!=null) StoreLayerWay(imported);
            else ways.Add(imported);
        }
        // The regional reader shares immutable lane rules within each batch.
        // Share common pairs across batches too, but never pool per-lane arrays.
        readonly Dictionary<(LaneRule,LaneRule),WayTraffic> commonTraffic=new();
        WayTraffic CommonRules(WayTraffic value) {
            if(value?.Forward==null || value.Backward==null ||
                value.Forward.HasLaneLimits || value.Backward.HasLaneLimits) return value;
            var key=(value.Forward,value.Backward);
            if(commonTraffic.TryGetValue(key,out var existing)) return existing;
            if(commonTraffic.Count<16384) commonTraffic.Add(key,value);
            return value;
        }
        readonly Dictionary<LaneRule,LaneRule> laneRules=new Dictionary<LaneRule,LaneRule>();
        LaneRule ReuseRule(LaneRule rule) {
            if(rule.HasLaneLimits) return rule;
            LaneRule existing;
            if(laneRules.TryGetValue(rule,out existing)) return existing;
            laneRules.Add(rule,rule);
            return rule;
        }
        static (long,long,int) Segment(long a,long b,int layer) => (Math.Min(a,b),Math.Max(a,b),layer);
        RoadImpact Contact(Spot point,long id,int layer,RoadContext context) {
            var impact=point.Impact;
            if(point.NoRailCrossing || trackNodes.Count==0) return impact;
            TrackKind tracks;
            bool explicitRail=(impact&(RoadImpact.Railway|RoadImpact.Tram))!=0;
            if(!trackNodes.TryGetValue((id,layer),out tracks)) return impact;
            if(!explicitRail && (context&(RoadContext.Bridge|RoadContext.Viaduct|RoadContext.Tunnel|RoadContext.Covered|RoadContext.EmbeddedRails))!=0) return impact;
            if((tracks&TrackKind.Railway)!=0) return impact|RoadImpact.Railway;
            return (impact&~RoadImpact.Railway)|RoadImpact.Tram;
        }
        void JoinClippedEnds() {
            var ends=new Dictionary<Tuple<long,int>,List<Tuple<int,Spot>>>();
            const double radius=1.5;
            foreach(var way in ReadWays()) {
                if(way.Barrier && way.Nodes.Length>1) {
                    var previous=nodes[way.Nodes[0]];
                    for(int i=1;i<way.Nodes.Length;i++) {
                        var a=previous; var b=nodes[way.Nodes[i]];
                        previous=b;
                        if(a!=null && b!=null && a!=RoadPending && b!=RoadPending) {
                            if(way.BarrierKerb && (a.LoweredKerb || b.LoweredKerb)) {
                                double length=Math.Sqrt(Square(a,b.X,b.Y));
                                if(length<=0.05) continue;
                                double start=a.LoweredKerb ? Math.Min(0.5,1.35/length) : 0;
                                double end=b.LoweredKerb ? Math.Max(0.5,1-1.35/length) : 1;
                                if(end>start) world.Barriers.Add(new Spot {X=a.X+(b.X-a.X)*start,Y=a.Y+(b.Y-a.Y)*start},
                                    new Spot {X=a.X+(b.X-a.X)*end,Y=a.Y+(b.Y-a.Y)*end},way.Layer);
                            } else world.Barriers.Add(a,b,way.Layer);
                        }
                    }
                }
                if(!way.HasClippedNodes || way.Id<=0) continue;
                var key=Tuple.Create(way.Id,way.Layer);
                List<Tuple<int,Spot>> candidates;
                if(!ends.TryGetValue(key,out candidates))
                    ends.Add(key,candidates=new List<Tuple<int,Spot>>());
                foreach(long id in way.Nodes) {
                    if(id>=0) continue;
                    var point=nodes[id] as Spot;
                    if(point==null) continue;
                    if(linkRecords!=null) cutNodes.Add((id,way.Id,way.Layer));
                    Spot nearest=null;
                    double best=radius*radius;
                    foreach(var item in candidates) {
                        if(item.Item1==way.File) continue;
                        double distance=Square(item.Item2,point.X,point.Y);
                        if(distance<best) { best=distance; nearest=item.Item2; }
                    }
                    if(nearest!=null) nodes[id]=nearest;
                    candidates.Add(Tuple.Create(way.File,nearest??point));
                }
            }
        }
        static bool HasSegment(Spot from,Spot to,long way) {
            if(!from.HasRoads) return false;
            if(from.Link is {} list) return list.Contains(to,way);
            foreach(var road in from.Roads) if(road.To==to && road.WayId==way) return true;
            return false;
        }
        // Once geometry has been consumed only explicitly referenced nodes need
        // lookup by OSM id. Preserve the original Spot instances, including aliases.
        ImportNodes RelationNodes() {
            var retained=new ImportNodes();
            Action<long> keep=id=>{
                GeoPoint point;
                if(nodes.TryGetValue(id,out point)) retained[id]=point;
            };
            foreach(var group in restrictions.Values) foreach(var rule in group)
                if(rule.Node!=0) keep(rule.Node);
            foreach(var relation in laneRelations) foreach(var member in relation.Item1)
                if(member.Type==0 && member.Role=="via") keep(member.Id);
            foreach(var id in cameraNodes.Keys) keep(id);
            foreach(var relation in cameraRelations) {
                keep(relation.Item1); keep(relation.Item2); keep(relation.Item3);
            }
            return retained;
        }
        Spot WayPoint(Way way,double x,double y) =>
            new Spot { X=x,Y=y,Name=way.SearchName=="" ? way.Place : way.SearchName,Address=way.Address,Street=way.Street,Voice=way.Voice,
                Level=way.Layer,HasLevel=way.HasLayer,Tags=way.Tags,OsmId=way.Id,OsmType="way",MapSource=mapNames[way.File] };
        void PublishPoint(Way way,Spot point) {
            world.ImportPlace(point,way.Place!="",way.SearchName!="");
            if(way.Address!="") world.AddAddress(point);
        }
        // Non-routable outlines need coordinates, not graph vertices. Keep the
        // original averaging order, including a repeated closing vertex.
        void Outline(Way way,bool area,bool describe,HashSet<long> areas,HashSet<long> namedWays,
            (double X,double Y)[] scratch) {
            int length=way.Nodes.Length,count=0;
            bool measure=describe && way.Voice!=PlaceVoice.None && length>=4;
            var points=area || measure && length>scratch.Length ? new (double X,double Y)[length] : measure ? scratch : null;
            double x=0,y=0;
            foreach(long id in way.Nodes) {
                if(!nodes.ReadCoordinate(id,out double px,out double py,required:true)) continue;
                if(points!=null) points[count]=(px,py);
                if(describe) { x+=px; y+=py; }
                count++;
            }
            if(area && count==length && areas.Add(way.Id) &&
                !world.Acoustics.TryAddSpatialArea(points,way.Zone.Value,way.LinearZone))
                world.Acoustics.AddArea(way.Nodes.Select(id=>nodes[id]).ToArray(),way.Zone.Value,way.LinearZone);
            if(!describe || count==0 || !namedWays.Add(way.Id)) return;
            var point=WayPoint(way,x/count,y/count);
            if(measure && count>=4) {
                double reach=0;
                for(int i=0;i<count;i++) {
                    double dx=points[i].X-point.X,dy=points[i].Y-point.Y;
                    reach=Math.Max(reach,dx*dx+dy*dy);
                }
                point.VoiceRadius=Math.Min(55,Math.Sqrt(reach)*0.27);
            }
            PublishPoint(way,point);
        }
        internal static string LinkProgress(long processed,int region,int total,int percent) {
            string message=GameLanguage.Text(
                $"Соединяю дорожную сеть и адреса. Обработано объектов: {processed}.",
                $"Linking roads and addresses. {processed} map features processed.");
            if(percent<0 || total==0) return message;
            return message+GameLanguage.Text(
                $" Прочитано {percent}% слоя дорог. Карта {region} из {total}.",
                $" {percent}% of the road layer read. Map {region} of {total}.");
        }
        World Build(bool auto,ImportRoadStore roadStore,Action<string> progress,bool spatial) {
            JoinClippedEnds();
            var namedWays=new HashSet<long>();
            var areas=new HashSet<long>();
            var scratch=new (double X,double Y)[128];
            long processed=0;
            foreach(var way in ReadWays(true)) {
                if(++processed%10000==0) progress(LinkProgress(processed,layerNumber,layers?.Length??0,layerRead));
                bool area=way.Zone.HasValue && !areas.Contains(way.Id);
                bool describe=(way.Place!="" || way.SearchName!="" || way.Address!="") && !namedWays.Contains(way.Id);
                if(describe && way.Address!="" && way.Place=="" && way.SearchName=="" && world.DiskAddresses!=null &&
                    !world.DiskAddresses.IsBuilding) describe=false;
                bool geometryOnly=!way.Drive && way.Track==TrackKind.None;
                if(geometryOnly && !describe && !area) continue;
                if(geometryOnly && (!describe || way.Aliases==null) && (!area || spatial)) {
                    Outline(way,area,describe,areas,namedWays,scratch);
                    continue;
                }
                // Normalize before splitting into pinned and disk-backed edges.
                // Both encoders must see the same rule identities.
                if(way.Drive) way.Traffic=CommonRules(way.Traffic);
                bool placement=way.Drive && (HasPlacement(way.Forward) || HasPlacement(way.Backward));
                bool voice=describe && way.Voice!=PlaceVoice.None && way.Nodes.Length>=4;
                var vertices=area || placement || voice ? way.Nodes.Select(n=>nodes[n]).ToArray() : null;
                if(area && vertices.All(p=>p!=null && p!=RoadPending) && areas.Add(way.Id))
                    world.Acoustics.AddArea(vertices,way.Zone.Value,way.LinearZone);
                if(geometryOnly && !describe) continue;
                double x=0,y=0;
                int count=0;
                GeoPoint prev=null;
                long previousId=0;
                double[] chain=placement ? PlacementChain(vertices) : null;
                int nodeIndex=0;
                int style=-1;
                foreach(long id in way.Nodes) {
                    var point=vertices==null ? nodes[id] : vertices[nodeIndex];
                    GeoPoint p=point==RoadPending ? null : point;
                    if(way.Track!=TrackKind.None && prev!=null && p!=null)
                        world.Tracks.Add(way.Track,prev.X,prev.Y,p.X,p.Y,
                            way.TrackLevel,way.TrackSilent);
                    if(p!=null && way.Aliases!=null) way.Aliases.Include(p);
                    if(p!=null && describe) { x+=p.X; y+=p.Y; count++; }
                    if(way.Drive && prev!=null && p!=null && !HasSegment((Spot)prev,(Spot)p,way.Id)) {
                        var context=way.Context;
                        if(tramSegments.Count>0 && tramSegments.Contains(Segment(previousId,id,way.Layer))) context|=RoadContext.EmbeddedRails;
                        var from=(Spot)prev; var to=(Spot)p;
                        var startImpact=Contact(from,previousId,way.Layer,context);
                        var endImpact=Contact(to,id,way.Layer,context);
                        if(style>=0 && chain==null && context==way.Context &&
                            startImpact==RoadImpact.None && endImpact==RoadImpact.None &&
                            from.Control==null && to.Control==null && from.Tags==null && to.Tags==null) {
                            roadStore.ContinuePlain(from,to,way,style,nodeIndex);
                            prev=p; previousId=id; nodeIndex++;
                            continue;
                        }
                        var edge=Connect(from,to,way.Name,way.Surface,way.Direction,way.HalfWidth,way.Id,context,
                            startImpact,endImpact,way.Motorway,way.ResidentialStreet,
                            way.Traffic,way.Forward,way.Backward,way.TrafficSide,way.Layer,attach:roadStore==null);
                        if(edge!=null) {
                            if(chain!=null) ApplyPlacement(edge,chain[nodeIndex-1],chain[nodeIndex]);
                            edge.AtWayStart=edge.Back.WayEnd=nodeIndex==1;
                            edge.WayEnd=edge.Back.AtWayStart=nodeIndex==way.Nodes.Length-1;
                            edge.HasLayer=edge.Back.HasLayer=way.HasLayer;
                            edge.NameIsReference=edge.Back.NameIsReference=way.NameIsReference;
                            edge.Access=way.ForwardAccess; edge.Back.Access=way.BackwardAccess;
                            edge.Toll=way.ForwardToll; edge.Back.Toll=way.BackwardToll;
                            edge.TollAtEnd=RoadToll.ReadPoint(to,edge.MappedForward);
                            edge.Back.TollAtEnd=RoadToll.ReadPoint(from,edge.Back.MappedForward);
                            world.HasTolls|=edge.Toll!=null || edge.Back.Toll!=null || edge.TollAtEnd!=null || edge.Back.TollAtEnd!=null;
                            world.HasAdvisories|=Drive.AdvisoryKph(edge)>0 || Drive.AdvisoryKph(edge.Back)>0;
                            roadStore?.Add(edge,way,ref style);
                        }
                    }
                    prev=p; previousId=id; nodeIndex++;
                }
                if(way.Aliases!=null) world.AddStreetNames(way.Aliases);
                if(count>0 && describe && namedWays.Add(way.Id)) {
                    var point=WayPoint(way,x/count,y/count);
                    if(voice && count>=4) {
                        double reach=0;
                        foreach(var p in vertices)
                            if(p!=null && p!=RoadPending) reach=Math.Max(reach,Square(p,point.X,point.Y));
                        point.VoiceRadius=Math.Min(55,Math.Sqrt(reach)*0.27);
                    }
                    PublishPoint(way,point);
                }
            }
            if(roadStore!=null) progress(GameLanguage.Text(
                $"Записано участков дорог на диск: {roadStore.Count}.",
                $"Road segments written to disk: {roadStore.Count}."));
            progress(GameLanguage.Text("Обрабатываю паромные переправы и границы.","Processing ferry crossings and boundaries."));
            SaveLinkData();
            BuildFerries();
            ways.Clear(); ways.TrimExcess();
            BuildGeography();
            geometry.Clear(); geometry.TrimExcess();
            geography.Clear(); geography.TrimExcess();
            trackNodes.Clear(); trackNodes.TrimExcess();
            tramSegments.Clear(); tramSegments.TrimExcess();
            laneRules.Clear(); laneRules.TrimExcess();
            commonTraffic.Clear(); commonTraffic.TrimExcess();
            var retained=RelationNodes();
            progress(GameLanguage.Text("Проверяю перекрёстки и ограничения поворотов.","Checking intersections and turn restrictions."));
            // A clipped junction can have several ids. Ordinal is unused before paging.
            // Mark it in place instead of allocating a HashSet for every junction.
            foreach(var value in nodes.Drain()) {
                var junction=value as Spot;
                if(junction==null || !junction.HasRoads || junction.Ordinal==-1) continue;
                junction.Ordinal=-1;
                world.JunctionData.Add(junction);
                int count=world.JunctionData.Count;
                if((count&524287)==0) progress(GameLanguage.Text(
                    $"Собираю дорожную сеть. Узлов: {count}.",$"Building the road network. {count} nodes processed."));
            }
            nodes.Dispose();
            nodes=retained;
            foreach(var junction in world.Junctions) junction.Ordinal=0;
            foreach(var area in railStopAreas.Where(area=>area.Any(world.LongDistanceStops.Contains)).ToArray())
                world.LongDistanceStops.UnionWith(area);
            railStopAreas.Clear(); railStopAreas.TrimExcess();
            var restrictedPoints=new HashSet<Spot>();
            var viaWays=new HashSet<long>();
            foreach(var group in restrictions.Values) foreach(var rule in group) {
                if(rule.Node==0) viaWays.Add(rule.Via[0]);
                else {
                    GeoPoint via;
                    if(nodes.TryGetValue(rule.Node,out via) && via is Spot && ((Spot)via).HasRoads)
                        restrictedPoints.Add((Spot)via);
                }
            }
            var turns=new NodeProgress(progress,world.Junctions.Count,
                GameLanguage.Text("Проверяю ограничения поворотов","Checking turn restrictions"));
            int checkedNodes=0;
            foreach(var point in world.Junctions) {
                turns.Update(checkedNodes++);
                if(point.Link is {} list && !list.RequiresRules(viaWays)) continue;
                foreach(var road in point.Roads) {
                    if(viaWays.Count!=0 && viaWays.Contains(road.WayId)) restrictedPoints.Add(point);
                    RoadLinks.ApplyLevel(road);
                }
            }
            SpecialRoad.GroupReversibleRoads(world);
            ConnectRestrictions(restrictedPoints);
            ConnectLaneRelations();
            restrictions.Clear(); restrictions.TrimExcess();
            if(world.Junctions.Count==0) throw new InvalidDataException("В сборке карт нет автомобильных дорог.");
            double cx=0,cy=0;
            if(auto) {
                double left=double.MaxValue,right=double.MinValue,bottom=double.MaxValue,top=double.MinValue;
                foreach(var point in world.Junctions) {
                    if(point.X<left) left=point.X;
                    if(point.X>right) right=point.X;
                    if(point.Y<bottom) bottom=point.Y;
                    if(point.Y>top) top=point.Y;
                }
                cx=(left+right)/2; cy=(bottom+top)/2;
            }
            world.Start=world.Junctions.Where(p=>p.Link?.HasExit ?? p.Roads.Any(r=>r.Allowed && r.Ferry==null))
                .Aggregate((Spot)null,(best,p)=>best==null || Square(p,cx,cy)<Square(best,cx,cy) ? p : best);
            world.Index(progress);
            AttachCameras(); nodes=null;
            return world;
        }
        static bool HasPlacement(RoadFeatures f) {
            return f!=null && (f.Placement!="" || f.PlacementStart!="" || f.PlacementEnd!="");
        }
        static double[] PlacementChain(GeoPoint[] vertices) {
            var chain=new double[vertices.Length];
            for(int i=1;i<chain.Length;i++) {
                var a=vertices[i-1]; var b=vertices[i];
                chain[i]=chain[i-1]+(a==null || b==null || a==RoadPending || b==RoadPending ? 0 : Math.Sqrt(Square(a,b.X,b.Y)));
            }
            double length=chain[chain.Length-1];
            if(length>0) for(int i=1;i<chain.Length;i++) chain[i]/=length;
            return chain;
        }
        static void ApplyPlacement(Road forward,double start,double end) {
            var mapping=HasPlacement(forward.Features) ? forward : forward.Back;
            var f=mapping.Features;
            double a=RoadFeatures.PlacementOffset(f.PlacementStart=="" ? f.Placement : f.PlacementStart,mapping.Rules,mapping.HalfWidth);
            double b=RoadFeatures.PlacementOffset(f.PlacementEnd=="" ? f.Placement : f.PlacementEnd,mapping.Rules,mapping.HalfWidth);
            if(mapping!=forward) { double swap=-a; a=-b; b=swap; }
            forward.AxisStart=a+(b-a)*start; forward.AxisEnd=a+(b-a)*end;
            forward.Back.AxisStart=-forward.AxisEnd; forward.Back.AxisEnd=-forward.AxisStart;
        }
        static double Square(GeoPoint p,double x,double y) { return (p.X-x)*(p.X-x)+(p.Y-y)*(p.Y-y); }
        void AddRestriction(long id,OsmMember[] members,Dictionary<string,string> tags) {
            if(Get(tags,"type")!="restriction" || Get(tags,"except").Split(';').Select(s=>s.Trim())
                .Any(s=>s=="motorcar" || s=="motor_vehicle" || s=="vehicle")) return;
            string kind=new[] {"restriction:motorcar","restriction:motor_vehicle","restriction:vehicle","restriction"}
                .Select(key=>Get(tags,key)).FirstOrDefault(s=>s!="")??"";
            if(!kind.StartsWith("no_",StringComparison.Ordinal) && !kind.StartsWith("only_",StringComparison.Ordinal)) return;
            var via=members.Where(m=>m.Role=="via").ToArray();
            bool viaNode=via.Length==1 && via[0].Type==0;
            if(via.Length==0 || (!viaNode && via.Any(m=>m.Type!=1))) return;
            RecordRelation(Record.Restriction,id,members,tags);
            foreach(var from in members.Where(m=>m.Role=="from" && m.Type==1))
                foreach(var to in members.Where(m=>m.Role=="to" && m.Type==1)) {
                    List<TurnRelation> incoming;
                    if(!restrictions.TryGetValue(from.Id,out incoming)) restrictions.Add(from.Id,incoming=new List<TurnRelation>());
                    incoming.Add(new TurnRelation { Id=id,From=from.Id,To=to.Id,Kind=kind,
                        Node=viaNode ? via[0].Id : 0,Via=viaNode ? new long[0] : via.Select(m=>m.Id).ToArray() });
                }
        }
        void ConnectRestrictions(IEnumerable<Spot> candidates) {
            if(restrictions.Count==0) return;
            int pathId=0;
            foreach(var spot in candidates) foreach(var opposite in spot.Roads) {
                Road incoming=opposite.Back;
                List<TurnRelation> relations;
                if(!incoming.Allowed || !restrictions.TryGetValue(incoming.WayId,out relations)) continue;
                foreach(var rule in relations) {
                    // A forced return on a closed approach must not survive reopening.
                    // Keep ordinary turn restrictions, including no_u_turn, intact.
                    if(rule.Kind=="only_u_turn" && rule.From==rule.To && incoming.Access!=null &&
                       incoming.Access.Restriction==RoadRestriction.Closure && incoming.Access.Conditional==null) continue;
                    var paths=new List<Road[]>();
                    if(rule.Node!=0) {
                        GeoPoint via;
                        if(!nodes.TryGetValue(rule.Node,out via) || via!=spot) continue;
                        foreach(var exit in spot.Roads.Where(r=>r.Allowed && r.WayId==rule.To && RoadLinks.Connects(incoming,r))) {
                            bool uturn=rule.Kind.EndsWith("_u_turn",StringComparison.Ordinal);
                            if(rule.From==rule.To && (exit==incoming.Back)!=uturn) continue;
                            paths.Add(new[] {exit});
                        }
                    } else {
                        foreach(var via in spot.Roads.Where(r=>r.Allowed && r!=incoming.Back && r.WayId==rule.Via[0] && RoadLinks.Connects(incoming,r)))
                            TraceVia(via,rule,0,new List<Road>(),paths);
                    }
                    foreach(var exits in paths) {
                        if(incoming.Turns==null) incoming.Turns=new List<TurnPath>();
                        if(incoming.Turns.Any(p=>p.Relation==rule.Id && p.Exits.SequenceEqual(exits))) continue;
                        // Newly joined paths must not collide with a path id
                        // already allocated by a regional importer.
                        var path=new TurnPath {Relation=rule.Id,Id=world.Regions==null ? ++pathId : --pathId,Exits=exits,
                            Only=rule.Kind.StartsWith("only_",StringComparison.Ordinal)};
                        incoming.Turns.Add(path);
                        if(world.Regions!=null) incoming.To.Pages.Region.Network.KeepRestriction(incoming);
                    }
                }
            }
        }
        static void TraceVia(Road current,TurnRelation rule,int index,List<Road> prefix,List<Road[]> paths) {
            if(prefix.Count>=160 || paths.Count>=24 || prefix.Contains(current)) return;
            prefix.Add(current);
            foreach(var next in current.To.Roads) {
                if(!next.Allowed || next==current.Back || !RoadLinks.Connects(current,next)) continue;
                if(index+1==rule.Via.Length && next.WayId==rule.To) {
                    paths.Add(prefix.Concat(new[] {next}).ToArray());
                } else if(index+1<rule.Via.Length && next.WayId==rule.Via[index+1]) {
                    TraceVia(next,rule,index+1,prefix,paths);
                } else if(next.WayId==current.WayId) TraceVia(next,rule,index,prefix,paths);
            }
            prefix.RemoveAt(prefix.Count-1);
        }
        static readonly WayTraffic TrainingRoadRules=TrafficRules.Read(null,"residential",0);
        static readonly WayTraffic TrainingForwardRules=TrafficRules.Read(null,"residential",1),TrainingBackwardRules=TrafficRules.Read(null,"residential",-1);
        internal static Road Connect(Spot a,Spot b,string name,string surface,int direction,double halfWidth=3.25,long way=0,
            RoadContext context=RoadContext.Open,RoadImpact? atA=null,RoadImpact? atB=null,bool motorway=false,bool residentialStreet=false,
            WayTraffic traffic=null,RoadFeatures forwardFeatures=null,RoadFeatures backwardFeatures=null,int trafficSide=0,int layer=0,bool attach=true,Road reusable=null) {
            double dx=b.X-a.X,dy=b.Y-a.Y,length=Math.Sqrt(dx*dx+dy*dy);
            if(length<0.05) return null;
            var forward=reusable??new Road();
            var back=forward.Back??new Road();
            if(reusable!=null) {
                if(attach) throw new InvalidOperationException();
                forward.ResetImportState();
                back.ResetImportState();
            }
            forward.To=b; back.To=a; back.Back=forward;
            forward.Angle=Math.Atan2(dx,dy); back.Angle=Math.Atan2(-dx,-dy);
            forward.Allowed=direction>=0; back.Allowed=direction<=0;
            forward.Name=back.Name=name; forward.Surface=back.Surface=surface;
            forward.Length=back.Length=length; forward.HalfWidth=back.HalfWidth=halfWidth;
            forward.WayId=back.WayId=way; forward.Context=back.Context=context;
            forward.Motorway=back.Motorway=motorway; forward.ResidentialStreet=back.ResidentialStreet=residentialStreet;
            var rules=traffic??(direction>0 ? TrainingForwardRules : direction<0 ? TrainingBackwardRules : TrainingRoadRules);
            forward.MappedForward=true;
            forward.AtWayStart=forward.WayEnd=back.AtWayStart=back.WayEnd=true;
            forward.Rules=rules.Forward; back.Rules=rules.Backward;
            forward.Features=forwardFeatures; back.Features=backwardFeatures;
            forward.Layer=back.Layer=layer; forward.TrafficSide=back.TrafficSide=trafficSide;
            forward.Control=b.Control!=null && b.Control.Direction>=0 ? b.Control : null;
            back.Control=a.Control!=null && a.Control.Direction<=0 ? a.Control : null;
            forward.EndImpact=atB??b.Impact; back.EndImpact=atA??a.Impact;
            forward.Back=back;
            if(attach) { a.Roads.Add(forward); b.Roads.Add(back); }
            return forward;
        }
        void Xml(string file,int pass) {
            bool readWays=pass==0;
            using(var input=string.Equals(file,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"junction-course.osm"),StringComparison.OrdinalIgnoreCase) ?
                typeof(MapImport).Assembly.GetManifestResourceStream("junction-course.osm")??File.OpenRead(file) : File.OpenRead(file))
            using(var reader=XmlReader.Create(input,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit })) {
                while(reader.Read()) {
                    if(reader.NodeType!=XmlNodeType.Element) continue;
                    bool relation=reader.Name=="relation";
                    if(pass<0 ? !relation : readWays ? !relation && reader.Name!="way" : reader.Name!="node") continue;
                    long id=XmlConvert.ToInt64(reader.GetAttribute("id"));
                    double lat=pass!=1 ? 0 : XmlConvert.ToDouble(reader.GetAttribute("lat"));
                    double lon=pass!=1 ? 0 : XmlConvert.ToDouble(reader.GetAttribute("lon"));
                    var tags=new Dictionary<string,string>();
                    var refs=readWays ? new List<long>() : null;
                    var members=relation ? new List<OsmMember>() : null;
                    using(var sub=reader.ReadSubtree()) {
                        sub.Read();
                        while(sub.Read()) {
                            if(sub.NodeType!=XmlNodeType.Element) continue;
                            if(sub.Name=="tag") tags[sub.GetAttribute("k")]=sub.GetAttribute("v");
                            if(readWays && sub.Name=="nd") refs.Add(XmlConvert.ToInt64(sub.GetAttribute("ref")));
                            if(relation && sub.Name=="member") {
                                string type=sub.GetAttribute("type");
                                members.Add(new OsmMember {Id=XmlConvert.ToInt64(sub.GetAttribute("ref")),Role=sub.GetAttribute("role"),
                                    Type=type=="node" ? 0 : type=="way" ? 1 : 2});
                            }
                        }
                    }
                    if(relation) RegionRelation(id,members.ToArray(),tags,false,pass==0);
                    else if(readWays) RegionWay(id,refs.ToArray(),tags,false); else RegionNode(id,lat,lon,tags,false);
                }
            }
        }
    }


    static class Pbf {
        // Each cursor is a slice of the current block. Copies have their own
        // position, and only Packed advances a cursor owned by its caller.
        struct Wire {
            readonly byte[] data;
            int offset;
            readonly int end;
            public Wire(byte[] bytes) : this(bytes,0,bytes.Length) {}
            Wire(byte[] bytes, int start, int length) { data = bytes; offset = start; end = start + length; }
            public bool More { get { return offset < end; } }
            public long Var() {
                ulong value = 0;
                for (int shift = 0; shift < 64 && More; shift += 7) {
                    byte b = data[offset++];
                    if(shift==63 && b>1) throw new InvalidDataException("Повреждённое число PBF.");
                    value |= ((ulong)b & 127) << shift;
                    if (b < 128) return unchecked((long)value);
                }
                throw new InvalidDataException("Повреждённое число PBF.");
            }
            int Length() {
                long size=Var();
                if(size<0 || size>end-offset) throw new InvalidDataException("Повреждённое поле PBF.");
                return (int)size;
            }
            public Wire Child() {
                int size=Length();
                var result=new Wire(data,offset,size);
                offset+=size;
                return result;
            }
            // A block is consumed synchronously. No Wire can outlive that
            // call, so the next block may reuse the same bounded byte buffer.
            internal static Wire Read(Stream input,int size,ref byte[] buffer) {
                if(size<=0 || size>32*1024*1024) throw new InvalidDataException("Недопустимый размер блока PBF.");
                byte[] bytes;
                if(size>2*1024*1024) bytes=GC.AllocateUninitializedArray<byte>(size);
                else {
                    if(buffer==null || buffer.Length<size)
                        buffer=GC.AllocateUninitializedArray<byte>((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)size));
                    bytes=buffer;
                }
                input.ReadExactly(bytes.AsSpan(0,size));
                return new Wire(bytes,0,size);
            }
            public Stream Stream() { return new MemoryStream(data, offset, end-offset, false); }
            public string Str() { return Encoding.UTF8.GetString(data,offset,end-offset); }
            public void Skip(int type) {
                switch (type) {
                    case 0: Var(); break;
                    case 2:
                        int size=Length();
                        offset+=size;
                        break;
                    case 1: offset += 8; break;
                    case 5: offset += 4; break;
                    default: throw new InvalidDataException("Неизвестное поле PBF.");
                }
                if (offset > end) throw new EndOfStreamException();
            }
        }
        static long Signed(long n) { return (long)((ulong)n >> 1) ^ -(n & 1); }
        static void Packed(ref Wire source, int type, List<long> target) {
            if (type == 0) { target.Add(source.Var()); return; }
            if(type!=2) throw new InvalidDataException("Повреждённое поле PBF.");
            var vals = source.Child();
            while (vals.More) target.Add(vals.Var());
        }
        // Verify the framing of the entire download without decompressing every block twice.
        internal static void ValidateDownload(string file,System.Threading.CancellationToken token) {
            bool header=false,data=false;
            using(var input=new BinaryReader(File.OpenRead(file))) {
                var stream=input.BaseStream;
                while(stream.Position<stream.Length) {
                    token.ThrowIfCancellationRequested();
                    int size=System.Net.IPAddress.NetworkToHostOrder(input.ReadInt32());
                    var info=new Wire(Exact(input,size,65536));
                    string kind=""; int length=0;
                    while(info.More) {
                        int tag=(int)info.Var();
                        if(tag==10) kind=info.Child().Str();
                        else if(tag==24) length=checked((int)info.Var());
                        else info.Skip(tag&7);
                    }
                    if(length<=0 || length>32*1024*1024 || length>stream.Length-stream.Position)
                        throw new InvalidDataException("Файл карты обрывается внутри блока PBF.");
                    if(!header) {
                        if(kind!="OSMHeader") throw new InvalidDataException("Источник вернул данные другого формата.");
                        Unpack(new Wire(Exact(input,length,32*1024*1024)));
                        header=true;
                    } else {
                        if(kind=="OSMData") data=true;
                        stream.Seek(length,SeekOrigin.Current);
                    }
                }
            }
            if(!data) throw new InvalidDataException("В файле карты нет данных OSM.");
        }
        public static bool IsClipped(string file) {
            using(var input=new BinaryReader(File.OpenRead(file))) {
                var info=new Wire(Exact(input,System.Net.IPAddress.NetworkToHostOrder(input.ReadInt32()),65536));
                string kind=""; int length=0;
                while(info.More) {
                    int tag=(int)info.Var();
                    if(tag==10) kind=info.Child().Str();
                    else if(tag==24) length=checked((int)info.Var());
                    else info.Skip(tag&7);
                }
                if(kind!="OSMHeader") return false;
                var header=Unpack(new Wire(Exact(input,length,32*1024*1024)));
                while(header.More) {
                    int tag=(int)header.Var();
                    if(tag==130 && header.Child().Str().StartsWith("osm-cutter/",StringComparison.Ordinal)) return true;
                    if(tag!=130) header.Skip(tag&7);
                }
                return false;
            }
        }
        public static void Read(string file, Action<long,double,double,Dictionary<string,string>> node,
            Action<long,long[],Dictionary<string,string>> way,Action<long,OsmMember[],Dictionary<string,string>> relation=null,
            Dictionary<long,int> index=null,bool reuseNodeTags=false,Action<int> percent=null,Dictionary<string,string> wayBuffer=null) {
            int wanted=(node!=null ? 1 : 0)|(way!=null ? 2 : 0)|(relation!=null ? 4 : 0);
            bool header = false;
            using (var input = new BinaryReader(File.OpenRead(file))) {
                int reported=-1;
                byte[] payload=null,decoded=null;
                long total=input.BaseStream.Length;
                // Later passes skip entire runs of other block types. Count only
                // blocks this pass will decode, so roads don't start at e.g. 60%.
                int relevant=percent!=null && index!=null ? index.Values.Count(mask=>(mask&wanted)!=0) : 0;
                int completed=0;
                while (input.BaseStream.Position < input.BaseStream.Length) {
                    int current=relevant>0 ? Math.Min(99,(int)(completed*100L/relevant)) : (int)(input.BaseStream.Position*100L/total);
                    if(current!=reported) { reported=current; percent?.Invoke(current); }
                    int size = System.Net.IPAddress.NetworkToHostOrder(input.ReadInt32());
                    var info = new Wire(Exact(input, size, 65536));
                    string kind = "";
                    int length = 0;
                    while (info.More) {
                        int tag = (int)info.Var();
                        if (tag == 10) kind = info.Child().Str();
                        else if (tag == 24) length = checked((int)info.Var());
                        else info.Skip(tag & 7);
                    }
                    long offset=input.BaseStream.Position;
                    int flags;
                    if(kind=="OSMData" && header && index!=null && index.TryGetValue(offset,out flags) && (flags&wanted)==0) {
                        if(length<=0 || length>32*1024*1024 || length>input.BaseStream.Length-offset)
                            throw new InvalidDataException("Недопустимый размер блока PBF.");
                        input.BaseStream.Seek(length,SeekOrigin.Current);
                        continue;
                    }
                    var blob=Wire.Read(input.BaseStream,length,ref payload);
                    if (kind == "OSMHeader") { header = true; continue; }
                    if (!header) throw new InvalidDataException("Отсутствует заголовок OSM PBF.");
                    if(kind=="OSMData") {
                        flags=Block(Unpack(blob,ref decoded),node,way,relation,wanted,reuseNodeTags,wayBuffer);
                        if(index!=null) index[offset]=flags;
                        if(relevant>0 && (flags&wanted)!=0) completed++;
                    }
                }
            }
            if (!header) throw new InvalidDataException("Пустой файл PBF.");
            percent?.Invoke(100);
        }
        static byte[] Exact(BinaryReader input, int size, int max) {
            if (size <= 0 || size > max) throw new InvalidDataException("Недопустимый размер блока PBF.");
            var bytes = input.ReadBytes(size);
            if (bytes.Length != size) throw new EndOfStreamException();
            return bytes;
        }
        static Wire Unpack(Wire blob) {
            byte[] buffer=null;
            return Unpack(blob,ref buffer);
        }
        static Wire Unpack(Wire blob,ref byte[] buffer) {
            Wire compressed=default;
            int size = 0;
            while (blob.More) {
                int tag = (int)blob.Var();
                if (tag == 10) return blob.Child();
                if (tag == 16) size = checked((int)blob.Var());
                else if (tag == 26) compressed = blob.Child();
                else blob.Skip(tag & 7);
            }
            if (!compressed.More || size <= 0 || size > 32*1024*1024)
                throw new InvalidDataException("Поддерживаются блоки PBF без сжатия или со сжатием zlib.");
            using (var input = compressed.Stream()) {
                if (input.Length < 6) throw new InvalidDataException("Неполный блок zlib.");
                // Reading raw deflate would skip validation of the zlib header and checksum.
                using(var decoder=new ZLibStream(input,CompressionMode.Decompress)) {
                    var result=Wire.Read(decoder,size,ref buffer);
                    if(decoder.ReadByte()!=-1) throw new InvalidDataException("Неверный размер блока zlib.");
                    return result;
                }
            }
        }
        static int Block(Wire block, Action<long,double,double,Dictionary<string,string>> node,
            Action<long,long[],Dictionary<string,string>> way,Action<long,OsmMember[],Dictionary<string,string>> relation,int wanted,bool reuseNodeTags,Dictionary<string,string> wayBuffer) {
            int scale = 100;
            long lat0 = 0, lon0 = 0;
            Wire table=default;
            var groups = new List<Wire>();
            int flags=0;
            while (block.More) {
                int tag = (int)block.Var();
                switch (tag) {
                    case 10:
                        table=block.Child(); break;
                    case 18:
                        groups.Add(block.Child());
                        break;
                    case 136: scale = checked((int)block.Var()); break;
                    case 152: lat0 = block.Var(); break;
                    case 160: lon0 = block.Var(); break;
                    default: block.Skip(tag & 7); break;
                }
            }
            // The first pass also inventories all groups for later passes.
            // Decode text only on the first entity needed by this pass.
            List<string> strings=null;
            List<long> keys=null,values=null,ids=null;
            foreach(var slice in groups) {
                var group=slice;
                while(group.More) {
                    int tag=(int)group.Var();
                    int type=tag switch {10 or 18=>1,26=>2,34=>4,_=>0};
                    flags|=type;
                    if((wanted&type)==0) { group.Skip(tag&7); continue; }
                    if(strings==null) {
                        strings=new List<string>();
                        while(table.More) {
                            int entry=(int)table.Var();
                            if(entry==10) strings.Add(table.Child().Str()); else table.Skip(entry&7);
                        }
                    }
                    if(tag==18) Dense(group.Child(),strings,scale,lat0,lon0,node,reuseNodeTags);
                    else if(tag==34) Relation(group.Child(),strings,relation);
                    else Entity(group.Child(),strings,scale,lat0,lon0,tag==10 ? node : null,tag==26 ? way : null,
                        keys??=new(),values??=new(),ids??=new(),tag==26 ? wayBuffer : null);
                }
            }
            return flags;
        }
        static void Relation(Wire row,List<string> strings,Action<long,OsmMember[],Dictionary<string,string>> load) {
            var keys=new List<long>(); var values=new List<long>();
            var roles=new List<long>(); var ids=new List<long>(); var types=new List<long>();
            long id=0;
            bool hasId=false;
            while(row.More) {
                int tag=(int)row.Var();
                switch(tag>>3) {
                    case 1:
                        if(tag!=8) throw new InvalidDataException("Повреждённое поле PBF.");
                        id=row.Var(); hasId=true; break;
                    case 2: Packed(ref row,tag&7,keys); break;
                    case 3: Packed(ref row,tag&7,values); break;
                    case 8: Packed(ref row,tag&7,roles); break;
                    case 9: Packed(ref row,tag&7,ids); break;
                    case 10: Packed(ref row,tag&7,types); break;
                    default: row.Skip(tag&7); break;
                }
            }
            if(!hasId || keys.Count!=values.Count || ids.Count!=types.Count || ids.Count!=roles.Count)
                throw new InvalidDataException("Повреждённое поле PBF.");
            bool relevant=false;
            for(int i=0;i<keys.Count;i++) {
                if((ulong)keys[i]>=(ulong)strings.Count || (ulong)values[i]>=(ulong)strings.Count)
                    throw new InvalidDataException("Некорректные теги PBF.");
                string key=strings[(int)keys[i]], value=strings[(int)values[i]];
                if(key=="type" && value is "restriction" or "boundary" or "multipolygon" or "connectivity" or "enforcement" ||
                    key=="route" && value=="ferry" ||
                    (key=="route" || key=="route_master") && (value=="train" || TransitBuilder.Mode(value)!="") || key=="public_transport" && (value=="stop_area" || value=="stop_area_group")) {
                    relevant=true;
                }
            }
            if(!relevant) return;
            var tags=new Dictionary<string,string>();
            for(int i=0;i<keys.Count;i++) tags[strings[(int)keys[i]]]=strings[(int)values[i]];
            long member=0;
            var members=new OsmMember[ids.Count];
            for(int i=0;i<ids.Count;i++) {
                if((ulong)roles[i]>=(ulong)strings.Count || (ulong)types[i]>2)
                    throw new InvalidDataException("Повреждённое поле PBF.");
                member+=Signed(ids[i]);
                members[i]=new OsmMember {Id=member,Role=strings[(int)roles[i]],Type=(int)types[i]};
            }
            load(id,members,tags);
        }
        static void Entity(Wire row, List<string> strings, int scale, long lat0, long lon0,
            Action<long,double,double,Dictionary<string,string>> node, Action<long,long[],Dictionary<string,string>> way,
            List<long> keys,List<long> vals,List<long> ids,Dictionary<string,string> wayBuffer) {
            keys.Clear(); vals.Clear(); ids.Clear();
            long id = 0, lat = 0, lon = 0;
            bool hasId=false,hasLat=false,hasLon=false;
            while (row.More) {
                int tag = (int)row.Var(), field = tag >> 3;
                if (field == 2) Packed(ref row,tag & 7,keys);
                else if (field == 3) Packed(ref row,tag & 7,vals);
                else if (way != null && field == 8) Packed(ref row,tag & 7,ids);
                else if (tag == 8) { id = way!=null ? row.Var() : Signed(row.Var()); hasId=true; }
                else if (node != null && tag == 64) { lat = Signed(row.Var()); hasLat=true; }
                else if (node != null && tag == 72) { lon = Signed(row.Var()); hasLon=true; }
                else row.Skip(tag & 7);
            }
            // Missing coordinates are not the same as a node on the equator or prime meridian.
            if(!hasId || node!=null && !(hasLat && hasLon)) throw new InvalidDataException("Повреждённое поле PBF.");
            if(keys.Count!=vals.Count) throw new InvalidDataException("Некорректные теги PBF.");
            Dictionary<string,string> tags=null;
            if(keys.Count!=0) {
                tags=keys.Count<=64 && wayBuffer!=null ? wayBuffer : new Dictionary<string,string>(keys.Count);
                tags.Clear();
                for(int i=0;i<keys.Count;i++) {
                    if((ulong)keys[i]>=(ulong)strings.Count || (ulong)vals[i]>=(ulong)strings.Count)
                        throw new InvalidDataException("Некорректные теги PBF.");
                    tags[strings[(int)keys[i]]]=strings[(int)vals[i]];
                }
            }
            if (way != null) {
                long reference = 0;
                var refs=new long[ids.Count];
                for(int i=0;i<ids.Count;i++) refs[i]=reference+=Signed(ids[i]);
                way(id,refs,tags);
            } else node(id,(lat0 + scale*lat)*1e-9,(lon0 + scale*lon)*1e-9,tags);
        }
        // DenseNodes stores four independent columns. Traverse the original
        // bytes in lockstep, including repeated packed and unpacked fields.
        struct Column {
            Wire row;
            readonly int field;
            Wire packed;
            internal Column(Wire source,int field) { row=source; this.field=field; }
            internal bool Next(out long value) {
                while(!packed.More) {
                    if(!row.More) { value=0; return false; }
                    int tag=(int)row.Var();
                    if((tag>>3)!=field) { row.Skip(tag&7); continue; }
                    if((tag&7)==0) { value=row.Var(); return true; }
                    if((tag&7)!=2) throw new InvalidDataException("Повреждённое поле PBF.");
                    packed=row.Child();
                }
                value=packed.Var();
                return true;
            }
        }
        static void Dense(Wire row, List<string> strings, int scale, long lat0, long lon0,
            Action<long,double,double,Dictionary<string,string>> node,bool reuseTags) {
            var ids=new Column(row,1);
            var lats=new Column(row,8);
            var lons=new Column(row,9);
            var pairs=new Column(row,10);
            long id=0,lat=0,lon=0;
            Dictionary<string,string> scratch=null;
            bool hasTagColumn=false;
            while(ids.Next(out long delta)) {
                if(!lats.Next(out long dy) || !lons.Next(out long dx))
                    throw new InvalidDataException("Повреждённое поле PBF.");
                id+=Signed(delta); lat+=Signed(dy); lon+=Signed(dx);
                Dictionary<string,string> tags=null;
                // An entirely tagless block may omit keys_vals. Once present,
                // each node, even one with no tags, needs its own zero terminator.
                bool hasPair=pairs.Next(out long key);
                if(!hasPair && hasTagColumn) throw new InvalidDataException("Повреждённое поле PBF.");
                hasTagColumn=hasPair;
                if(hasPair && key!=0) {
                    tags=reuseTags ? scratch??=new() : new();
                    if(reuseTags) tags.Clear();
                    do {
                        if(!pairs.Next(out long value) || (ulong)key>=(ulong)strings.Count || (ulong)value>=(ulong)strings.Count)
                            throw new InvalidDataException("Повреждённое поле PBF.");
                        tags[strings[(int)key]]=strings[(int)value];
                        if(!pairs.Next(out key)) throw new InvalidDataException("Повреждённое поле PBF.");
                    } while(key!=0);
                }
                node(id,(lat0+scale*lat)*1e-9,(lon0+scale*lon)*1e-9,tags);
            }
            if(lats.Next(out _) || lons.Next(out _) || pairs.Next(out _))
                throw new InvalidDataException("Повреждённое поле PBF.");
        }
    }
}











