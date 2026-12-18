using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace AudioDrive {
    static class LandmarkCatalog {
        static readonly Dictionary<string,string> Groups=new Dictionary<string,string> {
            {"amenity","Учреждения и услуги"},{"shop","Магазины"},{"tourism","Туризм"},
            {"leisure","Досуг"},{"historic","История и памятники"},{"natural","Природа"},
            {"railway","Железнодорожный транспорт"},{"public_transport","Общественный транспорт"},{"aeroway","Авиация"},
            {"highway","Дорожные объекты"},{"man_made","Сооружения"},{"office","Офисы"},{"craft","Мастерские"},
            {"healthcare","Здравоохранение"},{"sport","Спорт"},{"place","Населённые пункты и районы"},
            {"building","Здания"},{"emergency","Экстренные службы"},{"military","Военные объекты"},
            {"power","Энергетика"},{"waterway","Водные объекты"},{"landuse","Землепользование"},
            {"barrier","Ограждения и ворота"},{"route","Маршруты"},{"water","Водоёмы"},
            {"boundary","Границы"},{"religion","Религии"},{"training","Учебные точки"}
        };
        static readonly Dictionary<string,string> Types=new Dictionary<string,string> {
            {"library","Библиотеки"},{"school","Школы"},{"fuel","Заправки"},{"hospital","Больницы"},
            {"clinic","Клиники"},{"pharmacy","Аптеки"},{"parking","Парковки"},{"restaurant","Рестораны"},
            {"cafe","Кафе"},{"bank","Банки"},{"supermarket","Супермаркеты"},{"park","Парки"},
            {"place_of_worship","Места богослужения"},{"tram_stop","Трамвайные остановки"},{"bus_stop","Автобусные остановки"},
            {"station","Станции"},{"museum","Музеи"},{"hotel","Гостиницы"},{"viewpoint","Смотровые площадки"}
        };

        internal static string GroupLabel(string key) { return key=="" ? "Другие ориентиры" : Groups[key]+" ("+key+")"; }
        internal static string TypeLabel(string value) {
            string label;
            return Types.TryGetValue(value,out label) ? label+" ("+value+")" : value;
        }
        internal static string Unnamed(Dictionary<string,string> tags) {
            foreach(var key in Groups.Keys) {
                string value=MapLocation.Tag(tags,key);
                if(value=="" || value=="no" || value=="disused" || value=="proposed" || value=="construction") continue;
                // Keep useful destinations, without indexing every building, tree or segment of road.
                if(key=="building" || key=="landuse" || key=="place" || key=="power" || key=="waterway" ||
                    key=="barrier" || key=="route" || key=="water" || key=="boundary" || key=="religion" ||
                    key=="natural" && value!="peak" && value!="spring" && value!="cave_entrance" ||
                    key=="railway" && value!="station" && value!="halt" && value!="tram_stop" ||
                    key=="highway" && value!="bus_stop" && value!="services" && value!="rest_area" ||
                    key=="aeroway" && value!="aerodrome" && value!="terminal") continue;
                return TypeLabel(value);
            }
            return "";
        }
        internal static IEnumerable<KeyValuePair<string,string>> Categories(Spot point) {
            if(point.Tags==null) yield break;
            foreach(var tag in point.Tags) {
                if(!Groups.ContainsKey(tag.Key)) continue;
                foreach(string type in tag.Value.Split(';').Select(s=>s.Trim()).Where(s=>s!="" && s!="no").Distinct())
                    yield return new KeyValuePair<string,string>(tag.Key,type);
            }
        }
        internal static IEnumerable<Spot> All(World world) { return Unique(world.AllLandmarks); }
        static IEnumerable<Spot> Unique(IEnumerable<Spot> points) {
            var seen=new HashSet<Tuple<string,long>>();
            foreach(var point in points)
                if(point.Name!="" && (point.OsmId<=0 || seen.Add(Tuple.Create(point.OsmType,point.OsmId)))) yield return point;
        }
        internal static IEnumerable<Spot> Candidates(World world,double x,double y,string group,string type,int range) {
            if(group!=null && world.PlaceSearch!=null) {
                string key=type==null ? "osm-group:"+group : "osm:"+group+"\t"+type;
                return Unique(world.PlaceSearch.Near(new[]{key},x,y,range==0 ? double.PositiveInfinity : range));
            }
            if(range>0 && world.DiskPlaces!=null)
                return Unique(world.DiskPlaces.Around(x,y,range).Where(point=>(point.IndexKinds&3)!=0));
            return All(world);
        }
        internal static IEnumerable<KeyValuePair<string,string>> TypesIn(World world) {
            return world.PlaceSearch!=null ? world.PlaceSearch.LandmarkCategories() :
                All(world).SelectMany(point=>Categories(point).DefaultIfEmpty(new KeyValuePair<string,string>("",""))).Distinct();
        }
        static string Normalize(string value) { return value.Normalize().ToLowerInvariant().Replace('ё','е'); }
        internal static Spot[] Search(IEnumerable<Spot> points,double x,double y,string query,string group=null,string type=null,int range=0) {
            var words=Regex.Split(Normalize(query??""),@"\s+").Where(word=>word!="").ToArray();
            double limit=range==0 ? double.PositiveInfinity : (double)range*range;
            return points.Select(point=>Tuple.Create(point,(point.X-x)*(point.X-x)+(point.Y-y)*(point.Y-y)))
                .Where(hit=>hit.Item2<=limit && InCategory(hit.Item1,group,type) && Matches(hit.Item1,words))
                .OrderBy(hit=>hit.Item2).ThenBy(hit=>hit.Item1.Name,StringComparer.CurrentCulture)
                .Select(hit=>hit.Item1).ToArray();
        }
        static bool InCategory(Spot point,string group,string type) {
            if(group==null) return true;
            var categories=Categories(point);
            return group=="" ? !categories.Any() : categories.Any(p=>p.Key==group && (type==null || p.Value==type));
        }
        static bool Matches(Spot point,string[] words) {
            if(words.Length==0) return true;
            var text=new List<string> {point.Name,point.Address,point.Street,point.MapSource??""};
            if(point.Tags!=null) text.AddRange(point.Tags.Select(tag=>tag.Key+"="+tag.Value));
            foreach(var category in Categories(point)) {
                text.Add(GroupLabel(category.Key)); text.Add(TypeLabel(category.Value));
            }
            string searchable=Normalize(string.Join(" ",text));
            return words.All(word=>searchable.Contains(word));
        }
        internal static string[] Tags(Spot point) {
            var rows=new List<string>();
            if(point.OsmId!=0) rows.Add("Объект OSM. "+point.OsmType+" "+point.OsmId);
            if(!string.IsNullOrEmpty(point.MapSource)) rows.Add("Карта. "+point.MapSource);
            if(point.Tags==null || point.Tags.Count==0) rows.Add("У ориентира нет тегов OSM.");
            else rows.AddRange(point.Tags.OrderBy(item=>item.Key,StringComparer.Ordinal).Select(item=>item.Key+" = "+item.Value));
            return rows.ToArray();
        }
        internal static string AskFilter(IWin32Window owner,string previous) {
            using(var dialog=new Form { Text="Аудиодороги", Width=530, Height=155, StartPosition=FormStartPosition.CenterParent }) {
                var input=new TextBox { Dock=DockStyle.Top,AccessibleName="Название, перевод, адрес или тег OSM",Text=previous };
                var ok=MapManager.ButtonFor("Применить");
                var cancel=MapManager.ButtonFor("Отмена");
                ok.DialogResult=DialogResult.OK; cancel.DialogResult=DialogResult.Cancel;
                var buttons=MapManager.Buttons(ok,cancel);
                buttons.Dock=DockStyle.Bottom;
                dialog.Controls.Add(buttons);
                dialog.Controls.Add(input);
                dialog.AcceptButton=ok; dialog.CancelButton=cancel;
                dialog.Shown+=(s,e)=>{input.Focus(); input.SelectAll();};
                return dialog.ShowDialog(owner)==DialogResult.OK ? input.Text.Trim() : null;
            }
        }
    }
}
