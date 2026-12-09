using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace AudioDrive {
    sealed class DriverProfile {
        public string Id {get;set;}
        public string Name {get;set;}
        public string Gender {get;set;}
        public string Country {get;set;}
        public DriverBase Base {get;set;}
        public bool Started {get;set;}
        public Dictionary<string,CountryRecord> Countries {get;set;}
        public bool StartingMoneyGranted {get;set;}
        public Dictionary<string,string> Wallet {get;set;}
        public string GameTime {get;set;}
        public bool TaxiRegistered {get;set;}
        public TaxiOrder TaxiOrder {get;set;}
        public ParkedVehicle VehiclePosition {get;set;}
    }
    sealed class DriverBase {
        public string Address {get;set;}
        public double Latitude {get;set;}
        public double Longitude {get;set;}
    }
    sealed class DriverProfiles {
        public int Version {get;set;}
        public string ActiveId {get;set;}
        public List<DriverProfile> Drivers {get;set;}
        public DriverProfiles() { Version=1; Drivers=new List<DriverProfile>(); }
        internal DriverProfile Active { get { return Drivers.FirstOrDefault(p=>p.Id==ActiveId); } }
        internal DriverProfile Add(string name,string gender,string country) {
            var profile=new DriverProfile {Id=Guid.NewGuid().ToString("N"),Name=name,Gender=gender,Country=country,
                GameTime=GameClock.Stamp(DateTimeOffset.Now)};
            Drivers.Add(profile); ActiveId=profile.Id;
            return profile;
        }
        internal static DriverProfiles Load(string root) {
            string path=Path.Combine(root,"Drivers.json");
            if(!File.Exists(path)) return new DriverProfiles();
            var data=new JavaScriptSerializer().Deserialize<DriverProfiles>(File.ReadAllText(path));
            if(data==null || data.Version!=1 || data.Drivers==null) throw new InvalidDataException("Не удалось прочитать сохранение персонажей.");
            return data;
        }
        internal void Save(string root) {
            string path=Path.Combine(root,"Drivers.json");
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllText(temp,new JavaScriptSerializer().Serialize(this));
                if(File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }
        internal static string AskName(IWin32Window owner,string previous="") {
            using(var dialog=new Form {Text="Имя персонажа",Width=460,Height=136,StartPosition=FormStartPosition.CenterParent})
            using(var input=new TextBox {AccessibleName="Имя персонажа",Dock=DockStyle.Top,MaxLength=80,Text=previous}) {
                var ok=MapManager.ButtonFor("Подтвердить");
                var cancel=MapManager.ButtonFor("Отмена");
                cancel.DialogResult=DialogResult.Cancel;
                ok.Click+=(s,e)=>{ if(!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult=DialogResult.OK; };
                var buttons=MapManager.Buttons(ok,cancel);
                buttons.Dock=DockStyle.Bottom;
                dialog.Controls.Add(buttons);
                dialog.Controls.Add(input);
                dialog.AcceptButton=ok; dialog.CancelButton=cancel;
                dialog.Shown+=(s,e)=>input.Focus();
                return dialog.ShowDialog(owner)==DialogResult.OK ? input.Text.Trim() : null;
            }
        }
        internal static bool InCountry(World world,Spot point,string code) {
            return AreaMatches(world,point.X,point.Y,code) ??
                string.Equals(MapLocation.Tag(point.Tags,"addr:country"),code,StringComparison.OrdinalIgnoreCase);
        }
        static bool? AreaMatches(World world,double x,double y,string code) {
            int level=int.MaxValue;
            bool matches=false;
            foreach(var area in world.Administration) {
                if(area.Level>level || area.CountryCode=="" || !area.Contains(x,y)) continue;
                if(area.Level<level) { level=area.Level; matches=false; }
                matches|=string.Equals(area.CountryCode,code,StringComparison.OrdinalIgnoreCase);
            }
            return level==int.MaxValue ? (bool?)null : matches;
        }
        internal static Tuple<Road,double> BaseRoad(World world,Spot address,DriverProfile profile) {
            return RoutePlan.StartAt(world,address,(x,y)=>AreaMatches(world,x,y,profile.Country)??true);
        }
        internal static Spot FindBase(World world,DriverProfile profile) {
            var point=world.Location.Point(profile.Base.Latitude,profile.Base.Longitude);
            return world.Around(point.X,point.Y,5,false).FirstOrDefault(p=>
                MapLocation.Distance(p,point.X,point.Y)<5 && p.Address==profile.Base.Address && InCountry(world,p,profile.Country));
        }
    }
}
