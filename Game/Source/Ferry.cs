using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Net.Http;
using System.Xml.Linq;
using System.Xml;
using System.Numerics;
using System.Text.RegularExpressions;

namespace AudioDrive {
    sealed class FerryInfo {
        [NonSerialized] internal bool Projected;
        public double Meters,Seconds;
        public GeoPoint[] Path;
        public double[] Distances;
        public string Charge,Source,Country,Hours;
        public bool Free;
        static readonly Regex amount=new Regex(@"^([0-9]+(?:[.,][0-9]+)?)\s*([A-Z]{3})?(?:\s*/\s*(?:motorcar|vehicle|car))?$",RegexOptions.CultureInvariant);
        internal GeoPoint Position(double fraction) {
            double distance=Math.Max(0,Math.Min(1,fraction))*Meters;
            int index=Array.BinarySearch(Distances,distance);
            if(index>=0) return Path[index];
            index=Math.Max(1,Math.Min(Path.Length-1,~index));
            double length=Distances[index]-Distances[index-1];
            double t=length<=0 ? 0 : (distance-Distances[index-1])/length;
            return new GeoPoint {X=Path[index-1].X+(Path[index].X-Path[index-1].X)*t,
                Y=Path[index-1].Y+(Path[index].Y-Path[index-1].Y)*t};
        }
        internal bool Price(GameCurrencies money,string country,string local,out string currency,out BigInteger cost) {
            currency=local; cost=0;
            if(Free) return true;
            var match=amount.Match((Charge??"").Trim());
            if(match.Success && money.TryAmount(match.Groups[2].Success ? match.Groups[2].Value : local,match.Groups[1].Value,out cost)) {
                currency=match.Groups[2].Success ? match.Groups[2].Value : local;
                return true;
            }
            if(local==null) return false;
            cost=money.Price(country,local,EconomyCategory.Toll,(int)Math.Round(300+Meters*.015));
            return true;
        }
        internal static double Duration(string value) {
            if(string.IsNullOrWhiteSpace(value)) return 0;
            value=value.Trim();
            static double Valid(double seconds) => seconds>0 && seconds<=TimeSpan.MaxValue.TotalSeconds ? seconds : 0;
            double minutes;
            if(double.TryParse(value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out minutes)) return Valid(minutes*60);
            var parts=value.Split(':');
            double hours,remainder,seconds=0;
            if((parts.Length==2 || parts.Length==3) && double.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out hours) &&
                double.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out remainder) && remainder<60 &&
                (parts.Length==2 || double.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out seconds) && seconds<60))
                return Valid(hours*3600+remainder*60+seconds);
            if(value.StartsWith("P",StringComparison.Ordinal)) try { return Valid(XmlConvert.ToTimeSpan(value).TotalSeconds); }
                catch(Exception error) when(error is FormatException or OverflowException) {}
            return 0;
        }
    }

    sealed partial class MapImport {
        sealed class FerryRelation {
            public long Id;
            public Dictionary<string,string> Tags;
        }
        sealed class FerryPart {
            public long Id,Group;
            public int File;
            public long[] Nodes;
            public Dictionary<string,string> Tags;
            public string Source;
        }
        readonly Dictionary<(int,long),FerryRelation> ferryRelations=new Dictionary<(int,long),FerryRelation>();
        readonly List<FerryPart> ferryParts=new List<FerryPart>();
        bool ReadFerryRelation(long id,OsmMember[] members,Dictionary<string,string> tags) {
            if(Get(tags,"route")!="ferry") return false;
            RecordRelation(Record.Relation,id,members,tags);
            foreach(var member in members.Where(m=>m.Type==1 && m.Role!="platform" && m.Role!="stop"))
                ferryRelations[(fileIndex,member.Id)]=new FerryRelation {Id=id,Tags=tags};
            return true;
        }
        bool ReadFerryWay(long id,long[] refs,Dictionary<string,string> tags) {
            FerryRelation relation;
            ferryRelations.TryGetValue((fileIndex,id),out relation);
            if(Get(tags,"route")!="ferry" && (relation==null || Get(tags,"highway")!="")) return false;
            RecordWay(id,refs,tags);
            var merged=relation==null ? new Dictionary<string,string>() : new Dictionary<string,string>(relation.Tags);
            // PBF omits the tag dictionary for ways described solely by a relation.
            if(tags!=null) foreach(var tag in tags) merged[tag.Key]=tag.Value;
            if(!CarFerry(merged) || refs.Length<2) return true;
            foreach(long reference in refs) nodes[reference]=RoadPending;
            ferryParts.Add(new FerryPart {Id=id,Group=relation==null ? id : -relation.Id,File=fileIndex,Nodes=refs,Tags=merged,Source=mapNames[fileIndex]});
            return true;
        }
        static readonly HttpClient ferryApi=new() {Timeout=TimeSpan.FromSeconds(6),MaxResponseContentBufferSize=2_000_000};
        void CompleteClippedFerries() {
            if(regionFolder==null) return;
            // A clipped way can also belong to a route relation (negative group id).
            foreach(var group in ferryParts.Where(p=>
                long.TryParse(Get(p.Tags,"ref:osm"),out long id) && id>0)
                .GroupBy(p=>long.Parse(Get(p.Tags,"ref:osm"),CultureInfo.InvariantCulture))) {
                var parts=group.ToArray();
                if(parts.Select(p=>p.File).Distinct().Count()<2) continue;
                var docks=parts.SelectMany(p=>new[]{p.Nodes[0],p.Nodes[^1]}).Distinct()
                    .Select(id=>(Id:id,Point:nodes[id] as Spot))
                    .Where(p=>p.Point!=null && p.Point.HasRoads).ToDictionary(p=>p.Id,p=>p.Point);
                if(docks.Count<2 || parts.Any(p=>docks.ContainsKey(p.Nodes[0]) && docks.ContainsKey(p.Nodes[^1]))) continue;
                string path=Path.Combine(regionFolder,"ferry-osm-"+group.Key+".xml");
                try {
                    string xml;
                    bool cached=File.Exists(path);
                    if(cached) {
                        if(new FileInfo(path).Length>2_000_000) continue;
                        xml=File.ReadAllText(path);
                    } else {
                        using var request=new HttpRequestMessage(HttpMethod.Get,"https://api.openstreetmap.org/api/0.6/way/"+group.Key+"/full");
                        request.Headers.UserAgent.ParseAdd("AudioDrive/"+Updates.VersionText);
                        using var reply=ferryApi.Send(request);
                        if(!reply.IsSuccessStatusCode || reply.Content.Headers.ContentLength>2_000_000) continue;
                        xml=reply.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    }
                    if(xml.Length>2_000_000) continue;
                    using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=2_000_000});
                    var osm=XDocument.Load(reader).Root;
                    var way=osm?.Elements("way").SingleOrDefault(w=>(long?)w.Attribute("id")==group.Key);
                    if(way==null) continue;
                    var tags=way.Elements("tag").ToDictionary(t=>(string)t.Attribute("k"),t=>(string)t.Attribute("v"));
                    if(Get(tags,"route")!="ferry" || !CarFerry(tags)) continue;
                    var ids=way.Elements("nd").Select(n=>(long)n.Attribute("ref")).ToArray();
                    if(ids.Length<2 || !docks.TryGetValue(ids[0],out var a) || !docks.TryGetValue(ids[^1],out var b)) continue;
                    if(!parts.Any(p=>p.Nodes.Contains(ids[0])) || !parts.Any(p=>p.Nodes.Contains(ids[^1]))) continue;
                    var points=osm.Elements("node").ToDictionary(n=>(long)n.Attribute("id"),n=>{
                        double lat=(double)n.Attribute("lat"), lon=(double)n.Attribute("lon");
                        if(!(Math.Abs(lat)<=90 && Math.Abs(lon)<=180)) throw new FormatException();
                        return world.Location.Point(lat,lon);
                    });
                    if(ids.Any(id=>!points.ContainsKey(id)) || MapLocation.Distance(a,points[ids[0]].X,points[ids[0]].Y)>30 ||
                        MapLocation.Distance(b,points[ids[^1]].X,points[ids[^1]].Y)>30) continue;
                    var geometry=ids.Select(id=>points[id]).ToArray();
                    geometry[0]=a; geometry[^1]=b;
                    string direction=Get(tags,"oneway");
                    if(!AddFerry(geometry,group.Key,tags,parts[0].Source,direction=="-1"?-1:direction is "yes" or "1" or "true"?1:0)) continue;
                    if(!cached) {
                        var temporary=GameData.CacheTemporary(path);
                        try {
                            File.WriteAllText(temporary,xml);
                            File.Move(temporary,path,false);
                        } finally { File.Delete(temporary); }
                    }
                } catch(Exception error) when(error is IOException or UnauthorizedAccessException or HttpRequestException or
                    OperationCanceledException or XmlException or FormatException or InvalidOperationException or ArgumentException or OverflowException) {}
            }
        }
        static bool CarFerry(Dictionary<string,string> tags) =>
            !RoadAccess.Restricted(RoadAccess.Access(tags)) && Get(tags,"ferry")!="footway" &&
            Get(tags,"ferry")!="cycleway" && Get(tags,"railway")!="ferry";
        void BuildFerries() {
            foreach(var group in ferryParts.GroupBy(part=>part.Group)) {
                var parts=group.GroupBy(p=>string.Join(",",p.Nodes)).Select(g=>g.First()).ToList();
                while(parts.Count>0) {
                    var first=parts[0]; parts.RemoveAt(0);
                    var path=new List<long>(first.Nodes);
                    var used=new List<FerryPart>{first};
                    // Join members at shared endpoints before constructing the dock-to-dock edge.
                    bool changed=true;
                    while(changed) {
                        changed=false;
                        for(int i=0;i<parts.Count;i++) {
                            var part=parts[i]; var ids=part.Nodes;
                            if(path.Last()==ids[0]) path.AddRange(ids.Skip(1));
                            else if(path.Last()==ids.Last()) path.AddRange(ids.Reverse().Skip(1));
                            else if(path[0]==ids.Last()) path.InsertRange(0,ids.Take(ids.Length-1));
                            else if(path[0]==ids[0]) path.InsertRange(0,ids.Reverse().Take(ids.Length-1));
                            else continue;
                            used.Add(part); parts.RemoveAt(i); changed=true; break;
                        }
                    }
                    var points=path.Select(id=>nodes[id] as Spot).ToArray();
                    if(points.Any(p=>p==null)) continue;
                    bool forward=true,backward=true;
                    foreach(var part in used) {
                        string partOne=Get(part.Tags,"oneway");
                        bool aligned=path.IndexOf(part.Nodes[0])<path.IndexOf(part.Nodes.Last());
                        if(partOne=="yes" || partOne=="1" || partOne=="true") { if(aligned) backward=false; else forward=false; }
                        if(partOne=="-1") { if(aligned) forward=false; else backward=false; }
                    }
                    if(!forward && !backward) continue;
                    int direction=forward && backward ? 0 : forward ? 1 : -1;
                    AddFerry(points,first.Group,first.Tags,first.Source,direction);
                }
            }
            CompleteClippedFerries();
            ferryParts.Clear(); ferryRelations.Clear();
        }
        internal static bool FreeCarFerry(Dictionary<string,string> tags) {
            var fee=Get(tags,"fee:motorcar");
            if(fee is "yes" or "no") return fee=="no";
            var toll=Get(tags,"toll:motorcar");
            if(toll is "yes" or "no") return toll=="no";
            if(!string.IsNullOrWhiteSpace(Get(tags,"charge:motorcar"))) return false;
            return Get(tags,"fee")=="no" || Get(tags,"toll")=="no";
        }

        bool AddFerry(Spot[] points,long way,Dictionary<string,string> tags,string source,int direction) {
            var a=points[0]; var b=points[^1];
            if(a==b || !a.Roads.Any(r=>r.Ferry==null && (r.Allowed || r.Back.Allowed)) ||
                !b.Roads.Any(r=>r.Ferry==null && (r.Allowed || r.Back.Allowed)) || HasSegment(a,b,way)) return false;
            var distances=new double[points.Length];
            for(int i=1;i<points.Length;i++) distances[i]=distances[i-1]+MapLocation.Distance(points[i],points[i-1].X,points[i-1].Y);
            double meters=distances[^1];
            if(!double.IsFinite(meters) || meters<1) return false;
            double seconds=FerryInfo.Duration(Get(tags,"duration"));
            if(seconds<=0) seconds=Math.Max(60,meters/(25.0/3.6));
            string charge=Get(tags,"charge:motorcar");
            if(charge=="") charge=Get(tags,"charge");
            var info=new FerryInfo {Meters=meters,Seconds=seconds,Path=points.Select(p=>new GeoPoint {X=p.X,Y=p.Y}).ToArray(),
                Distances=distances,Charge=charge,Source=source,Country=Get(tags,"addr:country"),Hours=Get(tags,"opening_hours"),
                Free=FreeCarFerry(tags)};
            string name=MapNames.First(tags);
            int count=a.Roads.Count;
            Connect(a,b,name==""?"Паромная переправа":name,"",direction,way:way);
            if(a.Roads.Count==count) return false;
            var road=a.Roads[count];
            road.Ferry=road.Back.Ferry=info;
            world.AddRoadTags(way,tags);
            road.Control=road.Back.Control=null;
            return true;
        }
    }

    sealed partial class Drive {
        internal Road RidingFerry {get;private set;}
        internal double FerryRemaining {get;private set;}
        internal bool FerryArrived {get;private set;}
        internal GeoPoint FerryPosition {
            get {
                var ferry=RidingFerry;
                double progress=1-FerryRemaining/ferry.Ferry.Seconds;
                return ferry.Ferry.Position(ferry.MappedForward ? progress : 1-progress);
            }
        }
        Road announcedFerry;
        static readonly Road[] NoFerries=new Road[0];
        internal Road[] FerryOptions() {
            if(RidingFerry!=null || Speed>0.1) return NoFerries;
            if(!Lane.To.Roads.Any(r=>r.Ferry!=null) && !Lane.Back.To.Roads.Any(r=>r.Ferry!=null)) return NoFerries;
            var docks=new[]{Lane.To,Lane.Back.To};
            return docks.Where(d=>MapLocation.Distance(d,X,Y)<=50)
                .SelectMany(d=>d.Roads).Where(r=>r.Ferry!=null && r.Allowed &&
                    r.To.Roads.Any(exit=>exit.Allowed && exit.Ferry==null)).Distinct().ToArray();
        }
        void ObserveFerry() {
            if(Reverse || Arrived || Lane.Length-Offset>Math.Max(105,Speed*Speed/6.4+30) || !Lane.To.Roads.Any(r=>r.Ferry!=null)) return;
            var next=Choose(Lane,Choices(Lane));
            if(next==null || next.Ferry==null) { announcedFerry=null; return; }
            double distance=Lane.Length-Offset;
            if(distance>Math.Max(105,Speed*Speed/6.4+30)) return;
            if(distance<gateDistance) { gateRoad=null; gateDistance=distance; }
            if(announcedFerry!=next) SpecialMessage("Впереди паромная переправа. Остановитесь и нажмите F11 для посадки.");
            announcedFerry=next;
        }
        bool ReserveFerry(Road ferry,double remaining) {
            if(!FerryOptions().Contains(ferry)) return false;
            RidingFerry=ferry; FerryRemaining=remaining>0 ? Math.Min(remaining,ferry.Ferry.Seconds) : ferry.Ferry.Seconds;
            return true;
        }
        void ParkOnFerry() {
            StopEngine(); cranking=0; Speed=0; Reverse=false;
        }
        internal bool BeginFerry(Road ferry,double remaining=0) {
            if(!ReserveFerry(ferry,remaining)) return false;
            ParkOnFerry();
            return true;
        }
        internal bool PayAndBoardFerry(Road ferry,GameCurrencies money,DriverProfile driver,string currency,BigInteger fare,Action save) =>
            PayAndBoardFerry(ferry,money,driver,currency,fare,save,out _);
        internal bool PayAndBoardFerry(Road ferry,GameCurrencies money,DriverProfile driver,string currency,BigInteger fare,Action save,out string receipt) {
            receipt="";
            // Boarding bypasses the normal road junction. Settle the road and the ticket in one save.
            var journey=TollJourney;
            var due=journey?.Balance??BigInteger.Zero;
            var key=PaidTollKey;
            var wallet=driver?.Wallet;
            if(!ReserveFerry(ferry,0)) return false;
            bool saved=false;
            try {
                if(!fare.IsZero || !due.IsZero) {
                    if(driver==null) return false;
                    driver.Wallet=wallet==null ? new() : new(wallet,wallet.Comparer);
                    if(!fare.IsZero && !money.Debit(driver,currency,fare)) return false;
                    if(!due.IsZero && !money.PayRoadFee(driver,journey.Currency,due,out receipt)) return false;
                }
                TollJourney=null;
                PaidTollKey=null;
                save();
                saved=true;
            } finally {
                if(!saved) {
                    AbortFerry();
                    if(driver!=null) driver.Wallet=wallet;
                    TollJourney=journey;
                    PaidTollKey=key;
                }
            }
            ParkOnFerry();
            return true;
        }
        internal void AbortFerry() { RidingFerry=null; FerryRemaining=0; }
        bool TickFerry(double dt) {
            FerryArrived=false;
            if(RidingFerry==null) return false;
            FerryRemaining=Math.Max(0,FerryRemaining-dt);
            if(FerryRemaining>0) return true;
            var ferry=RidingFerry;
            bool routed=Route!=null && !OffRoute && RouteIndex>=0 && RouteIndex+2<Route.Roads.Length &&
                Route.Roads[RouteIndex+1]==ferry && Route.Roads[RouteIndex+2].Ferry==null;
            var exit=routed ? Route.Roads[RouteIndex+2] : ferry.To.Roads.FirstOrDefault(r=>r.Allowed && r.Ferry==null);
            if(exit==null) { FerryRemaining=0; return true; }
            if(routed) RouteIndex+=2;
            else if(Route!=null) OffRoute=true;
            SetStart(exit,0);
            RidingFerry=null; FerryRemaining=0; FerryArrived=true;
            return true;
        }
    }

    sealed partial class GameWindow {
        string FerrySummary(RoutePlan route) {
            var ferries=route.Roads.Where(r=>r.Ferry!=null).ToArray();
            if(ferries.Length==0) return "";
            return GameLanguage.Text(" Паромных переправ: "," Ferry crossings: ")+ferries.Length+". "+string.Join(". ",ferries.Select(r=>{
                string country,currency;
                BigInteger amount;
                string fee=TryFerryPrice(r,out country,out currency,out amount) ?
                    amount.IsZero ? GameLanguage.Text("бесплатно","free") : money.DescribeAmount(currency,amount) :
                    GameLanguage.Text("стоимость неизвестна","fare unknown");
                return r.Name+", "+Math.Ceiling(r.Ferry.Seconds/60)+GameLanguage.Text(" мин., "," min, ")+fee;
            }))+".";
        }
        string FerryDockCountry(Spot dock) {
            string country=CountryAccess.At(world,dock.X,dock.Y);
            if(country!=null) return country;
            var nearby=dock.Roads.Where(r=>r.Ferry==null).Select(r=>CountryAccess.At(world,r.To.X,r.To.Y))
                .Where(code=>code!=null).Distinct().Take(2).ToArray();
            return nearby.Length==1 ? nearby[0] : null;
        }
        bool TryFerryPrice(Road ferry,out string country,out string code,out BigInteger price) {
            if(money==null) money=GameCurrencies.Load(root);
            var data=ferry.Ferry;
            country=FerryDockCountry(ferry.Back.To)??CountryAccess.Normalize(data.Country);
            string currency;
            if(!money.TryCurrencyFor(country,out currency)) country=new MapManager(root).CountryBySource(data.Source);
            money.TryCurrencyFor(country,out currency);
            return data.Price(money,country,currency,out code,out price);
        }
        bool FerryInteraction(bool nested=false) {
            if(car.RidingFerry!=null) {
                SpeakStatus(GameLanguage.Text("На пароме. До прибытия ","On board the ferry. Time to arrival: ")+Math.Ceiling(car.FerryRemaining/60)+GameLanguage.Text(" мин."," min."),SpeechGroup.Requested);
                return true;
            }
            if(money==null) money=GameCurrencies.Load(root);
            var options=car.FerryOptions();
            if(options.Length==0) return false;
            var screen=trip;
            if(!nested) screen.SetMenu(true);
            try {
                int choice=ChoiceScreen.Choose(ActiveScreen,"Паромные переправы",options.Select(f=>GameLanguage.Text("Паромная переправа. ","Ferry crossing. ")+f.Name+". "+(f.Ferry.Meters/1000).ToString("0.#")+GameLanguage.Text(" км. "," km. ")+Math.Ceiling(f.Ferry.Seconds/60)+GameLanguage.Text(" мин."," min.")).Concat(new[]{"Назад"}).ToArray());
                if(choice<0 || choice>=options.Length) return true;
                var ferry=options[choice]; var data=ferry.Ferry;
                if(data.Hours!="" && OpeningHours.Evaluate(data.Hours,tripTime.Now)!=OpeningState.Open) {
                    ShowResult(GameLanguage.Text("Паром сейчас не работает. Часы работы: ","The ferry is currently out of service. Operating hours: ")+data.Hours+"."); return true;
                }
                var driver=TaxiDriver;
                string arrival=FerryDockCountry(ferry.To);
                if(driver!=null && arrival!=null && CountryAccess.Effective(driver,arrival).Status==CountryStatus.None) {
                    ShowResult("Для прибытия в другую страну требуется гостевой статус."); return true;
                }
                BigInteger price; string code,country;
                if(!TryFerryPrice(ferry,out country,out code,out price)) { ShowResult("Не удалось определить цену переправы."); return true; }
                string cost=price.IsZero ? GameLanguage.Text("Бесплатно","Free of charge") : money.DescribeAmount(code,price);
                bool owesToll=car.TollJourney!=null && car.TollJourney.Balance>0;
                if(owesToll) cost+=GameLanguage.Text(". Остаток за платную дорогу: ",". Outstanding road toll: ")+
                    money.DescribeAmount(car.TollJourney.Currency,car.TollJourney.Balance);
                bool international=driver!=null && arrival!=null && country!=null && CountryAccess.Normalize(country)!=arrival;
                string borderText=international ? GameLanguage.Text(" Перед посадкой будет пограничный контроль, от "," Border control before boarding will take ")+Skills.BorderMinutes(driver,30)+GameLanguage.Text(" до "," to ")+Skills.BorderMinutes(driver,120)+GameLanguage.Text(" минут игрового времени."," minutes of game time.") : "";
                if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Переправа. ","Ferry crossing. ")+cost+GameLanguage.Text(". Длительность ",". Duration: ")+TravelMinutes(data.Seconds)+"."+borderText,
                    "Начать переправу","Назад")!=0) return true;
                var wallet=driver??(price.IsZero && !owesToll ? null : PointWallet(country));
                int borderMinutes=international ? Skills.BorderMinutes(driver,new Random().Next(30,121)) : 0;
                if(!car.PayAndBoardFerry(ferry,money,wallet,code,price,()=>CommitParkedTime(tripTime.Now.AddMinutes(borderMinutes),car),out var receipt)) {
                    ShowResult("Недостаточно денег."); return true;
                }
                tripTime.SetRate(0);
                if(borderMinutes>0) car.AdvanceParkedTime(borderMinutes*60);
                if(borderMinutes>0) sound.Play(Cue.Stamp);
                if(!price.IsZero || owesToll) sound.Play(Cue.Cash,delayMs:borderMinutes>0 ? 650 : 0);
                sound.Wipers=false;
                ShowResult((borderMinutes>0 ? GameLanguage.Text("Пограничный контроль завершён. Прошло ","Border control complete. Time elapsed: ")+borderMinutes+GameLanguage.Text(" минут. "," minutes. ") : "")+GameLanguage.Text("Переправа началась. Двигатель заглушён. F11 сообщает оставшееся время.","The crossing has started. Engine off. Press F11 for the remaining time.")+receipt);
                return true;
            } catch(Exception error) { ShowResult(GameLanguage.Text("Не удалось начать переправу. ","Could not start the ferry crossing. ")+error.Message); return true; }
            finally { if(!nested && trip==screen) screen.SetMenu(false); }
        }
    }
}
