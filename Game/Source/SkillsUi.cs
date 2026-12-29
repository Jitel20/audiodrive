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
        string CountryLabel(string code) { return PhoneData.Countries(root).FirstOrDefault(c=>c.Key==code).Value??code; }
        string Identity(DriverProfile driver) { return driver.FullName+". Первичное гражданство: "+CitizenshipLabel(driver)+"."; }
        void ShowSkills(DriverProfile driver,IWin32Window owner) {
            if(driver==null) return;
            while(true) {
                int choice=ChoiceScreen.Choose(owner,"Навыки. Опыт: "+driver.Experience+".",Skills.Books.Select(book=>book.Name+". Уровень "+Skills.Level(driver,book.Kind)+" из 5").Concat(new[]{"Назад"}).ToArray());
                if(choice<0 || choice>=Skills.Books.Length) return;
                var item=Skills.Books[choice]; int level=Skills.Level(driver,item.Kind);
                var rows=new List<string>{item.Name,"Уровень "+level+" из 5.",Skills.Effect(item.Kind,level)};
                if(level<5) rows.AddRange(new[]{"Следующий уровень: "+(level+1),Skills.Effect(item.Kind,level+1),"Стоимость: "+Skills.Cost(level+1)+" опыта. Время: "+Skills.Hours(level+1)+" ч.","Место: "+Skills.PlaceLabel(Skills.Required(level+1))+"."});
                else rows.Add("Навык полностью развит.");
                DetailScreen.Show(owner,item.Name,rows);
            }
        }
        string LearningAt(Spot point,LearningPlace place) {
            var driver=TaxiDriver;
            if(driver==null) return "Обучение доступно персонажу.";
            bool library=place==LearningPlace.Library;
            string system=library ? "Всемирная библиотечная система (ВБС)" : "Единая Всемирная Образовательная Система (ЕВОС)";
            if(string.IsNullOrEmpty(library ? driver.LibraryNumber : driver.EducationNumber)) {
                if(ChoiceScreen.Choose(ActiveScreen,system+". Бесплатная регистрация открывает доступ к "+(library ? "книгам во всех библиотеках мира." : "курсам во всех учебных заведениях мира.")+" "+Identity(driver),"Зарегистрироваться","Назад")!=0) return null;
                if(Skills.Register(tripProfiles,driver,library,SaveTripTime)) ShowResult("Регистрация завершена. "+(library ? "Номер читательского билета: "+driver.LibraryNumber : "Номер учётной записи: "+driver.EducationNumber)+".");
            }
            while(true) {
                int action=ChoiceScreen.Choose(ActiveScreen,system,library ? "Каталог книг" : "Учебные курсы","Учётная запись","История обучения","Назад");
                if(action<0 || action==3) return null;
                if(action==1) {
                    DetailScreen.Show(ActiveScreen,"Учётная запись",new[]{"Фамилия: "+(driver.Surname??""),"Имя: "+driver.Name,"Первичное гражданство: "+CitizenshipLabel(driver),
                        library ? "Номер читательского билета: "+driver.LibraryNumber : "Номер учётной записи: "+driver.EducationNumber,
                        library ? "Прочитано книг: "+driver.LearningHistory.Count(r=>r.Level==1) : "Завершено курсов: "+driver.LearningHistory.Count(r=>r.Level>1)});
                    continue;
                }
                if(action==2) {
                    var history=driver.LearningHistory.Where(r=>library ? r.Level==1 : r.Level>1).Select(r=>{
                        var book=Skills.Books.FirstOrDefault(b=>b.Kind.ToString()==r.Skill);
                        DateTimeOffset date; string time=GameClock.TryRead(r.Date,out date) ? FormatTime(date) : r.Date;
                        return (book==null ? r.Skill : library ? book.Title : book.Name)+", уровень "+r.Level+". "+time+". "+r.Institution+(string.IsNullOrEmpty(r.Country) ? "" : ", "+CountryLabel(r.Country));
                    }).ToArray();
                    DetailScreen.Show(ActiveScreen,"История обучения",history.Length==0 ? new[]{"История пуста."} : history);
                    continue;
                }
                if(library) ShowBooks(driver,point); else ShowCourses(driver,point,place);
            }
        }
        void ShowBooks(DriverProfile driver,Spot point) {
            while(true) {
                int choice=ChoiceScreen.Choose(ActiveScreen,"Каталог. Опыт: "+driver.Experience+".",Skills.Books.Select(b=>b.Title+(Skills.Level(driver,b.Kind)>0 ? ". Прочитана" : "")).Concat(new[]{"Назад"}).ToArray());
                if(choice<0 || choice>=Skills.Books.Length) return;
                var book=Skills.Books[choice];
                bool alreadyRead=Skills.Level(driver,book.Kind)>0;
                DetailScreen.Show(ActiveScreen,book.Title,book.CreateCard().Concat(new[]{alreadyRead ? "Книга уже прочитана." : "Стоимость: 100 опыта. Время: 5 часов."}));
                if(alreadyRead) continue;
                if(ChoiceScreen.Choose(ActiveScreen,book.Title+". "+Skills.Effect(book.Kind,1)+". Стоимость 100 опыта, 5 часов.","Прочитать книгу","Назад")==0) CompleteLearning(driver,book,point,LearningPlace.Library);
            }
        }
        void ShowCourses(DriverProfile driver,Spot point,LearningPlace place) {
            while(true) {
                var available=Skills.Books.Where(b=>Skills.Level(driver,b.Kind)<5 && Skills.Required(Skills.Level(driver,b.Kind)+1)==place).ToArray();
                if(available.Length==0) { ShowResult("Сейчас нет доступных курсов. Сначала получите предыдущий уровень навыка в соответствующем заведении."); return; }
                int choice=ChoiceScreen.Choose(ActiveScreen,"Учебные курсы. Опыт: "+driver.Experience+".",available.Select(b=>{
                    int level=Skills.Level(driver,b.Kind)+1; return b.Name+". Уровень "+level+". "+Skills.Cost(level)+" опыта. "+Skills.Hours(level)+" ч.";
                }).Concat(new[]{"Назад"}).ToArray());
                if(choice<0 || choice>=available.Length) return;
                var book=available[choice]; int next=Skills.Level(driver,book.Kind)+1;
                if(ChoiceScreen.Choose(ActiveScreen,book.Name+". "+Skills.Effect(book.Kind,next)+" Стоимость: "+Skills.Cost(next)+" опыта. Время: "+Skills.Hours(next)+" часов.","Пройти курс","Назад")==0) CompleteLearning(driver,book,point,place);
            }
        }
        void CompleteLearning(DriverProfile driver,SkillBook book,Spot point,LearningPlace place) {
            if(!PointInteraction.IsOpen(point,tripTime.Now)) { ShowResult("Заведение закрыто. Часы работы: "+OpeningHours.Schedule(point)+"."); return; }
            int next=Skills.Level(driver,book.Kind)+1;
            if(next>5 || driver.Experience<Skills.Cost(next)) { ShowResult("Недостаточно опыта для обучения."); return; }
            string country=CountryAccess.At(world,point.X,point.Y)??MapLocation.Tag(point.Tags,"addr:country");
            var before=new DriverProfile {SkillLevels=new Dictionary<string,int>(driver.SkillLevels)};
            if(Skills.Learn(driver,book.Kind,place,tripTime.Now,point.Name+(point.Address=="" ? "" : ", "+point.Address),country,end=>CommitParkedTime(end,car,needsSkills:before))) {
                car.AdvanceParkedTime(Skills.Hours(next)*3600);
                sound.Play(Cue.OrderComplete);
                ShowResult("Навык «"+book.Name+"» повышен до уровня "+next+". "+Skills.Effect(book.Kind,next)+" Осталось опыта: "+driver.Experience+". "+FormatTime(tripTime.Now));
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
        static string DiscountLabel(int percent) { return percent==0 ? "" : " Скидка "+percent+"%."; }
    }
}
