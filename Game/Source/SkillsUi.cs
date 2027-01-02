using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace AudioDrive {
    sealed partial class GameWindow {
        string CitizenshipLabel(DriverProfile driver) {
            string code=driver.PrimaryCitizenship??driver.Country;
            return CountryLabel(code);
        }
        string CountryLabel(string code) { return InterfaceText.Translate(PhoneData.Countries(root).FirstOrDefault(c=>c.Key==code).Value??code); }
        string Identity(DriverProfile driver) {
            return driver.FullName+GameLanguage.Text(". Первичное гражданство: ",". Primary citizenship: ")+
                InterfaceText.Translate(CitizenshipLabel(driver))+".";
        }
        void ShowSkills(DriverProfile driver,IWin32Window owner) {
            if(driver==null) return;
            while(true) {
                int choice=ChoiceScreen.Choose(owner,GameLanguage.Text("Навыки. Опыт: ","Skills. XP: ")+driver.Experience+".",Skills.Books.Select(book=>InterfaceText.Translate(book.Name)+GameLanguage.Text(". Уровень ",". Level ")+Skills.Level(driver,book.Kind)+GameLanguage.Text(" из 5"," of 5")).Concat(new[]{"Назад"}).ToArray());
                if(choice<0 || choice>=Skills.Books.Length) return;
                var item=Skills.Books[choice]; int level=Skills.Level(driver,item.Kind);
                var rows=new List<string>{InterfaceText.Translate(item.Name),GameLanguage.Text("Уровень ","Level ")+level+GameLanguage.Text(" из 5."," of 5."),Skills.Effect(item.Kind,level)};
                if(level<5) rows.AddRange(new[]{GameLanguage.Text("Следующий уровень: ","Next level: ")+(level+1),Skills.Effect(item.Kind,level+1),GameLanguage.Text("Стоимость: ","Cost: ")+Skills.Cost(level+1)+GameLanguage.Text(" опыта. Время: "," XP. Time: ")+Skills.Hours(level+1)+GameLanguage.Text(" ч."," hours."),GameLanguage.Text("Место: ","Location: ")+InterfaceText.Translate(Skills.PlaceLabel(Skills.Required(level+1)))+"."});
                else rows.Add(GameLanguage.Text("Навык полностью развит.","Skill fully developed."));
                if(item.Kind==SkillKind.Professional && level<5) rows.Add(TripWarnings.SkillPayback(driver,level+1));
                DetailScreen.Show(owner,InterfaceText.Translate(item.Name),rows);
            }
        }
        string LearningAt(Spot point,LearningPlace place) {
            var driver=TaxiDriver;
            if(driver==null) return "Обучение доступно персонажу.";
            bool library=place==LearningPlace.Library;
            string system=library ? GameLanguage.Text("Всемирная библиотечная система (ВБС)","World Library System (WLS)") : GameLanguage.Text("Единая Всемирная Образовательная Система (ЕВОС)","Unified World Education System (UWES)");
            if(string.IsNullOrEmpty(library ? driver.LibraryNumber : driver.EducationNumber)) {
                if(ChoiceScreen.Choose(ActiveScreen,system+GameLanguage.Text(". Бесплатная регистрация открывает доступ к ",". Free registration gives access to ")+(library ? GameLanguage.Text("книгам во всех библиотеках мира.","books in libraries worldwide.") : GameLanguage.Text("курсам во всех учебных заведениях мира.","courses in educational institutions worldwide."))+" "+Identity(driver),"Зарегистрироваться","Назад")!=0) return null;
                if(Skills.Register(tripProfiles,driver,library,SaveTripTime)) ShowResult(GameLanguage.Text("Регистрация завершена. ","Registration complete. ")+(library ? GameLanguage.Text("Номер читательского билета: ","Library card number: ")+driver.LibraryNumber : GameLanguage.Text("Номер учётной записи: ","Account number: ")+driver.EducationNumber)+".");
            }
            while(true) {
                int action=ChoiceScreen.Choose(ActiveScreen,system,library ? "Каталог книг" : "Учебные курсы","Учётная запись","История обучения","Назад");
                if(action<0 || action==3) return null;
                if(action==1) {
                    DetailScreen.Show(ActiveScreen,"Учётная запись",new[]{GameLanguage.Text("Фамилия: ","Surname: ")+(driver.Surname??""),GameLanguage.Text("Имя: ","First name: ")+driver.Name,GameLanguage.Text("Первичное гражданство: ","Primary citizenship: ")+CitizenshipLabel(driver),
                        library ? GameLanguage.Text("Номер читательского билета: ","Library card number: ")+driver.LibraryNumber : GameLanguage.Text("Номер учётной записи: ","Account number: ")+driver.EducationNumber,
                        library ? GameLanguage.Text("Прочитано книг: ","Books read: ")+driver.LearningHistory.Count(r=>r.Level==1) : GameLanguage.Text("Завершено курсов: ","Courses completed: ")+driver.LearningHistory.Count(r=>r.Level>1)});
                    continue;
                }
                if(action==2) {
                    var history=driver.LearningHistory.Where(r=>library ? r.Level==1 : r.Level>1).Select(r=>{
                        var book=Skills.Books.FirstOrDefault(b=>b.Kind.ToString()==r.Skill);
                        DateTimeOffset date; string time=GameClock.TryRead(r.Date,out date) ? FormatTime(date) : r.Date;
                        return (book==null ? r.Skill : library ? InterfaceText.Translate(book.Title) : InterfaceText.Translate(book.Name))+GameLanguage.Text(", уровень ",", level ")+r.Level+". "+time+". "+r.Institution+(string.IsNullOrEmpty(r.Country) ? "" : ", "+CountryLabel(r.Country));
                    }).ToArray();
                    DetailScreen.Show(ActiveScreen,"История обучения",history.Length==0 ? new[]{"История пуста."} : history);
                    continue;
                }
                if(library) ShowBooks(driver,point); else ShowCourses(driver,point,place);
            }
        }
        void ShowBooks(DriverProfile driver,Spot point) {
            while(true) {
                int choice=ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Каталог. Опыт: ","Book catalog. XP: ")+driver.Experience+".",Skills.Books.Select(b=>InterfaceText.Translate(b.Title)+(Skills.Level(driver,b.Kind)>0 ? GameLanguage.Text(". Прочитана",". Read") : "")).Concat(new[]{"Назад"}).ToArray());
                if(choice<0 || choice>=Skills.Books.Length) return;
                var book=Skills.Books[choice];
                bool alreadyRead=Skills.Level(driver,book.Kind)>0;
                DetailScreen.Show(ActiveScreen,InterfaceText.Translate(book.Title),book.CreateCard().Concat(new[]{alreadyRead ? "Книга уже прочитана." : "Стоимость: 100 опыта. Время: 5 часов."}));
                if(alreadyRead) continue;
                if(ChoiceScreen.Choose(ActiveScreen,InterfaceText.Translate(book.Title)+". "+Skills.Effect(book.Kind,1)+GameLanguage.Text(". Стоимость 100 опыта, 5 часов.",". Cost: 100 XP, 5 hours.")+StudyPreview(driver,book,1),"Прочитать книгу","Назад")==0) CompleteLearning(driver,book,point,LearningPlace.Library);
            }
        }
        void ShowCourses(DriverProfile driver,Spot point,LearningPlace place) {
            while(true) {
                var available=Skills.Books.Where(b=>Skills.Level(driver,b.Kind)<5 && Skills.Required(Skills.Level(driver,b.Kind)+1)==place).ToArray();
                if(available.Length==0) { ShowResult("Сейчас нет доступных курсов. Сначала получите предыдущий уровень навыка в соответствующем заведении."); return; }
                int choice=ChoiceScreen.Choose(ActiveScreen,GameLanguage.Text("Учебные курсы. Опыт: ","Courses. XP: ")+driver.Experience+".",available.Select(b=>{
                    int level=Skills.Level(driver,b.Kind)+1; return InterfaceText.Translate(b.Name)+GameLanguage.Text(". Уровень ",". Level ")+level+". "+Skills.Cost(level)+GameLanguage.Text(" опыта. "," XP. ")+Skills.Hours(level)+GameLanguage.Text(" ч."," hours.");
                }).Concat(new[]{"Назад"}).ToArray());
                if(choice<0 || choice>=available.Length) return;
                var book=available[choice]; int next=Skills.Level(driver,book.Kind)+1;
                if(ChoiceScreen.Choose(ActiveScreen,InterfaceText.Translate(book.Name)+". "+Skills.Effect(book.Kind,next)+GameLanguage.Text(" Стоимость: "," Cost: ")+Skills.Cost(next)+GameLanguage.Text(" опыта. Время: "," XP. Time: ")+Skills.Hours(next)+GameLanguage.Text(" часов."," hours.")+StudyPreview(driver,book,next),"Пройти курс","Назад")==0) CompleteLearning(driver,book,point,place);
            }
        }
        string StudyPreview(DriverProfile driver,SkillBook book,int level) {
            var end=tripTime.Now.AddHours(Skills.Hours(level));
            return GameLanguage.Text(" Окончание: "," Ends at ")+FormatTime(end)+" "+
                TripWarnings.Study(driver,tripTime.Now,end)+
                (book.Kind==SkillKind.Professional ? " "+TripWarnings.SkillPayback(driver,level) : "");
        }
        void CompleteLearning(DriverProfile driver,SkillBook book,Spot point,LearningPlace place) {
            if(!PointInteraction.IsOpen(point,tripTime.Now)) { ShowResult(GameLanguage.Text("Заведение закрыто. Часы работы: ","This location is closed. Hours: ")+OpeningHours.Schedule(point)+"."); return; }
            int next=Skills.Level(driver,book.Kind)+1;
            if(next>5 || driver.Experience<Skills.Cost(next)) { ShowResult("Недостаточно опыта для обучения."); return; }
            string country=CountryAccess.At(world,point.X,point.Y)??MapLocation.Tag(point.Tags,"addr:country");
            var before=new DriverProfile {SkillLevels=new Dictionary<string,int>(driver.SkillLevels)};
            if(Skills.Learn(driver,book.Kind,place,tripTime.Now,point.Name+(point.Address=="" ? "" : ", "+point.Address),country,end=>CommitParkedTime(end,car,needsSkills:before))) {
                car.AdvanceParkedTime(Skills.Hours(next)*3600);
                sound.Play(Cue.OrderComplete);
                ShowResult(GameLanguage.Text("Навык «","Skill “")+InterfaceText.Translate(book.Name)+GameLanguage.Text("» повышен до уровня ","” increased to level ")+next+". "+Skills.Effect(book.Kind,next)+GameLanguage.Text(" Осталось опыта: "," Remaining XP: ")+driver.Experience+". "+FormatTime(tripTime.Now));
            }
        }
        void PruneDiscountVisits(DriverProfile driver) {
            if(world!=null) Skills.PruneVisits(driver,world.Location,car.X,car.Y);
        }
        int VisitDiscount(Spot point,SkillKind kind) {
            var driver=TaxiDriver;
            if(driver==null) return 0;
            PruneDiscountVisits(driver);
            string country,currency;
            int brandDiscount=PointCurrency(point,out country,out currency) ? GroceryBrand.DiscountFor(driver,country,point) : 0;
            return Skills.StackDiscounts(brandDiscount,Skills.VisitDiscount(driver,world.Location,point,kind,taxiRandom,SaveTripTime));
        }
        static string DiscountLabel(int percent) { return percent==0 ? "" : GameLanguage.Text(" Скидка "," Discount: ")+percent+"%."; }
    }
}
