using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

partial class Desktop {
    static readonly string Folder = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
    static readonly string Root = Path.GetFullPath(Path.Combine(Folder, "../.."));
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength=64000000 };
    static readonly string Verification = Path.Combine(Root, ".tmp", "verification");
    static bool smoke;
    Window pet, chat;
    StreamWriter commands;
    bool closing, watching, local, busy, muted, ready;
    string micIssue = "", activity = "", emotion = "neutral";
    TextBlock pending;
    Map poses = new Map();
    static readonly Dictionary<string,string> Expressions = new Dictionary<string,string> {
        {"neutral","(・ω・)"}, {"happy","(＾▽＾)"}, {"shy","(〃ω〃)"}, {"worried","(・_・;)"},
        {"sad","(；ω；)"}, {"surprised","(°Ｏ°)"}, {"thinking","(・_・)？"}
    };
    static readonly bool HasModel = File.Exists(Path.Combine(Root, "assets/models/Monica/Monica.model3.json")) ||
        File.Exists(Path.Combine(Root,"assets/models/MonicaPro/MonicaPro_transbrow.model3.json"));
    Brush face;
    readonly DispatcherTimer hintTimer = new DispatcherTimer { Interval=TimeSpan.FromSeconds(5) };
    readonly DispatcherTimer motion = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(75) };
    readonly TranslateTransform offset = new TranslateTransform();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly DispatcherTimer fadeClock = new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
    double fadeStart, fadeStrength, fadeDuration;
    Puppet puppet;
    double intensity=.5, lastFrame, lastMove, voiceStart;
    double[] levels;
    string vowels="";
    Point lastPoint;
    bool follow=true, singleView, waitingView;
    int interval;
    bool CanStart() { return ready && !busy && mic==null && !waitingView && !saving; }

    static void Log(string message) {
        try {
            string logDir = Path.Combine(smoke ? Verification : Root, "logs");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(Path.Combine(logDir, "monika.log"),
                DateTimeOffset.Now.ToString("o") + " 界面 " + message + Environment.NewLine, Utf8);
        } catch {}
    }
    static void Fatal(Exception error) {
        Log(error.GetType().Name);
        if (smoke) {
            Directory.CreateDirectory(Verification);
            File.WriteAllText(Path.Combine(Verification, "result.txt"), error.ToString(), Utf8);
        } else MessageBox.Show("启动失败，请检查 Node.js、界面文件和角色原图。\n" + error.GetType().Name, "莫妮卡");
    }

    [STAThread]
    static int Main(string[] args) {
        smoke = Array.IndexOf(args, "--smoke") >= 0;
        bool first;
        using (var single = new Mutex(true, smoke ? "Local\\MonikaSmoke" : "Local\\MonikaDesktop", out first)) {
            if (!first) {
                if (!smoke) MessageBox.Show("莫妮卡已经在运行，可以从系统托盘打开聊天。", "莫妮卡");
                return smoke ? 1 : 0;
            }
            var desktop = new Desktop();
            try {
                var app = new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
                desktop.Start();
                return app.Run();
            } catch (Exception error) { Fatal(error); return 1; }
            finally { desktop.Dispose(); }
        }
    }

    static object LoadView(string name) {
        using (var input = File.OpenRead(Path.Combine(Folder, "ui", name + ".xaml")))
            return XamlReader.Load(input);
    }
    static Window Load(string name) { return (Window)LoadView(name); }
    T C<T>(string id) where T:class { return (T)chat.FindName(id); }
    T P<T>(string id) where T:class { return (T)pet.FindName(id); }
    static Brush Ink(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }
    BitmapImage Picture(string key) {
        string dir = Path.Combine(Root, "character");
        if (!Directory.Exists(dir)) return null;
        string file = Path.Combine(dir, key + ".png");
        if (poses.ContainsKey(key)) {
            var matches = Directory.GetFiles(dir, "* " + ((object[])poses[key])[0] + ".png");
            if (matches.Length != 1) return null;
            file = matches[0];
        }
        if (!File.Exists(file)) return null;
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.UriSource = new Uri(file);
        img.EndInit();
        img.Freeze();
        return img;
    }

    void Start() {
        Application.Current.Resources=(ResourceDictionary)LoadView("Theme");
        pet = Load("Pet");
        chat = Load("Chat");
        var layout = Path.Combine(Folder, "ui/poses.json");
        if (File.Exists(layout)) poses = (Map)Json.DeserializeObject(File.ReadAllText(layout, Utf8));
        var avatar = Picture("neutral");
        face = avatar == null ? Ink("#D9BA77") : new ImageBrush(avatar) {
            Viewbox = new Rect(.19, .12, .65, .52), Stretch=Stretch.UniformToFill
        };
        if (!HasModel && avatar == null) {
            pet.Height = 176;
            P<Canvas>("Figure").Height = 88;
        }
        C<System.Windows.Shapes.Ellipse>("Avatar").Fill = face;
        var area = SystemParameters.WorkArea;
        pet.Left = area.Right - pet.Width - 16;
        pet.Top = area.Bottom - pet.Height - 8;
        chat.Height = Math.Min(chat.Height, area.Height - 16);
        P<Canvas>("Figure").RenderTransform = offset;
        motion.Tick += delegate { Animate(); };
        fadeClock.Tick += delegate { Fade(clock.Elapsed.TotalSeconds); };
        if (SystemParameters.ClientAreaAnimation) motion.Start();
        hintTimer.Tick += delegate { DismissGreeting(); hintTimer.Stop(); P<Border>("Hint").Visibility = Visibility.Collapsed; };
        Pose("neutral", .5);
        figureHeight=P<Canvas>("Figure").Height;
        InitializeCenter();
        Bind();
        pet.Show();
        if(!smoke) RestoreView();
        CreateTray();
        StartServices();
    }

    void StartServices() {
        commands = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush=true };
        new Thread(() => {
            using (var input = new StreamReader(Console.OpenStandardInput(), Utf8)) {
                while (!closing) {
                    string data = input.ReadLine();
                    if (closing) return;
                    pet.Dispatcher.BeginInvoke(new Action(() => {
                        if (closing) return;
                        if (data == null) {
                            if (smoke) Fail(new Exception("Node service exited"));
                            else { Log("本地服务意外退出"); Application.Current.Shutdown(1); }
                            return;
                        }
                        try {
                            if(data.StartsWith("@",StringComparison.Ordinal)) {
                                if(puppet!=null && puppet.Pro) Receive("geometry",data.Substring(1));
                                return;
                            }
                            var line = (Map)Json.DeserializeObject(data);
                            if(line.ContainsKey("id") && Convert.ToInt32(line["id"])!=turnId) return;
                            Receive((string)line["event"], line["value"]);
                        } catch (Exception e) {
                            if (smoke) Fail(e);
                            else { Log(e.GetType().Name); Notice("界面更新失败，请检查本地服务与角色素材。"); }
                        }
                    }));
                    if (data == null) return;
                }
            }
        }) { IsBackground = true }.Start();
    }
    void Send(string action, object value = null) {
        if (closing || commands == null) return;
        try { commands.WriteLine(Json.Serialize(new { action, value, id=turnId })); }
        catch (IOException) {
            if(saving) Saved("服务连接中断，设置未保存。");
            Notice("服务连接中断，请重启莫妮卡。");
        }
    }

    void Receive(string kind, object value) {
        var v = value as Map;
        switch (kind) {
            case "assistant": UpdateAssistant(v); break;
            case "assistantAudio":
                if(reminderVoice && CanReadReminder()) Play(Convert.FromBase64String((string)value));
                break;
            case "company": UpdateCompany(v); break;
            case "greeting": Greet(v); break;
            case "previewAudio":
                if(settings.IsVisible && !muted && !ignoreAudio && (string)S<ComboBox>("TTS_PROVIDER").SelectedValue=="monika") {
                    Feedback("欢迎回来。今天过得怎么样？",false);
                    Play(Convert.FromBase64String((string)value));
                }
                break;
            case "greetingAudio":
                if(CanGreet() && greetingShown && !muted && !ttsOff) {
                    greetingVoice=true;
                    Play(Convert.FromBase64String((string)value));
                }
                break;
            case "greetingVoiceError": Banner((string)value); break;
            case "tested":
                S<Button>("TestConnection").IsEnabled=true;
                if(S<ListBox>("Categories").SelectedIndex==1 && !saving)
                    Feedback((string)value==""?"连接正常，已收到模型回复。":(string)value,(string)value!="");
                break;
            case "model":
                try {
                    UseModel(Json.ConvertToType<Puppet.Model>(value));
                } catch(Exception e) {
                    if(!smoke && v!=null && v.ContainsKey("textures")) SwitchModel(false,false);
                    else StaticPortrait(e);
                }
                break;
            case "geometry":
                if(puppet==null || !puppet.Native || !awaitingGeometry) break;
                awaitingGeometry=false;
                try {
                    if(value==null) throw new InvalidDataException("Cubism");
                    puppet.Render((string)value);
                } catch(Exception) { UseCompatibilityRig(); }
                break;
            case "settingsError":
                Saved((string)value);
                break;
            case "init":
            case "configured":
                bool initial=kind=="init";
                bool changed=privateMode!=(bool)v["private"];
                ready=true;
                fields=(Map)v["fields"];
                privateMode=(bool)v["private"];
                interval=(int)v["interval"];
                local=(bool)v["local"];
                entries=(object[])v["entries"];
                memoryError=(string)v["memoryError"];
                S<TextBlock>("LegacyInfo").Visibility=(bool)v["legacy"]?Visibility.Visible:Visibility.Collapsed;
                micIssue=(string)v["micIssue"];
                ttsOff=(bool)v["ttsOff"];
                C<Button>("Mute").IsEnabled=!ttsOff;
                var notices=Array.ConvertAll((object[])v["notices"],n=>(string)n);
                S<TextBlock>("Config").Text=notices.Length==0?"服务配置已填写，连接状态以实际请求为准。":string.Join("\n",notices);
                if(initial || changed) {
                    History((object[])v["history"],(string)v["name"]);
                    C<TextBox>("Input").Clear();
                }
                ApplyFeeling((Map)v["relationship"]);
                if(!initial) {
                    turnId++;
                    StopVoice();
                    Saved(null);
                }
                Banner("");
                C<TextBlock>("Presence").ToolTip=local?"点击配置对话模型":null;
                C<TextBlock>("Presence").Cursor=local?System.Windows.Input.Cursors.Hand:null;
                BindKeys((string)v["ptt"],(string)v["stop"]);
                Send("mute", muted);
                Status("");
                if(initial && smoke) RunChecks();
                break;
            case "watch":
                watching=(bool)v["enabled"];
                singleView=(bool)v["once"];
                waitingView=singleView && !(bool)v["prepared"];
                Status(activity);
                var error=(string)v["error"];
                if(error!="") Notice(error);
                else if(C<TextBlock>("NoticeText").Text.StartsWith("看屏幕")) Banner("");
                if(singleView && !waitingView) Hint("已看一次 · 30 秒内提问有效");
                break;
            case "question":
                string previous=C<TextBlock>("NoticeText").Text;
                if(previous.StartsWith("对话 ·") || previous.StartsWith("日语") || previous.StartsWith("朗读 ·")) Banner("");
                Status("正在想…");
                Bubble((string)value, true);
                pending = Bubble("…", false);
                if(!fadeClock.IsEnabled) Pose("thinking", .5);
                break;
            case "partial":
            case "translating":
                if(kind=="translating") Status("正在补译日文…");
                if (pending != null) pending.Text = (string)value;
                C<ScrollViewer>("Scroll").ScrollToEnd();
                break;
            case "reply":
                ShowReply(v, pending);
                AssistantReceipt(v);
                if(smoke && Japanese(v).Length!=0) testJapaneseAt=clock.ElapsedMilliseconds;
                pending = null;
                ApplyFeeling(v);
                C<ScrollViewer>("Scroll").ScrollToEnd();
                break;
            case "idle":
                busy=false;
                string state=muted || ignoreAudio ? "" : value as string;
                Status(state=="loading"?"正在加载语音…":state=="synthesizing"?"正在合成语音…":"");
                break;
            case "memory":
                entries=(object[])value;
                if(settingsLoaded) FilterMemory();
                break;
            case "audio":
                if (!muted && !ignoreAudio) Play(Convert.FromBase64String((string)value));
                break;
            case "managed":
                MemorySaved(v);
                break;
            case "notice":
                if(WaitingVoice) Status("");
                Notice((string)value);
                break;
        }
    }

    void UseModel(Puppet.Model model) {
        if(model==null) throw new InvalidDataException("No Cubism geometry");
        puppet=new Puppet(Path.Combine(Root,"assets/models",model.textures==null?"Monica":"MonicaPro"),model,576);
        awaitingGeometry=false;
        puppet.Render(model.rest);
        if(modelItem!=null) {
            modelItem.Text=puppet.Pro ? "切回原版模型" : "切换到 Pro R08";
            modelItem.Enabled=true;
        }
        if(rememberPro.HasValue) {
            if(rememberPro.Value==puppet.Pro) Send("rememberModel",puppet.Pro?"pro":"classic");
            rememberPro=null;
        }
        P<Border>("TextPet").Visibility=Visibility.Collapsed;
        var body=P<Image>("Portrait");
        body.Source=puppet.image;
        body.Width=187; body.Height=272;
        body.RenderTransform=Transform.Identity;
        body.Clip=null;
        Canvas.SetLeft(body,25.5); Canvas.SetTop(body,-12);
        offset.Y=0;
        var figure=P<Canvas>("Figure");
        figure.ToolTip="点击聊天 · 拖动移动 · 右键九轴预览\n按住 Shift 摸头、戳脸、拖动发辫或呆毛";
        figure.ContextMenu=FigureMenu();
        lastFrame=clock.Elapsed.TotalSeconds;
        motion.Interval=TimeSpan.FromMilliseconds(33);
        motion.Start();
        if(Array.IndexOf(Environment.GetCommandLineArgs(),"--preview")>=0) ShowAxes();
    }

    void StaticPortrait(Exception error) {
        if(smoke) { Fail(error); return; }
        Log("Live2D 回退到静态立绘 "+error.GetType().Name);
        if(modelItem!=null) modelItem.Enabled=false;
        if(axesWindow!=null) axesWindow.Close();
        puppet=null;
        motion.Interval=TimeSpan.FromMilliseconds(75);
        if(!SystemParameters.ClientAreaAnimation) motion.Stop();
        P<Canvas>("Figure").ContextMenu=FigureMenu();
        P<Canvas>("Figure").ToolTip="点击聊天 · 拖动移动";
        Pose(emotion,intensity);
        Hint("动态模型加载失败，已切换到备用显示");
    }

    bool awaitingGeometry;
    bool? rememberPro;
    void SwitchModel(bool pro,bool remember) {
        motion.Stop();
        awaitingGeometry=false;
        if(modelItem!=null) modelItem.Enabled=false;
        if(axesWindow!=null) axesWindow.Close();
        puppet=null;
        rememberPro=remember?(bool?)pro:null;
        if(!remember) Hint("Pro 模型加载异常，正在恢复旧版");
        Send("switchModel",pro?"pro":"classic");
    }
    void UseCompatibilityRig() {
        if(puppet.Pro) { SwitchModel(false,false); return; }
        awaitingGeometry=false;
        puppet.Fallback();
        if(axesWindow!=null) ((TextBlock)axesWindow.FindName("Mode")).Text="兼容模式";
        Hint("原生模型响应异常，已切换到兼容动作");
    }

    void Animate() {
        if(!pet.IsVisible || closing) return;
        double t=clock.Elapsed.TotalSeconds;
        if(puppet==null) {
            offset.Y = activity == "朗读中" ? -3 + 2.8 * Math.Cos(10*t) : -2 + 2 * Math.Cos(1.25*t);
            return;
        }
        try {
            // At most one local frame in flight, even when the service is busy.
            if(awaitingGeometry) {
                if(t-lastFrame>2) UseCompatibilityRig();
                return;
            }
            double x=0,y=0;
            if(follow) {
                var cursor=Forms.Cursor.Position;
                Point point=P<Canvas>("Figure").PointFromScreen(new Point(cursor.X,cursor.Y));
                if(point!=lastPoint) {lastMove=t;lastPoint=point;}
                double attention=Math.Max(0,Math.Min(1,7-(t-lastMove)));
                Vector look=Motion.LookDirection(point.X-121,point.Y-94);
                x=attention*look.X;
                y=attention*look.Y;
            }
            int frame=(int)((t-voiceStart)*30);
            double level=player==null ? 0 : levels==null ? .44+.31*Math.Sin(16*t) :
                frame>=0 && frame<levels.Length ? levels[frame] : 0;
            char vowel=player!=null && frame>=0 && frame<vowels.Length ? vowels[frame] : '-';
            puppet.pose.Listening=mic!=null;
            puppet.pose.Step(t-lastFrame,x,y,emotion,intensity,level,vowel);
            lastFrame=t;
            if(puppet.Native) {
                awaitingGeometry=true;
                Send("pose",puppet.pose.Parameters(puppet.Pro));
            } else puppet.Render();
        } catch(Exception e) { StaticPortrait(e); }
    }

    void ApplyFeeling(Map state) {
        if(state.ContainsKey("stage")) {
            string stage=(string)state["stage"];
            S<TextBlock>("BondStage").Text=privateMode?"无痕中":memoryError!=""?"存档不可用":stage;
            S<Button>("ResetBond").IsEnabled=!privateMode && memoryError=="";
        }
        double duration=state.ContainsKey("fadeSeconds")?Convert.ToDouble(state["fadeSeconds"]):15;
        TimedPose((string)state["emotion"],Convert.ToDouble(state["intensity"]),duration);
    }

    void TimedPose(string key, double strength, double seconds) {
        Pose(key,strength);
        if(key=="neutral" || seconds<=0) return;
        fadeStart=clock.Elapsed.TotalSeconds;
        fadeDuration=seconds;
        fadeStrength=strength;
        fadeClock.Start();
    }

    void Fade(double now) {
        intensity=fadeStrength*(1-(now-fadeStart)/fadeDuration);
        if(intensity<.14) Pose("neutral",0);
    }

    void Pose(string key, double strength) {
        fadeClock.Stop();
        emotion=key;
        intensity=strength;
        if(puppet!=null) return;
        var body = P<Image>("Portrait");
        string pictureKey = key;
        var img = Picture(pictureKey);
        if (img == null && key != "neutral") {
            pictureKey = "neutral";
            img = Picture(pictureKey);
        }
        body.Source = img;
        P<Border>("TextPet").Visibility = img == null ? Visibility.Visible : Visibility.Collapsed;
        if (img == null) {
            P<TextBlock>("Expression").Text = Expressions[key];
            return;
        }
        if (!poses.ContainsKey(pictureKey)) {
            body.Clip = null;
            body.RenderTransform = Transform.Identity;
            body.Width = 220;
            body.Height = P<Canvas>("Figure").Height - 10;
            Canvas.SetLeft(body,9);
            Canvas.SetTop(body,10);
            return;
        }
        var pose = (object[])poses[pictureKey];
        body.Width = img.PixelWidth;
        body.Height = img.PixelHeight;
        body.Clip = Geometry.Parse((string)pose[4]);
        double scale = (242 + intensity * 9) / ((int)pose[3] - (int)pose[2]);
        body.RenderTransform = new ScaleTransform(scale, scale);
        Canvas.SetLeft(body, 119 - (int)pose[1] * scale);
        Canvas.SetTop(body, 260 - (int)pose[3] * scale);
    }
    TextBlock Bubble(string text, bool mine) {
        var row = new StackPanel { Orientation=Orientation.Horizontal,
            HorizontalAlignment=mine ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin=new Thickness(0,6,0,6) };
        if (!mine) row.Children.Add(new System.Windows.Shapes.Ellipse { Width=28, Height=28, Fill=face,
            VerticalAlignment=VerticalAlignment.Bottom, Margin=new Thickness(0,0,9,0) });
        var message = new TextBlock { Text=text, TextWrapping=TextWrapping.Wrap, MaxWidth=254, LineHeight=24,
            Foreground=mine ? Brushes.White : Ink("#213F48") };
        row.Children.Add(new Border { Background=mine ? Ink("#285761") : Brushes.White,
            BorderBrush=mine ? Brushes.Transparent : Ink("#E4E5DC"), BorderThickness=new Thickness(1),
            CornerRadius=mine ? new CornerRadius(16,16,4,16) : new CornerRadius(16,16,16,4),
            Padding=new Thickness(13,9,13,9), Child=message });
        C<StackPanel>("Thread").Children.Add(row);
        C<ScrollViewer>("Scroll").ScrollToEnd();
        return message;
    }
    string Japanese(Map reply) {
        return reply.ContainsKey("speech_ja") ? (string)reply["speech_ja"] : "";
    }
    void ShowReply(Map reply, TextBlock block=null) {
        if(block==null) block=Bubble("",false);
        block.Text=(string)reply["speech"];
        string ja=Japanese(reply);
        if(!String.IsNullOrEmpty(ja)) {
            block.Inlines.Add(new System.Windows.Documents.LineBreak());
            block.Inlines.Add(new System.Windows.Documents.Run(ja) {
                Foreground=Ink("#426C69"), FontSize=13, FontFamily=new FontFamily("Yu Gothic UI, Meiryo")
            });
        }
    }
    // Only group consecutive greetings. Regular replies and action receipts stay in place.
    void ShowGreeting(Map greeting) {
        var list=C<StackPanel>("Thread").Children;
        var previous=list.Count>0?list[list.Count-1] as StackPanel:null;
        if(previous!=null && Equals(previous.Tag,"greeting")) {
            list.Remove(previous);
            var group=list.Count>0?list[list.Count-1] as StackPanel:null;
            if(group==null || !Equals(group.Tag,"earlier")) {
                group=new StackPanel { Tag="earlier", Margin=new Thickness(0,3,0,1) };
                var rows=new StackPanel { Visibility=Visibility.Collapsed };
                var toggle=SmallButton("",delegate {
                    rows.Visibility=ShowIf(rows.Visibility!=Visibility.Visible);
                    GreetingLabel(group);
                });
                toggle.Background=Brushes.Transparent;
                toggle.FontSize=12;
                toggle.HorizontalAlignment=HorizontalAlignment.Center;
                group.Children.Add(toggle);
                group.Children.Add(rows);
                list.Add(group);
            }
            ((StackPanel)group.Children[1]).Children.Add(previous);
            GreetingLabel(group);
        }
        ShowReply(greeting);
        ((StackPanel)list[list.Count-1]).Tag="greeting";
    }
    static void GreetingLabel(StackPanel group) {
        var rows=(StackPanel)group.Children[1];
        ((Button)group.Children[0]).Content=(rows.Visibility==Visibility.Visible?"收起":"展开")+"较早的 "+rows.Children.Count+" 条问候";
    }
    void History(object[] items, string name) {
        var list = C<StackPanel>("Thread").Children;
        list.Clear();
        list.Add(new TextBlock {
            Text=items.Length > 0 ? "✧   最近的对话   ✧" : "✧   " + DateTime.Now.ToString("M月d日  ddd") + "   ✧",
            Foreground=Ink("#8C7C62"), FontSize=12, HorizontalAlignment=HorizontalAlignment.Center, Margin=new Thickness(0,10,0,14) });
        foreach (Map turn in items) {
            if(turn.ContainsKey("greeting")) ShowGreeting(turn);
            else { Bubble((string)turn["user"],true); ShowReply(turn); }
        }
        if (items.Length == 0) ShowReply(new Map {
            {"speech", (name.Length == 0 ? "" : name + "，") + "那个……我在这里。\n想说什么都可以，我会听的。"},
            {"speech_ja", "あの、ここにいます。何でも聞きますよ。"}
        });
    }
    void Banner(string text) {
        C<TextBlock>("NoticeText").Text = text;
        C<Border>("Notice").Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    void Hint(string text) {
        DismissGreeting();
        hintTimer.Interval=TimeSpan.FromSeconds(5);
        P<TextBlock>("HintText").Text = text;
        P<Border>("Hint").Visibility = Visibility.Visible;
        hintTimer.Stop();
        hintTimer.Start();
    }
    void Notice(string text) {
        Banner(text);
        if (!chat.IsVisible) Hint(text);
        if (settings.IsVisible) Feedback(text,true);
    }
    void Status(string text) {
        activity = text;
        string mode=focusStatus!=""?focusStatus:local?"本地文字":"陪伴中";
        C<TextBlock>("Presence").Text=(privateMode?"无痕 · ":"")+(text!=""?text:!ready?"正在准备":mode);
        Hub<TextBlock>("CenterState").Text=C<TextBlock>("Presence").Text;
        string watchText=singleView?(waitingView?"正在查看":"已看一次"):"持续观察";
        P<TextBlock>("PetState").Text=watching?watchText:text!=""?text:privateMode?"无痕中":
            focusStatus!=""?focusStatus:companyState=="已关闭" || companyState=="今日已满"?"陪伴中":companyState;
        P<System.Windows.Shapes.Ellipse>("Dot").Fill=Ink(watching?"#169472":"#8BA0AB");
        C<TextBlock>("WatchText").Text=watching?(singleView?"取消单次":"暂停观察"):"看屏幕";
        if(watching) C<Button>("Watch").Background=Ink("#D7EEE2");
        else C<Button>("Watch").ClearValue(Control.BackgroundProperty);
        C<Button>("Watch").ToolTip=watching?"暂停并清除画面摘要":"选择看一次或连续观察，截图会发给视觉服务";
        C<Button>("Watch").IsEnabled=watching || CanStart();
        C<TextBlock>("ReadText").Text=muted || ttsOff?"朗读关":"朗读开";
        C<TextBlock>("Speaker").Text=muted || ttsOff?"\uE74F":"\uE767";
        C<Button>("Mute").ToolTip=ttsOff?"在设置的语音页选择朗读服务":muted?"开启朗读":"关闭朗读";
        C<Button>("Send").IsEnabled=CanStart();
        C<Button>("Mic").IsEnabled=CanStart() || mic!=null;
        C<Button>("Mic").Background = Ink(mic == null ? "#EFF3ED" : "#F5CEBE");
        if (tray != null) {
            tray.Text = "莫妮卡 · " + (watching ? watchText : "屏幕已暂停");
            watchItem.Text = watching ? "停止屏幕分享" : "屏幕分享…";
        }
    }
}
