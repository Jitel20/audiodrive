using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using AudioDrive;

static class AuditGeoSmoke {
    static void Check(bool ok,string detail) {
        if(!ok) throw new InvalidOperationException("Map audit: "+detail);
    }

    // Real protobuf framing. Both untagged ways get their properties solely
    // from one relation. The camera has no direct tag on its device node.
    static void WriteMap(string file,bool cars=true,bool corrupt=false,bool incomplete=false) {
        using var output=new BinaryWriter(File.Create(file));
        static byte[] Var(int n) {
            using var buffer=new MemoryStream();
            using var w=new BinaryWriter(buffer);
            w.Write7BitEncodedInt(n);
            return buffer.ToArray();
        }
        static byte[] Join(params byte[][] data)=>data.SelectMany(x=>x).ToArray();
        static byte[] Field(byte tag,params byte[] bytes)=>Join([tag],Var(bytes.Length),bytes);
        void Blob(string type,byte[] content,bool pack) {
            byte[] blob;
            if(pack) {
                using var buffer=new MemoryStream();
                using(var z=new ZLibStream(buffer,CompressionLevel.Fastest,true)) z.Write(content);
                blob=Join([16],Var(content.Length),Field(26,buffer.ToArray()));
                if(corrupt) blob[^1]^=1;
            } else blob=Field(10,content);
            var header=Join(Field(10,Encoding.ASCII.GetBytes(type)),[24],Var(blob.Length));
            output.Write(IPAddress.HostToNetworkOrder(header.Length));
            output.Write(header);
            output.Write(blob);
        }
        Blob("OSMHeader",[8,1],false);
        var strings=new[]{"","highway","residential","type","route","ferry","duration","12",
            "enforcement","maxspeed","40","from","device","to","motorcar","no"};
        var table=Field(10,strings.SelectMany(s=>Field(10,Encoding.ASCII.GetBytes(s))).ToArray());
        var nodes=Field(18,new[]{0,10000,50000,90000,100000,5000}.SelectMany((x,i)=>
            Field(10,Join([8,(byte)(2*i+2),64,0,72],Var(2*x)))).ToArray());
        var ways=Field(18,Join(Field(26,8,10,18,1,1,26,1,2,66,2,2,2),
            Field(26,8,11,66,2,4,2),Field(26,8,12,66,2,6,2),
            Field(26,8,13,18,1,1,26,1,2,66,2,8,2)));
        var ferry=Field(34,Join([8,20],cars?Field(18,3,4,6):Field(18,3,4,6,14),
            cars?Field(26,4,5,7):Field(26,4,5,7,15),Field(66,0,0),Field(74,22,2),
            incomplete?Field(82,1):Field(82,1,1)));
        var camera=Field(34,8,21,18,3,3,8,9,26,3,8,9,10,66,3,11,12,13,74,3,2,10,7,82,3,0,0,0);
        Blob("OSMData",Join(table,nodes,ways,Field(18,Join(ferry,camera))),true);
    }

    static void Verify(World world) {
        var roads=world.Junctions.SelectMany(j=>j.Roads).ToArray();
        var approach=roads.Single(r=>r.WayId==10 && r.MappedForward);
        var target=roads.Single(r=>r.WayId==13 && r.MappedForward).To;
        Check(approach.Cameras?.Single().Limit?.Kph==40 && approach.Back.Cameras==null,"directional camera");
        var link=roads.Single(r=>r.Ferry!=null && r.MappedForward);
        Check(link.Ferry.Seconds==720 && link.Ferry.Path.Length==3,"multi-way ferry duration and geometry");
        var plans=RoutePlan.Alternatives(world,approach,0,target,null,0,120);
        Check(plans.Length==2 && plans.All(plan=>plan.Roads.Contains(link)),"both routes board at the terminal");
        Check(RoutePlan.Build(world,approach,0,target,avoidFerries:true)==null,"no route across water with ferries disabled");
    }

