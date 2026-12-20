using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace AudioDrive {
    sealed class DriverProfile {
        public string Id {get;set;}
        public string Name {get;set;}
        public string Surname {get;set;}
        internal string FullName { get { return string.IsNullOrWhiteSpace(Surname) ? Name : Name+" "+Surname; } }
        public string Gender {get;set;}
        public string Country {get;set;}
        public string PrimaryCitizenship {get;set;}
        public string LibraryNumber {get;set;}
        public string EducationNumber {get;set;}
        public Dictionary<string,int> SkillLevels {get;set;}
        public List<LearningRecord> LearningHistory {get;set;}
        public Dictionary<string,DiscountVisit> DiscountVisits {get;set;}
        public DriverBase Base {get;set;}
        public bool Started {get;set;}
        public Dictionary<string,CountryRecord> Countries {get;set;}
        public bool StartingMoneyGranted {get;set;}
        public Dictionary<string,string> Wallet {get;set;}
        public string GameTime {get;set;}
        public string AlarmTime {get;set;}
        public int InventoryCapacity {get;set;}
        public int StorageCapacity {get;set;}
        public List<InventoryItem> Inventory {get;set;}
        public List<InventoryItem> Storage {get;set;}
        public bool TaxiRegistered {get;set;}
        public TaxiOrder TaxiOrder {get;set;}
        public long TaxiReputation {get;set;}
        public Dictionary<string,TaxiAccount> TaxiApps {get;set;}
        public Dictionary<string,TaxiAccount> FoodApps {get;set;}
        public Dictionary<string,TaxiAccount> BrandApps {get;set;}
        public FoodOrder FoodOrder {get;set;}
        public List<PhoneLetter> Mailbox {get;set;}
        public long Experience {get;set;}
        public decimal SkillExperienceRemainder {get;set;}
        public DriverNeeds Needs {get;set;}
        internal DriverNeeds CurrentNeeds { get { return Needs??(Needs=new DriverNeeds()); } }
        public ParkedVehicle VehiclePosition {get;set;}
        public DriverProfile() {
            InventoryCapacity=StorageCapacity=10;
            Inventory=new List<InventoryItem>(); Storage=new List<InventoryItem>();
            TaxiApps=new Dictionary<string,TaxiAccount>(StringComparer.OrdinalIgnoreCase);
            BrandApps=new Dictionary<string,TaxiAccount>(StringComparer.Ordinal);
            FoodApps=new Dictionary<string,TaxiAccount>(StringComparer.OrdinalIgnoreCase);
            Mailbox=new List<PhoneLetter>();
            SkillLevels=new Dictionary<string,int>(); LearningHistory=new List<LearningRecord>(); DiscountVisits=new Dictionary<string,DiscountVisit>();
        }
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
        internal bool PrimaryMigrationPending;
        public DriverProfiles() { Version=1; Drivers=new List<DriverProfile>(); }
        internal DriverProfile Active { get { return Drivers.FirstOrDefault(p=>p.Id==ActiveId); } }
        internal DriverProfile Add(string name,string gender,string country,string surname=null) {
            var profile=new DriverProfile {Id=Guid.NewGuid().ToString("N"),Name=name,Surname=surname,Gender=gender,Country=country,
                PrimaryCitizenship=CountryAccess.Normalize(country),GameTime=GameClock.Stamp(DateTimeOffset.Now)};
            Drivers.Add(profile); ActiveId=profile.Id;
            return profile;
        }
        internal static DriverProfiles Load(string root) {
            string path=Path.Combine(root,"Drivers.json");
            if(!File.Exists(path)) return new DriverProfiles();
            var data=new JavaScriptSerializer().Deserialize<DriverProfiles>(File.ReadAllText(path));
            if(data==null || data.Version!=1 || data.Drivers==null) throw new InvalidDataException("Не удалось прочитать сохранение персонажей.");
            foreach(var driver in data.Drivers) {
                if(driver.InventoryCapacity<=0) driver.InventoryCapacity=10;
                if(driver.StorageCapacity<=0) driver.StorageCapacity=10;
                if(driver.Inventory==null) driver.Inventory=new List<InventoryItem>();
                if(driver.Storage==null) driver.Storage=new List<InventoryItem>();
                PhoneData.Migrate(driver);
                if(string.IsNullOrEmpty(driver.PrimaryCitizenship)) { driver.PrimaryCitizenship=driver.Country; data.PrimaryMigrationPending=true; }
                if(driver.SkillLevels==null) driver.SkillLevels=new Dictionary<string,int>();
                if(driver.LearningHistory==null) driver.LearningHistory=new List<LearningRecord>();
                if(driver.DiscountVisits==null) driver.DiscountVisits=new Dictionary<string,DiscountVisit>();
                driver.InventoryCapacity=Math.Max(driver.InventoryCapacity,10+2*Skills.Level(driver,SkillKind.Capacity));
            }
            return data;
        }
        internal void Save(string root) {
            string path=Path.Combine(root,"Drivers.json");
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllText(temp,new JavaScriptSerializer().Serialize(this));
                if(File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
                PrimaryMigrationPending=false;
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }
        internal static string AskName(IWin32Window owner,string previous="") {
            using(var dialog=new Form {Text="Аудиодороги",Width=460,Height=136,StartPosition=FormStartPosition.CenterParent})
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
        internal static List<Spot> RandomBases(World world,string country,string locality,Random random,int limit=128) {
            string query=locality.Trim();
            Func<string,bool> matches=value=>value.IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0;
            var centers=query=="" ? new Spot[0] : world.Localities.Where(p=>matches(p.Name) ||
                p.Tags!=null && p.Tags.Any(t=>MapNames.IsName(t.Key) && matches(t.Value))).ToArray();
            IEnumerable<Spot> candidates;
            if(world.DiskAddresses==null) candidates=world.Addresses.OrderBy(p=>random.Next());
            else if(query=="") candidates=world.DiskAddresses.RandomAddresses(random);
            else {
                var indexed=world.AddressSearch==null ? Enumerable.Empty<Spot>() :
                    world.AddressSearch.RandomCandidates(RoutePlan.Words(query),random,8192);
                var nearby=centers.OrderBy(p=>random.Next()).SelectMany(p=>world.DiskAddresses.RandomAddresses(random,p.X,p.Y,5000));
                candidates=indexed.Concat(nearby);
                // A missing search index is unusual; preserve the ability to search a map without it.
                if(world.AddressSearch==null && centers.Length==0) candidates=world.DiskAddresses.RandomAddresses(random);
            }
            var result=new List<Spot>();
            var seen=new HashSet<Tuple<double,double,string>>();
            foreach(var point in candidates) {
                if(point.Address=="") continue;
                if(query!="" && !(point.Tags!=null && point.Tags.Any(tag=>
                    (tag.Key=="addr:city" || tag.Key=="addr:town" || tag.Key=="addr:village" || tag.Key=="addr:hamlet" ||
                    tag.Key.StartsWith("addr:city:") || tag.Key.StartsWith("addr:town:") || tag.Key.StartsWith("addr:village:") ||
                    tag.Key.StartsWith("addr:hamlet:")) && matches(tag.Value)))) {
                    string name=MapLocation.AddressLocality(world,point);
                    if(!matches(name) && !centers.Any(center=>MapLocation.Distance(center,point.X,point.Y)<=5000 && name==center.Name)) continue;
                }
                if(!InCountry(world,point,country) || !seen.Add(Tuple.Create(point.X,point.Y,point.Address))) continue;
                result.Add(point);
                if(result.Count>=limit) break;
            }
            return result;
        }
        internal static bool InCountry(World world,Spot point,string code) {
            return AreaMatches(world,point.X,point.Y,code) ??
                string.Equals(CountryAccess.Normalize(MapLocation.Tag(point.Tags,"addr:country")),CountryAccess.Normalize(code),StringComparison.OrdinalIgnoreCase);
        }
        static bool? AreaMatches(World world,double x,double y,string code) {
            int level=int.MaxValue;
            bool matches=false;
            foreach(var area in world.AreasAt(x,y)) {
                if(area.Level>level || area.CountryCode=="") continue;
                if(area.Level<level) { level=area.Level; matches=false; }
                matches|=string.Equals(CountryAccess.Normalize(area.CountryCode),CountryAccess.Normalize(code),StringComparison.OrdinalIgnoreCase);
            }
            return level==int.MaxValue ? (bool?)null : matches;
        }
        internal static Tuple<Road,double> BaseRoad(World world,Spot address,DriverProfile profile) {
            return RoutePlan.StartAt(world,address,(x,y)=>AreaMatches(world,x,y,profile.Country)??true);
        }
        internal static Spot FindBase(World world,DriverProfile profile) {
            var point=world.Location.Point(profile.Base.Latitude,profile.Base.Longitude);
            return world.Around(point.X,point.Y,5,false).FirstOrDefault(p=>
                MapLocation.Distance(p,point.X,point.Y)<5 && p.Address!="" && InCountry(world,p,profile.Country));
        }
    }
    sealed class DriverCreationScreen : Form {
        static readonly string[] Genders={"Мужской","Женский"};
        readonly TextBox givenName=new TextBox {MaxLength=80};
        readonly TextBox surname=new TextBox {MaxLength=80};
        readonly ComboBox gender=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList};
        readonly ComboBox country=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList};

        internal DriverCreationScreen(string[] countries) {
            Text="Аудиодороги";
            ClientSize=new Size(520,260);
            StartPosition=FormStartPosition.CenterParent;
            var fields=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=2,RowCount=5};
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            gender.Items.AddRange(Genders);
            country.Items.AddRange(countries);
            AddField(fields,"Имя",givenName,0);
            AddField(fields,"Фамилия",surname,1);
            AddField(fields,"Пол",gender,2);
            AddField(fields,"Гражданство",country,3);
            var create=MapManager.ButtonFor("Создать персонажа");
            var cancel=MapManager.ButtonFor("Отмена");
            create.TabIndex=0; cancel.TabIndex=1;
            cancel.DialogResult=DialogResult.Cancel;
            var buttons=MapManager.Buttons(create,cancel);
            buttons.TabIndex=4;
            fields.Controls.Add(buttons,0,4);
            fields.SetColumnSpan(buttons,2);
            Controls.Add(fields);
            AcceptButton=create; CancelButton=cancel;
            create.Click+=(s,e)=>{
                Control missing=null;
                if(string.IsNullOrWhiteSpace(givenName.Text)) missing=givenName;
                else if(string.IsNullOrWhiteSpace(surname.Text)) missing=surname;
                else if(gender.SelectedIndex<0) missing=gender;
                else if(country.SelectedIndex<0) missing=country;
                if(missing==null) DialogResult=DialogResult.OK;
                else {
                    MessageBox.Show(this,"Заполните поле «"+missing.AccessibleName+"».",Text);
                    missing.Focus();
                }
            };
            Shown+=(s,e)=>givenName.Focus();
        }
        static void AddField(TableLayoutPanel fields,string label,Control control,int index) {
            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fields.Controls.Add(new Label {Text=label,AutoSize=true,Anchor=AnchorStyles.Left,TabStop=false},0,index);
            control.AccessibleName=label;
            control.TabIndex=index;
            control.Dock=DockStyle.Fill;
            fields.Controls.Add(control,1,index);
        }
        internal static DriverProfile Create(IWin32Window owner,DriverProfiles profiles,KeyValuePair<string,string>[] countries) {
            using(var dialog=new DriverCreationScreen(countries.Select(pair=>pair.Value).ToArray())) {
                if(dialog.ShowDialog(owner)!=DialogResult.OK) return null;
                return profiles.Add(dialog.givenName.Text.Trim(),Genders[dialog.gender.SelectedIndex],
                    countries[dialog.country.SelectedIndex].Key,dialog.surname.Text.Trim());
            }
        }
    }
}
