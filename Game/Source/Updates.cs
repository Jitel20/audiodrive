using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace AudioDrive {
    static class Updates {
        public const string VersionText="0.29";
        const string RepositoryFile="UpdateRepository.txt";
        static readonly string[] AppFiles={"AudioDrive.exe","nvdaControllerClient.dll","NVDA-LICENSE.txt",
            "README.txt","Countries.tsv","Regions.tsv","demo.osm","junction-course.osm","UpdateRepository.txt"};
        public sealed class Release {
            public string tag_name { get; set; }
            public Asset[] assets { get; set; }
        }
        public sealed class Asset {
            public string name { get; set; }
            public string digest { get; set; }
            public string browser_download_url { get; set; }
        }
        public static string Repository(string root) {
            var path=Path.Combine(root,RepositoryFile);
            if(!File.Exists(path)) return null;
            var value=File.ReadAllText(path).Trim();
            return Regex.IsMatch(value,@"\A[A-Za-z0-9-]+/[A-Za-z0-9_.-]+\z") && !value.EndsWith("/.") && !value.EndsWith("/..") ? value : null;
        }
        static HttpWebRequest Request(string url,string accept) {
            var uri=new Uri(url);
            if(uri.Scheme!="https" || (uri.Host!="api.github.com" && uri.Host!="github.com"))
                throw new InvalidDataException("Некорректный адрес GitHub.");
            ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
            var request=(HttpWebRequest)WebRequest.Create(uri);
            request.UserAgent="AudioDrive/"+VersionText;
            request.Accept=accept;
            request.Timeout=15000;
            request.ReadWriteTimeout=20000;
            return request;
        }
        public static Release Check(string repository) {
            using(var response=Request("https://api.github.com/repos/"+repository+"/releases/latest","application/vnd.github+json").GetResponse())
            using(var input=new StreamReader(response.GetResponseStream())) {
                var release=new JavaScriptSerializer().Deserialize<Release>(input.ReadToEnd());
                Version candidate;
                return release!=null && Version.TryParse(release.tag_name==null ? "" : release.tag_name.TrimStart('v'),out candidate)
                    && candidate>new Version(VersionText) ? release : null;
            }
        }
        public static string Download(string root,Release release) {
            var asset=(release.assets??new Asset[0]).SingleOrDefault(a=>a.name=="AudioDrive-"+release.tag_name.TrimStart('v')+"-Windows-x64.zip");
            if(asset==null || !Regex.IsMatch(asset.digest??"",@"\Asha256:[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("У релиза нет архива Windows x64 с контрольной суммой.");
            string stage=Path.Combine(root,".updates",Guid.NewGuid().ToString("N").Substring(0,12));
            Directory.CreateDirectory(stage);
            var zip=Path.Combine(stage,"release.zip");
            try {
                using(var response=Request(asset.browser_download_url,"application/octet-stream").GetResponse())
                using(var input=response.GetResponseStream())
                using(var output=File.Create(zip)) {
                    var buffer=new byte[65536];
                    int count;
                    while((count=input.Read(buffer,0,buffer.Length))>0) {
                        if(output.Length+count>256*1024*1024) throw new InvalidDataException("Слишком большой архив обновления.");
                        output.Write(buffer,0,count);
                    }
                }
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
            if(AppFiles.Contains(name,StringComparer.OrdinalIgnoreCase)) return true;
            return Regex.IsMatch(name,@"\AAudio/(?:[A-Za-z0-9_-]+\.wav|SOURCES\.txt)\z",RegexOptions.IgnoreCase);
        }
        internal static void Extract(string archive,string payload) {
            var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long size=0;
            using(var zip=ZipFile.OpenRead(archive)) foreach(var entry in zip.Entries) {
                string path=entry.FullName.Replace('\\','/');
                if(!path.StartsWith("AudioDrive/",StringComparison.Ordinal)) continue;
                path=path.Substring(11);
                if(!Managed(path)) continue;
                if(!files.Add(path)) throw new InvalidDataException("Архив содержит повторяющиеся файлы.");
                size+=entry.Length;
                if(size>512L*1024*1024) throw new InvalidDataException("Слишком большой архив обновления.");
                var target=Path.Combine(payload,path);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                entry.ExtractToFile(target);
            }
            if(AppFiles.Any(file=>!files.Contains(file)) || !files.Contains("Audio/engine-idle.wav"))
                throw new InvalidDataException("Обновление не содержит все обязательные файлы игры.");
        }
        public static void StartWorker(string root,string stage) {
            var info=new ProcessStartInfo(Path.Combine(stage,"Updater.exe"),
                "--apply-update "+Process.GetCurrentProcess().Id+" \""+root.TrimEnd('\\')+"\"") {UseShellExecute=false};
            using(var process=Process.Start(info)) {}
        }
        internal static void Install(string root,string stage) {
            string payload=Path.Combine(stage,"payload"),backup=Path.Combine(stage,"backup");
            var changed=new List<Tuple<string,string>>();
            try {
                foreach(var source in Directory.EnumerateFiles(payload,"*",SearchOption.AllDirectories)
                    .OrderBy(path=>Path.GetFileName(path).Equals("AudioDrive.exe",StringComparison.OrdinalIgnoreCase) ? 1 : 0)) {
                    string relative=source.Substring(payload.Length+1).Replace('\\','/');
                    if(!Managed(relative)) continue;
                    var target=Path.Combine(root,relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    if(File.Exists(target)) {
                        var original=Path.Combine(backup,relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(original));
                        File.Replace(source,target,original,true);
                        changed.Add(Tuple.Create(target,original));
                    } else {
                        File.Move(source,target);
                        changed.Add(Tuple.Create(target,(string)null));
                    }
                }
            } catch(Exception error) {
                var failures=new List<Exception>();
                foreach(var item in Enumerable.Reverse(changed)) try {
                    if(item.Item2==null) File.Delete(item.Item1);
                    else File.Replace(item.Item2,item.Item1,null,true);
                } catch(Exception rollbackError) { failures.Add(rollbackError); }
                if(failures.Count>0) throw new AggregateException("Не удалось восстановить все файлы. Копия в "+backup,
                    new[] {error}.Concat(failures));
                throw;
            }
        }
        public static void Worker(int parentId,string install) {
            try {
                try {
                    using(var parent=Process.GetProcessById(parentId))
                        if(!parent.WaitForExit(30000)) throw new IOException("Игра не закрылась. Обновление отменено.");
                } catch(ArgumentException) {}
                string stage=AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                Install(install,stage);
                try { Directory.Delete(Path.Combine(stage,"backup"),true); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            } catch(Exception error) {
                MessageBox.Show("Не удалось установить обновление. "+error.Message,"Аудиодороги");
                return;
            }
            Process.Start(Path.Combine(install,"AudioDrive.exe"));
        }
    }
}
