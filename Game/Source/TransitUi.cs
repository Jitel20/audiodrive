using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Forms;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed partial class GameWindow {
        Drive transitObserver;
        Drive MapVehicle {get{return transitObserver??car;}}
        Form transitForm;
        TransitStop transitPosition;
        bool transitBusy;
        static readonly string[] RussianLevels={"Помощник водителя","Автоматическое вождение","Автоматическое обслуживание","Полная автоматизация"};
        static readonly string[] EnglishLevels={"Driver assistance","Automatic driving","Automatic stop service","Full automation"};
        static string[] levels => GameLanguage.Code==GameLanguage.English?EnglishLevels:RussianLevels;
        void TransitAudio(IWin32Window owner) {
            var settings=speechSettings;
            using(var screen=new VolumeScreen(owner as IMenuSound,value=>speech.SayNvda(value,true))) {
                screen.AccessibleName=GameLanguage.Text("Объявления и остановки","Announcements and stops");
                screen.AddToggle(GameLanguage.Text("Звуковой сигнал остановочной зоны","Stop zone beacon"),settings.TransitBeacon,v=>settings.TransitBeacon=v);
                screen.AddToggle(GameLanguage.Text("Сообщать расстояние до остановки","Announce the distance to the stop"),settings.TransitApproach,v=>settings.TransitApproach=v);
                screen.AddToggle(GameLanguage.Text("Сообщать о завершении посадки","Announce when boarding is complete"),settings.TransitReady,v=>settings.TransitReady=v);
                screen.AddToggle(GameLanguage.Text("Сообщать количество вошедших и вышедших","Announce how many passengers boarded and got off"),settings.TransitCounts,v=>settings.TransitCounts=v);
                screen.AddToggle(GameLanguage.Text("Подсказывать момент объявления","Prompt for passenger announcements"),settings.TransitPrompt,v=>settings.TransitPrompt=v);
                screen.AddAction(GameLanguage.Text("Язык названий остановок","Stop name language"),()=>{
                    int i=ChoiceScreen.ChooseAt(screen,GameLanguage.Text("Язык названий остановок","Stop name language"),Array.IndexOf(TransitInformer.Languages,settings.TransitLanguage),
                        TransitInformer.LanguageLabels());
                    if(i>=0)settings.TransitLanguage=TransitInformer.Languages[i];
                });
                screen.AddToggle(GameLanguage.Text("Автоматически определять язык названий","Detect stop name language automatically"),settings.TransitAutoLanguage,v=>settings.TransitAutoLanguage=v);
                screen.AddSlider(GameLanguage.Text("Скорость информатора","Announcement speech rate"),settings.TransitRate,25,600,5,v=>settings.TransitRate=v);
                screen.AddSlider(GameLanguage.Text("Громкость информатора","Announcement volume"),settings.TransitVolume,0,100,5,v=>settings.TransitVolume=v);
                screen.AddBack();screen.ShowDialog(owner);
            }
        }
        void TransitSettings(IWin32Window owner) {
            string Autopilot() => GameLanguage.Text("Участие автопилота. ","Autopilot assistance. ")+levels[speechSettings.TransitLevel];
            string Completed() => GameLanguage.Text("Показывать пройденные маршруты. ","Show completed routes. ")+Toggle(speechSettings.ShowCompleted);
            ChoiceScreen.Interact(owner,GameLanguage.Text("Общественный транспорт","Public transport"),new[]{Autopilot(),Completed(),GameLanguage.Text("Объявления и остановки","Announcements and stops"),GameLanguage.Text("Назад","Back")},(screen,pick)=>{
                if(pick==0) {
                    int level=ChoiceScreen.ChooseAt(screen,GameLanguage.Text("Участие автопилота","Autopilot assistance"),speechSettings.TransitLevel,
                        levels[0]+GameLanguage.Text(". Остановки, двери и объявления вручную",". Manual stops, doors and announcements"),
                        levels[1]+GameLanguage.Text(". Двери и объявления вручную",". Manual doors and announcements"),
                        levels[2]+GameLanguage.Text(". Объявления вручную",". Manual announcements"),levels[3],GameLanguage.Text("Назад","Back"));
                    if(level<0 || level>=levels.Length) return true;
                    speechSettings.TransitLevel=level;
                    screen.UpdateItem(pick,Autopilot());
                } else if(pick==1) {
                    speechSettings.ShowCompleted=!speechSettings.ShowCompleted;
                    screen.UpdateItem(pick,Completed());
                } else if(pick==2) TransitAudio(screen);
                else return false;
                SaveSpeechSettings();
                return true;
            });
        }
        internal static string StopName(TransitLine line,int i) {
            var c=line.Calls[i];
            if(!string.IsNullOrWhiteSpace(c.Stop.Name))return c.Stop.Name;
            if(c.Platform!=null&&!string.IsNullOrWhiteSpace(c.Platform.Name))return c.Platform.Name;
            if(i==0&&!string.IsNullOrWhiteSpace(line.From))return line.From;
            if(i==line.Calls.Length-1&&!string.IsNullOrWhiteSpace(line.To))return line.To;
            return GameLanguage.Text("Остановка ","Stop ")+(i+1);
        }
        static string RouteGroupKey(TransitLine line) {
            if(line.MasterId!=0)return "master:"+line.MasterId;
            if(string.IsNullOrWhiteSpace(line.Number) ||
                (string.IsNullOrWhiteSpace(line.Network)&&string.IsNullOrWhiteSpace(line.Operator)))
                return "variant:"+line.Id;
            return string.Join("\t",new[]{line.Mode,line.Number.Trim(),line.Network??"",line.Operator??"",line.Source??""});
        }
        static string LineName(TransitLine l) {
            string title=string.IsNullOrEmpty(l.Number)?l.Name:"№ "+l.Number;
            return title+". "+StopName(l,0)+" — "+StopName(l,l.Calls.Length-1);
        }
        internal static IEnumerable<IGrouping<string,TransitLine>> TransitGroups(IEnumerable<TransitLine> lines,int kind) {
            if(kind==2)return lines.Where(l=>string.IsNullOrWhiteSpace(l.Operator)&&string.IsNullOrWhiteSpace(l.Network))
                .GroupBy(l=>"Прочие маршруты");
            return lines.SelectMany(l=>((kind==0?l.Network:l.Operator)??"").Split(';')
                .Select(s=>s.Trim()).Where(s=>s.Length!=0).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name=>new {name,line=l}))
                .GroupBy(x=>x.name,x=>x.line,StringComparer.OrdinalIgnoreCase).OrderBy(g=>g.Key,GameLanguage.Alphabetical);
        }
        static string Network(TransitLine l) {
            return string.IsNullOrWhiteSpace(l.Network)?string.IsNullOrWhiteSpace(l.Operator)?GameLanguage.Text("Прочие маршруты","Other routes"):l.Operator:
                l.Network+(string.IsNullOrWhiteSpace(l.Operator)||l.Network==l.Operator?"":". "+l.Operator);
        }
        internal static string TravelMinutes(double seconds) {
            double minutes=Math.Ceiling(seconds/60);
            return minutes+GameLanguage.Text(" мин",minutes==1 ? " minute" : " minutes");
        }
        static string Km(double m) {return m<1000?GameLanguage.Meters(m,shortRussian:true):(m/1000).ToString("0.0",GameLanguage.Culture)+GameLanguage.Text(" км"," km");}
        void TransitMenu(RentalBase rental) {
            var d=tripProfiles.Active;
            if(d.TransitJob!=null){ResumeTransit();return;}
            if(d.TaxiOrder!=null||d.FoodOrder!=null){ShowResult(GameLanguage.Text("Сначала завершите текущий заказ.","Finish your current order first."));return;}
            var home=new TransitStop {Lat=rental==null?d.Base.Latitude:rental.Location.Latitude,Lon=rental==null?d.Base.Longitude:rental.Location.Longitude};
            var done=new HashSet<long>(d.FinishedLines??new List<long>());
            var lines=world.Transit.Lines.Where(l=>l.Near(home.Lat,home.Lon)&&!l.MissingWays&&
                (speechSettings.ShowCompleted||!done.Contains(l.Id))).ToArray();
            var modes=TransitSpec.All.Where(s=>lines.Any(l=>l.Mode==s.Mode)).ToArray();
            if(modes.Length==0){ShowResult(GameLanguage.Text("В пределах 50 км от базы нет доступных направлений. Проверьте карты и показ пройденных маршрутов.","No route starts or ends within 50 km of the base. Check your maps and the setting for completed routes."));return;}
            while(true) {
                int mode=ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Общественный транспорт","Public transport"),modes.Select(s=>s.Title).Concat(new[]{GameLanguage.Text("Назад","Back")}).ToArray());
                if(mode<0||mode>=modes.Length)return;
                var spec=modes[mode];
                while(true) {
                    int kind=ChoiceScreen.Choose(ActiveScreen,spec.Title,GameLanguage.Text("Сети","Networks"),GameLanguage.Text("Операторы","Operators"),GameLanguage.Text("Прочие маршруты","Other routes"),GameLanguage.Text("Назад","Back"));
                    if(kind<0||kind>2)break;
                    var groups=TransitGroups(lines.Where(l=>l.Mode==spec.Mode),kind).ToArray();
                    if(groups.Length==0){ShowResult(GameLanguage.Text("В этом разделе нет доступных маршрутов.","There are no available routes in this section."));continue;}
                    while(true) {
                        int group=kind==2?0:ChoiceScreen.Choose(ActiveScreen,spec.Title,groups.Select(g=>g.Key+". "+g.Count()).Concat(new[]{GameLanguage.Text("Назад","Back")}).ToArray());
                        if(group<0||group>=groups.Length)break;
                        var choices=groups[group].OrderBy(l=>(l.Number??"").PadLeft(8,'0')).ThenBy(LineName,GameLanguage.Alphabetical).ToArray();
                        var routes=choices.GroupBy(RouteGroupKey,StringComparer.OrdinalIgnoreCase).Select(g=>g.ToArray()).ToArray();
                        Func<TransitLine,string> variant=l=>LineName(l)+GameLanguage.Text(". Остановок ",". Stops: ")+l.Calls.Length+
                            (done.Contains(l.Id)?GameLanguage.Text(". Пройдено",". Completed"):"");
                        var rows=routes.Select(items=>items.Length==1?variant(items[0]):
                            (string.IsNullOrWhiteSpace(items[0].Number)?items[0].Name:GameLanguage.Text("Маршрут ","Route ")+items[0].Number)+
                            GameLanguage.Text(". Вариантов ",". Variants: ")+items.Length).Concat(new[]{GameLanguage.Text("Назад","Back")}).ToArray();
                        int row=0;
                        while(true) {
                            row=ChoiceScreen.ChooseAt(ActiveScreen,groups[group].Key,row,rows);
                            if(row<0||row>=routes.Length)break;
                            var variants=routes[row];
                            int direction=variants.Length==1?0:ChoiceScreen.Choose(ActiveScreen,
                                GameLanguage.Text("Варианты маршрута. ","Route variants. ")+rows[row],variants.Select(variant).Concat(new[]{GameLanguage.Text("Назад","Back")}).ToArray());
                            if(direction<0||direction>=variants.Length)continue;
                            var line=variants[direction];
                            int strategy=0;
                            if(line.Ways.Length==0&&!spec.Rail) {
                                strategy=ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("В карте есть только остановки. Выберите путь между ними.","The map lists the stops but does not include a route. Choose how to travel between them."),GameLanguage.Text("Самый быстрый","Fastest"),GameLanguage.Text("Самый короткий","Shortest"),GameLanguage.Text("Назад","Back"));
                                if(strategy<0||strategy>1)continue;
                            }
                            var path=PrepareTransit(()=>TransitPath.Build(world,line,spec,strategy==1));
                            if(path==null){ShowResult(GameLanguage.Text("Путь не удалось связать с остановками. Проверьте соседние карты.","Could not connect the stops to the route. Make sure the maps for nearby regions are enabled."));continue;}
                            string country=TransitCountry(line.Calls[0].Stop,false)??new MapManager(root).CountryBySource(line.Source)??TransitCountry(line.Calls[0].Stop),code;
                            if(!money.TryCurrencyFor(country,out code)){ShowResult(GameLanguage.Text("Не удалось определить страну отправления.","Could not identify the departure country."));continue;}
                            var job=TransitRun.Start(line,spec,path,country,Guid.NewGuid().GetHashCode());
                            job.Shortest=strategy==1;job.Lat=home.Lat;job.Lon=home.Lon;job.Home=rental==null?null:rental.Start;
                            var start=line.Calls[0].Stop;
                            var fee=Realism.Payment(money.Price(country,code,EconomyCategory.Taxi,(int)Math.Round((300+.06*job.TripLength+35*line.Calls.Length)*spec.Factor/100)));
                            var last=line.Calls.Last().Stop;
                            double outbound=TransitRun.EstimateTransferSeconds(home,start),inbound=TransitRun.EstimateTransferSeconds(last,home);
                            double runTime=job.TripLength/(spec.Limit/6.0)+spec.Dwell*line.Calls.Length;
                            string info=LineName(line)+". "+Network(line)+". "+Km(job.TripLength)+GameLanguage.Text(". Остановок ",". Stops: ")+line.Calls.Length+
                                GameLanguage.Text(". До начала ",". Distance to start: ")+Km(home.Distance(start.Lat,start.Lon))+GameLanguage.Text(". Ориентировочно ",". Estimated time: ")+
                                TravelMinutes(runTime)+GameLanguage.Text(". Базовая оплата ",". Base pay: ")+money.DescribeAmount(code,fee)+"."+
                                TransitRun.StopRule(line,spec)+GameLanguage.Text(
                                    $" Примерное время в пути до начала рейса: {TravelMinutes(outbound)}, обратно: {TravelMinutes(inbound)}.",
                                    $" Estimated travel time to the first stop: {TravelMinutes(outbound)}. Return trip: {TravelMinutes(inbound)}.")+
                                (rental!=null && rental.Expires<=tripTime.Now.AddSeconds(outbound+runTime+inbound) ?
                                    GameLanguage.Text(" К возвращению аренда может закончиться."," Your rental may expire before you get back.") : "");
                            while(true) {
                                int action=ChoiceScreen.Choose(ActiveScreen,info,GameLanguage.Text("Принять поручение","Accept assignment"),GameLanguage.Text("Просмотреть остановки","View stops"),GameLanguage.Text("Информация о маршруте","Route information"),GameLanguage.Text("Назад","Back"));
                                if(action==1) {ShowCalls(line,path);continue;}
                                if(action==2) {
                                    ShowTransitDetails(GameLanguage.Text("Маршрут","Route"),new[]{info,line.Name,line.Inferred?GameLanguage.Text("Конечные определены по пути.","The first and last stops were inferred from the route."):line.Ways.Length==0?GameLanguage.Text("Путь рассчитан по остановкам.","Route calculated from the stops."):GameLanguage.Text("Путь из OpenStreetMap.","Route from OpenStreetMap.")},GameLanguage.Text("Назад","Back"));
                                    continue;
                                }
                                if(action!=0)break;
                                if(CountryAccess.Effective(d,country).Status<CountryStatus.Work){ShowResult(GameLanguage.Text("Для работы в стране отправления нужно разрешение.","You need permission to work in the departure country."));break;}
                                if(path.Points.Any(p=>{string c=TransitCountry(p,false);return c!=null&&c!=country&&CountryAccess.Effective(d,c).Status==CountryStatus.None;})){
                                    ShowResult(GameLanguage.Text("Для проезда через другую страну нужен статус гостя.","You need guest status to travel through another country."));break;
                                }
                                job.Attraction=line.Calls.Select(c=>DemandFactor(c)).ToArray();
                                d.TransitJob=job;
                                TransitSequence(job,line,path,spec);
                                return;
                            }
                        }
                        if(kind==2)break;
                    }
                }
            }
        }
        double DemandFactor(TransitCall call) {
            var p=world.Location.Point(call.Stop.Lat,call.Stop.Lon);
            double factor=1;
            foreach(var spot in world.Around(p.X,p.Y,250,false)) {
                if(spot.Tags==null)continue;
                var a=MapLocation.Tag(spot.Tags,"amenity");
                if(a=="bus_station"||MapLocation.Tag(spot.Tags,"railway")=="station")return 1.8;
                if(MapLocation.Tag(spot.Tags,"aeroway")=="terminal")factor=Math.Max(factor,1.6);
                if(a=="school"||a=="university"||a=="college"||MapLocation.Tag(spot.Tags,"shop")=="mall")factor=Math.Max(factor,1.4);
            }
            return factor;
        }
        string TransitCountry(TransitStop p,bool fallback=true) {
            var point=world.Location.Point(p.Lat,p.Lon);
            string c=CountryAccess.At(world,point.X,point.Y);
            if(c!=null||!fallback)return c;
            var r=RoutePlan.StartAt(world,point);
            return r==null?null:new MapManager(root).CountryBySource(r.Item1.To.MapSource);
        }
        TransitPath PrepareTransit(Func<TransitPath> build) {
            try {
                return LoadWithStatus(GameLanguage.Text("Расчёт пути общественного транспорта.","Calculating the public transport route."),_=>Task.Run(build)).GetAwaiter().GetResult();
            } catch(Exception error) {
                ShowResult(GameLanguage.Text("Не удалось рассчитать путь. ","Could not calculate the route. ")+error.Message);
                return null;
            }
        }
        void ShowTransitDetails(string title,IEnumerable<string> lines,string close) {
            var rows=lines.Where(line=>!string.IsNullOrWhiteSpace(line)).Append(close).ToArray();
            using var screen=new ChoiceScreen(title,rows,sound:ActiveScreen as IMenuSound,
                activate:(_,index)=>index!=rows.Length-1,showHeading:false,firstItemInformational:true);
            screen.ShowDialog(ActiveScreen);
        }
        static bool SameMetroLine(TransitLine first,TransitLine second) {
            return first.Id==second.Id || first.MasterId!=0&&first.MasterId==second.MasterId ||
                !string.IsNullOrWhiteSpace(first.Number)&&first.Number==second.Number&&
                string.Equals(first.Network,second.Network,StringComparison.OrdinalIgnoreCase);
        }
        internal static string[] MetroTransfers(TransitIndex index,TransitLine line) {
            var areas=new HashSet<long>(line.Calls.SelectMany(c=>c.TransferAreas??new long[0]));
            var byArea=new Dictionary<long,SortedSet<string>>();
            foreach(var other in index.Lines.Where(l=>l.Mode=="subway"&&!SameMetroLine(line,l))) {
                for(int i=0;i<other.Calls.Length;i++) {
                    var call=other.Calls[i];
                    if(call.ExitOnly||call.TransferAreas==null)continue;
                    foreach(long area in call.TransferAreas.Where(areas.Contains)) {
                        SortedSet<string> targets;
                        if(!byArea.TryGetValue(area,out targets))byArea.Add(area,targets=new SortedSet<string>());
                        string station=StopName(other,i);
                        targets.Add(station+(string.IsNullOrWhiteSpace(other.Number)?"":GameLanguage.Text(" (линия "," (line ")+other.Number+")"));
                    }
                }
            }
            return line.Calls.Select(c=>{
                var targets=new SortedSet<string>();
                if(!c.EntryOnly&&c.TransferAreas!=null)
                    foreach(long area in c.TransferAreas) {
                        SortedSet<string> matches;
                        if(byArea.TryGetValue(area,out matches))targets.UnionWith(matches);
                    }
                return targets.Count==0?"":GameLanguage.Text(". Пересадка: ",". Transfer to: ")+string.Join(", ",targets)+".";
            }).ToArray();
        }
        string[] Transfers(TransitLine l) {
            if(l.Mode=="subway")return MetroTransfers(world.Transit,l);
            var wanted=new HashSet<long>(l.Calls.Select(c=>c.Stop.Id).Where(id=>id!=0));
            var links=new Dictionary<long,SortedSet<string>>();
            foreach(var other in world.Transit.Lines) {
                if(other.Id==l.Id||string.IsNullOrWhiteSpace(other.Number)||other.Mode==l.Mode&&other.Number==l.Number)continue;
                foreach(var call in other.Calls) {
                    long id=call.Stop.Id;
                    if(!wanted.Contains(id))continue;
                    SortedSet<string> values;
                    if(!links.TryGetValue(id,out values))links[id]=values=new SortedSet<string>();
                    values.Add(TransitSpec.All.First(s=>s.Mode==other.Mode).Unit+" "+other.Number);
                }
            }
            return l.Calls.Select(c=>links.ContainsKey(c.Stop.Id)?GameLanguage.Text(". Пересадки. ",". Transfers: ")+string.Join(", ",links[c.Stop.Id]):"").ToArray();
        }
        void ShowCalls(TransitLine l,TransitPath path) {
            var transfers=Transfers(l);
            ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Остановки","Stops"),l.Calls.Select((c,i)=>(i+1)+". "+StopName(l,i)+". "+Km(path.At[i]-path.At[0])+transfers[i]+
                (c.OnRequest?GameLanguage.Text(". По требованию",". On request"):"")+
                (c.EntryOnly?GameLanguage.Text(". Только посадка",". Boarding only"):c.ExitOnly?GameLanguage.Text(". Только высадка",". Exit only"):"")).Concat(new[]{GameLanguage.Text("Назад","Back")}).ToArray());
        }
        void ResumeTransit() {
            var d=tripProfiles.Active;var job=d.TransitJob;
            // The passenger service and the ride back have already ended. The line may
            // have disappeared in a map update and isn't needed to finish at the base.
            if(job.Stage=="home") { TransitSequence(job,null,null,null); return; }
            var line=world.Transit.Lines.FirstOrDefault(l=>l.Id==job.Line);
            var spec=line==null?null:TransitSpec.All.FirstOrDefault(s=>s.Mode==line.Mode);
            var path=spec==null?null:PrepareTransit(()=>TransitPath.Build(world,line,spec,job.Shortest));
            if(path==null||!job.ValidProgress(line.Calls.Length)||
                Math.Abs(job.TripLength-path.At.Last()+path.At[0])>10) {
                if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Карта рейса недоступна или изменилась.","The map for this service is unavailable or has changed."),GameLanguage.Text("Вернуться в главное меню","Return to the main menu"),GameLanguage.Text("Отменить поручение","Cancel assignment"))==1) {
                    d.TransitJob=null;SaveTripTime();
                } else trip.Close();
                return;
            }
            TransitSequence(job,line,path,spec);
        }
        void TransitSequence(TransitRun job,TransitLine l,TransitPath path,TransitSpec s) {
            var d=tripProfiles.Active;
            bool wasBusy=transitBusy;transitBusy=true;Pause();
            try {
                SaveTripTime();
                var home=new TransitStop {Lat=job.Lat,Lon=job.Lon};
                if(job.Stage=="out") {
                    if(!TransitTaxi(job,home,l.Calls[0].Stop,l,s))return;
                    if(job.Stage=="out") {job.Stage="drive";SaveTripTime();}
                }
                if(job.Stage=="drive") {
                    if(!TransitScreen(job,l,path,s,false))return;
                    if(SettleTransit(job,s,d,money,SaveTripTime)) sound.Play(Cue.OrderComplete);
                }
                if(job.Stage=="return") {
                    string report=job.ReportRead ? null : TransitReport(job,money);
                    if(!string.IsNullOrEmpty(report)) {
                        ShowTransitDetails(GameLanguage.Text("Итоги рейса","Service report"),report.Split('\n'),GameLanguage.Text("Закрыть отчёт","Close report"));
                        job.ReportRead=true;
                        SaveTripTime();
                    }
                    var end=path.Position(job.Distance);
                    if(!TransitTaxi(job,end,home,l,s))return;
                    if(job.Stage=="return") {job.Stage="home";SaveTripTime();}
                }
                if(job.Home!=null&&!d.Rentals.Any(r=>r.Start==job.Home&&r.Active(tripTime.Now)&&
                    home.Distance(r.Location.Latitude,r.Location.Longitude)<1)) {
                    var storageReminder=TripWarnings.LeftBehind(d.Rentals.FirstOrDefault(r=>r.Start==job.Home &&
                        home.Distance(r.Location.Latitude,r.Location.Longitude)<1));
                    var address=HomeAddress(world,d,null);
                    var target=address==null?null:RoutePlan.StartAt(world,address);
                    var leg=target==null ? null : PrepareTransit(()=>TransitPath.RoadTrip(world,home,new TransitStop{Lat=d.Base.Latitude,Lon=d.Base.Longitude}));
                    if(leg!=null) {
                        ShowResult(GameLanguage.Text("Аренда завершилась. Служба доставит вас и автомобиль на постоянную базу.","Your rental has ended. You and your vehicle will be taken back to your permanent base.")+storageReminder);
                        var arrival=car.TransportTo(world,target.Item1,target.Item2);
                        arrival.AdvanceParkedTime(leg.Seconds);
                        EndTransit(job,d,()=>CommitParkedTime(tripTime.Now.AddSeconds(leg.Seconds),arrival));
                        ArriveAfterTransfer(arrival);
                        return;
                    }
                    // The car is still parked at the former rental. Don't force a retry on every load.
                    if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text(
                        "Аренда завершилась. На включённых картах нет пути до постоянной базы.",
                        "Your rental has ended. There’s no route to your permanent base on the enabled maps.")+storageReminder,
                        GameLanguage.Text("Остаться с автомобилем у прежнего жилья","Stay with your car at the former rental"),
                        GameLanguage.Text("Вернуться в главное меню","Return to the main menu"))!=0) return;
                }
                EndTransit(job,d,SaveTripTime);
            } finally {
                transitBusy=wasBusy;
                if(trip!=null) {
                    tripTime.SetRate(0);RadioPosition();
                    if(d.TransitJob!=null)trip.Close();
                }
            }
        }
        internal static void EndTransit(TransitRun job,DriverProfile driver,Action save) {
            if(driver.TransitJob!=job || job.Stage!="home") return;
            driver.TransitJob=null;
            try { save(); }
            catch { driver.TransitJob=job; throw; }
        }
        void CompleteInstantTransfer(TransitRun job,double seconds) {
            string previousStage=job.Stage;
            bool previousTaxi=job.TaxiInProgress;
            double previousDistance=job.TaxiMeters,previousLength=job.TaxiLength;
            job.Stage=previousStage=="out"?"drive":"home";
            job.TaxiInProgress=false;
            job.TaxiMeters=job.TaxiLength=0;
            try {AdvanceAtBase(TimeSpan.FromSeconds(Math.Max(0,seconds)));}
            catch {
                job.Stage=previousStage;job.TaxiInProgress=previousTaxi;
                job.TaxiMeters=previousDistance;job.TaxiLength=previousLength;
                throw;
            }
        }
        bool TransitTaxi(TransitRun job,TransitStop start,TransitStop finish,TransitLine l,TransitSpec spec) {
            if(!job.TaxiInProgress&&job.TaxiMeters<=0&&start.Distance(finish.Lat,finish.Lon)<30)return true;
            var estimate=TransitRun.EstimateTransferSeconds(start,finish);
            int pick=job.TaxiInProgress||job.TaxiMeters>0 ? 1 :
                ChoiceScreen.Choose(ActiveScreen,(job.Stage=="out"?GameLanguage.Text("Поездка к началу маршрута","Travel to the start of the route"):GameLanguage.Text("Возвращение на базу","Return to base"))+
                    GameLanguage.Text(". Примерное время в пути: ",". Estimated travel time: ")+TravelMinutes(estimate)+"."+
                    TripWarnings.Deadlines(tripProfiles.Active,tripTime.Now,tripTime.Now.AddSeconds(estimate)),
                    GameLanguage.Text("Мгновенная поездка","Instant travel"),GameLanguage.Text("Поехать на такси","Take a taxi"),GameLanguage.Text("Сохранить и выйти в главное меню","Save and return to the main menu"));
            if(pick<0||pick>1)return false;
            if(pick==0) {
                CompleteInstantTransfer(job,estimate);
                return true;
            }
            var path=PrepareTransit(()=>TransitPath.RoadTrip(world,start,finish));
            if(path==null) {
                if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("До места нет автомобильного пути на включённых картах.","The enabled maps do not contain a driving route to this location."),GameLanguage.Text("Сохранить и выйти","Save and exit"),GameLanguage.Text("Отменить поручение","Cancel assignment"))==1) {
                    tripProfiles.Active.TransitJob=null;SaveTripTime();
                }
                return false;
            }
            if(job.TaxiLength>0&&Math.Abs(job.TaxiLength-path.Length)>.1)
                job.TaxiMeters=path.Length*Math.Min(1,job.TaxiMeters/job.TaxiLength);
            job.TaxiLength=path.Length;
            job.TaxiInProgress=true;
            SaveTripTime();
            if(!TransitScreen(job,l,path,spec,true))return false;
            job.TaxiInProgress=false;job.TaxiLength=job.TaxiMeters=0;
            return true;
        }
        internal static string TransitReport(TransitRun j,GameCurrencies money) {
            var receipt=j.Receipt;
            if(receipt==null) return j.Report;
            if(!receipt.Completed) return GameLanguage.Text("Рейс не завершён. Вознаграждение не начислено.","Service incomplete. No reward earned.")+j.FailureReason();
            if(!money.TryCurrencyFor(j.Country,out var code) || receipt.Currency!=code ||
                !System.Numerics.BigInteger.TryParse(receipt.MinorUnits,System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out var payment)) return j.Report;
            bool first=receipt.First;
            int xp=receipt.Experience,rep=receipt.Reputation;
            return GameLanguage.Text("Рейс завершён.","Service completed.")+(first?GameLanguage.Text(" Пройден впервые."," First time completing this route."):"")+"\n"+Km(j.TripLength)+GameLanguage.Text(". Время в рейсе ",". Service duration: ")+TravelMinutes(j.Elapsed)+GameLanguage.Text(". Остановок обслужено ",". Stops served: ")+j.Served+
                    GameLanguage.Text(", пропущено ",", missed: ")+j.Missed+GameLanguage.Text(", точно ",", stopped on target: ")+j.Perfect+GameLanguage.Text(".\nПеревезено пассажиров ",".\nPassengers transported: ")+j.Boarded+GameLanguage.Text(". Объявлений ",". Announcements: ")+j.Spoken+GameLanguage.Text(" из "," of ")+j.Required+
                    GameLanguage.Text(".\nОплата ",".\nPay: ")+money.DescribeAmount(code,payment)+GameLanguage.Text(". Опыт ",". XP: ")+xp+GameLanguage.Text(". Репутация ",". Reputation: ")+rep+".";
        }
        internal static bool SettleTransit(TransitRun j,TransitSpec s,DriverProfile d,GameCurrencies money,Action save) {
            if(j.Stage!="drive" || d.TransitJob!=j) return false;
            var previousReceipt=j.Receipt;
            var previousWallet=d.Wallet;
            var previousNeeds=d.Needs;
            var previousLines=d.FinishedLines;
            var previousApps=d.GovApps;
            var previousAccount=Government.Account(d,j.Country);
            long previousRank=previousAccount?.Reputation??0;
            var previousXp=(d.Experience,d.SkillExperienceRemainder);
            try {
                j.Stage="return";
                if(!j.Success) {
                    j.Receipt=new TransitReceipt();
                    save();
                    return false;
                }
                bool first=previousLines?.Contains(j.Line)!=true;
                string code=money.CurrencyFor(j.Country);
                var payment=Realism.Payment(money.Price(j.Country,code,EconomyCategory.Taxi,j.Cents(s)),j.UsedRelaxedDriving);
                decimal rest;
                int xp=Skills.ExperienceQuote(d,d.CurrentNeeds,j.Experience(first),out rest,j.RewardPenalty);
                int rep=Drive.AppearanceReputation(Math.Min(50,2+(int)(j.TripLength/10000)+j.Served/5),100,j.RewardPenalty);
                Government.Initialize(d);
                var account=Government.Account(d,j.Country);
                if(account==null)d.GovApps[j.Country]=account=new TaxiAccount();
                account.Reputation=checked(account.Reputation+rep);
                d.Wallet=previousWallet==null ? new() : new(previousWallet,previousWallet.Comparer);
                money.Credit(d,code,payment);
                d.Experience=checked(d.Experience+xp); d.SkillExperienceRemainder=rest;
                if(first) {
                    d.FinishedLines=previousLines==null ? new() : new(previousLines);
                    d.FinishedLines.Add(j.Line);
                }
                d.Needs=new DriverNeeds {Alertness=d.CurrentNeeds.Alertness};
                j.Receipt=new TransitReceipt {Completed=true,First=first,Currency=code,
                    MinorUnits=payment.ToString(System.Globalization.CultureInfo.InvariantCulture),Experience=xp,Reputation=rep};
                save();
                return true;
            } catch {
                j.Stage="drive";
                j.Receipt=previousReceipt;
                d.Wallet=previousWallet;
                d.Needs=previousNeeds;
                d.FinishedLines=previousLines;
                d.GovApps=previousApps;
                if(previousAccount!=null) previousAccount.Reputation=previousRank;
                else previousApps?.Remove(j.Country);
                (d.Experience,d.SkillExperienceRemainder)=previousXp;
                throw;
            }
        }
        const string TransitHelp="E — питание. W — разгон. S — торможение. A и D — смена полосы на дороге. F4 — участок пути. F5 — ориентиры рядом. Ctrl M — поиск ориентиров. L — местоположение, Shift L — подробности. Ctrl Shift T — теги пути. В автобусе, маршрутке и троллейбусе стрелки влево и вправо выбирают поворот. F3 — развилка. В трамвае Shift+F3 — ближайшее пересечение с улицей. F8 — навигатор. Ctrl+N — перестроить маршрут к остановке. Shift+U — разворот на месте. Для посадки займите крайнюю доступную полосу со стороны остановки. Alt+F4 — сохранить рейс и выйти в главное меню. X — двери. V — объявление. P — автопилот. F2 — скорость. F7 — остановка. F9 — рейс. F10 — пассажиры. Ctrl+R — радиоприёмник. Ctrl+Shift+R — включить или выключить радио. Ctrl+H — пути выше и ниже. Ctrl T — телефон. T — время. Знак равенства и минус — скорость игрового времени. Shift+W — окна наземного транспорта. Tab — меню.";
        bool TransitScreen(TransitRun j,TransitLine line,TransitPath path,TransitSpec spec,bool taxi) {
            using var previousRadio=sound.Radio.LeaveVehicle();
            using(var f=new Form {Text=Program.GameName,AccessibleRole=AccessibleRole.Window,KeyPreview=true,StartPosition=FormStartPosition.CenterParent})
            using(var ticker=new Timer {Interval=25})
            using(var informer=new TransitInformer(sound))
            using(var interruption=new SapiInterruption(informer.Quiet)) {
                bool hasWindows=taxi||spec.Mode!="subway";
                bool onRoad=!taxi && !spec.Rail;
                var observer=new Drive(world,onRoad);
                var service=onRoad?new TransitRoad(world,j,path,spec,observer):null;
                if(onRoad && !service.Available) {
                    if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Рядом нет доступной дороги. Проверьте загруженные карты.","No drivable road nearby. Check the downloaded maps."),
                        GameLanguage.Text("Сохранить рейс и выйти в главное меню","Save this service and return to the main menu"),GameLanguage.Text("Прекратить рейс без награды","End service without a reward"))==1) {
                        tripProfiles.Active.TransitJob=null;
                        SaveTripTime();
                        trip.Close();
                    }
                    return false;
                }
                double initial=taxi?j.TaxiMeters:j.Distance;
                transitPosition=onRoad?service.Position():path.Position(initial);
                if(!onRoad)observer.ObserveTransit(world,path,initial,transitPosition);
                var tramStreets=!taxi && spec.Mode=="tram" ? new TramStreets(world,path) : null;
                if(tramStreets!=null)tramStreets.Initialize(initial);
                var observations=new JourneyAnnouncements(world,observer);
                var outdoors=new EnvironmentDirector();
                var seen=new HashSet<Tuple<double,double,string>>();
                double observationTime=0,reportTime=0;
                transitObserver=observer;
                transitForm=f;
                var field=new DriveField {AccessibleName=taxi?GameLanguage.Text("Поездка на такси","Taxi ride"):spec.Unit};
                f.Controls.Add(field);
                field.PreviewKeyDown+=(o,e)=>{if(e.KeyCode==Keys.Tab||e.KeyCode==Keys.F10)e.IsInputKey=true;};
                var pressed=new HashSet<Keys>();
                var watch=Stopwatch.StartNew();
                bool completed=false,modal=false,aborted=false;
                double checkpoint=0;
                var d=tripProfiles.Active;
                Action<string> say=message=>Say(message,true,SpeechGroup.Requested);
                var transfers=taxi?null:Transfers(line);
                Func<int> segment=()=>path.Segment(j.Distance);
                Func<int> limit=()=>onRoad?service.Limit:path.Limits[segment()]>0?Math.Min(spec.Limit,path.Limits[segment()]):spec.Limit;
                Func<double> delta=()=>onRoad && j.Index>0 && !j.Doors ?
                    (service.Detached?double.PositiveInfinity:service.Remaining):path.At[j.Index]-j.Distance;
                string lost=GameLanguage.Text("Вы отклонились от маршрута. Нажмите Ctrl+N, чтобы перестроить путь к остановке.","You have left the route. Press Ctrl+N to recalculate the route to the stop.");
                int maneuver=-1;
                bool waitingTurn=false;
                double guideDelay=0;
                Func<string> guidance=()=>service.Detached?lost:observer.Route==null||observer.Arrived||j.Doors?
                    GameLanguage.Text("Остановка ","Stop ")+StopName(line,j.Index)+".":observer.Guidance();
                var roadWarnings=new SpeedWarnings();
                Action<double> roadEvents=dt=>{
                    var notice=roadWarnings.Update(new SpeedRule(service.Limit,observer.SpeedLimit.Source),j.Speed*3.6,dt,false);
                    if(notice!=null) {
                        bool over=roadWarnings.Event==SpeedWarningEvent.Exceeded;
                        var alert=over?WarningKind.Speeding:WarningKind.SpeedLimit;
                        if(AlertWithSignal(alert))sound.Play(over?Cue.SpeedWarning:Cue.SpeedLimitChange);
                        if(AlertWithVoice(alert))Say(notice,false,SpeechGroup.Warning);
                    }
                    if(observer.LaneAdded!=0) {
                        if(AlertWithSignal(WarningKind.Expansion)) {
                            if(observer.LaneAdded==2)sound.Play(Cue.LaneAddedBoth);
                            else sound.Play(Cue.LaneAdded,observer.LaneAdded);
                        }
                        if(AlertWithVoice(WarningKind.Expansion))Say(GameLanguage.Text("Дополнительная полоса ","Additional lane ")+(observer.LaneAdded==2?GameLanguage.Text("с обеих сторон","on both sides"):observer.LaneAdded<0?GameLanguage.Text("слева","on the left"):GameLanguage.Text("справа","on the right"))+".",false,SpeechGroup.Warning);
                    }
                    if(observer.NarrowingNotice!=null) {
                        if(AlertWithSignal(WarningKind.Narrowing))sound.Play(Cue.Narrowing);
                        if(AlertWithVoice(WarningKind.Narrowing))Say(observer.NarrowingNotice,false,SpeechGroup.Warning);
                    }
                    var c=observer.RoadControls;
                    var kind=c.Approach==null?ControlKind.None:c.Approach.Control.Kind;
                    WarningKind? warning=kind==ControlKind.Signal?WarningKind.TrafficLights:
                        kind==ControlKind.Pedestrian?WarningKind.PedestrianCrossings:(WarningKind?)null;
                    bool signal=!warning.HasValue||AlertWithSignal(warning.Value);
                    sound.SetRoadWarning(signal?c.WarningLoop:null);
                    if(signal && c.Signal.HasValue && c.Signal!=Cue.SignalRed && c.Signal!=Cue.CrossingWait)sound.Play(c.Signal.Value);
                    if(c.Notice!=null && (!warning.HasValue||AlertWithVoice(warning.Value)))Say(c.Notice,false,SpeechGroup.Warning);
                    if(c.Bell)sound.Play(Cue.RailBell);
                    if(observer.GateOpeningSound)sound.Play(Cue.GateOpen);
                    if(observer.GateClosingSound)sound.Play(Cue.GateClose);
                    if(observer.LaneSituation!=null)Say(observer.LaneSituation,false,SpeechGroup.Warning);
                    if(observer.ExitNotice!=null)Say(observer.ExitNotice,false,SpeechGroup.Maneuvers);
                    if(observer.SteeringRejected!=0)sound.Play(Cue.SteeringRejected,observer.SteeringRejected*.84f);
                    if(observer.BranchSelected!=0)sound.Play(observer.BranchSelected<0?Cue.TurnLeft:Cue.TurnRight,observer.BranchSelected*.9f);
                    if(observer.LaneCrossed!=0) {
                        sound.Play(Cue.LaneChange,observer.LaneCrossed*.8f);
                        Say(GameLanguage.Text("Полоса ","Lane ")+j.Lane+".",false,SpeechGroup.Maneuvers);
                    }
                    if(observer.WaitingForTurn && !waitingTurn)say(observer.TurnPrompt());
                    waitingTurn=observer.WaitingForTurn;
                    if(observer.AutopilotNotice!=null && !observer.Arrived)say(observer.AutopilotNotice);
                    foreach(var contact in observer.Contacts)sound.Play(contact);
                };
                Func<string> next=()=>onRoad && !j.Doors && service.Detached ? lost : StopName(line,j.Index)+". "+(delta()<0?GameLanguage.Text("Позади ","Behind you: "):"")+Km(Math.Abs(delta()))+
                    (path.Side[j.Index]>0?GameLanguage.Text(". Справа.",". On the right."):GameLanguage.Text(". Слева.",". On the left."));
                Action announce=()=>{
                    if(taxi||!j.Notified||j.Passing||j.Announced)return;
                    var fragments=new List<Tuple<string,string>>();
                    Action<string> phrase=text=>fragments.Add(Tuple.Create(text,
                        TransitInformer.Language(text,null,GameLanguage.Code)));
                    Action<int> stop=index=>{
                        var call=line.Calls[index];
                        string name=StopName(line,index);
                        var point=call.Stop;
                        if(point.Name!=name&&call.Platform!=null&&call.Platform.Name==name)point=call.Platform;
                        string fallback=speechSettings.TransitLanguage;
                        string language=fallback;
                        if(speechSettings.TransitAutoLanguage) {
                            if(TransitCountry(point,false)=="JP")fallback="ja";
                            language=TransitInformer.Language(name,point.Name==name?point.Language:null,fallback);
                        }
                        fragments.Add(Tuple.Create(name,language));
                    };
                    if(j.Departure) {
                        phrase(GameLanguage.Text("Осторожно, двери закрываются. Следующая остановка:",
                            "Please stand clear of the closing doors. Next stop:"));
                        stop(j.Index+1);
                        if(line.Mode=="subway")phrase(transfers[j.Index+1]);
                    } else if(j.Index==0) {
                        phrase(GameLanguage.Text(spec.Unit+" следует по маршруту "+line.Number+". Конечная остановка:",
                            "Route "+line.Number+". Final stop:"));
                        stop(line.Calls.Length-1);
                    } else {
                        stop(j.Index);
                        if(line.Mode=="subway"||transfers[j.Index].Length<120)phrase(transfers[j.Index]);
                        if(j.Last)phrase(GameLanguage.Text("Конечная. Просьба освободить салон.",
                            "This is the final stop. Please exit the vehicle."));
                    }
                    bool arrival=!j.Departure && j.Index>0;
                    if(!arrival)sound.Play(Cue.ItemMove);
                    informer.Speak(fragments.ToArray(),speechSettings.TransitRate,speechSettings.TransitVolume,arrival,
                        ()=>say(GameLanguage.Text("Информатор eSpeak NG недоступен.","eSpeak NG announcements are unavailable.")));
                    j.Announced=true;
                    j.Spoken++;
                };
                Action door=()=>{
                    float side=path.Side[j.Index];
                    if(j.Doors) {
                        if(!j.Ready){sound.Play(Cue.SteeringRejected,0,true);return;}
                        sound.Play(spec.DoorSound(false),side);
                        j.Doors=false;j.DoorLock=spec.Rail?5:1.8;
                        if(j.Last)j.Finished=true;else {
                            j.Next(false);
                            maneuver=-1;
                            if(onRoad && !service.EnsureLeg())say(GameLanguage.Text("Нет пути к следующей остановке. Повторите расчёт по Ctrl+N.","No route to the next stop. Press Ctrl+N to try again."));
                        }
                    } else {
                        if(onRoad && (!service.AtCurb || service.Detached)) {
                            say(service.Detached?lost:GameLanguage.Text("Для посадки займите полосу ","For boarding, use lane ")+(observer.ServiceCurb-observer.Lane.Rules.FirstLane+1)+".");
                            return;
                        }
                        int leaving=j.Exits[j.Index],total=j.Boarded;
                        if(j.Power&&j.DoorLock<=0)j.Open(line,spec,delta());
                        if(!j.Doors){sound.Play(Cue.SteeringRejected,0,true);return;}
                        sound.Play(spec.DoorSound(true),side);
                        if(speechSettings.TransitCounts)say(GameLanguage.Text("Вышло ","Alighted: ")+leaving+GameLanguage.Text(". Вошло ",". Boarded: ")+(j.Boarded-total));
                        if(spec.Mode=="subway") {
                            if(leaving>0)sound.Play(Cue.MetroExit,side,delayMs:1200);
                            if(j.Boarded>total)sound.Play(Cue.MetroBoard,side,delayMs:leaving>0?3800:1200);
                        } else if(!onRoad && j.Wait>spec.Dwell)sound.Play(Cue.Board,side,delayMs:1150);
                    }
                    checkpoint=10;
                };
                Action<double> step=dt=>{
                    if(taxi) {
                        j.TaxiMeters=Math.Min(path.Length,j.TaxiMeters+dt*path.Length/Math.Max(1,path.Seconds));
                        completed=j.TaxiMeters>=path.Length;
                        return;
                    }
                    if(j.Finished){j.DoorLock=Math.Max(0,j.DoorLock-dt);return;}
                    j.Elapsed+=dt;
                    if(onRoad && !service.EnsureLeg())say(GameLanguage.Text("Путь к остановке не найден. Для повторного расчёта нажмите Ctrl+N.","No route to the stop. Press Ctrl+N to try again."));
                    double remain=delta();
                    int level=speechSettings.TransitLevel;
                    if(!j.Notified && remain<=Math.Max(spec.Warning,j.Speed*j.Speed/(2*spec.Brake)+j.Speed*4)) {
                        j.Approach(line,spec,tripTime.Now);
                        if(!j.Passing) {
                            if(j.Auto && level==0)tripTime.SetRate(0);
                            if(j.Exits[j.Index]>0&&line.Calls[j.Index].OnRequest)sound.Play(Cue.RailBell,0,true);
                            else if(speechSettings.TransitPrompt)sound.Play(Cue.OrderFound);
                            if(speechSettings.TransitApproach&&(!j.Auto||level<3))say(j.Index==0?GameLanguage.Text("Начальная остановка. ","First stop. ")+next():next());
                        }
                    }
                    if(j.Auto&&level==3&&!j.Announced&&j.Notified&&!j.Passing)announce();
                    if(j.Doors) {
                        if(!j.Ready) {
                            j.Wait-=dt;
                            if(j.Wait<=0) {
                                j.Ready=true;
                                if(!j.Last){j.Departure=true;j.Announced=false;j.Required++;}
                                if(speechSettings.TransitPrompt)sound.Play(Cue.ItemMove); j.Wait=1;
                                if(!j.Auto||level<2){tripTime.SetRate(0);if(speechSettings.TransitReady)say(j.Last?GameLanguage.Text("Высадка завершена. Закройте двери.","All passengers have exited. Close the doors."):GameLanguage.Text("Посадка завершена.","Boarding complete."));}
                            }
                        } else if(j.Auto&&level>=2 && (j.Wait-=dt)<=0)door();
                        return;
                    }
                    if(!j.Power)return;
                    if(onRoad && j.Passing && remain<=Math.Max(2,j.Speed*j.Speed/4+4)) {
                        j.Next(false);
                        maneuver=-1;
                        service.EnsureLeg();
                        return;
                    }
                    // The initial boarding cannot be skipped by pressing the accelerator.
                    if(j.Index==0 && (!j.Auto||level==0))return;
                    double previousSpeed=j.Speed;
                    bool wasLost=onRoad && service.Detached;
                    bool stopped=onRoad?service.Step(dt,pressed.Contains(Keys.W),pressed.Contains(Keys.S),level):j.Move(spec,remain,dt,pressed.Contains(Keys.W),pressed.Contains(Keys.S),level,limit());
                    if(spec.Mode=="subway" && previousSpeed==0 && j.Speed>0)sound.Play(Cue.MetroRelease);
                    if(previousSpeed<.1&&j.Speed>=.1&&spec.Mode=="light_rail")sound.Play(Cue.Traction);
                    if(previousSpeed>=2&&j.Speed<2&&spec.Mode!="share_taxi"&&spec.Mode!="subway"&&spec.Mode!="tram")sound.Play(spec.Rail?Cue.RailBrake:Cue.AirBrake);
                    if(onRoad) {
                        if(j.Index>0 && j.DoorLock<=0)roadEvents(dt);
                        if(!wasLost && service.Detached){j.Auto=false;tripTime.SetRate(0);say(lost);}
                    } else j.Lane=Math.Min(j.Lane,path.Lanes[segment()]);
                    if(stopped&&!j.Assisting){j.Assisting=true;if(level<2)tripTime.SetRate(0);sound.Play(Cue.ItemMove);}
                    if(j.Auto&&level>=2&&stopped)door();
                    else if(!j.Assisting&&j.Speed==0&&Math.Abs(delta())<=spec.Zone&&(!onRoad||service.AtCurb)) {j.Assisting=true;sound.Play(Cue.ItemMove);}
                    else if(j.Passing&&delta()<=0){j.Next(false);maneuver=-1;}
                    else if(delta() < -spec.Zone) {
                        sound.Play(Cue.OrderCancel);
                        if(j.Last||j.Index==0){j.Finished=true; j.Ready=false;}
                        else {j.Next(true);say(GameLanguage.Text("Остановка пропущена.","Stop missed."));}
                    }
                };
                Action<Action> menu=action=>{
                    modal=true;ClearHints();pressed.Clear();sound.TransitVehicle=0;sound.Beacon=0;
                    try {action();} finally {watch.Restart();modal=false;}
                };
                Func<Task> landmarks=async ()=>{
                    modal=true;ClearHints();pressed.Clear();sound.TransitVehicle=0;sound.Beacon=0;
                    try {await ShowLandmarks();}
                    finally {watch.Restart();modal=false;}
                };
                f.FormClosing+=(o,e)=>{
                    if(busy){e.Cancel=true;return;}
                    try {if(onRoad)service.Save();SaveTripTime();}
                    catch(Exception error) {e.Cancel=true;ShowResult(GameLanguage.Text("Не удалось сохранить рейс. ","Could not save the service. ")+error.Message);}
                };
                bool windowKeyHeld=false;
                f.KeyUp+=(o,e)=>{pressed.Remove(e.KeyCode);if(e.KeyCode==Keys.W)windowKeyHeld=false;};
                f.Deactivate+=(o,e)=>{if(onRoad)service.Shift=service.Turn=0;pressed.Clear();windowKeyHeld=false;sound.TransitVehicle=0;sound.TransitWindows=false;sound.Beacon=0;};
                f.Activated+=(o,e)=>watch.Restart();
                f.KeyDown+=async (o,e)=>{
                    if(e.KeyData==(Keys.Alt|Keys.F4)){e.SuppressKeyPress=true;if(!modal)f.Close();return;}
                    e.SuppressKeyPress=true;
                    if(modal||!pressed.Add(e.KeyCode))return;
                    if(e.KeyData==(Keys.Shift|Keys.W)) {
                        pressed.Remove(Keys.W);
                        if(hasWindows) {
                            if(!windowKeyHeld) {
                                if(taxi)j.TaxiWindowsOpen=ToggleCabinWindows(j.TaxiWindowsOpen);
                                else j.WindowsOpen=ToggleCabinWindows(j.WindowsOpen);
                            }
                            windowKeyHeld=true;
                        }
                        return;
                    }
                    if(e.Control) {
                        if(e.KeyCode==Keys.N && onRoad) {
                            if(j.Doors || j.Index==0){say(GameLanguage.Text("Сначала завершите посадку.","Finish boarding first."));return;}
                            if(!service.Detached){say(guidance());return;}
                            menu(()=>{
                                maneuver=-1;
                                say(service.Plan(true)?GameLanguage.Text("Маршрут перестроен. ","Route recalculated. ")+guidance():GameLanguage.Text("Нет проезда к остановке. Попробуйте из другой точки.","No route to the stop. Try from another location."));
                            });
                        }
                        else if(e.KeyCode==Keys.M)await landmarks();
                        else if(e.KeyData==(Keys.Control|Keys.Shift|Keys.T))menu(ShowCurrentRoadTags);
                        else if(e.KeyData==(Keys.Control|Keys.Shift|Keys.R))say(sound.Radio.Toggle());
                        else if(e.KeyData==(Keys.Control|Keys.R))menu(RadioMenu);
                        else if(e.KeyCode==Keys.T)menu(()=>{
                            int m=PhoneChoose(GameLanguage.Text("Телефон","Phone"),GameLanguage.Text("Почта","Mail"),GameLanguage.Text("Будильник","Alarm"),GameLanguage.Text("Назад","Back"));
                            if(m==0)ShowMail(d);else if(m==1)ShowAlarm(d);
                        });
                        else if(e.KeyData==(Keys.Control|Keys.H))say(RoadLevels.Describe(world,observer));
                        else if(e.KeyCode==Keys.PageUp||e.KeyCode==Keys.PageDown)say(sound.Radio.Step(e.KeyCode==Keys.PageUp?1:-1));
                        return;
                    }
                    switch(e.KeyCode) {
                        case Keys.Tab:case Keys.Escape:
                            bool browse=false;
                            menu(()=>{
                                int m=ChoiceScreen.Choose(f,GameLanguage.Text("Меню рейса","Service menu"),GameLanguage.Text("Продолжить","Continue"),GameLanguage.Text("Радиоприёмник","Radio"),GameLanguage.Text("Настройки общественного транспорта","Public transport settings"),GameLanguage.Text("Список остановок","Stop list"),GameLanguage.Text("Управление","Controls"),GameLanguage.Text("Сохранить и выйти в главное меню","Save and return to the main menu"),taxi?GameLanguage.Text("Завершить поездку на такси мгновенно","Finish taxi ride instantly"):GameLanguage.Text("Прекратить рейс","End service"),GameLanguage.Text("Ориентиры","Points of interest"),GameLanguage.Text("Местоположение","Location"),GameLanguage.Text("Теги участка пути","Route segment tags"));
                                if(m==7)browse=true;
                                if(m==8)ShowMapLocation();
                                if(m==9)ShowCurrentRoadTags();
                                if(m==1)RadioMenu();
                                if(m==2)TransitSettings(f);
                                if(m==3) {
                                    if(taxi)DetailScreen.Show(f,GameLanguage.Text("Остановки","Stops"),line.Calls.Select((c,i)=>StopName(line,i)));
                                    else ShowCalls(line,path);
                                }
                                if(m==4)say(LocalizedTransitHelp);
                                if(m==5)f.Close();
                                if(m==6&&taxi){CompleteInstantTransfer(j,path.Seconds*(1-j.TaxiMeters/Math.Max(1,path.Length)));completed=true;f.Close();}
                                else if(m==6 && ChoiceScreen.Choose(f,GameLanguage.Text("Прекратить рейс без награды?","End this service without a reward?"),GameLanguage.Text("Нет","No"),GameLanguage.Text("Да","Yes"))==1){aborted=true;j.Ready=false;f.Close();}
                            });
                            if(browse)await landmarks();
                            break;
                        case Keys.F1:say(LocalizedTransitHelp);break;
                        case Keys.T:say(FormatTime(tripTime.Now));break;
                        case Keys.Q:say(NeedsStatus());break;
                        case Keys.C:say(string.Join(". ",money.DescribeWallet(d)));break;
                        case Keys.Oemplus:case Keys.Add:SetTimeRate(tripTime.RateIndex+1);break;
                        case Keys.OemMinus:case Keys.Subtract:SetTimeRate(tripTime.RateIndex-1);break;
                        case Keys.D0:SetTimeRate(0);break;
                        case Keys.F5:say(Surroundings());break;
                        case Keys.L:
                            if(e.Shift)menu(ShowMapLocation);
                            else say(string.Join(". ",MapLocation.Describe(world,observer,false))+
                                (tramStreets==null?"":". "+tramStreets.Describe()));
                            break;
                        case Keys.F9:say(LineName(line)+". "+(taxi?GameLanguage.Text("До прибытия ", "Distance remaining: ")+Km(path.Length-j.TaxiMeters):GameLanguage.Text("Обслужено ","Served: ")+j.Served+GameLanguage.Text(". Пропущено ",". Missed: ")+j.Missed+GameLanguage.Text(". Осталось ",". Remaining: ")+Km(path.At.Last()-j.Distance)+"."+j.MissWarning(line,spec)));break;
                        default:
                            if(taxi)return;
                            switch(e.KeyCode) {
                                case Keys.F2:say(Math.Round(j.Speed*3.6)+GameLanguage.Text(" км/ч. Ограничение "," km/h. Speed limit: ")+limit());break;
                                case Keys.F4:if(tramStreets!=null){say(tramStreets.Describe());break;}if(onRoad){say(InterfaceText.Translate(observer.Lane.Name)+GameLanguage.Text(". Полоса ",". Lane ")+j.Lane+GameLanguage.Text(" из "," of ")+service.Lanes+". "+observer.RoadControls.Describe());break;}say(InterfaceText.Translate(path.Roads[segment()])+(spec.Rail?GameLanguage.Text(" Рельсовый путь."," Rail track."):GameLanguage.Text(" Полоса "," Lane ")+j.Lane+GameLanguage.Text(" из "," of ")+path.Lanes[segment()]));break;
                                case Keys.A:case Keys.D:
                                    if(onRoad) {
                                        if(!j.Power||j.Doors||j.Index==0||j.Auto&&observer.AutopilotActive)sound.Play(Cue.SteeringRejected);
                                        else service.Shift=e.KeyCode==Keys.A?-1:1;
                                        break;
                                    }
                                    int lane=j.Lane+(e.KeyCode==Keys.A?-1:1);
                                    if(spec.Rail||lane<1||lane>path.Lanes[segment()]||j.Doors||j.Speed==0)sound.Play(Cue.SteeringRejected,0,true);
                                    else {j.Lane=lane;sound.Play(Cue.LaneChange,0,true);say(GameLanguage.Text("Полоса ","Lane ")+lane);}
                                    break;
                                case Keys.Left:case Keys.Right:
                                    if(onRoad && j.Index>0 && j.Power && !j.Doors && !observer.AutopilotActive)
                                        service.Turn=e.KeyCode==Keys.Left?-1:1;
                                    break;
                                case Keys.U:
                                    if(onRoad && e.Shift && j.Power && !j.Doors && !j.Auto) {
                                        if(j.Index==0 || !observer.TurnAround())sound.Play(Cue.SteeringRejected);
                                        else {service.Save();say(guidance());}
                                    }
                                    break;
                                case Keys.F3:say(tramStreets!=null && e.Shift?tramStreets.Junction(j.Distance):onRoad?Junction(observer.NextJunction()):next());break;
                                case Keys.F8:say(onRoad?guidance():next());break;
                                case Keys.F7:say(next());break;
                                case Keys.F6:say((j.Power?GameLanguage.Text("Питание включено. ","Power on. "):GameLanguage.Text("Питание отключено. ","Power off. "))+(j.Doors?j.Ready?GameLanguage.Text("Посадка завершена.","Boarding complete."):GameLanguage.Text("Идёт посадка.","Boarding in progress."):GameLanguage.Text("Двери закрыты.","Doors closed.")));break;
                                case Keys.F10:say(GameLanguage.Text("В салоне ","On board: ")+j.Onboard+GameLanguage.Text(" из "," of ")+j.Capacity+GameLanguage.Text(". Свободно ",". Available spaces: ")+(j.Capacity-j.Onboard)+GameLanguage.Text(". На следующей остановке выходят ",". Getting off at the next stop: ")+(j.Doors&&!j.Last?j.Exits[j.Index+1]:j.Exits[j.Index])+GameLanguage.Text(". Всего перевезено ",". Passengers transported: ")+j.Boarded);break;
                                case Keys.H:sound.Play(spec.HornSound,0,true);break;
                                case Keys.P:if(onRoad && !j.Auto && service.Detached && !j.Doors){say(lost);break;}j.Auto=!j.Auto;if(j.Auto&&!j.Power){j.Power=true;sound.Play(spec.PowerSound(true));}say(j.Auto?GameLanguage.Text("Автопилот. ","Autopilot. ")+levels[speechSettings.TransitLevel]:GameLanguage.Text("Автопилот выключен.","Autopilot off."));break;
                                case Keys.W:case Keys.S:
                                    if(!j.Doors&&j.Auto&&!(speechSettings.TransitLevel==0&&j.Notified))j.Auto=false;
                                    if(j.Doors||!j.Power||j.Index==0)sound.Play(Cue.SteeringRejected,0,true);break;
                                case Keys.E:if(j.Speed==0&&!j.Doors){j.Power=!j.Power;j.Auto=false;sound.Play(spec.PowerSound(j.Power));}break;
                                case Keys.X:door();break;
                                case Keys.V:announce();break;
                            }
                            break;
                    }
                };
                var transitLoop=new TripLoop(step);
                ticker.Tick+=(o,e)=>{
                    if(modal||!f.ContainsFocus)return;
                    try {
                        DrainHints();
                        double real=watch.Elapsed.TotalSeconds;watch.Restart();
                        var before=tripTime.Now;
                        double speedBeforeTick=j.Speed;
                        double previousDistance=j.Distance;
                        double previousTravel=observer.Travel;
                        tripTime.Running=true;transitLoop.Advance(tripTime,real);
                        if(!taxi && Realism.IgnoreClosures && (j.Distance!=previousDistance || observer.Travel>previousTravel))
                            j.UsedRelaxedDriving=true;
                        d.Needs=d.CurrentNeeds.After(tripTime.Now-before,d.Gender,NeedsActivity.Awake,d);
                        CheckAlarm();
                        var notice=sound.Radio.TakeNotice();
                        if(!string.IsNullOrEmpty(notice))say(notice);
                        double meters=taxi?j.TaxiMeters:j.Distance;
                        transitPosition=onRoad?service.Position():path.Position(meters);RadioPosition();
                        if(!onRoad)observer.ObserveTransit(world,path,meters,transitPosition);
                        else if(j.Power && !j.Doors && j.Index>0 && !service.Detached && !observer.Arrived) {
                            guideDelay-=real;
                            if(guideDelay<=0) {
                                guideDelay=.20;
                                NotifyJunction(observer.NextJunction());
                                int index;
                                string prompt=observer.Guidance(out index,Math.Min(180,Math.Max(42,j.Speed*7)));
                                if(speechSettings.AutomaticHints && index>=0 && index!=maneuver)Say(prompt,false,SpeechGroup.Navigation);
                                maneuver=index;
                            }
                        }
                        var tramStreet=tramStreets==null?null:tramStreets.Update(meters);
                        if(tramStreet!=null)Say(GameLanguage.Text("Трамвай выехал на новую улицу. ","The tram has entered a new street. ")+tramStreet+".",false,SpeechGroup.Road);
                        double elapsed=(tripTime.Now-before).TotalSeconds;
                        if(observations.Observe(observer,elapsed))sound.Play(Cue.AreaChanged,0,true);
                        bool tunnel=(observer.Lane.Context&RoadContext.Tunnel)!=0;
                        if(tunnel)sound.Environment=null;
                        sound.Context=observer.Lane.Context;
                        if(onRoad) {
                            sound.Surface=AudioMix.Classify(observer.Lane.Surface);
                            sound.Roughness=(float)observer.Roughness;
                            sound.Train=(float)observer.RoadControls.Train;
                            if(!j.Power || j.Doors)sound.SetRoadWarning(null);
                        }
                        observationTime+=elapsed;
                        reportTime+=real;
                        if(observationTime>=.22) {
                            // Use the occupied lane for passing traffic. A nearby level crossing
                            // already supplies its own train sound.
                            bool crossing=onRoad && observer.RoadControls.Approach?.Control?.Kind==ControlKind.Railway &&
                                observer.RoadControls.Distance<120;
                            sound.Environment=speechSettings.EnvironmentEnabled&&!tunnel
                                ? outdoors.Sample(world,observer.X,observer.Y,observer.Heading,observer.Lane,observationTime,
                                    crossing,onRoad?observer.PhysicalLane:0,onRoad?observer.ShoulderMix:0)
                                : null;
                            observationTime=0;
                            string border=observations.TakeBoundary();
                            if(border!=null){Say(border,false,SpeechGroup.Administration);reportTime=0;}
                            else if(reportTime>=1.4) {
                                string road=observations.Take();
                                if(road!=null){Say(road,false,SpeechGroup.Road);reportTime=0;}
                                else if(landmarkSettings.Automatic&&!tunnel&&(taxi||j.Speed>.4)) {
                                    var near=Nearby(false,landmarkSettings.Range).FirstOrDefault(p=>
                                        landmarkSettings.Includes(LandmarkSettings.CategoryFor(p.Item1))&&!seen.Contains(AddressKey(p.Item1)));
                                    if(near!=null) {
                                        seen.Add(AddressKey(near.Item1));reportTime=0;
                                        if(landmarkSettings.Signal)sound.Play(Cue.Landmark,(float)Math.Sin(near.Item3),true);
                                        Say(DescribeLandmark(near,false)+".",false,SpeechGroup.Surroundings);
                                    }
                                }
                            }
                        }
                        if(!taxi && spec.Mode=="subway") {
                            sound.MetroDistance=(float)j.Distance;
                            double stationDistance=Math.Abs(delta());
                            if(j.Index>0)stationDistance=Math.Min(stationDistance,Math.Abs(j.Distance-path.At[j.Index-1]));
                            sound.MetroStation=(float)Math.Max(0,1-stationDistance/100);
                            sound.MetroDoors=j.Doors;
                            bool leftTraffic=observer.TrackSide=="left" || (observer.TrackSide!="right" && line.LeftTraffic);
                            sound.MetroPassingSide=observer.SingleTrack?0:(leftTraffic?1:-1);
                            if(elapsed>0)sound.MetroAcceleration=(float)((j.Speed-speedBeforeTick)/elapsed);
                        }
                        sound.TramCurve=!taxi && spec.Mode=="tram" && j.Power && j.Speed>0
                            ? path.TramCurve(meters,transitPosition) : 0;
                        if(!taxi && (spec.Mode=="trolleybus" || spec.Mode=="tram") && elapsed>0)
                            sound.TrolleyAcceleration=(float)((j.Speed-speedBeforeTick)/elapsed);
                        if(!taxi && spec.Mode=="bus")
                            sound.BusThrottle=j.Speed<=0 || j.Speed<speedBeforeTick ? 0f :
                                j.Speed>speedBeforeTick ? 1f : .35f;
                        sound.TransitWindows=hasWindows;
                        sound.WindowsOpen=taxi?j.TaxiWindowsOpen:j.WindowsOpen;
                        sound.TransitVehicle=taxi?2:j.Power?Array.IndexOf(TransitSpec.All,spec)+1:0;
                        sound.TransitSpeed=(float)(taxi?path.Length/Math.Max(1,path.Seconds):j.Speed);
                        sound.Beacon=(!onRoad||!service.Detached)&&speechSettings.TransitBeacon&&!taxi&&j.Notified&&!j.Passing&&!j.Doors&&!(j.Speed==0&&Math.Abs(delta())<=spec.Zone)?path.Side[j.Index]:0;
                        if(!taxi)sound.BeaconDistance=onRoad && service.Detached ? 0 : (float)(delta()/spec.Zone);
                        if((checkpoint+=real)>=10){SaveTripTime();checkpoint=0;}
                        if(completed||!taxi&&j.Finished&&j.DoorLock<=0){completed=true;f.Close();}
                    } catch(Exception err){ticker.Stop();ShowResult(GameLanguage.Text("Рейс приостановлен. ","Service paused. ")+err.Message);f.Close();}
                };
                f.Shown+=(o,e)=>{field.Focus();RadioPosition();say(taxi?GameLanguage.Text("Поездка на такси.","Taxi ride."):GameLanguage.Text("Рейс. ","Service. ")+LineName(line)+GameLanguage.Text(". F1 — управление.",". F1 for controls."));watch.Restart();ticker.Start();};
                sound.PassengerTaxi=taxi;
                try {f.ShowDialog(trip);}
                finally {
                    ClearHints();ticker.Stop();sound.SetRoadWarning(null);lastNotice=null;transitObserver=null;sound.Environment=null;transitForm=null;transitPosition=null;tripTime.Running=false;
                    sound.Surface=AudioMix.Classify(car.Lane.Surface);sound.Train=0;sound.Roughness=(float)car.Roughness;
                    sound.TransitVehicle=0;sound.PassengerTaxi=false;sound.TransitWindows=false;sound.WindowsOpen=car.WindowsOpen;sound.Beacon=0;tripTime.SetRate(0);
                    // Discard delayed passenger sounds before the next vehicle or the results screen.
                    sound.EndVehicleAudio();
                }
                return completed||aborted;
            }
        }
    }
}
