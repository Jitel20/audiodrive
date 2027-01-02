using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AudioDrive {
    sealed class MapManager {
        const string MapsDirectory="Maps";
        static readonly Lazy<Dictionary<string,string[]>> englishRegions=new(()=>
            GameLanguage.LocalizedRows("Regions.en.tsv",2,0,loadRegardlessOfLanguage:true));
        internal static string RegionName(string id,string localName) =>
            GameLanguage.Code==GameLanguage.English && englishRegions.Value.TryGetValue(id,out var row) ? row[1] : localName;
        // The source label participates in both disk cache keys and serialized
        // map features. Keep that identity stable when revising menu captions.
        static readonly Lazy<Dictionary<string,string[]>> legacyLabels=new(()=>
            GameLanguage.LocalizedRows("LegacyRegionLabels.tsv",3,0,loadRegardlessOfLanguage:true));
        static readonly Lazy<Dictionary<string,string[]>> sourceCaptions=new(()=> {
            var captions=new Dictionary<string,string[]>(StringComparer.Ordinal);
            foreach(var row in legacyLabels.Value.Values) captions[row[1]]=row;
            return captions;
        });
        internal static string RegionSource(string id,string caption) {
            if(!legacyLabels.Value.TryGetValue(id,out var row)) return caption;
            return GameLanguage.Code==GameLanguage.English || row[2]!="-" ? row[1] : caption;
        }
        internal static string SourceCaption(string source) {
            if(string.IsNullOrEmpty(source) || !sourceCaptions.Value.TryGetValue(source,out var row)) return source;
            return RegionName(row[0],row[2]=="-" ? source : row[2]);
        }
        const string ExternalRegistry="ExternalMaps.txt";
        const string DisabledRegistry="DisabledMaps.txt";
        const string LegacyRegistry="Внешние карты.txt";
        static readonly Regex ManagedName=new Regex(@"\A[A-Za-z0-9_.-]+\z");
        static readonly Regex RegionId=new Regex(@"\A[A-Za-z0-9_-]+\z");
        sealed class Entry {
            public string Country,Id,Name,TrafficCountry,DownloadId,DownloadName;
            public Uri Source;
            public override string ToString() { return Name; }
        }
        sealed class Country {
            public string Code,Name;
            public override string ToString() { return Name; }
        }
        readonly string folder,registry,disabledRegistry;
        readonly SourcePreference source;
        bool alternate => source.Alternate;
        readonly Entry[] downloads,defaultDownloads;
        readonly Country[] countries;
        readonly Entry[] entries;
        readonly List<string> local;
        readonly HashSet<string> disabled;
        public int InstalledCount { get { return local.Count; } }
        public string[] Files { get { return local.Where(IsEnabled).ToArray(); } }
        public Dictionary<string,string> Labels() { return Files.ToDictionary(Path.GetFullPath,file=>Label(file,forCache:true),StringComparer.OrdinalIgnoreCase); }
        internal string CountryBySource(string label) {
            if(string.IsNullOrEmpty(label)) return null;
            string caption=SourceCaption(label);
            var codes=entries.Where(entry=>string.Equals(entry.Name,caption,StringComparison.OrdinalIgnoreCase))
                .Select(entry=>entry.Country).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return codes.Length==1 && !string.IsNullOrEmpty(codes[0]) ? codes[0] : null;
        }
        public Dictionary<string,string> DrivingSides() {
            var left=new HashSet<string>(("AG AI AU BD BB BM BN BS BT BW CK CY DA DM FK FJ GB GD GG GY HK ID IE IM IN JE JM JP KE KI KN KY LC LK LS MO MS MT MU MV MW MY MZ NA NF NP NR NU NZ PG PK PN SB SC SG SH SR SZ TC TH TL TO TT TV TZ UG VC VG VI WS ZA ZM ZW").Split(' '));
            var catalog=entries.ToDictionary(e=>e.Id,e=>e.TrafficCountry,StringComparer.OrdinalIgnoreCase);
            var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(string file in Files) {
                string country;
                if(catalog.TryGetValue(MapId(file),out country) && !string.IsNullOrEmpty(country))
                    result[Path.GetFullPath(file)]=left.Contains(country) ? "left" : "right";
            }
            return result;
        }

        public MapManager(string root) {
            Migrate(root);
            folder=Path.GetFullPath(Path.Combine(root,MapsDirectory));
            registry=Path.Combine(folder,ExternalRegistry);
            disabledRegistry=Path.Combine(folder,DisabledRegistry);
            source=new SourcePreference(root);

            disabled=new HashSet<string>(File.Exists(disabledRegistry) ? File.ReadAllLines(disabledRegistry) : new string[0],
                StringComparer.OrdinalIgnoreCase);
            local=Directory.Exists(folder) ? Directory.EnumerateFiles(folder).Where(IsMap).OrderBy(Path.GetFileName).ToList() : new List<string>();
            if(File.Exists(registry)) {
                foreach(var path in File.ReadAllLines(registry).Where(p=>Path.IsPathRooted(p) && IsMap(p) && File.Exists(p)).Select(Path.GetFullPath))
                    if(!local.Contains(path,StringComparer.OrdinalIgnoreCase)) local.Add(path);
            }
            countries=Read(root,"Countries.tsv",2).Where(t=>t[0]!="" && t[1]!="")
                .GroupBy(t=>t[0],StringComparer.OrdinalIgnoreCase).Select(g=>new Country { Code=g.Key,Name=InterfaceText.Translate(g.First()[1]) })
                .OrderBy(c=>c.Name,GameLanguage.Alphabetical).ToArray();
            var catalog=new List<Entry>();
            var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in Read(root,"Regions.tsv",4)) {
                Uri source;
                if(!RegionId.IsMatch(row[1]) ||
                    !Uri.TryCreate(row[3],UriKind.Absolute,out source) || source.Scheme!=Uri.UriSchemeHttps || !ids.Add(row[1])) continue;
                string label=RegionName(row[1],row[2]);
                catalog.Add(new Entry { Country=row[0],Id=row[1],Name=label,Source=source,
                    TrafficCountry=row.Length>4 ? row[4] : row[0],DownloadId=row[1],DownloadName=label });
            }
            defaultDownloads=catalog.ToArray();
            downloads=Read(root,"GeofabrikMaps.tsv",7).Select(row=>new Entry {
                Country=row[0],Id=row[1],Name=RegionName(row[1],row[2]),DownloadId=row[3],DownloadName=RegionName(row[3],row[4]),
                Source=new Uri(row[5]),TrafficCountry=row[6]
            }).ToArray();
            entries=catalog.Concat(downloads.Select(entry=>new Entry {
                Country=entry.TrafficCountry,Id=entry.DownloadId,Name=entry.DownloadName,Source=entry.Source,TrafficCountry=entry.TrafficCountry
            })).GroupBy(entry=>entry.Id,StringComparer.OrdinalIgnoreCase).Select(group=>group.First()).ToArray();
        }
        internal static void Migrate(string root) {
            string legacy=Path.Combine(root,"Карты");
            string folder=Path.Combine(root,MapsDirectory);
            string registry=Path.Combine(folder,ExternalRegistry);
            foreach(string source in new[] {legacy,folder}) {
                if(!Directory.Exists(source)) continue;
                bool moving=source==legacy;
                foreach(var file in Directory.GetFiles(source).Where(IsMap)) {
                    string name=Path.GetFileName(file);
                    if(!moving && ManagedName.IsMatch(name)) continue;
                    Directory.CreateDirectory(folder);
                    string target=Path.Combine(folder,name);
                    if(!ManagedName.IsMatch(name) || File.Exists(target)) {
                        string extension=name.EndsWith(".osm.pbf",StringComparison.OrdinalIgnoreCase) ?
                            ".osm.pbf" : Path.GetExtension(name).ToLowerInvariant();
                        target=Path.Combine(folder,"imported-"+Guid.NewGuid().ToString("N")+extension);
                    }
                    File.Move(file,target);
                }
                string oldRegistry=Path.Combine(source,LegacyRegistry);
                if(File.Exists(oldRegistry)) {
                    Directory.CreateDirectory(folder);
                    var current=File.Exists(registry) ? File.ReadAllLines(registry) : new string[0];
                    SaveRegistry(registry,current.Concat(File.ReadAllLines(oldRegistry)));
                    File.Delete(oldRegistry);
                }
                if(moving && !Directory.EnumerateFileSystemEntries(source).Any()) Directory.Delete(source);
            }
        }
        internal static IEnumerable<string> CatalogLines(string root,string name) {
            using(var resource=typeof(MapManager).Assembly.GetManifestResourceStream(name)) {
                if(resource!=null) using(var reader=new StreamReader(resource)) {
                    string line;
                    while((line=reader.ReadLine())!=null) yield return line;
                }
                else if(File.Exists(Path.Combine(root,name))) foreach(var line in File.ReadLines(Path.Combine(root,name))) yield return line;
            }
        }
        static IEnumerable<string[]> Read(string root,string name,int fields) {
            return CatalogLines(root,name).Select(line=>line.Split('\t')).Where(line=>line.Length>=fields);
        }
        static bool IsMap(string path) {
            return path.EndsWith(".osm",StringComparison.OrdinalIgnoreCase) || path.EndsWith(".pbf",StringComparison.OrdinalIgnoreCase);
        }
        static string MapId(string path) {
            string id=Path.GetFileNameWithoutExtension(path);
            return id.EndsWith(".osm",StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(id) : id;
        }
        public void Run(IWin32Window owner,Action<string> announce=null) {
            while(true) {
                int mode=ChoiceScreen.Choose(owner,"Управление картами","Скачать карту по стране и региону",
                    "Добавить файлы с диска",GameLanguage.Text("Установленные карты (","Installed maps (")+local.Count+GameLanguage.Text(", включено ",", enabled ")+Files.Length+")","Антарктида и территории вне списка стран","Назад");
                switch(mode) {
                    case 0: SelectDownload(owner,announce); break;
                    case 1: AddLocal(owner); break;
                    case 2: ManageInstalled(owner); break;
                    case 3: SelectRegion(owner,"ZZ","Антарктида и территории вне списка стран",announce); break;

                    default: return;
                }
            }
        }
        internal string SourceLabel => source.Label;
        internal void SetSource(bool useGeofabrik) => source.Set(useGeofabrik);

        // The settings menu should not scan installed maps or parse the full
        // download catalogue just to display a single preference.
        internal sealed class SourcePreference {
            readonly string path;
            internal bool Alternate { get; private set; }
            internal string Label => Alternate ? "Geofabrik" : "По умолчанию";
            internal SourcePreference(string root) {
                path=Path.Combine(root,MapsDirectory,"MapSource.txt");
                Alternate=File.Exists(path) && File.ReadAllText(path).Trim()=="alternate";
            }
            internal void Set(bool alternate) {
                if(alternate==Alternate) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                SaveRegistry(path,new[]{alternate ? "alternate" : "default"});
                Alternate=alternate;
            }
            internal void Select(IWin32Window owner) {
                int selected=ChoiceScreen.ChooseAt(owner,"Источник карт",Alternate ? 1 : 0,"По умолчанию",
                    "Geofabrik. Работает в России без VPN, но требует загрузки карт федеральных округов РФ","Назад");
                if(selected is 0 or 1) Set(selected==1);
            }
        }
        Entry[] SelectedCatalog { get { return alternate ? downloads : defaultDownloads; } }
        internal string[] OrderedRegionIds(string country) {
            return OrderedRegions(country).Select(entry=>entry.Id).ToArray();
        }
        Entry[] OrderedRegions(string country) { return SelectedCatalog.Where(e=>e.Country==country).OrderBy(e=>e.Id==country ? 0 : 1).ThenBy(e=>e.Name,GameLanguage.Alphabetical).ToArray(); }
        internal Uri DownloadSource(string country,string region) {
            var entry=SelectedCatalog.FirstOrDefault(e=>e.Country==country && e.Id==region);
            return entry==null ? null : entry.Source;
        }
        internal string DownloadMapId(string country,string region) {
            var entry=SelectedCatalog.FirstOrDefault(e=>e.Country==country && e.Id==region);
            return entry==null ? null : entry.DownloadId;
        }
        void DownloadSelected(IWin32Window owner,Entry entry,Action<string> announce) {
            if(File.Exists(Path.Combine(folder,entry.Id+".pbf"))) { Install(owner,entry.Id,entry.Name,entry.Source,announce); return; }
            if(entry.Id!=entry.DownloadId && ChoiceScreen.Choose(owner,
                GameLanguage.Text("Geofabrik предоставляет эту территорию в составе карты «","Geofabrik includes this area in the map “")+entry.DownloadName+GameLanguage.Text("».","”."),
                GameLanguage.Text("Скачать карту ","Download map ")+entry.DownloadName,"Назад")!=0) return;
            Install(owner,entry.DownloadId,entry.DownloadName,entry.Source,announce);
        }
        sealed class GeoExtract {
            public string id { get; set; }
            public string label { get; set; }
            public string url { get; set; }
            public double[][][][] polygons { get; set; }
        }
        static bool Inside(double[][] ring,double x,double y) {
            bool inside=false;
            for(int i=0,j=ring.Length-1;i<ring.Length;j=i++) {
                double[] a=ring[i],b=ring[j];
                if((a[1]>y)!=(b[1]>y) && x<(b[0]-a[0])*(y-a[1])/(b[1]-a[1])+a[0]) inside=!inside;
            }
            return inside;
        }
        static double PolygonArea(double[][] ring) {
            double area=0;
            for(int i=0,j=ring.Length-1;i<ring.Length;j=i++) area+=ring[j][0]*ring[i][1]-ring[i][0]*ring[j][1];
            return Math.Abs(area)*0.5;
        }
        internal static string GridId(double lat,double lon) {
            int y=Math.Min(89,(int)Math.Floor(lat)),x=lon>=180 ? -180 : (int)Math.Floor(lon);
            return (y>=0 ? "N" : "S")+Math.Abs(y).ToString("D2")+(x>=0 ? "E" : "W")+Math.Abs(x).ToString("D3");
        }
        internal static Uri GridSource(string id) { return new Uri("https://osm.download.movisda.io/grid/"+id+"-latest.osm.pbf"); }
        internal static string CoordinateDownloadId(double lat,double lon) {
            var extract=CoordinateExtract(lat,lon==180 ? -180 : lon);
            return extract==null ? null : extract.id;
        }
        static GeoExtract CoordinateExtract(double lat,double lon) {
            using(var resource=typeof(MapManager).Assembly.GetManifestResourceStream("GeofabrikAreas.json.gz")) {
                if(resource==null) return null;
                using(var unzip=new GZipStream(resource,CompressionMode.Decompress))
                using(var reader=new StreamReader(unzip)) {
                    var all=JsonSerializer.Deserialize<GeoExtract[]>(reader.ReadToEnd(),new JsonSerializerOptions {MaxDepth=32});
                    GeoExtract best=null; double bestArea=double.PositiveInfinity;
                    foreach(var extract in all) {
                        if(!extract.polygons.Any(p=>p.Length>0 && Inside(p[0],lon,lat) && !p.Skip(1).Any(r=>Inside(r,lon,lat)))) continue;
                        double area=extract.polygons.Sum(p=>p.Length==0 ? 0 : PolygonArea(p[0]));
                        if(area<bestArea) { best=extract; bestArea=area; }
                    }
                    return best;
                }
            }
        }
        void ManageInstalled(IWin32Window owner) {
            int selected=0;
            while(local.Count>0) {
                var maps=local.OrderBy(Label,GameLanguage.Alphabetical).ThenBy(path=>path,StringComparer.OrdinalIgnoreCase).ToArray();
                var duplicateLabels=new HashSet<string>(maps.GroupBy(Label,StringComparer.OrdinalIgnoreCase)
                    .Where(group=>group.Count()>1).Select(group=>group.Key),StringComparer.OrdinalIgnoreCase);
                var options=maps.Select(path=>Label(path)+(duplicateLabels.Contains(Label(path)) ? " ("+path+")" : "")+
                    (IsEnabled(path) ? GameLanguage.Text(" — включена"," — enabled") : GameLanguage.Text(" — отключена"," — disabled")))
                    .Concat(new[] {"Назад"}).ToArray();
                selected=ChoiceScreen.ChooseAt(owner,"Установленные карты",Math.Min(selected,maps.Length-1),options);
                if(selected<0 || selected==maps.Length) return;
                string file=maps[selected];
                bool managed=IsManaged(file),enabled=IsEnabled(file);
                string removal=InterfaceText.Translate(managed ? "Удалить файл карты" : "Убрать внешнюю карту из игры");
                int action=ChoiceScreen.Choose(owner,Label(file),enabled ? "Отключить карту" : "Включить карту",removal,"Назад");
                try {
                    if(action==0) SetEnabled(file,!enabled);
                    if(action==1) {
                        string effect=managed ? "Файл будет удалён с диска." : "Файл останется на диске.";
                        if(ChoiceScreen.Choose(owner,removal+". "+effect,"Отмена",removal+" "+Path.GetFileName(file))==1)
                            Remove(file);
                    }
                } catch(IOException ex) { MessageBox.Show(owner,GameLanguage.Text("Не удалось изменить карту. ","Could not change the map. ")+InterfaceText.Translate(ex.Message),Program.GameName); }
                  catch(UnauthorizedAccessException ex) { MessageBox.Show(owner,GameLanguage.Text("Нет доступа к файлу карты. ","Could not access the map file. ")+InterfaceText.Translate(ex.Message),Program.GameName); }
            }
            MessageBox.Show(owner,GameLanguage.Text("Установленных карт нет.","No maps are installed."),Program.GameName);
        }
        bool IsManaged(string file) {
            return string.Equals(Path.GetDirectoryName(file),folder,StringComparison.OrdinalIgnoreCase);
        }
        string StateKey(string file) { return IsManaged(file) ? Path.GetFileName(file) : file; }
        bool IsEnabled(string file) { return !disabled.Contains(StateKey(file)); }
        internal void SetEnabled(string file,bool enabled) {
            if(!local.Contains(file,StringComparer.OrdinalIgnoreCase)) return;
            SaveEnabled(file,enabled);
        }
        void SaveEnabled(string file,bool enabled) {
            string key=StateKey(file);
            if(enabled==!disabled.Contains(key)) return;
            Directory.CreateDirectory(folder);
            SaveRegistry(disabledRegistry,enabled ? disabled.Where(name=>!StringComparer.OrdinalIgnoreCase.Equals(name,key)) :
                disabled.Concat(new[] {key}));
            if(enabled) disabled.Remove(key); else disabled.Add(key);
        }
        internal void Remove(string file) {
            if(!local.Contains(file,StringComparer.OrdinalIgnoreCase)) return;
            if(IsManaged(file)) File.Delete(file);
            else if(File.Exists(registry)) {
                var links=File.ReadAllLines(registry);
                var remaining=links.Where(path=>!StringComparer.OrdinalIgnoreCase.Equals(path,file)).ToArray();
                if(remaining.Length!=links.Length) SaveRegistry(registry,remaining);
            }
            local.RemoveAll(path=>StringComparer.OrdinalIgnoreCase.Equals(path,file));
            SaveEnabled(file,true);
        }
        void AddLocal(IWin32Window owner) {
            using(var file=new OpenFileDialog { Multiselect=true,Title=Program.GameName,
                Filter=GameLanguage.Text("Карты OpenStreetMap","OpenStreetMap maps")+"|*.osm.pbf;*.pbf;*.osm" }) {
                if(file.ShowDialog(owner)!=DialogResult.OK) return;
                try {
                    int count=Register(file.FileNames);
                    if(count>0) MessageBox.Show(owner,GameLanguage.Text(
                        $"Добавлено карт: {count}. Они доступны в меню «Начать поездку».",
                        $"Added {count} maps. They are available from Start driving."),Program.GameName);
                } catch(IOException ex) { MessageBox.Show(owner,InterfaceText.Translate(ex.Message),Program.GameName); }
                  catch(UnauthorizedAccessException ex) { MessageBox.Show(owner,InterfaceText.Translate(ex.Message),Program.GameName); }
            }
        }
        internal int Register(IEnumerable<string> files) {
            var paths=files.Select(Path.GetFullPath).Where(p=>IsMap(p) && File.Exists(p))
                .Except(local,StringComparer.OrdinalIgnoreCase).ToArray();
            if(paths.Length==0) return 0;
            Directory.CreateDirectory(folder);
            var existing=File.Exists(registry) ? File.ReadAllLines(registry) : new string[0];
            SaveRegistry(registry,existing.Concat(paths));
            local.AddRange(paths);
            return paths.Length;
        }
        static void SaveRegistry(string registry,IEnumerable<string> paths) {
            var temporary=registry+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllLines(temporary,paths.Distinct(StringComparer.OrdinalIgnoreCase));
                if(File.Exists(registry)) File.Replace(temporary,registry,null); else File.Move(temporary,registry);
            } finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        string Label(string path) => Label(path,false);
        string Label(string path,bool forCache) {
            string id=MapId(path);
            var match=entries.FirstOrDefault(e=>e.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
            if(match==null) return Path.GetFileName(path);
            return forCache ? RegionSource(match.Id,match.Name) : match.Name;
        }
        void SelectDownload(IWin32Window owner,Action<string> announce) {
            int choice=ChoiceScreen.Choose(owner,"Выбор страны",countries);
            if(choice<0) return;
            var country=countries[choice];
            SelectRegion(owner,country.Code,country.Name,announce);
        }
        void SelectRegion(IWin32Window owner,string code,string name,Action<string> announce) {
            var regions=OrderedRegions(code);
            var options=regions.Select(entry=>(object)(entry.Name+(entry.Id!=entry.DownloadId ? GameLanguage.Text(". Карта: ",". Map: ")+entry.DownloadName : ""))).Concat(new object[] {"Скачать участок по координатам","Добавить другой регион из файла","Назад"}).ToArray();
            int region=ChoiceScreen.Choose(owner,GameLanguage.Text("Регион: ","Region: ")+name,options);
            if(region<0 || region>=regions.Length+2) return;
            if(region==regions.Length+1) { AddLocal(owner); return; }
            if(region==regions.Length) {
                double lat=double.NaN,lon=0;
                if(!SpawnPosition.Ask(owner,ref lat,ref lon,true)) return;
                if(!alternate) {
                    string id=GridId(lat,lon);
                    Install(owner,id,GameLanguage.Text("Участок ","Map tile ")+id,GridSource(id),announce);
                    return;
                }
                var extract=CoordinateExtract(lat,lon==180 ? -180 : lon);
                if(extract==null) { MessageBox.Show(owner,GameLanguage.Text("Geofabrik не предоставляет карту для этой точки.","Geofabrik has no map for this location."),Program.GameName); return; }
                string caption=entries.FirstOrDefault(e=>e.Id==extract.id)?.Name ?? RegionName(extract.id,extract.label);
                if(ChoiceScreen.Choose(owner,GameLanguage.Text("Доступная карта Geofabrik: ","Available Geofabrik map: ")+caption,"Скачать","Назад")==0)
                    Install(owner,extract.id,caption,new Uri(extract.url),announce);
                return;
            }
            DownloadSelected(owner,regions[region],announce);
        }
        void Install(IWin32Window owner,string id,string name,Uri source,Action<string> announce) {
            string path=Path.Combine(folder,id+".pbf");
            if(!File.Exists(path)) {
                if(!DownloadScreen.Run(owner,name,source,path,announce)) return;
                SaveEnabled(path,true);
            }
            if(!local.Contains(path,StringComparer.OrdinalIgnoreCase)) local.Add(path);
            MessageBox.Show(owner,name+(IsEnabled(path) ? GameLanguage.Text(". Карта доступна в меню «Начать поездку».",". The map is available under Start driving.") :
                GameLanguage.Text(". Карта отключена. Её можно включить в меню «Установленные карты».",". The map is disabled. Enable it under Installed maps.")),Program.GameName);
        }
        internal static Button ButtonFor(string text) { return new Button { Text=InterfaceText.Translate(text),AutoSize=true }; }
        internal static FlowLayoutPanel Buttons(params Control[] items) {
            var panel=new FlowLayoutPanel { Dock=DockStyle.Fill,AutoSize=true };
            panel.Controls.AddRange(items); return panel;
        }
        internal static void AddRow(TableLayoutPanel panel,Control item) {
            int row=panel.RowCount++;
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.Controls.Add(item,0,row);
        }
    }

    static class DownloadScreen {
        public static bool Run(IWin32Window owner,string name,Uri source,string path,Action<string> announce=null) {
            using(var cancel=new CancellationTokenSource())
            using(var dialog=new Form { Text=Program.GameName,AccessibleRole=AccessibleRole.Window,Width=580,Height=155,StartPosition=FormStartPosition.CenterParent }) {
                var heading=new MenuListBox {Dock=DockStyle.Top,Height=30,IntegralHeight=false,TabIndex=0};
                heading.Items.Add(GameLanguage.Text("Загрузка карты. ","Downloading map. ")+name+
                    GameLanguage.Text(". Подключаюсь к источнику.",". Connecting to the source."));
                heading.SelectedIndex=0;
                var status=new Label {Dock=DockStyle.Top,AutoSize=true,Text=GameLanguage.Text(
                    "Подключаюсь к источнику карты…","Connecting to the map provider…")};
                var stop=MapManager.ButtonFor("Отменить загрузку"); stop.Dock=DockStyle.Bottom;
                stop.TabIndex=1;
                dialog.Controls.Add(status); dialog.Controls.Add(stop); dialog.Controls.Add(heading);
                bool running=true;
                stop.Click+=(s,e)=>cancel.Cancel();
                dialog.KeyPreview=true;
                dialog.KeyDown+=(s,e)=>{
                    if(e.KeyCode!=Keys.Space || !heading.Focused) return;
                    if(announce!=null) announce(status.Text);
                    e.SuppressKeyPress=true;
                };
                dialog.FormClosing+=(s,e)=>{ if(running) { e.Cancel=true; cancel.Cancel(); } };
                dialog.Shown+=async (s,e)=>{
                    heading.Focus();
                    try {
                        await Task.Yield();
                        var progress=new Progress<string>(value=>{ if(!status.IsDisposed) status.Text=InterfaceText.Translate(value); });
                        await Download(source,path,progress,cancel.Token);
                        running=false;
                        dialog.DialogResult=DialogResult.OK;
                    } catch(OperationCanceledException) when(cancel.IsCancellationRequested) {
                        running=false; dialog.DialogResult=DialogResult.Cancel;
                    } catch(Exception ex) {
                        running=false; MessageBox.Show(dialog,GameLanguage.Text("Не удалось загрузить карту. ","Could not download the map. ")+InterfaceText.Translate(ex.Message),Program.GameName);
                        dialog.DialogResult=DialogResult.Cancel;
                    }
                };
                return dialog.ShowDialog(owner)==DialogResult.OK;
            }
        }
        internal static async Task Download(Uri source,string path,IProgress<string> progress,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if(source.Scheme!=Uri.UriSchemeHttps) throw new InvalidDataException(GameLanguage.Text(
                "Источник карты требует защищённого соединения.","The map provider requires a secure connection."));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N")+".part";
            try {
                await Task.Run(()=>MapTransport.Copy(source,temp,progress,token),token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                progress?.Report(GameLanguage.Text("Проверяю загруженную карту.","Checking the downloaded map."));
                Pbf.ValidateDownload(temp,token);
                token.ThrowIfCancellationRequested();
                File.Move(temp,path);
            } finally {
                if(File.Exists(temp)) try { File.Delete(temp); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
        }
    }
}


