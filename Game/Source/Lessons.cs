using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace AudioDrive {
    sealed class GameSoundLesson : Form {
        sealed class Sample {
            public readonly string Label;
            public readonly Cue Cue;
            public readonly float Pan;
            public Sample(string label,Cue cue,float pan=0) { Label=label; Cue=cue; Pan=pan; }
            public override string ToString() { return Label; }
        }

        static readonly Sample[] samples={
            new Sample("Светофор: красный, остановитесь или ждите",Cue.SignalRed),
            new Sample("Светофор: жёлтый, приготовьтесь остановиться",Cue.SignalYellow),
            new Sample("Светофор: зелёный",Cue.SignalGreen),
            new Sample("Пешеходный переход впереди",Cue.CrossingAhead),
            new Sample("Пешеходный переход занят, уступите",Cue.CrossingWait),
            new Sample("Пешеходный переход освободился",Cue.CrossingClear),
            new Sample("Превышение скорости",Cue.SpeedWarning),
            new Sample("Ремень пристёгнут",Cue.BeltFastened),
            new Sample("Ремень отстёгнут",Cue.BeltReleased),
            new Sample("Напоминание пристегнуть ремень",Cue.BeltWarning),
            new Sample("Изменился лимит скорости",Cue.SpeedLimitChange),
            new Sample("Предупреждение о другом препятствии или необходимости ждать",Cue.ControlWait),
            new Sample("Препятствие освободилось, ожидание закончилось",Cue.ControlClear),
            new Sample("Звонок активного железнодорожного переезда",Cue.RailBell),
            new Sample("Открывается шлагбаум",Cue.GateOpen),
            new Sample("Закрывается шлагбаум",Cue.GateClose),
            new Sample("Неудачный запуск двигателя при пустом баке",Cue.StarterFailed),
            new Sample("Найдены заказы в приложении",Cue.OrderFound),
            new Sample("Заказ принят",Cue.OrderAccept),
            new Sample("Заказ отменён",Cue.OrderCancel),
            new Sample("Заказ завершён",Cue.OrderComplete),
            new Sample("Звонок службы помощи на дороге",Cue.PhoneRing),
            new Sample("Нужна повышенная осторожность, впереди изгиб слева",Cue.Curve,-.84f),
            new Sample("Впереди сужение дороги",Cue.Narrowing),
            new Sample("Пересечение границы полосы справа",Cue.LaneChange,.72f),
            new Sample("Начинается новая полоса слева",Cue.LaneAdded,-1),
            new Sample("Начинается новая полоса справа",Cue.LaneAdded,1),
            new Sample("Манёвр вправо отклонён: край дороги или встречная полоса",Cue.SteeringRejected,.84f),
            new Sample("Край проезда справа",Cue.Edge,.85f),
            new Sample("Выбрана левая ветка",Cue.TurnLeft,-.9f),
            new Sample("Выбрана правая ветка",Cue.TurnRight,.9f),
            new Sample("Перекрёсток, разрешён поворот налево",Cue.JunctionSide,-1),
            new Sample("Перекрёсток, разрешён поворот направо",Cue.JunctionSide,1),
            new Sample("Манёвр навигатора",Cue.Junction),
            new Sample("Пересечение административной границы",Cue.AreaChanged),
            new Sample("Ориентир рядом или прибытие",Cue.Landmark),
            new Sample("Конец проезда",Cue.RoadEnd)
        };

        readonly DrivingSound sound;
        readonly ListBox list=new MenuListBox {Dock=DockStyle.Fill,AccessibleName=GameLanguage.Text(
            "Звуковые подсказки водителю. Enter воспроизводит звук, Escape закрывает список",
            "Driver sound cues. Press Enter to play a sound or Escape to close the list.")};
        GameSoundLesson(DrivingSound sound,IMenuSound menuSound) {
            this.sound=sound;
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window; Size=new Size(690,440); StartPosition=FormStartPosition.CenterParent;
            list.Items.AddRange(samples);
            list.SelectedIndex=0;
            MenuFeedback.Bind(list,menuSound);
            list.DoubleClick+=(s,e)=>PlaySelected();
            Controls.Add(list);
            Shown+=(s,e)=>list.Focus();
        }
        void PlaySelected() {
            var sample=list.SelectedItem as Sample;
            if(sample!=null) sound.Play(sample.Cue,sample.Pan,true);
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key==Keys.Escape) { Close(); return true; }
            if(key==Keys.Enter) {
                if((message.LParam.ToInt64() & (1L<<30))==0) PlaySelected();
                return true;
            }
            return base.ProcessCmdKey(ref message,key);
        }
        public static void Show(IWin32Window owner,DrivingSound sound) {
            using(var lesson=new GameSoundLesson(sound,owner as IMenuSound))
                ShowQuiet(lesson,owner,sound);
        }
        internal static void ShowQuiet(Form lesson,IWin32Window owner,DrivingSound sound) {
            float previousScale=sound.MusicScale;
            sound.MusicScale=0.03f;
            try { lesson.ShowDialog(owner); }
            finally { sound.MusicScale=previousScale; }
        }
    }

    sealed class KeyboardLesson : Form {
        const string Instructions="Нажмите клавишу, чтобы узнать её назначение. Команды игры здесь не выполняются. Escape закрывает обучение.";
        static readonly Dictionary<Keys,string> commands=new Dictionary<Keys,string> {
            {Keys.E,"E. Запускает или глушит двигатель на остановленном автомобиле."},
            {Keys.W,"W. Газ. Удерживайте для разгона."},
            {Keys.S,"S. Рабочий тормоз. Отменяет круиз-контроль."},
            {Keys.A,"A. Одно нажатие перестраивает в соседнюю левую полосу. Из крайней левой полосы можно съехать на доступную обочину до 20 километров в час."},
            {Keys.Left,"Стрелка влево. Выбрать левый поворот из подходящей полосы."},
            {Keys.Right,"Стрелка вправо. Выбрать правый поворот из подходящей полосы."},
            {Keys.D,"D. Одно нажатие перестраивает в соседнюю правую полосу. Из крайней правой полосы можно съехать на доступную обочину до 20 километров в час."},
            {Keys.Space,"Пробел. Ручной тормоз. Отменяет круиз-контроль."},
            {Keys.P,"P. Включает или выключает автопилот по построенному маршруту. Клавиша вождения возвращает ручное управление."},
            {Keys.R,"R. Переключение между передним и задним ходом после остановки."},
            {Keys.J,"J. Включает и выключает стеклоочистители при работающем двигателе."},
            {Keys.U,"U. Сообщает установленные аксессуары автомобиля."},
            {Keys.Shift|Keys.U,"Shift плюс U. Разворот на двусторонней дороге после остановки."},
            {Keys.Control|Keys.U,"Ctrl плюс U. Открывает аксессуары автомобиля."},
            {Keys.I,"I. Открывает инвентарь персонажа."},
            {Keys.Tab,"Таб. В поездке открывает или закрывает меню поездки. В диалогах перемещает фокус."},
            {Keys.Enter,"Энтер. Выбирает пункт меню, подтверждает действие или запускает поиск."},
            {Keys.Up,"Стрелка вверх. Предыдущий пункт меню."},
            {Keys.Down,"Стрелка вниз. Следующий пункт меню."},
            {Keys.F1,"F1. В поездке озвучивает сводку горячих клавиш."},
            {Keys.Control|Keys.F1,"Control плюс F1. Открывает полную справку в поездке."},
            {Keys.F,"F. Сообщает остаток топлива и примерный запас хода."},
            {Keys.B,"B. Пристёгивает или отстёгивает ремень. Чтобы взаимодействовать с точкой по F11, отстегните ремень."},
            {Keys.Q,"Q. Сообщает голод, жажду и бодрость персонажа."},
            {Keys.C,"C. Сообщает все денежные средства персонажа."},
            {Keys.F11,"F11. Взаимодействие с точкой в пределах 50 метров. На заправке можно заправить бак."},
            {Keys.F2,"F2. Сообщает текущую скорость и ограничение."},
            {Keys.F3,"F3. Описывает ближайшую развилку и варианты поворота."},
            {Keys.F4,"F4. Сообщает состояние дороги, количество полос и положение автомобиля."},
            {Keys.F5,"F5. Озвучивает краткую сводку по ближайшим ориентирам."},
            {Keys.F6,"F6. Сообщает состояние автомобиля."},
            {Keys.H,"H. Клаксон."},
            {Keys.F7,"F7. Повторяет последнее голосовое сообщение."},
            {Keys.F8,"F8. Повторяет указание навигатора."},
            {Keys.K,"K. Включает или выключает круиз-контроль."},
            {Keys.T,"T. Сообщает игровое время, затем дату."},
            {Keys.Control|Keys.M,"Ctrl плюс M. Открывает ориентиры, поиск, категории, просмотр тегов и построение маршрута."},
            {Keys.Control|Keys.N,"Ctrl плюс N. Открывает навигатор."},
            {Keys.Control|Keys.T,"Ctrl плюс T. Открывает телефон с приложениями."},
            {Keys.Oemplus,"Знак равенства. Повышает скорость игрового времени."},
            {Keys.OemMinus,"Минус. Снижает скорость игрового времени."},
            {Keys.Add,"Плюс на цифровой клавиатуре. Повышает скорость игрового времени."},
            {Keys.Subtract,"Минус на цифровой клавиатуре. Снижает скорость игрового времени."},
            {Keys.D0,"Ноль. Возвращает обычную скорость игрового времени."},
            {Keys.F9,"F9. Описывает ближайший светофор, переход, знак или переезд и дорожную обстановку."},
            {Keys.F10,"F10. Перестраивает маршрут к текущему пункту назначения."},
            {Keys.L,"L. Сообщает местоположение без координат. Поездка продолжается."},
            {Keys.Shift|Keys.L,"Shift плюс L. Открывает полный отчёт по карте и ставит поездку на паузу."},
            {Keys.PageUp,"Пейдж ап. Увеличивает заданную скорость круиза на пять километров в час, в пределах лимита."},
            {Keys.PageDown,"Пейдж даун. Уменьшает заданную скорость круиза на пять километров в час."}
        };
        readonly Action<string> announce;
        readonly DriveField listening=new DriveField { AccessibleName=InterfaceText.Translate(Instructions) };
        readonly Label description=new Label { Dock=DockStyle.Top,AutoSize=true };


        public KeyboardLesson(Action<string> announce) {
            this.announce=announce;
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window; Size=new Size(680,290); StartPosition=FormStartPosition.CenterParent;
            KeyPreview=true;
            description.Text=listening.AccessibleName;
            listening.Controls.Add(description);
            Controls.Add(listening);
            Shown+=(s,e)=>listening.Focus();

        }
        internal static string Describe(Keys key) => commands.TryGetValue(key,out string command)
            ? InterfaceText.Translate(command)
            : key+GameLanguage.Text(". Для этой клавиши нет отдельной команды игры.",". No action is assigned to this key.");
        void DescribeKey(Keys key,Message input) {
            if((input.LParam.ToInt64() & (1L<<30))!=0) return;
            string message=Describe(key);
            description.Text=message;
            announce(message);
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key==Keys.Escape) { Close(); return true; }
            if(key==Keys.Tab || key==Keys.Enter || commands.ContainsKey(key)) {
                DescribeKey(key,message); return true;
            }
            return base.ProcessCmdKey(ref message,key);
        }
        protected override bool ProcessKeyPreview(ref Message message) {
            var key=(Keys)message.WParam.ToInt32();
            var shortcut=key|ModifierKeys;
            if(message.Msg==0x0100 && (commands.ContainsKey(shortcut) ||
                ModifierKeys==Keys.None && key!=Keys.Insert && key!=Keys.CapsLock)) {
                DescribeKey(shortcut,message);
                return true;
            }
            return base.ProcessKeyPreview(ref message);
        }
    }
}
