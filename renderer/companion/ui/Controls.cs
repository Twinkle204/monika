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
    Forms.ToolStripItem visibilityItem, watchItem;
    IntPtr hwnd;
    int pttKey;
    bool erase, ignoreAudio, keyHeld;
    SoundPlayer player;
    Microphone mic;
    DateTime started;
    readonly DispatcherTimer poll = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(25) };

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window, int id, uint mods, int key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    ContextMenu FigureMenu() {
        var menu=new ContextMenu { FontFamily=pet.FontFamily, FontSize=14 };
        string[] keys={"neutral","happy","shy","worried","sad","surprised","thinking"};
        string[] labels={"平静","开心","害羞","担心","难过","惊讶","思考"};
        for(int i=0;i<keys.Length;i++) {
            string key=keys[i];
            var item=new MenuItem { Header=labels[i] };
            item.Click+=delegate { Pose(key,1); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var gaze=new MenuItem { Header="视线跟随", IsCheckable=true, IsChecked=follow };
        gaze.Click+=delegate { follow=gaze.IsChecked; };
        menu.Items.Add(gaze);
        var large=new MenuItem { Header="放大显示", IsCheckable=true };
        large.Click+=delegate {
            double size=large.IsChecked ? 1.55 : 1;
            double bottom=pet.Top+pet.Height, right=pet.Left+pet.Width;
            P<Canvas>("Figure").LayoutTransform=new System.Windows.Media.ScaleTransform(size,size);
            pet.Width=238*size; pet.Height=88+260*size;
            var display=Forms.Screen.FromHandle(hwnd).WorkingArea;
            var convert=PresentationSource.FromVisual(pet).CompositionTarget.TransformFromDevice;
            Point corner=convert.Transform(new Point(display.Left,display.Top));
            pet.Top=Math.Max(corner.Y,bottom-pet.Height);
            pet.Left=Math.Max(corner.X,right-pet.Width);
            if(chat.IsVisible) Position();
        };
        menu.Items.Add(large);
        return menu;
    }

    void CreateTray() {
        var menu = new Forms.ContextMenuStrip();
        visibilityItem = menu.Items.Add("隐藏", null, delegate {
            if (pet.IsVisible) {
                Send("watch", false);
                EndMic(true);
                StopVoice();
                chat.Hide();
                pet.Hide();
                visibilityItem.Text = "显示";
            } else { pet.Show(); visibilityItem.Text = "隐藏"; }
        });
        menu.Items.Add("打开聊天", null, delegate { OpenChat(); });
        watchItem = menu.Items.Add("继续看屏幕", null, delegate { ToggleWatch(); });
        menu.Items.Add("打断朗读", null, delegate { StopVoice(); });
        menu.Items.Add("设置与记忆", null, delegate { OpenChat(); Edit(true); });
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
        if (!pet.IsVisible) { pet.Show(); visibilityItem.Text = "隐藏"; }
        Send("watch", !watching);
    }
    void Edit(bool show) {
        C<Border>("Editor").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        C<Button>("Settings").Content = show ? "返回聊天" : "记忆与设置";
        if (show) {
            C<TextBox>("Notes").Text = summary;
            C<TextBlock>("Feedback").Text = "";
            erase = false;
            C<Button>("Erase").Content = "清空全部记忆";
        }
    }
    void Bind() {
        pet.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
            if (!closing && tray != null) { e.Cancel = true; visibilityItem.PerformClick(); }
        };
        chat.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
            if (!closing) { e.Cancel = true; chat.Hide(); }
        };
        P<Canvas>("Figure").MouseLeftButtonDown += delegate {
            var origin = Forms.Cursor.Position;
            pet.DragMove();
            var end = Forms.Cursor.Position;
            if (Math.Abs(origin.X - end.X) + Math.Abs(origin.Y - end.Y) < 5) ToggleChat();
            else if (chat.IsVisible) Position();
        };
        P<TextBlock>("NameButton").MouseLeftButtonUp += delegate { ToggleChat(); };
        P<StackPanel>("PetWatch").MouseLeftButtonUp += delegate { ToggleWatch(); };
        C<Grid>("Header").MouseLeftButtonDown += delegate { chat.DragMove(); };
        C<Button>("Close").Click += delegate { chat.Hide(); };
        C<Button>("Watch").Click += delegate { ToggleWatch(); };
        C<Button>("Stop").Click += delegate { StopVoice(); };
        C<Button>("Mute").Click += delegate { muted = !muted; StopVoice(); Send("mute", muted); Status(activity); };
        C<Button>("Settings").Click += delegate { Edit(!C<Border>("Editor").IsVisible); };
        C<Border>("Notice").MouseLeftButtonUp += delegate { Edit(true); };
        C<Button>("Save").Click += delegate { Send("save", C<TextBox>("Notes").Text); };
        C<Button>("Erase").Click += delegate {
            if (erase) Send("clear");
            else {
                erase = true;
                C<Button>("Erase").Content = "确认清空";
                C<TextBlock>("Feedback").Text = "摘要和最近对话都会删除，无法恢复。";
            }
        };
        var input = C<TextBox>("Input");
        input.TextChanged += delegate {
            C<TextBlock>("Placeholder").Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        };
        input.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; Submit(); }
        };
        chat.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.Key == Key.Escape) { EndMic(true); StopVoice(); Edit(false); }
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
        if (!ready || busy || mic != null || input.Text.Trim().Length == 0) return;
        StopVoice();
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
        C<TextBlock>("Shortcut").Text = ptt + " 说话 · " + stop + " 打断";
        hwnd = new WindowInteropHelper(pet).Handle;
        HwndSource.FromHwnd(hwnd).AddHook(KeyEvent);
        pttKey = FunctionKey(ptt);
        int interrupt = FunctionKey(stop);
        if (pttKey == 0 || !RegisterHotKey(hwnd, 1, 0x4000, pttKey))
            Notice("PTT_KEY 无效或被占用，可按住聊天框的麦克风。");
        if (interrupt == 0 || !RegisterHotKey(hwnd, 2, 0x4000, interrupt))
            Notice("STOP_KEY 无效或被占用，可点击打断。");
        poll.Tick += delegate {
            if ((keyHeld && GetAsyncKeyState(pttKey) >= 0) || DateTime.UtcNow - started >= TimeSpan.FromSeconds(60))
                EndMic(false);
        };
    }
    IntPtr KeyEvent(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) {
        if (msg == 0x0312 && !smoke) {
            handled = true;
            if (wParam.ToInt32() == 1) { OpenChat(); BeginMic(true); }
            else StopVoice();
        }
        return IntPtr.Zero;
    }
    void BeginMic(bool key) {
        if (!ready || busy || mic != null) return;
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
                busy = true;
                ignoreAudio = false;
                Status("识别中");
                Send("recording", Convert.ToBase64String(wav));
            } catch { busy = false; Status(""); Notice("录音失败，请检查麦克风。"); }
        }
    }

    void StopVoice() {
        ignoreAudio = true;
        Send("stop");
        if (player != null) { player.Stop(); player = null; }
        levels=null;
        if (activity == "朗读中") Status("");
    }
    async void Play(byte[] wav) {
        if (smoke) { testWav = wav; return; }
        using (var stream = new MemoryStream(wav))
        using (var voice = new SoundPlayer(stream)) {
            player = voice;
            levels=Motion.Envelope(wav);
            voiceStart=clock.Elapsed.TotalSeconds;
            Status("朗读中");
            try { await Task.Run(() => voice.PlaySync()); }
            catch { Log("播放失败"); Notice("播放失败，请检查扬声器与 WAV 音频格式。"); }
            finally { if (player == voice) { player = null; levels=null; Status(""); } }
        }
    }
    void Dispose() {
        closing = true;
        motion.Stop(); hintTimer.Stop(); poll.Stop();
        if (mic != null) mic.Dispose();
        if (player != null) player.Stop();
        if (hwnd != IntPtr.Zero) { UnregisterHotKey(hwnd, 1); UnregisterHotKey(hwnd, 2); }
        if (tray != null) { tray.Visible = false; tray.Icon.Dispose(); tray.Dispose(); }
        if (commands != null) {
            try { commands.Dispose(); } catch (IOException) {}
        }

    }
}
