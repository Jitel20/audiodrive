using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AudioDrive {
    sealed class AddressDialog : Form {
        sealed class Match {
            public Spot Point;
            public string Label;
            public override string ToString() { return Label; }
        }
        readonly Func<Keys,bool> handleKey;
        protected override bool ProcessCmdKey(ref Message message,Keys key) => handleKey?.Invoke(key)==true || base.ProcessCmdKey(ref message,key);
        public Spot Address { get; private set; }
        public Tuple<Road,double> StartRoad { get; private set; }
        public AddressDialog(World world,double x,double y,bool start=false,IMenuSound sound=null,bool allMaps=false,
            Func<Spot,bool> filter=null,Action<string> announce=null) {
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window;
            StartPosition=FormStartPosition.CenterParent;
            MinimumSize=new Size(590,330); Size=new Size(680,370);
            var query=new TextBox { AccessibleName=InterfaceText.Translate(filter!=null ? "Адрес базы" :
                start ? "Адрес, название места или координаты" : "Адрес или название места"),Dock=DockStyle.Fill };
            var results=new MenuListBox { AccessibleName=InterfaceText.Translate(start ? "Найденные стартовые точки" :
                "Найденные места и адреса"),Height=135,Dock=DockStyle.Fill };
            MenuFeedback.Bind(results,sound);
            Controls.Add(results);
            Controls.Add(query);
            results.Visible=false;
            ActiveControl=query;
            Action<string> report=message=>{if(announce!=null) BeginInvoke(new Action(()=>announce(message)));};
            bool busy=false;
            void InputMode() {
                results.Visible=false;
                query.Visible=true;
                query.Focus();
                query.SelectAll();
            }
            async void Search() {
                if(busy || string.IsNullOrWhiteSpace(query.Text)) return;
                string text=query.Text;
                busy=true;
                report(start ? "Ищу стартовую точку…" : "Ищу адрес или место в загруженных картах…");
                try {
                    var matches=await Task.Run(()=>{
                        double lat,lon;
                        var points=filter==null && start && world.Location!=null && SpawnPosition.TryCoordinates(text,out lat,out lon) ?
                            new[] {world.Location.Point(lat,lon)} : start ? RoutePlan.SearchStart(world,text,filter) : RoutePlan.Search(world,text,x,y);
                        return points.Select(p=>{
                            string name=MapNames.First(p.Tags);
                            string address=MapLocation.DisplayAddress(world,p);
                            string label=address=="" ? p.DisplayName : name=="" ? address : name+". "+address;
                            if(allMaps && !string.IsNullOrEmpty(p.MapSource)) label+=GameLanguage.Text(". Карта: ",". Map: ")+MapManager.SourceCaption(p.MapSource);
                            if(start && world.Location!=null) label+=GameLanguage.Text(". Координаты: ",". Coordinates: ")+world.Location.Coordinates(p.X,p.Y);
                            if(!start) label+=". "+GameLanguage.Meters(MapLocation.Distance(p,x,y))+GameLanguage.Text(" по прямой"," in a straight line");
                            return new Match { Point=p,Label=label };
                        }).ToArray();
                    });
                    if(IsDisposed) return;
                    results.Items.Clear(); results.Items.AddRange(matches);
                    if(matches.Length>0) {
                        query.Visible=false;
                        results.Visible=true;
                        results.SelectedIndex=0;
                        results.Focus();
                    } else InputMode();
                    if(matches.Length==0) report( (filter!=null ? "Адрес в стране гражданства не найден. Уточните запрос или проверьте включённые карты." :
                        start ? "Точек не найдено. Попробуйте уточнить запрос или ввести координаты." :
                        "Ничего не найдено. Попробуйте другое название или уточните адрес."));
                } catch(Exception ex) {
                    if(!IsDisposed) report("Не удалось выполнить поиск. "+ex.Message);
                } finally { busy=false; }
            }
            async void Choose() {
                var result=results.SelectedItem as Match;
                if(result==null || busy) return;
                if(start) {
                    busy=true;
                    report("Ищу автомобильную дорогу рядом с точкой…");
                    try {
                        var road=await Task.Run(()=>RoutePlan.StartAt(world,result.Point));
                        if(IsDisposed) return;
                        if(road==null) {
                            report("Рядом с этой точкой нет доступной автомобильной дороги. Выберите другую точку.");
                            return;
                        }
                        StartRoad=road;
                    } catch(Exception ex) {
                        if(!IsDisposed) report("Не удалось найти дорогу. "+ex.Message);
                        return;
                    } finally {
                        busy=false;
                        if(!IsDisposed) {
                            if(StartRoad==null) results.Focus();
                        }
                    }
                }
                Address=result.Point; DialogResult=DialogResult.OK;
            }
            handleKey=key=>{
                if(key==Keys.Enter) {if(results.Visible) Choose(); else Search(); return true;}
                if(key==Keys.Escape) {
                    if(!busy) {if(results.Visible) InputMode(); else DialogResult=DialogResult.Cancel;}
                    return true;
                }
                return false;
            };
            results.DoubleClick+=(s,e)=>{if(results.Visible) Choose();};
            FormClosing+=(s,e)=>{if(busy) e.Cancel=true;};
            Shown+=(s,e)=>query.Focus();
        }
    }
}

