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
        internal bool OnRequest => Stop.Request || Platform?.Request==true;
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
        readonly MapImport.ImportNodes nodes;
        public TransitBuilder(MapImport.ImportNodes coordinates) {
            nodes=coordinates;
        }
        readonly Dictionary<long,TransitStop> platforms=new Dictionary<long,TransitStop>();
        readonly Dictionary<long,TransitStop> stops=new();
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
                if(m.Type==0 && Call(m)) { nodes.AddGeometry(m.Id); stops.TryAdd(m.Id,null); }
            }
            return true;
        }
        static TransitStop Point(long id,Dictionary<string,string> tags) {
            string name=MapNames.First(tags);
            string language=Tag(tags,"name:language");
            if(tags!=null && name.Length!=0) {
                if(!MapNames.LocalNames && name==GameLanguage.MapTranslation(tags,"name"))language=GameLanguage.Code;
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
        // All relations and ways have arrived by the first coordinate in
        // both the source reader and the regional replay reader.
        internal bool UsesNode(long id) {
            nodes.Freeze(null);
            return nodes.ContainsKey(id);
        }
        internal bool HasGaps(TransitIndex index) => rows.Count!=index.Lines.Length ||
            index.Lines.Any(line=>line.MissingWays || line.MissingStops);
        internal bool UsesWay(long id) => ways.ContainsKey(id);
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
            foreach(long n in refs) nodes.AddGeometry(n);
            if(Tag(tags,"public_transport")=="platform"||Tag(tags,"highway")=="platform"||
                Tag(tags,"railway")=="platform") platforms[id]=Point(id,tags);
            return true;
        }
        public bool Node(long id,double lat,double lon,Dictionary<string,string> tags) {
            nodes.Freeze(null);
            if(!nodes.WriteCoordinate(id,lat,lon)) return false;
            if(stops.ContainsKey(id)) {
                var p=Point(id,tags);
                p.Lat=lat; p.Lon=lon;
                stops[id]=p;
            }
            return true;
        }
        TransitStop Resolve(OsmMember m) {
            TransitStop p;
            if(m.Type==0) return stops.GetValueOrDefault(m.Id);
            long[] refs;
            if(m.Type!=1||!ways.TryGetValue(m.Id,out refs)||refs==null||refs.Length==0) return null;
            if(!platforms.TryGetValue(m.Id,out p)) p=new TransitStop {Id=m.Id,Name=""};
            p.Way=true;
            double a=0,b=0;
            int count=refs.Length>1 && refs[0]==refs[refs.Length-1] ? refs.Length-1 : refs.Length;
            for(int i=0;i<count;i++) {
                if(!nodes.ReadCoordinate(refs[i],out double lat,out double lon)) return null;
                a+=lat; b+=lon;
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
                    m.Type==0 && Call(m) && stops[m.Id]!=null)) continue;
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
                        if(refs==null||refs.Length<2) { line.MissingWays=true; continue; }
                        var xy=new int[checked(refs.Length*2)];
                        for(int i=0;i<refs.Length;i++) {
                            if(!nodes.ReadCoordinate(refs[i],out double lat,out double lon)) { xy=null; break; }
                            xy[2*i]=(int)Math.Round(lat*1e7);
                            xy[2*i+1]=(int)Math.Round(lon*1e7);
                        }
                        if(xy==null) { line.MissingWays=true; continue; }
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
