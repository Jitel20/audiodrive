using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace AudioDrive {
    [Flags]
    enum DataCategory { Profiles=1, Settings=2, Maps=4, MapCache=8, All=Profiles|Settings|Maps|MapCache }

    static class GameData {
        static readonly Regex Temporary=new Regex(@"\.[a-f0-9]{32}\.(tmp|part)$",RegexOptions.IgnoreCase);
        static readonly Regex CacheFile=new Regex(@"^(?:region-v[0-9]+-[a-f0-9]+-[0-2]\.bin(?:\.gz)?|addresses-v[0-9]+-[a-f0-9]+\.bin(?:\.map-v[0-9]+\.gz(?:\.world-v[0-9]+\.(?:bin|gz))?|\.places-v[0-9]+\.bin(?:\.(?:types|text)-v[0-9]+\.bin)?|\.text-v[0-9]+\.bin|\.(?:barriers|tracks|acoustic|roads|road-tags)-v[0-9]+\.bin)?)$",RegexOptions.IgnoreCase);

        internal static string[] Clear(string root,DataCategory category) {
            var errors=new List<string>();
            if((category&DataCategory.Profiles)!=0)
                ClearFiles(root,name=>Matches(name,"Drivers.json"),errors);
            if((category&DataCategory.Settings)!=0) {
                ClearFiles(root,name=>Matches(name,"SpeechSettings.ini") || Matches(name,"LandmarkSettings.ini") ||
                    name.Equals("LandmarkSettings.ini.tmp",StringComparison.OrdinalIgnoreCase),errors);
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
                ClearFiles(Path.Combine(root,"MapCache"),name=>CacheFile.IsMatch(Temporary.Replace(name,"")),errors);
            return errors.ToArray();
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
