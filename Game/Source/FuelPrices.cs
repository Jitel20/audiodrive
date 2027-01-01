using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace AudioDrive {
    enum FuelKind { AI92, AI95, AI98, Diesel }
    sealed class FuelPrices {
        static readonly FuelKind[] kinds=(FuelKind[])Enum.GetValues(typeof(FuelKind));
        readonly Dictionary<string,int[]> prices=new Dictionary<string,int[]>(StringComparer.OrdinalIgnoreCase);
        internal FuelPrices(string root) {
            string path=Path.Combine(root,"FuelPrices.tsv");
            using(var stream=File.Exists(path) ? File.OpenRead(path) : typeof(FuelPrices).Assembly.GetManifestResourceStream("FuelPrices.tsv"))
            using(var reader=new StreamReader(stream)) {
                string line;
                while((line=reader.ReadLine())!=null) {
                    if(line.StartsWith("#") || string.IsNullOrWhiteSpace(line)) continue;
                    var row=line.Split('\t');
                    var values=row.Skip(1).Take(4).Select(v=>int.Parse(v,CultureInfo.InvariantCulture)).ToArray();
                    if(row.Length!=7 || values.Length!=4 || values.Any(v=>v<=0)) throw new InvalidDataException("Некорректная цена топлива.");
                    prices.Add(row[0],values);
                }
            }
            if(!new HashSet<string>(PhoneData.Countries(root).Select(c=>c.Key)).SetEquals(prices.Keys))
                throw new InvalidDataException("Таблица цен топлива не соответствует списку стран.");
        }
        internal static string Name(FuelKind kind) {
            if(GameLanguage.Code==GameLanguage.Polish)
                return new[]{"benzyna 92","benzyna 95","benzyna 98","olej napędowy"}[(int)kind];
            if(GameLanguage.Code==GameLanguage.English)
                return new[]{"92 RON petrol","95 RON petrol","98 RON petrol","Diesel"}[(int)kind];
            return new[]{"АИ-92","АИ-95","АИ-98","ДТ"}[(int)kind];
        }
        internal static bool Compatible(FuelKind required,FuelKind supplied) {
            return required==FuelKind.Diesel ? supplied==required : supplied!=FuelKind.Diesel && supplied>=required;
        }
        internal BigInteger Cost(GameCurrencies money,string country,string currency,FuelKind kind,double liters) {
            if(double.IsNaN(liters) || double.IsInfinity(liters) || liters<=0) throw new ArgumentOutOfRangeException("liters");
            int mills=prices[CountryAccess.Normalize(country)][(int)kind];
            long microliters=(long)Math.Round(liters*1000000,MidpointRounding.AwayFromZero);
            return money.ConvertFuelMinor(mills,microliters,currency);
        }
        static bool Yes(Dictionary<string,string> tags,string key) { return MapLocation.Tag(tags,key)=="yes"; }
        internal static FuelKind[] Available(Spot point,string country) {
            var tags=point.Tags;
            if(tags==null) return kinds.ToArray();
            var keys=new[]{
                new[]{"fuel:octane_92","fuel:gasoline_92"},
                new[]{"fuel:octane_95","fuel:gasoline_95"},
                new[]{"fuel:octane_98","fuel:gasoline_98"},
                new[]{"fuel:diesel"}};
            // North American pumps use AKI. Model their regular, midgrade and premium
            // grades as the corresponding three game gasoline tiers.
            if(country=="US" || country=="CA" || country=="MX") {
                keys[0]=keys[0].Concat(new[]{"fuel:octane_87","fuel:regular"}).ToArray();
                keys[1]=keys[1].Concat(new[]{"fuel:octane_89","fuel:octane_90","fuel:midgrade"}).ToArray();
                keys[2]=keys[2].Concat(new[]{"fuel:octane_91","fuel:octane_93","fuel:premium"}).ToArray();
            }
            bool anyGrade=tags.Any(t=>t.Key.StartsWith("fuel:octane_",StringComparison.Ordinal) && t.Value=="yes") ||
                keys.Take(3).Any(group=>group.Any(key=>Yes(tags,key)));
            bool genericGas=!anyGrade && new[]{"fuel:gasoline","fuel:petrol","fuel:unleaded"}.Any(key=>Yes(tags,key));
            bool explicitFuel=tags.Any(t=>t.Key.StartsWith("fuel:",StringComparison.Ordinal) && t.Key!="fuel:others" && t.Value=="yes");
            return kinds.Where(kind=>{
                var group=keys[(int)kind];
                if(group.Any(key=>Yes(tags,key))) return true;
                if(group.Any(key=>MapLocation.Tag(tags,key)=="no")) return false;
                return kind!=FuelKind.Diesel && genericGas || !explicitFuel && MapLocation.Tag(tags,"fuel:others")!="no";
            }).ToArray();
        }
    }
    sealed partial class GameWindow {
        FuelPrices fuelPrices;
        FuelPrices FuelMarket { get { return fuelPrices??(fuelPrices=new FuelPrices(root)); } }
        FuelKind? ChooseFuel(Spot station,string country,string currency,int discount=0) {
            var available=FuelPrices.Available(station,country);
            if(available.Length==0) { ShowResult("На этой АЗС нет доступных в игре видов топлива."); return null; }
            var options=available.Select(kind=>FuelPrices.Name(kind)+". "+money.DescribeAmount(currency,Skills.Discount(FuelMarket.Cost(money,country,currency,kind,1),discount))+GameLanguage.Text(" за литр"," per litre")).Concat(new[]{"Назад"}).ToArray();
            int choice=ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Выберите топливо. Для автомобиля требуется ","Select fuel. Your vehicle requires ")+FuelPrices.Name(car.Vehicle.RequiredFuel)+"."+DiscountLabel(discount),options);
            return choice>=0 && choice<available.Length ? (FuelKind?)available[choice] : null;
        }
        double ChooseFuelVolume(double room,string fullLabel) {
            int choice=ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Свободный объём ","Available capacity: ")+room.ToString("0.##")+GameLanguage.Text(" л."," liters."),fullLabel,"Указать количество","Назад");
            if(choice==0) return room;
            if(choice!=1) return 0;
            int max=(int)Math.Floor(room*10+1e-8);
            return max>0 ? AskFuelAmount("Количество топлива",max)/10.0 : 0;
        }
    }
}
