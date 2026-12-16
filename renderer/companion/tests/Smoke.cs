using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

partial class Desktop {
    byte[] testWav;
    static int ScreenCheck(string exclusions) {
        var start = new System.Diagnostics.ProcessStartInfo {
            FileName=Path.Combine(Folder, "bin/monika-win.exe"), Arguments="--check-only",
            UseShellExecute=false, RedirectStandardInput=true, CreateNoWindow=true
        };
        using (var helper = System.Diagnostics.Process.Start(start)) {
            helper.StandardInput.Write(exclusions);
            helper.StandardInput.Close();
            if (!helper.WaitForExit(7000)) { helper.Kill(); throw new Exception("privacy check timeout"); }
            return helper.ExitCode;
        }
    }
    void Fail(Exception e) {
        Fatal(e);
        Application.Current.Shutdown(1);
    }
    static async Task Until(Func<bool> check, string name) {
        for (int i=0; i<100; ++i) {
            if (check()) return;
            await Task.Delay(100);
        }
        throw new Exception("Timeout: " + name);
    }
    static void Shot(Window window, string name) {
        window.UpdateLayout();
        var target = new RenderTargetBitmap((int)window.Width, (int)window.Height, 96, 96, PixelFormats.Pbgra32);
        target.Render((Visual)window.Content);
        SaveImage(target,name);
    }
    static void SaveImage(BitmapSource target, string name) {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using (var file = File.Create(Path.Combine(Verification, name + ".png"))) encoder.Save(file);
    }
    void CheckRig() {
        if(P<Image>("Portrait").Source!=puppet.image || !motion.IsEnabled)
            throw new Exception("missing dynamic portrait");
        var m=new Motion();
        var start=m.Project(565,620,3);
        m.Step(.05,1,-1,"neutral",1,0);
        if(m.GazeX<.5 || m.Project(565,620,3).X-start.X>30) throw new Exception("eye lead");
        var early=m.Project(385,1270,4);
        for(int i=0;i<9;i++) m.Step(.033,1,-1,"neutral",1,0);
        var turned=m.Project(565,620,3);
        if(turned.X-start.X<45 || turned.Y>=start.Y || Math.Abs(m.Project(385,1270,4).X-early.X)<4)
            throw new Exception("face rotation / braid");
        for(int i=0;i<18;i++) m.Step(.033,-1,1,"shy",1,.9);
        if(m.GazeX>=0 || m.Blush<.9 || m.Mouth<.8 || m.Project(565,620,3).X>=start.X)
            throw new Exception("gaze / blush / lip sync");
        bool blink=false;
        for(int i=0;i<85;i++) {m.Step(.033,0,0,"neutral",1,0);blink|=m.Open<.05;}
        if(!blink || m.Open<.98 || m.Blush>.01 || m.Mouth>.01) throw new Exception("blink / fade");
        var menu=P<Canvas>("Figure").ContextMenu;
        if(menu==null || menu.Items.Count!=10) throw new Exception("expression menu");
        var gaze=(MenuItem)menu.Items[8];
        var zoom=(MenuItem)menu.Items[9];
        foreach(bool on in new[]{true,false}) {
            gaze.IsChecked=!on;
            gaze.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            zoom.IsChecked=on;
            zoom.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if(follow==on || (pet.Height>400)!=on) throw new Exception("gaze / zoom menu");
            if(on) Shot(pet,"large");
        }
        ((MenuItem)menu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if(emotion!="shy") throw new Exception("expression menu selection");
        motion.Stop();
        foreach(string key in Expressions.Keys) {
            Pose(key,1);
            for(int i=0;i<20;i++) puppet.pose.Step(.031,0,0,emotion,intensity,0);
            puppet.Render();
            Shot(pet,key);
            SaveImage(puppet.image,key+"-rig");
        }
        for(int side=-1;side<=1;side+=2) {
            for(int i=0;i<24;i++) puppet.pose.Step(.03,side,-side,"neutral",1,0);
            puppet.Render();
            SaveImage(puppet.image,side<0?"left":"right");
        }
        motion.Start();
    }
    async void RunChecks() {
        try {
            Directory.CreateDirectory(Verification);
            if (!tray.Visible) throw new Exception("tray");
            visibilityItem.PerformClick();
            if (pet.IsVisible) throw new Exception("hide");
            visibilityItem.PerformClick();
            OpenChat();
            await Task.Delay(300);
            if (!chat.IsVisible || !pet.IsVisible || !pet.Topmost || !pet.AllowsTransparency) throw new Exception("window flags");
            int policy = await Task.Run(() => ScreenCheck(""));
            int blocked = await Task.Run(() => ScreenCheck(".exe"));
            if (blocked != 3) throw new Exception("privacy check: " + policy + " / " + blocked);
            Shot(chat, "welcome");
            P<Border>("Hint").Visibility = Visibility.Collapsed;
            if (HasModel) {
                await Until(() => puppet!=null,"Live2D model");
                CheckRig();
            } else {
                foreach(string key in Expressions.Keys) {
                    Pose(key,1);
                    if(P<Image>("Portrait").Source==null &&
                        (!P<Border>("TextPet").IsVisible || P<TextBlock>("Expression").Text!=Expressions[key]))
                        throw new Exception("missing text expression " + key);
                    Shot(pet,key);
                }
            }
            C<TextBox>("Input").Text = "今天好累";
            Submit();
            await Until(() => !busy && summary.Contains("今天好累"), "conversation");
            if (emotion != "worried") throw new Exception("emotion");
            Shot(chat, "chat");
            await Until(() => testWav != null, "TTS");
            if (testWav.Length < 1000 || testWav[0] != 'R') throw new Exception("audio");
            var mouth=Motion.Envelope(testWav);
            if(mouth==null || !Array.Exists(mouth,x=>x>.2)) throw new Exception("TTS envelope");
            using (var buffer = new MemoryStream(testWav))
            using (var audio = new System.Media.SoundPlayer(buffer)) audio.Load();
            Edit(true);
            Shot(chat, "settings");
            Send("save", "称呼：小林");
            await Until(() => summary == "称呼：小林", "save");
            Send("clear");
            await Until(() => summary == "", "clear");
            Send("watch", true);
            await Until(() => C<TextBlock>("NoticeText").Text.Contains("VISION"), "unconfigured vision");
            File.WriteAllText(Path.Combine(Verification, "result.txt"),
                (HasModel ? "PASS: Live2D, gaze, turn, hair, blink, " : "PASS: no model, ") +
                "seven poses, speech envelope, desktop, tray, chat, memory, privacy deny, TTS " + testWav.Length +
                " bytes. Window check without custom exclusions: " + policy, Utf8);
            Application.Current.Shutdown();
        } catch (Exception e) { Fail(e); }
    }
}
