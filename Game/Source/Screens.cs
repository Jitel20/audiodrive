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
        public static void Bind(ListBox list,IMenuSound sound) {
            if(sound==null) return;
            list.SelectedIndexChanged+=(s,e)=>{
                if(list.Focused && list.SelectedIndex>=0) sound.MenuMoved();
            };
        }
    }
    sealed class ChoiceScreen : Form {
        readonly ListBox options=new MenuListBox { Dock=DockStyle.Fill,IntegralHeight=false };
        public int Choice { get; private set; }
        public ChoiceScreen(string title,object[] items,int selected=0,IMenuSound sound=null) {
            Text=title; options.AccessibleName=title;
            Size=new Size(680,420); StartPosition=FormStartPosition.CenterParent;
            options.Items.AddRange(items);
            if(items.Length>0) options.SelectedIndex=Math.Max(0,Math.Min(items.Length-1,selected));
            MenuFeedback.Bind(options,sound);
            Controls.Add(options);
            Shown+=(s,e)=>options.Focus();
            options.DoubleClick+=(s,e)=>SelectChoice();
        }
        void SelectChoice() {
            if(options.SelectedIndex<0) return;
            Choice=options.SelectedIndex; DialogResult=DialogResult.OK;
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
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
    }
    sealed class VolumeScreen : Form {
        readonly TrackBar slider;
        VolumeScreen(string title,int initial,int step,Action<int> changed) {
            Text=title;
            Size=new Size(560,175);
            StartPosition=FormStartPosition.CenterParent;
            var valueLabel=new Label {Dock=DockStyle.Top,AutoSize=true,Text=initial+" процентов"};
            slider=new TrackBar {Minimum=0,Maximum=100,Value=initial,SmallChange=step,LargeChange=10,
                TickFrequency=10,Dock=DockStyle.Fill,AccessibleName=title,
                AccessibleDescription="Громкость в процентах. Стрелки влево и вправо меняют значение. Enter или Escape возвращают в меню."};
            slider.ValueChanged+=(s,e)=>{ valueLabel.Text=slider.Value+" процентов"; changed(slider.Value); };
            var done=new Button {Text="Готово",Dock=DockStyle.Bottom};
            done.Click+=(s,e)=>Close();
            Controls.Add(slider); Controls.Add(done); Controls.Add(valueLabel);
            Shown+=(s,e)=>slider.Focus();
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key==Keys.Enter || key==Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref message,key);
        }
        public static void Adjust(IWin32Window owner,string title,int value,int step,Action<int> changed) {
            using(var screen=new VolumeScreen(title,value,step,changed)) screen.ShowDialog(owner);
        }
    }
    sealed class DetailScreen : Form {
        readonly TextBox details;
        DetailScreen(string title,string content,Action onOpened) {
            Text=title; Size=new Size(680,420); StartPosition=FormStartPosition.CenterParent;
            details=new TextBox { Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
                Dock=DockStyle.Fill,AccessibleName=title,Text=content };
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
        internal static bool MovementKey(Keys key) { return key==Keys.W || key==Keys.A || key==Keys.S || key==Keys.D; }
        public void Report(string text,bool notify) {
            AccessibleDescription=text;
            if(notify && Focused) AccessibilityNotifyClients(AccessibleEvents.DescriptionChange,-1);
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
        public bool MenuLocked { get; set; }
        public TripScreen(DriveField surface,IMenuSound sound=null,bool character=false) {
            Text="Аудиодороги — поездка"; StartPosition=FormStartPosition.CenterScreen;
            Size=new Size(650,350); KeyPreview=true;
            driving=surface; Controls.Add(driving); Controls.Add(menu);
            menuSound=sound;
            menu.Items.AddRange(new object[] {"Продолжить поездку","Навигатор","Настройки","Управление","Ориентиры","Местоположение","Статус автомобиля","Завершить поездку","Скорость игрового времени","Телефон"});
            if(character) menu.Items.Add("Вернуться на базу");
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
            if(key==Keys.Tab || key==Keys.Escape) {
                if(ModifiersHeld()) return base.ProcessCmdKey(ref message,key);
                if(!MenuLocked) SetMenu(!MenuOpen);
                return true;
            }
            if(MenuOpen && key==Keys.Enter) { SelectMenu(); return true; }
            if(!MenuOpen && driving.Focused && (key==(Keys.Control|Keys.M) || key==(Keys.Control|Keys.T) ||
                key==(Keys.Control|Keys.N) || key==Keys.F11)) {
                if((message.LParam.ToInt64() & (1L<<30))==0) OnKeyDown(new KeyEventArgs(key));
                return true;
            }
            if(!MenuOpen && driving.Focused && (key==Keys.K || key==Keys.T || key==Keys.Oemplus || key==Keys.OemMinus ||
                key==Keys.Add || key==Keys.Subtract || key==Keys.D0 || key>=Keys.F2 && key<=Keys.F10 ||
                key==Keys.F || key==Keys.L || key==(Keys.Shift|Keys.L) || key==Keys.PageUp || key==Keys.PageDown)) {
                var keyEvent=new KeyEventArgs(key);
                OnKeyDown(keyEvent);
                return keyEvent.Handled;
            }
            return base.ProcessCmdKey(ref message,key);
        }
        public void SetMenu(bool open) {
            if(!open) {
                menu.Hide(); driving.Show(); driving.Focus();
            } else {
                driving.Hide(); menu.Show(); menu.SelectedIndex=0; menu.Focus();
            }
            if(MenuChange!=null) MenuChange(open);
        }
        void SelectMenu() { if(MenuChoice!=null) MenuChoice(menu.SelectedIndex); }
        public void ReleaseSurface() { Controls.Remove(driving); }
    }
}


