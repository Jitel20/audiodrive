using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace AudioDrive {
    internal static class GameLanguage {
        internal const string Russian="ru", English="en";
        internal static string Choice { get; private set; }
        internal static CultureInfo Culture => CultureInfo.GetCultureInfo(Code==English ? "en-US" : "ru-RU");
        internal static string Code => Choice??Russian;
        internal static string Region => new RegionInfo(Culture.Name).TwoLetterISORegionName;

        internal static void Load(string root) {
            string path=Path.Combine(root,"Language.txt");
            string value=File.Exists(path)?File.ReadAllText(path).Trim():null;
            Choice=value is Russian or English ? value : null;
        }

        internal static void Save(string root,string code) {
            if(code is not (Russian or English)) throw new ArgumentOutOfRangeException(nameof(code));
            string path=Path.Combine(root,"Language.txt");
            string pending=path+".tmp";
            File.WriteAllText(pending,code);
            File.Move(pending,path,true);
            Choice=code;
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

        internal static bool Matches(string language) =>
            string.Equals(language,Code,StringComparison.OrdinalIgnoreCase) ||
            string.Equals(language,Culture.Name,StringComparison.OrdinalIgnoreCase);

        internal static string MapTranslation(Dictionary<string,string> tags,string key) {
            string name=MapLocation.Tag(tags,key+":"+Code);
            return string.IsNullOrWhiteSpace(name) ? MapLocation.Tag(tags,key+":"+Culture.Name) : name;
        }
    }
}
