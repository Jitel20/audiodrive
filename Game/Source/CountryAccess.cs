using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace AudioDrive {
    enum CountryStatus { None, Guest, Work, Residence, Citizen }

    sealed class CountryRecord {
        public CountryStatus Status { get; set; }
        public string Basis { get; set; }
        public double Meters { get; set; }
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
            if(status!=CountryStatus.Guest && status!=CountryStatus.Work || Effective(driver,country).Status>=status) return false;
            var record=GetRecord(driver,country);
            record.Status=status; record.Basis=basis;
            return true;
        }
        internal static string Label(CountryStatus status) {
            return new[]{"Нет","Гость","Разрешение на работу","Вид на жительство","Гражданство"}[(int)status];
        }
        static bool HasPassport(DriverProfile driver,string country) {
            CountryRecord item;
            return string.Equals(Normalize(driver.PrimaryCitizenship??driver.Country),Normalize(country),StringComparison.OrdinalIgnoreCase) ||
                driver.Countries!=null && driver.Countries.TryGetValue(country,out item) && item.Status==CountryStatus.Citizen;
        }
        static Rule FindRule(DriverProfile driver,string country,bool application) {
            return rules.Where(rule=>rule.Application==application && rule.To.Contains(country) &&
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
                new CountryRecord {Status=rule.Status,Basis=rule.Basis,Meters=record.Meters};
        }
        internal static string Describe(CountryRecord record) {
            return Label(record.Status)+(string.IsNullOrEmpty(record.Basis) ? "" : ". Основание: "+record.Basis);
        }
        static readonly int[] RequiredKm={0,0,10,50,200};
        internal static string Requirement(DriverProfile driver,string country,CountryStatus requested) {
            var current=Effective(driver,country);
            if(requested<=current.Status || (int)requested!=(int)current.Status+1) return "Сначала получите предыдущий статус.";
            var rule=FindRule(driver,country,true);
            int km=rule!=null && rule.Status==requested ? 0 : RequiredKm[(int)requested];
            return current.Meters>=km*1000 ? null :
                "Нужно проехать в стране "+km+" км. Засчитано "+(current.Meters/1000).ToString("0.0")+" км.";
        }
        internal static bool Apply(DriverProfile driver,string country,CountryStatus requested) {
            if(Requirement(driver,country,requested)!=null) return false;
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
        internal static void AddDistance(DriverProfile driver,string country,double meters) {
            if(string.IsNullOrEmpty(country) || meters<=0) return;
            var current=Effective(driver,country);
            if(current.Status>CountryStatus.None && current.Status<CountryStatus.Citizen)
                GetRecord(driver,country).Meters+=meters;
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
            foreach(var area in world.AreasAt(x,y))
                if(area.CountryCode!="" && (best==null || (area.GameCountryOverride && !best.GameCountryOverride) || (area.GameCountryOverride==best.GameCountryOverride && area.Level<best.Level)))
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
                for(int j=0;j<=steps;j++) {
                    double weight=(from+(to-from)*j/steps)/road.Length;
                    var start=road.Back.To;
                    var area=AreaAt(world,start.X+(road.To.X-start.X)*weight,start.Y+(road.To.Y-start.Y)*weight);
                    if(area!=null) check(area.CountryCode,area.Name);
                }
            }
            var address=route.Address;
            if(AreaAt(world,address.X,address.Y)==null) {
                string code=MapLocation.Tag(address.Tags,"addr:country");
                if(code.Length==2) check(code,code);
            }
            return blocked.Count==0 ? "" : "Требуется гостевой статус для въезда: "+string.Join(", ",blocked.Values)+". ";
        }
    }
}
