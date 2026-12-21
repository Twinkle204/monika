using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

partial class Desktop {
    Window settings;
    Map fields;
    bool saving, privateMode, ttsOff;
    readonly string[] services = {"LLM","TTS","STT","VISION"};
    readonly string[] pages = {"桌宠与快捷键","对话模型","语音","隐私与屏幕","记忆管理","自主陪伴","情感互动"};
    T S<T>(string id) where T:class { return (T)settings.FindName(id); }

    void InitializeSettings() {
        settings=Load("Settings");
        var area=SystemParameters.WorkArea;
        settings.Width=Math.Min(area.Width,settings.Width);
        settings.Height=Math.Min(area.Height,settings.Height);
        settings.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
            if(!closing) {e.Cancel=true; Edit(false);}
        };
        S<DockPanel>("SettingsHeader").MouseLeftButtonDown+=delegate { settings.DragMove(); };
        S<Button>("ExitSettings").Click+=delegate { Edit(false); };
        settings.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
            if(e.Key==Key.Escape) Edit(false);
        };
        S<ListBox>("Categories").SelectionChanged+=delegate { ShowPage(); };
        S<Button>("Apply").Click+=delegate { ApplySettings(); };
        S<Button>("TestConnection").Click+=delegate {
            if(saving) return;
            if(S<PasswordBox>("LLM_API_KEY").Password.Length>0 || S<CheckBox>("LLM_CLEAR").IsChecked==true ||
                S<TextBox>("LLM_BASE_URL").Text!=(string)fields["LLM_BASE_URL"] ||
                S<TextBox>("LLM_MODEL").Text!=(string)fields["LLM_MODEL"]) {
                Feedback("请先保存对话配置，再测试连接。",true);
                return;
            }
            S<Button>("TestConnection").IsEnabled=false;
            Feedback("正在测试已保存的对话接口…",false);
            Send("testConnection");
        };
        BindMemory();
        S<Button>("PauseCompany").Click+=delegate { ToggleCompany(); };
        S<Button>("PreviewGreeting").Click+=delegate {
            if(!pet.IsVisible) { Feedback("请先在托盘中显示桌宠。",true); return; }
            Hint("想喝点什么吗？我也想泡杯茶了。\n何か飲みませんか？私もお茶をいれたいです。");
            Feedback("已在桌宠上预览。示例不朗读、不联网、不计次。",false);
        };
        S<Slider>("PetSize").ValueChanged+=delegate { S<TextBlock>("SizeValue").Text=S<Slider>("PetSize").Value+"%"; };
        S<Slider>("PetOpacity").ValueChanged+=delegate { S<TextBlock>("OpacityValue").Text=S<Slider>("PetOpacity").Value+"%"; };
        foreach(string s in services) {
            var panel=S<StackPanel>(s[0]+s.Substring(1).ToLowerInvariant()+"Panel");
            foreach(string field in new[]{"BASE_URL","MODEL","API_KEY"}) {
                string key=s+"_"+field;
                var title=new Label {Content=field=="MODEL"?"模型名称":field=="BASE_URL"?"服务地址（填到版本前缀，如 /v1）":"API 密钥"};
                panel.Children.Add(title);
                Control box=field=="API_KEY" ? (Control)new PasswordBox() : new TextBox();
                settings.RegisterName(key,box);
                title.Target=box;
                panel.Children.Add(box);
                if(field=="API_KEY") {
                    var clear=new CheckBox {Content="清除已配置的密钥",FontSize=12};
                    panel.Children.Add(clear);
                    settings.RegisterName(s+"_CLEAR",clear);
                    settings.RegisterName(s+"_KEY_LABEL",title);
                }
            }
        }
        foreach(string id in new[]{"TTS_PROVIDER","STT_PROVIDER"}) {
            var provider=S<ComboBox>(id);
            provider.SelectedValuePath="Tag";
            provider.SelectionChanged+=delegate { VoiceOptions(); };
        }
        S<Button>("PreviewDaily").Click+=delegate { PreviewVoice("daily"); };
        S<Button>("PreviewBright").Click+=delegate { PreviewVoice("bright"); };
        S<CheckBox>("PRIVATE_MODE").Click+=delegate {
            S<TextBox>("RECENT_TURNS").IsEnabled=S<CheckBox>("PRIVATE_MODE").IsChecked!=true;
        };
        ShowPage();
    }

    void PreviewVoice(string style) {
        if(muted) { Feedback("请在聊天窗口打开朗读后再试听。",true); return; }
        if(busy || mic!=null || saving) { Feedback("请等待当前任务结束。",true); return; }
        StopVoice();
        turnId++;
        ignoreAudio=false;
        Feedback("正在本机合成日语问候…",false);
        Send("previewVoice",style);
    }

    void VoiceOptions() {
        foreach(var kind in new[]{"Stt","Tts"}) {
            var selected=S<ComboBox>(kind.ToUpperInvariant()+"_PROVIDER").SelectedItem as ComboBoxItem;
            string value=selected==null?"":(string)selected.Tag;
            S<StackPanel>(kind+"Details").Visibility=value=="off" || value=="monika"?Visibility.Collapsed:Visibility.Visible;
            if(kind=="Tts") S<StackPanel>("JapaneseVoice").Visibility=value=="monika"?Visibility.Visible:Visibility.Collapsed;
            S<StackPanel>(kind+"Panel").Visibility=value=="api"?Visibility.Visible:Visibility.Collapsed;
        }
    }

    void ShowPage() {
        int page=S<ListBox>("Categories").SelectedIndex;
        if(page<0) return;
        var panels=S<Grid>("Pages").Children;
        for(int i=0;i<panels.Count;i++) panels[i].Visibility=i==page?Visibility.Visible:Visibility.Collapsed;
        S<TextBlock>("PageTitle").Text=pages[page];
        S<ScrollViewer>("PageScroll").ScrollToTop();
        S<Button>("Apply").Visibility=page==4?Visibility.Collapsed:Visibility.Visible;
        S<Button>("PreviewGreeting").Visibility=page==5?Visibility.Visible:Visibility.Collapsed;
        ResetConfirmation();
        Feedback(page==4?(privateMode?"无痕模式下不访问记忆。":"点击一条记忆即可查看、修改或删除。"):"保存后即刻生效，屏幕分享会暂停。",false);
        if(page==5) Feedback("保存后重新计时。无痕、隐藏或锁屏时暂停问候。",false);
        if(page==6) Feedback(privateMode?"无痕模式下不读取或更新相处进度。":"情绪会逐渐平复。无痕对话不延续情绪。",false);
    }

    void Feedback(string text,bool error) {
        var note=S<TextBlock>("Feedback");
        note.Text=text;
        note.Foreground=Ink(error?"#A1453E":"#416F65");
    }

    void FillSettings() {
        foreach(var field in fields) {
            var control=S<Control>(field.Key);
            if(control is TextBox) ((TextBox)control).Text=(string)field.Value;
            if(control is ComboBox) ((ComboBox)control).SelectedValue=(string)field.Value;
            if(control is CheckBox) ((CheckBox)control).IsChecked=(string)field.Value=="true";
        }
        foreach(string s in services) {
            bool stored=(string)fields[s+"_HAS_KEY"]=="true";
            S<Label>(s+"_KEY_LABEL").Content=stored?"API 密钥 · 已配置，留空保留":"API 密钥 · 未配置";
            S<CheckBox>(s+"_CLEAR").Visibility=stored?Visibility.Visible:Visibility.Collapsed;
            S<CheckBox>(s+"_CLEAR").IsChecked=false;
            S<PasswordBox>(s+"_API_KEY").Clear();
        }
        S<CheckBox>("PRIVATE_MODE").IsChecked=privateMode;
        S<TextBox>("RECENT_TURNS").IsEnabled=!privateMode;
        S<CheckBox>("AlwaysOnTop").IsChecked=pet.Topmost;
        S<CheckBox>("Follow").IsChecked=follow;
        S<CheckBox>("Follow").IsEnabled=puppet!=null;
        S<Slider>("PetSize").Value=scaleFactor*100;
        S<Slider>("PetOpacity").Value=pet.Opacity*100;
        S<TextBlock>("ModeSummary").Text=(privateMode?"无痕对话":"保留最近对话")+"\n"+(local?"本地简短回复":"已配置对话模型");
        BrowseMemory(true);
        VoiceOptions();
    }

    void Edit(bool show, int page=0) {
        if(!show) {
            Send("cancelTest");
            foreach(string s in services) S<PasswordBox>(s+"_API_KEY").Clear();
            settings.Hide();
            return;
        }
        if(!ready || saving) return;
        HoldCompany();
        if(!settings.IsVisible) FillSettings();
        S<ListBox>("Categories").SelectedIndex=page;
        ShowPage();
        settings.Show();
        settings.Activate();
    }

    void ApplySettings() {
        if(saving) return;
        if(busy || mic!=null) { Feedback("请先打断或等待当前任务结束。",true); return; }
        var patch=new Map();
        foreach(var field in fields) {
            var control=S<Control>(field.Key);
            if(control is TextBox) patch[field.Key]=((TextBox)control).Text;
            if(control is ComboBox) patch[field.Key]=((ComboBox)control).SelectedValue;
            if(control is CheckBox) patch[field.Key]=((CheckBox)control).IsChecked==true?"true":"false";
        }
        foreach(string s in services) {
            patch[s+"_API_KEY"]=S<PasswordBox>(s+"_API_KEY").Password;
            patch[s+"_CLEAR"]=S<CheckBox>(s+"_CLEAR").IsChecked==true?"true":"false";
        }
        saving=true;
        S<Grid>("Pages").IsEnabled=S<Button>("Apply").IsEnabled=false;
        Feedback("正在保存…",false);
        Status(activity);
        Send("configure",patch);
    }

    void Saved(string error) {
        saving=false;
        S<Grid>("Pages").IsEnabled=S<Button>("Apply").IsEnabled=true;
        Status(activity);
        if(error!=null) { Feedback(error,true); return; }
        follow=S<CheckBox>("Follow").IsChecked==true;
        pet.Topmost=S<CheckBox>("AlwaysOnTop").IsChecked==true;
        pet.Opacity=S<Slider>("PetOpacity").Value/100;
        ResizePet(S<Slider>("PetSize").Value/100);
        if(puppet!=null) P<Canvas>("Figure").ContextMenu=FigureMenu();
        bool persisted=StoreView();
        FillSettings();
        Feedback(persisted?"已保存设置。":"服务设置已保存，窗口状态写入失败。",!persisted);
    }

    double scaleFactor=1;
    double figureHeight;
    string ViewFile { get { return Path.Combine(smoke?Verification:Path.Combine(Root,"data"),"desktop.json"); } }
    bool StoreView() {
        try {
            string path=ViewFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path+".tmp",Json.Serialize(new {pet.Left,pet.Top,pet.Topmost,pet.Opacity,scaleFactor,follow,muted}),Utf8);
            if(File.Exists(path)) File.Replace(path+".tmp",path,null);
            else File.Move(path+".tmp",path);
            return true;
        } catch {Log("窗口状态保存失败");return false;}
    }

    void RestoreView() {
        if(!File.Exists(ViewFile)) return;
        try {
            var saved=(Map)Json.DeserializeObject(File.ReadAllText(ViewFile,Utf8));
            follow=(bool)saved["follow"];
            muted=(bool)saved["muted"];
            pet.Topmost=(bool)saved["Topmost"];
            pet.Opacity=Math.Min(1,Math.Max(.5,Convert.ToDouble(saved["Opacity"])));
            ResizePet(Convert.ToDouble(saved["scaleFactor"]));
            pet.Left=Convert.ToDouble(saved["Left"]);
            pet.Top=Convert.ToDouble(saved["Top"]);
            ClampPet();
        } catch {Log("窗口状态不可用");}
    }

    void ResizePet(double factor) {
        scaleFactor=Math.Max(.75,Math.Min(1.75,factor));
        double bottom=pet.Top+pet.Height, right=pet.Left+pet.Width;
        P<Canvas>("Figure").LayoutTransform=new ScaleTransform(scaleFactor,scaleFactor);
        pet.Width=238*scaleFactor; pet.Height=88+figureHeight*scaleFactor;
        pet.Top=bottom-pet.Height;pet.Left=right-pet.Width;
        ClampPet();
        if(chat.IsVisible) Position();
    }
    void ClampPet() {
        var transform=PresentationSource.FromVisual(pet).CompositionTarget;
        Point center=transform.TransformToDevice.Transform(new Point(pet.Left+pet.Width/2,pet.Top+pet.Height/2));
        var area=Forms.Screen.FromPoint(new System.Drawing.Point((int)center.X,(int)center.Y)).WorkingArea;
        var a=transform.TransformFromDevice.Transform(new Point(area.Left,area.Top));
        var b=transform.TransformFromDevice.Transform(new Point(area.Right,area.Bottom));
        pet.Left=Math.Max(a.X,Math.Min(b.X-pet.Width,pet.Left));
        pet.Top=Math.Max(a.Y,Math.Min(b.Y-pet.Height,pet.Top));
    }
}
