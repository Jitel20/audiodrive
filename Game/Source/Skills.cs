using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;

namespace AudioDrive {
    enum SkillKind { Fuel, CarCare, Stamina, Modesty, Passenger, Courier, Professional, Trade, Economy, Capacity, Bureaucracy }
    enum LearningPlace { None, Library, School, Advanced }
    sealed class SkillBook {
        public readonly SkillKind Kind;
        public readonly string Name,Title,Author,Description;
        public readonly int Year;
        public SkillBook(SkillKind kind,string name,string title,string author,int year,string description) {
            Kind=kind; Name=name; Title=title; Author=author; Year=year; Description=description;
        }
        public string[] CreateCard() { return new[]{
            GameLanguage.Text("Название: ","Title: ")+InterfaceText.Translate(Title),
            GameLanguage.Text("Автор: ","Author: ")+InterfaceText.Translate(Author),
            GameLanguage.Text("Год издания: ","Publication year: ")+Year,
            GameLanguage.Text("Описание: ","Description: ")+InterfaceText.Translate(Description),
            GameLanguage.Text("Открываемый навык: ","Unlocks skill: ")+InterfaceText.Translate(Name)}; }
    }
    sealed class LearningRecord {
        public string Skill {get;set;}
        public int Level {get;set;}
        public string Date {get;set;}
        public string Institution {get;set;}
        public string Country {get;set;}
    }
    sealed class DiscountVisit {
        public double Latitude {get;set;}
        public double Longitude {get;set;}
        public int? Trade {get;set;}
        public int? Economy {get;set;}
    }
    static class Skills {
        internal static readonly SkillBook[] Books={
            new SkillBook(SkillKind.Fuel,"Экономичное вождение","Каждый литр на счету","Андреас Бергер",2019,"Немецкий автоинструктор Андреас Бергер объясняет, как грамотно управлять автомобилем, избегать лишних ускорений и проезжать больше километров на одном баке. Практические советы пригодятся каждому водителю."),
            new SkillBook(SkillKind.CarCare,"Уход за автомобилем","Автомобиль как новый","Сергей Мельников",2021,"Опытный специалист по уходу за автомобилями раскрывает секреты сохранения их привлекательного внешнего вида. Простые повседневные привычки помогут вам реже посещать автомойку."),
            new SkillBook(SkillKind.Stamina,"Выносливость","Дольше, чем вчера","Эрик Лундберг",2018,"Шведский исследователь человеческой работоспособности рассказывает о грамотном распределении сил в течение дня. Вы научитесь сохранять концентрацию и бодрость даже во время продолжительных поездок."),
            new SkillBook(SkillKind.Modesty,"Неприхотливость","Искусство довольствоваться малым","Кэндзи Мори",2016,"Японский путешественник делится опытом многочисленных экспедиций и рассказывает, как адаптироваться к дороге, изменчивому распорядку дня и ограниченным бытовым удобствам."),
            new SkillBook(SkillKind.Passenger,"Общение с пассажирами","Пассажир на заднем сиденье","Александр Вишневский",2023,"За двадцать лет работы в такси автор встретил тысячи самых разных людей. Его книга научит находить общий язык с пассажирами и превращать обычную поездку в приятное путешествие."),
            new SkillBook(SkillKind.Courier,"Курьерское мастерство","От двери до двери","Марко Беллини",2022,"Итальянский курьер рассказывает о тонкостях доставки, взаимодействии с заведениями и получателями заказов. Книга поможет разобраться в профессии и завоевать доверие клиентов."),
            new SkillBook(SkillKind.Professional,"Профессиональное развитие","Опыт, который остаётся с тобой","Элизабет Морган",2020,"Британский специалист по профессиональному образованию объясняет, как извлекать ценные уроки из повседневной работы. Даже самый простой заказ может стать источником новых знаний."),
            new SkillBook(SkillKind.Trade,"Торговля","Искусство выгодной покупки","Карим Аль-Мансури",2017,"Потомственный торговец знакомит читателя с искусством переговоров, поиском выгодных предложений и тонкостями общения с продавцами. Отныне обычный поход в магазин может стать возможностью сэкономить."),
            new SkillBook(SkillKind.Economy,"Экономность","Нет краше Красной Цены","Геннадий Копейкин",2025,"Геннадий Копейкин знает цену каждой заработанной копейке. В своей книге он рассказывает, как меньше платить за повседневные услуги, находить выгодные предложения и сохранять семейный бюджет."),
            new SkillBook(SkillKind.Capacity,"Грузоподъёмность","Всё своё ношу с собой","Анна Ковальская",2019,"Польская путешественница и специалист по логистике делится секретами компактной упаковки и рационального размещения вещей. После прочтения книги в вашем инвентаре найдётся место ещё для пары полезных предметов."),
            new SkillBook(SkillKind.Bureaucracy,"Бюрократия","Russian Government Process","Улукбек Петров",2024,"Улукбек Петров - признанный гений во взаимодействии с государственными структурами. Его книга позволит вам сделать первый шаг на пути познания бюрократии. Поход в МФЦ перестанет быть для вас чем-то непонятным, а законы и другие официальные бумаги раскроются с новой стороны.")
        };
        static readonly int[] Costs={0,100,250,500,750,1000};
        internal static int Level(DriverProfile driver,SkillKind kind) {
            int level;
            return driver!=null && driver.SkillLevels!=null && driver.SkillLevels.TryGetValue(kind.ToString(),out level) ? Math.Max(0,Math.Min(5,level)) : 0;
        }
        internal static int Cost(int level) { return Costs[level]; }
        internal static int Hours(int level) { return 5*level; }
        internal static LearningPlace Required(int level) { return level==1 ? LearningPlace.Library : level<=3 ? LearningPlace.School : LearningPlace.Advanced; }
        internal static string PlaceLabel(LearningPlace place) { return place==LearningPlace.Library ? "Библиотека" : place==LearningPlace.School ? "Школа" : "Учебное заведение"; }
        internal static double Factor(DriverProfile driver,SkillKind kind,int percent) { return 1-Level(driver,kind)*percent/100.0; }
        internal static decimal Experience(DriverProfile driver,decimal basis) { return basis*(100+5*Level(driver,SkillKind.Professional))/100; }
        internal static int ExperienceQuote(DriverProfile driver,DriverNeeds needs,decimal basis,out decimal remainder,int penalty=-1) {
            if(penalty<0) penalty=Realism.Penalty;
            decimal extra=needs.ExperienceAfterNeeds(Experience(driver,basis)-basis,penalty)+(driver==null ? 0 : driver.SkillExperienceRemainder);
            int whole=(int)Math.Floor(extra);
            remainder=extra-whole;
            return (int)Math.Round(needs.ExperienceAfterNeeds(basis,penalty),MidpointRounding.AwayFromZero)+whole;
        }
        internal static int ExperienceQuote(DriverProfile driver,DriverNeeds needs,decimal basis,int penalty=-1) {
            decimal remainder;
            return ExperienceQuote(driver,needs,basis,out remainder,penalty);
        }
        internal static int Reputation(DriverProfile driver,int basis,double appearance,bool courier,TaxiAccount account=null,bool commit=false,int penalty=-1) {
            var quote=ReputationQuote(driver,basis,appearance,courier,account,penalty);
            if(commit && account!=null) account.ReputationRemainder=quote.Remainder;
            return quote.Points;
        }
        internal static (int Points,int Remainder) ReputationQuote(DriverProfile driver,int basis,double appearance,bool courier,TaxiAccount account,int penalty) {
            if(penalty<0) penalty=Realism.Penalty;
            int level=Level(driver,courier ? SkillKind.Courier : SkillKind.Passenger);
            int condition=(appearance<15 ? 50 : appearance<30 ? 75 : 100)-penalty;
            int numerator=basis*5*level*condition+(account==null ? 0 : account.ReputationRemainder);
            return (Drive.AppearanceReputation(basis,appearance,penalty)+numerator/10000,numerator%10000);
        }
        internal static int StackDiscounts(int brand,int skill) { return Math.Min(100,brand+skill); }
        internal static BigInteger Discount(BigInteger price,int percent) { return price<=0 ? price : BigInteger.Max(1,(price*(100-percent)+50)/100); }
        internal static int DiscountRoll(int level,int roll) {
            int large=level==5 ? 10 : level==4 ? 3 : 0;
            return roll<large ? 25 : roll<large+5*level ? 10 : 0;
        }
        internal static int BorderMinutes(DriverProfile driver,int minutes) { return (int)Math.Round(minutes*Factor(driver,SkillKind.Bureaucracy,10),MidpointRounding.AwayFromZero); }
        internal static void PruneVisits(DriverProfile driver,MapLocation map,double x,double y) {
            if(driver==null || map==null || driver.DiscountVisits.Count==0) return;
            foreach(var pair in driver.DiscountVisits.ToArray()) {
                var point=map.Point(pair.Value.Latitude,pair.Value.Longitude);
                if(MapLocation.Distance(point,x,y)>PointInteraction.Radius) driver.DiscountVisits.Remove(pair.Key);
            }
        }
        internal static int VisitDiscount(DriverProfile driver,MapLocation map,Spot point,SkillKind kind,Random random,Action save) {
            int level=Level(driver,kind);
            if(level==0 || map==null) return 0;
            var coordinates=map.Geographic(point.X,point.Y);
            string key=point.OsmId!=0 ? point.OsmType+":"+point.OsmId : coordinates.Item1.ToString("F6",CultureInfo.InvariantCulture)+":"+coordinates.Item2.ToString("F6",CultureInfo.InvariantCulture);
            DiscountVisit visit; bool created=!driver.DiscountVisits.TryGetValue(key,out visit);
            if(created) { visit=new DiscountVisit {Latitude=coordinates.Item1,Longitude=coordinates.Item2}; driver.DiscountVisits.Add(key,visit); }
            int? old=kind==SkillKind.Trade ? visit.Trade : visit.Economy;
            if(old.HasValue) return old.Value;
            int result=DiscountRoll(level,random.Next(100));
            if(kind==SkillKind.Trade) visit.Trade=result; else visit.Economy=result;
            try { save(); } catch { if(created) driver.DiscountVisits.Remove(key); else if(kind==SkillKind.Trade) visit.Trade=null; else visit.Economy=null; throw; }
            return result;
        }
        internal static string Effect(SkillKind kind,int level) {
            if(GameLanguage.Code==GameLanguage.Polish) {
                switch(kind) {
                    case SkillKind.Fuel: return $"Zużycie paliwa: minus {3*level}%.";
                    case SkillKind.CarCare: return $"Pogarszanie się wyglądu samochodu: minus {5*level}%.";
                    case SkillKind.Stamina: return $"Utrata energii: minus {3*level}%.";
                    case SkillKind.Modesty: return $"Wzrost głodu i pragnienia: minus {3*level}%.";
                    case SkillKind.Passenger: return $"Reputacja w taksówkach: plus {5*level}%.";
                    case SkillKind.Courier: return $"Reputacja w dostawach: plus {5*level}%.";
                    case SkillKind.Professional: return $"Podstawowe doświadczenie: plus {5*level}%.";
                    case SkillKind.Trade: case SkillKind.Economy:
                        return $"Szansa na zniżkę 10%: {5*level}%. Szansa na zniżkę 25%: {(level==5 ? 10 : level==4 ? 3 : 0)}%.";
                    case SkillKind.Capacity: return $"Dodatkowe miejsca w ekwipunku: {2*level}.";
                    default: return $"Opłaty państwowe: minus {5*level}%. Czas na granicy: minus {10*level}%.";
                }
            }
            if(GameLanguage.Code==GameLanguage.English) {
                switch(kind) {
                    case SkillKind.Fuel: return $"Fuel consumption: minus {3*level}%.";
                    case SkillKind.CarCare: return $"Exterior condition deterioration: minus {5*level}%.";
                    case SkillKind.Stamina: return $"Energy loss: minus {3*level}%.";
                    case SkillKind.Modesty: return $"Hunger and thirst increase: minus {3*level}%.";
                    case SkillKind.Passenger: return $"Taxi reputation: plus {5*level}%.";
                    case SkillKind.Courier: return $"Delivery reputation: plus {5*level}%.";
                    case SkillKind.Professional: return $"Base experience: plus {5*level}%.";
                    case SkillKind.Trade: case SkillKind.Economy:
                        return $"Chance of a 10% discount: {5*level}%. Chance of a 25% discount: {(level==5 ? 10 : level==4 ? 3 : 0)}%.";
                    case SkillKind.Capacity: return $"Additional inventory slots: {2*level}.";
                    default: return $"Government fees: minus {5*level}%. Border waiting time: minus {10*level}%.";
                }
            }
            switch(kind) {
                case SkillKind.Fuel: return "Расход топлива: минус "+(3*level)+"%.";
                case SkillKind.CarCare: return "Скорость ухудшения внешнего вида: минус "+(5*level)+"%.";
                case SkillKind.Stamina: return "Скорость потери бодрости: минус "+(3*level)+"%.";
                case SkillKind.Modesty: return "Скорость роста голода и жажды: минус "+(3*level)+"%.";
                case SkillKind.Passenger: return "Репутация такси: плюс "+(5*level)+"%.";
                case SkillKind.Courier: return "Репутация доставки: плюс "+(5*level)+"%.";
                case SkillKind.Professional: return "Базовый опыт: плюс "+(5*level)+"%.";
                case SkillKind.Trade: case SkillKind.Economy: return "Вероятность скидки 10%: "+(5*level)+"%. Вероятность скидки 25%: "+(level==5 ? 10 : level==4 ? 3 : 0)+"%.";
                case SkillKind.Capacity: return "Дополнительные ячейки инвентаря: "+(2*level)+".";
                default: return "Государственные сборы: минус "+(5*level)+"%. Время на границе: минус "+(10*level)+"%.";
            }
        }
        static readonly HashSet<string> SchoolPlaces=new HashSet<string>{"school","primary_school","secondary_school","high_school","grammar_school","prep_school"};
        static readonly HashSet<string> AdvancedPlaces=new HashSet<string>{"university","college","training","centre","language_school","music_school","driving_school","dancing_school","kindergarten","adult_education","education","educational_institution","academy","vocational_school"};
        internal static LearningPlace Classify(Spot point) { return Classify(point.Tags); }
        internal static LearningPlace Classify(Dictionary<string,string> tags) {
            string amenity=MapLocation.Tag(tags,"amenity"), education=MapLocation.Tag(tags,"education"), building=MapLocation.Tag(tags,"building");
            if(amenity=="" && education=="" && building!="library" && building!="school" && building!="college" && building!="university" && building!="kindergarten") return LearningPlace.None;
            string access=MapLocation.Tag(tags,"access");
            if(access=="no" || access=="private" || access=="employees" || MapLocation.Tag(tags,"disused")=="yes" || MapLocation.Tag(tags,"abandoned")=="yes") return LearningPlace.None;
            if(amenity=="library" || education=="library" || amenity=="" && building=="library") return LearningPlace.Library;
            if(SchoolPlaces.Contains(amenity) || SchoolPlaces.Contains(education) || amenity=="" && education=="" && building=="school") return LearningPlace.School;
            bool mappedEducation=education!="" && education!="no" && education!="disused" && education!="abandoned";
            return AdvancedPlaces.Contains(amenity) || mappedEducation || amenity=="" && education=="" && (building=="college" || building=="university" || building=="kindergarten") ? LearningPlace.Advanced : LearningPlace.None;
        }
        internal static bool Register(DriverProfiles profiles,DriverProfile driver,bool library,Action save) {
            if(!string.IsNullOrEmpty(library ? driver.LibraryNumber : driver.EducationNumber)) return false;
            int length=library ? 10 : 12;
            var existing=new HashSet<string>(profiles.Drivers.Select(p=>library ? p.LibraryNumber : p.EducationNumber));
            string number;
            using(var rng=RandomNumberGenerator.Create()) {
                var bytes=new byte[length]; do { rng.GetBytes(bytes); number=string.Concat(bytes.Select(b=>(char)('0'+b%10))); } while(existing.Contains(number));
            }
            if(library) driver.LibraryNumber=number; else driver.EducationNumber=number;
            try { save(); } catch { if(library) driver.LibraryNumber=null; else driver.EducationNumber=null; throw; }
            return true;
        }
        internal static bool Learn(DriverProfile driver,SkillKind kind,LearningPlace place,DateTimeOffset now,string institution,string country,Action<DateTimeOffset> commit) {
            int previous=Level(driver,kind),next=previous+1;
            if(next>5 || Required(next)!=place || driver.Experience<Cost(next) || string.IsNullOrEmpty(place==LearningPlace.Library ? driver.LibraryNumber : driver.EducationNumber)) return false;
            var record=new LearningRecord {Skill=kind.ToString(),Level=next,Date=GameClock.Stamp(now.AddHours(Hours(next))),Institution=institution,Country=country};
            string key=kind.ToString(); bool existed=driver.SkillLevels.ContainsKey(key); int oldCapacity=driver.InventoryCapacity;
            driver.Experience-=Cost(next); driver.SkillLevels[key]=next; driver.LearningHistory.Add(record);
            if(kind==SkillKind.Capacity) driver.InventoryCapacity+=2;
            try { commit(now.AddHours(Hours(next))); }
            catch { driver.Experience+=Cost(next); if(existed) driver.SkillLevels[key]=previous; else driver.SkillLevels.Remove(key); driver.InventoryCapacity=oldCapacity; driver.LearningHistory.Remove(record); throw; }
            return true;
        }
    }
}
