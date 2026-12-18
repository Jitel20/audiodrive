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
        public Spot Address { get; private set; }
        public Tuple<Road,double> StartRoad { get; private set; }
        public AddressDialog(World world,double x,double y,bool start=false,IMenuSound sound=null,bool allMaps=false,
            Func<Spot,bool> filter=null,Action<string> announce=null) {
            Text="Аудиодороги";
            StartPosition=FormStartPosition.CenterParent;
            MinimumSize=new Size(590,330); Size=new Size(680,370);
            var query=new TextBox { AccessibleName=filter!=null ? "Адрес базы" : start ? "Адрес, название места или координаты" : "Адрес или название места",Dock=DockStyle.Fill };
            var results=new MenuListBox { AccessibleName=start ? "Найденные стартовые точки" : "Найденные места и адреса",Height=135,Dock=DockStyle.Fill };
            MenuFeedback.Bind(results,sound);
            var status=new Label {AutoSize=true,Dock=DockStyle.Fill};
            Action<string> report=message=>{status.Text=message; if(announce!=null) BeginInvoke(new Action(()=>announce(message)));};
            var search=MapManager.ButtonFor("Найти");
            var route=MapManager.ButtonFor(start ? "Начать здесь" : "Построить маршрут"); route.Enabled=false;
            var cancel=MapManager.ButtonFor("Отмена"); cancel.DialogResult=DialogResult.Cancel;
            var panel=new TableLayoutPanel { ColumnCount=1,Dock=DockStyle.Fill,Padding=new Padding(12) };
            Controls.Add(panel);
            MapManager.AddRow(panel,new Label { Text=start ?
                (filter!=null ? "Введите адрес базы в стране гражданства." : world.Location==null ? "Введите адрес или название ориентира." : "Введите адрес, название места или широту и долготу через пробел.") :
                "Введите адрес или слово из названия места, например «библиотека».",AutoSize=true });
            MapManager.AddRow(panel,query);
            MapManager.AddRow(panel,MapManager.Buttons(search));
            MapManager.AddRow(panel,results);
            MapManager.AddRow(panel,status);
            MapManager.AddRow(panel,MapManager.Buttons(route,cancel));
            status.Text="Поиск по названиям и их переводам в загруженных картах.";
            AcceptButton=search; CancelButton=cancel;
            query.KeyDown+=(s,e)=>{ if(e.KeyCode==Keys.Down && results.Items.Count>0) { results.Focus(); e.SuppressKeyPress=true; } };
            query.Enter+=(s,e)=>AcceptButton=search;
            query.TextChanged+=(s,e)=>{ results.Items.Clear(); route.Enabled=false; };
            results.Enter+=(s,e)=>AcceptButton=route;
            search.Click+=async (s,e)=>{
                if(String.IsNullOrWhiteSpace(query.Text)) { query.Focus(); return; }
                string text=query.Text;
                search.Enabled=query.Enabled=route.Enabled=false;
                status.Text=start ? "Ищу стартовую точку…" : "Ищу адрес или место в загруженных картах…";
                try {
                    var matches=await Task.Run(()=>{
                        double lat,lon;
                        var points=filter==null && start && world.Location!=null && SpawnPosition.TryCoordinates(text,out lat,out lon) ?
                            new[] {world.Location.Point(lat,lon)} : start ? RoutePlan.SearchStart(world,text,filter) : RoutePlan.Search(world,text,x,y);
                        return points.Select(p=>{
                                                        string name=MapNames.First(p.Tags);
                            string address=MapLocation.DisplayAddress(world,p);
                            string label=address=="" ? p.Name : name=="" ? address : name+". "+address;
                            if(allMaps && !string.IsNullOrEmpty(p.MapSource)) label+=". Карта: "+p.MapSource;
                            if(start && world.Location!=null) label+=". Координаты: "+world.Location.Coordinates(p.X,p.Y);
                            if(!start) label+=". "+Math.Round(MapLocation.Distance(p,x,y))+" метров по прямой";
                            return new Match { Point=p,Label=label };
                        }).ToArray();
                    });
                    if(IsDisposed) return;
                    results.Items.Clear(); results.Items.AddRange(matches);
                    search.Enabled=query.Enabled=true;
                    if(matches.Length>0) { results.SelectedIndex=0; route.Enabled=true; results.Focus(); }
                    else query.Focus();
                    if(matches.Length>0) status.Text="Найдено вариантов: "+matches.Length+".";
                    else report( (filter!=null ? "Адрес в стране гражданства не найден. Уточните запрос или проверьте включённые карты." :
                        start ? "Точек не найдено. Попробуйте уточнить запрос или ввести координаты." :
                        "Ничего не найдено. Попробуйте другое название или уточните адрес."));
                } catch(Exception ex) {
                    if(!IsDisposed) report("Не удалось выполнить поиск. "+ex.Message);
                } finally { if(!IsDisposed) search.Enabled=query.Enabled=true; }
            };
            bool choosing=false;
            EventHandler choose=async (s,e)=>{
                var result=results.SelectedItem as Match;
                if(result==null || choosing || !route.Enabled) return;
                if(start) {
                    choosing=true;
                    route.Enabled=search.Enabled=query.Enabled=results.Enabled=false;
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
                        choosing=false;
                        if(!IsDisposed) {
                            route.Enabled=search.Enabled=query.Enabled=results.Enabled=true;
                            if(StartRoad==null) results.Focus();
                        }
                    }
                }
                Address=result.Point; DialogResult=DialogResult.OK;
            };
            route.Click+=choose; results.DoubleClick+=choose;
        }
    }
}

