using System;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

partial class Desktop {
    Forms.NotifyIcon tray;
    Forms.ToolStripItem visibilityItem, watchItem, modelItem;
    IntPtr hwnd;
    int pttKey, turnId;
    bool keysInitialized;
    bool ignoreAudio, keyHeld;
    SoundPlayer player;
    readonly System.Collections.Generic.Queue<byte[]> voiceQueue = new System.Collections.Generic.Queue<byte[]>();
    bool WaitingVoice { get { return activity=="正在加载语音…" || activity=="正在合成语音…"; } }
    Microphone mic;
    DateTime started;
    readonly DispatcherTimer poll = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(25) };

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window, int id, uint mods, int key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    ContextMenu FigureMenu() {
        var menu=new ContextMenu { FontFamily=pet.FontFamily, FontSize=14 };
        var helper=new MenuItem { Header="助手…" };
        helper.Click+=delegate { OpenAssistant(); };
        if(puppet==null) { menu.Items.Add(helper); return menu; }
        string[] keys={"neutral","happy","shy","worried","sad","surprised","thinking"};
        string[] labels={"平静","开心","害羞","担心","难过","惊讶","思考"};
        for(int i=0;i<keys.Length;i++) {
            string key=keys[i];
            var item=new MenuItem { Header=labels[i] };
            item.Click+=delegate { TimedPose(key,1,8); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var gaze=new MenuItem { Header="视线跟随", IsCheckable=true, IsChecked=follow };
        gaze.Click+=delegate { follow=gaze.IsChecked; StoreView(); };
        menu.Items.Add(gaze);
        var large=new MenuItem { Header="放大显示", IsCheckable=true, IsChecked=scaleFactor>1 };
        large.Click+=delegate { ResizePet(large.IsChecked?1.55:1); StoreView(); };
        menu.Items.Add(large);
        var shake=new MenuItem { Header="轻轻摇头" };
        shake.Click+=delegate { if(puppet!=null) puppet.pose.Shake(); };
        menu.Items.Add(shake);
        var greet=new MenuItem { Header="点头问好" };
        greet.Click+=delegate { if(puppet!=null) puppet.pose.Greet(); };
        menu.Items.Add(greet);
        var preview=new MenuItem { Header="九轴预览与互动…" };
        preview.Click+=delegate { ShowAxes(); };
        menu.Items.Add(preview);
        menu.Items.Add(helper);
        return menu;
    }

    // Capture only an actual touch. Ordinary clicks and drags still belong to the window.
    void BindContact(Image image,bool direct) {
        Point start=new Point();
        Motion held=null;
        image.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) {
            if(puppet==null || (!direct && (Keyboard.Modifiers & ModifierKeys.Shift)==0)) return;
            e.Handled=true;
            start=e.GetPosition(image);
            int part=puppet.Contact(start.X/image.ActualWidth,start.Y/image.ActualHeight);
            if(part!=0 && image.CaptureMouse()) {
                held=puppet.pose;
                held.Hold(part);
            }
        };
        image.MouseMove+=delegate(object sender,MouseEventArgs e) {
            if(held==null) return;
            if(e.LeftButton!=MouseButtonState.Pressed) { image.ReleaseMouseCapture(); return; }
            var delta=e.GetPosition(image)-start;
            held.Drag(delta.X*1100/image.ActualWidth,delta.Y*1600/image.ActualHeight);
        };
        image.PreviewMouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e) {
            if(held!=null) { e.Handled=true; image.ReleaseMouseCapture(); }
        };
        image.LostMouseCapture+=delegate {
            if(held!=null) { held.Release(); held=null; }
        };
        image.IsVisibleChanged+=delegate { if(!image.IsVisible && image.IsMouseCaptured) image.ReleaseMouseCapture(); };
    }

    Window axesWindow;
    void ShowAxes() {
        if(puppet==null) return;
        if(axesWindow!=null) { axesWindow.Activate(); return; }
        var w=Load("Axes");
        axesWindow=w;
        w.Owner=pet;
        var pose=puppet.pose;
        var image=(Image)w.FindName("Model");
        image.Source=puppet.image;
        BindContact(image,true);
        ((Grid)w.FindName("Header")).MouseLeftButtonDown+=delegate { w.DragMove(); };
        ((Button)w.FindName("Close")).Click+=delegate { w.Close(); };
        w.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) { if(e.Key==Key.Escape) w.Close(); };
        w.Closed+=delegate { pose.Preview=null; axesWindow=null; };
        var mode=(TextBlock)w.FindName("Mode");
        var controls=(System.Windows.Controls.Primitives.UniformGrid)w.FindName("Axes");
        var directions=(System.Windows.Controls.Primitives.UniformGrid)w.FindName("Directions");
        var sliders=new Slider[9];
        var values=new double[9];
        Action<bool> select=manual=>{
            pose.Preview=manual ? values : null;
            mode.Text=(puppet.Pro?"Pro R08":puppet.Native?"原生绑定":"兼容模式")+(manual?" · 手动":" · 跟随");
        };
        for(int i=0;i<9;i++) {
            int index=i;
            var slider=sliders[i]=new Slider();
            var label=new TextBlock { Text="0%", FontSize=12, Foreground=Ink("#517171"),
                HorizontalAlignment=HorizontalAlignment.Center };
            slider.ValueChanged+=delegate {
                values[index]=slider.Value/100;
                label.Text=slider.Value.ToString("+0;-0;0")+"%";
                select(true);
            };
            var cell=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            cell.Children.Add(slider);
            cell.Children.Add(label);
            controls.Children.Add(cell);
            var button=new Button { Content="↖↑↗←●→↙↓↘"[i].ToString(), FontSize=20, Margin=new Thickness(3),
                FontFamily=new System.Windows.Media.FontFamily("Segoe UI Symbol"), Padding=new Thickness(0) };
            if(i==4) { button.Background=Ink("#F5E7C9"); button.Foreground=Ink("#96691F"); }
            button.Click+=delegate {
                sliders[0].Value=100*(index%3-1);
                sliders[1].Value=100*(index/3-1);
                sliders[2].Value=0;
                select(true);
            };
            directions.Children.Add(button);
        }
        Action<bool> reset=manual=>{
            foreach(var slider in sliders) slider.Value=0;
            select(manual);
        };
        ((Button)w.FindName("Auto")).Click+=delegate { reset(false); };
        ((Button)w.FindName("Reset")).Click+=delegate { reset(true); };
        select(false);
        w.Show();
    }

    void CreateTray() {
        var menu = new Forms.ContextMenuStrip();
        visibilityItem = menu.Items.Add("隐藏", null, delegate {
            if (pet.IsVisible) {
                if(axesWindow!=null) axesWindow.Close();
                Interrupt();
                CloseCenter();
                chat.Hide();
                pet.Hide();
                visibilityItem.Text = "显示";
            } else { pet.Show(); visibilityItem.Text = "隐藏"; }
        });
        menu.Items.Add("打开聊天", null, delegate { OpenChat(); });
        menu.Items.Add("助手",null,delegate { OpenAssistant(); });
        menu.Items.Add("设置",null,delegate { Edit(true); });
        menu.Items.Add(new Forms.ToolStripSeparator());
        watchItem = menu.Items.Add("屏幕分享…", null, delegate { ToggleWatch(); });
        menu.Items.Add("打断当前任务", null, delegate { Interrupt(); });
        BindCompany(menu);
        if(File.Exists(Path.Combine(Root,"assets/models/Monica/Monica.model3.json")) &&
           File.Exists(Path.Combine(Root,"assets/models/MonicaPro/MonicaPro_transbrow.model3.json"))) {
            modelItem=menu.Items.Add("加载模型中…",null,delegate { SwitchModel(!puppet.Pro,true); });
            modelItem.Enabled=false;
        }
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, delegate { Application.Current.Shutdown(); });
        string iconPath=Path.Combine(Folder, "../resources/tray.png");
        tray = new Forms.NotifyIcon { Text="莫妮卡", ContextMenuStrip=menu };
        if (File.Exists(iconPath)) {
            using (var image = new Drawing.Bitmap(iconPath)) {
                var handle = image.GetHicon();
                using (var icon = Drawing.Icon.FromHandle(handle)) tray.Icon=(Drawing.Icon)icon.Clone();
                DestroyIcon(handle);
            }
        } else tray.Icon=(Drawing.Icon)Drawing.SystemIcons.Application.Clone();
        tray.Visible=true;
        tray.MouseClick += delegate(object sender, Forms.MouseEventArgs e) {
            if (e.Button == Forms.MouseButtons.Left) OpenChat();
        };
    }
    void Position() {
        var source = PresentationSource.FromVisual(pet);
        if (source == null) return;
        var fromDevice = source.CompositionTarget.TransformFromDevice;
        var area = Forms.Screen.FromHandle(new WindowInteropHelper(pet).Handle).WorkingArea;
        var tl = fromDevice.Transform(new Point(area.Left, area.Top));
        var br = fromDevice.Transform(new Point(area.Right, area.Bottom));
        chat.Height = Math.Min(610, br.Y - tl.Y - 12);
        double x = pet.Left - chat.Width > tl.X ? pet.Left - chat.Width : pet.Left + pet.Width;
        chat.Left = Math.Max(tl.X, Math.Min(br.X - chat.Width, x));
        chat.Top = Math.Max(tl.Y, Math.Min(br.Y - chat.Height, pet.Top + pet.Height - chat.Height));
    }
    void OpenChat() {
        if (!pet.IsVisible) pet.Show();
        if (visibilityItem != null) visibilityItem.Text = "隐藏";
        Position();
        chat.Show();
        chat.Activate();
        C<TextBox>("Input").Focus();
    }
    void ToggleChat() { if (chat.IsVisible) chat.Hide(); else OpenChat(); }
    void ToggleWatch() {
        HoldCompany();
        if(watching) {Send("watch",false);return;}
        if(!ready || saving || busy || mic!=null) return;
        if(!pet.IsVisible) {pet.Show();visibilityItem.Text="隐藏";}
        var menu=new ContextMenu {FontFamily=pet.FontFamily,FontSize=13};
        var once=new MenuItem {Header="看一次  ·  供下一条消息使用"};
        var auto=new MenuItem {Header="连续观察  ·  每 "+interval+" 秒"};
        once.Click+=delegate {Send("watch","once");};
        auto.Click+=delegate {Send("watch",true);};
        menu.Items.Add(new MenuItem {Header="将鼠标所在屏幕的截图发给视觉服务",IsEnabled=false});
        menu.Items.Add(once);
        menu.Items.Add(auto);
        menu.Placement=System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen=true;
    }

    void Interrupt() {
        DismissGreeting();
        turnId++;
        EndMic(true);
        StopVoice();
        Send("stop");
        if(pending!=null) {
            if(activity!="正在补译日文…") pending.Text="已打断";
            pending=null;
        }
        if(busy && !fadeClock.IsEnabled) Pose("neutral",.5);
        busy=false;
        Status("");
    }

    void Bind() {
        P<Canvas>("Figure").ContextMenu=FigureMenu();
        pet.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
            if (!closing && tray != null) { e.Cancel = true; visibilityItem.PerformClick(); }
        };
        chat.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
            if (!closing) { e.Cancel = true; chat.Hide(); }
        };
        var portrait=P<Image>("Portrait");
        BindContact(portrait,false);
        Point? lastBrush=null;
        portrait.MouseLeave+=delegate { lastBrush=null; };
        portrait.MouseMove+=delegate(object sender, MouseEventArgs e) {
            if(!follow || puppet==null || e.LeftButton!=MouseButtonState.Released ||
               portrait.ActualWidth<=0 || portrait.ActualHeight<=0) { lastBrush=null; return; }
            var point=e.GetPosition(portrait);
            var here=new Point(point.X/portrait.ActualWidth,point.Y/portrait.ActualHeight);
            if(lastBrush.HasValue) puppet.BrushAcross(lastBrush.Value,here);
            lastBrush=here;
        };
        P<Canvas>("Figure").MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
            if(puppet!=null && (Keyboard.Modifiers & ModifierKeys.Shift)!=0) return;
            var origin = Forms.Cursor.Position;
            pet.DragMove();
            var end = Forms.Cursor.Position;
            if (Math.Abs(origin.X - end.X) + Math.Abs(origin.Y - end.Y) < 5) ToggleChat();
            else { ClampPet(); StoreView(); if(chat.IsVisible) Position(); }
        };
        P<TextBlock>("NameButton").MouseLeftButtonUp += delegate { ToggleChat(); };
        P<StackPanel>("PetWatch").MouseLeftButtonUp += delegate { ToggleWatch(); };
        C<Grid>("Header").MouseLeftButtonDown += delegate { chat.DragMove(); };
        C<Button>("Close").Click += delegate { chat.Hide(); };
        C<Button>("Watch").Click += delegate { ToggleWatch(); };
        C<Button>("Stop").Click += delegate { Interrupt(); };
        C<Button>("Mute").Click += delegate {
            muted=!muted;
            if(muted) StopVoice();
            Send("mute", muted);
            StoreView();
            Status(activity);
        };
        C<Button>("Settings").Click += delegate { Edit(true); };
        C<Button>("Assistant").Click += delegate { OpenAssistant(); };
        C<TextBlock>("Presence").MouseLeftButtonDown += delegate(object sender,MouseButtonEventArgs e) {
            if(local) { e.Handled=true; Edit(true,1); }
        };
        var input = C<TextBox>("Input");
        input.TextChanged += delegate {
            if(input.Text.Length>0 && (greetingShown || greetingVoice || companyState=="准备问候")) HoldCompany();
            C<TextBlock>("Placeholder").Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        };
        input.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; Submit(); }
        };
        chat.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.Key == Key.Escape) { Interrupt(); }
        };
        C<Button>("Send").Click += delegate { Submit(); };
        var hold = C<Button>("Mic");
        hold.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
            e.Handled = true;
            hold.CaptureMouse();
            BeginMic(false);
        };
        hold.PreviewMouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) {
            e.Handled = true;
            EndMic(false);
            hold.ReleaseMouseCapture();
        };
        hold.LostMouseCapture += delegate { if (!keyHeld) EndMic(true); };
    }

    void Submit() {
        var input = C<TextBox>("Input");
        if (!CanStart() || input.Text.Trim().Length == 0) return;
        DismissGreeting();
        StopVoice();
        turnId++;
        busy = true;
        ignoreAudio = false;
        Status("正在想…");
        Send("send", input.Text);
        input.Clear();
        input.Focus();
    }
    static int FunctionKey(string key) {
        int n;
        return key.ToUpperInvariant().StartsWith("F") && int.TryParse(key.Substring(1), out n)
            && n >= 1 && n <= 24 ? 111 + n : 0;
    }
    void BindKeys(string ptt, string stop) {
        C<TextBlock>("TalkKey").Text=ptt;
        C<TextBlock>("StopKey").Text=stop;
        C<Button>("Mic").ToolTip="按住说话 · "+ptt;
        if(smoke) return;
        if(!keysInitialized) {
            hwnd = new WindowInteropHelper(pet).Handle;
            HwndSource.FromHwnd(hwnd).AddHook(KeyEvent);
            poll.Tick += delegate {
                if ((keyHeld && GetAsyncKeyState(pttKey) >= 0) || DateTime.UtcNow - started >= TimeSpan.FromSeconds(60))
                    EndMic(false);
            };
            keysInitialized=true;
        } else {
            UnregisterHotKey(hwnd,1);
            UnregisterHotKey(hwnd,2);
        }
        pttKey = FunctionKey(ptt);
        int interrupt = FunctionKey(stop);
        if (pttKey == 0 || !RegisterHotKey(hwnd, 1, 0x4000, pttKey))
            Notice(ptt+" 无效或已被占用，可以按住聊天框的麦克风说话。");
        if (interrupt == 0 || !RegisterHotKey(hwnd, 2, 0x4000, interrupt))
            Notice(stop+" 无效或已被占用，可以点击「打断」。");
    }
    IntPtr KeyEvent(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) {
        if (msg == 0x0312 && !smoke) {
            handled = true;
            if (wParam.ToInt32() == 1) { OpenChat(); BeginMic(true); }
            else Interrupt();
        }
        return IntPtr.Zero;
    }
    void BeginMic(bool key) {
        if (!CanStart()) return;
        DismissGreeting();
        Send("silence");
        StopVoice();
        if (micIssue.Length != 0) { Notice(micIssue + "，仍可打字。"); return; }
        try {
            mic = new Microphone();
            keyHeld = key;
            started = DateTime.UtcNow;
            poll.Start();
            Status("正在听…");
        } catch {
            Log("麦克风不可用");
            Notice("无法录音，请检查麦克风和 Windows 麦克风权限。仍可打字。");
        }
    }
    void EndMic(bool cancel) {
        if (mic == null) return;
        poll.Stop();
        keyHeld = false;
        using (var rec = mic) {
            mic = null;
            Status("");
            if (cancel) return;
            try {
                var wav = rec.Finish();
                if (wav == null) { Notice("录音太短，请按住说完再松开。"); return; }
                turnId++;
                busy = true;
                ignoreAudio = false;
                Status("识别中");
                Send("recording", Convert.ToBase64String(wav));
            } catch { busy = false; Status(""); Notice("录音失败，请检查麦克风。"); }
        }
    }

    void StopVoice() {
        reminderVoice=false;
        greetingVoice=false;
        ignoreAudio = true;
        voiceQueue.Clear();
        if (player != null) { if(!smoke) player.Stop(); player = null; }
        levels=null;
        vowels="";
        if(puppet!=null) puppet.pose.CloseMouth();
        if (activity == "朗读中" || WaitingVoice) Status("");
    }
    async void Play(byte[] wav) {
        voiceQueue.Enqueue(wav);
        if(player!=null) return;
        while(voiceQueue.Count>0) {
            var part=voiceQueue.Dequeue();
            using (var stream = new MemoryStream(part))
            using (var voice = new SoundPlayer(stream)) {
                player=voice;
                levels=Motion.Envelope(part,out vowels);
                voiceStart=clock.Elapsed.TotalSeconds;
                Status("朗读中");
                try {
                    if(smoke) { testWav=part; await Task.Yield(); }
                    else await Task.Run(() => { if(player==voice) voice.PlaySync(); });
                } catch {
                    if(player!=voice) return;
                    voiceQueue.Clear();
                    Log("播放失败");
                    Notice("播放失败，请检查扬声器与 WAV 音频格式。");
                }
                if(player!=voice) return;
                player=null;
            }
        }
        greetingVoice=reminderVoice=false;
        levels=null;
        vowels="";
        if(puppet!=null) puppet.pose.CloseMouth();
        Status("");
    }
    void Dispose() {
        closing = true;
        companyClock.Stop();
        focusClock.Stop();
        if(!smoke) {
            Microsoft.Win32.SystemEvents.SessionSwitch-=OnSessionSwitch;
            Microsoft.Win32.SystemEvents.PowerModeChanged-=OnPower;
        }
        motion.Stop(); hintTimer.Stop(); poll.Stop();
        if (mic != null) mic.Dispose();
        StopVoice();
        if (hwnd != IntPtr.Zero) { UnregisterHotKey(hwnd, 1); UnregisterHotKey(hwnd, 2); }
        if (tray != null) { tray.Visible = false; tray.Icon.Dispose(); tray.Dispose(); }
        if (commands != null) {
            try { commands.Dispose(); } catch (IOException) {}
        }

    }
}
