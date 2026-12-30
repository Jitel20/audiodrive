using System;
using System.Collections.Generic;
using System.Linq;

namespace AudioDrive {
    static class PermitPlaces {
        static string Tag(Spot point,string key) { return MapLocation.Tag(point.Tags,key); }
        internal static bool Government(Spot point) {
            return Tag(point,"office")=="government" || Tag(point,"building")=="government" ||
                Tag(point,"government")!="" && Tag(point,"government")!="no" ||
                Tag(point,"amenity") is "townhall" or "courthouse" or "public_building" or "police" or "ranger_station";
        }
        internal static string DiplomaticCountry(Spot point) {
            if(Tag(point,"office")!="diplomatic" && Tag(point,"amenity")!="embassy" && Tag(point,"diplomatic")=="") return null;
            string code=Tag(point,"country").Trim().ToUpperInvariant();
            return code.Length==2 && code.All(c=>c>='A' && c<='Z') ? CountryAccess.Normalize(code) : null;
        }
        internal static bool ForeignMinistry(Spot point) {
            if(!Government(point)) return false;
            if(new[]{"foreign_affairs","foreign_affairs_ministry","ministry_of_foreign_affairs"}.Contains(Tag(point,"government")) ||
                Tag(point,"ministry")=="foreign_affairs") return true;
            if(point.Tags==null) return false;
            string[] phrases={"foreign affairs","foreign relations","foreign ministry","foreign office","state department","иностранных дел","замежных спраў","закордонних справ","affaires étrangères","auswärtiges amt","auswärtige angelegenheiten","asuntos exteriores","relaciones exteriores","affari esteri","negócios estrangeiros","relações exteriores","dışişleri","外務省","外交部","외교부","وزارة الخارجية"};
            return point.Tags.Where(t=>MapNames.IsName(t.Key)).Any(t=>phrases.Any(p=>t.Value.IndexOf(p,StringComparison.CurrentCultureIgnoreCase)>=0));
        }
    }
    sealed partial class GameWindow {
        string PermitAt(Spot point,CountryStatus status,bool diplomatic=false) {
            var driver=TaxiDriver;
            if(driver==null) return "Разрешения доступны в поездке за персонажа.";
            string country,currency;
            if(!PointCurrency(point,out country,out currency)) return "Не удалось определить страну учреждения.";
            string target=CountryAccess.Normalize(country);
            var countries=PhoneData.Countries(root);
            if(diplomatic) target=PermitPlaces.DiplomaticCountry(point);
            else if(status==CountryStatus.Guest) {
                var eligible=countries.Where(c=>CountryAccess.Effective(driver,c.Key).Status==CountryStatus.None).ToArray();
                int index=ChoiceScreen.Choose(ActiveScreen,"Выберите страну для гостевого статуса",eligible.Select(c=>c.Value).Concat(new[]{"Назад"}).ToArray());
                if(index<0 || index>=eligible.Length) return null;
                target=eligible[index].Key;
            }
            if(target==null || !countries.Any(c=>c.Key==target)) return "Страна учреждения не входит в игровой список.";
            if(CountryAccess.Effective(driver,target).Status>=status) return "У персонажа уже есть этот или более высокий статус.";
            string requirement=CountryAccess.Requirement(driver,target,status);
            if(requirement!=null) return requirement;
            if(status==CountryStatus.Citizen) return CitizenshipAt(driver,target,countries.First(c=>c.Key==target).Value);
            var price=status>=CountryStatus.Residence ? System.Numerics.BigInteger.Zero : status==CountryStatus.Work ? money.AdministrationFee(country,200) : money.Price(country,currency,EconomyCategory.Administration,diplomatic ? 2500 : 5000);
            price=Skills.Discount(price,5*Skills.Level(driver,SkillKind.Bureaucracy));
            string label=CountryAccess.Label(status)+". "+InterfaceText.Translate(countries.First(c=>c.Key==target).Value)+
                (price.IsZero ? GameLanguage.Text(". Бесплатно.",". Free of charge.") : GameLanguage.Text(". Стоимость ",". Cost: ")+money.DescribeAmount(currency,price)+".");
            if(ChoiceScreen.Choose(ActiveScreen,label,"Оформить","Назад")!=0) return null;
            CountryRecord previous=null;
            if(driver.Countries!=null) driver.Countries.TryGetValue(target,out previous);
            if(previous!=null) previous=new CountryRecord {Status=previous.Status,Basis=previous.Basis};
            if(!money.Debit(driver,currency,price)) return "Недостаточно средств.";
            if(!CountryAccess.GrantPermit(driver,target,status,diplomatic ? "Дипломатическое учреждение" : "Государственное учреждение")) {
                money.Credit(driver,currency,price); return "Статус уже получен.";
            }
            try { SaveTripTime(); }
            catch { if(previous==null) driver.Countries.Remove(target); else driver.Countries[target]=previous; money.Credit(driver,currency,price); throw; }
            sound.Play(Cue.Stamp);
            sound.Play(Cue.Cash,delayMs:650);
            return CountryAccess.Label(status)+GameLanguage.Text(" оформлен. "," granted. ")+InterfaceText.Translate(countries.First(c=>c.Key==target).Value)+".";
        }
    }
}
