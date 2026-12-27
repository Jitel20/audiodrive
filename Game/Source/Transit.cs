using System;
using System.Collections.Generic;
using System.Linq;

namespace AudioDrive {
    sealed class TransitStop {
        public long Id;
        public bool Way;
        public double Lat,Lon;
        public string Name,Language;
        public bool Request;
        public double Distance(double lat,double lon) {
            double a=Math.PI/180, y=Math.Sin((lat-Lat)*a/2), x=Math.Sin((lon-Lon)*a/2);
            return 12742000*Math.Asin(Math.Sqrt(Math.Min(1,y*y+x*x*Math.Cos(lat*a)*Math.Cos(Lat*a))));
        }
    }
    sealed class TransitCall {
        public TransitStop Stop,Platform;
        public bool EntryOnly,ExitOnly;
        public long[] TransferAreas;
    }
    sealed class TransitLine {
        public long Id,MasterId;
        public string Mode,Number,Name,Network,Operator,From,To,Source;
        public bool LeftTraffic;
        public TransitCall[] Calls;
        // Keep member order including repeated ways. Missing ways are gaps, never shortcuts.
        public long[] Ways;
        public string[] Roles;
        public bool MissingStops,MissingWays,Disconnected,Inferred;
        public bool Near(double lat,double lon) {
            return !MissingStops && Calls.Length>=2 && (Calls[0].Stop.Distance(lat,lon)<=50000 ||
                Calls[Calls.Length-1].Stop.Distance(lat,lon)<=50000);
        }
    }
    sealed class TransitSection {
        public int Forward,Backward,ForwardLanes,BackwardLanes;
        public string Name;
        public bool Tunnel;
    }
    sealed class TransitIndex {
        public Dictionary<long,TransitSection> Sections=new Dictionary<long,TransitSection>();
        public TransitLine[] Lines=new TransitLine[0];
        // Shared by all variants. Interleaved latitude/longitude in OSM E7 units.
        public Dictionary<long,int[]> Geometry=new Dictionary<long,int[]>();
    }
    sealed class TransitBuilder {
        readonly Dictionary<long,OsmMember[]> stopAreas=new Dictionary<long,OsmMember[]>();
        readonly Dictionary<long,OsmMember[]> interchangeGroups=new Dictionary<long,OsmMember[]>();
        sealed class Row {
            public string Source;
            public bool LeftTraffic;
            public OsmMember[] Members;
            public Dictionary<string,string> Tags;
        }
        readonly Dictionary<long,Row> rows=new Dictionary<long,Row>();
        readonly Dictionary<long,long> masterIds=new Dictionary<long,long>();
        readonly Dictionary<long,Dictionary<string,string>> parents=new Dictionary<long,Dictionary<string,string>>();
        readonly Dictionary<long,TransitSection> sections=new Dictionary<long,TransitSection>();
        readonly Dictionary<long,long[]> ways=new Dictionary<long,long[]>();
        readonly Dictionary<long,TransitStop> nodes=new Dictionary<long,TransitStop>();
        readonly Dictionary<long,TransitStop> platforms=new Dictionary<long,TransitStop>();
        readonly HashSet<long> stops=new HashSet<long>();
        static string Tag(Dictionary<string,string> tags,string key) {
            string s;
            return tags!=null && tags.TryGetValue(key,out s) ? s : "";
        }
        internal static string Mode(string value) {
            switch(value) {
                case "coach": return "bus";
                case "minibus": return "share_taxi";
                case "bus": case "trolleybus": case "share_taxi": case "tram":
                case "subway": case "light_rail": case "monorail": return value;
                default: return "";
            }
        }
        static bool Platform(string role) { return role.StartsWith("platform",StringComparison.Ordinal); }
        static bool Call(OsmMember m) {
            string r=m.Role??"";
            return Platform(r)||r.StartsWith("stop",StringComparison.Ordinal)||r=="forward_stop"||
                r=="backward_stop"||m.Type==0 && r=="";
        }
        public bool Relation(long id,OsmMember[] members,Dictionary<string,string> tags,string source=null,bool left=false) {
            string transport=Tag(tags,"public_transport");
            if(transport=="stop_area") {
                stopAreas[id]=members;
                return false; // Preserve the separate long-distance railway import.
            }
            if(transport=="stop_area_group") {
                interchangeGroups[id]=members;
                return true;
            }
            string type=Tag(tags,"type");
            if(type=="route_master" && Mode(Tag(tags,type))!="") {
                foreach(var m in members) if(m.Type==2) {parents[m.Id]=tags;masterIds[m.Id]=id;}
                return true;
            }
            if(type!="route" || Mode(Tag(tags,type))=="") return false;
            Row old;
            if(rows.TryGetValue(id,out old) && old.Members.Length>=members.Length) return true;
            rows[id]=new Row {Members=members,Tags=tags,Source=source,LeftTraffic=left};
            foreach(var m in members) {
                if(m.Type==1) ways[m.Id]=null;
                if(m.Type==0 && Call(m)) { nodes[m.Id]=null; stops.Add(m.Id); }
            }
            return true;
        }
        static TransitStop Point(long id,Dictionary<string,string> tags) {
            string name=MapNames.First(tags);
            string language=Tag(tags,"name:language");
            if(tags!=null && name.Length!=0) {
                if(!MapNames.LocalNames&&name==Tag(tags,"name:ru"))language="ru";
                else if(!MapNames.LocalNames&&name==Tag(tags,"name:ru-RU"))language="ru";
                else if(!MapNames.LocalNames&&name==Tag(tags,"name:en"))language="en";
                else if(language==""&&name!=Tag(tags,"name")) {
                    var translated=tags.FirstOrDefault(tag=>tag.Key.StartsWith("name:",StringComparison.Ordinal)&&
                        MapNames.IsName(tag.Key)&&tag.Value==name);
                    if(translated.Key!=null)language=translated.Key.Substring(5);
                }
            }
            return new TransitStop { Id=id,Name=name,Language=language,
                Request=Tag(tags,"request_stop")=="yes"||Tag(tags,"on_demand")=="yes" };
        }
        public bool Way(long id,long[] refs,Dictionary<string,string> tags) {
            if(!ways.ContainsKey(id)) return false;
            ways[id]=refs;
            string highway=Tag(tags,"highway"),oneway=Tag(tags,"oneway");
            var traffic=TrafficRules.Read(tags,highway,oneway=="yes"||oneway=="1"?1:oneway=="-1"?-1:0);
            var rail=TrafficRules.ParseSpeed(Tag(tags,"maxspeed"));
            Func<LaneRule,int> speed=rule=>{
                double value=highway=="" ? (rail.HasValue?rail.Value.Kph:0) : rule==null?0:rule.Standard.Kph;
                return value>=1&&value<=350?(int)Math.Round(value):0;
            };
            sections[id]=new TransitSection {Name=MapNames.First(tags),Tunnel=Tag(tags,"tunnel")=="yes",
                Forward=speed(traffic.Forward),Backward=speed(traffic.Backward),
                ForwardLanes=traffic.Forward==null?1:Math.Max(1,traffic.Forward.Toward),
                BackwardLanes=traffic.Backward==null?1:Math.Max(1,traffic.Backward.Toward)};
            foreach(long n in refs) nodes[n]=null;
            if(Tag(tags,"public_transport")=="platform"||Tag(tags,"highway")=="platform"||
                Tag(tags,"railway")=="platform") platforms[id]=Point(id,tags);
            return true;
        }
        public bool Node(long id,double lat,double lon,Dictionary<string,string> tags) {
            if(!nodes.ContainsKey(id)) return false;
            var p=stops.Contains(id) ? Point(id,tags) : new TransitStop {Id=id};
            p.Lat=lat; p.Lon=lon; nodes[id]=p;
            return true;
        }
        TransitStop Resolve(OsmMember m) {
            TransitStop p;
            if(m.Type==0) return nodes.TryGetValue(m.Id,out p) ? p : null;
            long[] refs;
            if(m.Type!=1||!ways.TryGetValue(m.Id,out refs)||refs==null||refs.Length==0) return null;
            if(!platforms.TryGetValue(m.Id,out p)) p=new TransitStop {Id=m.Id,Name=""};
            p.Way=true;
            double a=0,b=0;
            int count=refs.Length>1 && refs[0]==refs[refs.Length-1] ? refs.Length-1 : refs.Length;
            for(int i=0;i<count;i++) {
                var n=nodes[refs[i]];
                if(n==null) return null;
                a+=n.Lat; b+=n.Lon;
            }
            p.Lat=a/count; p.Lon=b/count;
            return p;
        }
        static bool Same(int[] a,int i,int[] b,int j) {
            return a[i]==b[j] && a[i+1]==b[j+1];
        }
        static TransitCall Terminal(int[] xy,int i,string name) {
            return new TransitCall {Stop=new TransitStop {Lat=xy[i]/1e7,Lon=xy[i+1]/1e7,Name=name}};
        }
        static void Trace(TransitIndex index,TransitLine line) {
            if(line.MissingWays || line.Ways.Length==0) return;
            int[] first=index.Geometry[line.Ways[0]], last=first;
            int start=0,end=0;
            for(int i=0;i<line.Ways.Length;i++) {
                int[] xy=index.Geometry[line.Ways[i]];
                int tail=xy.Length-2;
                bool reverse=line.Roles[i]=="backward";
                if(i==0 && line.Ways.Length>1 && line.Roles[i]=="") {
                    var next=index.Geometry[line.Ways[1]];
                    reverse=!Same(xy,tail,next,0) && !Same(xy,tail,next,next.Length-2);
                }
                if(i>0 && line.Roles[i]=="") reverse=!Same(last,end,xy,0);
                if(line.Roles[i]=="")line.Roles[i]=reverse?"backward":"forward";
                int begin=reverse ? tail : 0;
                if(i==0) start=begin;
                else if(!Same(last,end,xy,begin)) { line.Disconnected=true; return; }
                last=xy;
                end=reverse ? 0 : tail;
            }
            if(line.Calls.Length==0 && !line.MissingStops) {
                line.Inferred=true;
                line.Calls=new[]{Terminal(first,start,line.From),Terminal(last,end,line.To)};
            }
        }
        // OSM relations retrieved from the full OSM API, 2026-12-27, ODbL.
        // Regional extracts may omit entire stop areas from an interchange.
        // Each row is group ID, area ID, then explicit node IDs (positive) and way IDs (negative).
        static readonly long[][] supplementalInterchanges={
            new long[]{7590938,2612952,1669571977,2031423654,1669571980,-418563876},
            new long[]{7590938,2612951,1669571976,2031423600,2031423607,-192592694},
            new long[]{7590939,2627502,92580819,2056804600,2056804598},
            new long[]{7590939,2627503,94857612,2056804601,2056804602},
            new long[]{7590939,2627501,1109163153,2056804604,2056804603,-195207957},
            new long[]{7590941,2656893,2194446558,2080774911,2055635052},
            new long[]{7590941,2656895,2080777576,2035003076,2035864703},
            new long[]{7590984,7590970,5369186787,2035477551,2035477552,-193019201,-556602690},
            new long[]{7590984,7590971,94858991,8512025938,8512025939,-183017444},
            new long[]{7590985,7590967,4946155636,8512025934,8512025935,-504454220},
            new long[]{7590985,7590966,94890886,8504823762,8504823761,-193014341},
            new long[]{7590986,7590969,249307183,8504823763,8504823764,-1213628028},
            new long[]{7590986,7590943,291557399,8511707872,8511707873,-81526938},
            new long[]{12444434,7590942,2036827694,8518165886,8518165887,-558490699,-558490700},
            new long[]{12444434,12096965,2012627823,2012627821,2012627820,2012627819,2012627818,2012627817,2012627815,2012627814,2012627813},
            new long[]{12455659,2534128,1987508451,183808547,-89619009},
            new long[]{12455659,12455658,956474547,957287511},
            new long[]{12463733,1872672,389451468,1116681616},
            new long[]{12463733,2705069,-201326212,312393508,2035073232,2035073230},
            new long[]{12463733,6778153,3174874641,3174874645,3174874642,3174874644,3174874643,3174874639,3174874640,-1257169249,-1257169248,-1257169247,-1257169246,-1257169245},
            new long[]{12463752,4709602,3408393327,3408393326},
            new long[]{12463752,12463751,2010278004,-611880942,2010278007,-128393671},
            new long[]{12463760,2562963,2003577572,1419115254,-123587954,-123587953},
            new long[]{12463760,12463759,3524775723,982792781},
            new long[]{12463801,2718264,298969888,2035297523,2035297520,-177187193,-177187198},
            new long[]{12463801,12463800,1873072960,1382079548},
            new long[]{12463801,12463797,1401705529,2591103805,7308086296,1872595838,3081519120,1872595837,3081519118,1401709400},
            new long[]{12497529,8366319,2011157304,2011157317,8566555694,8566555693,-197993938,-197993935},
            new long[]{12497529,7590959,248088210,8504823755,8504823756,-182995253},
            new long[]{12497529,12497528,3079017752,2572143636},
            new long[]{12497529,12497527,5594825386,2179605291},
            new long[]{12497584,12497583,2111803391,1512324414,2111803384,2111803383,8566570313,-201222207,-201222215,-201222222},
            new long[]{12497584,7590960,248088101,8504823754,8504823753,-154417697,-154417701,-208652576},
            new long[]{12497584,12497581,3367643368,600296021},
            new long[]{12497584,12497582,837560128,-1189011677},
            new long[]{12497625,12497624,2120375977,-202058423,1240517671,-100545800},
            new long[]{12497625,12497623,8113695463,1162363131},
            new long[]{12497632,12497631,8113695494,2119024906,8113695493,2119024907},
            new long[]{12497632,12497627,3197257123,3197257124,-1368355398},
            new long[]{20036042,2704999,313476034,2035112401,2035112399,-201322886},
            new long[]{20036042,20008690,13408956406,13408956405,-1462154017,13408956407},
        };
        void LinkInterchanges(TransitIndex index) {
            var groups=interchangeGroups.SelectMany(group=>group.Value.Where(m=>m.Type==2)
                .Select(m=>new {Area=m.Id,Group=group.Key})).ToLookup(x=>x.Area,x=>x.Group);
            var links=new Dictionary<Tuple<bool,long>,HashSet<long>>();
            foreach(var area in stopAreas) {
                foreach(var member in area.Value.Where(m=>m.Type==0||m.Type==1)) {
                    var key=Tuple.Create(member.Type==1,member.Id);
                    HashSet<long> ids;
                    if(!links.TryGetValue(key,out ids))links.Add(key,ids=new HashSet<long>());
                    ids.Add(area.Key);
                    ids.UnionWith(groups[area.Key]);
                }
            }
            foreach(var row in supplementalInterchanges) {
                OsmMember[] members;
                if(!interchangeGroups.TryGetValue(row[0],out members))continue;
                // Use supplemental data only for stop areas missing from this extract.
                if(stopAreas.ContainsKey(row[1]) && members.Any(m=>m.Type==2&&m.Id==row[1]))continue;
                foreach(long reference in row.Skip(2)) {
                    var key=Tuple.Create(reference<0,Math.Abs(reference));
                    HashSet<long> ids;
                    if(!links.TryGetValue(key,out ids))links.Add(key,ids=new HashSet<long>());
                    ids.Add(row[0]);
                    ids.Add(row[1]);
                }
            }
            foreach(var line in index.Lines.Where(l=>l.Mode=="subway")) {
                foreach(var call in line.Calls) {
                    var areas=new HashSet<long>();
                    foreach(var point in new[]{call.Stop,call.Platform}) {
                        HashSet<long> ids;
                        if(point!=null && links.TryGetValue(Tuple.Create(point.Way,point.Id),out ids))areas.UnionWith(ids);
                    }
                    if(areas.Count>0)call.TransferAreas=areas.OrderBy(id=>id).ToArray();
                }
            }
        }
        public TransitIndex Finish() {
            var index=new TransitIndex();
            var lines=new List<TransitLine>();
            foreach(var pair in rows.OrderBy(r=>r.Key)) {
                var row=pair.Value;
                // Regional extracts may carry thousands of relations wholly outside the loaded maps.
                // Filter only after all files have contributed their ways and nodes.
                if(!row.Members.Any(m=>m.Type==1 && ways[m.Id]!=null ||
                    m.Type==0 && Call(m) && nodes[m.Id]!=null)) continue;
                Dictionary<string,string> parent;
                parents.TryGetValue(pair.Key,out parent);
                Func<string,string> field=k=>Tag(row.Tags,k)!="" ? Tag(row.Tags,k) : Tag(parent,k);
                long masterId; masterIds.TryGetValue(pair.Key,out masterId);
                var line=new TransitLine {Id=pair.Key,MasterId=masterId,Source=row.Source,LeftTraffic=row.LeftTraffic,Mode=Mode(field("route")),Number=field("ref"),
                    Name=MapNames.First(row.Tags),Network=field("network"),Operator=field("operator"),
                    From=field("from"),To=field("to")};
                var path=new List<long>();
                var roles=new List<string>();
                var calls=new List<TransitCall>();
                bool pending=false;
                foreach(var m in row.Members) {
                    string role=m.Role??"";
                    if(Call(m)||m.Type==1 && platforms.ContainsKey(m.Id)) {
                        var point=Resolve(m);
                        bool platform=Platform(role)||m.Type==1 && platforms.ContainsKey(m.Id);
                        if(platform && pending) {
                            var prev=calls[calls.Count-1];
                            if(point==null || prev.Stop==null || prev.Stop.Distance(point.Lat,point.Lon)<=150) {
                                prev.Platform=point;
                                if(prev.Stop==null) prev.Stop=point;
                                pending=false;
                                continue;
                            }
                        }
                        calls.Add(new TransitCall {Stop=point,Platform=platform ? point : null,
                            EntryOnly=role.Contains("entry_only"),ExitOnly=role.Contains("exit_only")});
                        pending=!platform;
                    } else if(m.Type==1) {
                        pending=false;
                        path.Add(m.Id); roles.Add(role);
                        if(index.Geometry.ContainsKey(m.Id)) continue;
                        var refs=ways[m.Id];
                        if(refs==null||refs.Length<2||refs.Any(n=>nodes[n]==null)) { line.MissingWays=true; continue; }
                        var xy=new int[refs.Length*2];
                        for(int i=0;i<refs.Length;i++) {
                            var p=nodes[refs[i]];
                            xy[2*i]=(int)Math.Round(p.Lat*1e7);
                            xy[2*i+1]=(int)Math.Round(p.Lon*1e7);
                        }
                        index.Geometry.Add(m.Id,xy);
                        index.Sections[m.Id]=sections[m.Id];
                    }
                }
                line.MissingStops=calls.Any(c=>c.Stop==null);
                line.Calls=calls.Where(c=>c.Stop!=null).ToArray();
                line.Ways=path.ToArray(); line.Roles=roles.ToArray();
                Trace(index,line);
                lines.Add(line);
            }
            index.Lines=lines.ToArray();
            LinkInterchanges(index);
            return index;
        }
    }
}
