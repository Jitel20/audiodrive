using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace AudioDrive {
    // The game only opens completed snapshots. A cold or damaged region is
    // prepared separately, so its temporary graph never shares the game heap.
    internal sealed class MapPreparation {
        [ThreadStatic] static MapPreparation current;
        internal static MapPreparation Current => current;
        internal static string ScratchPrefix;
        internal sealed class CacheMiss : Exception {
            internal CacheMiss(Exception inner=null) : base("Map cache unavailable",inner) {}
        }
        sealed record Request(string[] Files,string Index,bool Local,long Limit,string Token);
        sealed record Message(string Kind,string Text=null,string File=null);
        readonly long? ceiling;
        readonly List<Stream> temporaryLinks=new();
        readonly HashSet<string> requestedIndexes=new(StringComparer.OrdinalIgnoreCase);
        internal void MissingIndex(string path) {
            // Search indexes are optional. If the worker could not replace one,
            // keep the existing scan fallback instead of retrying indefinitely.
            if(requestedIndexes.Add(path)) throw new CacheMiss();
            throw new InvalidDataException("Search index unavailable");
        }
        internal Stream SpoolLinks(Stream source,int bytes) {
            var stream=MapImport.OpenWaySpool();
            temporaryLinks.Add(stream);
            byte[] buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
            try {
                while(bytes>0) {
                    int count=Math.Min(bytes,buffer.Length);
                    source.ReadExactly(buffer,0,count);
                    stream.Write(buffer,0,count);
                    bytes-=count;
                }
                stream.Position=0;
                return stream;
            } finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
        }
        internal bool SingleRegion {get;private set;}
        internal int Builds {get;private set;}
        internal MapPreparation(long maximum=long.MaxValue) {
            if(MapMemory.Enabled) ceiling=Math.Min(maximum,MapMemory.Ceiling());
        }
        internal World Open(string[] files,Action<string> progress,Dictionary<string,string> sides,
            Dictionary<string,string> labels,string index) {
            if(current!=null || !AddressStore.IsManaged(index)) throw new InvalidOperationException();
            SingleRegion=files.Length==1;
            current=this;
            try {
                Check();
                var result=MapImport.Load(files,double.NaN,0,progress,sides,labels,index);
                Check();
                return result;
            } catch(OutOfMemoryException error) { throw new MapMemoryException(error); }
            finally {
                current=null;
                foreach(var stream in temporaryLinks) stream.Dispose();
                temporaryLinks.Clear();
                requestedIndexes.Clear();
            }
        }
        internal void Check(long required=0) {
            if(!ceiling.HasValue || required<=ceiling.Value-MapMemory.PrivateBytes()) return;
            GC.Collect(GC.MaxGeneration,GCCollectionMode.Aggressive,true,true);
            if(required>ceiling.Value-MapMemory.PrivateBytes()) throw new MapMemoryException();
        }
        internal void Build(string[] files,string index,Action<string> progress) {
            // A failed probe can leave a partly decoded region awaiting collection.
            long limit=0;
            if(ceiling.HasValue) {
                MapMemory.CollectBeforeLoad();
                limit=Math.Min(ceiling.Value,MapMemory.Ceiling())-MapMemory.PrivateBytes();
                if(limit<256*MapMemory.MiB) throw new MapMemoryException();
            }
            string token=Guid.NewGuid().ToString("N").Substring(0,16);
            var request=new Request(files,index,MapNames.LocalNames,limit,token);
            var start=new ProcessStartInfo {
                FileName=System.Reflection.Assembly.GetEntryAssembly()==typeof(Program).Assembly &&
                    !string.Equals(Path.GetFileName(Environment.ProcessPath),"dotnet.exe",StringComparison.OrdinalIgnoreCase)
                    ? Environment.ProcessPath : Path.Combine(AppContext.BaseDirectory,"AudioDrive.exe"),
                WorkingDirectory=AppContext.BaseDirectory,
                UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,
                StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8
            };
            start.ArgumentList.Add("--prepare-maps");
            ConfigureRuntime(start,limit);
            using var job=MapMemory.CreateJob(limit);
            using var child=Process.Start(start);
            Builds++;
            Message result=null;
            try {
                MapMemory.Attach(job,child);
                child.StandardInput.WriteLine(JsonSerializer.Serialize(request));
                child.StandardInput.Close();
                string line;
                while((line=child.StandardOutput.ReadLine())!=null) {
                    var message=JsonSerializer.Deserialize<Message>(line);
                    if(message.Kind=="progress") progress(message.Text);
                    else result=message;
                }
                child.WaitForExit();
                if(result?.Kind=="memory" || child.ExitCode is -2147024882 or -1073741801 or -1073741523)
                    throw new MapMemoryException();
                if(result==null || child.ExitCode!=0)
                    throw new IOException(GameLanguage.Text("Процесс подготовки карт прерван. Попробуйте включить меньше регионов.",
                        "Map preparation stopped unexpectedly. Try enabling fewer regions.")+" ("+child.ExitCode+")");
                switch(result.Kind) {
                    case "ready": return;
                    case "busy": throw new CacheBusyException(null);
                    case "invalid": throw new InvalidDataException(result.Text);
                    case "source" when files.Contains(result.File,StringComparer.OrdinalIgnoreCase):
                        throw new MapFileException(result.File,new IOException(result.Text));
                    default: throw new IOException(result.Text);
                }
            } finally {
                if(!child.HasExited) { child.Kill(); child.WaitForExit(); }
                // A forced termination cannot run the worker's own finally blocks.
                try {
                    foreach(var path in Directory.EnumerateFiles(Path.GetDirectoryName(index),"ad-cache-"+token+"*.tmp"))
                        File.Delete(path);
                } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
        }

        internal static void ConfigureRuntime(ProcessStartInfo start,long limit) {
            if(limit==0) return;
            // Leave room inside the job for the runtime, native decoders and stacks.
            start.Environment["DOTNET_GCHeapHardLimit"]=MapMemory.ManagedHeapLimit(limit).ToString("X",CultureInfo.InvariantCulture);
            start.Environment["DOTNET_GCConserveMemory"]="4";
        }

        // Runs before the instance lock and touches neither the player profile nor
        // the UI. Do not start any import until the parent has assigned the job.
        internal static int Worker() {
            using var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8);
            using var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)) {AutoFlush=true};
            void Send(Message message) => output.WriteLine(JsonSerializer.Serialize(message));
            string line=input.ReadLine();
            if(string.IsNullOrEmpty(line)) return 1;
            try {
                var request=JsonSerializer.Deserialize<Request>(line);
                string root=AppContext.BaseDirectory;
                GameLanguage.ReadPreference(root);
                MapNames.LocalNames=request.Local;
                var manager=new MapManager(root);
                var files=request.Files;
                var labels=manager.Labels();
                var sides=manager.DrivingSides();
                if(files.Length==0 || files.Any(file=>!labels.ContainsKey(file)) ||
                    files.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length ||
                    request.Token.Length!=16 || !request.Token.All(Uri.IsHexDigit)) return 1;
                string index=AddressStore.CachePath(root,files,labels,sides);
                if(!StringComparer.OrdinalIgnoreCase.Equals(index,request.Index))
                    throw new IOException(GameLanguage.Text("Список карт или их содержимое изменились. Откройте карты заново.",
                        "The selected maps or their contents have changed. Please reopen the maps."));
                ScratchPrefix=request.Token;
                MapMemory.ConfigureWorker(request.Limit);
                // Keep the large-map disk format even without a process budget.
                long threshold=request.Limit==0 ? 48*MapMemory.MiB :
                    Math.Clamp(request.Limit/64,8*MapMemory.MiB,48*MapMemory.MiB);
                MapImport.LoadFlat(files,double.NaN,0,text=>Send(new Message("progress",text)),sides,labels,index,threshold,prepareOnly:true);
                Send(new Message("ready"));
            } catch(Exception error) {
                if(error.GetBaseException() is OutOfMemoryException) Send(new Message("memory"));
                else if(error is CacheBusyException || CacheBusyException.Locked(error.GetBaseException())) Send(new Message("busy"));
                else if(error.GetBaseException() is IOException io && (io.HResult & 0xffff) is 39 or 112)
                    Send(new Message("error",GameLanguage.Text("Недостаточно места для подготовки карт. Освободите место на диске с игрой и на диске временных файлов.",
                        "There isn't enough disk space to prepare the maps. Free up space on the game drive and the temporary files drive.")));
                else if(error is MapFileException source) Send(new Message("source",source.InnerException.Message,source.FilePath));
                else if(error is InvalidDataException) Send(new Message("invalid",error.Message));
                else {
                    Diagnostics.Record(AppContext.BaseDirectory,"maps.prepare",error);
                    Send(new Message("error",error.Message));
                }
            }
            return 0;
        }
    }
}
