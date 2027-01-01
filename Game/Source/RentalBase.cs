using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;

namespace AudioDrive {
    sealed class RentalBase {
        public TaxiPoint Location {get;set;}
        public string Start {get;set;}
        public string End {get;set;}
        public string Currency {get;set;}
        public string DailyMinor {get;set;}
        public bool Cancelled {get;set;}
        public List<InventoryItem> Storage {get;set;}
        public RentalBase() { Storage=new List<InventoryItem>(); }
        internal DateTimeOffset Begins { get { DateTimeOffset value; return GameClock.TryRead(Start,out value) ? value : DateTimeOffset.MaxValue; } }
        internal DateTimeOffset Expires { get { DateTimeOffset value; return GameClock.TryRead(End,out value) ? value : DateTimeOffset.MinValue; } }
        internal bool Reserved(DateTimeOffset now) { return !Cancelled && now<Expires; }
        internal bool Active(DateTimeOffset now) { return Reserved(now) && now>=Begins; }
        internal BigInteger Daily { get { return BigInteger.Parse(DailyMinor,CultureInfo.InvariantCulture); } }
        internal string Label(DateTimeOffset now) {
            if(GameLanguage.Code==GameLanguage.Polish) {
                string state=Cancelled ? "Wynajem przerwany" : now>=Expires ? "Wynajem zakończony" :
                    now<Begins ? "Zarezerwowano" : "Baza tymczasowa";
                return $"{Location.Label}. {state}. Od {Begins:dd.MM.yyyy} do {Expires.AddDays(-1):dd.MM.yyyy} włącznie.";
            }
            if(GameLanguage.Code==GameLanguage.English) {
                string status=Cancelled ? "Rental ended early" : now>=Expires ? "Rental expired" :
                    now<Begins ? "Reserved" : "Temporary base";
                return $"{Location.Label}. {status}. From {Begins:dd.MM.yyyy} through {Expires.AddDays(-1):dd.MM.yyyy}, inclusive.";
            }
            return Location.Label+". "+(Cancelled ? "Аренда прекращена" : now>=Expires ? "Аренда завершена" : now<Begins ? "Забронировано" : "Временная база")+
                ". С "+Begins.ToString("dd.MM.yyyy")+" по "+Expires.AddDays(-1).ToString("dd.MM.yyyy")+" включительно.";
        }
        internal bool Matches(World world,Spot point) {
            if(Location.OsmId!=0 && point.OsmId!=0) return Location.OsmId==point.OsmId && Location.OsmType==point.OsmType;
            var coordinates=world.Location.Geographic(point.X,point.Y);
            return Math.Abs(coordinates.Item1-Location.Latitude)<0.00005 && Math.Abs(coordinates.Item2-Location.Longitude)<0.0001;
        }
        internal Spot Resolve(World world) { return Location.Resolve(world); }
    }
    static class Lodging {
        internal static int DailyUsd(Spot point) {
            string access=MapLocation.Tag(point.Tags,"access");
            if(RoadAccess.Restricted(access) || access=="employees" || access=="members" || MapLocation.Tag(point.Tags,"disused")=="yes" || MapLocation.Tag(point.Tags,"abandoned")=="yes") return 0;
            switch(MapLocation.Tag(point.Tags,"tourism")) {
                case "hotel": return 160;
                case "motel": return 90;
                case "hostel": return 40;
                case "guest_house": return 90;
                case "apartment": return 120;
                case "chalet": return 130;
                case "alpine_hut": case "wilderness_hut": return 50;
                case "camp_site": return MapLocation.Tag(point.Tags,"cabins")=="yes" ? 60 : 0;
                default: return 0;
            }
        }
        internal static bool Matches(Spot point) { return DailyUsd(point)>0; }
        internal static BigInteger SleepPrice(BigInteger daily) { return (daily+1)/3; }
        internal static bool BuySleep(DriverProfile driver,GameCurrencies money,string currency,BigInteger price,DateTimeOffset now,Action<DateTimeOffset> commit) {
            var end=now.AddHours(8);
            if(!money.Debit(driver,currency,price)) return false;
            try { commit(end); }
            catch { money.Credit(driver,currency,price); throw; }
            return true;
        }
        internal static DateTimeOffset Midnight(DateTimeOffset time) { return new DateTimeOffset(time.Year,time.Month,time.Day,0,0,0,time.Offset); }
        internal static int Days(DateTimeOffset start,DateTimeOffset last) { return (last.Date-start.Date).Days+1; }
        internal static RentalBase Book(DriverProfile driver,TaxiPoint point,GameCurrencies money,string currency,BigInteger daily,DateTimeOffset start,DateTimeOffset last,Action save) {
            int days=Days(start,last);
            if(driver.Rentals.Any(r=>!r.Cancelled && r.Expires>start && r.Begins<=last &&
                (point.OsmId!=0 && r.Location.OsmId==point.OsmId && r.Location.OsmType==point.OsmType || point.OsmId==0 && Math.Abs(r.Location.Latitude-point.Latitude)<0.00005 && Math.Abs(r.Location.Longitude-point.Longitude)<0.0001))) return null;
            if(days<1 || daily<=0 || !money.Debit(driver,currency,daily*days)) return null;
            var rental=new RentalBase {Location=point,Currency=currency,DailyMinor=daily.ToString(CultureInfo.InvariantCulture),Start=GameClock.Stamp(start),End=GameClock.Stamp(last.AddDays(1))};
            driver.Rentals.Add(rental);
            try { save(); } catch { driver.Rentals.Remove(rental); money.Credit(driver,currency,daily*days); throw; }
            return rental;
        }
        internal static BigInteger Refund(RentalBase rental,DateTimeOffset now) {
            if(!rental.Reserved(now)) return BigInteger.Zero;
            var firstUnused=now<rental.Begins ? rental.Begins : Midnight(now).AddDays(1);
            int days=Math.Max(0,(rental.Expires.Date-firstUnused.Date).Days);
            return rental.Daily*days*70/100;
        }
        internal static bool Cancel(DriverProfile driver,RentalBase rental,GameCurrencies money,DateTimeOffset now,Action save) {
            if(!rental.Reserved(now)) return false;
            var refund=Refund(rental,now);
            rental.Cancelled=true; if(refund>0) money.Credit(driver,rental.Currency,refund);
            try { save(); } catch { rental.Cancelled=false; if(refund>0) money.Debit(driver,rental.Currency,refund); throw; }
            return true;
        }
    }
    sealed partial class GameWindow {
        RentalBase storageRental;
        bool reclaimRental;
        RentalBase[] NearbyRentals(bool activeOnly=true) {
            var driver=TaxiDriver;
            if(driver==null || world.Location==null) return new RentalBase[0];
            return driver.Rentals.Where(r=>!activeOnly || r.Active(tripTime.Now)).Where(r=>{
                var location=world.Location.Point(r.Location.Latitude,r.Location.Longitude);
                return r.Location.Level==RoadLinks.Level(car.Lane) && MapLocation.Distance(location,car.X,car.Y)<=PointInteraction.Radius;
            }).ToArray();
        }
        RentalBase LocalStorageRental() { return storageRental??(PermanentBaseNearby() ? null : NearbyRentals().FirstOrDefault()); }
        string RentalAt(Spot point) {
            var driver=TaxiDriver;
            if(driver==null || world.Location==null) return "Аренда доступна в поездке за персонажа.";
            while(true) {
                var bookings=driver.Rentals.Where(r=>r.Matches(world,point) && (r.Reserved(tripTime.Now) || r.Storage.Count>0)).ToArray();
                int choice=ChoiceScreen.Choose(ActiveScreen,point.Name,new[]{"Арендовать жильё","Поспать 8 часов"}.Concat(bookings.Select(r=>r.Label(tripTime.Now))).Concat(new[]{"Назад"}).ToArray());
                if(choice<0 || choice>=bookings.Length+2) return null;
                if(choice==0) {
                    if(bookings.Any(r=>r.Reserved(tripTime.Now))) { ShowResult("В этом месте уже есть действующая или будущая аренда."); continue; }
                    BookRental(point,driver); continue;
                }
                if(choice==1) {
                    string result=SleepAtLodging(point,driver);
                    if(result!=null) return result;
                    continue;
                }
                var rental=bookings[choice-2];
                var options=new List<string>();
                if(rental.Active(tripTime.Now)) options.Add("Войти в жильё");
                if(rental.Reserved(tripTime.Now)) options.Add("Прекратить аренду досрочно");
                if(!rental.Active(tripTime.Now) && rental.Storage.Count>0) options.Add("Забрать оставленные вещи");
                options.Add("Назад");
                int action=ChoiceScreen.Choose(ActiveScreen,rental.Label(tripTime.Now),options.ToArray());
                if(action<0 || action>=options.Count-1) continue;
                if(options[action]=="Войти в жильё") UseBase(rental);
                else if(options[action]=="Прекратить аренду досрочно") {
                    var refund=Lodging.Refund(rental,tripTime.Now);
                    if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Прекратить аренду сейчас? Возврат: ","End the rental now? Refund: ")+
                        money.DescribeAmount(rental.Currency,refund)+".","Назад","Прекратить")==1 && Lodging.Cancel(driver,rental,money,tripTime.Now,SaveTripTime))
                        ShowResult(GameLanguage.Text("Аренда прекращена. Возвращено ","Rental ended. Refunded ")+money.DescribeAmount(rental.Currency,refund)+".");
                } else {
                    storageRental=rental; reclaimRental=true;
                    try { ShowBaseStorage(); } finally { storageRental=null; reclaimRental=false; }
                }
            }
        }
        BigInteger RentalDailyPrice(Spot point,string country,string currency) {
            return Skills.Discount(money.Price(country,currency,EconomyCategory.Restaurant,Lodging.DailyUsd(point)*100),VisitDiscount(point,SkillKind.Economy));
        }
        string SleepAtLodging(Spot point,DriverProfile driver) {
            if(!PointInteraction.IsOpen(point,tripTime.Now)) return "Место сейчас закрыто.";
            string country,currency;
            if(!PointCurrency(point,out country,out currency)) return "Не удалось определить валюту услуги.";
            var price=Lodging.SleepPrice(RentalDailyPrice(point,country,currency));
            string amount=money.DescribeAmount(currency,price);
            if(ChoiceScreen.Choose(ActiveScreen,point.Name,GameLanguage.Text("Поспать 8 часов за ","Sleep for 8 hours for ")+amount+".","Назад")!=0) return null;
            var previous=driver.CurrentNeeds;
            if(!Lodging.BuySleep(driver,money,currency,price,tripTime.Now,time=>CommitParkedTime(time,car,NeedsActivity.Sleeping)))
                return GameLanguage.Text($"Недостаточно средств в валюте {currency}. Стоимость {amount}.",
                    $"Insufficient funds in {currency}. Cost: {amount}.",$"Za mało środków w walucie {currency}. Koszt: {amount}.");
            car.AdvanceParkedTime(TimeSpan.FromHours(8).TotalSeconds);
            sound.Play(Cue.Yawn); sound.Play(Cue.Cash,delayMs:1800);
            return (GameLanguage.Text($"Вы поспали 8 часов. Бодрость 100 процентов. Списано {amount}. ",
                $"You slept for 8 hours. Energy is at 100 percent. Charged {amount}. ",$"Sen trwał 8 godzin. Energia: 100 procent. Pobrano {amount}. ")+FormatTime(tripTime.Now)+" "+driver.CurrentNeeds.WarningsSince(previous)).TrimEnd();
        }
        void BookRental(Spot point,DriverProfile driver) {
            string country,currency;
            if(!PointCurrency(point,out country,out currency)) { ShowResult("Не удалось определить валюту аренды."); return; }
            var daily=RentalDailyPrice(point,country,currency);
            int choice=ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Стоимость за сутки: ","Daily rate: ")+
                money.DescribeAmount(currency,daily)+".","Начать сегодня","Начать завтра","Назад");
            if(choice<0 || choice>1) return;
            var start=Lodging.Midnight(tripTime.Now).AddDays(choice);
            DateTimeOffset last;
            using(var form=new Form {Text=Program.GameName,AccessibleRole=AccessibleRole.Window,Width=460,Height=130,StartPosition=FormStartPosition.CenterParent})
            using(var input=new TextBox {Dock=DockStyle.Top,AccessibleName=GameLanguage.Text(
                "Дата окончания аренды включительно, день месяц год через точку",
                "Last day of rental, inclusive. Use day, month and year separated by dots."),Text=start.ToString("dd.MM.yyyy")}) {
                var ok=MapManager.ButtonFor("Подтвердить"); var cancel=MapManager.ButtonFor("Назад");
                ok.DialogResult=DialogResult.OK; cancel.DialogResult=DialogResult.Cancel;
                form.Controls.Add(input); form.Controls.Add(MapManager.Buttons(ok,cancel)); form.AcceptButton=ok; form.CancelButton=cancel; form.ActiveControl=input;
                if(form.ShowDialog(ActiveScreen)!=DialogResult.OK) return;
                DateTime date;
                if(!DateTime.TryParseExact(input.Text.Trim(),new[]{"d.M.yyyy","dd.MM.yyyy"},CultureInfo.InvariantCulture,DateTimeStyles.None,out date) || date.Date<start.Date || date.Year>=9999) { ShowResult("Укажите дату не раньше начала аренды."); return; }
                last=new DateTimeOffset(date.Date,start.Offset);
            }
            int days=Lodging.Days(start,last);
            string total=money.DescribeAmount(currency,daily*days);
            if(ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text($"Аренда на {days} суток, по {last:dd.MM.yyyy} включительно. Стоимость {total}.",
                $"Rental for {days} days, through {last:dd.MM.yyyy}, inclusive. Total: {total}.",$"Wynajem, liczba dób: {days}, do {last:dd.MM.yyyy} włącznie. Koszt: {total}."),"Назад","Оплатить")==1) {
                var rental=Lodging.Book(driver,TaxiPoint.From(world,point),money,currency,daily,start,last,SaveTripTime);
                ShowResult(rental==null ? "Недостаточно средств." : rental.Label(tripTime.Now));
            }
        }
    }
}
