using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AudioDrive {
    static class Program {
        [STAThread] static void Main(string[] args) {
            int parentId;
            if(args.Length==3 && args[0]=="--apply-update" && int.TryParse(args[1],out parentId)) {
                Updates.Worker(parentId,args[2]);
                return;
            }
            string location=System.IO.Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).ToUpperInvariant();
            using(var hash=System.Security.Cryptography.SHA256.Create())
            using(var instance=new Mutex(false,@"Local\AudioDrive-"+BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(location))))) {
                try { if(!instance.WaitOne(0)) { MessageBox.Show("Игра уже запущена из этой папки.","Аудиодороги"); return; } }
                catch(AbandonedMutexException) {}
                try { RunGame(); } finally { instance.ReleaseMutex(); }
            }
        }
        static void RunGame() {
            Updates.CleanLegacyFiles(AppDomain.CurrentDomain.BaseDirectory);
            AudioArchive.CleanLegacy(AppDomain.CurrentDomain.BaseDirectory);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new GameWindow());
        }
    }

    sealed partial class GameWindow : Form,IMenuSound,IMessageFilter {
        readonly AccessKey accessKey=new AccessKey();
        bool administratorMode { get { return accessKey.Enabled; } }
        const string HelpText="В меню используйте стрелки вверх и вниз, Enter для выбора и Escape для возврата. F1 озвучивает сводку горячих клавиш в поездке. Ctrl+F1 открывает полную справку. Tab открывает меню поездки. E запускает или глушит двигатель после остановки. J включает и выключает стеклоочистители. Shift+W открывает и закрывает окна. В поездке W — газ, S — тормоз, A — влево, D — вправо. Пробел — ручной тормоз. Одно нажатие A или D перестраивает в соседнюю полосу. При перестроении звучит сигнал и озвучивается номер полосы, считая слева. Стрелки влево и вправо выбирают съезд из подходящей полосы. Из крайней полосы A или D позволяет съехать на доступную обочину при скорости до 20 км/ч. Короткий сигнал со стороны манёвра предупреждает о крае дороги или встречной полосе. Перестроение доступно только в полосы по вашему направлению. На заднем ходу можно сместиться на доступную попутную полосу, если она указана на карте. F3 назовёт выбранную ветку. Нисходящий тон в сторону изгиба предупреждает о слишком высокой скорости. R меняет передачу после остановки, Shift+U разворачивает. F2 — скорость и ограничение, F3 — развилка, Shift+F3 — перекрёсток с именованной дорогой, F4 — состояние дороги и полосы, F5 — ориентиры, F6 — статус автомобиля, F — уровень топлива, Q — голод, жажда и бодрость, C — денежные средства, F11 — взаимодействовать с точкой в радиусе 50 метров, B — ремень безопасности, H — клаксон, F7 — повтор. F8 — подсказка маршрута, K — включить или выключить круиз, Page Up и Page Down — изменить его скорость на 5 километров в час, F9 — ближайший светофор, знак или переезд по ходу движения, F10 — перестроить маршрут, L — местоположение без координат, Shift+L — полный отчёт по карте. T — игровое время и дата. Знак равенства ускоряет время, минус замедляет, 0 возвращает обычную скорость. Ctrl+M открывает ориентиры, Ctrl+N — навигатор, Ctrl+T — телефон. Ctrl+Shift+T — теги текущей дороги. I — инвентарь, U — статус аксессуаров, Ctrl+U — аксессуары. Тормоз отключает круиз. P включает или выключает автопилот при построенном маршруте. Нажатие клавиши вождения возвращает ручное управление. Меню поездки и переход в другое окно ставят движение на паузу.";
        readonly DriveField driving=new DriveField { AccessibleName="Поездка",Dock=DockStyle.Fill };
        readonly CheckBox guides=new CheckBox { Text="Автоматические подсказки",Checked=true,AutoSize=true };
        readonly CheckBox audio=new CheckBox { Text="Звуковые эффекты",Checked=true,AutoSize=true };
        readonly System.Windows.Forms.Timer audioMonitor=new System.Windows.Forms.Timer {Interval=500};
        int deviceMisses;
        void MonitorSound() {
            if(sound.DeviceReady) {
                if(deviceMisses>=4) SpeakStatus("Звук восстановлен.",SpeechGroup.Requested);
                deviceMisses=0;
            } else if(++deviceMisses==4 && audio.Checked)
                SpeakStatus("Звуковое устройство недоступно. Важные предупреждения будут передаваться речью.",SpeechGroup.Requested);
            if(paused && trip!=null) {
                string notice=sound.Radio.TakeNotice();
                if(notice!=null) SpeakStatus(notice,SpeechGroup.Requested);
            }
        }
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer { Interval=30 };
        readonly Stopwatch clock=new Stopwatch();
        readonly HashSet<Keys> held=new HashSet<Keys>();
        readonly HashSet<Spot> discovered=new HashSet<Spot>();
        readonly HashSet<Tuple<double,double,string>> discoveredAddresses=new HashSet<Tuple<double,double,string>>();
        readonly LandmarkSettings landmarkSettings;
        readonly string landmarkPath;
        readonly Speech speech;
        readonly SapiInterruption sapiInterruption;
        readonly SpeechSettings speechSettings;
        readonly string speechSettingsPath;
        readonly DrivingSound sound=new DrivingSound();
        EnvironmentDirector environment=new EnvironmentDirector();
        SpeedWarnings speedWarnings=new SpeedWarnings();
        bool environmentEnabled=true;
        double environmentClock;
        double acousticTravel;
        Road acousticRoad;
        RoadAcoustics roadAcoustics;
        readonly string root=AppDomain.CurrentDomain.BaseDirectory;

        Drive car;
        World world;
        Road lastNotice;
        bool paused=true,busy,atEnd,started,edgeNotice,routeNotice,forkNotice,barrierNotice,specialStopNotice;
        double sceneClock;
        int lastGuidedTurn=-1;
        readonly Queue<int> steeringCommands=new Queue<int>(),turnCommands=new Queue<int>();
        JourneyAnnouncements journey;
        int curveNotice;
        double curveQuiet,warningCueDelay;
        Cue? pendingSpeedCue;
        string lastMessage="";
        string pendingExitNotice;
        World installedWorld;
        string[] installedVersions=new string[0];

        readonly ListBox home=new MenuListBox { Dock=DockStyle.Fill,AccessibleName="Главное меню" };
        readonly MenuListBox startupStatus=new MenuListBox { Dock=DockStyle.Top,Height=30,IntegralHeight=false };
        TripScreen trip;
        bool trainingTrip,starting=true;
        TrainingJourney trainingJourney;
        DriverProfiles tripProfiles;
        GameCurrencies money;
        DriverProfile sessionWallet;
        GameClock tripTime;
        readonly TripLoop simulation;
        string tripCountry;
        double countryClock;
        IWin32Window ActiveScreen { get { return transitForm!=null ? (IWin32Window)transitForm : trip==null ? (IWin32Window)this : trip; } }
        public GameWindow() {
            landmarkPath=Path.Combine(root,"LandmarkSettings.ini");
            landmarkSettings=LandmarkSettings.Load(landmarkPath);
            speechSettingsPath=Path.Combine(root,"SpeechSettings.ini");
            speechSettings=SpeechSettings.Load(speechSettingsPath);
            Realism.IgnoreClosures=speechSettings.IgnoreClosures;
            MapNames.LocalNames=speechSettings.LocalMapNames;
            sound.MusicVolume=speechSettings.MenuMusicVolume/100f;
            sound.Radio.Volume=speechSettings.RadioVolume/100f;
            sound.Radio.HideWeakStations=speechSettings.HideWeakRadioStations;
            sound.Volume=speechSettings.EffectsVolume/100f;
            speech=new Speech(speechSettings);
            sapiInterruption=new SapiInterruption(speech.Quiet);
            Application.AddMessageFilter(this);
            Text="Аудиодороги";
            Size=new Size(690,390); Font=new Font("Segoe UI",10);
            Controls.Add(home);
            startupStatus.Items.Add("Проверка обновлений…");
            startupStatus.SelectedIndex=0;
            Controls.Add(startupStatus);
            home.Hide();
            ActiveControl=startupStatus;
            UpdateHome();
            MenuFeedback.Bind(home,this);
            Shown+=async (s,e)=>{
                await Task.Run(()=>GameData.RemoveLegacyIndexes(root));
                await Task.Yield();
                await CheckUpdates(false);
                if(IsDisposed || Disposing) return;
                starting=false;
                startupStatus.Hide();
                home.Show();
                home.Focus();
                sound.MenuMusic=true;
                try { CountryAccess.Load(Path.Combine(root,"CountryAccess.tsv")); }
                catch(Exception error) { SpeakStatus("Не удалось прочитать таблицу соглашений. "+error.Message); }
                try { ReadDriverProfiles(); }
                catch(Exception error) { SpeakStatus("Не удалось загрузить данные персонажей. "+error.Message); }
                try { MapManager.Migrate(root); }
                catch(IOException error) { SpeakStatus("Не удалось перенести карты в Maps. "+error.Message); }
                catch(UnauthorizedAccessException error) { SpeakStatus("Не удалось перенести карты в Maps. "+error.Message); }
            };
            home.DoubleClick+=async (s,e)=>await SelectHome();
            simulation=new TripLoop(Step,SlowTimeIfNeeded);
            timer.Tick+=(s,e)=>Tick();
            audioMonitor.Tick+=(s,e)=>MonitorSound(); audioMonitor.Start();
            FormClosed+=(s,e)=>{ Application.RemoveMessageFilter(this); timer.Stop(); audioMonitor.Dispose(); sapiInterruption.Dispose(); sound.Dispose(); speech.Dispose(); driving.Dispose(); };
            audio.CheckedChanged+=(s,e)=>sound.Muted=!audio.Checked;
        }
        public void MenuMoved() { sound.Play(Cue.MenuMove); }
        void UpdateHome() {
            int index=Math.Max(0,home.SelectedIndex);
            home.Items.Clear();
            home.Items.AddRange(new object[] {"Начать поездку","Справка и обучение","Управление картами","Настройки","Журнал изменений","Персонажи","Связаться с разработчиком","Выход"});
            home.SelectedIndex=index;
        }
        bool IMessageFilter.PreFilterMessage(ref Message message) {
            if(message.Msg!=0x100 || message.WParam.ToInt64()!=(int)Keys.A ||
                ModifierKeys!=(Keys.Control|Keys.Shift)) return false;
            if((message.LParam.ToInt64()&(1L<<30))==0) {
                if(accessKey.Toggle(root)) SpeakStatus(administratorMode ? "Расширенный доступ включён." : "Расширенный доступ выключен.",SpeechGroup.Requested);
            }
            return true;
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(starting && (key==Keys.Enter || key==Keys.F1)) return true;
            if(key==Keys.Enter) { SelectHomeShortcut(); return true; }
            if(key==Keys.F1) { ShowHelp(); return true; }
            if(key==Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref message,key);
        }
        async void SelectHomeShortcut() { await SelectHome(); }
        async Task SelectHome() {
            if(starting || busy) return;
            sound.Play(Cue.Menu);
            switch(home.SelectedIndex) {
                case 0: await ChooseDriveMode(); break;
                case 1: await ShowHelpAndTraining(); break;
                case 2: ManageMaps(); break;
                case 3: ShowSettings(); break;
                case 4: ShowChangeLog(); break;
                case 5: await ShowDrivers(); break;
                case 6: ContactDeveloper(); break;
                case 7: Close(); break;
            }
        }
        void ContactDeveloper() {
            int choice;
            while((choice=ChoiceScreen.Choose(this,"Связаться с разработчиком","Написать письмо на электронную почту","Telegram разработчика @Jitel20","Назад"))>=0 && choice<2) {
                try { Process.Start(new ProcessStartInfo(choice==0 ? "mailto:jjitel20@gmail.com" : "https://t.me/Jitel20") {UseShellExecute=true}); }
                catch(Exception error) { SpeakStatus("Не удалось открыть ссылку. "+error.Message,SpeechGroup.Requested); }
            }
        }
        bool checkingUpdates,updateStarted;
        async Task CheckUpdates(bool manual) {
            if(checkingUpdates) {
                if(manual) MessageBox.Show(ActiveScreen,"Проверка обновлений уже выполняется.","Аудиодороги");
                return;
            }
            checkingUpdates=true;
            bool accepted=false;
            try {
                string repository=Updates.Repository(root);
                if(repository==null) {
                    if(manual) MessageBox.Show(ActiveScreen,"Источник обновлений GitHub ещё не настроен.","Аудиодороги");
                    return;
                }
                var release=await Task.Run(()=>Updates.Check(repository));
                if(IsDisposed || Disposing || busy) return;
                if(release==null) {
                    if(manual) MessageBox.Show(ActiveScreen,"Установлена актуальная версия.","Аудиодороги");
                    return;
                }
                sound.SuppressMenuMusic=true;
                sound.Play(Cue.UpdateFound);
                if(!UpdateOffer.Confirm(ActiveScreen,release,trip!=null)) return;
                accepted=true;
                SetBusy(true);
                try {
                    if(trip!=null) SaveTripTime();
                    string stage=UpdateProgress.Run(ActiveScreen,root,release,
                        message=>SpeakStatus(message,SpeechGroup.Requested));
                    Updates.StartWorker(root,stage);
                    updateStarted=true;
                } finally { if(!IsDisposed) SetBusy(false); }
                if(trip!=null) trip.Close();
                Close();
            } catch(Exception error) {
                if((manual || accepted) && !IsDisposed) MessageBox.Show(ActiveScreen,"Не удалось обновить игру. "+error.Message,"Аудиодороги");
            } finally {
                sound.SuppressMenuMusic=false;
                checkingUpdates=false;
            }
        }
        async Task ShowHelpAndTraining() {
            int selected=0;
            while(!IsDisposed) {
                selected=ChoiceScreen.ChooseAt(this,"Справка и обучение",selected,"Справка","Горячие клавиши",
                    "Учебная карта","Изучить звуки игры","Изучить клавиши управления","Назад");
                if(selected<0 || selected==5) return;
                if(selected==0) ShowHelp();
                if(selected==1) SpeakStatus(HotkeySummary,SpeechGroup.Requested);
                if(selected==2 && await OpenTraining() && OpenTrip(training:true)) return;
                if(selected==3) ShowGameSounds();
                if(selected==4) using(var lesson=new KeyboardLesson(message=>speech.Say(SpeechGroup.Requested,message,true)))
                    GameSoundLesson.ShowQuiet(lesson,this,sound);
            }
        }
        void ShowGameSounds() {
            if(!WarningAudioAvailable) {
                MessageBox.Show(this,"Включите звуковые эффекты и установите громкость выше нуля в настройках.","Аудиодороги");
                return;
            }
            GameSoundLesson.Show(this,sound);
        }
        DriverProfiles ReadDriverProfiles() {
            if(money==null) money=GameCurrencies.Load(root);
            var profiles=DriverProfiles.Load(root);
            if(profiles.Recovered) ShowResult("Основное сохранение недоступно. Загружена резервная копия. Последние изменения могли не сохраниться.");
            bool changed=profiles.PrimaryMigrationPending;
            foreach(var driver in profiles.Drivers) {
                changed|=money.GrantStartingMoney(driver);
                if(string.IsNullOrEmpty(driver.GameTime)) { driver.GameTime=GameClock.Stamp(DateTimeOffset.Now); changed=true; }
            }
            if(changed) profiles.Save(root);
            return profiles;
        }
        async Task ChooseDriveMode() {
            try {
                var profiles=ReadDriverProfiles();
                var driver=profiles.Active;
                if(driver==null) { await StartInstalledTrip(); return; }
                int choice=ChoiceScreen.Choose(this,"Начать поездку",(driver.TransitJob!=null?"Продолжить рейс за ":"Играть за ")+driver.FullName,"Свободная поездка без персонажа","Назад");
                if(choice==0) await StartInstalledTrip(profiles);
                if(choice==1) await StartInstalledTrip();
            } catch(Exception error) { SpeakStatus("Не удалось открыть персонажей. "+error.Message); }
        }
        async Task ShowDrivers() {
            try {
                var profiles=ReadDriverProfiles();
                var countries=MapManager.CatalogLines(root,"Countries.tsv").Select(line=>line.Split('\t'))
                    .Where(row=>row.Length>=2).ToDictionary(row=>row[0],row=>row[1],StringComparer.OrdinalIgnoreCase);
                var ordered=countries.OrderBy(country=>country.Value).ToArray();
                while(!IsDisposed) {
                    var orderedDrivers=profiles.ActiveFirst();
                    var entries=orderedDrivers.Select(p=>p.FullName+(p.Id==profiles.ActiveId ? ", активный персонаж" : "")+
                        (p.Base==null ? ", база не выбрана" : ", база: "+p.Base.Address)).ToArray();
                    int choice=ChoiceScreen.Choose(this,"Персонажи",entries.Concat(new[]{"Создать персонажа","Назад"}).ToArray());
                    if(choice<0 || choice>entries.Length) return;
                    if(choice==entries.Length) {
                        var created=DriverCreationScreen.Create(this,profiles,ordered,money);
                        if(created==null) continue;
                        money.GrantStartingMoney(created);
                        profiles.Save(root);
                        await StartInstalledTrip(profiles);
                        if(trip!=null) return;
                        continue;
                    }
                    var driver=orderedDrivers[choice];
                    int action=ChoiceScreen.Choose(this,entries[choice],"Выбрать персонажа","Карточка персонажа","Изменить имя","Настроить базу","Страны и разрешения","Навыки","Удалить персонажа","Назад");
                    if(action==6) {
                        if(ChoiceScreen.Choose(this,"Удалить персонажа "+driver.FullName+"? Его прогресс, имущество и заказы будут удалены.","Отмена","Удалить персонажа")==1) {
                            profiles.RemoveDriver(driver,root);
                            ShowResult("Персонаж "+driver.FullName+" удалён."+(profiles.Active==null ? "" : " Активный персонаж — "+profiles.Active.FullName+"."));
                        }
                        continue;
                    }
                    if(action==5) ShowSkills(driver,this);
                    if(action==4) ShowCountryAccess(profiles,driver,ordered);
                    if(action==0 || action==3) {
                        profiles.ActiveId=driver.Id;
                        profiles.Save(root);
                        if(action==3 || driver.Base==null) await StartInstalledTrip(profiles,true);
                        else return;
                    }
                    if(action==1) {
                        string country;
                        if(!countries.TryGetValue(driver.PrimaryCitizenship??driver.Country,out country)) country=driver.PrimaryCitizenship??driver.Country;
                        DetailScreen.Show(this,"Карточка персонажа",new[]{driver.FullName,"Пол: "+driver.Gender,"Первичное гражданство: "+country,
                            "Постоянная база: "+(driver.Base==null ? "не выбрана" : driver.Base.Address),driver.CurrentNeeds.Describe(),
                            "Игровое время. "+FormatTime(DriverTime(driver)),"Опыт: "+driver.Experience,"Кошелёк."}.Concat(money.DescribeWallet(driver)).Concat(new[]{"Временные базы."}).Concat(driver.Rentals.Where(r=>r.Reserved(DriverTime(driver)) || r.Storage.Count>0).Select(r=>r.Label(DriverTime(driver)))));
                    }
                    if(action==2) {
                        string name=DriverProfiles.AskName(this,driver.Name);
                        if(name!=null) { driver.Name=name; profiles.Save(root); }
                    }
                }
            } catch(Exception error) { SpeakStatus("Не удалось открыть или сохранить персонажей. "+error.Message); }
        }
        void ShowCountryAccess(DriverProfiles profiles,DriverProfile driver,KeyValuePair<string,string>[] countries) {
            int selected=0;
            while(true) {
                var rows=countries.Select(country=>country.Value+". "+CountryAccess.Describe(CountryAccess.Effective(driver,country.Key)))
                    .Concat(new[]{"Назад"}).ToArray();
                selected=ChoiceScreen.ChooseAt(this,"Страны и разрешения. "+driver.FullName,selected,rows);
                if(selected<0 || selected==countries.Length) return;
                string code=countries[selected].Key;
                var current=CountryAccess.Effective(driver,code);
                if(current.Status==CountryStatus.Citizen) {
                    SpeakStatus(countries[selected].Value+". "+CountryAccess.Describe(current),SpeechGroup.Requested);
                    continue;
                }

                ShowResult(CountryAccess.Describe(current)+". Разрешения оформляются в учреждениях во время поездки.");
            }
        }
        async Task StartInstalledTrip(DriverProfiles profiles=null,bool setupOnly=false) {
            try {
                var manager=new MapManager(root);
                var files=manager.Files;
                if(files.Length==0) {
                    if(profiles!=null && ChoiceScreen.Choose(this,"Для базы нужна включённая карта страны гражданства","Управление картами","Назад")==0) {
                        ManageMaps();
                        if(new MapManager(root).Files.Length>0) await StartInstalledTrip(profiles,setupOnly);
                        return;
                    }
                    SpeakStatus(manager.InstalledCount==0 ?
                        "Загруженных карт нет. Скачайте карту или добавьте файл через «Управление картами»." :
                        "Все установленные карты отключены. Включите нужные в меню «Установленные карты».");
                    return;
                }
                var sides=manager.DrivingSides();
                var labels=manager.Labels();
                var skipped=new List<string>();
                var stamps=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                SetBusy(true);
                try {
                    var versions=await Task.Run(()=>{
                        var result=new List<string>();
                        foreach(string file in files) {
                            string side,label; sides.TryGetValue(file,out side); labels.TryGetValue(file,out label);
                            try {
                                var stamp=AddressStore.SourceVersion(file);
                                stamps[file]=stamp;
                                result.Add(stamp+"|"+side+"|"+label+"|"+MapNames.CacheKey);
                            } catch(IOException) { skipped.Add(Path.GetFileName(file)); }
                              catch(UnauthorizedAccessException) { skipped.Add(Path.GetFileName(file)); }
                        }
                        return result.ToArray();
                    });
                    if(IsDisposed) return;
                    if(installedWorld==null || versions.Length==0 || !versions.SequenceEqual(installedVersions,StringComparer.OrdinalIgnoreCase)) {
                        World loaded=null;
                        installedWorld=null; world=null; car=null;
                        loaded=await LoadWithStatus("Загрузка карт. Файлов: "+stamps.Count+". Пробел — ход загрузки.",progress=>Task.Run(()=>{
                            var readable=files.Where(stamps.ContainsKey).ToList();
                            while(readable.Count>0) {
                                try {
                                    var source=readable.ToArray();
                                    string index=null;
                                    try { index=AddressStore.CachePath(root,source,labels,sides,stamps); }
                                    catch(IOException) {}
                                    catch(UnauthorizedAccessException) {}
                                    if(index!=null) try {
                                        var result=MapImport.Load(source,double.NaN,0,progress,sides,labels,index);
                                        GameData.RetireIndexes(index);
                                        return result;
                                    } catch(AddressIndexException) {}
                                      catch(MapFileException) { throw; }
                                      catch(IOException) {}
                                      catch(UnauthorizedAccessException) {}
                                    return MapImport.Load(source,double.NaN,0,progress,sides,labels);
                                }
                                catch(MapFileException ex) {
                                    if(!readable.Remove(ex.FilePath)) throw;
                                    skipped.Add(Path.GetFileName(ex.FilePath));
                                }
                            }
                            return null;
                        }));
                        if(IsDisposed) return;
                        if(loaded==null) {
                            MessageBox.Show(this,"Не удалось прочитать карты: "+string.Join(", ",skipped),"Аудиодороги");
                            return;
                        }
                        installedWorld=loaded;
                        // A temporarily unreadable region must be retried on the next launch.
                        installedVersions=skipped.Count==0 ? versions : new string[0];
                    }
                    if(skipped.Count>0) MessageBox.Show(this,"Эти файлы не удалось прочитать: "+string.Join(", ",skipped),"Аудиодороги");
                } finally { if(!IsDisposed) SetBusy(false); }
                world=installedWorld;
                if(profiles==null) OpenTrip(true);
                else await OpenDriverTrip(profiles,setupOnly);
            } catch(Exception ex) { ShowResult("Не удалось открыть загруженные карты. "+ex.Message); }
        }
        async Task<Spot> RandomBaseAddress(DriverProfile driver) {
            string locality;
            using(var dialog=new Form {Text="Аудиодороги",StartPosition=FormStartPosition.CenterParent,Width=500,Height=140})
            using(var input=new TextBox {Dock=DockStyle.Top,AccessibleName="Населённый пункт. Оставьте пустым для выбора по всей стране."}) {
                var ok=MapManager.ButtonFor("Предложить адрес");
                var cancel=MapManager.ButtonFor("Назад");
                ok.DialogResult=DialogResult.OK; cancel.DialogResult=DialogResult.Cancel;
                dialog.Controls.Add(input); dialog.Controls.Add(MapManager.Buttons(ok,cancel));
                dialog.AcceptButton=ok; dialog.CancelButton=cancel; dialog.ActiveControl=input;
                if(dialog.ShowDialog(this)!=DialogResult.OK) return null;
                locality=input.Text.Trim();
            }
            var map=world;
            var random=new Random();
            List<Spot> candidates=null;
            Spot Next(CancellationToken cancel) {
                candidates??=DriverProfiles.RandomBases(map,driver.Country,locality,random,cancel:cancel);
                while(candidates.Count>0) {
                    cancel.ThrowIfCancellationRequested();
                    int index=random.Next(candidates.Count);
                    var point=candidates[index];
                    candidates.RemoveAt(index);
                    if(DriverProfiles.BaseRoad(map,point,driver,cancel)!=null) return point;
                }
                return null;
            }
            while(candidates==null || candidates.Count!=0) {
                Spot point;
                SetBusy(true);
                try {
                    using var cancel=new CancellationTokenSource();
                    var pending=Task.Run(()=>Next(cancel.Token),cancel.Token);
                    // Avoid changing focus for quick suggestions. A slow road search remains cancellable.
                    if(await Task.WhenAny(pending,Task.Delay(200))==pending) point=await pending;
                    else point=await LoadWithStatus("Подбираю адрес базы. Escape отменяет поиск.",_=>pending,cancellation:cancel);
                } catch(OperationCanceledException) { return null; }
                finally { if(!IsDisposed) SetBusy(false); }
                if(IsDisposed) return null;
                if(point==null) break;
                int choice=ChoiceScreen.Choose(this,"Предлагаемый адрес базы: "+MapLocation.DisplayAddress(map,point)+".",
                    "Выбрать этот адрес","Предложить другой адрес","Назад");
                if(choice==0) return point;
                if(choice!=1) return null;
            }
            ShowResult("Подходящие адреса не найдены. Проверьте населённый пункт и включённые карты.");
            return null;
        }
        async Task OpenDriverTrip(DriverProfiles profiles,bool setupOnly) {
            var driver=profiles.Active;
            Realism.Clock=new GameClock(DriverTime(driver));
            if(driver.Base==null || setupOnly) {
                int action=ChoiceScreen.Choose(this,"База персонажа "+driver.FullName,"Найти адрес базы","Предложить случайный адрес","Управление картами","Назад");
                if(action==2) { ManageMaps(); await StartInstalledTrip(profiles,setupOnly); return; }
                if(action<0 || action>1) return;
                var currentWorld=world;
                Spot selected=null;
                if(action==0) {
                    using(var dialog=new AddressDialog(world,world.Start.X,world.Start.Y,true,this,true,
                        point=>point.Address!="" && DriverProfiles.InCountry(currentWorld,point,driver.Country),AnnounceStatus)) {
                        if(dialog.ShowDialog(this)!=DialogResult.OK) return;
                        selected=dialog.Address;
                    }
                } else selected=await RandomBaseAddress(driver);
                if(selected==null) return;
                if(action==0 && DriverProfiles.BaseRoad(world,selected,driver)==null) {
                    ShowResult("Рядом с адресом нет доступной дороги в стране гражданства.","База персонажа");
                    return;
                }
                var coords=world.Location.Geographic(selected.X,selected.Y);
                driver.Base=new DriverBase {Address=MapLocation.DisplayAddress(world,selected),Latitude=coords.Item1,Longitude=coords.Item2};
                profiles.Save(root);
                if(setupOnly) return;
            }
            if(driver.VehiclePosition!=null) {
                Drive resumed;
                var loadedMap=world;
                SetBusy(true);
                try { resumed=await LoadWithStatus("Восстанавливаю положение автомобиля.",_=>Task.Run(()=>driver.VehiclePosition.Restore(loadedMap))); }
                finally { if(!IsDisposed) SetBusy(false); }
                if(IsDisposed) return;
                if(resumed==null) {
                    if(ChoiceScreen.Choose(this,Realism.IgnoreClosures ? "Место стоянки недоступно на включённых картах." : "Место стоянки недоступно. Проверьте карты. Если дорога закрыта, в настройках реализма можно включить игнорирование закрытия дорог.","Управление картами","Назад")==0) ManageMaps();
                    return;
                }
                OpenTrip(true,profiles:profiles,resumed:resumed);
                return;
            }
            var address=DriverProfiles.FindBase(world,driver);
            var road=address==null ? null : DriverProfiles.BaseRoad(world,address,driver);
            if(road==null) {
                if(ChoiceScreen.Choose(this,"Адрес базы недоступен во включённых картах","Управление картами","Назад")==0) ManageMaps();
                return;
            }
            OpenTrip(true,baseStart:road,profiles:profiles);
        }
        bool OpenTrip(bool installed=false,bool training=false,Tuple<Road,double> baseStart=null,DriverProfiles profiles=null,Drive resumed=null) {
            if(busy || trip!=null || IsDisposed || world==null) return false;
            Realism.Clock=new GameClock(profiles==null ? DateTimeOffset.Now : DriverTime(profiles.Active));
            var next=resumed??new Drive(world,engineRunning:false);
            if(training) {
                var initial=Training.CoursePoints(world,true).Single(p=>p.Name=="Учебный район, старт");
                var start=RoutePlan.StartAt(world,initial);
                if(start==null) return false;
                next.SetStart(start.Item1,start.Item2);
            } else {
                var options=new[]{"Найти адрес или точку","Начать с точки по умолчанию","Назад"};
                int from=baseStart==null && resumed==null ? ChoiceScreen.Choose(this,installed ? "Старт по загруженным картам" : "Старт поездки",options) : 1;
                if(from<0 || from==options.Length-1) return false;
                if(baseStart!=null) next.SetStart(baseStart.Item1,baseStart.Item2);
                if(from==0) {
                    using(var dialog=new AddressDialog(world,next.X,next.Y,true,this,installed,announce:AnnounceStatus)) {
                        if(dialog.ShowDialog(this)!=DialogResult.OK) return false;
                        next.SetStart(dialog.StartRoad.Item1,dialog.StartRoad.Item2);
                    }
                }
            }
            string country=profiles==null ? null : CountryAccess.At(world,next.X,next.Y);
            if(resumed==null && country!=null && CountryAccess.Effective(profiles.Active,country).Status==CountryStatus.None) {
                SpeakStatus("Для старта в этой стране нужно получить гостевой статус в дипломатическом учреждении.");
                return false;
            }
            bool openBase=profiles!=null && !profiles.Active.Started;
            tripProfiles=profiles; tripCountry=country; countryClock=0;
            permanentBaseApproach=null; baseApproachResolved=false;
            workNavigation=null;
            sessionWallet=null;
            tripTime=Realism.Clock;
            simulation.ResetCheckpoint();
            trainingTrip=training;
            trainingJourney=training ? new TrainingJourney(world) : null;
            car=next;
            car.SkillDriver=profiles==null ? null : profiles.Active;
            sound.Wipers=false;
            car.SettleToll=SettleRoadToll;
            if(profiles!=null) car.EnableBorders(world);
            speedWarnings=new SpeedWarnings();
            speedWarnings.Update(car.SpeedLimit,0,0,false);
            environment=new EnvironmentDirector(); environmentClock=0; sound.Environment=null;
            acousticRoad=null; roadAcoustics=new RoadAcoustics();
            discovered.Clear(); discoveredAddresses.Clear(); lastNotice=null; atEnd=started=edgeNotice=routeNotice=forkNotice=barrierNotice=specialStopNotice=false;
            sound.Verge=0;
            pendingExitNotice=null; pendingSpeedCue=null; warningCueDelay=0;
            lastGuidedTurn=-1; sceneClock=0; steeringCommands.Clear(); turnCommands.Clear(); curveNotice=0; curveQuiet=0;
            journey=new JourneyAnnouncements(world,car);
            driving.Report(null,false);
            var screen=new TripScreen(driving,this,profiles!=null);
            trip=screen;
            screen.KeyDown+=TripKeyDown;
            screen.KeyUp+=(s,e)=>held.Remove(e.KeyCode);
            screen.Deactivate+=(s,e)=>Pause();
            screen.Activated+=(s,e)=>{ if(started) Resume(); };
            screen.MenuChange+=open=>{ if(open) { speech.QuietNvda(); Pause(); } else Resume(); };
            screen.MenuChoice+=TripMenuChoice;
            screen.Shown+=(s,e)=>{
                if(!openBase && (profiles==null||profiles.Active.TransitJob==null)) { Resume(); return; }
                Pause();
                screen.BeginInvoke(new Action(()=>{
                    try {
                        transitBusy=true;
                        if(profiles.Active.TransitJob!=null) ResumeTransit();
                        else UseBase(initialEntry:true);
                        if(trip==null)return;
                        profiles.Active.Started=true;
                        SaveTripTime();
                    }
                    catch(Exception error) { ShowResult("Не удалось выполнить действие на базе. "+error.Message); }
                    finally { transitBusy=false; if(trip==screen) Resume(); }
                }));
            };
            screen.FormClosing+=(s,e)=>{
                if(busy) { e.Cancel=true; return; }
                Pause(false);
                if(!updateStarted && tripProfiles!=null) {
                    for(;;) {
                        try { SaveTripTime(); break; }
                        catch(Exception error) {
                            int choice=ChoiceScreen.Choose(screen,"Не удалось сохранить поездку. "+error.Message,
                                "Повторить сохранение","Остаться в поездке","Выйти без сохранения");
                            if(choice==0) continue;
                            if(choice==2) break;
                            e.Cancel=true; Resume(); return;
                        }
                    }
                }
                screen.ReleaseSurface();
            };
            screen.FormClosed+=(s,e)=>{
                trip=null; sound.EndTripAudio(); sound.MenuMusic=true; Show(); home.Focus();
                tripProfiles=null;
            };
            sound.MenuMusic=false;
            Hide(); screen.Show();
            return true;
        }
        async void TripMenuChoice(int choice) {
            if(busy || trip==null) return;
            switch(choice) {
                case 0: trip.SetMenu(false); break;
                case 1: await Navigator(); break;
                case 2:
                    bool before=Realism.IgnoreClosures;
                    ShowSettings();
                    if(before && !Realism.IgnoreClosures && trip!=null && car!=null && car.Route!=null) {
                        var old=car.Route;
                        if(old.Roads.Skip(Math.Max(0,car.RouteIndex)).Any(r=>!r.Allowed || RoadLinks.GateBlocks(r,null))) {
                            car.StopAutopilot();
                            try { await RebuildRoute(); }
                            finally {
                                if(car!=null && car.Route==old) {
                                    car.SetRoute(null);
                                    if(trip!=null) ShowResult("Прежний маршрут отменён. На нём есть закрытые участки.");
                                }
                            }
                        }
                    }
                    break;
                case 3: ShowHelp(); break;
                case 4: await ShowLandmarks(); break;
                case 5: ShowMapLocation(); break;
                case 6: ShowVehicleMenu(); break;
                case 7: trip.Close(); break;
                case 8:
                    int rate=ChoiceScreen.ChooseAt(ActiveScreen,"Скорость игрового времени",tripTime.RateIndex,"×1","×2","×3","×5","×10","Назад");
                    if(rate>=0 && rate<5) SetTimeRate(rate);
                    break;
                case 9: if(TaxiDriver!=null) await ShowCharacterMenu(); break;
            }
        }
        async Task ShowCharacterMenu() {
            switch(ChoiceScreen.Choose(ActiveScreen,"Персонаж","Состояние персонажа","Инвентарь","Навыки","Телефон","Вернуться на базу","Назад")) {
                case 0: SpeakStatus(NeedsStatus(),SpeechGroup.Requested); break;
                case 1: ShowInventory(false); break;
                case 2: ShowSkills(TaxiDriver,ActiveScreen); break;
                case 3: await ShowPhone(); break;
                case 4: await ReturnToBase(); break;
            }
        }
        void ShowVehicleMenu() {
            var options=TaxiDriver==null ? new[]{"Статус автомобиля","Радиоприёмник","Назад"} :
                new[]{"Статус автомобиля","Радиоприёмник","Аксессуары автомобиля","Назад"};
            int choice=ChoiceScreen.Choose(ActiveScreen,"Автомобиль",options);
            if(choice==0) ShowVehicleStatus();
            else if(choice==1) RadioMenu();
            else if(choice==2 && TaxiDriver!=null) ShowAccessories();
        }
        async Task Navigator() {
            var options=new List<string> {"Построить маршрут к адресу или месту","Подсказка маршрута",
                "Перестроить маршрут","Очистить маршрут",
                car.AutopilotActive ? "Выключить автопилот" : "Включить автопилот","Места рядом","Настройки навигатора"};
            if(trainingTrip) options.Add("Повторить текущее учебное задание");
            else if(tripProfiles!=null) options.Insert(1,"Построить маршрут домой");
            options.Add("Назад");
            int chosen=ChoiceScreen.Choose(ActiveScreen,"Навигатор",options.ToArray());
            if(!trainingTrip && tripProfiles!=null) {
                if(chosen==1) { await ReturnToBase(true); return; }
                if(chosen>1) chosen--;
            }
            switch(chosen) {
                case 0: await ChooseAddress(); break;
                case 1: ReportRoute(); break;
                case 2: await RebuildRoute(); break;
                case 3: ClearRoute(); break;
                case 4: ToggleAutopilot(); break;
                case 5: await NearbyServices(); break;
                case 6: NavigatorSettings(); break;
                case 7:
                    if(!trainingTrip) break;
                    if(trainingJourney!=null) { trainingJourney.RestoreRoute(car); routeNotice=false; lastGuidedTurn=-1; Say(trainingJourney.Instruction,true,SpeechGroup.Requested); }
                    break;
            }
        }
        void ToggleAutopilot() {
            if(car==null || busy) return;
            if(car.AutopilotActive) {
                car.StopAutopilot();
                Say("Автопилот выключен.",true,SpeechGroup.Vehicle);
                return;
            }
            if(!car.EngineRunning) { sound.Play(Cue.SteeringRejected); return; }
            string error=car.EnableAutopilot();
            if(error!=null) {
                Say(error,true,SpeechGroup.Requested);
                return;
            }
            steeringCommands.Clear(); turnCommands.Clear();
            if(trip.MenuOpen) trip.SetMenu(false);
            else if(paused) Resume();
            Say("Автопилот включён. Для ручного управления нажмите клавишу вождения или P.",true,SpeechGroup.Vehicle);
        }
        string Toggle(bool value) { return value ? "включено" : "выключено"; }
        void ShowSettings() {
            Pause();
            const string hints="Автоматические подсказки: ";
            bool checkUpdates=false;
            var mapManager=new MapManager(root);

            ChoiceScreen.Interact(ActiveScreen,"Настройки",new object[]{
                hints+Toggle(guides.Checked),"Настройки громкости","Озвучивание","Ориентиры",
                "Дорожные предупреждения","Проверить обновления","Игровое время","Очистить данные игры","Язык названий на карте","Источник карт. "+mapManager.SourceLabel,"Общественный транспорт","Настройки реализма","Назад"
            },(screen,selected)=>{
                switch(selected) {
                    case 0: guides.Checked=!guides.Checked; screen.UpdateItem(0,hints+Toggle(guides.Checked)); break;
                    case 1: ShowVolumeSettings(screen); break;
                    case 2: ShowSpeechSettings(screen); break;
                    case 3: ShowLandmarkSettings(screen); break;
                    case 4: ShowWarningSettings(screen); break;
                    case 5: checkUpdates=true; return false;
                    case 6: ShowTimeSettings(screen); break;
                    case 7: return !ShowDataCleanup(screen);
                    case 8: ShowMapNameSettings(screen); break;
                    case 10: TransitSettings(screen); break;
                    case 11: ShowRealismSettings(screen); break;
                    case 9: mapManager.SelectSource(screen); screen.UpdateItem(9,"Источник карт. "+mapManager.SourceLabel); break;
                    default: return false;
                }
                return true;
            });
            if(checkUpdates) CheckUpdatesFromSettings();
        }
        void ShowRealismSettings(IWin32Window owner) {
            const string label="Игнорировать закрытие дорог. ";
            ChoiceScreen.Interact(owner,"Настройки реализма",new object[]{label+Toggle(Realism.IgnoreClosures),"Назад"},(screen,index)=>{
                if(index!=0) return false;
                bool enable=!Realism.IgnoreClosures;
                if(!enable && trip!=null && car!=null && car.Lane.Access!=null && !car.Lane.Access.OpenUnderRules) {
                    ShowResult("Вы на закрытой дороге. Чтобы автомобиль не застрял, выключите настройку после выезда на открытую дорогу. Пока она включена.");
                    return true;
                }
                if(enable && ChoiceScreen.Choose(screen,"Пока настройка включена, штраф ко всем наградам за работу и рейсы составляет 50%. Он действует на деньги, опыт и репутацию. Если вы двигались с этой настройкой, штраф сохранится до завершения заказа или рейса. Он складывается с другими штрафами вплоть до 100%. Включить игнорирование закрытия дорог?","Включить","Отмена")!=0) return true;
                speechSettings.IgnoreClosures=enable;
                try { speechSettings.Save(speechSettingsPath); }
                catch(Exception ex) { speechSettings.IgnoreClosures=!enable; ShowResult("Настройка не сохранена. "+ex.Message); return true; }
                Realism.IgnoreClosures=enable;
                screen.UpdateItem(0,label+Toggle(enable));
                return true;
            });
        }
        void ShowMapNameSettings(IWin32Window owner) {
            if(trip!=null) { ShowResult("Завершите поездку, чтобы изменить язык названий."); return; }
            int choice=ChoiceScreen.ChooseAt(owner,"Язык названий на карте. Сейчас: "+(MapNames.LocalNames ? "местные названия." : "русский, английский, местный."),
                MapNames.LocalNames ? 1 : 0,"Язык игры (русский), английский, местный","Местные названия","Назад");
            if(choice<0 || choice>1) return;
            speechSettings.LocalMapNames=MapNames.LocalNames=choice==1;
            speechSettings.Save(speechSettingsPath);
            installedWorld=null; installedVersions=new string[0]; world=null;
        }
        bool ShowDataCleanup(IWin32Window owner) {
            const string title="Очистить данные игры";
            if(trip!=null) {
                MessageBox.Show(owner,"Завершите поездку, чтобы очистить данные игры.","Аудиодороги");
                return false;
            }
            var categories=new[]{DataCategory.Profiles,DataCategory.Settings,DataCategory.Maps,DataCategory.MapCache};
            var labels=new[]{"Персонажи и их прогресс, включая заказы такси","Настройки",
                "Установленные карты и список подключённых карт","Кеш карт"};
            DataCategory marked=0;
            bool restarting=false;
            Func<int,string> labelAt=i=>labels[i]+((marked&categories[i])!=0 ? ". Выбрано" : ". Не выбрано");
            var items=new[]{"Очистить все данные"}.Concat(Enumerable.Range(0,labels.Length).Select(labelAt))
                .Concat(new[]{"Удалить выбранное","Назад"}).ToArray();
            ChoiceScreen.Interact(owner,title,items,(screen,selected)=>{
                if(selected==items.Length-1) return false;
                if(selected>0 && selected<=categories.Length) {
                    marked^=categories[selected-1];
                    screen.UpdateItem(selected,labelAt(selected-1));
                    return true;
                }
                var scope=selected==0 ? DataCategory.All : marked;
                if(scope==0) {
                    MessageBox.Show(screen,"Выберите хотя бы одну категорию.","Аудиодороги");
                    return true;
                }
                string summary=scope==DataCategory.All ? "Все данные игры" :
                    string.Join(", ",labels.Where((label,i)=>(scope&categories[i])!=0));
                string explanation=(scope&DataCategory.Maps)!=0 ?
                    " Подключённые файлы за пределами папок игры останутся на диске." : "";
                if(ChoiceScreen.Choose(screen,summary+". Данные будут удалены без возможности восстановления."+
                    explanation,"Отмена","Удалить данные")!=1) return true;
                var errors=GameData.Clear(root,scope);
                MessageBox.Show(screen,errors.Length==0 ? "Выбранные данные удалены. Игра будет перезапущена." :
                    "Очистка завершилась с ошибками. Игра будет перезапущена.\r\n"+string.Join("\r\n",errors),"Аудиодороги");
                restarting=true;
                return false;
            });
            if(restarting) Application.Restart();
            return restarting;
        }
        void ShowTimeSettings(IWin32Window owner) {
            Func<string[]> items=()=>new[]{
                "Формат часов. "+(speechSettings.TwelveHourClock ? "12-часовой" : "24-часовой"),
                "Секунды: "+Toggle(speechSettings.ClockSeconds),
                "Формат даты. "+(speechSettings.NumericDate ? "числами" : "словами"),
                "Возврат к обычной скорости перед остановкой и развилкой: "+Toggle(speechSettings.SlowTimeForControls),"Назад"};
            ChoiceScreen.Interact(owner,"Игровое время",items(),(screen,selected)=>{
                switch(selected) {
                    case 0: speechSettings.TwelveHourClock=!speechSettings.TwelveHourClock; break;
                    case 1: speechSettings.ClockSeconds=!speechSettings.ClockSeconds; break;
                    case 2: speechSettings.NumericDate=!speechSettings.NumericDate; break;
                    case 3: speechSettings.SlowTimeForControls=!speechSettings.SlowTimeForControls; break;
                    default: return false;
                }
                screen.UpdateItem(selected,items()[selected]);
                SaveSpeechSettings();
                return true;
            });
        }
        void ShowVolumeSettings(IWin32Window owner) {
            using(var screen=new VolumeScreen(owner as IMenuSound)) {
                screen.AddVolume("Громкость эффектов",speechSettings.EffectsVolume,5,value=>{
                    speechSettings.EffectsVolume=value; sound.Volume=value/100f;
                });
                screen.AddVolume("Громкость фоновой музыки",speechSettings.MenuMusicVolume,5,value=>{
                    speechSettings.MenuMusicVolume=value; sound.MusicVolume=value/100f;
                });
                screen.AddVolume("Громкость радио",speechSettings.RadioVolume,5,value=>{ speechSettings.RadioVolume=value; sound.Radio.Volume=value/100f; });
                screen.AddVolume("Громкость речи SAPI",speechSettings.Volume,1,value=>speechSettings.Volume=value);
                screen.AddToggle("Звуковые эффекты",audio.Checked,value=>audio.Checked=value);
                screen.AddToggle("Звуки окружения",environmentEnabled,value=>{
                    environmentEnabled=value;
                    if(!value) sound.Environment=null;
                });
                screen.AddBack();
                var before=new[]{speechSettings.EffectsVolume,speechSettings.MenuMusicVolume,speechSettings.RadioVolume,speechSettings.Volume};
                screen.ShowDialog(owner);
                if(!before.SequenceEqual(new[]{speechSettings.EffectsVolume,speechSettings.MenuMusicVolume,speechSettings.RadioVolume,speechSettings.Volume}))
                    SaveSpeechSettings();
            }
        }
        async void CheckUpdatesFromSettings() { await CheckUpdates(true); }
        static readonly string[] warningLabels={"Светофоры","Пешеходные переходы","Превышение скорости","Смена лимита скорости","Перекрёстки","Сужение дороги","Расширение дороги"};
        static readonly string[] warningModes={"Сигнал","Голос","Сигнал и голос","Выключено"};
        bool WarningAudioAvailable { get { return sound.DeviceReady && audio.Checked && speechSettings.EffectsVolume>0; } }
        void ShowWarningSettings(IWin32Window owner) {
            Func<object[]> rows=()=>warningLabels.Select((label,i)=>(object)(label+": "+warningModes[(int)speechSettings.Warning((WarningKind)i)]))
                    .Concat(new object[] {"Безымянные дороги в автоматических объявлениях: "+
                        Toggle(speechSettings.SpeakUnnamedJunctionRoads),"Назад"}).ToArray();
            ChoiceScreen.Interact(owner,"Дорожные предупреждения",rows(),(screen,selected)=>{
                if(selected==warningLabels.Length+1) return false;
                if(selected==warningLabels.Length) {
                    speechSettings.SpeakUnnamedJunctionRoads=!speechSettings.SpeakUnnamedJunctionRoads;
                } else {
                    var kind=(WarningKind)selected;
                    int mode=ChoiceScreen.ChooseAt(screen,warningLabels[selected],(int)speechSettings.Warning(kind),warningModes);
                    if(mode<0) return true;
                    speechSettings.SetWarning(kind,(WarningMode)mode);
                }
                screen.UpdateItem(selected,(string)rows()[selected]);
                SaveSpeechSettings();
                return true;
            });
        }
        bool AlertWithSignal(WarningKind kind) {
            var mode=speechSettings.Warning(kind);
            return WarningAudioAvailable && (mode==WarningMode.Signal || mode==WarningMode.Both);
        }
        bool AlertWithVoice(WarningKind kind) {
            var mode=speechSettings.Warning(kind);
            if(kind==WarningKind.Narrowing || kind==WarningKind.Expansion) return mode==WarningMode.Voice || mode==WarningMode.Both;
            return mode!=WarningMode.Off && (!WarningAudioAvailable || mode!=WarningMode.Signal);
        }
        static readonly string[] speechGroupLabels={
            "Навигатор и маршрут","Дорожные предупреждения","Дорога, скорость и развилки",
            "Ориентиры и окружение","Управление автомобилем и круиз","Карты и сообщения программы","Сведения по запросу",
            "Перестроения и выбор съезда","Границы административных территорий"
        };
        static readonly string[] speechChannelLabels={"Системный SAPI","NVDA","Без озвучивания"};
        const string AutomaticVoice="Автоматически, русский при наличии";
        void ShowSpeechSettings(IWin32Window owner) {
            var voices=speech.Voices();
            Func<string> voiceLabel=()=>{
                int current=Array.FindIndex(voices,v=>v.Name==speechSettings.VoiceName)+1;
                return "Голос SAPI: "+(current>0 ? voices[current-1].Name : AutomaticVoice);
            };
            using(var screen=new VolumeScreen(owner as IMenuSound)) {
                screen.AccessibleName="Озвучивание";
                screen.AddAction("Каналы вывода по типам сообщений",()=>ShowSpeechChannels(screen));
                Button voice=null;
                voice=screen.AddAction(voiceLabel(),()=>{
                    if(voices.Length==0) { ReportNoSapi(); return; }
                    var labels=new[] {AutomaticVoice}.Concat(voices.Select(v=>v.Name+" — "+v.Culture.DisplayName)).ToArray();
                    int current=Array.FindIndex(voices,v=>v.Name==speechSettings.VoiceName)+1;
                    int choice=ChoiceScreen.ChooseAt(screen,"Голос SAPI",current,labels);
                    if(choice>=0) {
                        speechSettings.VoiceName=choice==0 ? "" : voices[choice-1].Name;
                        voice.Text=voiceLabel();
                        SaveSpeechSettings();
                    }
                });
                int previousRate=speechSettings.RatePercent;
                screen.AddSlider("Скорость SAPI",previousRate,25,600,5,value=>speechSettings.RatePercent=value);
                screen.AddAction("Прослушать образец SAPI",()=>{
                    if(!speech.SaySapi("Навигатор. Через двести метров поверните направо.",true)) ReportNoSapi();
                });
                screen.AddBack();
                screen.ShowDialog(owner);
                if(previousRate!=speechSettings.RatePercent) SaveSpeechSettings();
            }
        }
        void ShowSpeechChannels(IWin32Window owner) {
            Func<string[]> labels=()=>speechGroupLabels.Select((label,index)=>label+": "+
                    speechChannelLabels[(int)speechSettings[(SpeechGroup)index]]).Concat(new[] {"Назад"}).ToArray();
            ChoiceScreen.Interact(owner,"Каналы озвучивания",labels(),(screen,selected)=>{
                if(selected==speechGroupLabels.Length) return false;
                var group=(SpeechGroup)selected;
                int channel=ChoiceScreen.ChooseAt(screen,speechGroupLabels[selected],(int)speechSettings[group],speechChannelLabels);
                if(channel>=0) {
                    speechSettings[group]=(SpeechChannel)channel;
                    screen.UpdateItem(selected,labels()[selected]);
                    SaveSpeechSettings();
                }
                return true;
            });
        }
        void ReportNoSapi() {
            MessageBox.Show(ActiveScreen,"SAPI не удалось воспроизвести речь. Проверьте, что в Windows установлен голос SAPI.","Аудиодороги");
        }
        void SaveSpeechSettings() {
            try { speechSettings.Save(speechSettingsPath); }
            catch(IOException) { ReportSpeechSaveError(); }
            catch(UnauthorizedAccessException) { ReportSpeechSaveError(); }
        }
        void ReportSpeechSaveError() {
            MessageBox.Show(ActiveScreen,"Настройки применены до закрытия игры. Для сохранения нужна папка игры с доступом на запись.","Аудиодороги");
        }
        const string HotkeySummary="В меню: стрелки вверх и вниз, Enter и Escape. В поездке F1 — сводка горячих клавиш, Control плюс F1 — полная справка. Tab — меню, E — двигатель, J — стеклоочистители, W — газ, S — тормоз, A и D — перестроение и съезд на обочину, стрелки влево и вправо — выбор поворота, пробел — ручной тормоз, R — передача, Shift плюс U — разворот, B — ремень безопасности, H — клаксон. K — круиз, Page Up и Page Down — его скорость, P — автопилот. F2 — скорость и лимит, F3 — развилка, Shift+F3 — перекрёсток с именованной дорогой, F4 — дорога и полосы, F5 — ориентиры, F6 — автомобиль, F7 — повтор, F8 — подсказка маршрута, F9 — дорожные предупреждения, F10 — перестроить маршрут, F11 — взаимодействовать с точкой. F — топливо, Q — голод, жажда и бодрость, C — денежные средства, L — местоположение, Shift плюс L — подробное местоположение. T — время и дата, равно и минус — ускорение времени, 0 — обычная скорость времени. Control плюс M — ориентиры, Control плюс N — навигатор, Control плюс T — телефон. Control плюс R — радио, Control плюс Page Up и Page Down — станции, Control плюс H — включить или выключить радио. Control плюс Shift плюс T — теги дороги. I — инвентарь, U — статус аксессуаров, Control плюс U — аксессуары.";
        void ShowHelp() {
            Pause();
            DetailScreen.Show(ActiveScreen,"Справка",new[]{
                "Начало поездки",
                "Скачайте нужный регион в разделе «Управление картами». В разделе «Персонажи» можно создать водителя и выбрать адрес постоянной базы в стране первичного гражданства. Игра за нового персонажа начинается на базе. В свободной поездке выберите любой доступный адрес или место. Учебная карта доступна в разделе «Справка и обучение».",
                "", "Управление", HelpText.Replace(" Tab открывает","\r\n\r\nTab открывает")
                    .Replace(" F2 —","\r\n\r\nF2 —").Replace(" T — игровое","\r\n\r\nT — игровое"),
                "", "Ориентиры, маршрут и взаимодействие",
                "Откройте навигатор, чтобы выбрать адрес или место назначения. Меню ориентиров позволяет искать места по карте, смотреть их теги и строить маршрут. Для взаимодействия остановитесь в радиусе 50 метров от точки, отстегните ремень клавишей B и нажмите F11.",
                "", "Общественный транспорт",
                "На постоянной или арендованной базе откройте «Специальные поручения», затем «Общественный транспорт». Начало или конец рейса должно быть в пределах 50 км. Для работы потребуется разрешение в стране отправления. Пройденные направления можно вернуть в список через настройки.",
                TransitHelp,
                "Откройте двери на первой остановке. Сигнал звучит со стороны платформы. Тормозите так, чтобы он оказался точно сбоку. После проезда остановки меняется тембр сигнала. После посадки объявите отправление и закройте двери. Для оплаты обслужите обе конечные и минимум 80 процентов обязательных остановок.",
                "", "Персонаж и телефон",
                "В приложениях телефона можно принимать заказы, зарабатывать деньги, опыт и репутацию. Голод, жажда и бодрость меняются с игровым временем. На базе можно спать, пользоваться хранилищем и обслуживать автомобиль. В навигаторе можно построить маршрут домой и самостоятельно доехать до выбранной базы. Возврат на базу через меню поездки расходует время, топливо и при необходимости оплачивает платный проезд. Настройки речи, звука и предупреждений доступны из меню.",
                "", "Радио", "Ctrl+R открывает приёмник. Ctrl+Page Up и Ctrl+Page Down переключают частоту, Ctrl+H включает или выключает радио. Для слушания станции нужен интернет."
            });
        }
        void ShowChangeLog() {
            const string title="Журнал изменений";
            try {
                var entries=ReadChangeLog();
                var labels=entries.Select(entry=>entry[0].TrimEnd()).ToArray();
                var items=labels.Select(label=>label=="Версия "+Updates.VersionText ? label+" — текущая" : label)
                    .Concat(new[]{"Назад"}).ToArray();
                int selected=0;
                while(true) {
                    selected=ChoiceScreen.ChooseAt(this,title,selected,items);
                    if(selected<0 || selected>=entries.Length) return;
                    DetailScreen.Show(this,labels[selected],new[]{entries[selected][1].Trim()});
                }
            } catch(IOException error) { MessageBox.Show(this,"Не удалось открыть журнал изменений. "+error.Message,"Аудиодороги"); }
        }
        internal static string[][] ReadChangeLog() {
            using(var stream=typeof(GameWindow).Assembly.GetManifestResourceStream("ChangeLog.txt")) {
                if(stream==null) throw new InvalidDataException("В сборке отсутствует история версий.");
                using(var reader=new StreamReader(stream))
                    return System.Text.RegularExpressions.Regex.Split(reader.ReadToEnd(),@"(?m)(?=^Версия [0-9])")
                        .Select(entry=>entry.Trim()).Where(entry=>entry!="")
                        .Select(entry=>entry.Split(new[]{'\n'},2)).Where(entry=>entry.Length==2).ToArray();
            }
        }


        void SpeakStatus(string message,SpeechGroup group=SpeechGroup.Status) {
            if(IsDisposed || Disposing) return;
            if(trip!=null) Say(message,true,group);
            else if(speech.Say(group,message,true)==SpeechResult.Unavailable) MessageBox.Show(this,message,"Аудиодороги");
        }
        void AnnounceStatus(string message) { speech.Say(SpeechGroup.Status,message,false); }
        void ShowResult(string message,string title="Аудиодороги") {
            speech.QuietNvda();
            if(trip!=null) sound.Duck((int)Math.Max(700,Math.Min(8000,400+(message??"").Length*55)));
            ChoiceScreen.Choose(ActiveScreen,message,"Продолжить");
        }
        async void NotifyNewMail() {
            sound.Play(Cue.NewMail);
            await Task.Delay(250);
            if(IsDisposed || Disposing) return;
            if(!speech.SayNvda("Получено новое письмо.",false)) speech.Say(SpeechGroup.Requested,"Получено новое письмо.",false);
        }
        void SetBusy(bool value) {
            busy=value;
            if(trip!=null) trip.MenuLocked=value;
            home.Enabled=!value;
            if(!value && trip==null) home.Focus();
        }
        async Task<T> LoadWithStatus<T>(string message,Func<Action<string>,Task<T>> load,string title="",
            CancellationTokenSource cancellation=null) {
            speech.QuietNvda();
            using(var status=new Form {Text="Аудиодороги",StartPosition=FormStartPosition.CenterParent,
                ControlBox=false,Size=new Size(650,150),ShowInTaskbar=false})
            using(var text=new MenuListBox {Dock=DockStyle.Fill,IntegralHeight=false,TabIndex=0})
            using(var details=new Label {Dock=DockStyle.Bottom,Height=48,TabStop=false}) {
                var result=new TaskCompletionSource<T>();
                text.Items.Add(message);
                text.SelectedIndex=0;
                status.Controls.Add(text);
                status.Controls.Add(details);
                status.ActiveControl=text;
                if(cancellation!=null) {
                    var cancel=MapManager.ButtonFor("Отменить поиск");
                    cancel.Dock=DockStyle.Bottom;
                    cancel.TabIndex=1;
                    cancel.Click+=(sender,args)=>{
                        cancellation.Cancel();
                        cancel.Text="Останавливаю поиск";
                        cancel.Enabled=false;
                    };
                    status.Controls.Add(cancel);
                    status.CancelButton=cancel;
                    cancel.DialogResult=DialogResult.None;
                }
                if((title=="Навигатор" && cancellation!=null) || message.StartsWith("Загрузка карт.",StringComparison.Ordinal)) {
                    var elapsed=System.Diagnostics.Stopwatch.StartNew();
                    text.KeyDown+=(sender,e)=>{
                        if(e.KeyCode!=Keys.Space) return;
                        e.SuppressKeyPress=true;
                        SpeakStatus((cancellation!=null && cancellation.IsCancellationRequested ? "Останавливаю поиск." : (details.Text.Length==0 ? message : details.Text))+
                            " Прошло секунд: "+(long)elapsed.Elapsed.TotalSeconds+".",SpeechGroup.Requested);
                    };
                }
                status.FormClosing+=(sender,args)=>args.Cancel=!result.Task.IsCompleted;
                status.Shown+=async (sender,args)=>{
                    text.Focus();
                    await Task.Yield();
                    try {
                        if(speechSettings[SpeechGroup.Status]==SpeechChannel.Sapi) AnnounceStatus(message);
                        var announcement=Task.Delay(message.StartsWith("Загрузка карт.",StringComparison.Ordinal) ? 1800 : 500);
                        IProgress<string> progress=new Progress<string>(value=>{ if(!details.IsDisposed) details.Text=value; });
                        var loaded=await load(progress.Report);
                        await announcement;
                        if(cancellation!=null) cancellation.Token.ThrowIfCancellationRequested();
                        result.SetResult(loaded);
                    } catch(OperationCanceledException) { result.SetCanceled(); }
                    catch(Exception error) { result.SetException(error); }
                    finally { status.Close(); }
                };
                status.ShowDialog(ActiveScreen);
                return await result.Task;
            }
        }
        async Task<bool> WithMap(Func<Action<string>,Task<World>> job,string name) {
            if(busy) return false;
            Pause(); SetBusy(true);
            string message=null; bool success=false;

            try {
                var loaded=await LoadWithStatus("Загружаю учебную карту.",job);
                if(IsDisposed) return false;
                world=loaded;
                car=new Drive(world);
                discovered.Clear(); discoveredAddresses.Clear(); lastNotice=null; atEnd=started=edgeNotice=routeNotice=forkNotice=false;  sceneClock=0;
                lastGuidedTurn=-1;
                driving.TabStop=true;
                success=true;
            } catch(Exception ex) { message="Не удалось открыть карту «"+name+"». "+ex.Message; }
            SetBusy(false);
            if(!success) ShowResult(message);
            return success;
        }
        void ManageMaps() {
            if(busy) return;
            Pause();
            try { new MapManager(root).Run(this,AnnounceStatus); }
            catch(IOException ex) { SpeakStatus("Не удалось открыть каталог карт. "+ex.Message); }
            catch(UnauthorizedAccessException ex) { SpeakStatus("Нет доступа к каталогу карт. "+ex.Message); }
        }
        Task<bool> OpenTraining() {
            string file=Path.Combine(root,"junction-course.osm");
            return WithMap(progress=>Task.Run(()=>Training.BuildMap(file,progress)),"Учебная карта");
        }
        void AdvanceTraining() {
            string instruction=trainingJourney.Advance(car);
            if(instruction==null) return;
            routeNotice=false; lastGuidedTurn=-1; pendingExitNotice=null;
            Say(instruction,true,SpeechGroup.Requested);
        }
        async Task ChooseAddress() {
            if(busy) return;
            if(car==null) { SpeakStatus("Сначала откройте карты или учебный район."); return; }
            Pause();
            Spot selected;
            using(var dialog=new AddressDialog(world,car.X,car.Y,false,this,announce:AnnounceStatus)) {
                if(dialog.ShowDialog(ActiveScreen)!=DialogResult.OK) return;
                selected=dialog.Address;
            }
            await BuildRoute(selected);
        }
        async Task RebuildRoute() {
            if(busy) return;
            if(car==null || car.Route==null) { ReportRoute(); return; }
            if(car.Route==workNavigation && TaxiDriver!=null && TaxiDriver.TaxiOrder!=null) {
                await RouteToTaxiPoint(TaxiDriver.TaxiOrder);
                return;
            }
            if(car.Route==workNavigation && TaxiDriver!=null && TaxiDriver.FoodOrder!=null) {
                var delivery=TaxiDriver.FoodOrder;
                await RouteToWorkPoint(delivery.Current,delivery.Country,delivery.AppName);
                return;
            }
            await BuildRoute(car.Route.Address);
        }
        string RouteSummary(RoutePlan route) {
            string name=route.Mode==RouteMode.Fastest ? "Быстрый маршрут" : "Короткий маршрут";
            return name+". "+(route.Meters/1000).ToString("0.##")+" км. Примерно "+
                Math.Max(1,Math.Round(route.EstimatedSeconds/60))+" мин."+RouteFees(route)+FerrySummary(route);
        }
        async Task BuildRoute(Spot address,string routeCountry=null) {
            if(car.RidingFerry!=null) { ShowResult("Дождитесь прибытия парома, чтобы построить новый маршрут."); return; }
            Pause(); SetBusy(true);

            string message;
            bool built=false;
            Road road=car.Lane; double offset=car.Offset; var turns=car.Turns; int lane=car.PhysicalLane;
            try {
                var driver=tripProfiles==null ? null : tripProfiles.Active;
                var map=world;
                double maxSpeed=car.Vehicle.MaxSpeedKph;
                bool avoid=speechSettings.AvoidTolls,avoidFerries=speechSettings.AvoidFerries;
                using(var cancel=new CancellationTokenSource()) {
                    var result=await LoadWithStatus("Строю маршрут. Пробел — ход расчёта. Escape — отмена. "+(address.Address=="" ? address.Name : address.Address)+".",
                        progress=>Task.Run(()=>{
                            var alternatives=RoutePlan.Alternatives(map,road,offset,address,turns,lane,maxSpeed,avoid,avoidFerries,cancel.Token,routeCountry,progress);
                            bool fallback=(avoid || avoidFerries) && alternatives.Length==0;
                            if(fallback) alternatives=RoutePlan.Alternatives(map,road,offset,address,turns,lane,maxSpeed,false,false,cancel.Token,routeCountry,
                                step=>progress("Ищу без исключений. "+step));
                            return Tuple.Create(alternatives,fallback);
                        }),"Навигатор",cancel);
                    if(IsDisposed) return;
                    var options=result.Item1;
                    if(options.Length==0) message=routeCountry==null ? "Маршрут не найден. На включённых картах нет разрешённого проезда к цели или к месту в пределах 50 метров от неё. Проверьте, загружены ли карты возможного объезда." : "В пределах страны заказа доступный маршрут не найден.";
                    else {
                        int chosen=ChoiceScreen.Choose(ActiveScreen,result.Item2 ? "Маршрут с выбранными исключениями не найден. Выберите маршрут" : "Навигатор. Выберите маршрут",
                            options.Select(RouteSummary).Concat(new[]{"Назад"}).ToArray());
                        if(chosen<0 || chosen>=options.Length) return;
                        var planned=options[chosen];
                        string warning=driver==null ? "" : await Task.Run(()=>CountryAccess.RouteWarning(map,planned,driver,road,offset));
                        if(IsDisposed) return;
                        bool wasAuto=car.AutopilotActive;
                        car.SetRoute(planned); routeNotice=false; lastGuidedTurn=-1; pendingExitNotice=null;
                        built=true;
                        string summary=RouteSummary(planned)+" ";
                        message=(wasAuto ? "Автопилот выключен. " : "")+"Маршрут построен. "+summary+warning+(planned.ApproachNote=="" ? "" : planned.ApproachNote+" ")+car.Guidance()+" Закройте меню клавишей Tab, чтобы продолжить поездку.";
                    }
            }
            } catch(OperationCanceledException) { return; } catch(Exception ex) { message="Не удалось построить маршрут. "+ex.Message; }
            finally { if(!IsDisposed) SetBusy(false); }
            if(built) Say(message,true,SpeechGroup.Requested);
            else ShowResult(message,"Навигатор");
        }
        void ReportRoute() {
            if(car==null) { SpeakStatus("Сначала откройте карты или учебный район.",SpeechGroup.Requested); return; }
            Say(car.Guidance(),true,SpeechGroup.Requested);
        }
        void ClearRoute() {
            if(busy || car==null) return;
            car.SetRoute(null); routeNotice=false; lastGuidedTurn=-1; pendingExitNotice=null;
            Say("Маршрут очищен.",true,SpeechGroup.Requested);
        }

        void Resume() {
            if (transitBusy || busy || trip==null || trip.MenuOpen || !paused) return;
            if (car==null) { SpeakStatus("Сначала откройте карты или учебный район."); return; }
            driving.Focus();
            paused = false;
            tripTime.Running=true;
            clock.Restart(); timer.Start();
            sound.Ferry=car.RidingFerry!=null;
            sound.Speed = (float)car.Speed;
            sound.WindowsOpen=car.WindowsOpen;
            sound.EngineRunning=car.EngineRunning;
            sound.Surface = AudioMix.Classify(car.Lane.Surface);
            acousticRoad=car.Lane; acousticTravel=car.Travel;
            sound.Context=roadAcoustics.Sample(world,car.Lane,car.X,car.Y);
            sound.Grade=(float)car.Grade; sound.Roughness=(float)car.Roughness; sound.Train=(float)car.RoadControls.Train;
            if(environmentEnabled) sound.Environment=environment.Sample(world,car.X,car.Y,car.Heading,car.Lane,0,false,car.PhysicalLane,car.ShoulderMix);
            sound.Running = true;
            if(!started) {
                started=true;
                if(trainingJourney!=null) Say(trainingJourney.Instruction,true,SpeechGroup.Requested);
                else Say(car.RidingFerry!=null ? "Вы на пароме. F11 сообщает время до прибытия." : JourneyAnnouncements.RoadPosition(car),true,SpeechGroup.Road);
            }
        }
        void Pause(bool checkpoint=true) {
            held.Clear(); steeringCommands.Clear(); turnCommands.Clear(); sound.Throttle = false;
            if (paused) return;
            paused = true; timer.Stop(); sound.Running = false; sound.SetRoadWarning(null); speech.Quiet();
            if(tripTime!=null) tripTime.Running=false;
            if(checkpoint) CheckpointTime();
        }
        static DateTimeOffset DriverTime(DriverProfile driver) {
            DateTimeOffset time;
            if(!GameClock.TryRead(driver.GameTime,out time)) throw new InvalidDataException("Не удалось прочитать время персонажа.");
            return time;
        }
        string FormatTime(DateTimeOffset time) {
            return new GameClock(time).Describe(speechSettings.TwelveHourClock,speechSettings.ClockSeconds,speechSettings.NumericDate);
        }
        async void AutoCheckpoint() {
            simulation.ResetCheckpoint();
            var profiles=tripProfiles;
            try {
                profiles.Active.GameTime=GameClock.Stamp(tripTime.Now);
                profiles.Active.VehiclePosition=ParkedVehicle.Capture(world,car);
                await profiles.AutoSave(root,tripOnly:true);
            } catch(Exception error) {
                if(!IsDisposed && profiles==tripProfiles) Say("Не удалось сохранить поездку. "+error.Message,false,SpeechGroup.Status);
            }
        }
        void SaveTripTime() {
            if(tripProfiles==null || tripTime==null) return;
            tripProfiles.Active.GameTime=GameClock.Stamp(tripTime.Now);
            tripProfiles.Active.VehiclePosition=ParkedVehicle.Capture(world,car);
            tripProfiles.Save(root);
            simulation.ResetCheckpoint();
        }
        string NeedsStatus() {
            return tripProfiles==null ? "Показатели доступны в поездке за персонажа." :
                tripProfiles.Active.CurrentNeeds.Describe();
        }
        void CheckpointTime() {
            try { SaveTripTime(); }
            catch(Exception error) { simulation.ResetCheckpoint(); Say("Не удалось сохранить поездку. "+error.Message,false,SpeechGroup.Status); }
        }
        void SetTimeRate(int index) {
            tripTime.SetRate(index);
            Say("Скорость игрового времени. "+tripTime.Rate+" раз.",true,SpeechGroup.Requested);
        }
        void SlowTimeIfNeeded(bool lookAhead) {
            if(tripTime.Rate<=1 || car.RidingFerry!=null) return;
            if(car.FerryOptions().Length==0 && !car.AtPermit && !car.AtBorder && !car.AtToll && !car.TollExitPending && !car.OutOfFuel && !(speechSettings.SlowTimeForControls && car.TimeNeedsDriver(lookAhead))) return;
            tripTime.SetRate(0);
            Say("Обычная скорость игрового времени.",false,SpeechGroup.Warning);
        }
        string SpeedStatus() { return "Скорость: "+SpeedRule.Unit(car.Speed*3.6)+". "+car.SpeedLimit.Describe()+
            (Drive.AdvisoryKph(car.Lane)>0 ? " Рекомендованная скорость: "+SpeedRule.Unit(Drive.AdvisoryKph(car.Lane))+"." : ""); }

        string RoadStatus() {
            int bearing=(int)Math.Round((car.Heading*180/Math.PI+360)%360/45)%8;
            string course=new[] {"север","северо-восток","восток","юго-восток","юг","юго-запад","запад","северо-запад"}[bearing];
            var scene=sound.Environment;
            string surrounding=scene==null ? "" : EnvironmentTags.Label(scene.Background)+". ";
            string grade=Math.Abs(car.Grade)<0.012 ? "" : (car.Grade>0 ? "Подъём " : "Спуск ")+Math.Round(Math.Abs(car.Grade)*100)+" процентов. ";
            string rough=car.Roughness>=0.45 ? "Неровная дорога. " : "";
            int lane=car.PhysicalLane;
            double relative=car.Lateral-car.Lane.Rules.Center(lane,car.Lane.HalfWidth);
            string alignment=Math.Abs(relative)<0.32 ? (lane>0 ? "По центру полосы. " : "По центру дороги. ") :
                Math.Round(Math.Abs(relative),1)+" метра "+(relative<0 ? "левее" : "правее")+(lane>0 ? " центра полосы. " : " центра дороги. ");
            string flow=car.CurrentFlow==LaneFlow.Shared && !car.SharedTurn && !SpecialRoad.WholeReversible(car.Lane) ?
                "Общая полоса. " : "";
            return car.Lane.Name+". "+flow+car.LaneStatus()+car.Lane.Rules.Describe(car.Lateral,car.Lane.HalfWidth)+" "+
                alignment+(car.ChangingLane ? "Перестраиваемся. " : "")+car.AccessStatus()+car.RoadGeometryStatus()+
                RoadDescription(car.Lane.Context)+grade+rough+surrounding+"Курс "+course+".";
        }
        string VehicleSummary() {
            string consumption=car.Travel>=1000 ?
                " Средний расход за поездку: "+(car.FuelUsed*100000/car.Travel).ToString("0.0")+" л на 100 км." : "";
            return car.Vehicle.Name+". "+EngineStatus()+" "+SeatBeltStatus()+" Передача: "+(car.Reverse ? "задний ход." : "передний ход.")+
                " "+FuelStatus()+" "+car.AppearanceStatus+" "+CruiseStatus()+" "+(car.AutopilotActive ? "Автопилот включён." : "Автопилот выключен.")+
                " Пробег за поездку: "+(car.Travel/1000).ToString("0.00")+" км."+consumption;
        }
        string SeatBeltStatus() { return car.SeatBeltFastened ? "Ремень пристёгнут." : "Ремень отстёгнут."; }
        string FuelStatus() {
            if(car.OutOfFuel) return "Бак пуст.";
            string liters=car.FuelLiters<0.1 ? "меньше 0,1" : car.FuelLiters.ToString("0.#");
            int percent=Math.Max(1,(int)Math.Round(car.FuelLiters/car.Vehicle.TankLiters*100));
            return "Требуемое топливо: "+FuelPrices.Name(car.Vehicle.RequiredFuel)+". Остаток топлива: "+liters+" л из "+car.Vehicle.TankLiters+" л, "+percent+" процентов.";
        }

        void ShowVehicleStatus() {
            if(car==null) return;
            var vehicle=car.Vehicle;
            var rows=new List<string> {
                "Автомобиль: "+vehicle.Name+".",
                EngineStatus(),
                SeatBeltStatus(),
                "Передача: "+(car.Reverse ? "задний ход." : "передний ход."),
                "Текущая скорость: "+SpeedRule.Unit(car.Speed*3.6)+".",
                "Максимальная скорость автомобиля: "+SpeedRule.Unit(vehicle.MaxSpeedKph)+".",
                car.SpeedLimit.Describe(),
                FuelStatus(),
                car.AppearanceStatus,
                "Объём бака: "+vehicle.TankLiters+" л.",
                "Пробег за поездку: "+(car.Travel/1000).ToString("0.00")+" км.",
                CruiseStatus(),
                car.AutopilotActive ? "Автопилот включён." : "Автопилот выключен.",
                "Двигатель: "+vehicle.Engine+".",
                "Коробка автомобиля: "+vehicle.Transmission+".",
                "Паспортный разгон от 0 до 100 км/ч: "+vehicle.ZeroToHundred+" с.",
                "Паспортный расход в смешанном цикле: "+vehicle.CombinedConsumption+" л на 100 км."
            };
            if(car.Travel>=1000)
                rows.Insert(9,"Средний расход за поездку: "+(car.FuelUsed*100000/car.Travel).ToString("0.0")+" л на 100 км.");
            DetailScreen.Show(ActiveScreen,"Статус автомобиля",rows);
        }
        string EngineStatus() {
            return car.EngineRunning ? "Двигатель работает." : car.EngineStarting ? "Двигатель запускается." : "Двигатель выключен.";
        }
        void ToggleIgnition() {
            switch(car.ToggleIgnition()) {
                case IgnitionResult.Starting:
                    sound.Play(Cue.EngineStart);
                    break;
                case IgnitionResult.Stopped:
                    sound.EngineRunning=false;
                    sound.Wipers=false;
                    sound.Play(Cue.EngineStop);
                    break;
                case IgnitionResult.NoFuel: sound.Play(Cue.StarterFailed); Say("Бак пуст. На заправке нажмите F11.",true,SpeechGroup.Requested); break;
                case IgnitionResult.Moving: sound.Play(Cue.SteeringRejected); break;
            }
        }
        string CruiseStatus() {
            return car.CruiseActive ? "Круиз: "+SpeedRule.Unit(car.CruiseTarget)+"." : "Круиз выключен.";
        }
        void ToggleCruise() {
            if(!car.EngineRunning) { sound.Play(Cue.SteeringRejected); return; }
            if(car.CurrentFlow==LaneFlow.Oncoming) { Say("Вернитесь на свою сторону, чтобы включить круиз.",true,SpeechGroup.Warning); return; }
            bool already=car.CruiseActive;
            bool active=car.ToggleCruise();
            if(active || already) Say(CruiseStatus(),true);
            else Say("Круиз включается только при движении вперёд.",true);
        }
        void ChangeCruise(double step) {
            if(!car.CruiseActive) { Say("Сначала включите круиз клавишей K.",true); return; }
            double before=car.CruiseTarget;
            car.AdjustCruise(step);
            if(step>0 && Math.Abs(before-car.CruiseTarget)<0.001)
                Say("Больше установить нельзя. "+CruiseStatus()+" "+car.SpeedLimit.Describe(),true);
            else Say(CruiseStatus(),true);
        }
        static string RoadDescription(RoadContext context) {
            if((context&RoadContext.Tunnel)!=0) return "В тоннеле. ";
            if((context&RoadContext.Covered)!=0) return "На крытом участке. ";
            if((context&RoadContext.Viaduct)!=0) return "На путепроводе. ";
            if((context&RoadContext.Bridge)!=0) return "На мосту. ";
            if((context&RoadContext.Ford)!=0) return "На броде. ";
            if((context&RoadContext.EmbeddedRails)!=0) return "Рельсы в покрытии. ";
            return "";
        }
        void Say(string message,bool interrupt,SpeechGroup group=SpeechGroup.Vehicle) {
            var result=speech.Say(group,message,interrupt);
            if(result==SpeechResult.Silent) return;
            lastMessage=message;
            if(result==SpeechResult.Unavailable) driving.Report(message,true);
            else if(result==SpeechResult.Nvda || (result==SpeechResult.Sapi && speechSettings.Volume>0)) {
                double pace=result==SpeechResult.Sapi ? speechSettings.RatePercent/100.0 : 1;
                sound.Duck((int)Math.Max(700,Math.Min(24000,400+message.Length*65/pace)));
            }
        }

        static bool NamedRoad(Road road) {
            return !road.NameIsReference && !string.IsNullOrWhiteSpace(road.Name) && road.Name!="Безымянная дорога";
        }
        bool NotifyJunction(Tuple<Road,double> next) {
            if(!guides.Checked || MapVehicle.Reverse || next.Item2>45 || next.Item1==lastNotice) return false;
            var mode=speechSettings.Warning(WarningKind.Junctions);
            if(mode==WarningMode.Off) return false;
            var left=MapVehicle.JunctionExits(next.Item1,-1).ToArray();
            var right=MapVehicle.JunctionExits(next.Item1,1).ToArray();
            if(left.Length==0 && right.Length==0) return false;
            lastNotice=next.Item1;
            bool sounded=AlertWithSignal(WarningKind.Junctions);
            if(sounded) {
                if(left.Length>0 && right.Length>0) sound.Play(Cue.JunctionBoth);
                else sound.Play(Cue.JunctionSide,right.Length>0 ? 1 : -1);
            }
            bool voiced=false;
            if((mode==WarningMode.Voice || mode==WarningMode.Both) &&
                (MapVehicle.Route==null || MapVehicle.OffRoute || MapVehicle.Arrived)) {
                var descriptions=new[] { JunctionSideDescription(left,"Налево"), JunctionSideDescription(right,"Направо") }
                    .Where(description=>description!="").ToArray();
                if(descriptions.Length>0) {
                    Say("Перекрёсток через "+Math.Round(next.Item2)+" м. "+string.Join(". ",descriptions)+".",false,SpeechGroup.Road);
                    voiced=true;
                }
            }
            return sounded || voiced;
        }
        string JunctionSideDescription(IEnumerable<Road> exits,string direction) {
            var names=exits.Where(road=>speechSettings.SpeakUnnamedJunctionRoads || NamedRoad(road))
                .Select(road=>NamedRoad(road) || road.NameIsReference ? road.Name : "безымянная дорога").Distinct().ToArray();
            return names.Length==0 ? "" : direction+" — "+string.Join(", ",names);
        }
        string Junction(Tuple<Road,double> next) {
            if (MapVehicle.Reverse) return "Задний ход. До начала участка " + Math.Round(next.Item2) + " метров.";
            var choices = MapVehicle.Choices(next.Item1);
            string special=MapVehicle.UpcomingLaneStatus()+MapVehicle.AccessStatus()+MapVehicle.RoadGeometryStatus()+MapVehicle.NearbyExitStatus();
            bool restricted=Drive.HasRestrictedTurn(next.Item1,choices.Count);
            if (choices.Count == 0) return special+(restricted ? "Дальнейшие манёвры с этого подхода запрещены. " : "Конец доступной дороги. ") +
                "До перекрёстка "+Math.Round(next.Item2)+" метров.";
            if (choices.Count == 1 && !restricted && MapVehicle.MedianFor(next.Item1,choices[0])==null)
                return special=="" ? "В пределах поиска развилка не найдена." : special;
            var options=choices.GroupBy(r=>Drive.BranchSide(next.Item1,r)).Select(group=>
                (group.Key<0 ? "Налево" : group.Key>0 ? "Направо" : "Прямо")+" — "+string.Join(", ",group.Select(r=>
                    MapVehicle.MedianFor(next.Item1,r)!=null ? "разворот через разделительный проезд" : r.Name).Distinct()));
            var intended=MapVehicle.IntendedBranch(next.Item1);
            return special+"Развилка через "+Math.Round(next.Item2)+" метров. "+(restricted ? "Разрешённые манёвры. " : "")+string.Join(". ",options)+". "+
                (intended==null ? "Выберите нужный поворот из крайней полосы стрелкой влево или вправо." : "Выбранное направление: "+intended.Name+".");
        }
        void ShowLandmarkSettings(IWin32Window owner) {
            Func<string[]> items=()=>new[]{
                    "Категории для озвучивания","Автоматические объявления: "+Toggle(landmarkSettings.Automatic),
                    "Дальность автоматических объявлений: "+landmarkSettings.Range+" м",
                    "Называть категорию: "+Toggle(landmarkSettings.Category),
                    "Называть расстояние: "+Toggle(landmarkSettings.Distance),
                    "Называть сторону: "+Toggle(landmarkSettings.Direction),
                    "Сигнал при автоматическом объявлении: "+Toggle(landmarkSettings.Signal),
                    "Называть адрес ориентира: "+Toggle(landmarkSettings.Address),"Назад"};
            ChoiceScreen.Interact(owner,"Настройки ориентиров",items(),(screen,selected)=>{
                if(selected==8) return false;
                switch(selected) {
                    case 0: SelectLandmarkCategories(screen); return true;
                    case 1: landmarkSettings.Automatic=!landmarkSettings.Automatic; break;
                    case 2:
                        var ranges=LandmarkSettings.AvailableRanges;
                        int choice=ChoiceScreen.ChooseAt(screen,"Дальность автоматических объявлений",
                            Array.IndexOf(ranges,landmarkSettings.Range),ranges.Select(m=>(object)(m+" м")).ToArray());
                        if(choice<0) return true;
                        landmarkSettings.Range=ranges[choice]; break;
                    case 3: landmarkSettings.Category=!landmarkSettings.Category; break;
                    case 4: landmarkSettings.Distance=!landmarkSettings.Distance; break;
                    case 5: landmarkSettings.Direction=!landmarkSettings.Direction; break;
                    case 6: landmarkSettings.Signal=!landmarkSettings.Signal; break;
                    case 7: landmarkSettings.Address=!landmarkSettings.Address; break;
                }
                screen.UpdateItem(selected,items()[selected]);
                SaveLandmarkSettings();
                return true;
            });
        }
        void SelectLandmarkCategories(IWin32Window owner) {
            var categories=LandmarkSettings.Categories;
            Func<string,string> label=category=>LandmarkSettings.Label(category)+": "+Toggle(landmarkSettings.Includes(category));
            ChoiceScreen.Interact(owner,"Категории ориентиров",categories.Select(label).Concat(new[]{"Назад"}).ToArray(),(screen,selected)=>{
                if(selected==categories.Length) return false;
                var category=categories[selected];
                landmarkSettings.Toggle(category);
                screen.UpdateItem(selected,label(category));
                SaveLandmarkSettings();
                return true;
            });
        }
        void SaveLandmarkSettings() {
            try { landmarkSettings.Save(landmarkPath); }
            catch(IOException) { SpeakStatus("Не удалось сохранить настройки ориентиров."); }
            catch(UnauthorizedAccessException) { SpeakStatus("Не удалось сохранить настройки ориентиров."); }
        }
        async void InteractWithPoint() {
            if(car.RidingFerry!=null && FerryInteraction()) return;
            if(car.AtBorder) {
                var borderScreen=trip; borderScreen.SetMenu(true);
                try { ProcessBorder(); } catch(Exception error) { ShowResult("Не удалось пройти контроль. "+error.Message); } finally { if(trip==borderScreen) borderScreen.SetMenu(false); }
                return;
            }
            if(car.AtPermit) {
                var panel=trip; panel.SetMenu(true);
                try {
                    if(ChoiceScreen.Choose(panel,"Для въезда требуется разрешение. Бесплатно, ожидание от 1 до 5 минут.","Запросить разрешение на проезд","Назад")==0) {
                        int minutes=new Random().Next(1,6);
                        string info=AdvanceAtBase(TimeSpan.FromMinutes(minutes));
                        car.ApprovePermit();
                        ShowResult("Проезд разрешён. Время ожидания в минутах: "+minutes+". "+info);
                    }
                } catch(Exception error) { ShowResult("Не удалось оформить разрешение. "+error.Message); }
                finally { if(trip==panel) panel.SetMenu(false); }
                return;
            }
            if(car.AtToll || car.TollExitPending) {
                var owner=trip;
                owner.SetMenu(true);
                try {
                    if(car.TollExitPending) car.FinishToll();
                    else PayRoadToll();
                }
                catch(Exception error) { ShowResult("Не удалось оплатить проезд. "+error.Message,"Платная дорога"); }
                finally { if(trip==owner) owner.SetMenu(false); }
                return;
            }
            if(car.Speed>0.1) { Say("Остановитесь, чтобы взаимодействовать с точкой.",true,SpeechGroup.Requested); return; }
            bool ferryAvailable=car.FerryOptions().Length!=0;
            if(car.SeatBeltFastened) {
                Say("Отстегните ремень клавишей B, чтобы взаимодействовать с точкой.",true,SpeechGroup.Requested);
                return;
            }
            var screen=trip;
            var driver=TaxiDriver;
            var order=driver==null ? null : driver.TaxiOrder;
            var passenger=TaxiService.Interaction(world,car,order);
            var delivery=driver==null ? null : driver.FoodOrder;
            var foodStop=FoodService.Interaction(world,car,delivery);
            var registrations=NearbyBrandRegistrations(driver);
            bool homeNearby=PermanentBaseNearby();
            var nearbyRentals=NearbyRentals();
            var points=PointInteraction.Nearby(world,car.X,car.Y).Where(point=>point.Level==RoadLinks.Level(car.Lane)).ToArray();
            bool shoulder=car.OnShoulder;
            if(!ferryAvailable && !shoulder && points.Length==0 && passenger==null && foodStop==null && !homeNearby && nearbyRentals.Length==0 && registrations.Length==0) { Say("В пределах 50 метров нет точек, с которыми можно взаимодействовать.",true,SpeechGroup.Requested); return; }
            var open=points;
            screen.SetMenu(true);
            string feedback=null;
            bool newMail=false;
            bool keepMenu=false;
            try {
                var options=open.Select(point=>PointInteraction.TypeLabel(point)+". "+point.Name+", "+Math.Round(MapLocation.Distance(point,car.X,car.Y))+" м"+
                    (point.Address=="" ? "" : ", "+point.Address)).ToList();
                if(passenger!=null) options.Add(order.Action+". "+order.Current.Label);
                int foodIndex=options.Count;
                if(foodStop!=null) options.Add(delivery.Action+". "+delivery.Current.Label);
                int homeIndex=options.Count;
                if(homeNearby) options.Add("База. "+tripProfiles.Active.Base.Address);
                int rentalIndex=options.Count;
                options.AddRange(nearbyRentals.Select(r=>r.Label(tripTime.Now)));
                int registrationIndex=options.Count;
                options.AddRange(registrations.Select(brand=>"Продолжить регистрацию. "+brand.Name));
                int shoulderIndex=options.Count;
                if(shoulder) options.Add("Обочина дороги");
                int ferryIndex=options.Count;
                if(ferryAvailable) options.Add("Паромная переправа");
                int selected=ChoiceScreen.Choose(ActiveScreen,"Взаимодействие с точкой",
                    options.Concat(new[]{"Назад"}).ToArray());
                if(selected>=0 && selected<open.Length) {
                    var point=open[selected];
                    int letters=driver==null || driver.Mailbox==null ? 0 : driver.Mailbox.Count;
                    feedback=PointCard(point);
                    newMail=driver!=null && driver.Mailbox!=null && driver.Mailbox.Count>letters;
                }
                else if(ferryAvailable && selected==ferryIndex) FerryInteraction(true);
                else if(shoulder && selected==shoulderIndex) feedback=RestOnShoulder();
                else if(homeNearby && selected==homeIndex) feedback=UseBase();
                else if(selected>=rentalIndex && selected<registrationIndex) feedback=UseBase(nearbyRentals[selected-rentalIndex]);
                else if(selected>=registrationIndex && selected<registrationIndex+registrations.Length)
                    feedback=FinishBrandRegistration(driver,registrations[selected-registrationIndex],out newMail);
                else if(foodStop!=null && selected==foodIndex) {
                    bool delivering=delivery.Collected;
                    var brand=delivery.BrandAppKey==null ? null : GroceryBrand.Find(delivery.BrandAppKey);
                    var account=delivery.IsGovernment ? Government.Account(driver,delivery.Country) : brand==null ? PhoneData.Account(driver,delivery.Country,true) : brand.Account(driver);
                    int reward=delivery.IsGovernment ? Drive.AppearanceReputation(Government.Reputation(delivery.DeliveryMeters),car.Appearance,delivery.RewardPenalty) : Skills.Reputation(driver,delivery.Rank.Reputation,car.Appearance,true,account,penalty:delivery.RewardPenalty);
                    if(FoodService.Advance(world,car,driver,money,tripTime.Now,SaveTripTime,out newMail)) {
                        ClearWorkNavigation();
                        if(delivery.GovernmentPassenger) { sound.Play(Cue.CarDoorOpen); sound.Play(Cue.CarDoorClose,delayMs:1500); }
                        else { sound.Play(Cue.Boot); sound.Play(Cue.ItemMove,delayMs:1500); sound.Play(Cue.BootClose,delayMs:2350); }
                        if(delivering) PlayWorkReward(newMail,3200);
                        if(delivering) feedback=(delivery.GovernmentPassenger ? "Пассажир высажен. Получено " : "Заказ доставлен. Получено ")+money.DescribeAmount(delivery.Currency,delivery.Payment)+
                            ". Начислено опыта: "+delivery.PickupReward+". Репутация: плюс "+reward+".";
                        else if(PhoneChoose(delivery.GovernmentPassenger ? "Пассажир в машине." : "Заказ получен.","Построить маршрут к получателю","Вернуться к поездке")==0)
                            keepMenu=await RouteToWorkPoint(delivery.Current,delivery.Country,delivery.AppName);
                    } else feedback="Действие с заказом недоступно.";
                }
                else if(passenger!=null && selected==open.Length) {
                    bool dropping=order.OnBoard;
                    var account=PhoneData.Account(driver,order.Country);
                    int reward=Skills.Reputation(driver,order.Terms.Reward,car.Appearance,false,account,penalty:order.RewardPenalty);
                    var priorRank=account==null ? null : TaxiRank.Current(account.Reputation);
                    if(!dropping && order.Tariff==TaxiTariff.Child && !car.Accessories.Contains(ItemKind.ChildSeat))
                        feedback="Установите детское кресло из инвентаря перед посадкой пассажира.";
                    else if(TaxiService.Complete(world,car,driver,money,SaveTripTime,tripTime.Now)) {
                        ClearWorkNavigation();
                        sound.Play(Cue.CarDoorOpen,0.55f);
                        sound.Play(Cue.CarDoorClose,0.55f,delayMs:1500);
                        if(dropping) {
                            var rank=TaxiRank.Current(account.Reputation);
                            feedback="Пассажир высажен. Получено "+money.DescribeAmount(order.Currency,order.Payment)+
                                ". Начислено опыта: "+order.AwardedExperience+". Репутация: плюс "+reward+".";
                            if(rank!=priorRank) {
                                feedback+=" Новый ранг: "+rank.Name+". Открылся тариф «"+rank.Label+"».";
                                newMail=true;
                            }
                            PlayWorkReward(newMail,2600);
                        }
                        else {
                            string pickup="Пассажир в машине. Опыт за заказ: "+order.AwardedExperience+".";
                            if(ChoiceScreen.Choose(ActiveScreen,pickup,"Построить маршрут к месту высадки","Вернуться к поездке")==0)
                                keepMenu=await RouteToTaxiPoint(order);
                        }
                    }
                }
            } catch(Exception error) { feedback="Не удалось выполнить действие. "+error.Message; }
            finally {
                try {
                    if(trip==screen && feedback!=null) ShowResult(feedback,"Взаимодействие с точкой");
                    if(trip==screen && newMail) NotifyNewMail();
                } finally { if(trip==screen && !keepMenu) screen.SetMenu(false); }
            }
        }
        string PointCard(Spot point) {
            while(true) {
                string openHours;
                bool available=PointInteraction.Availability(point,tripTime.Now,out openHours)==OpeningState.Open;
                int action=ChoiceScreen.Choose(ActiveScreen,point.Name,"Войти в "+point.Name+(available ? "" : ". Закрыто"),"Просмотреть информацию о "+point.Name,"Назад");
                if(action==0) {
                    if(available) return InteractAt(point);
                    ShowResult("Точка сейчас недоступна. Часы работы: "+openHours+".",point.Name);
                } else if(action==1) {
                    var description=MapLocation.Tag(point.Tags,"description:ru");
                    if(string.IsNullOrWhiteSpace(description)) description=MapLocation.Tag(point.Tags,"description");
                    DetailScreen.Show(ActiveScreen,point.Name,new[]{PointInteraction.TypeLabel(point),point.Address,"Часы работы: "+openHours,
                        string.IsNullOrWhiteSpace(description) ? "Описание в OpenStreetMap отсутствует." : description});
                } else return null;
            }
        }
        string ServiceAppearancePoint(Spot point) {
            if(PointInteraction.FuelStation(point)) {
                int action=ChoiceScreen.Choose(ActiveScreen,point.Name,"Заправиться","Привести автомобиль в порядок","Назад");
                if(action==0) return RefuelAt(point);
                if(action!=1) return null;
            }
            return RestoreAppearanceAt(point);
        }
        string RestoreAppearanceAt(Spot point) {
            double previous=car.Appearance;
            double missing=100-previous;
            if(missing<0.000001) return "Внешний вид уже 100 процентов.";
            var elapsed=TimeSpan.FromSeconds(Math.Ceiling(missing*90));
            string country=null,currency=null,priceText="";
            System.Numerics.BigInteger price=0;
            if(point!=null) {
                if(!PointCurrency(point,out country,out currency)) return "По карте не удалось определить валюту услуги.";
                int discount=VisitDiscount(point,SkillKind.Economy);
                price=Skills.Discount(money.Price(country,currency,EconomyCategory.AutoService,(int)Math.Ceiling(missing*PointInteraction.WashPriceCents(point))),discount);
                priceText=" Стоимость "+money.DescribeAmount(currency,price)+"."+DiscountLabel(discount);
            }
            string prompt=car.AppearanceStatus+" Восстановление до 100 процентов займёт "+
                (int)elapsed.TotalMinutes+" мин. "+elapsed.Seconds+" сек."+priceText;
            if(ChoiceScreen.Choose(ActiveScreen,prompt,"Назад","Восстановить внешний вид")==1) {
                var wallet=point==null ? null : PointWallet(country);
                if(wallet!=null && !money.Debit(wallet,currency,price)) return "Недостаточно средств."+priceText;
                car.RestoreAppearance(100);
                try { AdvanceAtBase(elapsed); }
                catch {
                    car.RestoreAppearance(previous);
                    if(wallet!=null) money.Credit(wallet,currency,price);
                    throw;
                }
                sound.Play(point==null ? Cue.Wipe : Cue.Wash);
                if(point!=null) sound.Play(Cue.Cash,delayMs:800);
                return "Внешний вид восстановлен до 100 процентов."+priceText;
            }
            return null;
        }
        string ExchangeAt(Spot point) {
            var driver=TaxiDriver;
            if(driver==null) return "Обмен валют доступен персонажу.";
            var available=money.Codes.Where(code=>money.Balance(driver,code)>0).ToArray();
            if(available.Length==0) return "В кошельке нет средств.";
            int mode=ChoiceScreen.Choose(ActiveScreen,"Обмен валют","Указать сумму списания","Указать сумму получения","Назад");
            if(mode<0 || mode>1) return null;
            int source=ChoiceScreen.Choose(ActiveScreen,"Валюта списания",available.Select(code=>money.CurrencyLabel(code)+". "+money.DescribeAmount(code,money.Balance(driver,code))).Concat(new[]{"Назад"}).ToArray());
            if(source<0 || source>=available.Length) return null;
            string from=available[source];
            var targets=money.Codes.Where(code=>code!=from).ToArray();
            int target=ChoiceScreen.Choose(ActiveScreen,"Валюта получения",targets.Select(money.CurrencyLabel).Concat(new[]{"Назад"}).ToArray());
            if(target<0 || target>=targets.Length) return null;
            string to=targets[target], codeForInput=mode==0 ? from : to;
            string value;
            using(var dialog=new Form {Text="Аудиодороги",Width=500,Height=130,StartPosition=FormStartPosition.CenterParent})
            using(var input=new TextBox {Dock=DockStyle.Top,AccessibleName="Введите сумму в "+codeForInput})
            using(var ok=new Button {Text="Продолжить",Dock=DockStyle.Bottom,DialogResult=DialogResult.OK}) {
                dialog.Controls.Add(input); dialog.Controls.Add(ok); dialog.AcceptButton=ok;
                dialog.ActiveControl=input;
                if(dialog.ShowDialog(ActiveScreen)!=DialogResult.OK) return null;
                value=input.Text.Trim();
            }
            System.Numerics.BigInteger amount;
            if(!money.TryAmount(codeForInput,value,out amount) || amount<=0) return "Некорректная сумма.";
            var debit=mode==0 ? amount : money.RequiredMinor(amount,from,to);
            var credit=mode==0 ? money.ConvertMinor(amount,from,to) : amount;
            if(credit<=0 || debit<=0) return "Сумма слишком мала для обмена.";
            string quote="Списать "+money.DescribeAmount(from,debit)+". Получить "+money.DescribeAmount(to,credit)+".";
            if(ChoiceScreen.Choose(ActiveScreen,quote,"Назад","Подтвердить обмен")!=1) return null;
            if(!money.ExchangeQuoted(driver,from,to,debit,credit,SaveTripTime)) return "Недостаточно средств.";
            sound.Play(Cue.Atm); sound.Play(Cue.MoneyReceived,delayMs:1000);
            return "Обмен выполнен. "+quote;
        }
        string RefuelAt(Spot station) {
            if(!car.CanRefuel) return "Бак уже полон.";
            string country,code;
            if(!PointCurrency(station,out country,out code)) return "По карте не удалось определить страну и валюту заправки.";
            int discount=VisitDiscount(station,SkillKind.Trade);
            var fuel=ChooseFuel(station,country,code,discount);
            if(!fuel.HasValue) return null;
            if(!FuelPrices.Compatible(car.Vehicle.RequiredFuel,fuel.Value)) return "Этот вид топлива не подходит автомобилю.";
            double volume=ChooseFuelVolume(car.Vehicle.TankLiters-car.FuelLiters,"Заправить до полного бака");
            if(volume<=0) return null;
            var price=Skills.Discount(FuelMarket.Cost(money,country,code,fuel.Value,volume),discount);
            string amount=money.DescribeAmount(code,price);
            if(ChoiceScreen.Choose(ActiveScreen,"Заправить "+volume.ToString("0.##")+" л "+FuelPrices.Name(fuel.Value)+". Стоимость "+amount+"."+DiscountLabel(discount),"Оплатить","Назад")!=0) return null;
            var driver=PointWallet(country);
            if(!money.Debit(driver,code,price)) return "Недостаточно средств в валюте "+code+". Стоимость "+amount+".";
            double previousFuel=car.FuelLiters;
            if(!car.AddFuel(fuel.Value,volume)) { money.Credit(driver,code,price); return "Заправка недоступна."; }
            try { SaveTripTime(); }
            catch { car.RestoreFuel(previousFuel); money.Credit(driver,code,price); throw; }
            sound.Play(Cue.FuelFill);
            sound.Play(Cue.Cash,delayMs:1800);
            return "Заправлено "+volume.ToString("0.##")+" л. Списано "+amount+". "+FuelStatus();
        }
        string EatAt(Spot venue) {
            string country,code;
            if(!PointCurrency(venue,out country,out code)) return "По карте не удалось определить страну и валюту заведения.";
            int discount=VisitDiscount(venue,SkillKind.Economy);
            var price=Skills.Discount(money.Price(country,code,EconomyCategory.Restaurant,PointInteraction.MealPriceCents(venue.Tags)),discount);
            string amount=money.DescribeAmount(code,price);
            if(ChoiceScreen.Choose(ActiveScreen,venue.Name,"Поесть за "+amount+". "+
                PointInteraction.MealMinutes+" минут игрового времени."+DiscountLabel(discount),"Назад")!=0)
                return null;
            var driver=PointWallet(country);
            var previous=driver.CurrentNeeds;
            if(!PointInteraction.BuyMeal(money,driver,code,price,tripTime.Now,time=>CommitParkedTime(time,car,NeedsActivity.Eating)))
                return "Недостаточно средств в валюте "+code+". Стоимость "+amount+".";
            car.AdvanceParkedTime(TimeSpan.FromMinutes(PointInteraction.MealMinutes).TotalSeconds);
            sound.Play(Cue.Eat); sound.Play(Cue.Drink,delayMs:1700); sound.Play(Cue.Cash,delayMs:3800);
            string result="Приём пищи завершён. Списано "+amount+". Прошло "+PointInteraction.MealMinutes+" минут.";
            return tripProfiles==null ? result :
                (result+" Голод и жажда утолены. "+driver.CurrentNeeds.WarningsSince(previous)).TrimEnd();
        }
        bool PointCurrency(Spot point,out string country,out string code) {
            if(money==null) money=GameCurrencies.Load(root);
            country=trainingTrip ? "US" : CountryAccess.At(world,point.X,point.Y);
            if(money.TryCurrencyFor(country,out code)) return true;
            country=MapLocation.Tag(point.Tags,"addr:country");
            if(money.TryCurrencyFor(country,out code)) return true;
            country=new MapManager(root).CountryBySource(point.MapSource);
            return money.TryCurrencyFor(country,out code);
        }
        DriverProfile PointWallet(string country) {
            var driver=tripProfiles==null ? sessionWallet : tripProfiles.Active;
            if(driver==null) {
                sessionWallet=driver=new DriverProfile {Country=country};
                money.GrantStartingMoney(driver);
            }
            return driver;
        }
        async void OpenLandmarksShortcut() {
            if(busy || trip==null) return;
            var screen=trip;
            screen.SetMenu(true);
            bool routed=await ShowLandmarks();
            if(!routed && trip==screen) screen.SetMenu(false);
        }
        async Task<bool> ShowLandmarks() {
            if(car==null || trip==null) return false;
            try {
                int item=0;
                while((item=ChoiceScreen.ChooseAt(ActiveScreen,"Ориентиры",item,
                    "Ориентиры поблизости","Поиск по всем включённым картам","Категории OSM","Назад"))>=0 && item<3) {
                    if(item==0) {
                        if(await ShowLandmarkResults("Ориентиры поблизости","",range:500)) return true;
                    } else if(item==1) {
                        string query=LandmarkCatalog.AskFilter(ActiveScreen,"");
                        if(query!=null && await ShowLandmarkResults("Ориентиры на включённых картах",query)) return true;
                    } else if(await ShowLandmarkCategories()) return true;
                }
            } catch(Exception error) { ShowResult("Не удалось открыть ориентиры. "+error.Message,"Ориентиры"); }
            return false;
        }
        async Task<bool> ShowLandmarkCategories() {
            KeyValuePair<string,string>[] types;
            SetBusy(true);
            try {
                types=await Task.Run(()=>LandmarkCatalog.TypesIn(world).ToArray());
            } finally { if(!IsDisposed) SetBusy(false); }
            var groups=types.Select(type=>type.Key).Distinct().OrderBy(LandmarkCatalog.GroupLabel).ToArray();
            var labels=groups.Select(LandmarkCatalog.GroupLabel).Concat(new[]{"Назад"}).ToArray();
            int selected=0;
            while((selected=ChoiceScreen.ChooseAt(ActiveScreen,"Категории OSM",selected,labels))>=0 && selected<groups.Length) {
                string group=groups[selected];
                string title=LandmarkCatalog.GroupLabel(group);
                if(group=="") {
                    if(await ShowLandmarkResults(title,"",group)) return true;
                    continue;
                }
                var subtypes=types.Where(pair=>pair.Key==group).Select(pair=>pair.Value)
                    .OrderBy(LandmarkCatalog.TypeLabel).ToArray();
                var options=new[]{"Все точки категории"}.Concat(subtypes.Select(LandmarkCatalog.TypeLabel)).Concat(new[]{"Назад"}).ToArray();
                int subtype=0;
                while((subtype=ChoiceScreen.ChooseAt(ActiveScreen,title,subtype,options))>=0 && subtype<=subtypes.Length) {
                    string type=subtype==0 ? null : subtypes[subtype-1];
                    if(await ShowLandmarkResults(type==null ? title : LandmarkCatalog.TypeLabel(type),"",group,type)) return true;
                }
            }
            return false;
        }
        async Task<bool> ShowLandmarkResults(string title,string query,string group=null,string type=null,int range=0) {
            const int pageSize=75;
            double x=MapVehicle.X,y=MapVehicle.Y;
            Spot[] results=null;
            int page=0,selected=2;
            while(!IsDisposed && trip!=null) {
                if(results==null) {
                    SetBusy(true);
                    try {
                        results=await Task.Run(()=>LandmarkCatalog.Search(LandmarkCatalog.Candidates(world,x,y,group,type,range),x,y,query,group,type,range));
                    } finally { if(!IsDisposed) SetBusy(false); }
                    if(IsDisposed || trip==null) return false;
                }
                var points=results.Skip(page*pageSize).Take(pageSize).ToArray();
                var rows=new List<string> {
                    query=="" ? "Поиск или фильтр по тексту" : "Текстовый фильтр. "+query,
                    range==0 ? "Расстояние. Без ограничения" : "Расстояние. До "+range+" м"
                };
                rows.AddRange(points.Select(point=>{
                    double distance=MapLocation.Distance(point,x,y);
                    var bearing=Drive.Angle(Math.Atan2(point.X-x,point.Y-y)-MapVehicle.Heading);
                    return DescribeLandmark(Tuple.Create(point,distance,bearing),true);
                }));
                int previous=-1,next=-1;
                if(page>0) { previous=rows.Count; rows.Add("Предыдущая страница"); }
                if((page+1)*pageSize<results.Length) { next=rows.Count; rows.Add("Следующая страница"); }
                rows.Add("Назад");
                selected=ChoiceScreen.ChooseAt(ActiveScreen,title+". Найдено "+results.Length+
                    (results.Length==0 ? "." : ". Страница "+(page+1)+" из "+((results.Length+pageSize-1)/pageSize)),selected,rows.ToArray());
                if(selected<0 || selected==rows.Count-1) return false;
                if(selected==previous) { page--; selected=2; continue; }
                if(selected==next) { page++; selected=2; continue; }
                if(selected==0) {
                    string text=LandmarkCatalog.AskFilter(ActiveScreen,query);
                    if(text!=null) { query=text; page=0; selected=2; results=null; }
                    continue;
                }
                if(selected==1) {
                    int[] ranges={0,500,2000,10000,50000,200000};
                    int chosen=ChoiceScreen.Choose(ActiveScreen,"Расстояние до ориентира",
                        "Без ограничения","До 500 метров","До 2 км","До 10 км","До 50 км","До 200 км","Назад");
                    if(chosen>=0 && chosen<ranges.Length) { range=ranges[chosen]; page=0; selected=2; results=null; }
                    continue;
                }
                var target=points[selected-2];
                if(transitObserver!=null) {
                    if(ChoiceScreen.Choose(ActiveScreen,target.Name,"Теги OSM","Назад")==0)
                        DetailScreen.Show(ActiveScreen,"Теги OSM. "+target.Name,LandmarkCatalog.Tags(target));
                    continue;
                }
                int action=ChoiceScreen.Choose(ActiveScreen,target.Name,"Построить маршрут","Теги OSM","Назад");
                if(action==0) { await BuildRoute(target); return true; }
                if(action==1) DetailScreen.Show(ActiveScreen,"Теги OSM. "+target.Name,LandmarkCatalog.Tags(target));
            }
            return false;
        }
        void ShowMapLocation() {
            if(car!=null) DetailScreen.Show(ActiveScreen,"Местоположение по карте",MapLocation.Describe(world,MapVehicle));
        }
        IEnumerable<Tuple<Spot,double,double>> Nearby(bool includeLevels=false,int radius=250) {
            double x=MapVehicle.X, y=MapVehicle.Y;
            int level=RoadLinks.Level(MapVehicle.Lane);
            var candidates=world.Around(x,y,radius);
            if(landmarkSettings.Includes("Address"))
                candidates=candidates.Concat(world.Around(x,y,radius,false)
                    .Where(p=>LandmarkSettings.CategoryFor(p)=="Address"));
            return candidates.Where(p=>(p.Name!="" || p.Address!="") && (includeLevels || p.Level==level)).Select(p => {
                double dx=p.X-x, dy=p.Y-y;
                return Tuple.Create(p,Math.Sqrt(dx*dx+dy*dy),Drive.Angle(Math.Atan2(dx,dy)-MapVehicle.Heading));
            }).Where(p => p.Item2 <= radius).OrderBy(p => p.Item2);
        }
        string DescribeLandmark(Tuple<Spot,double,double> place,bool full) {
            var point=place.Item1;
            var fields=new List<string> {point.Name=="" ? point.Address : point.Name};
            if(full || landmarkSettings.Address) {
                string address=MapLocation.PlaceAddress(world,point);
                if(address!="" && !string.Equals(address,fields[0],StringComparison.CurrentCultureIgnoreCase)) fields.Add(address);
            }
            string category=LandmarkSettings.Label(LandmarkSettings.CategoryFor(place.Item1));
            if((full || landmarkSettings.Category) && category!=place.Item1.Name) fields.Add(category);
            if(full || landmarkSettings.Distance) fields.Add(Math.Round(place.Item2)+" м");
            if(full || landmarkSettings.Direction) {
                double angle=place.Item3;
                fields.Add(Math.Abs(angle)>2.4 ? "позади" : angle< -0.55 ? "слева" : angle>0.55 ? "справа" : "впереди");
                int level=RoadLinks.Level(MapVehicle.Lane);
                if(place.Item1.Level!=level) fields.Add(place.Item1.Level>level ? "выше" : "ниже");
            }
            return string.Join(", ",fields);
        }
        string Surroundings() {
            var places=Nearby(true).Where(p=>landmarkSettings.Includes(LandmarkSettings.CategoryFor(p.Item1)))
                .GroupBy(p=>p.Item1.Name=="" ? p.Item1.Address : p.Item1.Name).Select(g=>DescribeLandmark(g.First(),false)).Take(5).ToArray();
            return places.Length>0 ? string.Join(". ",places)+"." : "В пределах 250 м нет ориентиров из включённых категорий.";
        }
        bool LandmarkDiscovered(Spot point) {
            return world.DiskPlaces!=null || LandmarkSettings.CategoryFor(point)=="Address" ? discoveredAddresses.Contains(AddressKey(point)) : discovered.Contains(point);
        }
        void RememberLandmark(Spot point) {
            if(world.DiskPlaces!=null || LandmarkSettings.CategoryFor(point)=="Address") discoveredAddresses.Add(AddressKey(point));
            else discovered.Add(point);
        }
        static Tuple<double,double,string> AddressKey(Spot point) { return Tuple.Create(point.X,point.Y,point.Address+"|"+point.Name+"|"+point.OsmType+"|"+point.OsmId); }
        void CheckCountryEntry(double dt) {
            if(tripProfiles==null) return;
            countryClock+=dt;
            if(countryClock<1) return;
            countryClock=0;
            string country=CountryAccess.At(world,car.X,car.Y);
            var driver=tripProfiles.Active;
            if(country!=tripCountry && country!=null && CountryAccess.Effective(driver,country).Status==CountryStatus.None)
                Say("Для въезда в эту страну требуется гостевой статус.",true,SpeechGroup.Warning);
            tripCountry=country;

        }
        void Tick() {
            double real=clock.Elapsed.TotalSeconds;
            clock.Restart();
            string radioNotice=sound.Radio.TakeNotice();
            if(trip!=null && radioNotice!=null) Say(radioNotice,false,SpeechGroup.Requested);
            if(paused || tripTime==null) return;
            var duration=simulation.Advance(tripTime,real);
            if(duration<=TimeSpan.Zero) return;
            if(tripProfiles!=null) {
                var driver=tripProfiles.Active;
                var previous=driver.CurrentNeeds;
                driver.Needs=previous.After(duration,driver.Gender,NeedsActivity.Awake,driver);
                PruneDiscountVisits(driver);
                string warning=driver.Needs.WarningsSince(previous);
                PlayNeedsChange(previous,driver.Needs);
                if(warning!="") Say(warning.TrimEnd(),false,SpeechGroup.Warning);
            }
            if(trainingJourney!=null) AdvanceTraining();
            RadioPosition();
            CheckAlarm();
            if(tripProfiles!=null && simulation.CheckpointDue) AutoCheckpoint();
        }
        void PlayNeedsChange(DriverNeeds before,DriverNeeds after) {
            if((before.Hunger<70 && after.Hunger>=70) || (before.Hunger<90 && after.Hunger>=90)) sound.Play(Cue.Hunger);
            if((before.Alertness>30 && after.Alertness<=30) || (before.Alertness>10 && after.Alertness<=10)) sound.Play(Cue.Yawn);
        }
        void Step(double dt) {
            int command=steeringCommands.Count==0 ? 0 : steeringCommands.Dequeue();
            bool wasCruising=car.CruiseActive;
            bool wasAutopilot=car.AutopilotActive;
            bool braking=held.Contains(Keys.S) || held.Contains(Keys.Space);
            bool hadFuel=!car.OutOfFuel;
            double travelBefore=car.Travel;
            var activeDriver=TaxiDriver;
            var job=activeDriver==null ? null : activeDriver.FoodOrder;
            car.SetDeliveryTarget(world,job!=null && job.Collected && !job.GovernmentPassenger ? job.Dropoff : null);
            car.Tick(dt,held.Contains(Keys.W),held.Contains(Keys.S),held.Contains(Keys.Space),steerPressed:command,turnPressed:turnCommands.Count==0 ? 0 : turnCommands.Dequeue());
            if(car.Travel>travelBefore) RewardedWork.RecordTravel(activeDriver);
            if(car.RidingFerry!=null) { sound.Ferry=true; sound.Speed=0; sound.EngineRunning=false; sound.Wipers=false; sound.Environment=null; return; }
            sound.Ferry=false;
            if(car.FerryArrived) {
                tripTime.SetRate(0);
                CheckpointTime();
                Say("Паром прибыл. Можно запускать двигатель и продолжать поездку.",true,SpeechGroup.Requested);
            }
            if(wasAutopilot && !car.AutopilotActive && tripTime.Rate>1) {
                tripTime.SetRate(0);
                Say("Обычная скорость игрового времени.",false,SpeechGroup.Warning);
            }
            string radar=car.ObserveRadar(dt);
            if(radar!=null) { sound.Play(Cue.RadarDetector); Say(radar,false,SpeechGroup.Warning); }
            if(car.SeatBeltReminder(dt)) {
                if(WarningAudioAvailable) sound.Play(Cue.BeltWarning);
                else Say("Пристегните ремень безопасности клавишей B.",false,SpeechGroup.Warning);
            }
            sound.EngineRunning=car.EngineRunning;
            if(hadFuel && car.OutOfFuel) {
                sound.Wipers=false;
                sound.Play(Cue.EngineStop);
                Say("Топливо закончилось. Если заправка рядом, остановитесь и нажмите F11.",true,SpeechGroup.Requested);
            }
            if(journey.Observe(car,dt)) sound.Play(Cue.AreaChanged);
            CheckCountryEntry(dt);
            if(car.AutopilotNotice!=null && !car.Arrived) Say(car.AutopilotNotice,true,SpeechGroup.Navigation);
            if(car.ExitNotice!=null) pendingExitNotice=car.ExitNotice;
            if(car.LaneCrossed!=0) {
                sound.Play(Cue.LaneChange,car.LaneCrossed*0.72f);
                if(car.DirectionLaneNumber>0) Say("Полоса "+car.DirectionLaneNumber+".",false,SpeechGroup.Maneuvers);
            }
            if(car.LaneAdded!=0) {
                if(AlertWithSignal(WarningKind.Expansion)) {
                    if(car.LaneAdded==2) sound.Play(Cue.LaneAddedBoth);
                    else sound.Play(Cue.LaneAdded,car.LaneAdded);
                }
                if(AlertWithVoice(WarningKind.Expansion)) Say("Дополнительная полоса "+(car.LaneAdded==2 ? "с обеих сторон" : car.LaneAdded<0 ? "слева" : "справа")+".",false,SpeechGroup.Warning);
            }
            if(car.AdvisorySignal) sound.Play(Cue.Curve);
            if(car.SteeringRejected!=0) sound.Play(Cue.SteeringRejected,car.SteeringRejected*0.84f);


            if(car.BranchSelected!=0) sound.Play(car.BranchSelected<0 ? Cue.TurnLeft : Cue.TurnRight,car.BranchSelected*0.9f);
            if(car.WaitingForTurn && !forkNotice && !car.AutopilotActive)
                Say(car.TurnPrompt(),true,SpeechGroup.Maneuvers);
            forkNotice=car.WaitingForTurn;
            if(car.Edge && !edgeNotice) sound.Play(Cue.Edge,(car.NarrowEdge!=0 ? Math.Sign(car.NarrowEdge) : Math.Sign(car.Lateral))*0.85f);
            edgeNotice=car.Edge;
            if(!routeNotice && (car.Arrived || car.OffRoute)) {
                routeNotice=true;
                if(car.Arrived) sound.Play(Cue.Landmark);
                Say(car.Arrived && car.AutopilotNotice!=null ? car.AutopilotNotice+" "+car.Guidance() : car.Guidance(),true,SpeechGroup.Navigation);
            }
            sound.Speed=(float)car.Speed;
            sound.Surface=AudioMix.Classify(car.Lane.Surface);
            if(acousticRoad!=car.Lane || Math.Abs(car.Travel-acousticTravel)>=6) {
                acousticRoad=car.Lane; acousticTravel=car.Travel;
                sound.Context=roadAcoustics.Sample(world,car.Lane,car.X,car.Y);
            }
            sound.Roughness=(float)car.Roughness; sound.Grade=(float)car.Grade; sound.Train=(float)car.RoadControls.Train;
            sound.LanePosition=(float)car.LanePosition;
            sound.LaneLine=(float)car.LaneLine; sound.TireSlip=(float)car.TireSlip;
            sound.Verge=(float)car.ShoulderMix; sound.VergeSurface=car.ShoulderSurface; sound.GrassShoulder=car.GrassShoulder;
            sound.Shoulder=car.NarrowEdge!=0 ? (float)car.NarrowEdge : car.Edge ? Math.Sign(car.Lateral) : 0;
            if(car.CurveWarning==0) {
                curveQuiet+=dt;
                if(curveQuiet>1.6) curveNotice=0;
            } else {
                curveQuiet=0;
                if(curveNotice!=car.CurveWarning) {
                    curveNotice=car.CurveWarning;
                    sound.Play(Cue.Curve,curveNotice*0.84f);
                }
            }
            var roadControl=car.RoadControls;
            var control=roadControl.Approach==null ? ControlKind.None : roadControl.Approach.Control.Kind;
            WarningKind? controlKind=control==ControlKind.Signal ? WarningKind.TrafficLights :
                control==ControlKind.Pedestrian ? WarningKind.PedestrianCrossings : (WarningKind?)null;
            var controlNotice=!controlKind.HasValue || AlertWithVoice(controlKind.Value) ? roadControl.Notice : null;
            bool useControlSound=!controlKind.HasValue || AlertWithSignal(controlKind.Value);
            sound.SetRoadWarning(useControlSound ? roadControl.WarningLoop : null);
            var controlCue=roadControl.Signal;
            bool controlSound=useControlSound && controlCue.HasValue;
            if(controlSound && controlCue!=Cue.SignalRed && controlCue!=Cue.CrossingWait)
                sound.Play(controlCue.Value);
            if(controlSound) warningCueDelay=0.48;
            else warningCueDelay=Math.Max(0,warningCueDelay-dt);
            if(car.RoadControls.Bell) sound.Play(Cue.RailBell);
            if(car.GateOpeningSound) sound.Play(Cue.GateOpen);
            if(car.GateClosingSound) sound.Play(Cue.GateClose);
            bool newBarrier=car.BarrierContact && !barrierNotice;
            barrierNotice=car.BarrierContact;
            if(newBarrier) sound.Play(Cue.DividerContact,car.LaneLimit*0.75f);
            if(car.SpecialStop!=specialStopNotice) sound.Play(car.SpecialStop ? Cue.ControlWait : Cue.ControlClear);
            else if(car.LaneSituation!=null) sound.Play(Cue.Junction);
            specialStopNotice=car.SpecialStop;
            foreach(var contact in car.Contacts) sound.Play(contact);
            environmentClock+=dt;
            if(environmentEnabled && environmentClock>=0.16) {
                sound.Environment=environment.Sample(world,car.X,car.Y,car.Heading,car.Lane,environmentClock,
                    control==ControlKind.Railway && roadControl.Distance<120,car.PhysicalLane,car.ShoulderMix);
                environmentClock=0;
            }
            sound.Throttle=car.AutopilotActive ? car.AutopilotAccelerating :
                car.CruiseActive ? car.CruiseAccelerating : held.Contains(Keys.W) && !braking;
            if (car.Blocked && !atEnd) {
                atEnd = true;
                sound.Play(Cue.RoadEnd);
                Say("Конец проезда. Переключитесь на задний ход клавишей R или развернитесь сочетанием Shift+U.",true,SpeechGroup.Warning);
            } else if (car.Speed > 0.15) atEnd = false;
            sceneClock += dt;
            var warning=speedWarnings.Update(car.SpeedLimit,car.Speed*3.6,dt,car.CruiseLowered);
            var speedEvent=speedWarnings.Event;
            string speedNotice=null;
            if(warning!=null) {
                bool exceeded=speedEvent==SpeedWarningEvent.Exceeded;
                var kind=exceeded ? WarningKind.Speeding : WarningKind.SpeedLimit;
                if(AlertWithSignal(kind)) pendingSpeedCue=exceeded ? Cue.SpeedWarning : Cue.SpeedLimitChange;
                if(AlertWithVoice(kind)) speedNotice=warning;
            }
            if(pendingSpeedCue.HasValue &&
                (!AlertWithSignal(pendingSpeedCue==Cue.SpeedWarning ? WarningKind.Speeding : WarningKind.SpeedLimit) ||
                pendingSpeedCue==Cue.SpeedWarning && car.Speed*3.6<=car.SpeedLimit.Kph+0.05)) pendingSpeedCue=null;
            bool speedSound=pendingSpeedCue.HasValue && warningCueDelay==0;
            if(speedSound) {
                sound.Play(pendingSpeedCue.Value);
                pendingSpeedCue=null;
            }
            if(speedNotice==null && car.CruiseLowered)
                speedNotice="Круиз снижен до "+SpeedRule.Unit(car.CruiseTarget)+".";
            if(car.NarrowingNotice!=null && AlertWithSignal(WarningKind.Narrowing)) sound.Play(Cue.Narrowing);
            var notices=DrivingWarnings.Combine(controlNotice,
                car.NarrowingNotice!=null && AlertWithVoice(WarningKind.Narrowing) ? car.NarrowingNotice : null,
                car.LaneSituation,
                newBarrier ? "Физический разделитель. Перестроение закрыто." : null,
                car.MarkedCrossing ? "Пересечение сплошной разметки." : null,
                speedNotice);
            if(notices!=null) {
                Say(notices,true,SpeechGroup.Warning);
                return;
            }
            if(controlSound || speedSound) return;
            if(wasCruising && !car.CruiseActive && braking) {
                Say("Круиз выключен тормозом.",true);
                return;
            }
            if(pendingExitNotice!=null) {
                string notice=pendingExitNotice;
                pendingExitNotice=null;
                Say(notice,false,SpeechGroup.Maneuvers); return;
            }
            if(sceneClock>=0.25) {
                string border=journey.TakeBoundary();
                if(border!=null) { Say(border,false,SpeechGroup.Administration); return; }
            }
            if(sceneClock>=0.25 && car.Speed<=0.4) {
                var stoppedLocation=journey.Take();
                if(stoppedLocation!=null) { Say(stoppedLocation,false,SpeechGroup.Road); return; }
            }
            if (sceneClock >= 0.25 && car.Speed > 0.4) {
                sceneClock = 0;
                bool junctionAlert=NotifyJunction(car.NextJunction());
                int maneuver=-1;
                string guidance=guides.Checked ? car.Guidance(out maneuver,Math.Min(180,Math.Max(42,car.Speed*7))) : "";
                if(maneuver>=0 && maneuver!=lastGuidedTurn) {
                    lastGuidedTurn=maneuver;
                    if(!junctionAlert) sound.Play(Cue.Junction);
                    Say(guidance,false,SpeechGroup.Navigation);
                    return;
                }
                string location=journey.Take();
                if(location!=null) {
                    Say(location,false,SpeechGroup.Road);
                    return;
                }
                if(junctionAlert) return;
                if(landmarkSettings.Automatic) {
                    var near=Nearby(false,landmarkSettings.Range).FirstOrDefault(p=>!LandmarkDiscovered(p.Item1) &&
                        landmarkSettings.Includes(LandmarkSettings.CategoryFor(p.Item1)));
                    if(near!=null) {
                        RememberLandmark(near.Item1);
                        if(landmarkSettings.Signal) sound.Play(Cue.Landmark,(float)Math.Sin(near.Item3));
                        Say(DescribeLandmark(near,false)+".",false,SpeechGroup.Surroundings);
                    }
                }
            }
        }
        bool ToggleCabinWindows(bool open) {
            bool next=!open;
            sound.WindowsOpen=next;
            sound.Play(next?Cue.WindowOpen:Cue.WindowClose,-.45f);
            return next;
        }
        void TripKeyDown(object sender,KeyEventArgs e) {
            if(e.KeyData==(Keys.Shift|Keys.W)) {
                e.SuppressKeyPress=true;
                held.Remove(Keys.W);
                if(!busy&&trip!=null&&!trip.MenuOpen&&car!=null&&car.RidingFerry==null&&!trip.ModifiersHeld(true))
                    car.WindowsOpen=ToggleCabinWindows(car.WindowsOpen);
                return;
            }
            bool fullHelp=e.KeyData==(Keys.Control|Keys.F1);
            bool phone=e.KeyData==(Keys.Control|Keys.T), landmarks=e.KeyData==(Keys.Control|Keys.M),
                navigator=e.KeyData==(Keys.Control|Keys.N), accessories=e.KeyData==(Keys.Control|Keys.U);
            bool roadTags=e.KeyData==(Keys.Control|Keys.Shift|Keys.T);
            bool radio=e.KeyData==(Keys.Control|Keys.R) || e.KeyData==(Keys.Control|Keys.H) || e.KeyData==(Keys.Control|Keys.PageUp) || e.KeyData==(Keys.Control|Keys.PageDown);
            bool control=radio || fullHelp || phone || landmarks || navigator || accessories || roadTags;
            bool fullLocation=e.KeyData==(Keys.Shift|Keys.L);
            bool turnaround=e.KeyData==(Keys.Shift|Keys.U);
            bool allowShift=fullLocation || turnaround || roadTags;
            if(car!=null && car.RidingFerry!=null && !control && (DriveField.MovementKey(e.KeyCode) || turnaround || e.KeyCode==Keys.E || e.KeyCode==Keys.J || e.KeyCode==Keys.R || e.KeyCode==Keys.K || e.KeyCode==Keys.P || e.KeyCode==Keys.Space)) { e.Handled=true; return; }
            if(trip==null || busy || (!allowShift && !control && e.Modifiers!=Keys.None) || trip.ModifiersHeld(allowShift,control)) return;
            if(e.KeyCode==Keys.F1) {
                e.Handled=true;
                if(fullHelp) ShowHelp();
                else SpeakStatus(HotkeySummary,SpeechGroup.Requested);
                return;
            }
            if(car==null || trip.MenuOpen) return;
            if (!driving.Focused) return;
            if(control) {
                e.Handled=true;
                if(radio) { RadioPosition(); if(e.KeyCode==Keys.R) { trip.SetMenu(true); try { RadioMenu(); } finally { if(trip!=null) trip.SetMenu(false); } } else Say(e.KeyCode==Keys.H ? sound.Radio.Toggle() : sound.Radio.Step(e.KeyCode==Keys.PageUp ? 1 : -1),true,SpeechGroup.Requested); }
                else if(roadTags) ShowCurrentRoadTags();
                else if(phone) OpenTripApp(ShowPhone);
                else if(landmarks) OpenLandmarksShortcut();
                else if(accessories) OpenInventoryShortcut(true);
                else OpenTripApp(Navigator);
                return;
            }
            if(e.KeyCode==Keys.P) {
                e.Handled=true;
                if(held.Add(Keys.P)) {
                    ToggleAutopilot();
                    held.Add(Keys.P);
                }
                return;
            }
            if(car.AutopilotActive && (DriveField.MovementKey(e.KeyCode) || e.KeyCode==Keys.Space ||
                e.KeyCode==Keys.R || turnaround || e.KeyCode==Keys.K)) {
                car.StopAutopilot();
                Say("Ручное управление.",true,SpeechGroup.Vehicle);
            }
            switch (e.KeyCode) {
                case Keys.B:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) {
                        if(!car.SeatBeltFastened && car.Accessories.Contains(ItemKind.BeltPlug)) {
                            Say("Снимите заглушку ремня безопасности через меню аксессуаров.",true,SpeechGroup.Requested); return;
                        }
                        car.ToggleSeatBelt();
                        if(WarningAudioAvailable) sound.Play(car.SeatBeltFastened ? Cue.BeltFastened : Cue.BeltReleased);
                        else Say(SeatBeltStatus(),true,SpeechGroup.Requested);
                    }
                    return;
                case Keys.I:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) OpenInventoryShortcut(false);
                    return;
                case Keys.C:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) Say(TaxiDriver==null ? "Кошелёк доступен в поездке за персонажа." : string.Join(" ",money.DescribeWallet(TaxiDriver)),true,SpeechGroup.Requested);
                    return;
                case Keys.Q:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) Say(NeedsStatus(),true,SpeechGroup.Requested);
                    return;
                case Keys.T:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) Say(FormatTime(tripTime.Now),true,SpeechGroup.Requested);
                    return;
                case Keys.Oemplus: case Keys.Add: case Keys.OemMinus: case Keys.Subtract: case Keys.D0:
                    e.Handled=true;
                    if(held.Add(e.KeyCode)) {
                        int change=e.KeyCode==Keys.Oemplus || e.KeyCode==Keys.Add ? 1 : -1;
                        SetTimeRate(e.KeyCode==Keys.D0 ? 0 : tripTime.RateIndex+change);
                    }
                    return;
                case Keys.F:
                    e.Handled=true;
                    if(held.Add(Keys.F)) Say(FuelStatus(),true,SpeechGroup.Requested);
                    return;
                case Keys.F11:
                    e.Handled=true;
                    if(held.Add(Keys.F11)) InteractWithPoint();
                    return;
                case Keys.F2: e.Handled=true; if (held.Add(e.KeyCode)) Say(SpeedStatus(),true,SpeechGroup.Requested); return;
                case Keys.F3: e.Handled=true; if (held.Add(e.KeyCode)) Say(e.Shift ? car.NamedJunction(NamedRoad) : Junction(car.NextJunction()),true,SpeechGroup.Requested); return;
                case Keys.F4: e.Handled=true; if (held.Add(e.KeyCode)) Say(RoadStatus(),true,SpeechGroup.Requested); return;
                case Keys.F5: e.Handled=true; if (held.Add(e.KeyCode)) Say(Surroundings(),true,SpeechGroup.Requested); return;
                case Keys.F6: e.Handled=true; if (held.Add(e.KeyCode)) Say(VehicleSummary(),true,SpeechGroup.Requested); return;
                case Keys.F7: e.Handled=true; if (held.Add(e.KeyCode) && lastMessage != "") Say(lastMessage,true,SpeechGroup.Requested); return;
                case Keys.F8: e.Handled=true; if(held.Add(e.KeyCode)) ReportRoute(); return;
                case Keys.F9: e.Handled=true; if(held.Add(e.KeyCode))
                    Say(car.UpcomingLaneStatus()+car.AccessStatus()+car.RoadGeometryStatus()+car.RoadControls.Describe(),true,SpeechGroup.Requested); return;
                case Keys.K:
                    e.Handled=true; if(!paused && held.Add(e.KeyCode)) ToggleCruise(); return;
                case Keys.PageUp: case Keys.PageDown:
                    e.Handled=true; if(!paused && held.Add(e.KeyCode)) ChangeCruise(e.KeyCode==Keys.PageUp ? 5 : -5); return;
                case Keys.L:
                    e.Handled=true;
                    if(held.Add(Keys.L)) {
                        if(fullLocation) { trip.SetMenu(true); ShowMapLocation(); }
                        else Say(string.Join(". ",MapLocation.Describe(world,car,false))+".",true,SpeechGroup.Requested);
                    }
                    return;
                case Keys.F10: e.Handled=true; if(held.Add(e.KeyCode)) RebuildShortcut(); return;
            }
            if (paused) return;
            switch (e.KeyCode) {
                case Keys.Space: case Keys.S:
                    if(held.Add(e.KeyCode)) {
                        if(e.KeyCode==Keys.Space) sound.Play(Cue.Handbrake);
                        if(car.CruiseActive) { car.CancelCruise(); Say("Круиз выключен тормозом.",true); }
                    }
                    break;
                case Keys.Left: case Keys.Right:
                    if(held.Add(e.KeyCode) && turnCommands.Count<8) turnCommands.Enqueue(e.KeyCode==Keys.Left ? -1 : 1);
                    break;
                case Keys.A: case Keys.D:
                    if(held.Add(e.KeyCode) && steeringCommands.Count<8) steeringCommands.Enqueue(e.KeyCode==Keys.A ? -1 : 1);
                    break;
                case Keys.E:
                    if(held.Add(Keys.E)) ToggleIgnition();
                    break;
                case Keys.J:
                    if(held.Add(Keys.J)) {
                        if(!car.EngineRunning) { sound.Play(Cue.SteeringRejected); break; }
                        sound.Wipers=!sound.Wipers;
                        Say(sound.Wipers ? "Стеклоочистители включены." : "Стеклоочистители выключены.",true,SpeechGroup.Requested);
                    }
                    break;
                case Keys.W:
                    held.Add(Keys.W);
                    break;
                case Keys.R:
                    if (held.Add(e.KeyCode)) {
                        if (car.Speed > 0.1) Say("Остановитесь для смены передачи.",true);
                        else { car.Reverse = !car.Reverse; atEnd = false; sound.Play(Cue.Gear); Say(car.Reverse ? "Задний ход." : "Передний ход.",true); }
                    }
                    break;
                case Keys.U:
                    if(!turnaround) {
                        if(held.Add(e.KeyCode)) Say(AccessoriesStatus(),true,SpeechGroup.Requested);
                        e.Handled=true; return;
                    }
                    if (held.Add(e.KeyCode)) {
                        bool turned = car.TurnAround();
                        if (turned) { atEnd=false; lastNotice=null; }
                        Say(turned ? "Разворот. " + RoadStatus() : "Для разворота нужна остановка на двусторонней дороге.",true);
                    }
                    break;
                case Keys.H: if (held.Add(e.KeyCode)) sound.Play(Cue.Horn); break;
                default: return;
            }
            e.Handled=true;
        }
        async void RebuildShortcut() {
            if(car.Route!=null) trip.SetMenu(true);
            await RebuildRoute();
        }
    }

    static class SpawnPosition {
        public static bool Ask(IWin32Window parent, ref double lat, ref double lon,bool tile=false) {
            using (var window = new Form { Text="Аудиодороги", Width=515, Height=205, MinimizeBox=false,
                MaximizeBox=false, StartPosition=FormStartPosition.CenterParent }) {
                var field = new TextBox { AccessibleName="Широта и долгота", Width=400 };
                var ok = new Button { Text=tile ? "Скачать участок" : "Открыть карту" };
                var cancel = new Button { Text="Отмена", DialogResult=DialogResult.Cancel };
                var flow = new FlowLayoutPanel { Dock=DockStyle.Fill, FlowDirection=FlowDirection.TopDown, Padding=new Padding(10) };
                window.Controls.Add(flow);
                flow.Controls.Add(new Label { Text=tile ? "Широта и долгота через пробел, например 55,75 37,60." : "Широта и долгота через пробел. Пусто — старт в центре карты.", AutoSize=true });
                flow.Controls.Add(field); flow.Controls.Add(ok); flow.Controls.Add(cancel);
                window.AcceptButton=ok; window.CancelButton=cancel;
                double a=0,b=0;
                ok.Click += (s,e) => {
                    var parts = field.Text.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                    if ((tile || parts.Length != 0) && (parts.Length != 2 || !Parse(parts[0],90,out a) || !Parse(parts[1],180,out b))) {
                        MessageBox.Show(window,"Введите, например, 55,75 37,60.","Аудиодороги");
                        field.Focus(); return;
                    }
                    window.DialogResult=DialogResult.OK;
                };
                bool accepted = window.ShowDialog(parent)==DialogResult.OK;
                lat = field.Text.Trim()=="" ? double.NaN : a; lon=b;
                return accepted;
            }
        }
        public static bool TryCoordinates(string value,out double lat,out double lon) {
            lat=lon=0;
            var parts=value.Trim().Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length==2 && Parse(parts[0],90,out lat) && Parse(parts[1],180,out lon)) return true;
            parts=value.Split(',');
            return parts.Length==2 && Parse(parts[0],90,out lat) && Parse(parts[1],180,out lon);
        }
        static bool Parse(string text,double limit,out double value) {
            return double.TryParse(text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out value) && Math.Abs(value)<=limit;
        }
    }

    sealed class TrainingJourney {
        readonly World world;
        readonly Spot[] destinations;
        readonly string[] guidance={
            "Начнём движение по городу. F2 сообщает скорость и ограничение, F3 — ближайшую развилку. Следуйте подсказкам навигатора. Для поворота из крайней полосы нажмите стрелку влево или вправо в сторону нужного съезда.",
            "Теперь направляйтесь к учебному проспекту. F4 сообщает число попутных полос и положение машины. Следите за лимитом скорости.",
            "Попробуйте перестроиться клавишами A и D. При смене полосы звучит сигнал. У края дороги и перед запрещённым перестроением раздаётся предупреждение. Сохраняйте безопасную скорость.",
            "Следующий этап — перекрёстки. F9 сообщает состояние дорожных объектов. На красный сигнал, при занятом переходе и закрытом переезде остановитесь и дождитесь разрешения.",
            "На перекрёстках слушайте направление сигнала и указания навигатора. Перед знаком СТОП полностью остановитесь. На кольце следуйте подсказкам о съезде.",
            "Направляйтесь к участку с неровностями и рельсами. Сбавляйте скорость перед препятствиями.",
            "Проедьте участок с мостом, тоннелем и дорожными неровностями. Прислушайтесь к изменению покрытия и акустики. F4 поможет узнать состояние дороги.",
            "Далее попробуем круиз-контроль. На свободной прямой разгонитесь до безопасной скорости.",
            "Клавиша K включает поддержание скорости. Page Up и Page Down меняют заданную скорость, тормоз отключает круиз. Продолжайте поездку, соблюдая ограничения и сигналы.",
            "Последний этап — ориентирование по звукам окружающей местности. F5 сообщает ближайшие ориентиры, L — текущее местоположение.",
            "Прислушайтесь к звукам посёлка, города и автомагистрали. Следуйте к финишу. При необходимости F8 повторит подсказку навигатора."
        };
        int stage;
        bool moving;
        RoutePlan activeRoute;
        internal TrainingJourney(World world) {
            this.world=world;
            var points=Training.CoursePoints(world,false).ToDictionary(p=>p.Name);
            destinations=new[]{
                points["Учебный район, финиш"],points["Встречные полосы, старт"],points["Встречные полосы, финиш"],
                points["Живые перекрёстки, старт"],points["Живые перекрёстки, финиш"],points["Дорога с препятствиями, старт"],
                points["Дорога с препятствиями, финиш"],points["Тренировка круиза, старт"],points["Тренировка круиза, финиш"],
                points["Звуковая экскурсия, старт"],points["Звуковая экскурсия, финиш"]
            };
        }
        internal string Instruction {
            get {
                if(stage==0) return "Добро пожаловать на учебную карту. Пристегните ремень клавишей B и запустите двигатель клавишей E. F1 напоминает клавиши управления.";
                if(stage==1) return "Удерживайте W, чтобы разогнаться примерно до 20 километров в час. Затем нажмите S и полностью остановитесь. Пробел — ручной тормоз.";
                if(stage>=destinations.Length+2) return "Обучение завершено. Можно продолжить свободную поездку по учебной карте или выйти через меню поездки.";
                return guidance[stage-2];
            }
        }
        internal void RestoreRoute(Drive car) {
            if(stage<2) return;
            if(stage>=destinations.Length+2) { car.SetRoute(null); activeRoute=null; return; }
            activeRoute=RoutePlan.Build(world,car.Lane,car.Offset,destinations[stage-2],car.Turns,car.PhysicalLane);
            if(activeRoute!=null) car.SetRoute(activeRoute);
        }
        internal string Advance(Drive car) {
            if(stage==0 && car.EngineRunning && car.SeatBeltFastened) { stage++; return Instruction; }
            if(stage==1) {
                if(car.Speed>=5) moving=true;
                if(!moving || car.Speed>0.15) return null;
                stage++; RestoreRoute(car); return Instruction;
            }
            if(stage>=destinations.Length+2 || car.Route==null || !car.Arrived || car.Speed>0.15) return null;
            var target=destinations[stage-2];
            if(car.Route.Address!=target && (car.Route.Address.Name!=target.Name || MapLocation.Distance(car.Route.Address,target.X,target.Y)>1)) return null;
            stage++;
            RestoreRoute(car);
            return Instruction;
        }
    }
    static class Training {
        public static World BuildMap(string junctionFile,Action<string> status) {
            var world=MapImport.Load(junctionFile,0,0,status);
            var junctionStart=world.Start;
            var junctionEnd=world.Junctions.Where(p=>p.Roads.Any(road=>road.Name=="Финишная улица")).OrderByDescending(p=>p.X).First();
            world.Location=null;

            var city=AddNeighborhood(world,900);
            var obstacles=AddRoadSounds(world,new Spot {X=1850});
            var cruise=AddCruiseCourse(world,new Spot {X=2800});
            var opposing=AddOpposingCourse(world,new Spot {X=3750});
            var tour=AddSoundTour(world,new Spot {X=4700});

            ConnectDistricts(world,new[] {junctionStart,city.Item1,obstacles.Item1,cruise.Item1,opposing.Item1,tour.Item1},
                new[] {junctionEnd,city.Item2,obstacles.Item2,cruise.Item2,opposing.Item2,tour.Item2});
            MarkCourse(world,"Живые перекрёстки",junctionStart,junctionEnd);
            MarkCourse(world,"Учебный район",city.Item1,city.Item2);
            MarkCourse(world,"Дорога с препятствиями",obstacles.Item1,obstacles.Item2);
            MarkCourse(world,"Тренировка круиза",cruise.Item1,cruise.Item2);
            MarkCourse(world,"Встречные полосы",opposing.Item1,opposing.Item2);
            MarkCourse(world,"Звуковая экскурсия",tour.Item1,tour.Item2);

            world.Start=city.Item1;
            world.Index();
            return world;
        }

        static void ConnectDistricts(World world,Spot[] south,Spot[] north) {
            var linkRules=TrafficRules.Read(new Dictionary<string,string> {{"lanes","2"},{"driving_side","right"},{"maxspeed","60"}},"secondary",0);
            const double west=-300,east=5050,southY=-260,northY=2320;
            var sw=new Spot {X=west,Y=southY};
            var se=new Spot {X=east,Y=southY};
            var nw=new Spot {X=west,Y=northY};
            var ne=new Spot {X=east,Y=northY};
            world.Junctions.AddRange(new[]{sw,se,nw,ne});
            MapImport.Connect(sw,nw,"Западная объездная", "asphalt",0,3.25,9003,traffic:linkRules);
            MapImport.Connect(se,ne,"Восточная объездная", "asphalt",0,3.25,9004,traffic:linkRules);
            AddCollector(world,south,sw,se,"Южная объездная",9001,linkRules);
            AddCollector(world,north,nw,ne,"Северная объездная",9002,linkRules);
        }

        static void AddCollector(World world,Spot[] anchors,Spot first,Spot end,string name,long id,WayTraffic rules) {
            var previous=first;
            for(int i=0;i<anchors.Length;i++) {
                var junction=new Spot {X=anchors[i].X,Y=first.Y};
                world.Junctions.Add(junction);
                MapImport.Connect(previous,junction,name,"asphalt",0,3.25,id,traffic:rules);
                MapImport.Connect(junction,anchors[i],"Связующий проезд","asphalt",0,3.25,id*10+i,traffic:rules);
                previous=junction;
            }
            MapImport.Connect(previous,end,name,"asphalt",0,3.25,id,traffic:rules);
        }

        static void MarkCourse(World world,string name,Spot start,Spot end) {
            var first=start.Roads.First(road=>road.Allowed && road.Name!="Связующий проезд");
            var last=end.Roads.First(road=>road.Name!="Связующий проезд");
            MarkCoursePoint(world,name+", старт",start,first.To,true);
            MarkCoursePoint(world,name+", финиш",end,last.To,false);
        }

        public static IEnumerable<Spot> CoursePoints(World world,bool startsOnly) {
            return world.AllNamedPlaces.Where(point=>{
                string kind=MapLocation.Tag(point.Tags,"training");
                return kind=="start" || !startsOnly && kind=="finish";
            });
        }
        static void MarkCoursePoint(World world,string name,Spot anchor,Spot inside,bool start) {
            double dx=inside.X-anchor.X,dy=inside.Y-anchor.Y;
            double fraction=Math.Min(0.25,12/Math.Sqrt(dx*dx+dy*dy));
            var marker=new Spot {X=anchor.X+dx*fraction,Y=anchor.Y+dy*fraction,Name=name,
                Tags=new Dictionary<string,string> {{"name",name},{"training",start ? "start" : "finish"}}};
            world.Places.Add(marker);
            world.NamedPlaces.Add(marker);
        }
        public static World BuildOpposingCourse() {
            var world=new World {Start=new Spot()};
            AddOpposingCourse(world,world.Start);
            world.Index();
            return world;
        }
        static Tuple<Spot,Spot> AddOpposingCourse(World world,Spot start) {
            world.Junctions.Add(start);
            Spot last=start;
            Action<int,long,string,bool> section=(length,id,name,restricted)=>{
                var tags=new Dictionary<string,string> {{"lanes","4"},{"lanes:forward","2"},{"lanes:backward","2"},
                    {"driving_side","right"},{"maxspeed","55"},{"divider",restricted ? "solid_line" : "dashed_line"}};
                if(restricted) {
                    tags.Add("overtaking","no");
                    tags.Add("change:lanes:forward","not_left|yes");
                    tags.Add("change:lanes:backward","not_left|yes");
                }
                var next=new Spot {X=last.X,Y=last.Y+length};
                MapImport.Connect(last,next,name,"asphalt",0,6.5,id,traffic:TrafficRules.Read(tags,"secondary",0),
                    forwardFeatures:RoadFeatures.Read(tags,0,true),backwardFeatures:RoadFeatures.Read(tags,0,false));
                world.Junctions.Add(next); last=next;
            };
            section(280,510,"Учебный проспект",false);
            section(270,510,"Учебный проспект",false);
            section(450,511,"Участок с запретом обгона",true);
            return Tuple.Create(start,last);
        }
        public static World BuildCruiseCourse() {
            var world=new World {Start=new Spot()};
            AddCruiseCourse(world,world.Start);
            world.Index();
            return world;
        }
        static Tuple<Spot,Spot> AddCruiseCourse(World world,Spot start) {
            world.Junctions.Add(start);
            Spot last=start;
            Action<int,string,string,string> section=(length,name,limit,lanes)=>{
                var next=new Spot { X=last.X,Y=last.Y+length };
                var traffic=TrafficRules.Read(new Dictionary<string,string> {{"maxspeed",limit},{"lanes",lanes}},"primary",1);
                MapImport.Connect(last,next,name,"asphalt",1,traffic.Forward.Total*1.625,traffic:traffic);
                world.Junctions.Add(next); last=next;
            };
            section(390,"Начало испытательной дороги","60","2");
            section(360,"Участок со сниженным лимитом","30","2");
            section(600,"Четырёхполосный участок","80","4");
            section(310,"Завершающий участок","40","3");
            world.Addresses.Add(new Spot { X=start.X,Y=15,Street="Начало испытательной дороги",Address="Начало испытательной дороги 1" });
            return Tuple.Create(start,last);
        }
        public static World BuildSoundTour() {
            var world=new World {Start=new Spot()};
            AddSoundTour(world,world.Start);
            world.Index();
            return world;
        }
        static Tuple<Spot,Spot> AddSoundTour(World world,Spot start) {
            world.Junctions.Add(start);
            var last=start;
            Action<double,string,bool> road=(distance,name,highway)=>{
                var point=new Spot { X=last.X,Y=last.Y+distance };
                MapImport.Connect(last,point,name,"asphalt",0,3.25,0,RoadContext.Open,null,null,highway);
                world.Junctions.Add(point); last=point;
            };
            road(430,"Загородная дорога",false);
            road(390,"Поселковая улица",false);
            road(880,"Городской проспект",false);
            road(410,"Окружная автомагистраль",true);
            world.Acoustics.AddSettlement(new Spot { X=start.X,Y=530 },Surrounding.Village,190);
            AddTourZone(world,start.X,710,905,Surrounding.Woodland);
            AddTourZone(world,start.X,905,1020,Surrounding.Residential);
            AddTourZone(world,start.X,1020,1430,Surrounding.Urban);
            AddTourZone(world,start.X,1430,1585,Surrounding.Industrial);
            AddTourZone(world,start.X,1585,1700,Surrounding.Waterfront);
            var sights=new[] {
                new Spot { X=23,Y=200,Name="Ферма",Voice=PlaceVoice.Farm },
                new Spot { X=-30,Y=385,Name="Церковь",Voice=PlaceVoice.Church },
                new Spot { X=28,Y=565,Name="Школа",Voice=PlaceVoice.School },
                new Spot { X=9,Y=650,Name="Амбулатория",Voice=PlaceVoice.Clinic },
                new Spot { X=-20,Y=760,Name="Парк",Voice=PlaceVoice.Park },
                new Spot { X=22,Y=865,Name="Спортивная площадка",Voice=PlaceVoice.Sport },
                new Spot { X=-9,Y=1015,Name="Банк",Voice=PlaceVoice.Bank },
                new Spot { X=8,Y=1070,Name="Банкомат",Voice=PlaceVoice.Atm },
                new Spot { X=13,Y=1125,Name="Магазин",Voice=PlaceVoice.Shop },
                new Spot { X=-24,Y=1210,Name="Рынок",Voice=PlaceVoice.Market },
                new Spot { X=17,Y=1300,Name="Кафе",Voice=PlaceVoice.Cafe },
                new Spot { X=-23,Y=1370,Name="Вокзал",Voice=PlaceVoice.Station },
                new Spot { X=33,Y=1480,Name="Завод",Voice=PlaceVoice.Factory },
                new Spot { X=-30,Y=1550,Name="Стройка",Voice=PlaceVoice.Works },
                new Spot { X=16,Y=1625,Name="Река",Voice=PlaceVoice.Water },
                new Spot { X=-10,Y=1680,Name="Заправка",Voice=PlaceVoice.Fuel,Tags=new Dictionary<string,string>{{"amenity","fuel"},{"opening_hours","24/7"}} }
            };
            foreach(var sight in sights) sight.X+=start.X;
            world.Places.AddRange(sights);
            world.Addresses.Add(new Spot { X=start.X,Y=10,Street="Загородная дорога",Address="Загородная дорога 1" });
            return Tuple.Create(start,last);
        }
        static void AddTourZone(World world,double x,double start,double end,Surrounding kind) {
            var a=new Spot { X=x-60,Y=start };
            world.Acoustics.AddArea(new[] {a,new Spot { X=x+60,Y=start },new Spot { X=x+60,Y=end },
                new Spot { X=x-60,Y=end },a},kind,false);
        }

        public static World BuildRoadSounds() {
            var world=new World {Start=new Spot()};
            AddRoadSounds(world,world.Start);
            world.Index();
            return world;
        }
        static Tuple<Spot,Spot> AddRoadSounds(World world,Spot start) {
            const string street="Испытательный проезд";
            world.Junctions.Add(start);
            var last=start;
            Action<double,RoadContext,RoadImpact,string> section=(distance,context,impact,name)=>{
                var point=new Spot { X=last.X,Y=last.Y+distance,Impact=impact,Name=name };
                MapImport.Connect(last,point,street,"asphalt",0,3.25,0,context);
                world.Junctions.Add(point);
                if(name!=null) world.Places.Add(point);
                last=point;
            };
            section(55,RoadContext.Open,RoadImpact.SpeedBump,"Лежачий полицейский");
            section(36,RoadContext.Open,RoadImpact.Tram,"Трамвайные рельсы");
            world.Tracks.Add(TrackKind.Tram,last.X-130,last.Y,last.X+130,last.Y);
            section(37,RoadContext.EmbeddedRails,RoadImpact.None,"Конец рельсов в покрытии");
            section(42,RoadContext.Open,RoadImpact.Railway,"Железнодорожный переезд");
            world.Tracks.Add(TrackKind.Railway,last.X-190,last.Y,last.X+190,last.Y);
            section(43,RoadContext.Open,RoadImpact.None,"Начало моста");
            section(32,RoadContext.Bridge,RoadImpact.None,null);
            section(41,RoadContext.Bridge,RoadImpact.None,"Конец моста");
            section(38,RoadContext.Open,RoadImpact.None,"Начало путепровода");
            section(47,RoadContext.Viaduct,RoadImpact.None,"Конец путепровода");
            section(40,RoadContext.Open,RoadImpact.None,"Портал тоннеля");
            section(65,RoadContext.Tunnel,RoadImpact.None,"Выход из тоннеля");
            section(28,RoadContext.Open,RoadImpact.RumbleStrip,"Шумовая полоса");
            section(35,RoadContext.Open,RoadImpact.CattleGrid,"Решётка для скота");
            section(39,RoadContext.Open,RoadImpact.None,"Приподнятый переход");
            section(12,RoadContext.RaisedTable,RoadImpact.None,null);
            section(35,RoadContext.Open,RoadImpact.None,"Брод");
            section(25,RoadContext.Ford,RoadImpact.None,"Другой берег");
            section(55,RoadContext.Open,RoadImpact.None,"Конец испытательного проезда");
            world.Addresses.Add(new Spot { X=start.X,Y=5,Street=street,Address=street+" 1" });
            world.Addresses.Add(new Spot { X=start.X,Y=last.Y-5,Street=street,Address=street+" 2" });
            return Tuple.Create(start,last);
        }
        public static World Build() {
            var world=new World();
            world.Start=AddNeighborhood(world,0).Item1;
            world.Index();
            return world;
        }
        static Tuple<Spot,Spot> AddNeighborhood(World world,double xOffset) {
            var points = new Spot[3,3];
            for (int y=0;y<3;y++) for (int x=0;x<3;x++) {
                var p = new Spot { X=xOffset+x*130, Y=y*145 };
                points[x,y]=p; world.Junctions.Add(p);
                if (y>0) MapImport.Connect(points[x,y-1],p,new[] {"Садовая улица","Центральная улица","Вокзальная улица"}[x],x==2 ? "ground" : "asphalt",0);
                if (x>0) MapImport.Connect(points[x-1,y],p,new[] {"Набережная","Парковый переулок","Площадь Маяка"}[y],y==1 ? "gravel" : y==2 ? "sett" : "asphalt",y==0 ? 1 : 0);
            }
            points[1,0].Roads.Sort((a,b) => Math.Abs(a.Angle).CompareTo(Math.Abs(b.Angle)));
            world.Places.AddRange(new[] {
                new Spot { X=xOffset+110,Y=81,Name="Кафе у канала",Voice=PlaceVoice.Cafe }, new Spot { X=xOffset+238,Y=150,Name="Учебная заправка",Voice=PlaceVoice.Fuel,Tags=new Dictionary<string,string>{{"amenity","fuel"},{"opening_hours","24/7"}} },
                new Spot { X=xOffset+109,Y=224,Name="Городской сад",Voice=PlaceVoice.Park }, new Spot { X=xOffset+275,Y=247,Name="Вокзал",Voice=PlaceVoice.Station },
                new Spot { X=xOffset+15,Y=220,Name="Старый маяк" }
            });
            world.Addresses.AddRange(new[] {
                new Spot { X=xOffset+132,Y=144,Street="Центральная улица",Address="Центральная улица 10, Учебный район" },
                new Spot { X=xOffset+256,Y=143,Street="Вокзальная улица",Address="Вокзальная улица 7, Учебный район" },
                new Spot { X=xOffset+9,Y=280,Street="Площадь Маяка",Address="Площадь Маяка 2, Учебный район" }
            });
            return Tuple.Create(points[1,0],points[1,2]);
        }
    }
}

























