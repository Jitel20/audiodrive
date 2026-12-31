using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace AudioDrive {
    internal static class GameLanguage {
        internal const string Russian="ru", English="en", Polish="pl";
        internal static string Choice { get; private set; }
        internal static CultureInfo Culture => CultureInfo.GetCultureInfo(Code==Polish ? "pl-PL" : Code==English ? "en-US" : "ru-RU");
        internal static StringComparer Alphabetical => StringComparer.Create(Culture,true);
        internal static string Code => Choice??Russian;
        internal static string Region => new RegionInfo(Culture.Name).TwoLetterISORegionName;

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
            Choice=value is Russian or English or Polish ? value : null;
            if(!File.Exists(legacy)) return;
            if(Choice==null) {
                value=File.ReadAllText(legacy).Trim();
                if(value is Russian or English or Polish) {
                    if(migrate) Save(root,value);
                    else Choice=value;
                }
            }
            if(migrate && Choice!=null) File.Delete(legacy);
        }

        internal static void Save(string root,string code) {
            if(code is not (Russian or English or Polish)) throw new ArgumentOutOfRangeException(nameof(code));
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
        internal static string Text(string russian,string english) => Code==English?english:
            Code==Polish ? (polishTexts.Value.TryGetValue(russian??"",out var polish) ? polish : english) : russian;
        // Interpolated strings have no fixed key, so their Polish text is given in place.
        internal static string Text(string russian,string english,string polish) =>
            Code==Polish?polish:Code==English?english:russian;

        // Texts.pl.tsv maps the Russian text of Text(russian,english) to Polish.
        static readonly Lazy<Dictionary<string,string>> polishTexts=new(()=> {
            var texts=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var row in LocalizedRows("Texts.pl.tsv",2,0,loadRegardlessOfLanguage:true).Values)
                texts[Unescape(row[0])]=Unescape(row[1]);
            return texts;
        });
        static string Unescape(string text) => !text.Contains('\\') ? text :
            System.Text.RegularExpressions.Regex.Replace(text,@"\\(.)",match=>match.Groups[1].Value switch {
                "n"=>"\n", "r"=>"\r", "t"=>"\t", var other=>other
            });

        // Rows for the current language. Polish falls back to English row by row.
        internal sealed class Table {
            readonly Lazy<Dictionary<string,string[]>> english,polish;
            internal Table(string name,int columns,int keyColumn) {
                english=new(()=>LocalizedRows(name+".en.tsv",columns,keyColumn,loadRegardlessOfLanguage:true));
                polish=new(()=>LocalizedRows(name+".pl.tsv",columns,keyColumn,loadRegardlessOfLanguage:true));
            }
            internal bool TryGetValue(string key,out string[] row) {
                row=null;
                return Code!=Russian && (Code==Polish && polish.Value.TryGetValue(key,out row) || english.Value.TryGetValue(key,out row));
            }
        }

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

        internal static string Meters(double distance, int decimals=0, bool shortRussian=false) {
            double value=Math.Round(distance,decimals);
            double n=Math.Abs(value);
            string unit;
            if(Code==English) unit=n==1 ? "meter" : "meters";
            else if(Code==Polish) unit=n==1 ? "metr" : n!=Math.Truncate(n) ? "metra" :
                n%10 is >=2 and <=4 && n%100 is not (>=12 and <=14) ? "metry" : "metrów";
            else if(shortRussian) unit="м";
            else if(n!=Math.Truncate(n)) unit="метра";
            else if(n%100 is >=11 and <=14) unit="метров";
            else unit=(n%10) switch { 1=>"метр", >=2 and <=4=>"метра", _=>"метров" };
            return value.ToString(Culture)+" "+unit;
        }

        internal static bool Matches(string language) =>
            string.Equals(language,Code,StringComparison.OrdinalIgnoreCase) ||
            string.Equals(language,Culture.Name,StringComparison.OrdinalIgnoreCase);

        internal static string MapTranslation(Dictionary<string,string> tags,string key) {
            string name=MapLocation.Tag(tags,key+":"+Code);
            return string.IsNullOrWhiteSpace(name) ? MapLocation.Tag(tags,key+":"+Culture.Name) : name;
        }
    }
}