    static void CheckSpatialQueries() {
        static AdministrativeArea Square(string name,double radius,string country="") =>
            new(name,2,[[new(){X=-radius,Y=-radius},new(){X=radius,Y=-radius},new(){X=radius,Y=radius},
                new(){X=-radius,Y=radius},new(){X=-radius,Y=-radius}]],[],country);
        var w=new World();
        w.Administration.AddRange([Square("district",500),Square("wide",250000,"EE"),Square("local",1500,"LV")]);
        var expect=w.AreasAt(0,0).ToArray();
        w.Index();
        Check(w.AreasAt(0,0).SequenceEqual(expect) && CountryAccess.At(w,0,0)=="EE","administrative order and country tie");
        w.Administration.Reverse();
        w.Index();
        Check(w.AreasAt(0,0).SequenceEqual(expect.Reverse()) && CountryAccess.At(w,0,0)=="LV","reindexed borders");
        Check(!w.AreasAt(300000,0).Any() && CountryAccess.At(w,120000,0)=="EE","regional extent");
        foreach(int distance in new[]{15000,6000,1800}) {
            var a=new Spot {X=distance,Y=-200};
            var b=new Spot {X=distance,Y=200};
            w.JunctionData.AddRange([a,b]);
            MapImport.Connect(a,b,"","",0,way:distance);
        }
        for(int i=0;i<10000;i++) w.JunctionData.Add(new Spot{X=i+30000});
        w.Index();
        foreach(int min in new[]{1800,6000,15000}) {
            var start=RoutePlan.StartAt(w,new Spot(),(x,y)=>x>=min);
            Check(start?.Item1.WayId==min && start.Item2==200,"rural road search, minimum distance "+min);
        }
        Check(RoutePlan.StartAt(w,new Spot(),(x,y)=>false)==null,"no eligible road");
    }

    static void CheckApproaches() {
        var w=new World();
        Spot a=new(),b=new(){Y=100},c=new(){Y=300},d=new(){Y=500};
        Spot e=new(){X=49,Y=350},f=new(){X=49,Y=450};
        w.JunctionData.AddRange([a,b,c,d,e,f]);
        var start=MapImport.Connect(a,b,"Start","",1,way:1);
        var toll=MapImport.Connect(b,c,"Toll","",1,way:2);
        var arrival=MapImport.Connect(c,d,"Approach","",1,way:3);
        MapImport.Connect(e,f,"Isolated","",0,way:4);
        w.Index();
        var target=new Spot{X=49,Y=400};
        var plans=RoutePlan.Alternatives(w,start,0,target,null,0,150);
        Check(plans.Length==2 && plans.All(p=>p.Roads[^1]==arrival && p.DestinationDistance==49 && p.Meters==400),
            "both alternatives use a reachable approach when the closest road is isolated");
        Check(RoutePlan.Build(w,start,0,target)?.Roads[^1]==arrival,"fallback from disconnected nearest approach");
        target.X=51;
        Check(RoutePlan.Alternatives(w,start,0,target,null,0,150).Length==0,"isolated address outside the 50 m approach radius");
        target.X=50;
        toll.Toll=RoadToll.ReadWay(new() {{"toll","yes"}},"",true);
        Check(RoutePlan.Alternatives(w,start,0,target,null,0,150,true).Length==0,"avoid entering a paid road");
        Check(RoutePlan.Alternatives(w,start,0,target,null,0,150).Length==2,"allow paid road after changing preferences");
        Check(RoutePlan.Alternatives(w,toll,50,target,null,0,150,true).Length==2,"already on a paid road can leave");
        using var cancel=new System.Threading.CancellationTokenSource();
        bool stopped=false;
        try {
            int phase=0;
            RoutePlan.Alternatives(w,start,0,target,null,0,150,false,cancel:cancel.Token,
                progress:_=>{if(++phase==3) cancel.Cancel();});
        } catch(OperationCanceledException) { stopped=true; }
        Check(stopped,"second route still honours cancellation after first success");
    }

