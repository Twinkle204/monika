using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

partial class Desktop {
    Window center;
    Grid settings, assistant;
    bool settingsLoaded;
    bool InSettings { get { return (bool)Hub<RadioButton>("SettingsTab").IsChecked; } }
    T Hub<T>(string id) where T:class { return (T)center.FindName(id); }
    T S<T>(string id) where T:class { return (T)(settings.FindName(id)??center.FindName(id)); }
    T A<T>(string id) where T:class { return (T)(assistant.FindName(id)??center.FindName(id)); }

    void InitializeCenter() {
        center=Load("Center");
        settings=(Grid)LoadView("Settings");
        assistant=(Grid)LoadView("Assistant");
        Hub<Grid>("ContentHost").Children.Add(settings);
        Hub<Grid>("ContentHost").Children.Add(assistant);
        Hub<System.Windows.Shapes.Ellipse>("Avatar").Fill=face;
        var area=SystemParameters.WorkArea;
        center.Width=Math.Min(area.Width,center.Width);
        center.Height=Math.Min(area.Height,center.Height);
        center.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
            if(!closing) { e.Cancel=true; CloseCenter(); }
        };
        Hub<DockPanel>("CenterHeader").MouseLeftButtonDown+=delegate { center.DragMove(); };
        Hub<StackPanel>("Brand").MouseLeftButtonDown+=delegate { center.DragMove(); };
        Hub<Button>("CloseCenter").Click+=delegate { CloseCenter(); };
        Hub<Button>("ReturnChat").Click+=delegate {
            Send("cancelTest");
            center.Hide();
            OpenChat();
        };
        center.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
            if(e.Key!=Key.Escape || e.OriginalSource is ComboBox) return;
            if(!InSettings && editing!=null && !writing) { editing=null; RenderAssistant(); }
            else CloseCenter();
        };
        InitializeSettings();
        InitializeAssistant();
        Hub<RadioButton>("AssistantTab").Checked+=delegate { SelectSection(); };
        Hub<RadioButton>("SettingsTab").Checked+=delegate { SelectSection(); };
        SelectSection();
    }
    void CenterHeader(string title,string detail) {
        Hub<TextBlock>("PageTitle").Text=title;
        Hub<TextBlock>("Detail").Text=detail;
    }
    void SelectSection() {
        bool config=InSettings;
        settings.Visibility=Hub<ListBox>("Categories").Visibility=ShowIf(config);
        assistant.Visibility=Hub<ListBox>("Nav").Visibility=ShowIf(!config);
        if(config) {
            Hub<StackPanel>("New").Visibility=Visibility.Collapsed;
            if(!settingsLoaded) { FillSettings(); settingsLoaded=true; }
            ShowPage();
        } else {
            if(settingsLoaded) Send("cancelTest");
            RenderAssistant();
        }
    }
    void OpenCenter(bool config,int page=-1) {
        if(!ready || sleeping || sessionLocked) return;
        HoldCompany();
        if(page>=0) Hub<ListBox>(config?"Categories":"Nav").SelectedIndex=page;
        if(config!=InSettings) Hub<RadioButton>(config?"SettingsTab":"AssistantTab").IsChecked=true;
        else SelectSection();
        center.Show();
        center.Activate();
    }
    void CloseCenter() {
        Send("cancelTest");
        foreach(string s in services) S<PasswordBox>(s+"_API_KEY").Clear();
        settingsLoaded=false;
        center.Hide();
    }
}
