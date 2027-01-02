using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace AudioDrive {
    internal static class GameLanguage {
        internal const string Russian="ru", English="en";
        internal static string Choice { get; private set; }
        static readonly CultureInfo RussianCulture=CultureInfo.GetCultureInfo("ru-RU");
        static readonly CultureInfo EnglishCulture=CultureInfo.GetCultureInfo("en-US");
        internal static CultureInfo Culture => Code==English ? EnglishCulture : RussianCulture;
        internal static StringComparer Alphabetical => StringComparer.Create(Culture,true);
        internal static string Code => Choice??Russian;
        static readonly string RussianRegion=new RegionInfo(RussianCulture.Name).TwoLetterISORegionName;
        static readonly string EnglishRegion=new RegionInfo(EnglishCulture.Name).TwoLetterISORegionName;
        internal static string Region => Code==English ? EnglishRegion : RussianRegion;

        const string SettingsFile="SpeechSettings.ini";
        const string Key="GameLanguage=";
        // Startup errors and the separate updater can precede the instance lock.
        // Read the preference without migrating files in either case.
        internal static void ReadPreference(string root) {
            try { Load(root,migrate:false); }
            catch(IOException) { Choice=null; }
            catch(UnauthorizedAccessException) { Choice=null; }
        }
        internal static void Load(string root,bool migrate=true) {
            string settings=Path.Combine(root,SettingsFile);
            string legacy=Path.Combine(root,"Language.txt");
            string value=null;
            if(File.Exists(settings))
                foreach(string line in File.ReadLines(settings))
                    if(line.StartsWith(Key,StringComparison.Ordinal)) value=line.Substring(Key.Length).Trim();
            Choice=value is Russian or English ? value : null;
            if(!File.Exists(legacy)) return;
            if(Choice==null) {
                value=File.ReadAllText(legacy).Trim();
                if(value is Russian or English) {
                    Choice=value;
                    if(migrate) Save(root,value);
                }
            }
            if(migrate && Choice!=null) File.Delete(legacy);
        }

        internal static void UseForSession(string code) {
            if(code is not (Russian or English)) throw new ArgumentOutOfRangeException(nameof(code));
            Choice=code;
        }

        internal static void Save(string root,string code) {
            if(code is not (Russian or English)) throw new ArgumentOutOfRangeException(nameof(code));
            string path=Path.Combine(root,SettingsFile);
            string[] lines=File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>();
            var updated=new List<string>();
            foreach(string line in lines)
                if(!line.StartsWith(Key,StringComparison.Ordinal)) updated.Add(line);
            updated.Add(Key+code);
            string pending=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllLines(pending,updated);
                File.Move(pending,path,true);
                Choice=code;
            } finally { File.Delete(pending); }
        }
        internal static string Text(string russian,string english) => Code==English?english:russian;

        internal static Dictionary<string,string[]> LocalizedRows(string name,int columns,int keyColumn,bool loadRegardlessOfLanguage=false) {
            var rows=new Dictionary<string,string[]>(StringComparer.Ordinal);
            if(Code!=English && !loadRegardlessOfLanguage) return rows;
            using var stream=typeof(GameLanguage).Assembly.GetManifestResourceStream(name);
            if(stream==null) return rows;
            using var reader=new StreamReader(stream);
            while(reader.ReadLine() is string line) {
                if(line.StartsWith('#')) continue;
                var fields=line.Split('\t');
                if(fields.Length!=columns || Array.Exists(fields,string.IsNullOrWhiteSpace)) continue;
                rows.Add(fields[keyColumn],fields);
            }
            return rows;
        }

        internal static string ClockTime(DateTimeOffset time,bool twelveHour,bool seconds=false,bool hourOnly=false) {
            string format=twelveHour ? "h" : "HH";
            if(!hourOnly) format+=seconds ? ":mm:ss" : ":mm";
            if(!twelveHour) return time.ToString(format,Culture);
            if(Code==English) return time.ToString(format+" tt",Culture);
            return time.ToString(format,Culture)+(time.Hour<12 ? " до полудня" : " после полудня");
        }

        internal static string Meters(double distance, int decimals=0, bool shortRussian=false) {
            double value=Math.Round(distance,decimals);
            double n=Math.Abs(value);
            string unit;
            if(Code==English) unit=n==1 ? "meter" : "meters";
            else if(shortRussian) unit="м";
            else if(n!=Math.Truncate(n)) unit="метра";
            else if(n%100 is >=11 and <=14) unit="метров";
            else unit=(n%10) switch { 1=>"метр", >=2 and <=4=>"метра", _=>"метров" };
            return value.ToString(Culture)+" "+unit;
        }

        // The local-name preference applies to place names, not explanatory prose.
        internal static string PointDescription(Dictionary<string,string> tags) {
            if(tags==null) return "";
            string description=MapTranslation(tags,"description");
            if(string.IsNullOrWhiteSpace(description) && Code!=English)
                description=MapLocation.Tag(tags,"description:en");
            if(string.IsNullOrWhiteSpace(description)) description=MapLocation.Tag(tags,"description");
            return string.IsNullOrWhiteSpace(description) && Code==English ? MapLocation.Tag(tags,"description:ru") : description;
        }

        internal static bool Matches(string language) =>
            string.Equals(language,Code,StringComparison.OrdinalIgnoreCase) ||
            string.Equals(language,Culture.Name,StringComparison.OrdinalIgnoreCase);

        // Avoid constructing translated tag keys for every OSM object.
        static readonly Dictionary<string,(string Ru,string RegionalRu,string En,string RegionalEn)> MapKeys=MakeKeys();
        static Dictionary<string,(string,string,string,string)> MakeKeys() {
            var result=new Dictionary<string,(string,string,string,string)>(StringComparer.Ordinal);
            foreach(string key in new[]{"name","description","addr:street","addr:place","addr:city","addr:town","addr:village","addr:hamlet"})
                result.Add(key,(key+":"+Russian,key+":"+RussianCulture.Name,key+":"+English,key+":"+EnglishCulture.Name));
            return result;
        }
        internal static string MapTranslation(Dictionary<string,string> tags,string key) => MapTranslation(tags,key,out _);
        internal static string MapTranslation(Dictionary<string,string> tags,string key,out string englishKey) {
            bool english=Code==English;
            if(!MapKeys.TryGetValue(key,out var fields)) {
                englishKey=key+":"+English;
                string other=MapLocation.Tag(tags,key+":"+Code);
                return string.IsNullOrWhiteSpace(other) ? MapLocation.Tag(tags,key+":"+Culture.Name) : other;
            }
            englishKey=fields.En;
            string name=MapLocation.Tag(tags,english ? fields.En : fields.Ru);
            return string.IsNullOrWhiteSpace(name) ? MapLocation.Tag(tags,english ? fields.RegionalEn : fields.RegionalRu) : name;
        }
    }
}
