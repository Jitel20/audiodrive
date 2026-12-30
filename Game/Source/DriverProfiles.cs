using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Text.Json;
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
        public List<RentalBase> Rentals {get;set;}
        public TransitRun TransitJob {get;set;}
        public List<long> FinishedLines {get;set;}
        public bool Started {get;set;}
        public Dictionary<string,CountryRecord> Countries {get;set;}
        public Dictionary<string,CitizenshipExamRecord> CitizenshipExams {get;set;}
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
        public Dictionary<string,TaxiAccount> GovApps {get;set;}
        public FoodOrder FoodOrder {get;set;}
        public List<PhoneLetter> Mailbox {get;set;}
        public long Experience {get;set;}
        public decimal SkillExperienceRemainder {get;set;}
        public DriverNeeds Needs {get;set;}
        internal DriverNeeds CurrentNeeds { get { return Needs??(Needs=new DriverNeeds()); } }
        public ParkedVehicle VehiclePosition {get;set;}
        public DriverProfile() {
            InventoryCapacity=StorageCapacity=10;
            CitizenshipExams=new Dictionary<string,CitizenshipExamRecord>(StringComparer.OrdinalIgnoreCase);
            Inventory=new List<InventoryItem>(); Storage=new List<InventoryItem>(); Rentals=new List<RentalBase>();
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
        internal DriverProfile Active {
            get {
                foreach(var driver in Drivers) if(driver.Id==ActiveId) return driver;
                return null;
            }
        }
        internal DriverProfile[] ActiveFirst() {
            return Drivers.OrderByDescending(p=>p.Id==ActiveId).ToArray();
        }
        internal void RemoveDriver(DriverProfile driver,string root) {
            int index=Drivers.IndexOf(driver);
            if(index<0) return;
            string previous=ActiveId;
            Drivers.RemoveAt(index);
            if(previous==driver.Id) ActiveId=Drivers.Count==0 ? null : Drivers[0].Id;
            try { Save(root); }
            catch { Drivers.Insert(index,driver); ActiveId=previous; throw; }
        }
        internal DriverProfile Add(string name,string gender,string country,string surname=null) {
            var profile=new DriverProfile {Id=Guid.NewGuid().ToString("N"),Name=name,Surname=surname,Gender=gender,Country=country,
                PrimaryCitizenship=CountryAccess.Normalize(country),GameTime=GameClock.Stamp(DateTimeOffset.Now)};
            Government.Initialize(profile);
            Drivers.Add(profile); ActiveId=profile.Id;
            return profile;
        }
        internal bool Recovered;
        internal static readonly JsonSerializerOptions SaveFormat=new JsonSerializerOptions {
            IncludeFields=true, IgnoreReadOnlyProperties=true
        };
        internal bool ReplaceDatabase;
        internal static DriverProfiles Load(string root) => ProfileStore.Load(root);
        internal static DriverProfiles ReadLegacy(string root) {
            string path=Path.Combine(root,"Drivers.json");
            Exception failure=null;
            for(int i=0;i<=3;i++) {
                string candidate=i==0 ? path : path+".bak"+i;
                if(!File.Exists(candidate)) continue;
                try {
                    var result=Read(candidate);
                    result.Recovered=i!=0;
                    return result;
                } catch(Exception e) {
                    if(e is OutOfMemoryException || e is NotSupportedException || e is IOException || e is UnauthorizedAccessException) throw;
                    if(failure==null) failure=e;
                }
            }
            if(failure!=null) throw new InvalidDataException("Повреждено сохранение персонажей и нет исправной резервной копии.",failure);
            return new DriverProfiles();
        }
        // Reading a partial document must not silently construct a new empty game.
        sealed class SavedProfiles {
            public int Version {get;set;}
            public string ActiveId {get;set;}
            public List<DriverProfile> Drivers {get;set;}
        }
        static DriverProfiles Read(string path) {
            var saved=JsonSerializer.Deserialize<SavedProfiles>(File.ReadAllBytes(path),SaveFormat);
            var data=saved==null ? null : new DriverProfiles {Version=saved.Version,Drivers=saved.Drivers,ActiveId=saved.ActiveId};
            return Validate(data);
        }
        internal static DriverProfiles Validate(DriverProfiles data) {
            if(data!=null && data.Version>1) throw new NotSupportedException("Сохранение создано в более новой версии игры.");
            if(data==null || data.Version!=1 || data.Drivers==null ||
                data.Drivers.Any(d=>d==null || string.IsNullOrWhiteSpace(d.Id)) ||
                data.Drivers.Select(d=>d.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=data.Drivers.Count ||
                (data.Drivers.Count==0 ? !string.IsNullOrEmpty(data.ActiveId) : data.Active==null)) throw new InvalidDataException("Не удалось прочитать сохранение персонажей.");
            foreach(var driver in data.Drivers) {
                if(driver.InventoryCapacity<=0) driver.InventoryCapacity=10;
                if(driver.StorageCapacity<=0) driver.StorageCapacity=10;
                if(driver.Inventory==null) driver.Inventory=new List<InventoryItem>();
                if(driver.Storage==null) driver.Storage=new List<InventoryItem>();
                if(driver.Rentals==null) driver.Rentals=new List<RentalBase>();
                foreach(var rental in driver.Rentals) if(rental.Storage==null) rental.Storage=new List<InventoryItem>();
                PhoneData.Migrate(driver);
                if(Government.Initialize(driver)) data.PrimaryMigrationPending=true;
                if(string.IsNullOrEmpty(driver.PrimaryCitizenship)) { driver.PrimaryCitizenship=driver.Country; data.PrimaryMigrationPending=true; }
                if(string.Equals(driver.PrimaryCitizenship,"VA",StringComparison.OrdinalIgnoreCase)) { driver.PrimaryCitizenship="IT"; data.PrimaryMigrationPending=true; }
                if(driver.SkillLevels==null) driver.SkillLevels=new Dictionary<string,int>();
                if(driver.LearningHistory==null) driver.LearningHistory=new List<LearningRecord>();
                if(driver.DiscountVisits==null) driver.DiscountVisits=new Dictionary<string,DiscountVisit>();
                if(driver.CitizenshipExams==null) driver.CitizenshipExams=new Dictionary<string,CitizenshipExamRecord>(StringComparer.OrdinalIgnoreCase);
                driver.InventoryCapacity=Math.Max(driver.InventoryCapacity,10+2*Skills.Level(driver,SkillKind.Capacity));
            }
            return data;
        }
        // Between checkpoints only the driver on the trip changes. Explicit saves
        // always capture the full roster, including edits made in the main menu.
        volatile ProfileIndex committed;
        ProfileSnapshot Snapshot(bool tripOnly=false) {
            var prior=tripOnly ? committed : null;
            if(prior!=null && (prior.ActiveId!=ActiveId || prior.Keys.Count!=Drivers.Count)) prior=null;
            var buffers=new byte[Drivers.Count][];
            var ids=new string[Drivers.Count];
            for(int i=0;i<Drivers.Count;i++) {
                var driver=Drivers[i];
                ids[i]=driver.Id;
                if(prior!=null && driver.Id!=ActiveId && prior.Keys.ContainsKey(driver.Id)) continue;
                PruneOffers(driver);
                buffers[i]=JsonSerializer.SerializeToUtf8Bytes(driver,SaveFormat);
            }
            return new ProfileSnapshot(ActiveId,ids,buffers,prior);
        }
        static void PruneOffers(DriverProfile driver) {
            DateTimeOffset now;
            if(!GameClock.TryRead(driver.GameTime,out now)) return;
            foreach(var apps in new[]{driver.TaxiApps,driver.FoodApps,driver.BrandApps,driver.GovApps}) {
                if(apps==null) continue;
                foreach(var app in apps.Values) if(app!=null && app.OfferPools!=null)
                    foreach(var key in app.OfferPools.Where(p=>p.Value==null || p.Value.Slot<OrderPool.Period(now)).Select(p=>p.Key).ToArray())
                        app.OfferPools.Remove(key);
            }
        }
        long sequence,completed;
        internal void Checkpoint(string root) { Write(root,Snapshot(tripOnly:true),System.Threading.Interlocked.Increment(ref sequence)); }
        internal void Save(string root) { Write(root,Snapshot(),System.Threading.Interlocked.Increment(ref sequence)); }
        internal System.Threading.Tasks.Task AutoSave(string root,bool tripOnly=false) {
            long epoch=ProfileStore.Epoch(root);
            var snapshot=Snapshot(tripOnly);
            long id=System.Threading.Interlocked.Increment(ref sequence);
            return System.Threading.Tasks.Task.Run(()=>{
                lock(ProfileStore.Gate) {
                    if(ProfileStore.Epoch(root)==epoch) Write(root,snapshot,id);
                }
            });
        }
        void Write(string root,ProfileSnapshot snapshot,long id) {
            lock(ProfileStore.Gate) {
                if(id<=completed) return;
                committed=ProfileStore.Save(root,snapshot,ReplaceDatabase);
                completed=id;
                ReplaceDatabase=Recovered=PrimaryMigrationPending=false;
            }
        }
        internal static string AskName(IWin32Window owner,string previous="") {
            using(var dialog=new Form {Text=Program.GameName,AccessibleRole=AccessibleRole.Window,Width=460,Height=136,StartPosition=FormStartPosition.CenterParent})
            using(var input=new TextBox {AccessibleName=GameLanguage.Text("Имя персонажа","Character name"),Dock=DockStyle.Top,MaxLength=80,Text=previous}) {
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
        internal static List<Spot> RandomBases(World world,string country,string locality,Random random,int limit=128,
            System.Threading.CancellationToken cancel=default) {
            cancel.ThrowIfCancellationRequested();
            var result=new List<Spot>();
            if(limit<=0) return result;
            string query=locality.Trim();
            bool Matches(string value) => !string.IsNullOrEmpty(value) && value.IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0;
            bool CenterMatches(Spot p) {
                cancel.ThrowIfCancellationRequested();
                return Matches(p.Name) || p.Tags!=null && p.Tags.Any(t=>MapNames.IsName(t.Key) && Matches(t.Value));
            }
            var centers=query=="" ? Array.Empty<Spot>() : world.Localities.Where(CenterMatches).ToArray();
            IEnumerable<Spot> candidates;
            if(world.DiskAddresses==null)
                candidates=RandomSequence.Indices(world.Addresses.Count,random).Select(i=>world.Addresses[i]);
            else if(query=="" || world.AddressSearch==null)
                candidates=world.DiskAddresses.RandomAddresses(random);
            else {
                var indexed=world.AddressSearch.RandomLocality(query,random,cancel);
                var nearby=RandomSequence.Indices(centers.Length,random).SelectMany(i=>
                    world.DiskAddresses.RandomAddresses(random,centers[i].X,centers[i].Y,5000));
                candidates=indexed.Concat(nearby);
            }
            var seen=new HashSet<(double,double,string)>();
            foreach(var point in candidates) {
                cancel.ThrowIfCancellationRequested();
                if(point.Address=="") continue;
                if(query!="" && !(point.Tags!=null && point.Tags.Any(tag=>TextSearchIndex.IsLocality(tag.Key) && Matches(tag.Value)))) {
                    string name=MapLocation.AddressLocality(world,point);
                    if(!Matches(name) && !centers.Any(center=>MapLocation.Distance(center,point.X,point.Y)<=5000 && name==center.Name)) continue;
                }
                if(!InCountry(world,point,country) || !seen.Add((point.X,point.Y,point.Address))) continue;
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
            string country=CountryAccess.At(world,x,y);
            return country==null ? (bool?)null : string.Equals(country,CountryAccess.Normalize(code),StringComparison.OrdinalIgnoreCase);
        }
        internal static Tuple<Road,double> BaseRoad(World world,Spot address,DriverProfile profile,System.Threading.CancellationToken cancel=default) {
            return RoutePlan.StartAt(world,address,(x,y)=>AreaMatches(world,x,y,profile.Country)??true,cancel);
        }
        internal static Spot BaseApproach(World world,Spot address,DriverProfile profile) {
            var road=BaseRoad(world,address,profile);
            if(road==null) return null;
            var start=road.Item1.Back.To;
            return new Spot {X=start.X+Math.Sin(road.Item1.Angle)*road.Item2,Y=start.Y+Math.Cos(road.Item1.Angle)*road.Item2,
                Level=RoadLinks.Level(road.Item1),HasLevel=true,Name=address.Name,Address=address.Address};
        }
        internal static Spot FindBase(World world,DriverProfile profile) {
            var point=world.Location.Point(profile.Base.Latitude,profile.Base.Longitude);
            return world.Around(point.X,point.Y,5,false).FirstOrDefault(p=>
                MapLocation.Distance(p,point.X,point.Y)<5 && p.Address!="" && InCountry(world,p,profile.Country));
        }
    }
    sealed class StartingActivity {
        internal readonly string Name,Description,Benefits;
        readonly SkillKind[] skills;
        readonly bool? food;
        internal readonly bool Lucky;
        StartingActivity(string name,string description,string benefits,SkillKind[] skills,bool? food=null,bool lucky=false) {
            Name=name; Description=description; Benefits=benefits; this.skills=skills; this.food=food; Lucky=lucky;
        }
        internal static readonly StartingActivity[] All={
            new StartingActivity("Таксист","За рулём вы чувствуете себя как дома. Вы привыкли к городскому движению, ежедневному общению с пассажирами и разговорам на самые неожиданные темы. Каждая поездка для вас — маленькая история.","Регистрация в национальном приложении Такси, третий ранг. Общение с пассажирами, уровень 2.",new[]{SkillKind.Passenger},false),
            new StartingActivity("Курьер","Вы привыкли проводить дни в движении. Забрать заказ, найти нужный адрес и доставить его получателю — привычная часть вашей жизни. Вы любите динамичную работу и редко задерживаетесь на одном месте.","Регистрация в национальном приложении Еда, третий уровень репутации. Курьерское мастерство, уровень 2.",new[]{SkillKind.Courier},true),
            new StartingActivity("Студент","Ваша жизнь полна новых открытий, амбиций и планов на будущее. Вы привыкли учиться, совмещать разные занятия и справляться с трудностями студенческой жизни.","Профессиональное развитие и Неприхотливость, уровень 2.",new[]{SkillKind.Professional,SkillKind.Modesty}),
            new StartingActivity("Спортсмен","Спорт давно стал неотъемлемой частью вашей жизни. Регулярные тренировки, дисциплина и стремление к новым достижениям сформировали ваш характер и отношение к окружающему миру.","Выносливость, Неприхотливость и Грузоподъёмность, уровень 2.",new[]{SkillKind.Stamina,SkillKind.Modesty,SkillKind.Capacity}),
            new StartingActivity("Автолюбитель","Автомобиль для вас — гораздо больше, чем средство передвижения. Вы с удовольствием проводите время за рулём, интересуетесь устройством машин и готовы часами обсуждать всё, что связано с автомобилями.","Экономичное вождение и Уход за автомобилем, уровень 2.",new[]{SkillKind.Fuel,SkillKind.CarCare}),
            new StartingActivity("Продавец","Вы знакомы с миром торговли. Ценники, акции, переговоры и покупательские привычки давно стали частью вашей повседневной жизни. Вы знаете, что даже самая обычная покупка порой требует особого подхода.","Торговля и Экономность, уровень 2.",new[]{SkillKind.Trade,SkillKind.Economy}),
            new StartingActivity("Счастливчик","Иногда обстоятельства складываются удивительно удачно. Возможно, вы выиграли в лотерею, получили неожиданное наследство или просто оказались в нужное время в нужном месте. Кто знает, что ещё приготовила вам судьба?","Стартовая сумма денежных средств больше на 50%.",new SkillKind[0],lucky:true)
        };
        internal void Grant(DriverProfile driver,GameCurrencies money) {
            if(driver.StartingMoneyGranted) return;
            foreach(var skill in skills) driver.SkillLevels[skill.ToString()]=2;
            driver.InventoryCapacity=10+2*Skills.Level(driver,SkillKind.Capacity);
            if(food.HasValue) {
                string country=CountryAccess.Normalize(driver.PrimaryCitizenship);
                var accounts=PhoneData.Apps(driver,food.Value);
                accounts[country]=new TaxiAccount {Registered=true,Reputation=food.Value ? FoodRank.For(FoodCategory.Cafe).Threshold : TaxiRank.For(TaxiTariff.Comfort).Threshold};
            }
            money.GrantStartingMoney(driver,Lucky);
        }
        internal string Display() {
            if(GameLanguage.Code!=GameLanguage.English) return Name+". "+Description+" Стартовые преимущества. "+Benefits;
            return Name switch {
                "Таксист"=>"Taxi driver. You feel at home behind the wheel, used to city traffic and conversations with passengers on unexpected topics. Every ride is a little story. Starting benefits. Registered in the national Taxi app at rank three. Passenger communication, level 2.",
                "Курьер"=>"Courier. You spend your days on the move, collecting orders, finding addresses and delivering them. You enjoy a dynamic job. Starting benefits. Registered in the national Food app at reputation level three. Courier skills, level 2.",
                "Студент"=>"Student. Your life is full of discoveries, ambitions and plans. You are used to learning, balancing activities and handling the challenges of student life. Starting benefits. Professional development and low maintenance, level 2.",
                "Спортсмен"=>"Athlete. Regular training, discipline and the pursuit of new achievements shape your outlook. Starting benefits. Stamina, low maintenance and carrying capacity, level 2.",
                "Автолюбитель"=>"Car enthusiast. Cars mean more to you than transport. You enjoy driving, learning how vehicles work and talking about cars. Starting benefits. Fuel-efficient driving and car care, level 2.",
                "Продавец"=>"Salesperson. Prices, promotions, negotiations and shopping habits are part of your daily life. Even an ordinary purchase can require a special approach. Starting benefits. Trading and economy, level 2.",
                "Счастливчик"=>"Lucky person. Sometimes circumstances turn out surprisingly well. Perhaps you won a lottery, inherited money or were simply in the right place at the right time. Who knows what comes next? Starting benefits. 50% more starting money.",
                _=>Name+". "+Description+" "+Benefits
            };
        }
        public override string ToString() { return Name; }
    }
    sealed class DriverCreationScreen : Form {
        static readonly string[] Genders={"Мужской","Женский"};
        readonly TextBox givenName=new TextBox {MaxLength=80};
        readonly TextBox surname=new TextBox {MaxLength=80};
        readonly ListBox gender=new MenuListBox {IntegralHeight=false,Height=48};
        readonly ListBox country=new MenuListBox {IntegralHeight=false,Height=112};
        readonly ListBox activity=new MenuListBox {IntegralHeight=false,Height=150};

        internal DriverCreationScreen(string[] countries) {
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window;
            ClientSize=new Size(760,470);
            StartPosition=FormStartPosition.CenterParent;
            var fields=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=2,RowCount=6};
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            gender.Items.AddRange(Genders);
            country.Items.AddRange(countries);
            AddField(fields,"Имя",givenName,0);
            AddField(fields,"Фамилия",surname,1);
            AddField(fields,"Пол",gender,2);
            AddField(fields,"Гражданство",country,3);
            activity.Items.AddRange(StartingActivity.All.Select(item=>item.Display()).ToArray());
            AddField(fields,"Вид деятельности",activity,4);
            var create=MapManager.ButtonFor("Создать персонажа");
            var cancel=MapManager.ButtonFor("Отмена");
            create.TabIndex=0; cancel.TabIndex=1;
            cancel.DialogResult=DialogResult.Cancel;
            var buttons=MapManager.Buttons(create,cancel);
            buttons.TabIndex=5;
            fields.Controls.Add(buttons,0,5);
            fields.SetColumnSpan(buttons,2);
            Controls.Add(fields);
            AcceptButton=create; CancelButton=cancel;
            create.Click+=(s,e)=>{
                Control missing=null;
                if(string.IsNullOrWhiteSpace(givenName.Text)) missing=givenName;
                else if(string.IsNullOrWhiteSpace(surname.Text)) missing=surname;
                else if(gender.SelectedIndex<0) missing=gender;
                else if(country.SelectedIndex<0) missing=country;
                else if(activity.SelectedIndex<0) missing=activity;
                if(missing==null) DialogResult=DialogResult.OK;
                else {
                    MessageBox.Show(this,GameLanguage.Text($"Заполните поле «{missing.AccessibleName}».",
                        $"Enter a value for {missing.AccessibleName}."),Text);
                    missing.Focus();
                }
            };
            Shown+=(s,e)=>givenName.Focus();
        }
        static void AddField(TableLayoutPanel fields,string label,Control control,int index) {
            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fields.Controls.Add(new Label {Text=InterfaceText.Translate(label),AutoSize=true,Anchor=AnchorStyles.Left,TabStop=false},0,index);
            control.AccessibleName=InterfaceText.Translate(label);
            control.TabIndex=index;
            control.Dock=DockStyle.Fill;
            fields.Controls.Add(control,1,index);
        }
        internal static DriverProfile Create(IWin32Window owner,DriverProfiles profiles,KeyValuePair<string,string>[] countries,GameCurrencies money) {
            using(var dialog=new DriverCreationScreen(countries.Select(pair=>pair.Value).ToArray())) {
                if(dialog.ShowDialog(owner)!=DialogResult.OK) return null;
                var driver=profiles.Add(dialog.givenName.Text.Trim(),Genders[dialog.gender.SelectedIndex],
                    countries[dialog.country.SelectedIndex].Key,dialog.surname.Text.Trim());
                StartingActivity.All[dialog.activity.SelectedIndex].Grant(driver,money);
                return driver;
            }
        }
    }
}
