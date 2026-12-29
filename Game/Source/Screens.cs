using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AudioDrive {
    interface IMenuSound {
        void MenuMoved();
    }
    sealed class MenuListBox : ListBox {
        internal static bool HorizontalArrow(Keys key) { return key==Keys.Left || key==Keys.Right; }
        protected override bool IsInputKey(Keys keyData) {
            return HorizontalArrow(keyData&Keys.KeyCode) || base.IsInputKey(keyData);
        }
        protected override void OnKeyDown(KeyEventArgs args) {
            if(HorizontalArrow(args.KeyCode)) { args.SuppressKeyPress=true; return; }
            base.OnKeyDown(args);
        }
    }
    static class MenuFeedback {
        public static void Bind(ListBox list,IMenuSound sound,Func<int,bool> actionable=null) {
            if(sound==null) return;
            list.SelectedIndexChanged+=(s,e)=>{
                if(list.Focused && list.SelectedIndex>=0 && (actionable==null || actionable(list.SelectedIndex))) sound.MenuMoved();
            };
        }
    }
    sealed class SearchInputScreen : Form {
        readonly TextBox input;
        internal SearchInputScreen(string label,string previous) {
            Text="Аудиодороги";
            AccessibleRole=AccessibleRole.Window;
            Size=new Size(530,155);
            StartPosition=FormStartPosition.CenterParent;
            input=new TextBox {Dock=DockStyle.Fill,AccessibleName=label,Text=previous};
            Controls.Add(input);
            ActiveControl=input;
            Shown+=(s,e)=>{input.Focus();input.SelectAll();};
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key==Keys.Enter) {DialogResult=DialogResult.OK;return true;}
            if(key==Keys.Escape) {DialogResult=DialogResult.Cancel;return true;}
            return base.ProcessCmdKey(ref message,key);
        }
        internal static string Ask(IWin32Window owner,string label,string previous) {
            using var screen=new SearchInputScreen(label,previous);
            return screen.ShowDialog(owner)==DialogResult.OK?screen.input.Text.Trim():null;
        }
    }
    sealed class ChoiceScreen : Form,IMenuSound {
        readonly ListBox options=new MenuListBox { Dock=DockStyle.Fill,IntegralHeight=false };
        readonly Func<ChoiceScreen,int,bool> activate;
        readonly IMenuSound sound;
        readonly int firstOption, initialOption;
        readonly Func<int,Keys,bool> shortcut;
        public int Choice { get; private set; }
        public ChoiceScreen(string title,object[] items,int selected=0,IMenuSound sound=null,Func<ChoiceScreen,int,bool> activate=null,bool showHeading=true,bool firstItemInformational=false,Func<int,Keys,bool> shortcut=null) {
            this.activate=activate;
            this.shortcut=shortcut;
            this.sound=sound;
            Text="Аудиодороги"; AccessibleRole=AccessibleRole.Window;
            Size=new Size(680,420); StartPosition=FormStartPosition.CenterParent;
            firstOption=showHeading && !string.IsNullOrWhiteSpace(title) && (items.Length==1 || title.Length>45 || title.EndsWith("?") || title.Contains(". ") || title.Contains(":") || title.EndsWith("!")) ? 1 : 0;
            initialOption=firstOption+Math.Max(0,Math.Min(items.Length-1,selected));
            if(firstOption!=0) options.Items.Add(title);
            options.Items.AddRange(items);
            if(options.Items.Count>0) options.SelectedIndex=firstOption!=0 ? 0 : initialOption;
            MenuFeedback.Bind(options,sound,index=>index>=firstOption+(firstItemInformational ? 1 : 0));
            Controls.Add(options);
            ActiveControl=options;
            Shown+=(s,e)=>options.Focus();
            options.DoubleClick+=(s,e)=>SelectChoice();
            if(shortcut!=null) options.KeyDown+=(s,e)=>{
                if(options.SelectedIndex>=firstOption && shortcut(options.SelectedIndex-firstOption,e.KeyData))
                    e.SuppressKeyPress=true;
            };
        }
        public void MenuMoved() { if(sound!=null) sound.MenuMoved(); }
        void SelectChoice() {
            if(options.SelectedIndex<0) return;
            if(options.SelectedIndex<firstOption) {
                if(initialOption>=options.Items.Count) return;
                options.SelectedIndex=initialOption;
                if(options.Items.Count>firstOption+1) return;
            }
            Choice=options.SelectedIndex-firstOption;
            if(activate==null || !activate(this,Choice)) DialogResult=DialogResult.OK;
        }
        internal void SelectItem(int index) { options.SelectedIndex=index+firstOption; }
        public void UpdateItem(int index,string text) {
            index+=firstOption;
            if(Equals(options.Items[index],text)) return;
            options.Items[index]=text;
        }
        internal void UpdateQuestion(string heading,object[] items) {
            if(firstOption!=1 || items.Length+1!=options.Items.Count) throw new InvalidOperationException();
            options.BeginUpdate();
            try {
                options.Items.Clear();
                options.Items.Add(heading);
                options.Items.AddRange(items);
                options.SelectedIndex=0;
            } finally { options.EndUpdate(); }
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(shortcut!=null && options.SelectedIndex>=firstOption && shortcut(options.SelectedIndex-firstOption,key)) return true;
            if(key==Keys.Enter) { SelectChoice(); return true; }
            if(key==Keys.Escape) { DialogResult=DialogResult.Cancel; return true; }
            return base.ProcessCmdKey(ref message,key);
        }
        public static int Choose(IWin32Window owner,string title,params object[] items) {
            return ChooseAt(owner,title,0,items);
        }
        public static int ChooseAt(IWin32Window owner,string title,int selected,params object[] items) {
            using(var dialog=new ChoiceScreen(title,items,selected,owner as IMenuSound))
                return dialog.ShowDialog(owner)==DialogResult.OK ? dialog.Choice : -1;
        }
        public static void Interact(IWin32Window owner,string title,object[] items,Func<ChoiceScreen,int,bool> activate) {
            using(var dialog=new ChoiceScreen(title,items,sound:owner as IMenuSound,activate:activate))
                dialog.ShowDialog(owner);
        }
    }
    sealed class VolumeScreen : Form,IMenuSound {
        readonly MenuListBox rows=new() {Dock=DockStyle.Fill,IntegralHeight=false};
        readonly System.Collections.Generic.List<Action> actions=new();
        readonly System.Collections.Generic.Dictionary<int,Action<int>> sliders=new();
        readonly IMenuSound sound;
        readonly Action<string> announce;
        public VolumeScreen(IMenuSound sound=null,Action<string> announce=null) {
            this.sound=sound;
            this.announce=announce;
            Text="Аудиодороги"; AccessibleRole=AccessibleRole.Window;
            Size=new Size(660,370);
            StartPosition=FormStartPosition.CenterParent;
            Controls.Add(rows);
            ActiveControl=rows;
            MenuFeedback.Bind(rows,sound);
            Shown+=(s,e)=>rows.Focus();
            rows.DoubleClick+=(s,e)=>ActivateSelection();
        }
        public void AddVolume(string label,int initial,int step,Action<int> changed) {
            AddSlider(label,initial,0,100,step,changed);
        }
        public void AddSlider(string label,int initial,int minimum,int maximum,int step,Action<int> changed) {
            int value=Math.Clamp(initial,minimum,maximum);
            string Caption()=>label+": "+value+"%";
            int index=AddAction(Caption(),null);
            sliders[index]=direction=>{
                int next=Math.Clamp(value+step*direction,minimum,maximum);
                if(next==value) return;
                value=next;
                changed(value);
                UpdateItem(index,Caption());
                announce?.Invoke(value+"%");
            };
        }
        public void AddToggle(string label,bool state,Action<bool> changed) {
            string Caption()=>label+": "+(state?"Включено":"Выключено");
            int index=actions.Count;
            AddAction(Caption(),()=>{
                state=!state;
                changed(state);
                UpdateItem(index,Caption());
            });
        }
        public int AddAction(string label,Action action) {
            int index=rows.Items.Add(label);
            actions.Add(action);
            if(rows.SelectedIndex<0) rows.SelectedIndex=0;
            return index;
        }
        public void UpdateItem(int index,string text) {
            if(!Equals(rows.Items[index],text)) rows.Items[index]=text;
        }
        public void MenuMoved() { sound?.MenuMoved(); }
        public void AddBack() => AddAction("Назад",()=>DialogResult=DialogResult.OK);
        void ActivateSelection() {
            int index=rows.SelectedIndex;
            if(index>=0) actions[index]?.Invoke();
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key==Keys.Escape) { Close(); return true; }
            if(key==Keys.Left || key==Keys.Right) {
                if(sliders.TryGetValue(rows.SelectedIndex,out var adjust)) adjust(key==Keys.Right?1:-1);
                return true;
            }
            if(key==Keys.Enter) { ActivateSelection(); return true; }
            if(key==Keys.Up || key==Keys.Down) {
                if(rows.Items.Count>0) rows.SelectedIndex=(rows.SelectedIndex+(key==Keys.Down?1:-1)+rows.Items.Count)%rows.Items.Count;
                return true;
            }
            return base.ProcessCmdKey(ref message,key);
        }
    }
    sealed class DetailScreen : Form {
        readonly TextBox details;
        DetailScreen(string title,string content,Action onOpened) {
            Text="Аудиодороги"; AccessibleRole=AccessibleRole.Window; Size=new Size(680,420); StartPosition=FormStartPosition.CenterParent;
            details=new TextBox { Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
                Dock=DockStyle.Fill,Text=title+Environment.NewLine+content };
            Controls.Add(details);
            Shown+=(s,e)=>{
                details.Focus(); details.Select(0,0);
                if(onOpened!=null) BeginInvoke(onOpened);
            };
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key==Keys.Escape) { Close(); return true; }
            if(key==(Keys.Control|Keys.A)) { details.SelectAll(); return true; }
            return base.ProcessCmdKey(ref message,key);
        }
        public static void Show(IWin32Window owner,string title,System.Collections.Generic.IEnumerable<string> rows,Action onOpened=null) {
            using(var dialog=new DetailScreen(title,string.Join(Environment.NewLine,rows),onOpened)) dialog.ShowDialog(owner);
        }
    }
    sealed class DriveField : Control {
        public DriveField() {
            SetStyle(ControlStyles.Selectable,true);
            TabStop=true; AccessibleRole=AccessibleRole.Pane; AccessibleName="Управление автомобилем";
            Dock=DockStyle.Fill;
        }
        protected override bool IsInputKey(Keys keyData) {
            Keys key=keyData&Keys.KeyCode;
            return MovementKey(key) || key==Keys.Space || key==Keys.PageUp || key==Keys.PageDown || base.IsInputKey(keyData);
        }
        internal static bool MovementKey(Keys key) => TripKeys.ControlFor(key) is not (DrivingControl.None or DrivingControl.Handbrake);
        public void Report(string text,bool notify) {
            AccessibleDescription=text;
            if(notify && Focused) AccessibilityNotifyClients(AccessibleEvents.DescriptionChange,-1);
        }
        protected override void OnLostFocus(EventArgs e) {
            AccessibleDescription=null;
            base.OnLostFocus(e);
        }
    }
    sealed class TripScreen : Form,IMenuSound {
        [StructLayout(LayoutKind.Sequential)]
        struct Device {
            public ushort Page,Usage;
            public uint Flags;
            public IntPtr Target;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct InputHeader {
            public uint Type,Size;
            public IntPtr Device,Parameter;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Keyboard {
            public ushort Scan,Flags,Reserved,VirtualKey;
            public uint Message,Extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public InputHeader Header; public Keyboard Key; }
        [DllImport("user32.dll",SetLastError=true)] static extern bool RegisterRawInputDevices([In] Device[] devices,uint count,uint size);
        [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr handle,uint command,out Input data,ref uint size,uint headerSize);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

        readonly DriveField driving;
        readonly IMenuSound menuSound;
        readonly ListBox menu=new MenuListBox { Dock=DockStyle.Fill,Visible=false,AccessibleName="Меню поездки" };
        bool raw,capsHeld,insertHeld;
        public event Action<int> MenuChoice;
        public event Action<bool> MenuChange;
        public bool MenuOpen { get { return menu.Visible; } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool MenuLocked { get; set; }
        public TripScreen(DriveField surface,IMenuSound sound=null,bool character=false) {
            Text="Аудиодороги"; AccessibleRole=AccessibleRole.Window; StartPosition=FormStartPosition.CenterScreen;
            Size=new Size(650,350); KeyPreview=true;
            // The surface is shared between trips. Closing from the menu leaves
            // it hidden, so restore it before the new window requests focus.
            driving=surface; driving.Show(); Controls.Add(driving); Controls.Add(menu);
            menuSound=sound;
            menu.Items.AddRange(new object[] {"Продолжить поездку","Навигатор","Настройки","Управление","Ориентиры","Местоположение","Автомобиль","Завершить поездку","Скорость игрового времени"});
            if(character) menu.Items.Add("Персонаж");
            menu.SelectedIndex=0;
            MenuFeedback.Bind(menu,this);
            menu.DoubleClick+=(s,e)=>SelectMenu();
            Shown+=(s,e)=>driving.Focus();
            Deactivate+=(s,e)=>{ capsHeld=insertHeld=false; };
        }
        public void MenuMoved() { if(menuSound!=null) menuSound.MenuMoved(); }
        void Register(bool enable) {
            var device=new Device { Page=1,Usage=6,Flags=enable ? 0u : 1u,Target=enable ? Handle : IntPtr.Zero };
            raw=RegisterRawInputDevices(new[] {device},1,(uint)Marshal.SizeOf(typeof(Device))) && enable;
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Register(true); }
        protected override void OnHandleDestroyed(EventArgs e) {
            if(raw) Register(false);
            base.OnHandleDestroyed(e);
        }
        protected override void WndProc(ref Message message) {
            if(message.Msg==0xff && message.WParam==IntPtr.Zero) {
                uint size=(uint)Marshal.SizeOf(typeof(Input));
                Input input;
                if(GetRawInputData(message.LParam,0x10000003,out input,ref size,(uint)Marshal.SizeOf(typeof(InputHeader)))!=uint.MaxValue
                    && input.Header.Type==1) {
                    var key=(Keys)input.Key.VirtualKey;
                    bool pressed=(input.Key.Flags&1)==0;
                    if(key==Keys.CapsLock) capsHeld=pressed;
                    if(key==Keys.Insert) insertHeld=pressed;
                    if(driving.Focused && DriveField.MovementKey(key)) {
                        if(!pressed) OnKeyUp(new KeyEventArgs(key));
                        else if(!ModifiersHeld()) OnKeyDown(new KeyEventArgs(key));
                    }
                }
            }
            base.WndProc(ref message);
        }
        public bool ModifiersHeld(bool allowShift=false,bool allowControl=false) {
            var modifiers=allowShift ? ModifierKeys&~Keys.Shift : ModifierKeys;
            if(allowControl) modifiers&=~Keys.Control;
            return modifiers!=Keys.None || capsHeld || insertHeld ||
                GetAsyncKeyState((int)Keys.CapsLock)<0 || GetAsyncKeyState((int)Keys.Insert)<0;
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            bool repeat=(message.LParam.ToInt64()&(1L<<30))!=0;
            if(key==Keys.Tab || key==Keys.Escape) {
                if(ModifiersHeld()) return base.ProcessCmdKey(ref message,key);
                if(!repeat && !MenuLocked) SetMenu(!MenuOpen);
                return true;
            }
            if(MenuOpen && key==Keys.Enter) {
                if(!repeat && !MenuLocked) SelectMenu();
                return true;
            }
            if(TripKeys.IsHelp(key) || (!MenuOpen && driving.Focused && TripKeys.IsCommand(key))) {
                if(!repeat) OnKeyDown(new KeyEventArgs(key));
                return true;
            }
            return base.ProcessCmdKey(ref message,key);
        }
        public void SetMenu(bool open) {
            driving.Report(null,false);
            if(!open) {
                menu.Hide(); driving.Show(); driving.Focus();
                if(MenuChange!=null) MenuChange(false);
            } else {
                if(!MenuOpen && MenuChange!=null) MenuChange(true);
                driving.Hide(); menu.Show(); menu.SelectedIndex=0; menu.Focus();
            }
        }
        void SelectMenu() { if(MenuChoice!=null) MenuChoice(menu.SelectedIndex); }
        public void ReleaseSurface() { Controls.Remove(driving); }
    }
}



namespace AudioDrive {
    sealed class TransitReportScreen : Form {
        readonly ListBox rows=new ListBox {Dock=DockStyle.Fill,AccessibleName="Итоги рейса",HorizontalScrollbar=true};
        readonly Button close=new Button {Dock=DockStyle.Bottom,Text="Закрыть отчёт",DialogResult=DialogResult.OK};
        internal TransitReportScreen(string report) {
            Text="Аудиодороги"; AccessibleRole=AccessibleRole.Window;
            StartPosition=FormStartPosition.CenterParent;
            Size=new Size(690,390);
            rows.Items.AddRange(report.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries));
            if(rows.Items.Count>0)rows.SelectedIndex=0;
            rows.TabIndex=0; close.TabIndex=1;
            Controls.Add(rows);Controls.Add(close);
            CancelButton=close;
            Shown+=(sender,args)=>rows.Focus();
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key==Keys.Left||key==Keys.Right)return true;
            if(key==Keys.Up||key==Keys.Down) {
                if(ActiveControl==close) {
                    if(key==Keys.Up&&rows.Items.Count>0){rows.SelectedIndex=rows.Items.Count-1;rows.Focus();}
                } else {
                    int next=rows.SelectedIndex+(key==Keys.Down?1:-1);
                    if(next>=rows.Items.Count)close.Focus();
                    else if(next>=0)rows.SelectedIndex=next;
                }
                return true;
            }
            return base.ProcessCmdKey(ref message,key);
        }
    }
}
