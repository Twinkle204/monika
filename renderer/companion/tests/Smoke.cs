using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

partial class Desktop {
    byte[] testWav;
    long testJapaneseAt;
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
    void ClickSetting(string id) {
        S<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    async Task CheckMemory() {
        S<ListBox>("Categories").SelectedIndex=4;
        C<TextBox>("Input").Text="以后叫我小林吧，我不喝咖啡";
        Submit();
        await Until(()=>!busy && entries.Length==2 && filtered.Count==2,"automatically captured profile");
        {
            int count=entries.Length;
            ClickSetting("NewMemory");
            S<ComboBox>("EntryKind").SelectedValue="event";
            S<TextBox>("EntryText").Text="周五有一场重要的面试";
            ClickSetting("Save");
            await Until(()=>entries.Length==count+1 && editingId==0,"add memory");
        }
        await Task.Delay(120);
        Shot(settings,"memory");
        S<ComboBox>("MemoryFilter").SelectedIndex=2;
        if(filtered.Count!=1) throw new Exception("event filter");
        S<ComboBox>("MemoryFilter").SelectedIndex=0;
        S<TextBox>("SearchMemory").Text="咖啡";
        if(filtered.Count!=1) throw new Exception("search profile");
        S<ListBox>("MemoryList").SelectedIndex=0;
        if(S<TextBox>("EntryText").Text!="我不喝咖啡") throw new Exception("edit profile");
        Shot(settings,"edit-memory");
        S<TextBox>("EntryText").Text="我喜欢红茶";
        ClickSetting("Save");
        await Until(()=>editingId==0,"save profile");
        S<TextBox>("SearchMemory").Text="红茶";
        if(filtered.Count!=1) throw new Exception("saved profile");
        S<ListBox>("MemoryList").SelectedIndex=0;
        ClickSetting("RemoveMemory");
        if(confirmAction!="remove") throw new Exception("confirm deletion");
        ClickSetting("RemoveMemory");
        await Until(()=>entries.Length==2,"remove profile");
    }
    async Task CheckCompany() {
        S<ListBox>("Categories").SelectedIndex=5;
        if(S<TextBox>("PROACTIVE_MINUTES").Text!="30" || S<TextBox>("PROACTIVE_DAILY_LIMIT").Text!="8" ||
            S<CheckBox>("PROACTIVE_ENABLED").IsChecked!=true || S<CheckBox>("PROACTIVE_VOICE").IsChecked!=true)
            throw new Exception("company defaults");
        ClickSetting("PreviewGreeting");
        if(P<Border>("Hint").Visibility!=Visibility.Visible || greetingVoice || greetingShown ||
            !S<TextBlock>("CompanyState").Text.Contains("0 / 8")) throw new Exception("local preview");
        S<TextBox>("QUIET_START").Text="26:00";
        ApplySettings();
        await Until(()=>!saving,"company time validation");
        if(!S<TextBlock>("Feedback").Text.Contains("24 小时制")) throw new Exception("invalid quiet time");
        S<TextBox>("QUIET_START").Text=S<TextBox>("QUIET_END").Text="00:00";
        S<CheckBox>("PROACTIVE_VOICE").IsChecked=false;
        ApplySettings();
        await Until(()=>!saving && (string)fields["PROACTIVE_VOICE"]=="false","company preferences");
        ClickSetting("PauseCompany");
        await Until(()=>manualQuiet && quietItem.Checked && companyState=="免打扰","pause via settings");
        Shot(settings,"company-paused");
        quietItem.PerformClick();
        await Until(()=>!manualQuiet && companyState=="陪伴中","resume via tray");
        Edit(false);
        chat.Hide();
        Send("pulse",CanGreet());
        await Until(()=>greetingShown && companyState=="等你回应","greeting bubble");
        if(!P<TextBlock>("HintText").Text.Contains("\n")) throw new Exception("bilingual greeting");
        if(chat.IsVisible || P<Border>("Hint").Visibility!=Visibility.Visible || greetingVoice) throw new Exception("unexpected focus or voice");
        Shot(pet,"greeting");
        Interrupt();
        await Until(()=>!greetingShown && companyState=="陪伴中","interrupt greeting");
        OpenChat();
        Edit(true);
    }
    async Task CheckEmotion() {
        S<ListBox>("Categories").SelectedIndex=6;
        if((string)S<ComboBox>("EMOTION_DURATION").SelectedValue!="natural" ||
            S<CheckBox>("EMOTION_VOICE").IsChecked!=true || S<CheckBox>("EMOTION_ONLINE").IsChecked!=false ||
            S<TextBlock>("BondStage").Text!="") throw new Exception("emotion defaults");
        S<CheckBox>("SHOW_FAMILIARITY").IsChecked=true;
        S<ComboBox>("EMOTION_DURATION").SelectedValue="short";
        ApplySettings();
        await Until(()=>!saving && S<TextBlock>("BondStage").Text=="初识","familiarity stage");
        C<Button>("Mute").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        C<TextBox>("Input").Text="你今天真可爱";
        Submit();
        await Until(()=>!busy && emotion=="shy","shy");
        double first=intensity;
        C<TextBox>("Input").Text="嗯，我在听";
        Submit();
        await Until(()=>!busy && emotion=="shy" && intensity<first,"shy continuation");
        if(fadeDuration!=120 || !muted || player!=null) throw new Exception("emotion duration or mute");
        if(puppet==null && P<Image>("Portrait").Source==null && P<TextBlock>("Expression").Text!=Expressions["shy"])
            throw new Exception("text expression continuation");
        C<TextBox>("Input").Text="面试没过，有点难过";
        Submit();
        await Until(()=>!busy && emotion=="sad","comfort");
        Fade(fadeStart+121);
        if(emotion!="neutral" || fadeClock.IsEnabled) throw new Exception("idle fade");
        string beforeReset=Json.Serialize(entries);
        ClickSetting("ResetBond");
        if(confirmAction!="resetBond") throw new Exception("confirm bond reset");
        ClickSetting("ResetBond");
        await Until(()=>S<TextBlock>("Feedback").Text.Contains("已回到初识"),"reset bond");
        if(Json.Serialize(entries)!=beforeReset) throw new Exception("bond reset lost memory");
        C<Button>("Mute").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    async Task CheckVoiceQueue() {
        await Until(()=>player==null,"finish TTS");
        var first=testWav;
        var second=(byte[])first.Clone();
        Receive("idle","synthesizing");
        if(!WaitingVoice) throw new Exception("missing voice status");
        Play(first);
        Play(second);
        if(voiceQueue.Count!=1 || testWav!=first || WaitingVoice) throw new Exception("voice overlap");
        await Until(()=>player==null,"drain voice queue");
        if(testWav!=second || voiceQueue.Count!=0) throw new Exception("missing second audio");
        Play(first);
        Play(second);
        Interrupt();
        await Task.Yield();
        if(testWav!=first || voiceQueue.Count!=0 || player!=null) throw new Exception("voice after interrupt");
    }
    void CheckTranslation() {
        Receive("question","发芽了吗？");
        Receive("translating","发芽啦。");
        var bubble=pending;
        if(bubble.Text!="发芽啦。" || !activity.Contains("补译")) throw new Exception("translation progress");
        Interrupt();
        if(pending!=null || bubble.Text!="发芽啦。" || activity!="") throw new Exception("cancel translation");
        Receive("notice","日语补译 · 测试");
        Receive("question","喝茶吗");
        Receive("translating","好呀。");
        bubble=pending;
        Receive("reply",new System.Collections.Generic.Dictionary<string,object> {
            {"speech","好呀。"},{"speech_ja","いいですね。"},{"emotion","happy"},{"intensity",.4}
        });
        Receive("idle",true);
        Shot(chat,"translated-reply");
        var shown=new System.Windows.Documents.TextRange(bubble.ContentStart,bubble.ContentEnd).Text;
        if(!shown.Contains("好呀。") || !shown.Contains("いいですね。") || pending!=null ||
           activity!="" || C<TextBlock>("NoticeText").Text!="") throw new Exception("translated reply");
    }
    async Task CheckJapaneseTurns() {
        ApplySettings();
        await Until(()=>!saving && (string)fields["TTS_PROVIDER"]=="monika","save Japanese voice");
        var timings=new System.Text.StringBuilder("round,sendToReadyMs,japaneseToReadyMs,leadingMs\n");
        int round=0, firstSize=0;
        foreach(string line in new[]{"我回来了","成功了","你好","今天好累","你真可爱","嗯","我很伤心","认真一点","好多了","太好了","我回来了"}) {
            if(round==10) {
                testWav=null;
                C<TextBox>("Input").Text="今天好累";
                Submit();
                await Until(()=>!busy,"interrupt before audio");
                if(testWav!=null) throw new Exception("missed interrupt window");
                Interrupt();
            }
            C<TextBox>("Input").Text=line;
            testWav=null;
            testJapaneseAt=0;
            long start=clock.ElapsedMilliseconds;
            Submit();
            while(testWav==null && clock.ElapsedMilliseconds-start<30000) await Task.Delay(10);
            if(testWav==null || busy || testJapaneseAt<start || BitConverter.ToInt32(testWav,24)!=32000)
                throw new Exception("Japanese turn "+round);
            using(var buffer=new MemoryStream(testWav))
            using(var audio=new System.Media.SoundPlayer(buffer)) audio.Load();
            int onset=Array.FindIndex(Motion.Envelope(testWav),x=>x>.05);
            long ready=clock.ElapsedMilliseconds;
            if(onset<0) throw new Exception("silent audio");
            if(round==0) firstSize=testWav.Length;
            if(round==10 && testWav.Length!=firstSize) throw new Exception("stale audio after interrupt");
            round++;
            timings.AppendLine(round+","+(ready-start)+","+(ready-testJapaneseAt)+","+(onset*1000/30));
        }
        File.WriteAllText(Path.Combine(Verification,"japanese-latency.csv"),timings.ToString(),Utf8);
    }
    async Task CheckSettings() {
        Edit(true);
        await Task.Delay(200);
        if(!settings.IsVisible) throw new Exception("settings");
        if(S<CheckBox>("AUTO_TRANSLATE_JA").IsChecked!=true) throw new Exception("translation setting");
        for(int i=0;i<pages.Length;i++) {
            S<ListBox>("Categories").SelectedIndex=i;
            Shot(settings,i==0?"settings":"settings-"+i);
        }
        S<ListBox>("Categories").SelectedIndex=2;
        S<ComboBox>("TTS_PROVIDER").SelectedValue="monika";
        if(S<StackPanel>("JapaneseVoice").Visibility!=Visibility.Visible || S<StackPanel>("TtsDetails").IsVisible)
            throw new Exception("Japanese voice options: "+S<ComboBox>("TTS_PROVIDER").SelectedValue+" "+S<StackPanel>("JapaneseVoice").Visibility+" "+S<StackPanel>("TtsDetails").Visibility);
        Shot(settings,"voice-ja");
        if(Environment.GetEnvironmentVariable("MONIKA_TEST_JA")=="1") {
            foreach(string button in new[]{"PreviewDaily","PreviewBright"}) {
                testWav=null;
                ClickSetting(button);
                for(int i=0;i<1200 && testWav==null;i++) await Task.Delay(100);
                if(testWav==null || BitConverter.ToInt32(testWav,24)!=32000 || !Array.Exists(Motion.Envelope(testWav),x=>x>.2))
                    throw new Exception(button+" playback");
            }
            await CheckJapaneseTurns();
        }
        S<ComboBox>("TTS_PROVIDER").SelectedValue="system";
        await CheckCompany();
        await CheckMemory();
        await CheckEmotion();
        S<ListBox>("Categories").SelectedIndex=1;
        S<Button>("TestConnection").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>S<Button>("TestConnection").IsEnabled && S<TextBlock>("Feedback").Text.Contains("LLM"),"unconfigured connection test");
        S<ListBox>("Categories").SelectedIndex=0;
        S<TextBox>("STOP_KEY").Text="F8";
        ApplySettings();
        await Until(()=>!saving,"settings validation");
        if(!S<TextBlock>("Feedback").Text.Contains("快捷键")) throw new Exception("key validation");
        S<TextBox>("STOP_KEY").Text="F9";
        S<CheckBox>("PRIVATE_MODE").IsChecked=true;
        S<Slider>("PetSize").Value=125;
        S<Slider>("PetOpacity").Value=85;
        S<CheckBox>("Follow").IsChecked=false;
        ApplySettings();
        await Until(()=>!saving && privateMode,"private mode");
        if(S<Button>("ResetBond").IsEnabled || S<TextBlock>("BondStage").Text!="无痕中") throw new Exception("private stage");
        if(entries.Length!=0 || filtered.Count!=0 || S<StackPanel>("MemoryBrowser").Visibility!=Visibility.Collapsed)
            throw new Exception("private memory");
        double oldLeft=pet.Left;
        muted=true;
        if(!StoreView()) throw new Exception("view save");
        muted=false; follow=true; pet.Left+=20; ResizePet(1); pet.Opacity=1;
        RestoreView();
        if(!muted || follow || Math.Abs(pet.Left-oldLeft)>1 || scaleFactor!=1.25 || pet.Opacity!=.85)
            throw new Exception("view restore");
        muted=false;
        S<CheckBox>("PRIVATE_MODE").IsChecked=false;
        S<Slider>("PetSize").Value=100;
        S<Slider>("PetOpacity").Value=100;
        S<CheckBox>("Follow").IsChecked=true;
        ApplySettings();
        await Until(()=>!saving && !privateMode,"normal mode");
        if(entries.Length!=2 || !Json.Serialize(entries).Contains("面试")) throw new Exception("normal memory");
        S<ListBox>("Categories").SelectedIndex=4;
        ClickSetting("ClearHistory"); ClickSetting("ClearHistory");
        await Until(()=>S<TextBlock>("Feedback").Text.Contains("已清空最近对话"),"clear history");
        if(entries.Length!=2) throw new Exception("long term entries lost");
        ClickSetting("Erase"); ClickSetting("Erase");
        await Until(()=>entries.Length==0,"clear database");
        Edit(false);
        busy=true;
        Receive("question","临时测试");
        int id=turnId;
        Interrupt();
        if(busy || !CanStart() || pending!=null || id==turnId) throw new Exception("interrupt");
    }

    async void RunChecks() {
        try {
            Directory.CreateDirectory(Verification);
            if (!tray.Visible) throw new Exception("tray");
            visibilityItem.PerformClick();
            if (pet.IsVisible) throw new Exception("hide");
            visibilityItem.PerformClick();
            OpenChat();
            await Until(()=>chat.IsVisible && pet.IsVisible && pet.Topmost && pet.AllowsTransparency,"window flags");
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
            await Until(() => !busy && pending==null, "conversation");
            if (emotion != "worried") throw new Exception("emotion");
            Shot(chat, "chat");
            await Until(() => testWav != null, "TTS");
            if (testWav.Length < 1000 || testWav[0] != 'R') throw new Exception("audio");
            var mouth=Motion.Envelope(testWav);
            if(mouth==null || !Array.Exists(mouth,x=>x>.2)) throw new Exception("TTS envelope");
            using (var buffer = new MemoryStream(testWav))
            using (var audio = new System.Media.SoundPlayer(buffer)) audio.Load();
            await CheckVoiceQueue();
            CheckTranslation();
            await CheckSettings();
            Send("watch","once");
            await Until(() => C<TextBlock>("NoticeText").Text.Contains("VISION"), "unconfigured vision");
            Banner("");
            Send("watch",true);
            await Until(() => C<TextBlock>("NoticeText").Text.Contains("VISION"), "unconfigured continuous vision");
            File.WriteAllText(Path.Combine(Verification, "result.txt"),
                (HasModel ? "PASS: Live2D, gaze, turn, hair, blink, " : "PASS: no model, ") +
                "settings, quiet hours, tray pause, proactive bubble, private mode, restore, interrupt, seven poses, emotion fade, context switch, mute, bond reset, speech envelope, voice queue, desktop, tray, chat, SQLite memory CRUD, search, clear, privacy deny, TTS " + testWav.Length +
                " bytes. Window check without custom exclusions: " + policy, Utf8);
            Application.Current.Shutdown();
        } catch (Exception e) { Fail(e); }
    }
}
