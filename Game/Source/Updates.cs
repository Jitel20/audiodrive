using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Windows.Forms;
using System.Drawing;
using System.Threading.Tasks;

namespace AudioDrive {
    static partial class Updates {
        public const string VersionText="0.7.2";
        internal const string ArchiveName="AudioDrive-Windows-x64.zip";
        const string RepositoryFile="UpdateRepository.txt";
        const string DefaultRepository="Jitel20/audiodrive";
        const string SupportDirectory="Support";
        static readonly string[] AppFiles={"AudioDrive.exe","README.txt","Support/nvdaControllerClient.dll","Support/Leg.txt","Support/ffmpeg.exe"};
        static readonly string[] DecoderLibraries={"avcodec","avdevice","avfilter","avformat","avutil","swresample","swscale"};
        const string DecoderLibraryPattern=@"\ASupport/(?:avcodec|avdevice|avfilter|avformat|avutil|swresample|swscale)-[0-9]+\.dll\z";
        static readonly DateTimeOffset LastDevelopmentRelease=new DateTimeOffset(2026,12,23,17,14,47,TimeSpan.Zero);
        public sealed class Release {
            public string tag_name { get; set; }
            public string published_at { get; set; }
            public string body { get; set; }
            public Asset[] assets { get; set; }
        }
        public sealed class Asset {
            public string name { get; set; }
            public string digest { get; set; }
            public long size { get; set; }
            public string browser_download_url { get; set; }
        }
        public static string Repository(string root) { return DefaultRepository; }
        internal static string DecoderPath(string root) {
            string path=Path.Combine(root,SupportDirectory,"ffmpeg.exe");
            return File.Exists(path) ? path : Path.Combine(root,"RadioDecoder","ffmpeg.exe");
        }
        internal static string NvdaPath(string root) {
            string path=Path.Combine(root,SupportDirectory,"nvdaControllerClient.dll");
            return File.Exists(path) ? path : Path.Combine(root,"nvdaControllerClient.dll");
        }
        internal static void CleanLegacyFiles(string root) {
            // Keep the development checkout intact.
            if(Directory.Exists(Path.Combine(root,"Source")) &&
                Directory.Exists(Path.Combine(root,"..",".git"))) return;
            foreach(string name in new[]{RepositoryFile,"RadioStations.tsv","CountryAccess.tsv","Currencies.tsv","Economy.tsv","FuelPrices.tsv","Countries.tsv","Regions.tsv","junction-course.osm","demo.osm","RadioSources.txt"}) {
                if(name!=RepositoryFile && name!="demo.osm" && name!="RadioSources.txt" && typeof(Updates).Assembly.GetManifestResourceInfo(name)==null) continue;
                try { File.Delete(Path.Combine(root,name)); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
            InstallReadmes(root);
            CleanOldSupport(root);
            string source=Path.Combine(root,"Source");
            using(var manifest=typeof(Updates).Assembly.GetManifestResourceStream("LegacySourceFiles.txt")) {
                if(manifest!=null && Directory.Exists(source) && (File.GetAttributes(source)&FileAttributes.ReparsePoint)==0) {
                    using(var reader=new StreamReader(manifest)) {
                        string name;
                        while((name=reader.ReadLine())!=null) {
                            if(!Regex.IsMatch(name,@"\A[A-Za-z0-9_.-]+\z")) continue;
                            try { File.Delete(Path.Combine(source,name)); } catch(IOException) {} catch(UnauthorizedAccessException) {}
                        }
                    }
                    try { if(!Directory.EnumerateFileSystemEntries(source).Any()) Directory.Delete(source); }
                    catch(IOException) {} catch(UnauthorizedAccessException) {}
                }
            }
            string updates=Path.Combine(root,".updates");
            if(!Directory.Exists(updates) || (File.GetAttributes(updates)&FileAttributes.ReparsePoint)!=0) return;
            foreach(string stage in Directory.GetDirectories(updates)) {
                if(!Regex.IsMatch(Path.GetFileName(stage),@"\A[0-9a-f]{12}\z") || (File.GetAttributes(stage)&FileAttributes.ReparsePoint)!=0) continue;
                if(!File.Exists(Path.Combine(stage,"installed")) && !AbandonedDownload(stage)) continue;
                try { Directory.Delete(stage,true); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
            try { if(!Directory.EnumerateFileSystemEntries(updates).Any()) Directory.Delete(updates); }
            catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        internal static void InstallReadmes(string root) {
            try {
                foreach(string name in new[]{"Readme-Ru.txt","Readme-eng.txt","Readme-pl.txt"}) {
                    using var source=typeof(Updates).Assembly.GetManifestResourceStream(name);
                    if(source==null) return;
                    using var content=new MemoryStream();
                    source.CopyTo(content);
                    string target=Path.Combine(root,name);
                    byte[] bytes=content.ToArray();
                    if(!File.Exists(target) || !File.ReadAllBytes(target).SequenceEqual(bytes))
                        File.WriteAllBytes(target,bytes);
                }
                File.Delete(Path.Combine(root,"README.txt"));
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        static bool AbandonedDownload(string stage) {
            // Startup holds the application mutex. Never collect a stage handed to the installer.
            try {
                foreach(string entry in Directory.EnumerateFileSystemEntries(stage)) {
                    if((File.GetAttributes(entry)&FileAttributes.ReparsePoint)!=0) return false;
                    if(Path.GetFileName(entry)=="release.zip" && File.Exists(entry)) continue;
                    if(Path.GetFileName(entry)=="payload" && Directory.Exists(entry)) {
                        foreach(string child in Directory.EnumerateFileSystemEntries(entry)) {
                            if((File.GetAttributes(child)&FileAttributes.ReparsePoint)!=0) return false;
                            string name=Path.GetRelativePath(entry,child).Replace('\\','/');
                            if(!Directory.Exists(child)) {
                                if(!Managed(name)) return false;
                                continue;
                            }
                            if(name!=SupportDirectory) return false;
                            foreach(string file in Directory.EnumerateFileSystemEntries(child))
                                if((File.GetAttributes(file)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0 ||
                                    !Managed(name+"/"+Path.GetFileName(file))) return false;
                        }
                        continue;
                    }
                    return false;
                }
                return true;
            } catch(IOException) { return false; } catch(UnauthorizedAccessException) { return false; }
        }
        static void CleanOldSupport(string root) {
            var support=Path.Combine(root,SupportDirectory);
            if(!File.Exists(Path.Combine(support,"Leg.txt")) || !File.Exists(Path.Combine(support,"nvdaControllerClient.dll")) ||
                !File.Exists(Path.Combine(support,"ffmpeg.exe"))) return;
            var libraries=Directory.GetFiles(support).Select(Path.GetFileName).ToArray();
            if(DecoderLibraries.Any(library=>!libraries.Any(file=>file.StartsWith(library+"-",StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(SupportDirectory+"/"+file,DecoderLibraryPattern,RegexOptions.IgnoreCase)))) return;
            foreach(var name in new[]{"nvdaControllerClient.dll","NVDA-LICENSE.txt"}) {
                try { File.Delete(Path.Combine(root,name)); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
            foreach(var directory in new[]{"RadioDecoder","Audio"}) {
                string path=Path.Combine(root,directory);
                if(!Directory.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) continue;
                foreach(string file in Directory.GetFiles(path)) {
                    string name=Path.GetFileName(file);
                    bool obsolete=directory=="Audio" ? name=="SOURCES.txt" : name=="LICENSE.txt" || name=="ffmpeg.exe" ||
                        Regex.IsMatch(SupportDirectory+"/"+name,DecoderLibraryPattern,RegexOptions.IgnoreCase);
                    if(!obsolete) continue;
                    try { File.Delete(file); } catch(IOException) {} catch(UnauthorizedAccessException) {}
                }
                try { if(!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path); }
                catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
        }
        static readonly HttpClient Client=new HttpClient { Timeout=TimeSpan.FromSeconds(15), MaxResponseContentBufferSize=4*1024*1024 };
        static HttpResponseMessage Request(string url,string accept,bool stream=false) {
            var uri=new Uri(url);
            if(uri.Scheme!="https" || (uri.Host!="api.github.com" && uri.Host!="github.com"))
                throw new InvalidDataException("Некорректный адрес GitHub.");
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            request.Headers.UserAgent.ParseAdd("AudioDrive/"+VersionText);
            request.Headers.Accept.ParseAdd(accept);
            request.Headers.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue { NoCache=true, NoStore=true };
            var response=Client.Send(request,stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead);
            try { return response.EnsureSuccessStatusCode(); }
            catch { response.Dispose(); throw; }
        }
        static int ReadChunk(Stream input,byte[] buffer) {
            using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20));
            return input.ReadAsync(buffer,0,buffer.Length,timeout.Token).GetAwaiter().GetResult();
        }
        public static Release Check(string repository) {
            using(var response=Request("https://api.github.com/repos/"+repository+"/releases/latest","application/vnd.github+json"))
            using(var input=new StreamReader(response.Content.ReadAsStream())) {
                var release=JsonSerializer.Deserialize<Release>(input.ReadToEnd());
                return IsNewPublicRelease(release) ? release : null;
            }
        }
        internal static bool IsNewPublicRelease(Release release) {
            Version candidate;
            DateTimeOffset published;
            return release!=null && DateTimeOffset.TryParse(release.published_at,System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal,out published) && published>LastDevelopmentRelease &&
                Version.TryParse(release.tag_name==null ? "" : release.tag_name.TrimStart('v'),out candidate) &&
                candidate>new Version(VersionText);
        }
        internal static Asset FindArchive(Release release) {
            if(release==null) return null;
            var assets=release.assets??new Asset[0];
            var stable=assets.SingleOrDefault(asset=>asset.name==ArchiveName);
            // Keep accepting the versioned alias used by older public releases.
            if(stable!=null || string.IsNullOrEmpty(release.tag_name)) return stable;
            return assets.SingleOrDefault(asset=>asset.name=="AudioDrive-"+release.tag_name.TrimStart('v')+"-Windows-x64.zip");
        }
        public static string Download(string root,Release release,Action<long,long> progress) {
            var asset=FindArchive(release);
            if(asset==null || !Regex.IsMatch(asset.digest??"",@"\Asha256:[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("У релиза нет архива Windows x64 с контрольной суммой.");
            if(asset.size<0 || asset.size>256L*1024*1024) throw new InvalidDataException("Некорректный размер архива обновления.");
            string stage=Path.Combine(root,".updates",Guid.NewGuid().ToString("N").Substring(0,12));
            CheckPath(Path.Combine(root,".updates"));
            Directory.CreateDirectory(stage);
            var zip=Path.Combine(stage,"release.zip");
            try {
                using(var response=Request(asset.browser_download_url,"application/octet-stream",true))
                using(var input=response.Content.ReadAsStream())
                using(var output=File.Create(zip)) {
                    var buffer=new byte[65536];
                    long total=response.Content.Headers.ContentLength is long length && length>0 ? length : asset.size;
                    if(total>256L*1024*1024 || (asset.size>0 && asset.size!=total))
                        throw new InvalidDataException("Размер архива не совпадает с данными релиза.");
                    if(progress!=null) progress(0,total);
                    int count;
                    while((count=ReadChunk(input,buffer))>0) {
                        if(output.Length+count>256*1024*1024) throw new InvalidDataException("Слишком большой архив обновления.");
                        output.Write(buffer,0,count);
                        if(progress!=null) progress(output.Length,total);
                    }
                    if(total>0 && output.Length!=total) throw new InvalidDataException("Архив загружен не полностью.");
                }
                if(progress!=null) progress(-1,0);
                using(var stream=File.OpenRead(zip))
                using(var sha=SHA256.Create()) {
                    var digest="sha256:"+BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
                    if(!string.Equals(digest,asset.digest,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Контрольная сумма архива не совпала.");
                }
                Extract(zip,Path.Combine(stage,"payload"));
                File.Delete(zip);
                File.Copy(Path.Combine(root,"AudioDrive.exe"),Path.Combine(stage,"Updater.exe"));
                return stage;
            } catch {
                try { Directory.Delete(stage,true); } catch(IOException) {} catch(UnauthorizedAccessException) {}
                throw;
            }
        }
        static bool Managed(string name) {
            return AppFiles.Contains(name,StringComparer.OrdinalIgnoreCase) || Regex.IsMatch(name,DecoderLibraryPattern,RegexOptions.IgnoreCase);
        }
        internal static void Extract(string archive,string payload) {
            var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long size=0;
            using(var zip=ZipFile.OpenRead(archive)) foreach(var entry in zip.Entries) {
                string path=entry.FullName.Replace('\\','/');
                if(!path.StartsWith("AudioDrive/",StringComparison.Ordinal)) continue;
                path=path.Substring(11);
                if(!Managed(path)) continue;
                if(entry.Length==0) throw new InvalidDataException("В обновлении найден пустой файл.");
                if(!files.Add(path)) throw new InvalidDataException("Архив содержит повторяющиеся файлы.");
                size+=entry.Length;
                if(size>512L*1024*1024) throw new InvalidDataException("Слишком большой архив обновления.");
                var target=Path.Combine(payload,path);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                entry.ExtractToFile(target);
            }
            ValidateFiles(files);
        }
        public static void StartWorker(string root,string stage) {
            var info=new ProcessStartInfo(Path.Combine(stage,"Updater.exe")) { UseShellExecute=false,WorkingDirectory=stage };
            info.ArgumentList.Add("--apply-update");
            info.ArgumentList.Add(Environment.ProcessId.ToString());
            info.ArgumentList.Add(Path.GetFullPath(root));
            using var process=Process.Start(info)??throw new IOException("Не удалось запустить установщик.");
        }
        public static void Worker(int parentId,string install) {
            GameLanguage.ReadPreference(install);
            try {
                try {
                    using(var parent=Process.GetProcessById(parentId))
                        if(!parent.WaitForExit(30000)) throw new IOException("Игра не закрылась. Обновление отменено.");
                } catch(ArgumentException) {}
                string stage=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
                using var instance=Program.InstanceLock(install);
                if(!Program.TryEnter(instance)) throw new IOException("Игра снова запущена. Закройте её и повторите обновление.");
                try {
                    RecoverInstall(install);
                    Install(install,stage);
                } finally { instance.ReleaseMutex(); }
            } catch(Exception error) {
                Diagnostics.Record(install,"update.install",error);
                MessageBox.Show(GameLanguage.Text("Не удалось установить обновление. ","Could not install the update. ")+InterfaceText.Translate(error.Message),Program.GameName);
                return;
            }
            try {
                using var game=Process.Start(new ProcessStartInfo(Path.Combine(install,"AudioDrive.exe")) {
                    WorkingDirectory=install,UseShellExecute=false
                });
            } catch(Exception error) {
                Diagnostics.Record(install,"update.restart",error);
                MessageBox.Show(GameLanguage.Text("Обновление установлено. Запустите AudioDrive.exe вручную.","The update is installed. Start AudioDrive.exe manually."),Program.GameName);
            }
        }
    }

    sealed class UpdateProgress : Form {
        readonly Button progress=new Button {Text=GameLanguage.Text("Сообщить ход скачивания","Report download progress"),Dock=DockStyle.Bottom};
        readonly Action<string> announce;
        readonly object progressLock=new object();
        long bytes,total;
        bool running=true;
        string stage;
        Exception failure;

        UpdateProgress(string root,Updates.Release release,Action<string> announce) {
            this.announce=announce;
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window;
            progress.AccessibleName=GameLanguage.Text("Скачивание обновления. Пробел сообщает прогресс",
                "Downloading update. Press Space for progress");
            Size=new Size(560,130); StartPosition=FormStartPosition.CenterParent;
            Controls.Add(progress);
            progress.Click+=(s,e)=>ReportProgress();
            Shown+=async (s,e)=>{
                progress.Focus();
                try {
                    stage=await Task.Run(()=>Updates.Download(root,release,Record));
                } catch(Exception error) { failure=error; }
                finally { running=false; Close(); }
            };
            FormClosing+=(s,e)=>{ if(running) e.Cancel=true; };
        }
        void Record(long received,long size) {
            lock(progressLock) { bytes=received; total=size; }
        }
        internal static string ProgressText(long received,long size) {
            if(GameLanguage.Code==GameLanguage.Polish) {
                if(received<0) return "Pobieranie zakończone. Sprawdzam archiwum.";
                if(size>0) return $"Pobrano {Math.Min(100,received*100/size)} procent.";
                if(received==0) return "Łączę się z serwisem GitHub.";
                return $"Pobrano {received/1048576.0:0.0} megabajta.";
            }
            if(GameLanguage.Code==GameLanguage.English) {
                if(received<0) return "Download complete. Checking the archive.";
                if(size>0) return $"Downloaded {Math.Min(100,received*100/size)} percent.";
                if(received==0) return "Connecting to GitHub.";
                return $"Downloaded {received/1048576.0:0.0} megabytes.";
            }
            if(received<0) return "Скачивание завершено. Проверяю архив.";
            if(size>0) return "Скачано "+Math.Min(100,received*100/size)+" процентов.";
            if(received==0) return "Подключаюсь к GitHub.";
            return "Скачано "+(received/1048576.0).ToString("0.0")+" мегабайта.";
        }
        void ReportProgress() {
            string report;
            lock(progressLock) report=ProgressText(bytes,total);
            announce(report);
        }
        bool ReportSpace(Message message) {
            if((message.LParam.ToInt64() & (1L<<30))==0) ReportProgress();
            return true;
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            return key==Keys.Space ? ReportSpace(message) : base.ProcessCmdKey(ref message,key);
        }
        protected override bool ProcessKeyPreview(ref Message message) {
            if(message.Msg==0x100 && (Keys)message.WParam.ToInt32()==Keys.Space && ModifierKeys==Keys.None)
                return ReportSpace(message);
            return base.ProcessKeyPreview(ref message);
        }
        public static string Run(IWin32Window owner,string root,Updates.Release release,Action<string> announce) {
            using(var dialog=new UpdateProgress(root,release,announce)) {
                dialog.ShowDialog(owner);
                if(dialog.failure!=null) throw dialog.failure;
                return dialog.stage;
            }
        }
    }

    sealed class UpdateOffer : Form {
        readonly ListBox versionInfo=new ListBox {Dock=DockStyle.Top,Height=30,IntegralHeight=false};
        readonly Button install=new Button {Text=GameLanguage.Text("Обновить и перезапустить","Update and restart"),Dock=DockStyle.Top};
        readonly Button later=new Button {Text=GameLanguage.Text("Отказаться от обновления","Decline update"),Dock=DockStyle.Top};
        readonly Control[] stops;
        readonly ListBox notes=new MenuListBox {Dock=DockStyle.Fill,IntegralHeight=false,HorizontalScrollbar=true,AccessibleName=GameLanguage.Text("Список изменений","Release notes")};

        UpdateOffer(Updates.Release release,bool hasTrip) {
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window;
            Size=new Size(720,360); StartPosition=FormStartPosition.CenterParent;
            versionInfo.AccessibleName=GameLanguage.Text("Новая версия","New version");
            versionInfo.HorizontalScrollbar=true;
            versionInfo.Items.Add(GameLanguage.Text(
                $"Доступна версия {release.tag_name}. Установлена версия {Updates.VersionText}.",
                $"Version {release.tag_name} is available. Installed version is {Updates.VersionText}.",$"Dostępna jest wersja {release.tag_name}. Zainstalowana wersja: {Updates.VersionText}.")+
                (hasTrip ? GameLanguage.Text(" Текущая поездка завершится при обновлении."," Updating will end the current drive.") : ""));
            versionInfo.SelectedIndex=0;
            install.DialogResult=DialogResult.OK; later.DialogResult=DialogResult.Cancel;
            notes.Items.AddRange(FormatNotes(release.body).Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries));
            notes.SelectedIndex=0;
            install.Dock=later.Dock=DockStyle.Bottom;
            stops=new Control[]{versionInfo,notes,install,later};
            for(int i=0;i<stops.Length;i++) stops[i].TabIndex=i;
            Controls.AddRange(new Control[]{notes,install,later,versionInfo});
            CancelButton=later;
            Shown+=(s,e)=>versionInfo.Focus();
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key==Keys.Left || key==Keys.Right) return true;
            if(key==Keys.Up || key==Keys.Down) {
                int current=Array.IndexOf(stops,ActiveControl);
                if(current<0) current=0;
                int step=key==Keys.Down ? 1 : -1;
                if(ActiveControl==notes) {
                    int row=notes.SelectedIndex+step;
                    if(row>=0 && row<notes.Items.Count) {
                        notes.SelectedIndex=row;
                        return true;
                    }
                }
                var target=stops[(current+step+stops.Length)%stops.Length];
                if(target==notes) notes.SelectedIndex=step>0 ? 0 : notes.Items.Count-1;
                ActiveControl=target;
                return true;
            }
            return base.ProcessCmdKey(ref message,key);
        }
        internal static string FormatNotes(string body) {
            if(string.IsNullOrWhiteSpace(body)) return GameLanguage.Text("Автор релиза не указал список изменений.","The release author did not provide release notes.");
            var sections=Regex.Matches(body,@"(?ms)^#{1,6}[ \t]+(?:\[)?(ru|en|Русский|English)(?:\])?[ \t]*\r?$\n(.*?)(?=^#{1,6}[ \t]+(?:\[)?(?:ru|en|Русский|English)(?:\])?[ \t]*\r?$|\z)",RegexOptions.IgnoreCase);
            if(sections.Count>0) {
                var selected=sections.Cast<Match>().FirstOrDefault(section=>
                    GameLanguage.Code!=GameLanguage.Russian ?
                    section.Groups[1].Value.Equals("en",StringComparison.OrdinalIgnoreCase) ||
                    section.Groups[1].Value.Equals("English",StringComparison.OrdinalIgnoreCase) :
                    section.Groups[1].Value.Equals("ru",StringComparison.OrdinalIgnoreCase) ||
                    section.Groups[1].Value.Equals("Русский",StringComparison.OrdinalIgnoreCase));
                body=(selected??sections[0]).Groups[2].Value;
            }
            return Regex.Replace(body.Trim().Replace("\r\n","\n"),@"(?m)^#{1,6}\s+", "").Replace("\n","\r\n");
        }
        public static bool Confirm(IWin32Window owner,Updates.Release release,bool hasTrip) {
            using(var offer=new UpdateOffer(release,hasTrip)) return offer.ShowDialog(owner)==DialogResult.OK;
        }
    }
}
