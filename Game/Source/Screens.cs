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
            Text="Аудиодороги";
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
        readonly TableLayoutPanel rows=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,Padding=new Padding(12) };
        readonly IMenuSound sound;
        public VolumeScreen(IMenuSound sound=null) {
            this.sound=sound;
            Text="Аудиодороги";
            AccessibleName="Настройки громкости";
            Size=new Size(660,370);
            StartPosition=FormStartPosition.CenterParent;
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            Controls.Add(rows);
            Shown+=(s,e)=>SelectNextControl(null,true,true,true,false);
        }
        public void AddVolume(string label,int initial,int step,Action<int> changed) {
            AddSlider(label,initial,0,100,step,changed,false);
        }
        public void AddSlider(string label,int initial,int minimum,int maximum,int step,Action<int> changed,bool announceValue=true) {
            var slider=new TrackBar {Minimum=minimum,Maximum=maximum,Value=Math.Max(minimum,Math.Min(maximum,initial)),
                SmallChange=step,LargeChange=step*5,TickFrequency=step*5,Dock=DockStyle.Fill,AccessibleName=label};
            var caption=new Label {Anchor=AnchorStyles.Left,AutoSize=true,TabStop=false,Text=label};
            Action describe=()=>{ if(announceValue) { caption.Text=label+": "+slider.Value+"%"; slider.AccessibleName=caption.Text; } };
            describe();
            slider.ValueChanged+=(s,e)=>{ describe(); changed(slider.Value); };
            int row=AddRow(slider,1);
            rows.Controls.Add(caption,0,row);
        }
        public void AddToggle(string label,bool state,Action<bool> changed) {
            var toggle=new CheckBox {Text=label,AutoSize=true,Checked=state,Anchor=AnchorStyles.Left};
            toggle.CheckedChanged+=(s,e)=>changed(toggle.Checked);
            rows.SetColumnSpan(toggle,2);
            AddRow(toggle,0);
        }
        public Button AddAction(string label,Action action) {
            var button=new Button {Text=label,AutoSize=true,Dock=DockStyle.Fill};
            button.Click+=(s,e)=>action();
            AddRow(button,0);
            rows.SetColumnSpan(button,2);
            return button;
        }
        public void MenuMoved() { if(sound!=null) sound.MenuMoved(); }
        public void AddBack() {
            var done=new Button {Text="Назад",AutoSize=true,DialogResult=DialogResult.OK};
            AddRow(done,0);
        }
        int AddRow(Control control,int column) {
            int row=rows.RowCount++;
            rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            control.TabIndex=row;
            rows.Controls.Add(control,column,row);
            return row;
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key==Keys.Escape) { Close(); return true; }
            if((key==Keys.Left || key==Keys.Right) && ActiveControl is TrackBar) {
                var slider=(TrackBar)ActiveControl;
                int change=key==Keys.Right ? slider.SmallChange : -slider.SmallChange;
                slider.Value=Math.Max(slider.Minimum,Math.Min(slider.Maximum,slider.Value+change));
                return true;
            }
            if(key==Keys.Up || key==Keys.Down) {
                if(SelectNextControl(ActiveControl,key==Keys.Down,true,true,true) && sound!=null) sound.MenuMoved();
                return true;
            }
            if(key==Keys.Enter && ActiveControl is CheckBox) {
                var toggle=(CheckBox)ActiveControl;
                toggle.Checked=!toggle.Checked;
                return true;
            }
            return base.ProcessCmdKey(ref message,key);
        }
    }
    sealed class DetailScreen : Form {
        readonly TextBox details;
        DetailScreen(string title,string content,Action onOpened) {
            Text="Аудиодороги"; Size=new Size(680,420); StartPosition=FormStartPosition.CenterParent;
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
        internal static bool MovementKey(Keys key) { return key==Keys.W || key==Keys.A || key==Keys.S || key==Keys.D || key==Keys.Left || key==Keys.Right; }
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
            Text="Аудиодороги"; StartPosition=FormStartPosition.CenterScreen;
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
            if(key==Keys.F1 || key==(Keys.Control|Keys.F1) || key==(Keys.Shift|Keys.W)) {
                if((message.LParam.ToInt64()&(1L<<30))==0) OnKeyDown(new KeyEventArgs(key));
                return true;
            }
            if(key==Keys.Tab || key==Keys.Escape) {
                if(ModifiersHeld()) return base.ProcessCmdKey(ref message,key);
                if(!MenuLocked) SetMenu(!MenuOpen);
                return true;
            }
            if(MenuOpen && key==Keys.Enter) { SelectMenu(); return true; }
            if(!MenuOpen && driving.Focused && (key==(Keys.Control|Keys.M) || key==(Keys.Control|Keys.T) ||
                key==(Keys.Control|Keys.R) || key==(Keys.Control|Keys.H) || key==(Keys.Control|Keys.PageUp) || key==(Keys.Control|Keys.PageDown) || key==(Keys.Control|Keys.N) || key==(Keys.Control|Keys.Shift|Keys.T) || key==(Keys.Control|Keys.U) || key==Keys.F11)) {
                if((message.LParam.ToInt64() & (1L<<30))==0) OnKeyDown(new KeyEventArgs(key));
                return true;
            }
            if(!MenuOpen && driving.Focused && (key==Keys.K || key==Keys.T || key==Keys.Oemplus || key==Keys.OemMinus ||
                key==Keys.Add || key==Keys.Subtract || key==Keys.D0 || key>=Keys.F2 && key<=Keys.F10 ||
                key==Keys.B || key==Keys.F || key==Keys.L || key==Keys.Q || key==Keys.I || key==Keys.J || key==Keys.U || key==(Keys.Shift|Keys.U) || key==(Keys.Shift|Keys.L) || key==Keys.PageUp || key==Keys.PageDown)) {
                var keyEvent=new KeyEventArgs(key);
                OnKeyDown(keyEvent);
                return keyEvent.Handled;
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
            Text="Аудиодороги";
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
