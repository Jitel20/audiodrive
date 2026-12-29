using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AudioDrive {
    interface IMenuSound {
        void MenuMoved();
        void AnnounceValue(string text) {}
    }
    sealed class MenuListBox : ListBox {
        internal MenuPage Page;
        internal bool Replacing;

        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(Page==null) return base.ProcessCmdKey(ref message,key);
            if(Page.DialogResult!=DialogResult.None) return true;
            if(key==(Keys.Alt|Keys.F4)) key=Keys.Escape;
            if((key==Keys.Escape || key==Keys.Enter) && (message.LParam.ToInt64()&(1L<<30))!=0) return true;
            // Keep unhandled typing and arrow keys native, without invoking the
            // parent window's Home/Trip shortcuts for the same keystroke.
            return Page.Command(ref message,key) || (key&Keys.KeyCode) is Keys.Tab or Keys.F1;
        }
        protected override void OnDoubleClick(EventArgs args) {
            if(Page==null) base.OnDoubleClick(args);
            else { Message message=default; Page.Command(ref message,Keys.Enter); }
        }
        internal object[] Snapshot() {
            var items=new object[Items.Count];
            Items.CopyTo(items,0);
            return items;
        }
        internal void Replace(object[] items,int selected,int top) {
            Replacing=true;
            BeginUpdate();
            try {
                Items.Clear();
                Items.AddRange(items);
                SelectedIndex=selected;
                if(top>=0 && top<items.Length) TopIndex=top;
            } finally { EndUpdate(); Replacing=false; }
        }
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
                if(!list.Focused || list.SelectedIndex<0 || list is MenuListBox {Replacing:true}) return;
                if(list is MenuListBox {Page:{ } page}) page.Moved(list.SelectedIndex);
                else if(actionable==null || actionable(list.SelectedIndex)) sound.MenuMoved();
            };
        }
    }
    sealed class SearchInputScreen : Form {
        readonly TextBox input;
        internal SearchInputScreen(string label,string previous) {
            Text=Program.GameName;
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
    // A menu entered from Home or the trip menu keeps the same focused native
    // list. Standalone callers (e.g. the receiver) can still use a real dialog.
    abstract class MenuPage : Form,IMenuSound {
        readonly MenuListBox local=new() {Dock=DockStyle.Fill,IntegralHeight=false};
        MenuListBox host;
        protected MenuListBox Rows => host??local;
        internal Form Window => host?.FindForm()??this;
        protected abstract IMenuSound Feedback { get; }
        public void MenuMoved() => Feedback?.MenuMoved();
        public void AnnounceValue(string text) => Feedback?.AnnounceValue(text);
        internal virtual void Moved(int index) => MenuMoved();
        bool handling;
        int restoreIndex=-1,restoreTop;
        internal bool Command(ref Message message,Keys key) {
            if(handling) return true;
            handling=true;
            try { return ProcessCmdKey(ref message,key); }
            finally {
                handling=false;
                // The caller can update the row after a child returns. Focus it
                // only once the new caption is ready, so UIA never reads the old value.
                int index=restoreIndex;
                restoreIndex=-1;
                if(index>=0 && host is { IsDisposed:false } && DialogResult==DialogResult.None &&
                    index<host.Items.Count && host.SelectedIndex<0) {
                    host.Replacing=true;
                    try {
                        host.SelectedIndex=index;
                        host.TopIndex=restoreTop;
                    } finally { host.Replacing=false; }
                }
            }
        }

        [DllImport("user32.dll",SetLastError=true)]
        static extern uint MsgWaitForMultipleObjectsEx(uint count,IntPtr handles,uint timeout,uint mask,uint flags);

        public new DialogResult ShowDialog(IWin32Window owner) => ShowPage(owner,null);
        internal DialogResult ShowPage(IWin32Window owner,MenuListBox target) {
            if(owner is MenuPage parent) owner=parent.Window;
            if(owner is not Form window || window is not IMenuSound) return base.ShowDialog(owner);
            var list=target??window.ActiveControl as MenuListBox;
            if(list==null || !list.Visible || (!list.Enabled && target==null)) return base.ShowDialog(owner);
            bool wasEnabled=list.Enabled;
            var previous=list.Page;
            string previousName=list.AccessibleName;
            var items=list.Snapshot();
            int selected=list.SelectedIndex,top=list.TopIndex;
            if(previous is {restoreIndex:>=0}) {
                selected=previous.restoreIndex;
                top=previous.restoreTop;
            }
            host=list;
            list.Page=this;
            DialogResult=DialogResult.None;
            try {
                list.AccessibleName=AccessibleName;
                list.Replace(local.Snapshot(),local.SelectedIndex,-1);
                if(!wasEnabled) list.Enabled=true;
                if(!list.Focused) list.Focus();
                // Keep the synchronous menu API while processing native focus,
                // accessibility, timers and input. Sleep until a message arrives.
                while(DialogResult==DialogResult.None && !window.IsDisposed && list.Visible) {
                    Application.DoEvents();
                    if(DialogResult!=DialogResult.None || window.IsDisposed || !list.Visible) break;
                    const uint allInput=0x04ff,inputAvailable=4;
                    if(MsgWaitForMultipleObjectsEx(0,IntPtr.Zero,uint.MaxValue,allInput,inputAvailable)==uint.MaxValue)
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                }
                return DialogResult==DialogResult.None ? DialogResult.Cancel : DialogResult;
            } finally {
                list.Page=previous;
                host=null;
                if(!list.IsDisposed) {
                    if(!wasEnabled) list.Enabled=false;
                    list.AccessibleName=previousName;
                    if(previous is {handling:true}) {
                        previous.restoreIndex=selected;
                        previous.restoreTop=top;
                        list.Replace(items,-1,-1);
                    } else list.Replace(items,selected,top);
                }
            }
        }
    }
    sealed class ProgressMenu : MenuPage {
        protected override IMenuSound Feedback { get; }
        readonly Action cancel,progress;
        bool stopping;
        public ProgressMenu(IMenuSound feedback,string message,Action cancel,Action progress) {
            Feedback=feedback;
            this.cancel=cancel;
            this.progress=progress;
            Text=Program.GameName;
            AccessibleRole=AccessibleRole.Window;
            StartPosition=FormStartPosition.CenterParent;
            Size=new Size(650,150);
            ControlBox=false;
            ShowInTaskbar=false;
            Rows.Items.Add(message);
            if(cancel!=null) Rows.Items.Add("Отменить поиск");
            Rows.SelectedIndex=0;
            Controls.Add(Rows);
            ActiveControl=Rows;
            Rows.DoubleClick+=(s,e)=>{ if(Rows.SelectedIndex==1) Cancel(); };
            FormClosing+=(s,e)=>e.Cancel=DialogResult!=DialogResult.OK;
        }
        void Cancel() {
            if(stopping || cancel==null) return;
            stopping=true;
            Rows.Items[1]="Останавливаю поиск";
            cancel();
            AnnounceValue("Останавливаю поиск.");
        }
        internal override void Moved(int index) { if(index==1 && !stopping) MenuMoved(); }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            switch(key) {
                case Keys.Escape: Cancel(); break;
                case Keys.Enter: if(Rows.SelectedIndex==1) Cancel(); break;
                case Keys.Space: progress?.Invoke(); break;
                case Keys.Tab: case Keys.Shift|Keys.Tab:
                    if(cancel!=null) Rows.SelectedIndex=1-Rows.SelectedIndex;
                    break;
                case Keys.Up: case Keys.Down: case Keys.Home: case Keys.End: return false;
            }
            return true;
        }
    }
    sealed class ChoiceScreen : MenuPage {
        MenuListBox options=>Rows;
        readonly int firstAction;
        protected override IMenuSound Feedback=>sound;
        internal override void Moved(int index) { if(index>=firstAction) MenuMoved(); }
        readonly Func<ChoiceScreen,int,bool> activate;
        readonly IMenuSound sound;
        readonly int firstOption, initialOption;
        readonly Func<int,Keys,bool> shortcut;
        public int Choice { get; private set; }
        public ChoiceScreen(string title,object[] items,int selected=0,IMenuSound sound=null,Func<ChoiceScreen,int,bool> activate=null,bool showHeading=true,bool firstItemInformational=false,Func<int,Keys,bool> shortcut=null) {
            this.activate=activate;
            this.shortcut=shortcut;
            this.sound=sound;
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window;
            Size=new Size(680,420); StartPosition=FormStartPosition.CenterParent;
            firstOption=showHeading && !string.IsNullOrWhiteSpace(title) && (items.Length==1 || title.Length>45 || title.EndsWith("?") || title.Contains(". ") || title.Contains(":") || title.EndsWith("!")) ? 1 : 0;
            if(firstOption==0 && showHeading) AccessibleName=title;
            initialOption=firstOption+Math.Max(0,Math.Min(items.Length-1,selected));
            if(firstOption!=0) options.Items.Add(title);
            options.Items.AddRange(items);
            if(options.Items.Count>0) options.SelectedIndex=firstOption!=0 ? 0 : initialOption;
            firstAction=firstOption+(firstItemInformational ? 1 : 0);
            MenuFeedback.Bind(options,sound,index=>index>=firstAction);
            Controls.Add(options);
            ActiveControl=options;
            Shown+=(s,e)=>options.Focus();
            options.DoubleClick+=(s,e)=>SelectChoice();
            if(shortcut!=null) options.KeyDown+=(s,e)=>{
                if(options.SelectedIndex>=firstOption && shortcut(options.SelectedIndex-firstOption,e.KeyData))
                    e.SuppressKeyPress=true;
            };
        }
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
            if(options.SelectedIndex==index) AnnounceValue(text);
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
    sealed class VolumeScreen : MenuPage {
        MenuListBox rows=>Rows;
        protected override IMenuSound Feedback=>sound;
        readonly System.Collections.Generic.List<Action> actions=new();
        readonly System.Collections.Generic.Dictionary<int,Action<int>> sliders=new();
        readonly IMenuSound sound;
        readonly Action<string> announce;
        public VolumeScreen(IMenuSound sound=null,Action<string> announce=null) {
            this.sound=sound;
            this.announce=announce;
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window;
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
            if(Equals(rows.Items[index],text)) return;
            rows.Items[index]=text;
            if(rows.SelectedIndex==index && !sliders.ContainsKey(index)) announce?.Invoke(text);
        }
        public void AddBack() => AddAction("Назад",()=>DialogResult=DialogResult.OK);
        void ActivateSelection() {
            int index=rows.SelectedIndex;
            if(index>=0) actions[index]?.Invoke();
        }
        protected override bool ProcessCmdKey(ref Message message,Keys key) {
            if(key==Keys.Escape) { DialogResult=DialogResult.Cancel; return true; }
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
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window; Size=new Size(680,420); StartPosition=FormStartPosition.CenterParent;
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
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window; StartPosition=FormStartPosition.CenterScreen;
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
        public void AnnounceValue(string text) => menuSound?.AnnounceValue(text);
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
            Text=Program.GameName; AccessibleRole=AccessibleRole.Window;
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
