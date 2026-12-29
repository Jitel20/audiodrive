using System;
using System.Collections.Generic;
using System.Globalization;

namespace AudioDrive {
    internal static class GameLanguage {
        internal static readonly CultureInfo Culture=CultureInfo.GetCultureInfo("ru-RU");
        internal static string Code => Culture.TwoLetterISOLanguageName;
        internal static string Region { get; }=new RegionInfo(Culture.Name).TwoLetterISORegionName;

        internal static bool Matches(string language) =>
            string.Equals(language,Code,StringComparison.OrdinalIgnoreCase) ||
            string.Equals(language,Culture.Name,StringComparison.OrdinalIgnoreCase);

        internal static string MapTranslation(Dictionary<string,string> tags,string key) {
            string name=MapLocation.Tag(tags,key+":"+Code);
            return string.IsNullOrWhiteSpace(name) ? MapLocation.Tag(tags,key+":"+Culture.Name) : name;
        }
    }
}
