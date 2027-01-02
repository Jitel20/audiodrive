using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace AudioDrive {
    [Flags]
    enum DataCategory { Profiles=1, Settings=2, Maps=4, MapCache=8, All=Profiles|Settings|Maps|MapCache }

    static class GameData {
        static readonly Regex Temporary=new Regex(@"\.[a-f0-9]{32}\.(tmp|part)$",RegexOptions.IgnoreCase);
        static readonly Regex CacheFile=new Regex(@"^(?:ferry-osm-[0-9]+\.xml|transport-v1-[a-f0-9]{32}-[12]\.bin|use-v1-[a-f0-9]{32}\.bin|points-v1-[a-f0-9]{64}\.bin(?:\.(?:types|text)-v[0-9]+\.bin)?(?:\.invalid)?|(?:ways|seams)-v[0-9]+-[a-f0-9]+\.bin\.gz|region-v[0-9]+-[a-f0-9]+-[0-2]\.bin(?:\.gz)?|addresses-v[0-9]+-[a-f0-9]+\.bin(?:\.map-v[0-9]+\.gz(?:\.world-v[0-9]+\.(?:bin|gz)(?:\.invalid)?)?|\.places-v[0-9]+\.bin(?:\.(?:types|text)-v[0-9]+\.bin)?|\.text-v[0-9]+\.bin|\.(?:barriers|tracks|acoustic|roads|road-tags|links|transit)-v[0-9]+\.bin)?(?:\.invalid)?)$",RegexOptions.IgnoreCase);

        static readonly Regex CacheScratch=new Regex(@"^ad-cache-[a-f0-9]{32}\.tmp$",RegexOptions.IgnoreCase);
        internal static string CacheTemporary(string target) {
            if(MapPreparation.ScratchPrefix is string token)
                return Path.Combine(Path.GetDirectoryName(target),"ad-cache-"+token+Guid.NewGuid().ToString("N").Substring(16)+".tmp");
            return IndexDirectory.Temporary(target);
        }
        internal static string[] Clear(string root,DataCategory category) {
            var errors=new List<string>();
            if((category&DataCategory.Profiles)!=0)
                lock(ProfileStore.Gate) {
                    ProfileStore.Invalidate(root);
                    ClearFiles(root,name=>Matches(name,ProfileStore.Name) || Matches(name,ProfileStore.Name+".bak") ||
                    Matches(name,ProfileStore.Name+"-journal") || Matches(name,ProfileStore.Name+"-wal") ||
                    Matches(name,ProfileStore.Name+"-shm") || Matches(name,"Drivers.json") || Matches(name,"Drivers.json.bak1") || Matches(name,"Drivers.json.bak2") || Matches(name,"Drivers.json.bak3"),errors);
                }
            if((category&DataCategory.Settings)!=0) {
                ClearFiles(root,name=>Matches(name,"SpeechSettings.ini") || Matches(name,"LandmarkSettings.ini") ||
                    name.Equals("LandmarkSettings.ini.tmp",StringComparison.OrdinalIgnoreCase) ||
                    Matches(name,"Language.txt") || Matches(name,"Language.txt.tmp"),errors);
                ClearFiles(Path.Combine(root,"Maps"),name=>Matches(name,"MapSource.txt"),errors);
            }
            if((category&DataCategory.Maps)!=0) {
                foreach(var folder in new[]{"Maps","Карты"})
                    ClearFiles(Path.Combine(root,folder),name=>{
                        string original=Temporary.Replace(name,"");
                        return original.EndsWith(".osm",StringComparison.OrdinalIgnoreCase) ||
                            original.EndsWith(".pbf",StringComparison.OrdinalIgnoreCase) ||
                            Matches(name,"ExternalMaps.txt") || Matches(name,"DisabledMaps.txt") || Matches(name,"Внешние карты.txt");
                    },errors);
            }
            if((category&DataCategory.MapCache)!=0)
                ClearFiles(Path.Combine(root,"MapCache"),name=>CacheScratch.IsMatch(name) || CacheFile.IsMatch(Temporary.Replace(name,"")),errors);
            return errors.ToArray();
        }

        internal static void RemoveLegacyIndexes(string root) {
            ClearFiles(Path.Combine(root,"MapCache"),name=>{
                string file=Temporary.Replace(name,"");
                return CacheFile.IsMatch(file) && Regex.IsMatch(file,@"^(?:addresses-v[0-9]|region-v[0-5]|(?:ways|seams)-v1)-",RegexOptions.IgnoreCase);
            },new List<string>());
        }

        // Only expire whole inactive index families. Regional imports can still be reused.
        internal static void RetireIndexes(string active) {
            try {
                var folder=Path.GetDirectoryName(active);
                if(!string.Equals(Path.GetFileName(folder),"MapCache",StringComparison.OrdinalIgnoreCase) ||
                   (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0) return;
                var current=Path.GetFileName(active);
                var sources=Directory.GetFiles(folder,"addresses-*.bin*").Select(p=>new FileInfo(p))
                    .Where(f=>CacheFile.IsMatch(f.Name)).GroupBy(f=>f.Name.Substring(0,f.Name.IndexOf(".bin",StringComparison.OrdinalIgnoreCase)+4),StringComparer.OrdinalIgnoreCase);
                var cutoff=DateTime.UtcNow.AddDays(-30);
                foreach(var group in sources) {
                    bool same=string.Equals(group.Key,current,StringComparison.OrdinalIgnoreCase);
                    if(!same && group.Any(f=>f.LastWriteTimeUtc>=cutoff)) continue;
                    foreach(var file in group) {
                        if(same) {
                            bool oldWorld=file.Name.Contains(".world-v") && !file.Name.EndsWith(WorldCache.Suffix,StringComparison.OrdinalIgnoreCase) &&
                                !file.Name.EndsWith(WorldCache.Suffix+".invalid",StringComparison.OrdinalIgnoreCase);
                            bool oldPlaces=file.Name.EndsWith(".places-v1.bin.types-v8.bin",StringComparison.OrdinalIgnoreCase) &&
                                File.Exists(active+".places-v1.bin"+PlaceSearchIndex.Suffix);
                            bool oldAddresses=file.Name.Equals(current+".text-v1.bin",StringComparison.OrdinalIgnoreCase) &&
                                File.Exists(active+TextSearchIndex.Suffix);
                            if(!oldWorld && !oldPlaces && !oldAddresses) continue;
                        }
                        if((file.Attributes&FileAttributes.ReparsePoint)==0) file.Delete();
                    }
                }
                RetireUnusedParts(folder,cutoff);
                if(File.Exists(active) && File.GetLastWriteTimeUtc(active)<DateTime.UtcNow.AddDays(-1))
                    File.SetLastWriteTimeUtc(active,DateTime.UtcNow);
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }

        // An old region can still serve several active combinations. Only collect
        // orphaned files after retiring expired selections and checking every owner.
        static void RetireUnusedParts(string folder,DateTime cutoff) {
            var stale=new DirectoryInfo(folder).GetFiles("points-v1-*.bin")
                .Where(f=>CacheFile.IsMatch(f.Name) && f.LastWriteTimeUtc<cutoff &&
                    (f.Attributes&FileAttributes.ReparsePoint)==0).ToArray();
            if(stale.Length==0) return;
            var live=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string path in Directory.EnumerateFiles(folder,"addresses-*.bin")) {
                string name=Path.GetFileName(path);
                if(!CacheFile.IsMatch(name) || !(name.IndexOf('.')==name.Length-4 ||
                    name.EndsWith(".places-v1.bin",StringComparison.OrdinalIgnoreCase))) continue;
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) return;
                try { AddressStore.CollectReferences(path,live); }
                catch(InvalidDataException) { return; }
            }
            foreach(var file in stale)
                if(!live.Contains(file.Name.Split('.')[0])) file.Delete();
        }

        static bool Matches(string name,string file) {
            return Temporary.Replace(name,"").Equals(file,StringComparison.OrdinalIgnoreCase);
        }

        static void ClearFiles(string folder,Func<string,bool> selected,List<string> errors) {
            try {
                if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0) {
                    errors.Add("Пропущена папка-ссылка "+folder+".");
                    return;
                }
                foreach(var file in Directory.GetFiles(folder)) {
                    if(!selected(Path.GetFileName(file))) continue;
                    try { File.Delete(file); }
                    catch(IOException error) { errors.Add(error.Message); }
                    catch(UnauthorizedAccessException error) { errors.Add(error.Message); }
                }
            } catch(FileNotFoundException) {}
            catch(DirectoryNotFoundException) {}
            catch(IOException error) { errors.Add(error.Message); }
            catch(UnauthorizedAccessException error) { errors.Add(error.Message); }
        }
    }
}
