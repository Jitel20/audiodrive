using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Windows.Forms;
using AudioDrive;

static class LocalizationSmoke {
    internal static void English(params string[] samples) {
        foreach(string text in samples??Array.Empty<string>())
            if(text!=null && text.Any(c=>c>='\u0400' && c<='\u04ff'))
                throw new Exception("Untranslated English UI text: "+text);
    }

    static T Field<T>(Type type,string name) =>
        (T)type.GetField(name,BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Static).GetValue(null);

    public static void Run(string game) {
        foreach(string filename in new[]{"Interface.en.tsv","InterfaceFragments.en.tsv","TaxiDescriptions.en.tsv"}) {
            using var reader=new StreamReader(typeof(InterfaceText).Assembly.GetManifestResourceStream(filename));
            var seen=new HashSet<string>();
            while(reader.ReadLine() is string line) {
                if(line.StartsWith('#')) continue;
                var row=line.Split('\t');
                if(row.Length!=2 || row.Any(string.IsNullOrWhiteSpace) || !seen.Add(row[0]))
                    throw new Exception("Invalid row in "+filename+": "+line);
                English(row[1]);
                if(filename=="Interface.en.tsv") {
                    string rendered=InterfaceText.Translate(row[0]);
                    English(rendered);
                    if(InterfaceText.Translate("Report\r\n"+row[0])!="Report"+Environment.NewLine+rendered)
                        throw new Exception("Translation changed inside a report: "+row[0]);
                }
            }
        }
        string combined=GameWindow.DrivingNotice(null,null,"Съезд перекрыт ограждением.",true,true,"Cruise control reduced to 30 kilometers per hour.");
        if(combined!="The exit is blocked by a fence. A physical barrier prevents you from changing lanes. Crossing a solid lane line. Cruise control reduced to 30 kilometers per hour." ||
            GameWindow.DrivingNotice(null,null,null,false,false,null)!=null)
            throw new Exception("Unexpected combined warning: "+combined);
        if(GameLanguage.Meters(1.4)!="1 meter" || GameLanguage.Meters(0.9)!="1 meter" ||
            GameLanguage.Meters(1.4,1)!="1.4 meters" || GameLanguage.Meters(0)!="0 meters" ||
            GameLanguage.Meters(2)!="2 meters" || GameLanguage.Meters(21)!="21 meters")
            throw new Exception("Distance units must agree with the rounded value");
        using var list=new MenuListBox();
        void CheckItem(string text) {
            list.Items.Add(text);
            English(list.GetItemText(list.Items[^1]));
        }
        foreach(string label in Field<string[]>(typeof(GameWindow),"warningLabels"))
            foreach(string mode in Field<string[]>(typeof(GameWindow),"warningModes")) CheckItem(label+": "+mode);
        foreach(string label in Field<string[]>(typeof(GameWindow),"speechGroupLabels"))
            foreach(string channel in Field<string[]>(typeof(GameWindow),"speechChannelLabels")) CheckItem(label+": "+channel);
        foreach(var sample in Field<Array>(typeof(GameSoundLesson),"samples")) CheckItem(sample.ToString());
        foreach(var key in Field<Dictionary<Keys,string>>(typeof(KeyboardLesson),"commands").Keys)
            English(KeyboardLesson.Describe(key));
        English(KeyboardLesson.Describe(Keys.F12));
        foreach(var item in InventoryRules.ShopItems.Concat(InventoryRules.FuelItems))
            English(InventoryRules.Name(item),InventoryRules.Description(item));
        foreach(var group in Field<Dictionary<string,string>>(typeof(LandmarkCatalog),"Groups"))
            English(LandmarkCatalog.GroupLabel(group.Key));
        foreach(var type in Field<Dictionary<string,string>>(typeof(LandmarkCatalog),"Types"))
            English(LandmarkCatalog.DisplayName(type.Value+" ("+type.Key+")"));
        foreach(var service in PointInteraction.Services) CheckItem(service.Label+". Найдено 2.");
        foreach(var voice in Enum.GetValues<PlaceVoice>()) {
            var spot=new Spot { Name=EnvironmentTags.Label(voice) };
            var target=new TaxiPoint { Name=spot.Name,Address="10 Central Street" };
            English(spot.DisplayName,target.Label);
        }
        foreach(var activity in StartingActivity.All) English(activity.Display());
        foreach(var jobs in Field<Dictionary<string,string[]>>(typeof(Government),"tasks").Values)
            foreach(var job in jobs) English(InterfaceText.Translate(job));
        var countries=PhoneData.Countries(game);
        var comparer=StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("en-US"),true);
        if(countries.Length!=196 || countries[0].Key!="AF" || countries[^1].Key!="ZW" ||
            !countries.SequenceEqual(countries.OrderBy(c=>c.Value,comparer)) ||
            countries.Single(c=>c.Key=="GB").Value!="United Kingdom") throw new Exception("English country list or country codes");
        var categories=LandmarkSettings.Categories;
        var labels=categories.SkipLast(1).Select(key=>InterfaceText.Translate(LandmarkSettings.Label(key))).ToArray();
        if(categories[^1]!="None" || !labels.SequenceEqual(labels.OrderBy(s=>s,comparer))) throw new Exception("English landmark categories");
        foreach(var stage in new[]{"Соединяю дорожную сеть и адреса…","Останавливаю поиск.","Сохраняю готовую дорожную сеть…",
            "Создаю индекс поиска адресов и названий…","Запись дорожных блоков. 38 процентов.","Читаю подготовленные данные карт…",
            "Повторно использовано дорожных блоков: 84.","Использую кеш региона: Hampshire.pbf","Открываю готовую дорожную сеть…",
            "Рассчитываю разрешённые переходы между дорогами…","Записываю указатель дорожных блоков и проверяю кеш…",
            "Восстанавливаю вспомогательные индексы карты…","Уплотнено промежуточных узлов: 72."})
            English(GameWindow.ProgressReport(stage,396));
        if(!GameWindow.ProgressReport("Соединяю дорожную сеть и адреса…",396).EndsWith("Seconds elapsed: 396.") ||
            !MapImport.ReadStage(0,1,2,"Hampshire.pbf").StartsWith("Reading roads. File 1 of 2.")) throw new Exception("English progress details");
        foreach(var country in countries) {
            CheckItem(country.Value);
            CheckItem(PhoneData.TaxiName(country.Key));
            CheckItem(PhoneData.AppName(country.Key,true));
            English(PhoneData.TaxiDescription(country.Key));
        }
        foreach(var label in LandmarkSettings.Categories) CheckItem(LandmarkSettings.Label(label)+": on");
        CheckItem("Автопилот завершил поездку. You have arrived.");
        CheckItem("Тоннель. Northern Line. Rail track.");
        CheckItem("Текущая дорога: Безымянная дорога");
        CheckItem("Проверяю маршруты заказов. Escape отменяет проверку.");
        if(InterfaceText.Translate("Кеш карт")!="Map cache" || InterfaceText.Translate("Переезд")!="Railroad crossing" ||
            InterfaceText.Translate("Обочина")!="Shoulder" || InterfaceText.Translate("справа")!="on the right")
            throw new Exception("Incorrect driving or settings terminology.");
        TrainingMapSmoke.Run(Path.Combine(game,"junction-course.osm"));
        Console.WriteLine("PASS English menus, announcements, map labels, jobs, courses, inventory and bilingual resources.");
    }
}
