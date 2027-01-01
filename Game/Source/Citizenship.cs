using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace AudioDrive {
    sealed class CitizenshipQuestion {
        internal readonly string Id,Text;
        internal readonly string[] Options;
        internal readonly int Correct;
        internal CitizenshipQuestion(string id,string text,string[] options,int correct) {
            Id=id; Text=text; Options=options; Correct=correct;
        }
    }

    // Only question identifiers, the randomized display order and the player's answers are saved.
    sealed class CitizenshipAttempt {
        public string[] QuestionIds { get; set; }
        public int[][] OptionOrders { get; set; }
        public int[] Answers { get; set; }
    }

    sealed class CitizenshipExamRecord {
        public long Attempts { get; set; }
        public int? LastScore { get; set; }
        public CitizenshipAttempt Active { get; set; }
    }

    sealed class CitizenshipBank {
        readonly Dictionary<string,CitizenshipQuestion[]> countries;
        readonly Dictionary<string,CitizenshipQuestion> questions;
        internal const int QuestionCount=10,PassMark=7;

        CitizenshipBank(Dictionary<string,CitizenshipQuestion[]> countries,Dictionary<string,CitizenshipQuestion> questions) {
            this.countries=countries; this.questions=questions;
        }

        internal static CitizenshipBank Load(string root) {
            var expected=new HashSet<string>(PhoneData.Countries(root).Select(country=>country.Key),StringComparer.OrdinalIgnoreCase);
            var groups=new Dictionary<string,List<CitizenshipQuestion>>(StringComparer.OrdinalIgnoreCase);
            var ids=new Dictionary<string,CitizenshipQuestion>(StringComparer.Ordinal);
            var translations=new GameLanguage.Table("CitizenshipQuestions",8,1);
            foreach(string line in MapManager.CatalogLines(root,"CitizenshipQuestions.tsv")) {
                if(string.IsNullOrWhiteSpace(line) || line.StartsWith("#",StringComparison.Ordinal)) continue;
                var row=line.Split('\t');
                int answer;
                if(row.Length!=8 || row.Any(string.IsNullOrWhiteSpace) || !expected.Contains(row[0]) ||
                    !row[1].StartsWith(row[0]+"-",StringComparison.Ordinal) ||
                    !int.TryParse(row[7],NumberStyles.None,CultureInfo.InvariantCulture,out answer) || answer<1 || answer>4 ||
                    row.Skip(3).Take(4).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=4 || ids.ContainsKey(row[1]))
                    throw new InvalidDataException("Некорректная запись в базе экзаменов на гражданство.");
                var display=translations.TryGetValue(row[1],out var translated) &&
                    translated[0]==row[0] && translated[7]==row[7] &&
                    translated.Skip(3).Take(4).Distinct(StringComparer.OrdinalIgnoreCase).Count()==4 ? translated : row;
                var question=new CitizenshipQuestion(row[1],display[2],display.Skip(3).Take(4).ToArray(),answer-1);
                List<CitizenshipQuestion> group;
                if(!groups.TryGetValue(row[0],out group)) groups.Add(row[0],group=new List<CitizenshipQuestion>());
                group.Add(question); ids.Add(question.Id,question);
            }
            if(!expected.SetEquals(groups.Keys) || groups.Values.Any(group=>group.Count!=QuestionCount ||
                group.Select(question=>question.Text).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=QuestionCount))
                throw new InvalidDataException("База экзаменов не соответствует списку стран.");
            return new CitizenshipBank(groups.ToDictionary(group=>group.Key,group=>group.Value.ToArray(),StringComparer.OrdinalIgnoreCase),ids);
        }

        internal CitizenshipQuestion[] Questions(string country) { return countries[CountryAccess.Normalize(country)]; }

        static T[] Shuffled<T>(IEnumerable<T> values,Random random) {
            var result=values.ToArray();
            for(int i=result.Length-1;i>0;i--) {
                int other=random.Next(i+1);
                T value=result[i]; result[i]=result[other]; result[other]=value;
            }
            return result;
        }

        internal CitizenshipAttempt Create(string country,Random random) {
            return new CitizenshipAttempt {
                QuestionIds=Shuffled(Questions(country).Select(question=>question.Id),random),
                OptionOrders=Enumerable.Range(0,QuestionCount).Select(_=>Shuffled(Enumerable.Range(0,4),random)).ToArray(),
                Answers=new int[0]
            };
        }

        internal bool Valid(string country,CitizenshipAttempt attempt) {
            CitizenshipQuestion[] group;
            return attempt!=null && countries.TryGetValue(CountryAccess.Normalize(country),out group) &&
                attempt.QuestionIds!=null && attempt.QuestionIds.Length==QuestionCount &&
                new HashSet<string>(attempt.QuestionIds,StringComparer.Ordinal).SetEquals(group.Select(question=>question.Id)) &&
                attempt.OptionOrders!=null && attempt.OptionOrders.Length==QuestionCount &&
                attempt.OptionOrders.All(order=>order!=null && order.Length==4 && order.OrderBy(value=>value).SequenceEqual(Enumerable.Range(0,4))) &&
                attempt.Answers!=null && attempt.Answers.Length<=QuestionCount && attempt.Answers.All(answer=>answer>=0 && answer<4);
        }

        internal CitizenshipQuestion Question(CitizenshipAttempt attempt,int index) { return questions[attempt.QuestionIds[index]]; }

        internal string[] DisplayOptions(CitizenshipAttempt attempt,int index) {
            var options=Question(attempt,index).Options;
            return attempt.OptionOrders[index].Select(option=>options[option]).ToArray();
        }

        internal int Score(string country,CitizenshipAttempt attempt) {
            if(!Valid(country,attempt) || attempt.Answers.Length!=QuestionCount)
                throw new InvalidDataException("Экзамен не завершён или его данные повреждены.");
            int score=0;
            for(int index=0;index<QuestionCount;index++)
                if(attempt.Answers[index]==Question(attempt,index).Correct) score++;
            return score;
        }
    }

    static class CitizenshipExam {
        const int RepeatPriceUsdMinor=40000;

        internal static CitizenshipExamRecord Record(DriverProfile driver,string country) {
            CitizenshipExamRecord record;
            return driver.CitizenshipExams!=null && driver.CitizenshipExams.TryGetValue(CountryAccess.Normalize(country),out record) ? record : null;
        }

        internal static string Progress(DriverProfile driver,string country) {
            var record=Record(driver,country);
            if(GameLanguage.Code==GameLanguage.Polish) {
                if(record==null) return CountryAccess.Effective(driver,country).Status==CountryStatus.Citizen ? "Masz już to obywatelstwo." : "Pierwsza próba egzaminu jest bezpłatna.";
                string score=record.LastScore.HasValue ? $" Ostatni wynik: {record.LastScore.Value} na 10." : "";
                string current=record.Active==null ? "" : $" Bieżący egzamin, odpowiedzi: {record.Active.Answers.Length} z 10.";
                return $"Próby egzaminu: {record.Attempts}."+score+current;
            }
            if(GameLanguage.Code==GameLanguage.English) {
                if(record==null) return CountryAccess.Effective(driver,country).Status==CountryStatus.Citizen ? "You already hold citizenship." : "The first exam attempt is free.";
                string previous=record.LastScore.HasValue ? $" Last result: {record.LastScore.Value} out of 10." : "";
                string active=record.Active==null ? "" : $" Current exam: {record.Active.Answers.Length} of 10 answered.";
                return $"Exam attempts: {record.Attempts}."+previous+active;
            }
            if(record==null) return CountryAccess.Effective(driver,country).Status==CountryStatus.Citizen ? "Гражданство уже имеется." : "Первая попытка экзамена бесплатная.";
            string last=record.LastScore.HasValue ? " Последний результат: "+record.LastScore.Value+" из 10." : "";
            return "Попыток экзамена: "+record.Attempts+"."+last+(record.Active==null ? "" :
                " Текущий экзамен: отвечено "+record.Active.Answers.Length+" из 10.");
        }

        internal static BigInteger Fee(DriverProfile driver,string country,GameCurrencies money) {
            var record=Record(driver,country);
            return record==null || record.Attempts==0 || record.Active!=null ? BigInteger.Zero :
                money.RequiredMinor(RepeatPriceUsdMinor,money.CurrencyFor(country),"USD");
        }

        internal static string Start(DriverProfile driver,string country,CitizenshipBank bank,GameCurrencies money,Random random,Action save) {
            country=CountryAccess.Normalize(country);
            string requirement=CountryAccess.Requirement(driver,country,CountryStatus.Citizen);
            if(requirement!=null) return requirement;
            var previous=Record(driver,country);
            if(previous!=null && previous.Active!=null) {
                if(!bank.Valid(country,previous.Active) || previous.Active.Answers.Length>=CitizenshipBank.QuestionCount)
                    throw new InvalidDataException("Не удалось восстановить текущий экзамен.");
                return null;
            }
            string currency=money.CurrencyFor(country);
            var price=Fee(driver,country,money);
            if(money.Balance(driver,currency)<price) return "Недостаточно средств для повторной попытки.";
            var next=new CitizenshipExamRecord {Attempts=checked((previous==null ? 0 : previous.Attempts)+1),
                LastScore=previous==null ? null : previous.LastScore,Active=bank.Create(country,random)};
            var oldRecords=driver.CitizenshipExams;
            var oldWallet=driver.Wallet;
            try {
                if(price>0) {
                    driver.Wallet=oldWallet==null ? new Dictionary<string,string>() : new Dictionary<string,string>(oldWallet);
                    if(!money.Debit(driver,currency,price)) { driver.Wallet=oldWallet; return "Недостаточно средств для повторной попытки."; }
                }
                driver.CitizenshipExams=oldRecords==null ? new Dictionary<string,CitizenshipExamRecord>(StringComparer.OrdinalIgnoreCase) :
                    new Dictionary<string,CitizenshipExamRecord>(oldRecords,StringComparer.OrdinalIgnoreCase);
                driver.CitizenshipExams[country]=next;
                save();
            } catch { driver.CitizenshipExams=oldRecords; driver.Wallet=oldWallet; throw; }
            return null;
        }

        // A null result means that another question remains. The last answer, the result and
        // the citizenship grant are committed together, so closing the game cannot replay a passed test.
        internal static int? Answer(DriverProfile driver,string country,CitizenshipBank bank,int position,int displayedAnswer,DateTimeOffset now,Action save) {
            country=CountryAccess.Normalize(country);
            string requirement=CountryAccess.Requirement(driver,country,CountryStatus.Citizen);
            if(requirement!=null) throw new InvalidOperationException(requirement);
            var previous=Record(driver,country);
            var active=previous==null ? null : previous.Active;
            if(!bank.Valid(country,active) || position!=active.Answers.Length || position>=CitizenshipBank.QuestionCount || displayedAnswer<0 || displayedAnswer>=4)
                throw new InvalidDataException("Этот ответ уже принят или экзамен недоступен.");
            var attempt=new CitizenshipAttempt {QuestionIds=active.QuestionIds,OptionOrders=active.OptionOrders,
                Answers=active.Answers.Concat(new[]{active.OptionOrders[position][displayedAnswer]}).ToArray()};
            var next=new CitizenshipExamRecord {Attempts=previous.Attempts,LastScore=previous.LastScore,Active=attempt};
            var oldRecords=driver.CitizenshipExams;
            var oldCountries=driver.Countries;
            var oldMailbox=driver.Mailbox;
            int? result=null;
            try {
                driver.CitizenshipExams=new Dictionary<string,CitizenshipExamRecord>(oldRecords,StringComparer.OrdinalIgnoreCase);
                driver.CitizenshipExams[country]=next;
                if(attempt.Answers.Length==CitizenshipBank.QuestionCount) {
                    result=bank.Score(country,attempt);
                    next.LastScore=result;
                    if(result>=CitizenshipBank.PassMark) {
                        if(!CountryAccess.GrantCitizenship(driver,country,bank))
                            throw new InvalidOperationException("Не удалось оформить гражданство.");
                        driver.Mailbox=oldMailbox==null ? new List<PhoneLetter>() : new List<PhoneLetter>(oldMailbox);
                        PhoneData.Send(driver,country,"Гражданство получено",
                            driver.FullName+", экзамен пройден. Верных ответов: "+result+" из 10. Гражданство оформлено. "+Government.Progress(driver,country,GameLanguage.Russian),
                            now,sender:Government.Name(country),englishSubject:"Citizenship granted",
                            englishBody:$"{driver.FullName}, you passed the exam with {result} correct answers out of 10. Your citizenship has been granted. "+Government.Progress(driver,country,GameLanguage.English),
                            polishSubject:"Obywatelstwo przyznane",
                            polishBody:$"{driver.FullName}, egzamin zdany. Poprawne odpowiedzi: {result} na 10. Obywatelstwo zostało przyznane. "+Government.Progress(driver,country,GameLanguage.Polish));
                    }
                    next.Active=null;
                }
                save();
            } catch { driver.CitizenshipExams=oldRecords; driver.Countries=oldCountries; driver.Mailbox=oldMailbox; throw; }
            return result;
        }
    }

    sealed partial class GameWindow {
        CitizenshipBank citizenshipBank;

        string CitizenshipAt(DriverProfile driver,string country,string countryName) {
            string current=CountryAccess.At(world,car.X,car.Y);
            if(current!=null && !string.Equals(CountryAccess.Normalize(current),country,StringComparison.OrdinalIgnoreCase))
                return GameLanguage.Text("Для сдачи экзамена необходимо находиться на территории этой страны.",
                    "You must be in this country to take its citizenship exam.");
            if(citizenshipBank==null) citizenshipBank=CitizenshipBank.Load(root);
            var record=CitizenshipExam.Record(driver,country);
            bool resuming=record!=null && record.Active!=null;
            var fee=CitizenshipExam.Fee(driver,country,money);
            string introduction="Экзамен на гражданство. "+countryName+". 10 вопросов о стране, истории, географии и культуре. "+
                "Для получения гражданства требуется минимум 7 верных ответов. Используйте стрелки вверх и вниз и Enter. Escape позволяет прервать экзамен и продолжить позже. "+
                (resuming ? "Вы ответили на "+record.Active.Answers.Length+" из 10 вопросов. Продолжение бесплатно." :
                    fee.IsZero ? "Первая попытка бесплатная. Последующие стоят эквивалент 400 долларов США." :
                    "Стоимость повторной попытки: "+money.DescribeAmount(money.CurrencyFor(country),fee)+".");
            if(GameLanguage.Code==GameLanguage.Polish)
                introduction="Egzamin na obywatelstwo. "+InterfaceText.Translate(countryName)+". 10 pytań o kraj, jego historię, geografię i kulturę. "+
                    "Potrzeba co najmniej 7 poprawnych odpowiedzi. Wybierz odpowiedź strzałkami w górę i w dół, a potem naciśnij Enter. Escape przerywa egzamin, można go dokończyć później. "+
                    (resuming ? $"Udzielone odpowiedzi: {record.Active.Answers.Length} z 10. Kontynuacja jest bezpłatna." :
                        fee.IsZero ? "Pierwsza próba jest bezpłatna. Każda następna kosztuje równowartość 400 dolarów amerykańskich." :
                        "Opłata za ponowne podejście: "+money.DescribeAmount(money.CurrencyFor(country),fee)+".");
            if(GameLanguage.Code==GameLanguage.English)
                introduction="Citizenship exam. "+InterfaceText.Translate(countryName)+". Ten questions about the country, its history, geography and culture. "+
                    "You need at least seven correct answers. Use Up and Down to select an answer and press Enter to submit it. Press Escape to pause and resume later. "+
                    (resuming ? $"You have answered {record.Active.Answers.Length} of 10 questions. Resuming is free." :
                        fee.IsZero ? "Your first attempt is free. Each subsequent attempt costs the equivalent of 400 US dollars." :
                        "Retake fee: "+money.DescribeAmount(money.CurrencyFor(country),fee)+".");
            if(ChoiceScreen.Choose(ActiveScreen,introduction,resuming ? "Продолжить экзамен" : "Начать экзамен","Назад")!=0) return null;
            string error=CitizenshipExam.Start(driver,country,citizenshipBank,money,taxiRandom,SaveTripTime);
            if(error!=null) return error;
            if(fee>0) sound.Play(Cue.Cash);
            int? result=null;
            Func<CitizenshipAttempt,string> heading=attempt=>GameLanguage.Text(
                $"Вопрос {attempt.Answers.Length+1} из 10. ",$"Question {attempt.Answers.Length+1} of 10. ",$"Pytanie {attempt.Answers.Length+1} z 10. ")+
                citizenshipBank.Question(attempt,attempt.Answers.Length).Text;
            var active=CitizenshipExam.Record(driver,country).Active;
            ChoiceScreen.Interact(ActiveScreen,heading(active),citizenshipBank.DisplayOptions(active,active.Answers.Length),(screen,selected)=>{
                try { result=CitizenshipExam.Answer(driver,country,citizenshipBank,active.Answers.Length,selected,tripTime.Now,SaveTripTime); }
                catch(Exception failure) {
                    ChoiceScreen.Choose(screen,GameLanguage.Text("Не удалось сохранить ответ. ","Could not save the answer. ")+failure.Message,"Продолжить");
                    return true;
                }
                if(result.HasValue) return false;
                active=CitizenshipExam.Record(driver,country).Active;
                screen.UpdateQuestion(heading(active),citizenshipBank.DisplayOptions(active,active.Answers.Length));
                return true;
            });
            if(!result.HasValue) return GameLanguage.Text("Экзамен приостановлен. Вы можете продолжить его в государственном учреждении этой страны.",
                "Exam paused. You can resume at a government office in this country.");
            string summary=GameLanguage.Text($"Результат экзамена: {result.Value} верных ответов из 10. ",
                $"Exam result: {result.Value} correct answers out of 10. ",$"Wynik egzaminu, poprawne odpowiedzi: {result.Value} na 10. ");
            if(result.Value>=CitizenshipBank.PassMark) {
                sound.Play(Cue.Stamp);
                return summary+GameLanguage.Text("Экзамен сдан. Гражданство получено. ","You passed the exam and received citizenship. ")+
                    InterfaceText.Translate(countryName)+".";
            }
            return summary+GameLanguage.Text("Экзамен не сдан. Для получения гражданства нужна новая попытка.",
                "You did not pass. You can try again to obtain citizenship.");
        }
    }
}
