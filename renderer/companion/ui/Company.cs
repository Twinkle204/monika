using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

partial class Desktop {
    readonly DispatcherTimer companyClock=new DispatcherTimer { Interval=TimeSpan.FromSeconds(10) };
    Forms.ToolStripMenuItem quietItem;
    bool manualQuiet, sessionLocked, greetingShown, greetingVoice;
    string companyState="陪伴中";

    bool CanGreet() {
        return CanStart() && !sessionLocked && !manualQuiet && !privateMode && !watching &&
            pet.IsVisible && !center.IsVisible && !reminder.IsVisible &&
            !inFocus && player==null && C<TextBox>("Input").Text.Length==0;
    }
    void BindCompany(Forms.ContextMenuStrip menu) {
        quietItem=new Forms.ToolStripMenuItem("手动免打扰");
        quietItem.Click+=delegate { ToggleCompany(); };
        menu.Items.Add(quietItem);
        menu.Items.Add("自主陪伴设置",null,delegate { Edit(true,5); });
        P<Border>("Hint").MouseLeftButtonUp+=delegate {
            if(!greetingShown) return;
            DismissGreeting();
            OpenChat();
        };
        if(smoke) return;
        companyClock.Tick+=delegate { if(ready) Send("pulse",CanGreet()); };
        companyClock.Start();
        SystemEvents.SessionSwitch+=OnSessionSwitch;
        SystemEvents.PowerModeChanged+=OnPower;
    }
    void OnSessionSwitch(object sender, SessionSwitchEventArgs e) {
        pet.Dispatcher.BeginInvoke(new Action(delegate {
            if(e.Reason==SessionSwitchReason.SessionLock || e.Reason==SessionSwitchReason.RemoteDisconnect ||
               e.Reason==SessionSwitchReason.ConsoleDisconnect) sessionLocked=true;
            if(e.Reason==SessionSwitchReason.SessionUnlock || e.Reason==SessionSwitchReason.RemoteConnect ||
               e.Reason==SessionSwitchReason.ConsoleConnect) sessionLocked=false;
            HoldCompany();
            AssistantAvailability();
        }));
    }
    void OnPower(object sender, PowerModeChangedEventArgs e) {
        if(e.Mode!=PowerModes.StatusChange) pet.Dispatcher.BeginInvoke(new Action(delegate {
            sleeping=e.Mode==PowerModes.Suspend;
            HoldCompany();
            AssistantAvailability();
        }));
    }
    void DismissGreeting() {
        if(!greetingShown) return;
        greetingShown=false;
        hintTimer.Stop();
        var hint=P<Border>("Hint");
        hint.Visibility=Visibility.Collapsed;
        hint.Cursor=null; hint.ToolTip=null;
    }
    void HoldCompany() {
        DismissGreeting();
        if(greetingVoice) StopVoice();
        if(ready) Send("holdCompany");
    }
    void ToggleCompany() {
        if(!ready) return;
        HoldCompany();
        Send("pauseCompany",!manualQuiet);
    }
    void UpdateCompany(Map state) {
        manualQuiet=(bool)state["paused"];
        quietItem.Checked=manualQuiet;
        companyState=(string)state["state"];
        if(manualQuiet || companyState=="免打扰" || companyState=="已关闭" || privateMode) {
            DismissGreeting();
            if(greetingVoice) StopVoice();
        }
        if(reminderVoice && (manualQuiet || companyState=="免打扰" || privateMode)) {
            Send("silenceReminder");
            StopVoice();
        }
        S<Button>("PauseCompany").Content=manualQuiet?"解除免打扰":"开启免打扰";
        S<TextBlock>("CompanyState").Text=companyState+"  ·  今日 "+state["count"]+" / "+state["limit"]+" 次";
        string error=(string)state["error"];
        S<TextBlock>("CompanyDetail").Text=error!=""?error:manualQuiet?"已手动暂停，解除后重新计时。":
            companyState=="免打扰"?"当前在定时免打扰时段内。":privateMode?"无痕期间不主动发消息。":
            local?"未配置对话模型，使用本地短句。":(bool)state["fallback"]?"上一次问候使用了本地短句。":"使用已配置的对话模型。";
        Status(activity);
    }
    void Greet(Map greeting) {
        if(!CanGreet()) return;
        string speech=(string)greeting["speech"];
        string ja=Japanese(greeting);
        Hint(String.IsNullOrEmpty(ja)?speech:speech+"\n"+ja);
        greetingShown=true;
        hintTimer.Interval=TimeSpan.FromSeconds(15);
        P<Border>("Hint").Cursor=Cursors.Hand;
        P<Border>("Hint").ToolTip="点击接着聊";
        ShowGreeting(greeting);
        ApplyFeeling(greeting);
        if(puppet!=null) puppet.pose.Greet();
    }
}
