using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

partial class Desktop {
    Window reminder;
    Map[] items=new Map[0], week=new Map[0];
    Map editing, focus, finished;
    string focusStatus="", alertKey="", storageMessage="";
    bool inFocus, sleeping, reminderVoice, writing, deleting, savingItem;
    double focusStart;
    readonly DispatcherTimer focusClock=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
    static readonly string[] ruleKeys={"once","daily","weekdays","weekly"};
    static readonly string[] ruleLabels={"仅一次","每天","周一至周五","每周"};
    static readonly string[] assistantPages={"今日安排","全部待办","定时提醒","专注陪伴","学习记录"};
    T R<T>(string id) where T:class { return (T)reminder.FindName(id); }
    int Page { get { return A<ListBox>("Nav").SelectedIndex; } }
    static string Field(Map row,string key) {
        return row!=null && row.ContainsKey(key) ? Convert.ToString(row[key]) : "";
    }
    static Visibility ShowIf(bool on) { return on?Visibility.Visible:Visibility.Collapsed; }
    static Button SmallButton(string title,Action action,bool primary=false) {
        var button=new Button { Content=title,FontSize=13,Padding=new Thickness(10,6,10,6),
            Margin=new Thickness(6,0,0,0),VerticalAlignment=VerticalAlignment.Center };
        if(primary) {button.Background=Ink("#285761");button.Foreground=System.Windows.Media.Brushes.White;}
        button.Click+=delegate { action(); };
        return button;
    }
    void InitializeAssistant() {
        reminder=Load("Reminder");
        reminder.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
            if(!closing) { e.Cancel=true; reminder.Hide(); }
        };
        A<ListBox>("Nav").SelectionChanged+=delegate {
            editing=null;
            A<ScrollViewer>("Scroll").ScrollToTop();
            RenderAssistant();
        };
        A<Button>("AddTask").Click+=delegate { EditItem(new Map{{"kind","task"}}); };
        A<Button>("AddAlarm").Click+=delegate { EditItem(new Map{{"kind","alarm"}}); };
        A<Button>("Cancel").Click+=delegate { editing=null; RenderAssistant(); };
        A<Button>("Save").Click+=delegate { SaveItem(); };
        A<Button>("Delete").Click+=delegate {
            if(!deleting) {
                deleting=true;
                A<Button>("Delete").Content="确认删除";
                AssistantFeedback("再次点击将永久删除这条安排。",true);
            } else { savingItem=true; Act("delete",editing); }
        };
        A<Button>("ResetFilters").Click+=delegate { ResetFilters(); };
        A<DatePicker>("FilterDate").IsKeyboardFocusWithinChanged+=delegate { DateHint(); };
        A<DatePicker>("FilterDate").SelectedDateChanged+=delegate { RenderAssistant(); };
        foreach(string id in new[]{"State","Importance"})
            A<ComboBox>(id).SelectionChanged+=delegate { RenderAssistant(); };
        A<ComboBox>("Mode").SelectionChanged+=delegate {
            bool rest=A<ComboBox>("Mode").SelectedIndex==3;
            A<ComboBox>("Link").IsEnabled=!rest;
            A<TextBox>("Duration").Text=rest?"5":"25";
        };
        A<TextBox>("Duration").TextChanged+=delegate { UpdateClock(); };
        A<Button>("Toggle").Click+=delegate {
            if(focus!=null) { Act((bool)focus["running"]?"pause":"resume"); return; }
            int minutes;
            Int32.TryParse(A<TextBox>("Duration").Text,out minutes);
            ComboBox modes=A<ComboBox>("Mode");
            var selected=A<ComboBox>("Link").SelectedItem as ComboBoxItem;
            RequestAssistant(new { op="start", minutes, mode=((ComboBoxItem)modes.SelectedItem).Content,
                id=modes.SelectedIndex==3 || selected==null?null:selected.Tag });
        };
        A<Button>("Finish").Click+=delegate { Act("finish"); };
        focusClock.Tick+=delegate { UpdateClock(); };
        R<Button>("Go").Click+=delegate { OpenCenter(false,finished==null?2:3); ResetFilters(); };
        R<Button>("Ack").Click+=delegate {
            if(finished!=null) {
                var item=LinkedTask();
                if(item==null) Act("dismiss"); else Act("done",item);
            } else Act("ack",PendingItem());
        };
        R<Button>("Later").Click+=delegate {
            if(finished==null) Act("snooze",PendingItem());
            else if(LinkedTask()!=null) Act("dismiss");
            else RequestAssistant(new {op="start", mode="休息",minutes=5});
        };
    }
    void OpenAssistant() { OpenCenter(false); }
    void DateHint() {
        var date=A<DatePicker>("FilterDate");
        A<TextBlock>("DateHint").Visibility=ShowIf(!date.SelectedDate.HasValue && !date.IsKeyboardFocusWithin);
    }
    void ResetFilters() {
        A<DatePicker>("FilterDate").SelectedDate=null;
        A<ComboBox>("Importance").SelectedIndex=0;
        A<ComboBox>("State").SelectedIndex=0;
    }
    void AssistantFeedback(string text,bool error=false) {
        var label=A<TextBlock>("Feedback");
        label.Text=text;
        label.Foreground=Ink(error?"#A63D2B":"#52746D");
    }
    void RequestAssistant(object value) {
        if(writing || privateMode || sessionLocked || sleeping) return;
        writing=true;
        A<StackPanel>("EditorActions").IsEnabled=false;
        A<StackPanel>("Body").IsEnabled=false;
        A<StackPanel>("New").IsEnabled=false;
        A<ListBox>("Nav").IsEnabled=false;
        Send("assistant",value);
    }
    void Act(string op,Map item=null) {
        RequestAssistant(new { op, id=item==null?null:item["id"], rev=item==null?null:item["rev"],confirm=op=="delete" && deleting });
    }
    void AssistantReceipt(Map v) {
        bool undo=v.ContainsKey("undo");
        if(!v.ContainsKey("assistant")) return;
        var buttons=new StackPanel { Orientation=Orientation.Horizontal,Margin=new Thickness(31,0,0,6) };
        if(undo) {
            var b=SmallButton("撤销",delegate { Act("undo",(Map)v["undo"]); });
            b.Background=Ink("#F5EBD6");
            buttons.Children.Add(b);
        }
        var item=undo?items.FirstOrDefault(i=>Equals(i["id"],((Map)v["undo"])["id"])):null;
        int target=item==null?-1:Field(item,"kind")=="task"?1:2;
        string label=v.ContainsKey("draft")?"补充安排":target==1?"查看待办":target==2?"查看提醒":"打开助手";
        buttons.Children.Add(SmallButton(label,delegate {
            OpenCenter(false,target);
            if(target>=0) ResetFilters();
            if(v.ContainsKey("draft") && !privateMode) EditItem((Map)v["draft"]);
        }));
        C<StackPanel>("Thread").Children.Add(buttons);
    }
    void UpdateAssistant(Map data) {
        storageMessage=Field(data,"error");
        string failure=Field(data,"failure"), message=Field(data,"feedback");
        if(writing && (failure!="" || message!="" || storageMessage!="")) {
            writing=false;
            A<StackPanel>("EditorActions").IsEnabled=true;
            A<StackPanel>("Body").IsEnabled=true;
            A<StackPanel>("New").IsEnabled=true;
            A<ListBox>("Nav").IsEnabled=true;
            if(savingItem && failure=="") editing=null;
            savingItem=false;
        }
        if(storageMessage!="") {
            editing=null;
            A<TextBox>("Subject").Clear();
            A<ComboBox>("Link").Items.Clear();
        }
        items=((object[])data["items"]).Cast<Map>().ToArray();
        week=((object[])data["week"]).Cast<Map>().ToArray();
        focus=data.ContainsKey("focus")?data["focus"] as Map:null;
        finished=data.ContainsKey("finished")?data["finished"] as Map:null;
        focusStart=clock.Elapsed.TotalMilliseconds;
        inFocus=focus!=null && (bool)focus["running"] && Field(focus,"mode")!="休息";
        if(inFocus && reminderVoice) { Send("silenceReminder"); StopVoice(); }
        if(focus!=null && (bool)focus["running"]) focusClock.Start(); else focusClock.Stop();
        UpdateClock();
        RenderAssistant();
        if(failure!="") {
            AssistantFeedback(failure,true);
            if(!assistant.IsVisible) Notice(failure);
        } else if(message!="") {
            AssistantFeedback(message);
            if(!assistant.IsVisible && chat.IsVisible) Banner(message);
            if(message.StartsWith("已完成待办") && CanStart()) {
                TimedPose("happy",.55,4);
                if(puppet!=null) puppet.pose.Greet();
            }
        }
        ShowReminder();
    }
    void RenderAssistant() {
        int p=Page;
        if(p<0) return;
        var rows=A<StackPanel>("Rows");
        rows.Children.Clear();
        bool valid=storageMessage=="" && week.Length!=0;
        bool display=valid && editing==null;
        bool hasToday=items.Any(i=>(bool)i["today"]);
        A<StackPanel>("New").Visibility=ShowIf(!InSettings && display && (p==0 && hasToday || p==1 || p==2));
        A<Button>("AddTask").Visibility=ShowIf(p!=2);
        A<Button>("AddAlarm").Visibility=ShowIf(p!=1);
        A<Button>("AddAlarm").Background=Ink(p==2?"#285761":"#EBEFED");
        A<Button>("AddAlarm").Foreground=Ink(p==2?"#FFFFFF":"#254E54");
        A<Border>("Stats").Visibility=ShowIf(display && p==0 && hasToday);
        A<DockPanel>("Filters").Visibility=ShowIf(display && (p==1 || p==2));
        A<Border>("Timer").Visibility=ShowIf(display && p==3);
        A<Border>("Editor").Visibility=ShowIf(valid && editing!=null);
        A<StackPanel>("EditorActions").Visibility=ShowIf(valid && editing!=null);
        DateHint();
        string[] details={ DateTime.Now.ToString("M月d日  dddd",System.Globalization.CultureInfo.GetCultureInfo("zh-CN")),
            "查看所有任务，按时间或重要程度筛选。","管理单次提醒和重复提醒。","选择一项待办，或单独开始计时。","按本机日期回顾近七天的学习与工作。" };
        if(!InSettings) CenterHeader(assistantPages[p],details[p]);
        if(!valid) {
            AssistantFeedback(storageMessage,true);
            if(privateMode) {
                var privacy=SmallButton("打开隐私设置",delegate { Edit(true,3); });
                privacy.HorizontalAlignment=HorizontalAlignment.Left;
                rows.Children.Add(Card(new TextBlock { Text=storageMessage,TextWrapping=TextWrapping.Wrap }));
                rows.Children.Add(privacy);
                AssistantFeedback("退出无痕后，已保存的安排会重新显示。");
            }
            return;
        }
        if(editing!=null) {
            if(!InSettings) CenterHeader((editing.ContainsKey("id")?"编辑":"新建")+(Field(editing,"kind")=="task"?"待办":"提醒"),"来自"+assistantPages[p]);
            AssistantFeedback("安排仅保存在这台电脑上。");
            return;
        }
        A<TextBlock>("Left").Text=items.Count(i => (bool)i["today"] && i["done"]==null && Field(i,"kind")=="task").ToString();
        A<TextBlock>("Completed").Text=Field(week[0],"count");
        A<TextBlock>("Minutes").Text=(Convert.ToInt64(week[0]["ms"])/60000).ToString();
        if(p==0 && !hasToday) {
            AssistantFeedback("可以直接对我说「一分钟后提醒我喝水」。");
            var welcome=new StackPanel { Margin=new Thickness(12,30,12,28) };
            welcome.Children.Add(new TextBlock { Text="✦",Foreground=Ink("#B8873A"),FontSize=25,HorizontalAlignment=HorizontalAlignment.Center });
            welcome.Children.Add(new TextBlock { Text="今天还没有安排",FontSize=18,FontWeight=FontWeights.SemiBold,
                Margin=new Thickness(0,10,0,7),HorizontalAlignment=HorizontalAlignment.Center });
            welcome.Children.Add(new TextBlock { Text="记下要做的事，或约好提醒的时间。",Foreground=Ink("#607973"),HorizontalAlignment=HorizontalAlignment.Center });
            var actions=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,22,0,6) };
            actions.Children.Add(SmallButton("＋ 新建待办",delegate { EditItem(new Map{{"kind","task"}}); },true));
            actions.Children.Add(SmallButton("＋ 设置提醒",delegate { EditItem(new Map{{"kind","alarm"}}); }));
            foreach(Button b in actions.Children) { b.Padding=new Thickness(15,9,15,9); b.FontSize=14; b.Margin=new Thickness(5,0,5,0); }
            welcome.Children.Add(actions);
            rows.Children.Add(Card(welcome));
            var start=SmallButton(focus==null?"开始专注  →":"查看计时  →",delegate { A<ListBox>("Nav").SelectedIndex=3; });
            start.Background=System.Windows.Media.Brushes.Transparent;
            start.HorizontalAlignment=HorizontalAlignment.Center;
            start.Margin=new Thickness(0,4,0,0);
            rows.Children.Add(start);
            return;
        }
        string[] hints={"可以直接对我说「一分钟后提醒我喝水」。","只填日期、不填时间的待办不会响铃。","退出或休眠期间到期的事项，恢复后会一起提醒。","专注时暂停闲聊，提醒只显示文字。","暂停和休息不计入专注时长。"};
        AssistantFeedback(hints[p]);
        if(p==3) { RenderTimer(); return; }
        if(p==4) { RenderWeek(); return; }
        int state=A<ComboBox>("State").SelectedIndex, priority=A<ComboBox>("Importance").SelectedIndex;
        DateTime? date=A<DatePicker>("FilterDate").SelectedDate;
        foreach(var item in items.OrderByDescending(i=>(bool)i["pending"])) {
            bool task=Field(item,"kind")=="task", done=item["done"]!=null;
            if(p==0 && !(bool)item["today"] || p==1 && !task || p==2 && task && item["due"]==null) continue;
            if(p!=0 && (state>0 && (state==2)!=done || priority>0 && (priority==1)!=(Field(item,"priority")=="1") ||
                date.HasValue && Field(item,"date")!=date.Value.ToString("yyyy-MM-dd"))) continue;
            RenderItem(item,task,done);
        }
        if(rows.Children.Count==0) {
            var box=new StackPanel { Margin=new Thickness(10,38,10,38) };
            box.Children.Add(new TextBlock { Text="✦",Foreground=Ink("#BD8C40"),FontSize=23,HorizontalAlignment=HorizontalAlignment.Center });
            box.Children.Add(new TextBlock { Text=p==1?"没有符合条件的待办":"没有符合条件的提醒",
                FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,10,0,9),HorizontalAlignment=HorizontalAlignment.Center });
            box.Children.Add(new TextBlock { Text=p==1?"试着对我说「添加待办复习高数」。":"试着对我说「一分钟后提醒我喝水」。",
                Foreground=Ink("#627979"),FontSize=13,HorizontalAlignment=HorizontalAlignment.Center });
            rows.Children.Add(Card(box));
        }
    }
    Border Card(UIElement child) {
        return new Border { Style=(Style)Application.Current.Resources["Card"], Child=child };
    }
    void RenderItem(Map item,bool task,bool done) {
        var row=new DockPanel();
        var buttons=new StackPanel { Orientation=Orientation.Horizontal };
        DockPanel.SetDock(buttons,Dock.Right);
        row.Children.Add(buttons);
        bool due=(bool)item["pending"];
        if(due) {
            buttons.Children.Add(SmallButton("知道了",delegate { Act("ack",item); },true));
            buttons.Children.Add(SmallButton("延后 10 分",delegate { Act("snooze",item); }));
        } else if(task) {
            if(!done && focus==null) buttons.Children.Add(SmallButton("专注",delegate {
                A<ListBox>("Nav").SelectedIndex=3;
                A<ComboBox>("Mode").SelectedIndex=0;
                A<ComboBox>("Link").SelectedValue=item["id"];
            }));
            buttons.Children.Add(SmallButton(done?"重新打开":"完成",delegate { Act(done?"reopen":"done",item); },!done));
        } else if(!done && Field(item,"rule")!="once") buttons.Children.Add(SmallButton("跳过一次",delegate { Act("skip",item); }));
        buttons.Children.Add(SmallButton(done?"管理":"编辑",delegate { EditItem(item); }));
        var info=new StackPanel();
        bool high=Field(item,"priority")=="1";
        string title=Field(item,"title");
        info.Children.Add(new TextBlock { Text=(high?"★  ":"")+title, FontWeight=FontWeights.SemiBold,ToolTip=title,
            TextTrimming=TextTrimming.CharacterEllipsis,Foreground=Ink(done?"#69807A":high?"#996E2D":"#213F48") });
        int rule=Array.IndexOf(ruleKeys,Field(item,"rule"));
        string label=done?(task?"已完成":"已结束")+" · "+item["done"]:(due?"已到时间":task?"待办":"提醒")+
            (Field(item,"when")==""?"":"  ·  "+item["when"])+(rule>0?"  ·  "+ruleLabels[rule]:"");
        info.Children.Add(new TextBlock { Text=label, TextWrapping=TextWrapping.Wrap, FontSize=12,Margin=new Thickness(0,5,3,0),
            Foreground=Ink(due?"#A3622D":"#627979") });
        row.Children.Add(info);
        A<StackPanel>("Rows").Children.Add(Card(row));
    }

    void EditItem(Map item) {
        if(privateMode || storageMessage!="") return;
        editing=item;
        deleting=false;
        bool task=Field(item,"kind")=="task", done=Field(item,"done")!="";
        A<Button>("Delete").Visibility=ShowIf(item.ContainsKey("id"));
        A<Button>("Delete").Content="删除";
        A<Button>("Save").IsEnabled=!done;
        A<Button>("Save").Content=task?"保存待办":"保存提醒";
        A<Label>("Prompt").Content=task?"待办名称":"提醒内容";
        A<TextBox>("Subject").Text=Field(item,"title");
        A<TextBox>("Clock").Text=Field(item,"clock");
        DateTime date;
        A<DatePicker>("Date").SelectedDate=DateTime.TryParse(Field(item,"date"),out date)?date:
            task?(DateTime?)null:DateTime.Today;
        A<ComboBox>("Rule").SelectedIndex=Math.Max(0,Array.IndexOf(ruleKeys,Field(item,"rule")));
        A<CheckBox>("Priority").IsChecked=Field(item,"priority")=="1";
        A<TextBlock>("Help").Text=done?"已结束的事项可删除。待办可从列表中重新打开。":
            task?"时间可以留空。填写日期和时间后，会同时添加提醒。":"例如 08:30。每周提醒按所选日期对应的星期重复。";
        RenderAssistant();
        A<ScrollViewer>("Scroll").ScrollToTop();
        A<TextBox>("Subject").Focus();
    }
    void SaveItem() {
        if(editing==null || writing) return;
        var date=A<DatePicker>("Date").SelectedDate;
        string time=A<TextBox>("Clock").Text.Trim(), title=A<TextBox>("Subject").Text.Trim();
        if(title.Length==0 || time=="" && Field(editing,"kind")=="alarm" || time!="" && !date.HasValue) {
            AssistantFeedback("请填写名称。定时提醒需要完整的日期和时间。",true);
            return;
        }
        bool edit=editing.ContainsKey("id");
        savingItem=true;
        RequestAssistant(new { op=edit?"edit":"create",kind=editing["kind"], title,
            id=edit?editing["id"]:null,rev=edit?editing["rev"]:null,priority=A<CheckBox>("Priority").IsChecked==true?1:0,
            rule=ruleKeys[A<ComboBox>("Rule").SelectedIndex],clock=time,date=date.HasValue?date.Value.ToString("yyyy-MM-dd"):"" });
    }
    void RenderTimer() {
        bool active=focus!=null;
        var link=A<ComboBox>("Link");
        object selected=link.SelectedValue;
        link.Items.Clear();
        link.SelectedValuePath="Tag";
        link.Items.Add(new ComboBoxItem { Content="独立计时",Tag=0 });
        foreach(var i in items.Where(i=>Field(i,"kind")=="task" && i["done"]==null))
            link.Items.Add(new ComboBoxItem { Content=i["title"],Tag=i["id"] });
        link.SelectedValue=selected??0;
        if(link.SelectedIndex<0) link.SelectedIndex=0;
        A<StackPanel>("Setup").Visibility=ShowIf(!active);
        A<Button>("Finish").Visibility=ShowIf(active);
        A<Button>("Toggle").Content=!active?"开始计时":(bool)focus["running"]?"暂停":"继续";
        A<TextBlock>("TimerTitle").Text=!active?"一起专心做一件事吧":Field(focus,"mode")+
            (Field(focus,"title")!=""?"  ·  "+focus["title"]:"")+((bool)focus["running"]?"":"  ·  已暂停");
        UpdateClock();
    }
    void UpdateClock() {
        int goal;
        Int32.TryParse(A<TextBox>("Duration").Text,out goal);
        double left=Math.Min(480,Math.Max(0,goal))*60, ratio=0;
        focusStatus="";
        if(focus!=null) {
            double full=Convert.ToDouble(focus["goal"]);
            double elapsed=Convert.ToDouble(focus["spent"])+((bool)focus["running"]?clock.Elapsed.TotalMilliseconds-focusStart:0);
            ratio=Math.Min(1,elapsed/full);
            left=Math.Max(0,Math.Ceiling((full-elapsed)/1000));
            focusStatus=(bool)focus["running"]?Field(focus,"mode")+" "+(int)Math.Ceiling(left/60)+"分":"已暂停";
        }
        A<ProgressBar>("Progress").Value=ratio;
        A<TextBlock>("Countdown").Text=((int)left/60).ToString("00")+":"+((int)left%60).ToString("00");
        if(ready) Status(activity);
    }
    void RenderWeek() {
        var stack=new StackPanel();
        stack.Children.Add(new TextBlock { Text="近七日  ·  专注 "+(week.Sum(d=>Convert.ToInt64(d["ms"]))/60000)+" 分钟  ·  完成 "+week.Sum(d=>Convert.ToInt32(d["count"]))+" 项待办",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,9) });
        double max=Math.Max(60000,week.Max(d=>Convert.ToDouble(d["ms"])));
        foreach(var d in week) {
            var row=new DockPanel { Margin=new Thickness(0,7,0,7) };
            row.Children.Add(new TextBlock { Text=d==week[0]?"今天":Field(d,"date").Substring(5),Width=63 });
            double ms=Convert.ToDouble(d["ms"]);
            var count=new TextBlock { Text=(int)(ms/60000)+" 分钟     "+d["count"]+" 项",Width=143,TextAlignment=TextAlignment.Right };
            DockPanel.SetDock(count,Dock.Right);
            row.Children.Add(count);
            row.Children.Add(new ProgressBar { Value=ms,Maximum=max,Height=7,BorderThickness=new Thickness(0),Background=Ink("#EEF1E9"),
                Foreground=Ink(d==week[0]?"#BF9144":"#457871") });
            stack.Children.Add(row);
        }
        A<StackPanel>("Rows").Children.Add(Card(stack));
    }
    Map PendingItem() { return items.FirstOrDefault(i=>(bool)i["pending"]); }
    Map LinkedTask() {
        return finished==null?null:items.FirstOrDefault(i=>Equals(i["id"],finished["task"]) && i["done"]==null);
    }
    void AssistantAvailability() {
        if(sessionLocked || sleeping) {
            CloseCenter();
            HideReminder();
        }
        if(ready) Send("availability",sleeping?"sleep":sessionLocked?"lock":"ready");
    }
    bool CanReadReminder() {
        return CanStart() && !sessionLocked && !sleeping && !privateMode && !muted && !ttsOff && !inFocus &&
            !manualQuiet && companyState!="免打扰" && player==null && !WaitingVoice && reminder.IsVisible;
    }
    void HideReminder() {
        reminder.Hide();
        alertKey="";
        if(reminderVoice) { Send("silenceReminder"); StopVoice(); }
    }
    void ShowReminder() {
        Map item=PendingItem();
        if(sessionLocked || sleeping || privateMode || storageMessage!="" || finished==null && item==null) {
            HideReminder();
            return;
        }
        int count=items.Count(i=>(bool)i["pending"]);
        var task=LinkedTask();
        string key=finished!=null?"f"+finished["id"]:"a"+item["id"]+"-"+item["rev"];
        bool fresh=key!=alertKey;
        bool batch=alertKey.StartsWith("a") && key.StartsWith("a");
        if(fresh) HideReminder();
        alertKey=key;
        var caption=R<System.Windows.Documents.Run>("Caption");
        var later=R<Button>("Later");
        var ack=R<Button>("Ack");
        later.Visibility=Visibility.Visible;
        if(finished!=null) {
            caption.Text=Field(finished,"mode")+"结束";
            bool rest=Field(finished,"mode")=="休息";
            R<TextBlock>("Message").Text=task!=null?"辛苦了，「"+task["title"]+"」完成了吗？":
                rest?"休息结束了，我们继续吧。":"辛苦了，要休息 5 分钟吗？";
            later.Content=task!=null?"暂不完成":"休息 5 分钟";
            later.Visibility=ShowIf(!rest);
            ack.Content=task!=null?"完成待办":"知道了";
        } else {
            caption.Text=count>1?"有 "+count+" 项已到时间":"约好的时间到了";
            R<TextBlock>("Message").Text=Field(item,"title")+"\n"+Field(item,"when");
            later.Content="10 分钟后再提醒";
            ack.Content="知道了";
        }
        if(!fresh) return;
        var area=SystemParameters.WorkArea;
        reminder.Left=Math.Max(area.Left,Math.Min(area.Right-reminder.Width,pet.Left+(pet.Width-reminder.Width)/2));
        reminder.Top=Math.Max(area.Top,Math.Min(area.Bottom-reminder.Height,pet.Top-reminder.Height+30));
        reminder.Show();
        if(CanStart() && player==null && !inFocus) {
            TimedPose("happy",.48,4);
            if(puppet!=null) puppet.pose.Greet();
        }
        if(!batch && CanReadReminder()) { reminderVoice=true; Send("readReminder"); }
    }
}
