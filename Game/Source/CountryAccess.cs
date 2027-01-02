using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace AudioDrive {
    enum CountryStatus { None, Guest, Work, Residence, Citizen }

    sealed class CountryRecord {
        public CountryStatus Status { get; set; }
        public string Basis { get; set; }
    }

    static class CountryAccess {
        sealed class Rule {
            public string Basis;
            public HashSet<string> From,To;
            public CountryStatus Status;
            public bool Application;
        }
        static Rule[] rules=new Rule[0];
        internal static void Load(string file) {
            using(var stream=File.Exists(file) ? File.OpenRead(file) :
                typeof(CountryAccess).Assembly.GetManifestResourceStream("CountryAccess.tsv"))
            using(var reader=new StreamReader(stream)) {
                var loaded=new List<Rule>();
                for(string line=reader.ReadLine();line!=null;line=reader.ReadLine()) {
                    if(string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                    var row=line.Split('\t');
                    CountryStatus status;
                    if(row.Length!=5 || !Enum.TryParse(row[1],out status) || status<=CountryStatus.None || status>=CountryStatus.Citizen ||
                        (row[2]!="Application" && row[2]!="Automatic"))
                        throw new InvalidDataException("Неверная запись в таблице международных соглашений.");
                    loaded.Add(new Rule {Basis=row[0],Status=status,Application=row[2]=="Application",
                        From=Codes(row[3]),To=Codes(row[4])});
                }
                rules=loaded.ToArray();
            }
        }
        static HashSet<string> Codes(string codes) {
            return new HashSet<string>(codes.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries),StringComparer.OrdinalIgnoreCase);
        }

        internal static string Normalize(string country) {
            return string.Equals(country,"VA",StringComparison.OrdinalIgnoreCase) ? "IT" : country;
        }
        internal static bool GrantPermit(DriverProfile driver,string country,CountryStatus status,string basis) {
            country=Normalize(country);
            if(status==CountryStatus.Citizen || Requirement(driver,country,status)!=null) return false;
            var record=GetRecord(driver,country);
            record.Status=status; record.Basis=basis;
            return true;
        }
        internal static bool GrantCitizenship(DriverProfile driver,string country,CitizenshipBank bank) {
            country=Normalize(country);
            var record=CitizenshipExam.Record(driver,country);
            if(Requirement(driver,country,CountryStatus.Citizen)!=null || record==null ||
                !bank.Valid(country,record.Active) || record.Active.Answers.Length!=CitizenshipBank.QuestionCount ||
                bank.Score(country,record.Active)<CitizenshipBank.PassMark) return false;
            driver.Countries=driver.Countries==null ? new Dictionary<string,CountryRecord>(StringComparer.OrdinalIgnoreCase) :
                new Dictionary<string,CountryRecord>(driver.Countries,StringComparer.OrdinalIgnoreCase);
            driver.Countries[country]=new CountryRecord {Status=CountryStatus.Citizen,Basis="Экзамен на гражданство"};
            return true;
        }
        internal static string Label(CountryStatus status) {
            return (GameLanguage.Code==GameLanguage.English ?
                new[]{"None","Guest","Work permit","Residence permit","Citizenship"} :
                new[]{"Нет","Гость","Разрешение на работу","Вид на жительство","Гражданство"})[(int)status];
        }
        static bool HasPassport(DriverProfile driver,string country) {
            CountryRecord item;
            return string.Equals(Normalize(driver.PrimaryCitizenship??driver.Country),Normalize(country),StringComparison.OrdinalIgnoreCase) ||
                driver.Countries!=null && driver.Countries.TryGetValue(country,out item) && item.Status==CountryStatus.Citizen;
        }
        static Rule FindRule(DriverProfile driver,string country,bool application) {
            return rules.Where(rule=>(rule.Application==application || !application && rule.Status==CountryStatus.Work) && rule.To.Contains(country) &&
                rule.From.Any(origin=>HasPassport(driver,origin))).OrderByDescending(rule=>rule.Status).FirstOrDefault();
        }
        internal static CountryRecord Effective(DriverProfile driver,string country) {
            country=Normalize(country);
            if(string.Equals(Normalize(driver.PrimaryCitizenship??driver.Country),country,StringComparison.OrdinalIgnoreCase))
                return new CountryRecord {Status=CountryStatus.Citizen,Basis="Первичное гражданство"};
            CountryRecord record;
            if(driver.Countries==null || !driver.Countries.TryGetValue(country,out record)) record=new CountryRecord();
            var rule=FindRule(driver,country,false);
            return rule==null || record.Status>=rule.Status ? record :
                new CountryRecord {Status=rule.Status,Basis=rule.Basis};
        }
        internal static string Describe(CountryRecord record) {
            return Label(record.Status)+(string.IsNullOrEmpty(record.Basis) ? "" :
                GameLanguage.Text(". Основание: ",". Basis: ")+InterfaceText.Translate(record.Basis));
        }
        internal static string Requirement(DriverProfile driver,string country,CountryStatus requested) {
            country=Normalize(country);
            var current=Effective(driver,country);
            if(requested<=current.Status || (int)requested!=(int)current.Status+1)
                return requested==CountryStatus.Citizen && current.Status<CountryStatus.Residence ? "Сначала получите вид на жительство." : "Сначала получите предыдущий статус.";
            if(requested==CountryStatus.Guest) return null;
            int level=requested==CountryStatus.Work ? 1 : requested==CountryStatus.Residence ? 4 : 6;
            if(Government.Level(driver,country)<level) return GameLanguage.Text(
                $"Требуется государственная репутация уровня {level}.",$"Government reputation level {level} is required.");
            return null;
        }
        internal static bool Apply(DriverProfile driver,string country,CountryStatus requested) {
            country=Normalize(country);
            if(requested==CountryStatus.Citizen || Requirement(driver,country,requested)!=null) return false;
            var record=GetRecord(driver,country);
            var rule=FindRule(driver,country,true);
            record.Status=requested;
            record.Basis=rule!=null && rule.Status==requested ? rule.Basis+", оформлено по заявлению" : "Игровое заявление";
            return true;
        }
        static CountryRecord GetRecord(DriverProfile driver,string country) {
            if(driver.Countries==null) driver.Countries=new Dictionary<string,CountryRecord>();
            CountryRecord record;
            if(!driver.Countries.TryGetValue(country,out record)) driver.Countries.Add(country,record=new CountryRecord());
            return record;
        }
        internal static string At(World world,double x,double y) {
            var area=AreaAt(world,x,y);
            return area==null ? null : Normalize(area.CountryCode);
        }
        internal static bool GameRussianRegion(string iso) {
            return new[]{"UA-09","UA-14","UA-23","UA-43","UA-65","UA-40","RU-DPR","RU-LPR","RU-ZAP","RU-KHE","RU-CR","RU-SEV"}.Contains(iso,StringComparer.OrdinalIgnoreCase);
        }
        static AdministrativeArea AreaAt(World world,double x,double y) {
            AdministrativeArea best=null;
            foreach(var area in world.AreasAt(x,y,countriesOnly:true))
                if(best==null || (area.GameCountryOverride && !best.GameCountryOverride) || (area.GameCountryOverride==best.GameCountryOverride && area.Level<best.Level))
                    best=area;
            return best;
        }
        internal static string RouteWarning(World world,RoutePlan route,DriverProfile driver,Road current,double offset) {
            var blocked=new Dictionary<string,string>();
            var checkedCountries=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string,string> check=(code,name)=>{
                code=Normalize(code);
                if(!string.IsNullOrEmpty(code) && checkedCountries.Add(code) &&
                    Effective(driver,code).Status==CountryStatus.None) blocked.Add(code,name);
            };
            for(int i=0;i<route.Roads.Length;i++) {
                var road=route.Roads[i];
                double from=i==0 ? (road==current ? offset : road==current.Back ? road.Length-offset : 0) : 0;
                double to=i==route.Roads.Length-1 ? route.DestinationOffset : road.Length;
                int steps=road.Ferry!=null ? 1 : Math.Max(1,(int)Math.Ceiling(Math.Abs(to-from)/500));
                var start=road.Back.To;
                // Adjacent road segments share their endpoint. Check it once,
                // using exact junction coordinates even on a country boundary.
                for(int j=i>0 && route.Roads[i-1].To==start ? 1 : 0;j<=steps;j++) {
                    double weight=(from+(to-from)*j/steps)/road.Length;
                    var area=j==steps && to==road.Length ? AreaAt(world,road.To.X,road.To.Y) :
                        AreaAt(world,start.X+(road.To.X-start.X)*weight,start.Y+(road.To.Y-start.Y)*weight);
                    if(area!=null) check(area.CountryCode,area.Name);
                }
            }
            var address=route.Address;
            if(AreaAt(world,address.X,address.Y)==null) {
                string code=MapLocation.Tag(address.Tags,"addr:country");
                if(code.Length==2) check(code,code);
            }
            return blocked.Count==0 ? "" : GameLanguage.Text("Требуется гостевой статус для въезда: ","Guest status required to enter: ")+
                string.Join(", ",blocked.Values.Select(InterfaceText.Translate))+". ";
        }
    }
}
