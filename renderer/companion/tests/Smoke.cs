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
    static void CheckVowels() {
        byte[] sample;
        using(var buffer=new MemoryStream())
        using(var wav=new BinaryWriter(buffer)) {
            wav.Write("RIFF".ToCharArray()); wav.Write(16050); wav.Write("WAVEfmt ".ToCharArray());
            wav.Write(16); wav.Write((short)1); wav.Write((short)1); wav.Write(48000); wav.Write(96000);
            wav.Write((short)2); wav.Write((short)16);
            wav.Write("data".ToCharArray()); wav.Write(16000); wav.Write(new byte[16000]);
            wav.Write("vowl".ToCharArray()); wav.Write(5); wav.Write("aiueo\0".ToCharArray());
            sample=buffer.ToArray();
        }
        string vowels;
        var levels=Motion.Envelope(sample,out vowels);
        if(levels==null || vowels!="aiueo") throw new Exception("vowel timing");
        var m=new Motion();
        double[] heights=new double[5];
        for(int i=0;i<5;i++) {
            for(int j=0;j<6;j++) m.Step(.033,0,0,"neutral",0,1,vowels[i]);
            heights[i]=m.Mouth;
            if((m.Round>.9)!=(i==2 || i==4)) throw new Exception("rounded lips");
        }
        if(!(heights[0]>heights[4] && heights[4]>heights[3] && heights[3]>heights[2] && heights[2]>heights[1]))
            throw new Exception("vowel aperture");
        sample[sample.Length-10]=255;
        if(Motion.Envelope(sample,out vowels)==null || vowels!="") throw new Exception("bad timing fallback");
    }

    static void CheckPerspective(Motion m) {
        double left=(m.Project(507,620,8)-m.Project(417,620,8)).Length/90;
        double right=(m.Project(705,620,9)-m.Project(625,620,9)).Length/80;
        double near=m.Yaw>0?left:right, far=m.Yaw>0?right:left;
        // The far eye foreshortens continuously. The near eye must not stretch.
        double turn=Math.Abs(m.Yaw);
        if(Math.Abs(near-1)>.045 || Math.Abs(far-(1-.13*turn*(1+turn)))>.04)
            throw new Exception("eye perspective during turn");
        var a=m.Project(471,620,8);
        var b=m.Project(662,620,9);
        if(Math.Abs(a.Y-b.Y)>5 || Math.Abs((a.X+b.X)/2-m.Project(565,854-18*m.Breath,3).X)>15)
            throw new Exception("eye line / chin drift");
    }

    static void CheckHeadTurn() {
        var look=Motion.LookDirection(1700,-384);
        if(look.Length>1 || look.X<.9 || Math.Abs(look.Y/look.X+.3)>.001)
            throw new Exception("distant gaze direction");

        // Stress the full rig range even though the mouse now stays inside an ellipse.
        var m=new Motion();
        foreach(var target in new[]{new Vector(-1,-1),new Vector(-1,1),new Vector(1,-1),
                                    new Vector(1,1),new Vector(-1,0),new Vector(1,0),
                                    new Vector(0,1),new Vector(0,-1),new Vector(0,0)}) {
            for(int i=0;i<30;i++) {
                m.Step(1.0/30,target.X,target.Y,"neutral",1,0);
                CheckPerspective(m);
            }
            // Keep visible parallax between the nose and the outer hair.
            double parallax=m.Project(576,707,3).X-m.Project(239,618,3).X-337;
            if(target.X!=0 && parallax*target.X<92) throw new Exception("flat head turn");
        }
        if(Math.Abs(m.Project(565,620,3).X-565)>4) throw new Exception("head return");

        // Equal slider steps must advance smoothly across both sides of center.
        for(int pitch=-1;pitch<=1;pitch++) {
            m=new Motion { Preview=new double[9] };
            m.Preview[1]=pitch;
            double nose=0,chin=0;
            for(int i=-40;i<=40;i++) {
                m.Preview[0]=i/40.0;
                for(int j=0;j<40;j++) m.Step(1.0/30,0,0,"neutral",0,0);
                // Compare the same atlas landmarks at the same breathing phase.
                m.Breath=0;
                CheckPerspective(m);
                double n=m.Project(576,707,3).X, c=m.Project(565,854,3).X;
                if(i>-40 && (n-nose<1.5 || n-nose>4 || c-chin<1 || c-chin>3))
                    throw new Exception("discontinuous head sweep");
                nose=n; chin=c;
            }
        }
    }

    static void CheckAxes() {
        for(int axis=0;axis<9;axis++) {
            var m=new Motion { Preview=new double[9] };
            int layer=axis<3?3:1, y=axis<3?515:axis<6?1020:1360;
            var rest=m.Project(650,y,layer);
            m.Preview[axis]=1;
            for(int i=0;i<45;i++) m.Step(.033,0,0,"neutral",0,0);
            if((m.Project(650,y,layer)-rest).Length<4)
                throw new Exception("inactive axis "+axis);
            if(axis<6 && (m.Project(600,1450,1)-new Point(600,1450)).Length>.1)
                throw new Exception("lower body moved with upper joint");
        }
        var quiet=new Motion();
        var talking=new Motion();
        for(int i=0;i<12;i++) {
            quiet.Step(.033,1,0,"neutral",1,0);
            talking.Step(.033,1,0,"neutral",1,.9,'a');
        }
        if(talking.GazeX>=quiet.GazeX-.2 || talking.Project(559,1040,2).Y<=quiet.Project(559,1040,2).Y+.3)
            throw new Exception("speech gaze / posture");
    }

    async Task RenderTestFrame() {
        if(!puppet.Pro) { puppet.Render(); return; }
        int before=puppet.NativeFrames;
        awaitingGeometry=true;
        Send("pose",puppet.pose.Parameters(true));
        await Until(()=>puppet!=null && puppet.Pro && puppet.NativeFrames>before,"Pro frame");
    }

    async Task CheckInteractions(ContextMenu menu) {
        var pose=puppet.pose;
        ((MenuItem)menu.Items[12]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var w=axesWindow;
        if(w==null || !w.IsVisible || ((Image)w.FindName("Model")).Source!=puppet.image)
            throw new Exception("axes preview");
        var directions=(Panel)w.FindName("Directions");
        var sliders=(Panel)w.FindName("Axes");
        for(int i=0;i<9;i++) {
            ((Button)directions.Children[i]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(pose.Preview[0]!=i%3-1 || pose.Preview[1]!=i/3-1) throw new Exception("direction "+i);
            ((Slider)((Panel)sliders.Children[i]).Children[0]).Value=35;
            if(Math.Abs(pose.Preview[i]-.35)>.001) throw new Exception("slider "+i);
        }
        ((Button)w.FindName("Reset")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(Array.Exists(pose.Preview,x=>x!=0)) throw new Exception("reset axes");
        ((Button)directions.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(int i=0;i<26;i++) pose.Step(.033,0,0,"neutral",0,0);
        await RenderTestFrame();
        Shot(w,"axes");
        ((Button)w.FindName("Auto")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(pose.Preview!=null) throw new Exception("auto pose");
        ((Button)directions.Children[4]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        w.Close();
        if(axesWindow!=null || pose.Preview!=null) throw new Exception("preview stuck");
        for(int i=0;i<60;i++) pose.Step(.033,0,0,"neutral",1,0);
        await RenderTestFrame();
        if(puppet.Contact(.5,.24)!=1 || puppet.Contact(.41,.43)!=2 || puppet.Contact(.62,.43)!=3 ||
           puppet.Contact(.5,.91)!=0) throw new Exception("contact zones");
        for(int part=1;part<=6;part++) {
            pose.Hold(part);
            pose.Drag(95,-65);
            for(int i=0;i<72;i++) pose.Step(.033,0,0,"neutral",1,0);
            if(part==1 && (pose.Pat<.95 || pose.Open>.05)) throw new Exception("hold pat");
            if((part==2 || part==3) && (pose.Cheek<.95 || pose.Lid(part+6)>.01))
                throw new Exception("cheek side");
            if(part>=4 && Math.Abs(pose.Hair(part))<.5) throw new Exception("hair drag "+part);
            await RenderTestFrame();
            SaveImage(puppet.image,"contact"+part);
            pose.Release();
            for(int i=0;i<60;i++) pose.Step(.033,0,0,"neutral",1,0);
            if(pose.Pat>0 || pose.Cheek>0 || Math.Abs(pose.Hair(part))>.2)
                throw new Exception("release "+part);
        }
    }

    async Task CheckRig() {
        CheckHeadTurn();
        CheckAxes();
        if(P<Image>("Portrait").Source!=puppet.image || !motion.IsEnabled)
            throw new Exception("missing dynamic portrait");
        motion.Stop();
        await Until(()=>!awaitingGeometry,"last pose");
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
        if(menu==null || menu.Items.Count!=14) throw new Exception("expression menu");
        await CheckInteractions(menu);
        var brush=new Motion();
        brush.Brush(4,1);
        brush.Step(.1,0,0,"neutral",0,0);
        if(brush.Hair(4)<.4 || Math.Abs(brush.Hair(5))>.05) throw new Exception("independent braid");
        for(int i=0;i<60;i++) brush.Step(.033,0,0,"neutral",0,0);
        if(Math.Abs(brush.Hair(4))>.1) throw new Exception("braid settling");
        for(int i=0;i<60;i++) puppet.pose.Step(.033,0,0,"neutral",0,0);
        await RenderTestFrame();
        if(puppet.HairAt(.5,.5)!=0 || puppet.HairAt(-.1,1)!=0 ||
           puppet.HairAt(382.0/1100,1080.0/1600)!=4 || puppet.HairAt(720.0/1100,1080.0/1600)!=5)
            throw new Exception("hair hit map");
        puppet.BrushAcross(new Point(.2,.675),new Point(.8,.675));
        puppet.pose.Step(.1,0,0,"neutral",0,0);
        if(puppet.pose.Hair(4)<.35 || puppet.pose.Hair(5)<.35) throw new Exception("fast brush");
        ((MenuItem)menu.Items[10]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        double low=0,high=0;
        for(int i=0;i<66;i++) {
            puppet.pose.Step(1.0/30,0,0,"neutral",0,0);
            low=Math.Min(low,puppet.pose.GazeX);
            high=Math.Max(high,puppet.pose.GazeX);
        }
        if(low>-.5 || high<.5 || Math.Abs(puppet.pose.GazeX)>.01) throw new Exception("shake / return");
        var pose=puppet.pose;
        ((MenuItem)menu.Items[11]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        for(int i=0;i<6;i++) pose.Step(1.0/30,0,0,"neutral",0,0);
        double before=pose.Project(559,620,3).Y;
        if(pose.GazeY>-.08) throw new Exception("greeting eye lead");
        pose.Greet();
        for(int i=0;i<16;i++) pose.Step(1.0/30,0,0,"neutral",0,0);
        double dipped=pose.Project(559,620,3).Y;
        if(dipped<before+16 || pose.Happy<.25) throw new Exception("greeting nod");
        await RenderTestFrame();
        SaveImage(puppet.image,"greet");
        for(int i=0;i<58;i++) pose.Step(.033,0,0,"neutral",0,0);
        if(pose.Happy>.03 || pose.Project(559,620,3).Y>dipped-15) throw new Exception("greeting return");
        pose.Listening=true;
        for(int i=0;i<25;i++) pose.Step(.033,0,0,"neutral",0,0);
        if(pose.Project(669,620,3).Y-pose.Project(449,620,3).Y<9) throw new Exception("listening tilt");
        pose.Listening=false;
        for(int i=0;i<30;i++) pose.Step(.033,0,0,"neutral",0,0);
        await RenderTestFrame();
        puppet.Touch(.5,.24);
        for(int i=0;i<13;i++) pose.Step(.033,0,0,"neutral",0,0);
        if(pose.Pat<.9 || pose.Open>.1) throw new Exception("pat");
        for(int i=0;i<60;i++) pose.Step(.033,0,0,"neutral",0,0);
        puppet.Touch(.41,.43);
        for(int i=0;i<12;i++) pose.Step(.033,0,0,"neutral",0,0);
        if(pose.Blush<.7 || pose.GazeX>-.1) throw new Exception("cheek");
        for(int i=0;i<60;i++) pose.Step(.033,0,0,"neutral",0,0);
        if(pose.Blush>.01 || pose.Cheek!=0) throw new Exception("touch return");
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
        foreach(string key in Expressions.Keys) {
            Pose(key,1);
            for(int i=0;i<20;i++) puppet.pose.Step(.031,0,0,emotion,intensity,0);
            await RenderTestFrame();
            Shot(pet,key);
            SaveImage(puppet.image,key+"-rig");
        }
        for(int side=-1;side<=1;side+=2) {
            for(int i=0;i<24;i++) puppet.pose.Step(.03,side,-side,"neutral",1,0);
            await RenderTestFrame();
            SaveImage(puppet.image,side<0?"left":"right");
        }
        if(puppet.Pro) {
            for(int i=0;i<18;i++) pose.Step(.033,0,0,"neutral",0,.95,'a');
            await RenderTestFrame();
            SaveImage(puppet.image,"pro-talk");
            pose.CloseMouth();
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
        Shot(center,"memory");
        S<ComboBox>("MemoryFilter").SelectedIndex=2;
        if(filtered.Count!=1) throw new Exception("event filter");
        S<ComboBox>("MemoryFilter").SelectedIndex=0;
        S<TextBox>("SearchMemory").Text="咖啡";
        if(filtered.Count!=1) throw new Exception("search profile");
        S<ListBox>("MemoryList").SelectedIndex=0;
        if(S<TextBox>("EntryText").Text!="我不喝咖啡") throw new Exception("edit profile");
        Shot(center,"edit-memory");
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
        Shot(center,"company-paused");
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
        if(puppet!=null) puppet.pose.Step(.1,0,0,"neutral",0,1,'o');
        Interrupt();
        await Task.Yield();
        if(vowels!="" || (puppet!=null && puppet.pose.Mouth!=0)) throw new Exception("lip reset");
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
        S<TextBox>("QUIET_START").Text=S<TextBox>("QUIET_END").Text="00:00";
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
            string track;
            var envelope=Motion.Envelope(testWav,out track);
            if(track.IndexOfAny("aiueo".ToCharArray())<0 || Math.Abs(track.Length-envelope.Length)>2)
                throw new Exception("missing Japanese vowel track "+round);
            int onset=Array.FindIndex(envelope,x=>x>.05);
            long ready=clock.ElapsedMilliseconds;
            if(onset<0) throw new Exception("silent audio");
            if(round==0) firstSize=testWav.Length;
            if(round==10 && testWav.Length!=firstSize) throw new Exception("stale audio after interrupt");
            round++;
            timings.AppendLine(round+","+(ready-start)+","+(ready-testJapaneseAt)+","+(onset*1000/30));
        }
        File.WriteAllText(Path.Combine(Verification,"japanese-latency.csv"),timings.ToString(),Utf8);
        await Until(()=>player==null,"Japanese queue");
        testWav=null;
        long due=(DateTime.UtcNow.Ticks-621355968000000000L)/10000+2000;
        RequestAssistant(new {op="create",kind="alarm",title="日语提醒自测",due});
        await Until(()=>reminder.IsVisible && testWav!=null,"Japanese reminder");
        if(BitConverter.ToInt32(testWav,24)!=32000 || !Array.Exists(Motion.Envelope(testWav),x=>x>.05))
            throw new Exception("Japanese reminder voice");
        Act("ack",PendingItem());
        await Until(()=>!writing && !reminder.IsVisible,"acknowledge Japanese reminder");
    }
    void CheckChatGrouping() {
        var hello=new System.Collections.Generic.Dictionary<string,object> {
            {"greeting",true},{"speech","要不要休息一下？"},{"speech_ja","少し休みませんか？"} };
        History(new object[]{hello,hello,hello},"");
        var thread=C<StackPanel>("Thread");
        var group=(StackPanel)thread.Children[1];
        var previous=(StackPanel)group.Children[1];
        if(thread.Children.Count!=3 || previous.Children.Count!=2 || previous.Visibility!=Visibility.Collapsed)
            throw new Exception("greeting group");
        ((Button)group.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(previous.Visibility!=Visibility.Visible) throw new Exception("greeting expand");
        ((Button)group.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BindKeys("F24","F23");
        Shot(chat,"chat-group");
        foreach(string id in new[]{"Stop","Watch","Mute","Mic","Send"}) {
            Button b=C<Button>(id);
            if(!b.IsVisible || b.ActualWidth+b.Margin.Left+b.Margin.Right+1<b.DesiredSize.Width ||
               b.TranslatePoint(new Point(b.ActualWidth,0),chat).X>chat.Width-8)
                throw new Exception("chat toolbar "+id);
        }
        BindKeys("F8","F9");
        History(new object[0],"");
    }
    async Task CheckAssistant() {
        C<Button>("Assistant").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>assistant.IsVisible && week.Length==7,"assistant startup");
        Shot(center,"assistant-empty");
        C<TextBox>("Input").Text="添加待办复习高数";
        Submit();
        Send("send","添加待办复习高数");
        await Until(()=>!busy && items.Length==1,"create local task");
        EditItem(items[0]);
        A<TextBox>("Subject").Text="复习高数 · 线性代数";
        A<CheckBox>("Priority").IsChecked=true;
        Hub<RadioButton>("SettingsTab").IsChecked=true;
        if(!settings.IsVisible || assistant.IsVisible || A<StackPanel>("New").IsVisible) throw new Exception("settings tab");
        string oldKey=S<TextBox>("STOP_KEY").Text;
        S<TextBox>("STOP_KEY").Text="F15";
        Hub<RadioButton>("AssistantTab").IsChecked=true;
        if(!assistant.IsVisible || settings.IsVisible || !A<Border>("Editor").IsVisible || !A<TextBox>("Subject").Text.Contains("线性"))
            throw new Exception("lost task draft");
        Hub<RadioButton>("SettingsTab").IsChecked=true;
        if(S<TextBox>("STOP_KEY").Text!="F15") throw new Exception("lost settings draft");
        S<TextBox>("STOP_KEY").Text=oldKey;
        Hub<RadioButton>("AssistantTab").IsChecked=true;
        Shot(center,"assistant-editor");
        SaveItem(); SaveItem();
        await Until(()=>!writing && editing==null && Field(items[0],"priority")=="1","edit task");
        C<TextBox>("Input").Text="一分钟后提醒我喝水";
        long start=clock.ElapsedMilliseconds;
        Submit();
        await Until(()=>!busy && items.Length==2,"create reminder");
        Shot(chat,"assistant-receipt");
        Shot(center,"assistant");
        C<TextBox>("Input").Text="等会提醒我";
        Submit();
        await Until(()=>!busy && items.Length==2,"draft not persisted");
        var draft=C<StackPanel>("Thread").Children;
        ((Button)((StackPanel)draft[draft.Count-1]).Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(editing==null || Field(editing,"kind")!="alarm") throw new Exception("draft editor");
        A<Button>("Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        A<ListBox>("Nav").SelectedIndex=1;
        Shot(center,"assistant-tasks");
        if(!A<Button>("AddTask").IsVisible || A<Button>("AddAlarm").IsVisible) throw new Exception("task actions");
        var filter=A<DatePicker>("FilterDate");
        filter.IsDropDownOpen=true;
        await Task.Delay(90);
        if(!filter.IsDropDownOpen) throw new Exception("date picker");
        filter.IsDropDownOpen=false;
        filter.SelectedDate=DateTime.Today;
        A<ComboBox>("Importance").IsDropDownOpen=true;
        await Task.Delay(90);
        if(!A<ComboBox>("Importance").IsDropDownOpen) throw new Exception("importance options");
        A<ComboBox>("Importance").IsDropDownOpen=false;
        A<ComboBox>("Importance").SelectedIndex=1;
        A<Button>("ResetFilters").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(filter.SelectedDate!=null || A<ComboBox>("Importance").SelectedIndex!=0) throw new Exception("reset filters");
        A<ListBox>("Nav").SelectedIndex=2;
        Shot(center,"assistant-alarms");
        if(A<Button>("AddTask").IsVisible || !A<Button>("AddAlarm").IsVisible) throw new Exception("alarm actions");
        Hub<Button>("ReturnChat").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!chat.IsVisible || center.IsVisible) throw new Exception("back to chat");
        OpenAssistant();
        A<ListBox>("Nav").SelectedIndex=3;
        A<ComboBox>("Link").SelectedIndex=1;
        A<Button>("Toggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>inFocus && !writing && Field(focus,"title").Contains("高数"),"start linked focus");
        Shot(center,"assistant-focus");
        CloseCenter();
        if(CanGreet()) throw new Exception("greeting in focus");
        Act("pause");
        await Until(()=>!writing && !inFocus && focus!=null,"pause");
        Act("resume");
        await Until(()=>inFocus && !writing,"resume");
        Act("finish");
        await Until(()=>!writing && finished!=null && reminder.IsVisible,"finish prompt");
        if(LinkedTask()==null) throw new Exception("completed without asking");
        R<Button>("Ack").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>!writing && !reminder.IsVisible && Field(week[0],"count")=="1","confirm completion");
        OpenAssistant();
        A<ListBox>("Nav").SelectedIndex=4;
        Shot(center,"assistant-week");
        CloseCenter();
        muted=true;
        if(Environment.GetEnvironmentVariable("MONIKA_TEST_MINUTE")=="1") {
            while(clock.ElapsedMilliseconds-start<65000 && !reminder.IsVisible) await Task.Delay(100);
            if(!reminder.IsVisible || clock.ElapsedMilliseconds-start<59900) throw new Exception("minute timing");
        } else {
            long due=(DateTime.UtcNow.Ticks-621355968000000000L)/10000+2000;
            RequestAssistant(new {op="create",kind="alarm",title="喝水",due});
            await Until(()=>reminder.IsVisible,"due reminder");
        }
        if(reminderVoice || PendingItem()==null) throw new Exception("muted reminder");
        bool oldQuiet=manualQuiet;
        string oldState=companyState;
        manualQuiet=false; companyState="陪伴中"; muted=false;
        if(!CanReadReminder()) throw new Exception("idle reminder");
        manualQuiet=true;
        if(CanReadReminder()) throw new Exception("quiet reminder");
        manualQuiet=false; inFocus=true;
        if(CanReadReminder()) throw new Exception("focus reminder");
        inFocus=false; busy=true;
        if(CanReadReminder()) throw new Exception("busy reminder");
        busy=false;
        using(var playing=new System.Media.SoundPlayer()) {
            player=playing;
            if(CanReadReminder()) throw new Exception("overlapping reminder");
            player=null;
        }
        reminderVoice=true;
        Interrupt();
        if(reminderVoice || !reminder.IsVisible) throw new Exception("reminder interrupt");
        muted=true; manualQuiet=oldQuiet; companyState=oldState;
        Shot(reminder,"assistant-due");
        sessionLocked=true; AssistantAvailability();
        if(reminder.IsVisible) throw new Exception("lock screen");
        sessionLocked=false; AssistantAvailability();
        await Until(()=>reminder.IsVisible,"unlock reminder");
        R<Button>("Later").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>!writing && PendingItem()==null && !reminder.IsVisible,"snooze");
        muted=false;
        Interrupt();
    }
    async Task CheckSettings() {
        Edit(true);
        await Task.Delay(200);
        if(!settings.IsVisible) throw new Exception("settings");
        if(S<CheckBox>("AUTO_TRANSLATE_JA").IsChecked!=true) throw new Exception("translation setting");
        for(int i=0;i<pages.Length;i++) {
            S<ListBox>("Categories").SelectedIndex=i;
            Shot(center,i==0?"settings":"settings-"+i);
        }
        S<ListBox>("Categories").SelectedIndex=2;
        S<ComboBox>("TTS_PROVIDER").SelectedValue="monika";
        if(S<StackPanel>("JapaneseVoice").Visibility!=Visibility.Visible || S<StackPanel>("TtsDetails").IsVisible)
            throw new Exception("Japanese voice options: "+S<ComboBox>("TTS_PROVIDER").SelectedValue+" "+S<StackPanel>("JapaneseVoice").Visibility+" "+S<StackPanel>("TtsDetails").Visibility);
        Shot(center,"voice-ja");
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
        await Until(()=>items.Length==0 && week.Length==0 && !reminder.IsVisible,"private assistant");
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
        await Until(()=>items.Length>=2 && week.Length==7,"restore assistant");
        if(entries.Length!=2 || !Json.Serialize(entries).Contains("面试")) throw new Exception("normal memory");
        S<ListBox>("Categories").SelectedIndex=4;
        ClickSetting("ClearHistory"); ClickSetting("ClearHistory");
        await Until(()=>S<TextBlock>("Feedback").Text.Contains("已清空最近对话"),"clear history");
        if(items.Length<2) throw new Exception("lost tasks after clearing chat");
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
            CheckVowels();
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
            CheckChatGrouping();
            P<Border>("Hint").Visibility = Visibility.Collapsed;
            if (HasModel) {
                await Until(() => puppet!=null,"Live2D model");
                if(puppet.Native) {
                    puppet.pose.Preview=new double[]{1,-1,0,0,0,0,0,0,0};
                    int start=puppet.NativeFrames;
                    await Until(()=>puppet.NativeFrames>=start+23,"native poses");
                    SaveImage(puppet.image,"native");
                    puppet.pose.Preview=null;
                    await Until(()=>puppet.NativeFrames>=start+56,"native return");
                }
                await CheckRig();
                if(modelItem!=null && puppet.Pro) {
                    modelItem.PerformClick();
                    await Until(()=>puppet!=null && !puppet.Pro && puppet.NativeFrames>=3,"return to original rig");
                    SaveImage(puppet.image,"original-backup");
                    modelItem.PerformClick();
                    await Until(()=>puppet!=null && puppet.Pro && puppet.NativeFrames>=3,"restore Pro");
                }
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
            await CheckAssistant();
            await CheckSettings();
            Send("watch","once");
            await Until(() => C<TextBlock>("NoticeText").Text.Contains("VISION"), "unconfigured vision");
            Banner("");
            Send("watch",true);
            await Until(() => C<TextBlock>("NoticeText").Text.Contains("VISION"), "unconfigured continuous vision");
            File.WriteAllText(Path.Combine(Verification, "result.txt"),
                (HasModel ? "PASS: Live2D " + (puppet.Pro?"Pro R08":"Classic") + ", 9 axes, pose grid, preview, speech motion, gaze, turn, hair, fast brush, shake, nod, listening, hold, drag, release, blink, " : "PASS: no model, ") + "vowels, lip reset, " +
                "assistant, reminder, linked focus, snooze, lock, settings, quiet hours, tray pause, proactive bubble, private mode, restore, interrupt, seven poses, emotion fade, context switch, mute, bond reset, speech envelope, voice queue, desktop, tray, chat, SQLite memory CRUD, search, clear, privacy deny, TTS " + testWav.Length +
                " bytes. Window check without custom exclusions: " + policy, Utf8);
            Application.Current.Shutdown();
        } catch (Exception e) { Fail(e); }
    }
}
