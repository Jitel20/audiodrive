using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using AudioDrive;

static class PolishSmoke {
    static void NoCyrillic(string text) {
        if(text==null || text.Any(c=>c>='\u0400' && c<='\u04ff')) throw new Exception("Untranslated Polish text: "+text);
    }
    static void Same(string expected,string actual) {
        if(expected!=actual) throw new Exception("Expected: "+expected+"\nActual: "+actual);
    }
    static List<string[]> Rows(string name) {
        using var reader=new StreamReader(typeof(InterfaceText).Assembly.GetManifestResourceStream(name));
        var rows=new List<string[]>(); var seen=new HashSet<string>();
        while(reader.ReadLine() is string line) {
            if(line.StartsWith('#')) continue;
            var row=line.Split('\t');
            if(row.Length!=2 || row.Any(string.IsNullOrWhiteSpace) || !seen.Add(row[0])) throw new Exception("Invalid row in "+name+": "+line);
            NoCyrillic(row[1]);
            var slots=new Regex(@"\{\d\}");
            if(!slots.Matches(row[0]).Select(m=>m.Value).SequenceEqual(slots.Matches(row[1]).Select(m=>m.Value))) throw new Exception("Placeholders differ: "+line);
            rows.Add(row);
        }
        return rows;
    }

    // Every Polish table must have the same rows as the English one.
    static void SameRows(string name,int keyColumn,int columns,Action<string[],string[]> check=null) {
        List<string[]> Read(string file) {
            using var reader=new StreamReader(typeof(InterfaceText).Assembly.GetManifestResourceStream(file));
            var rows=new List<string[]>();
            while(reader.ReadLine() is string line) if(!line.StartsWith('#')) rows.Add(line.Split('\t'));
            return rows;
        }
        var english=Read(name+".en.tsv"); var polish=Read(name+".pl.tsv");
        if(!english.Select(row=>row[keyColumn]).SequenceEqual(polish.Select(row=>row[keyColumn]))) throw new Exception("Rows differ: "+name);
        for(int i=0;i<polish.Count;i++) {
            if(polish[i].Length!=columns || polish[i].Any(string.IsNullOrWhiteSpace)) throw new Exception("Invalid row in "+name+": "+polish[i][keyColumn]);
            for(int column=0;column<columns;column++) if(column!=keyColumn) NoCyrillic(polish[i][column]);
            check?.Invoke(english[i],polish[i]);
        }
    }

    // Runs only the Polish checks. It opens no audio device and no window.
    public static void Run(string game) {
        string root=Path.Combine(Path.GetTempPath(),"AudioDrivePolish-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string previous=GameLanguage.Choice;
        try {
            GameLanguage.Save(root,GameLanguage.Polish);
            GameLanguage.Load(root);
            Same("pl",GameLanguage.Code); Same("PL",GameLanguage.Region);
            foreach(var row in Rows("Texts.pl.tsv"))
                if(!row[0].Contains('\\')) Same(row[1],GameLanguage.Text(row[0],"English"));
            foreach(var row in Rows("Interface.pl.tsv")) Same(row[1],InterfaceText.Translate(row[0]));
            Rows("InterfaceFragments.pl.tsv"); Rows("Countries.pl.tsv");
            SameRows("Currencies",0,2); SameRows("TaxiDescriptions",0,2); SameRows("Regions",0,2);
            SameRows("CitizenshipQuestions",1,8,(english,polish)=>{
                if(english[0]!=polish[0] || english[7]!=polish[7]) throw new Exception("Correct answer differs: "+polish[1]);
                if(polish.Skip(3).Take(4).Distinct().Count()!=4) throw new Exception("Repeated answers: "+polish[1]);
            });
            var polish=Rows("Interface.pl.tsv").Select(row=>row[0]).ToHashSet();
            var english=Rows("Interface.en.tsv");
            foreach(var row in english) NoCyrillic(InterfaceText.Translate(row[0]));
            Console.WriteLine($"Interface rows still in English: {english.Count(row=>!polish.Contains(row[0]))} of {english.Count}.");

            var countries=PhoneData.Countries(game);
            if(countries.Length!=196) throw new Exception("Country count");
            Same("Polska",countries.Single(c=>c.Key=="PL").Value);
            foreach(var country in countries) {
                NoCyrillic(country.Value);
                NoCyrillic(InterfaceText.Translate(PhoneData.AppName(country.Key,true)));
                NoCyrillic(PhoneData.TaxiDescription(country.Key));
            }
            foreach(var entry in GameWindow.ReadChangeLog()) { NoCyrillic(entry[0]); NoCyrillic(entry[1]); if(!entry[0].StartsWith("Wersja ")) throw new Exception("Change log: "+entry[0]); }
            foreach(var activity in StartingActivity.All) NoCyrillic(activity.Display());
            foreach(string field in new[]{"PolishHotkeys","PolishTransitHelp"})
                NoCyrillic((string)typeof(GameWindow).GetField(field,BindingFlags.NonPublic|BindingFlags.Static).GetValue(null));
            foreach(var line in (string[])typeof(GameWindow).GetField("PolishHelp",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null)) NoCyrillic(line);
            foreach(long reputation in new long[]{0,100,600,5000}) {
                NoCyrillic(FoodRank.Progress(reputation)); NoCyrillic(TaxiRank.Progress(reputation)); NoCyrillic(GroceryBrand.Progress(reputation));
            }
            foreach(SkillKind kind in Enum.GetValues<SkillKind>()) NoCyrillic(Skills.Effect(kind,5));
            foreach(CountryStatus status in Enum.GetValues<CountryStatus>()) NoCyrillic(CountryAccess.Label(status));
            Same("Obecna droga: Droga bez nazwy",InterfaceText.Translate("Текущая дорога: Безымянная дорога"));
            foreach(string report in new[]{"Соединяю дорожную сеть и адреса…","Уплотнено промежуточных узлов: 72."}) NoCyrillic(GameWindow.ProgressReport(report,396));
            foreach(var (meters,decimals,text) in new[]{(1.4,0,"1 metr"),(2,0,"2 metry"),(5,0,"5 metrów"),(12,0,"12 metrów"),(21,0,"21 metrów"),(24,0,"24 metry"),(112,0,"112 metrów"),(0,0,"0 metrów"),(1.4,1,"1,4 metra")})
                Same(text,GameLanguage.Meters(meters,decimals));
            NoCyrillic(GameWindow.DrivingNotice(null,null,"Съезд перекрыт ограждением.",true,true,"Tempomat zmniejszony do 30 km/h."));
            Same(" MB.",GameLanguage.Text(" МБ."," MB."));
            Same("nieznany klucz",GameLanguage.Text("нет такого ключа","nieznany klucz"));
        } finally {
            if(previous!=null) GameLanguage.Save(root,previous);
            Directory.Delete(root,true);
        }
        Console.WriteLine("PASS Polish menus, texts, countries, help, ranks and fallback to English.");
    }
}
