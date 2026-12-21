using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Map = System.Collections.Generic.Dictionary<string, object>;

partial class Desktop {
    object[] entries = new object[0];
    string memoryError = "", confirmAction = "";
    int editingId;
    void BindMemory() {
        S<ComboBox>("MemoryFilter").SelectionChanged+=delegate { FilterMemory(); };
        S<TextBox>("SearchMemory").TextChanged+=delegate { FilterMemory(); };
        S<ListBox>("MemoryList").SelectionChanged+=delegate {
            int i=S<ListBox>("MemoryList").SelectedIndex;
            if(i>=0) EditMemory(filtered[i]);
        };
        S<Button>("NewMemory").Click+=delegate { EditMemory(null); };
        S<Button>("CancelMemory").Click+=delegate { BrowseMemory(false); };
        S<Button>("Save").Click+=delegate {
            if(!CanStart()) {Feedback("请先结束当前对话。",true);return;}
            ResetConfirmation();
            Send("save",new {id=editingId,kind=S<ComboBox>("EntryKind").SelectedValue,
                day=S<TextBox>("EntryDay").Text.Trim(),text=S<TextBox>("EntryText").Text.Trim()});
        };
        S<Button>("RemoveMemory").Click+=delegate { ConfirmMemory("remove","RemoveMemory","删除这条记忆和包含原文的最近对话？"); };
        S<Button>("ClearHistory").Click+=delegate { ConfirmMemory("clearHistory","ClearHistory","只清空最近对话，保留用户档案和事件。"); };
        S<Button>("Erase").Click+=delegate { ConfirmMemory("clear","Erase","清空档案、事件、最近对话和相处进度？旧版备份保留。"); };
        S<Button>("ResetBond").Click+=delegate { ConfirmMemory("resetBond","ResetBond","确认重置情绪和相处进度？保留对话和记忆。"); };
    }

    void ResetConfirmation() {
        confirmAction="";
        S<Button>("RemoveMemory").Content="删除此条";
        S<Button>("ClearHistory").Content="清空最近对话";
        S<Button>("Erase").Content="清空全部记忆";
        S<Button>("ResetBond").Content="重置相处进度";
    }
    void ConfirmMemory(string action,string button,string prompt) {
        if(!CanStart()) {Feedback("请先结束当前对话。",true);return;}
        if(confirmAction==action) {
            ResetConfirmation();
            Send(action,new {id=editingId});
            return;
        }
        ResetConfirmation();
        confirmAction=action;
        S<Button>(button).Content=action=="remove"?"确认删除":action=="resetBond"?"确认重置":"确认清空";
        Feedback(prompt,true);
    }

    readonly List<Map> filtered=new List<Map>();
    void FilterMemory() {
        ResetConfirmation();
        string term=S<TextBox>("SearchMemory").Text.Trim();
        int filter=S<ComboBox>("MemoryFilter").SelectedIndex;
        S<TextBlock>("SearchHint").Visibility=term.Length==0?Visibility.Visible:Visibility.Hidden;
        var list=S<ListBox>("MemoryList");
        list.Items.Clear();
        filtered.Clear();
        foreach(Map row in entries) {
            string kind=(string)row["kind"], text=(string)row["text"], day=(string)row["day"];
            if(filter==1 && kind=="event" || filter==2 && kind!="event") continue;
            if((day+" "+text).IndexOf(term,StringComparison.OrdinalIgnoreCase)<0) continue;
            filtered.Add(row);
            list.Items.Add(new {
                Kind=kind=="name"?"称呼":kind=="profile"?"档案":"事件",
                Tint=kind=="name"?"#F7E8CA":kind=="profile"?"#E4F0E9":"#E9EDF7",
                Text=text, Stamp=row["source"]+" · "+day
            });
        }
        S<TextBlock>("MemoryCount").Text=filtered.Count+" / "+entries.Length+" 条记忆";
        S<TextBlock>("MemoryEmpty").Text=filtered.Count!=0?"":entries.Length>0?"没有匹配的记忆，试试其他关键词。":
            "还没有长期记忆\n试着告诉我「以后叫我小林」或「我喜欢曲奇」。";
    }

    void BrowseMemory(bool reset) {
        editingId=0;
        S<TextBox>("EntryText").Clear();
        S<StackPanel>("MemoryEditor").Visibility=Visibility.Collapsed;
        S<StackPanel>("MemoryBrowser").Visibility=privateMode || memoryError!=""?Visibility.Collapsed:Visibility.Visible;
        S<TextBlock>("MemoryIntro").Text=privateMode?"无痕模式已开启。关闭无痕并保存后，才能访问本机记忆。":
            memoryError!=""?memoryError:"保存在本机。普通在线对话会附带称呼和最多 3 条相关记忆，每条最多 120 字。";
        if(reset) {
            S<TextBox>("SearchMemory").Clear();
            S<ComboBox>("MemoryFilter").SelectedIndex=0;
        }
        FilterMemory();
        if(S<ListBox>("Categories").SelectedIndex==4) Feedback("点击一条记忆即可查看、修改或删除。",false);
    }

    void EditMemory(Map row) {
        ResetConfirmation();
        bool add=row==null;
        editingId=add?0:Convert.ToInt32(row["id"]);
        S<StackPanel>("MemoryBrowser").Visibility=Visibility.Collapsed;
        S<StackPanel>("MemoryEditor").Visibility=Visibility.Visible;
        S<TextBlock>("EntryTitle").Text=add?"新增记忆":"编辑记忆";
        S<ComboBox>("EntryKind").SelectedValue=add?(S<ComboBox>("MemoryFilter").SelectedIndex==2?"event":"profile"):row["kind"];
        S<TextBox>("EntryDay").Text=add?DateTime.Now.ToString("yyyy-MM-dd"):(string)row["day"];
        S<TextBox>("EntryText").Text=add?"":(string)row["text"];
        S<Button>("RemoveMemory").Visibility=add?Visibility.Collapsed:Visibility.Visible;
        S<TextBlock>("EntryHint").Text=add?"每次添加一条。请勿填写账号、密码等敏感信息。":"修改或删除时，同时移除包含这条记忆原文的最近对话。";
        Feedback("记录日期用于理解「明天」等相对时间。",false);
        S<TextBox>("EntryText").Focus();
    }

    void MemorySaved(Map result) {
        string action=(string)result["action"];
        entries=(object[])result["entries"];
        if((bool)result["resetChat"]) {
            StopVoice();
            History((object[])result["history"],(string)result["name"]);
        }
        if(action=="resetBond") StopVoice();
        ApplyFeeling((Map)result["relationship"]);
        BrowseMemory(action=="save" || action=="clear");
        Feedback(action=="resetBond"?"已回到初识，对话和记忆已保留。":
            action=="clear"?"当前数据库已清空。":action=="clearHistory"?"已清空最近对话，长期记忆和相处进度已保留。":
            action=="remove"?"已删除记忆。":"记忆已保存。",false);
    }
}
