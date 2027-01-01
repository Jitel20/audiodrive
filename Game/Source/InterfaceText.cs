using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace AudioDrive {
    internal static class InterfaceText {
        // Captions that are also used as internal identifiers stay in Russian
        // until they reach a control or the speech output.
        static readonly Dictionary<string,string> captions=new(StringComparer.Ordinal) {
            ["Начать поездку"]="Start driving",
            ["Справка и обучение"]="Help and training",
            ["Управление картами"]="Manage maps",
            ["Настройки"]="Settings",
            ["Журнал изменений"]="Changelog",
            ["Персонажи"]="Characters",
            ["Контакты и группы"]="Contacts and communities",
            ["Выход"]="Exit",
            ["Связаться с разработчиком"]="Contact the developer",
            ["Открыть русскоязычную группу игры в Telegram"]="Open the game’s Russian-language Telegram group",
            ["Написать письмо на электронную почту"]="Send an email",
            ["Telegram разработчика @Jitel20"]="Developer's Telegram @Jitel20",
            ["Справка"]="Help",
            ["Горячие клавиши"]="Keyboard shortcuts",
            ["Учебная поездка"]="Training drive",
            ["Изучить звуки игры"]="Learn the game sounds",
            ["Изучить клавиши управления"]="Learn the controls",
            ["Проверка обновлений…"]="Checking for updates…",
            ["Проверить обновления"]="Check for updates",
            ["Автоматические подсказки"]="Automatic hints",
            ["Звуковые эффекты"]="Sound effects",
            ["Звуки окружения"]="Environmental sounds",
            ["Настройки громкости"]="Volume settings",
            ["Громкость эффектов"]="Sound effects volume",
            ["Громкость фоновой музыки"]="Background music volume",
            ["Громкость радио"]="Radio volume",
            ["Громкость речи SAPI"]="SAPI speech volume",
            ["Скорость SAPI"]="SAPI speech rate",
            ["Голос SAPI"]="SAPI voice",
            ["Озвучивание"]="Speech",
            ["Каналы вывода по типам сообщений"]="Output channels by message type",
            ["Каналы озвучивания"]="Speech channels",
            ["Системный SAPI"]="System SAPI",
            ["Без озвучивания"]="Silent",
            ["Ориентиры"]="Points of interest",
            ["Ориентиры и окружение"]="Points of interest and surroundings",
            ["Настройки ориентиров"]="Point of interest settings",
            ["Категории ориентиров"]="Point of interest categories",
            ["Категории OSM"]="OSM categories",
            ["Дальность автоматических объявлений"]="Automatic announcement range",
            ["Дорожные предупреждения"]="Road alerts",
            ["Светофоры"]="Traffic lights",
            ["Пешеходные переходы"]="Pedestrian crossings",
            ["Превышение скорости"]="Speeding",
            ["Смена лимита скорости"]="Speed limit changes",
            ["Перекрёстки"]="Junctions",
            ["Сужение дороги"]="Lane reductions",
            ["Расширение дороги"]="Added lanes",
            ["Сигнал"]="Sound",
            ["Голос"]="Speech",
            ["Сигнал и голос"]="Sound and speech",
            ["Выключено"]="Off",
            ["Включено"]="On",
            ["Безымянные дороги в автоматических объявлениях"]="Unnamed roads in automatic announcements",
            ["Игровое время"]="Game time",
            ["Скорость игрового времени"]="Game time speed",
            ["Очистить данные игры"]="Clear game data",
            ["Удалить все данные"]="Delete all data",
            ["Удалить выбранное"]="Delete selected",
            ["Выберите хотя бы одну категорию."]="Select at least one category.",
            ["Язык названий на карте"]="Map name language",
            ["Местные названия"]="Local names",
            ["Источник карт"]="Map provider",
            ["По умолчанию"]="Default",
            ["Общественный транспорт"]="Public transport",
            ["Настройки реализма"]="Realism settings",
            ["Игнорировать закрытие дорог"]="Ignore road closures",
            ["Назад"]="Back",
            ["Отмена"]="Cancel",
            ["Продолжить"]="Continue",
            ["Закрыть"]="Close",
            ["Включить"]="Enable",
            ["Выключить"]="Disable",
            ["Да"]="Yes",
            ["Нет"]="No",
            ["Далее"]="Next",
            ["Старт поездки"]="Start a drive",
            ["Свободная поездка без персонажа"]="Free drive without a character",
            ["Создать персонажа"]="Create a character",
            ["Имя"]="First name",
            ["Фамилия"]="Last name",
            ["Пол"]="Gender",
            ["Мужской"]="Male",
            ["Женский"]="Female",
            ["Гражданство"]="Citizenship",
            ["Начать экзамен"]="Start exam",
            ["Продолжить экзамен"]="Resume exam",
            ["Гражданство получено"]="Citizenship granted",
            ["Первичное гражданство"]="Primary citizenship",
            ["Гость"]="Guest",
            ["Разрешение на работу"]="Work permit",
            ["Вид на жительство"]="Residence permit",
            ["Основание"]="Basis",
            ["Вид деятельности"]="Occupation",
            ["Подтвердить"]="Confirm",
            ["Удалить персонажа"]="Delete character",
            ["Выбрать персонажа"]="Select character",
            ["Карточка персонажа"]="Character profile",
            ["Изменить имя"]="Change name",
            ["Настроить базу"]="Set up home base",
            ["Страны и разрешения"]="Countries and permits",
            ["Для базы нужна включённая карта страны гражданства"]="Enable a map of your country of citizenship to set up a home base",
            ["Найти адрес базы"]="Find an address for your home base",
            ["Предложить случайный адрес"]="Suggest a random address",
            ["База персонажа"]="Home base",
            ["Навигатор"]="Navigation",
            ["Навигатор и маршрут"]="Navigation and routing",
            ["Карты и сообщения программы"]="Maps and game messages",
            ["Дорога, скорость и развилки"]="Roads, speed and forks",
            ["Управление автомобилем и круиз"]="Driving and cruise control",
            ["Сведения по запросу"]="Information on demand",
            ["Перестроения и выбор съезда"]="Lane changes and exit selection",
            ["Границы административных территорий"]="Administrative boundaries",
            ["Построить маршрут"]="Plan a route",
            ["Построить маршрут к адресу или месту"]="Plan a route to an address or place",
            ["Построить маршрут домой"]="Plan a route home",
            ["Подсказка маршрута"]="Route guidance",
            ["Перестроить маршрут"]="Recalculate the route",
            ["Очистить маршрут"]="Clear the route",
            ["Настройки навигатора"]="Navigation settings",
            ["Маршрут с выбранными исключениями не найден. Выберите маршрут"]="No route matches your exclusions. Select an alternative route.",
            ["Навигатор. Выберите маршрут"]="Navigation. Select a route.",
            ["Маршрут не найден. На включённых картах нет разрешённого проезда к цели или к месту в пределах 50 метров от неё. Проверьте, загружены ли карты возможного объезда."]="No route found. The enabled maps show no permitted road to your destination or within 50 meters of it. Check whether you have maps covering a possible detour.",
            ["В пределах страны заказа доступный маршрут не найден."]="No route found within the country of this job.",
            ["Дождитесь прибытия парома, чтобы построить новый маршрут."]="Wait until the ferry arrives before planning another route.",
            ["Включить автопилот"]="Enable autopilot",
            ["Выключить автопилот"]="Disable autopilot",
            ["Автопилот выключен."]="Autopilot off.",
            ["Автопилот включён."]="Autopilot on.",
            ["Ручное управление."]="Manual control.",
            ["Круиз выключен тормозом."]="Cruise control disengaged when you braked.",
            ["Ремень пристёгнут."]="Seat belt fastened.",
            ["Ремень отстёгнут."]="Seat belt unfastened.",
            ["Снимите заглушку ремня безопасности через меню аксессуаров."]="Remove the seat belt buckle insert through the accessories menu.",
            ["Кошелёк доступен в поездке за персонажа."]="The wallet is available when driving as a character.",
            ["Стеклоочистители включены."]="Wipers on.",
            ["Стеклоочистители выключены."]="Wipers off.",
            ["Остановитесь для смены передачи."]="Stop to change gear.",
            ["Задний ход."]="Reverse gear.",
            ["Передний ход."]="Forward gear.",
            ["Для разворота нужна остановка на двусторонней дороге."]="Stop on a two-way road to turn around.",
            ["Обычная скорость игрового времени."]="Normal game time speed.",
            ["Скорость"]="Speed",
            ["Рекомендованная скорость"]="Advisory speed",
            ["Бак пуст."]="Fuel tank is empty.",
            ["Голод"]="Hunger",
            ["Жажда"]="Thirst",
            ["Бодрость"]="Energy",
            ["Места рядом"]="Places nearby",
            ["Теги OSM"]="OSM tags",
            ["Поездка"]="Drive",
            ["Меню поездки"]="Drive menu",
            ["Персонаж"]="Character",
            ["Состояние персонажа"]="Character status",
            ["Автомобиль"]="Vehicle",
            ["Статус автомобиля"]="Vehicle status",
            ["Аксессуары автомобиля"]="Vehicle accessories",
            ["Инвентарь"]="Inventory",
            ["Навыки"]="Skills",
            ["Телефон"]="Phone",
            ["Почта"]="Mail",
            ["Непрочитанных"]="Unread",
            ["Входящие"]="Inbox",
            ["Непрочитанные"]="Unread",
            ["Корзина"]="Trash",
            ["Учётная запись"]="Account",
            ["Учётная запись почты"]="Mail account",
            ["Прочитать"]="Read",
            ["Восстановить"]="Restore",
            ["Удалить"]="Delete",
            ["Удалить навсегда"]="Delete permanently",
            ["Удалить письмо навсегда?"]="Delete this message permanently?",
            ["Отправитель"]="Sender",
            ["Папка пуста."]="Folder is empty.",
            ["Новое"]="New",
            ["Удалить письмо"]="Delete message",
            ["Получено новое письмо."]="You have new mail.",
            ["Установленные приложения"]="Installed apps",
            ["Магазин приложений"]="App store",
            ["Стандартные приложения"]="Standard apps",
            ["Внутриигровая почта персонажа. Здесь хранятся подтверждения регистрации и письма о новых рангах."]="Read registration confirmations and find out when you earn a new rank.",
            ["Внутриигровой магазин приложений. Основные приложения находятся в стандартном разделе. Местные службы отсортированы по странам. Установка бесплатна."]="The in-game app store. Core apps are in the standard section. Local services are organised by country. Installation is free.",
            ["Будильник"]="Alarm",
            ["Будильник установлен"]="Alarm set",
            ["Будильник не установлен."]="No alarm is set.",
            ["Установить время"]="Set time",
            ["Отключить будильник"]="Disable alarm",
            ["Часы"]="Hours",
            ["Минуты"]="Minutes",
            ["Будильник срабатывает один раз в ближайшее указанное игровое время. Сигнал и настройка сохраняются у персонажа."]="The alarm rings once at the next specified game time. Its settings are saved with your character.",
            ["Контакты"]="Contacts",
            ["О приложении"]="About this app",
            ["Открыть"]="Open",
            ["Установить"]="Install",
            ["Регистрация"]="Registration",
            ["Начать регистрацию"]="Start registration",
            ["Найти заказы"]="Find jobs",
            ["Заказы"]="Jobs",
            ["Эконом"]="Economy",
            ["Комфорт"]="Comfort",
            ["Комфорт плюс"]="Comfort Plus",
            ["Бизнес"]="Business",
            ["Трансфер"]="Transfer",
            ["Межгород"]="Intercity",
            ["Вернуться на базу"]="Return to home base",
            ["Покинуть базу"]="Leave home base",
            ["Жильё"]="Living quarters",
            ["Гараж"]="Garage",
            ["Хранилище"]="Storage",
            ["Поспать"]="Sleep",
            ["Поспать в машине"]="Sleep in the car",
            ["Заправиться"]="Refuel",
            ["Поесть"]="Eat",
            ["Заправки"]="Fuel stations",
            ["Где поесть"]="Places to eat",
            ["Банки"]="Banks",
            ["Радиоприёмник"]="Radio",
            ["Включить или выключить радио"]="Toggle radio",
            ["Показать станции со слабым сигналом"]="Show stations with weak signals",
            ["Убрать станции со слабым сигналом"]="Hide stations with weak signals",
            ["Средние волны"]="Medium wave",
            ["Длинные волны"]="Long wave",
            ["Здесь нет известных станций в этом режиме"]="No stations listed here in this mode",
            ["В этой точке нет известных станций в этом режиме."]="No stations listed here in this mode.",
            ["Станция вне зоны настройки."]="This station is out of range.",
            ["Мультиплекс вне зоны настройки."]="This multiplex is out of range.",
            ["Слабый сигнал"]="Weak signal",
            ["Поток недоступен"]="Stream unavailable",
            ["Не удалось подключиться к потоку"]="Could not connect to the stream",
            ["Радио выключено"]="Radio off",
            ["Установленные карты"]="Installed maps",
            ["Скачать карты"]="Download maps",
            ["Скачать карту по стране и региону"]="Download a country or region",
            ["Выбор страны"]="Select a country",
            ["Вся страна"]="Entire country",
            ["Карта"]="Map",
            ["Регион"]="Region",
            ["Скачать участок по координатам"]="Download an area by coordinates",
            ["Добавить другой регион из файла"]="Add another region from a file",
            ["Доступная карта Geofabrik"]="Available Geofabrik map",
            ["Скачать"]="Download",
            ["Отключить карту"]="Disable map",
            ["Включить карту"]="Enable map",
            ["Удалить карту"]="Delete map",
            ["Отменить поиск"]="Cancel search",
            ["Останавливаю поиск"]="Stopping search",
            ["Останавливаю поиск."]="Stopping search.",
            ["Специальные поручения"]="Special assignments",
            ["Нейтральные воды"]="International waters",
            ["Звук восстановлен."]="Sound restored."
        };

        static readonly Lazy<Dictionary<string,string>> countries=new(()=> {
            var result=new Dictionary<string,string>(StringComparer.Ordinal);
            using var reader=new StreamReader(typeof(InterfaceText).Assembly.GetManifestResourceStream("Countries.tsv"));
            while(reader.ReadLine() is string line) {
                var fields=line.Split('\t');
                if(fields.Length<2) continue;
                try { result[fields[1]]=new RegionInfo(fields[0]).EnglishName; }
                catch(ArgumentException) {
                    if(fields[0]=="XK") result[fields[1]]="Kosovo";
                }
            }
            return result;
        });

        static readonly Regex appName=new(@"(?<![\p{L}\p{N}])(Такси|Еда)\.([a-z]{2})(?![\p{L}\p{N}])",RegexOptions.CultureInvariant);
        static readonly Lazy<Dictionary<string,string[]>> additional=new(()=>
            GameLanguage.LocalizedRows("Interface.en.tsv",2,0,loadRegardlessOfLanguage:true));
        static readonly Lazy<(Regex Pattern,Dictionary<string,string[]> Rows)> fragments=new(()=>FragmentCatalogue(false));
        static readonly Lazy<(Regex Pattern,Dictionary<string,string[]> Rows)> polishFragments=new(()=>FragmentCatalogue(true));
        static (Regex Pattern,Dictionary<string,string[]> Rows) FragmentCatalogue(bool polish) {
            var rows=GameLanguage.LocalizedRows("InterfaceFragments.en.tsv",2,0,loadRegardlessOfLanguage:true);
            if(polish) foreach(var row in GameLanguage.LocalizedRows("InterfaceFragments.pl.tsv",2,0,loadRegardlessOfLanguage:true))
                rows[row.Key]=row.Value;
            string alternatives=string.Join("|",rows.Keys.OrderByDescending(key=>key.Length).Select(key=>
                (char.IsLetterOrDigit(key[0]) ? @"(?<![\p{L}\p{N}])" : "")+Regex.Escape(key)+
                (char.IsLetterOrDigit(key[^1]) ? @"(?![\p{L}\p{N}])" : "")));
            var pattern=new Regex(alternatives.Length==0 ? "(?!)" : alternatives,
                RegexOptions.CultureInvariant|RegexOptions.Compiled);
            return (pattern,rows);
        }

        // Polish captions share the Russian keys. A missing row falls back to English.
        static readonly Lazy<Dictionary<string,string[]>> polishCaptions=new(()=>
            GameLanguage.LocalizedRows("Interface.pl.tsv",2,0,loadRegardlessOfLanguage:true));
        static readonly Lazy<Dictionary<string,string>> polishCountries=new(()=> {
            var names=GameLanguage.LocalizedRows("Countries.pl.tsv",2,0,loadRegardlessOfLanguage:true);
            var result=new Dictionary<string,string>(StringComparer.Ordinal);
            using var reader=new StreamReader(typeof(InterfaceText).Assembly.GetManifestResourceStream("Countries.tsv"));
            while(reader.ReadLine() is string line) {
                var fields=line.Split('\t');
                if(fields.Length>=2 && names.TryGetValue(fields[0],out var name)) result[fields[1]]=name[1];
            }
            return result;
        });

        internal static string Translate(string text) => GameLanguage.Code switch {
            GameLanguage.English=>English(text),
            GameLanguage.Polish=>Polish(text),
            _=>text
        };
        internal static string English(string text) => Render(text,false);
        internal static string Polish(string text) => Render(text,true);

        static string Render(string text,bool polish) {
            if(string.IsNullOrEmpty(text)) return text;
            if(TryCaption(text,polish,out var translation)) return translation;
            if(TryCountry(text,polish,out translation)) return translation;
            if(!text.Any(c=>c is >= '\u0400' and <= '\u04ff')) return text;
            // Look up complete rows before applying any fragment replacements.
            // A fragment inside a book title or a sentence can destroy its key.
            if(text.Contains('\n'))
                return string.Join(Environment.NewLine,text.Split('\n').Select(line=>English(line.TrimEnd('\r'))));
            const string granted=", оформлено по заявлению";
            if(text.EndsWith(granted,StringComparison.Ordinal) && TryCaption(granted,polish,out var suffix))
                return Render(text[..^granted.Length],polish)+suffix;
            text=appName.Replace(text,app=>(app.Groups[1].Value=="Такси" ? "Taxi." : polish ? "Jedzenie." : "Food.")+app.Groups[2].Value);
            var catalogue=(polish ? polishFragments : fragments).Value;
            text=catalogue.Pattern.Replace(text,match=>catalogue.Rows[match.Value][1]);
            return TranslateParts(text,0,polish);
        }

        // A settings label can contain commas or a dash. Keep the entire
        // label together until it has been looked up separately from its value.
        static readonly string[] separators={". ","; ",": "," — ",", "};
        // Bound recursion by the number of separator types even for very long reports.
        static string TranslateParts(string text,int start,bool polish) {
            if(TryCaption(text,polish,out var value) || TryCountry(text,polish,out value)) return value;
            for(int i=start;i<separators.Length;i++) {
                string separator=separators[i];
                if(!text.Contains(separator,StringComparison.Ordinal)) continue;
                var parts=text.Split(separator,StringSplitOptions.None);
                for(int k=0;k<parts.Length;k++) {
                    string part=parts[k];
                    bool sentence=separator==". " && k<parts.Length-1;
                    // Splitting sentences removes the period from the lookup key.
                    string translated=sentence && TryCaption(part+".",polish,out string full) ?
                        full : TranslateParts(part,i+1,polish);
                    if(sentence && translated!=part) translated=translated.TrimEnd('.');
                    parts[k]=translated;
                }
                return string.Join(separator,parts);
            }
            return text;
        }
        static bool TryCountry(string text,bool polish,out string translation) =>
            (polish ? polishCountries : countries).Value.TryGetValue(text,out translation);
        static bool TryCaption(string text,bool polish,out string translation) {
            if(polish && polishCaptions.Value.TryGetValue(text,out var localized)) { translation=localized[1]; return true; }
            if(captions.TryGetValue(text,out translation)) return true;
            if(!additional.Value.TryGetValue(text,out var row)) return false;
            translation=row[1];
            return true;
        }
    }
}
