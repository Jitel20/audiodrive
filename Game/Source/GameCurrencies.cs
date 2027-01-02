using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace AudioDrive {
    enum EconomyCategory { Taxi, Delivery, Restaurant, Food, Accessories, AutoService, Toll, Administration }
    sealed class GameCurrencies {
        sealed class Currency {
            public string Code,Name;
            public int Digits;
            public BigInteger Rate,RateScale,MinorScale;
            public BigInteger StartingMinor;
        }
        readonly Dictionary<string,int[]> economy=new Dictionary<string,int[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,Currency> byCountry=new Dictionary<string,Currency>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,Currency> currencies=new Dictionary<string,Currency>(StringComparer.OrdinalIgnoreCase);
        static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;

        internal static GameCurrencies Load(string root) {
            string path=Path.Combine(root,"Currencies.tsv");
            var result=new GameCurrencies();
            using(var stream=File.Exists(path) ? File.OpenRead(path) :
                typeof(GameCurrencies).Assembly.GetManifestResourceStream("Currencies.tsv")) {
                if(stream==null) throw new InvalidDataException("Таблица валют отсутствует.");
                using(var reader=new StreamReader(stream)) result.Read(reader);
            }
            var expected=new HashSet<string>(MapManager.CatalogLines(root,"Countries.tsv")
                .Where(line=>line.Contains("\t")).Select(line=>line.Split('\t')[0]),StringComparer.OrdinalIgnoreCase);
            if(expected.Count!=196 || !expected.SetEquals(result.byCountry.Keys))
                throw new InvalidDataException("Таблица валют не соответствует списку 196 стран.");
            result.ReadEconomy(root,expected);
            return result;
        }

        void ReadEconomy(string root,HashSet<string> expected) {
            string path=Path.Combine(root,"Economy.tsv");
            using(var stream=File.Exists(path) ? File.OpenRead(path) : typeof(GameCurrencies).Assembly.GetManifestResourceStream("Economy.tsv"))
            using(var reader=new StreamReader(stream)) {
                string line;
                while((line=reader.ReadLine())!=null) {
                    if(string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                    var row=line.Split('\t');
                    if(row.Length!=15) throw new InvalidDataException("Некорректная запись экономических коэффициентов.");
                    var factors=row.Skip(1).Take(8).Select(v=>int.Parse(v,Invariant)).ToArray();
                    if(factors.Any(f=>f<200 || f>2000)) throw new InvalidDataException("Некорректный экономический коэффициент.");
                    economy.Add(row[0],factors);
                }
            }
            if(!expected.SetEquals(economy.Keys) || economy["US"].Any(f=>f!=1000))
                throw new InvalidDataException("Экономические коэффициенты не соответствуют списку стран.");
        }
        internal int Factor(string country,EconomyCategory category) {
            return economy[CountryAccess.Normalize(country)][(int)category];
        }
        internal BigInteger Price(string country,string code,EconomyCategory category,BigInteger usdCents) {
            if(usdCents<0) throw new ArgumentOutOfRangeException("usdCents");
            if(usdCents.IsZero) return BigInteger.Zero;
            var target=currencies[code];
            BigInteger numerator=usdCents*Factor(country,category)*target.Rate*target.MinorScale;
            BigInteger denominator=100000*target.RateScale;
            return BigInteger.Max(1,(numerator*2+denominator)/(denominator*2));
        }
        internal BigInteger AdministrationFee(string country,int dollars) {
            string code=CurrencyFor(country);
            var currency=currencies[code];
            BigInteger numerator=(BigInteger)dollars*Factor(country,EconomyCategory.Administration)*currency.Rate;
            BigInteger denominator=1000*currency.RateScale;
            BigInteger step=1;
            while(numerator>=denominator*step*10) step*=10;
            return BigInteger.Max(1,(numerator*2+denominator*step)/(2*denominator*step))*step*currency.MinorScale;
        }
        void Read(TextReader reader) {
            for(string line=reader.ReadLine();line!=null;line=reader.ReadLine()) {
                if(string.IsNullOrWhiteSpace(line) || line.StartsWith("#",StringComparison.Ordinal)) continue;
                var fields=line.Split('\t');
                int digits;
                BigInteger rate,starting;
                if(fields.Length!=6 || fields[1].Length!=3 || !int.TryParse(fields[3],NumberStyles.None,Invariant,out digits) ||
                    digits<0 || digits>9 || !BigInteger.TryParse(fields[5],NumberStyles.None,Invariant,out starting))
                    throw new InvalidDataException("Некорректная запись в таблице валют.");
                var parts=fields[4].Split('.');
                if(parts.Length>2 || !BigInteger.TryParse(string.Concat(parts),NumberStyles.None,Invariant,out rate) || rate<=0)
                    throw new InvalidDataException("Некорректный курс валюты.");
                var rateScale=BigInteger.Pow(10,parts.Length==2 ? parts[1].Length : 0);
                if(starting*rateScale<1000*rate || starting*rateScale>1500*rate)
                    throw new InvalidDataException("Стартовая сумма вне допустимого диапазона.");
                var scale=BigInteger.Pow(10,digits);
                var entry=new Currency {Code=fields[1],Name=fields[2],Digits=digits,
                    Rate=rate,RateScale=rateScale,MinorScale=scale,StartingMinor=starting*scale};
                Currency reference;
                if(currencies.TryGetValue(entry.Code,out reference)) {
                    if(reference.Digits!=digits || reference.Rate*rateScale!=rate*reference.RateScale)
                        throw new InvalidDataException("Для одной валюты указаны разные курсы или разрядность.");
                } else currencies.Add(entry.Code,entry);
                byCountry.Add(fields[0],entry);
            }
            Currency usd;
            if(!currencies.TryGetValue("USD",out usd) || usd.Rate!=usd.RateScale)
                throw new InvalidDataException("Некорректный базовый курс доллара США.");
        }

        internal string CurrencyFor(string country) { return byCountry[CountryAccess.Normalize(country)].Code; }
        internal bool TryCurrencyFor(string country,out string code) {
            Currency entry;
            bool found=country!=null && byCountry.TryGetValue(CountryAccess.Normalize(country),out entry);
            code=found ? byCountry[CountryAccess.Normalize(country)].Code : null;
            return found;
        }
        internal string DescribeAmount(string code,BigInteger amount,CultureInfo culture=null) {
            culture??=GameLanguage.Culture;
            var currency=currencies[code];
            BigInteger remainder;
            var whole=BigInteger.DivRem(amount,currency.MinorScale,out remainder);
            string formatted=whole.ToString("N0",culture);
            if(!remainder.IsZero) formatted+=culture.NumberFormat.NumberDecimalSeparator+
                remainder.ToString("D"+currency.Digits,Invariant);
            return formatted+" "+currency.Code;
        }
        internal bool TryAmount(string code,string amount,out BigInteger value,bool exact=false) {
            Currency currency;
            value=BigInteger.Zero;
            if(code==null || amount==null || !currencies.TryGetValue(code,out currency)) return false;
            var parts=amount.Replace(',','.').Split('.');
            if(exact && parts.Length==2 && parts[1].TrimEnd('0').Length>currency.Digits) return false;
            BigInteger units;
            if(parts.Length>2 || !BigInteger.TryParse(string.Concat(parts),NumberStyles.None,Invariant,out units)) return false;
            value=units*currency.MinorScale/(parts.Length==2 ? BigInteger.Pow(10,parts[1].Length) : BigInteger.One);
            return true;
        }
        internal bool Debit(DriverProfile driver,string code,BigInteger amount) {
            if(amount<0) throw new ArgumentOutOfRangeException("amount");
            var available=Balance(driver,code);
            if(available<amount) return false;
            SetBalance(driver,currencies[code].Code,available-amount);
            return true;
        }

        internal bool PayRoadFee(DriverProfile driver,string code,BigInteger amount,out string receipt) =>
            PayRoadFees(driver,new Dictionary<string,BigInteger>{{code,amount}},out receipt);

        // Reserve all local amounts first. Keep the combined shortage as an exact USD
        // fraction so several small balances can cover it without rounding each one.
        internal bool PayRoadFees(DriverProfile driver,IReadOnlyDictionary<string,BigInteger> fees,out string receipt) {
            receipt="";
            if(fees.Count==0) return true;
            var staged=new DriverProfile {Wallet=driver.Wallet==null ? new() : new(driver.Wallet,driver.Wallet.Comparer)};
            BigInteger owed=0,den=1;
            void AddCost(BigInteger amount,Currency c) {
                var scale=c.Rate*c.MinorScale;
                owed=owed*scale+amount*c.RateScale*den;
                den*=scale;
                var gcd=BigInteger.GreatestCommonDivisor(owed,den);
                owed/=gcd;
                den/=gcd;
            }
            var missing=new List<string>();
            foreach(var fee in fees) {
                var local=BigInteger.Min(fee.Value,Balance(staged,fee.Key));
                Debit(staged,fee.Key,local);
                var shortage=fee.Value-local;
                if(shortage.IsZero) continue;
                AddCost(shortage,currencies[fee.Key]);
                missing.Add(DescribeAmount(fee.Key,shortage));
            }
            if(owed>0) {
                owed*=6; den*=5; // 20% surcharge on the foreign exchange only.
                var sources=staged.Wallet.Keys.Where(currencies.ContainsKey)
                    .Select(k=>(Currency:currencies[k],Amount:Balance(staged,k))).Where(s=>s.Amount>0).ToList();
                sources.Sort((a,b)=>{
                    var cmp=(b.Amount*b.Currency.RateScale*a.Currency.Rate*a.Currency.MinorScale)
                        .CompareTo(a.Amount*a.Currency.RateScale*b.Currency.Rate*b.Currency.MinorScale);
                    return cmp!=0 ? cmp : string.CompareOrdinal(a.Currency.Code,b.Currency.Code);
                });
                var spent=new List<string>();
                foreach(var source in sources) {
                    var c=source.Currency;
                    var divisor=den*c.RateScale;
                    var needed=(owed*c.Rate*c.MinorScale+divisor-1)/divisor;
                    var take=BigInteger.Min(needed,source.Amount);
                    Debit(staged,c.Code,take);
                    spent.Add(DescribeAmount(c.Code,take));
                    AddCost(-take,c);
                    if(owed<=0) break;
                }
                if(owed>0) return false;
                receipt=GameLanguage.Text(" Автообмен для оплаты проезда. Не хватало "," Automatic toll payment. Shortfall: ")+
                    string.Join(", ",missing)+GameLanguage.Text(". С учётом надбавки 20% списано ",". Charged, including a 20% exchange fee: ")+
                    string.Join(", ",spent)+".";
            }
            driver.Wallet=staged.Wallet;
            return true;
        }

        // Amounts are in minor units. Exact integer arithmetic rounds down only in the target currency.
        internal BigInteger ConvertMinor(BigInteger amount,string from,string to) {
            if(amount<0) throw new ArgumentOutOfRangeException("amount");
            var source=currencies[from];
            var target=currencies[to];
            return amount*source.RateScale*target.Rate*target.MinorScale/
                (source.MinorScale*source.Rate*target.RateScale);
        }
        internal string[] Codes { get { return currencies.Keys.OrderBy(code=>code).ToArray(); } }
        static readonly Lazy<Dictionary<string,string[]>> currencyNames=new(()=>
            GameLanguage.LocalizedRows("Currencies.en.tsv",2,0,loadRegardlessOfLanguage:true));
        static string DisplayName(Currency currency) => GameLanguage.Code==GameLanguage.English &&
            currencyNames.Value.TryGetValue(currency.Code,out var row) ? row[1] : currency.Name;
        internal string CurrencyLabel(string code) { return code+" — "+DisplayName(currencies[code]); }
        internal BigInteger ConvertFuelMinor(int mills,long microliters,string code) {
            var target=currencies[code];
            BigInteger numerator=(BigInteger)mills*microliters*target.Rate*target.MinorScale;
            BigInteger denominator=(BigInteger)1000000000*target.RateScale;
            return BigInteger.Max(1,(numerator*2+denominator)/(denominator*2));
        }
        internal BigInteger RequiredMinor(BigInteger targetAmount,string from,string to) {
            var source=currencies[from]; var target=currencies[to];
            var numerator=targetAmount*source.MinorScale*source.Rate*target.RateScale;
            var denominator=source.RateScale*target.Rate*target.MinorScale;
            return (numerator+denominator-1)/denominator;
        }
        internal bool ExchangeQuoted(DriverProfile driver,string from,string to,BigInteger debit,BigInteger credit,Action save) {
            if(from==to || debit<=0 || credit<=0 || ConvertMinor(debit,from,to)<credit || Balance(driver,from)<debit) return false;
            var old=driver.Wallet;
            driver.Wallet=old==null ? new Dictionary<string,string>() : new Dictionary<string,string>(old);
            try { Debit(driver,from,debit); Credit(driver,to,credit); save(); }
            catch { driver.Wallet=old; throw; }
            return true;
        }
        internal bool GrantStartingMoney(DriverProfile driver,bool lucky=false) {
            if(driver.StartingMoneyGranted) return false;
            Currency entry;
            if(!byCountry.TryGetValue(driver.Country,out entry))
                throw new InvalidDataException("Гражданство персонажа отсутствует в таблице валют.");
            Credit(driver,entry.Code,lucky ? entry.StartingMinor+entry.StartingMinor/2 : entry.StartingMinor);
            driver.StartingMoneyGranted=true;
            return true;
        }

        internal BigInteger Balance(DriverProfile driver,string code) {
            string amount;
            if(driver.Wallet==null || !driver.Wallet.TryGetValue(currencies[code].Code,out amount)) return BigInteger.Zero;
            BigInteger value;
            if(!BigInteger.TryParse(amount,NumberStyles.None,Invariant,out value))
                throw new InvalidDataException("Некорректный баланс персонажа.");
            return value;
        }

        static void SetBalance(DriverProfile driver,string code,BigInteger amount) {
            if(driver.Wallet==null) driver.Wallet=new Dictionary<string,string>();
            if(amount.IsZero) driver.Wallet.Remove(code);
            else driver.Wallet[code]=amount.ToString(Invariant);
        }

        internal void Credit(DriverProfile driver,string code,BigInteger amount) {
            if(amount<0) throw new ArgumentOutOfRangeException("amount");
            var currency=currencies[code];
            SetBalance(driver,currency.Code,Balance(driver,currency.Code)+amount);
        }

        internal bool Exchange(DriverProfile driver,BigInteger amount,string from,string to) {
            var converted=ConvertMinor(amount,from,to);
            var source=currencies[from];
            var target=currencies[to];
            var available=Balance(driver,source.Code);
            if(amount.IsZero || converted.IsZero || available<amount) return false;
            if(source==target) return true;
            var destinationBalance=Balance(driver,target.Code);
            SetBalance(driver,source.Code,available-amount);
            SetBalance(driver,target.Code,destinationBalance+converted);
            return true;
        }

        internal string[] DescribeWallet(DriverProfile driver) {
            if(driver.Wallet==null || driver.Wallet.Count==0) return new[]{"Кошелёк пуст."};
            return driver.Wallet.Keys.OrderBy(code=>code,StringComparer.Ordinal).Select(code=>{
                var currency=currencies[code];
                return DescribeAmount(code,Balance(driver,code))+" ("+DisplayName(currency)+").";
            }).ToArray();
        }
    }
}