    static void CheckWorkerSearch(string directory) {
        string file=Path.Combine(directory,"worker.osm");
        File.WriteAllText(file,"""
            <osm version='0.6'>
              <node id='1' lat='50' lon='19'/><node id='2' lat='50' lon='19.01'/>
              <node id='3' lat='50.0001' lon='19.002'><tag k='addr:street' v='Kwiatowa'/><tag k='addr:housenumber' v='17'/></node>
              <node id='4' lat='50.0001' lon='19.003'><tag k='amenity' v='library'/><tag k='name' v='Biblioteka'/></node>
              <way id='10'><nd ref='1'/><nd ref='2'/><tag k='highway' v='residential'/>
                <tag k='name' v='Kwiatowa'/><tag k='name:en' v='Flower Street'/></way>
            </osm>
            """);
        string index=AddressStore.CachePath(directory,[file],null);
        var discarded=MapImport.LoadFlat([file],double.NaN,0,_=>{},null,null,index,1,prepareOnly:true);
        Check(discarded==null,"worker does not return a temporary graph");
        // Managed maps keep postings alongside content-addressed point parts.
        foreach(var suffix in new[]{TextSearchIndex.Suffix,PlaceSearchIndex.Suffix,TextSearchIndex.NameSuffix})
            Check(Directory.EnumerateFiles(Path.GetDirectoryName(index),"points-v1-*.bin"+suffix).Any(),
                "worker built point index "+suffix);
        var w=MapImport.Load([file],double.NaN,0,_=>{},addressIndex:index);
        Check(w.Junctions.Count==2 && w.Junctions[0].Roads.Single().WayId==10 &&
            RoutePlan.SearchStart(w,"Flower 17").Any(p=>p.OsmId==3) &&
            RoutePlan.SearchStart(w,"Kwiatowa 17").Any(p=>p.OsmId==3) &&
            RoutePlan.SearchStart(w,"Biblioteka").Any(p=>p.OsmId==4),"road, aliases, address and landmark after worker preparation");
    }

    public static void Run() {
        CheckApproaches();
        CheckSpatialQueries();
        Check(FerryInfo.Duration(" 01:05 ")==3900 && FerryInfo.Duration("PT12M")==720 &&
            FerryInfo.Duration(new string('9',400))==0 && FerryInfo.Duration("P800000000D")==0,
            "malformed durations fall back to the default crossing time");
        var folder=Directory.CreateTempSubdirectory("ad-geo-");
        try {
            CheckWorkerSearch(folder.FullName);
            string file=Path.Combine(folder.FullName,"test.pbf");
            WriteMap(file);
            Verify(MapImport.Load(file,double.NaN,double.NaN,_=>{}));
            string index=AddressStore.CachePath(folder.FullName,[file],null);
            for(int i=0;i<2;i++) Verify(MapImport.Load([file],double.NaN,double.NaN,_=>{},addressIndex:index));
            // Put each end of the extract within 12 m of the projection seam,
            // then look up its road from the other side of the wrap.
            foreach(int sign in new[]{1,-1}) {
                var map=MapImport.Load([file],double.NaN,double.NaN,_=>{},addressIndex:index);
                var origin=new MapLocation(0,sign==1 ? 179.9999 : -179.9899,111195);
                var region=new RegionalMap(map,origin,0,0);
                region.Include(new World());
                double x=sign*179.9999*origin.Scale;
                Check(region.RoadsNear(x,0,50).Any(),"road across longitude wrap "+sign);
                Check(!region.RoadsNear(0,0,50).Any(),"distant region excluded "+sign);
            }
            WriteMap(file,cars:false);
            Check(MapImport.Load(file,double.NaN,double.NaN,_=>{}).Junctions.SelectMany(j=>j.Roads).All(r=>r.Ferry==null),
                "pedestrian crossing excluded");
            foreach(bool corrupt in new[]{true,false}) {
                WriteMap(file,corrupt:corrupt,incomplete:!corrupt);
                bool rejected=false;
                try { Pbf.Read(file,null,null,(_,_,_)=>{}); }
                catch(InvalidDataException) { rejected=true; }
                Check(rejected,corrupt ? "bad zlib checksum" : "missing relation member type");
            }
        } finally { folder.Delete(true); }
        Console.WriteLine("PASS PBF ferry and camera relations, cached routes, vehicle restrictions, damaged blocks, area priority and remote addresses.");
    }
}
