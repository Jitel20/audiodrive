using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace AudioDrive {
    sealed class AudioArchive {
        const int Magic=0x31444141;
        static readonly object sync=new object();
        static readonly Dictionary<string,AudioArchive> caches=new Dictionary<string,AudioArchive>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,short[]> sounds=new Dictionary<string,short[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,int> channels=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        static byte[] Key() {
            using(var sha=SHA512.Create()) return sha.ComputeHash(Encoding.UTF8.GetBytes("AudioDrive/AudioArchive/2026/3a4d9a20ccf8bca6"));
        }
        internal static byte[] Decrypt(byte[] envelope) {
            if(envelope.Length<64) throw new InvalidDataException("Звуковой контейнер повреждён.");
            byte[] key=Key();
            int authenticated=envelope.Length-32;
            using(var mac=new HMACSHA256(key.Skip(32).ToArray())) {
                byte[] actual=mac.ComputeHash(envelope,0,authenticated);
                int difference=0;
                for(int i=0;i<32;i++) difference|=actual[i]^envelope[authenticated+i];
                if(difference!=0) throw new InvalidDataException("Звуковой контейнер не прошёл проверку целостности.");
            }
            using(var aes=Aes.Create()) {
                aes.Key=key.Take(32).ToArray(); aes.IV=envelope.Take(16).ToArray();
                using(var decrypt=aes.CreateDecryptor()) return decrypt.TransformFinalBlock(envelope,16,authenticated-16);
            }
        }
        sealed class Entry {
            public string Name;
            public int Channels,Offset,Length;
        }
        void Decode(string decoder,byte[] compressed,int count,IEnumerable<Entry> entries) {
            using(var process=new Process {StartInfo=new ProcessStartInfo(decoder,"-nostdin -v error -f ogg -i pipe:0 -ac "+count+" -ar 22050 -f s16le pipe:1") {
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true }}) {
                process.Start();
                var errors=process.StandardError.ReadToEndAsync();
                var input=Task.Run(()=>{using var stream=process.StandardInput.BaseStream; stream.Write(compressed);});
                using var deadline=new System.Threading.Timer(_=>{
                    try { process.Kill(); } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {}
                },null,60000,System.Threading.Timeout.Infinite);
                try {
                    var output=process.StandardOutput.BaseStream;
                    var padding=new byte[4096];
                    int position=0;
                    foreach(var entry in entries.Where(e=>e.Channels==count).OrderBy(e=>e.Offset)) {
                        if(entry.Offset<position || entry.Length<0 || entry.Length%2!=0 ||
                            (long)entry.Offset+entry.Length>512L*1024*1024)
                            throw new InvalidDataException("Некорректная длина звука "+entry.Name);
                        while(position<entry.Offset) {
                            int skip=Math.Min(padding.Length,entry.Offset-position);
                            output.ReadExactly(padding.AsSpan(0,skip));
                            position+=skip;
                        }
                        var clip=GC.AllocateUninitializedArray<short>(entry.Length/2);
                        output.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(clip.AsSpan()));
                        position+=entry.Length;
                        sounds.Add(entry.Name,clip);
                        channels.Add(entry.Name,count);
                    }
                    output.CopyTo(Stream.Null);
                    process.WaitForExit();
                    if(process.ExitCode!=0) throw new InvalidDataException("Не удалось декодировать звуки: "+errors.GetAwaiter().GetResult());
                } finally {
                    if(!process.HasExited) process.Kill();
                    try { input.GetAwaiter().GetResult(); } catch(IOException) when(process.HasExited && process.ExitCode!=0) {}
                }
            }
        }
        AudioArchive(Stream resource,string decoder) {
            var envelope=GC.AllocateUninitializedArray<byte>(checked((int)resource.Length));
            resource.ReadExactly(envelope);
            using(var reader=new BinaryReader(new MemoryStream(Decrypt(envelope)))) {
                if(reader.ReadInt32()!=Magic) throw new InvalidDataException("Неизвестный звуковой контейнер.");
                int count=reader.ReadInt32();
                if(count<1 || count>2000) throw new InvalidDataException("Некорректный каталог звуков.");
                var entries=new Entry[count];
                for(int i=0;i<count;i++) entries[i]=new Entry {Name=reader.ReadString(),Channels=reader.ReadInt32(),Offset=reader.ReadInt32(),Length=reader.ReadInt32()};
                for(int group=1;group<=2;group++) {
                    int length=reader.ReadInt32();
                    if(length<1 || length>100*1024*1024) throw new InvalidDataException("Некорректный звуковой поток.");
                    Decode(decoder,reader.ReadBytes(length),group,entries);
                }
                if(sounds.Count!=entries.Length) throw new InvalidDataException("Неполный звуковой каталог.");
            }
        }
        internal static AudioArchive Open(string folder) {
            string root=Path.GetFullPath(Path.Combine(folder,".."));
            lock(sync) {
                AudioArchive result;
                if(caches.TryGetValue(root,out result)) return result;
                string decoder=Updates.DecoderPath(root);
                if(!File.Exists(decoder)) return null;
                using(var resource=typeof(AudioArchive).Assembly.GetManifestResourceStream("Audio.dat")) {
                    if(resource==null) return null;
                    result=new AudioArchive(resource,decoder);
                    caches.Add(root,result);
                    return result;
                }
            }
        }
        internal short[] Read(string name,int channelCount,int secondsLimit) {
            short[] clip;
            int count;
            return sounds.TryGetValue(name,out clip) && channels.TryGetValue(name,out count) && count==channelCount &&
                clip.Length<=22050L*count*secondsLimit ? clip : new short[0];
        }
        internal IEnumerable<string> Names { get { return sounds.Keys; } }
        internal static void CleanLegacy(string root) {
            if(Directory.Exists(Path.Combine(root,"Source"))) return;
            string folder=Path.Combine(root,"Audio");
            if(!Directory.Exists(folder) || (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0) return;
            AudioArchive archive=Open(folder);
            if(archive==null) return;
            foreach(string name in archive.Names) {
                try { File.Delete(Path.Combine(folder,name+".wav")); }
                catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
            try { if(!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); }
            catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
    }
}
