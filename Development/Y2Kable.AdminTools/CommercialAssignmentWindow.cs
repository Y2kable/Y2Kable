using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class CommercialAssignmentWindow : MetadataEditorWindow
{
    readonly string[] files;
    readonly Dictionary<string,(CheckBox Channel, CommercialTimePicker Times)> rows = [];
    public CommercialLibrary Result { get; private set; }

    public CommercialAssignmentWindow(JsonArray channels, CommercialLibrary library, string[] selected)
        : base("Commercial assignments", $"{selected.Length} selected · Check a channel to assign filler. Uncheck it to stop airing it there. A dash means the selected files differ.", 830, 660, false)
    {
        Result = library;
        files = selected;
        var list = new StackPanel();
        Body.Children.Add(new ScrollViewer { Content=list, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        AddRow(list, CommercialSelections.GeneralId, "General filler items · all current and future channels");
        foreach (var channel in channels.OrderBy(c => c!["number"]!.GetValue<int>()))
            AddRow(list, channel!["id"]!.ToString(), $"{channel["number"]} · {channel["name"]}");

        Footer.Children.Add(Button("Apply to Selected", () => DialogResult=true));
    }

    void AddRow(StackPanel list, string id, string label)
    {
        var channel = new CheckBox { Content=label, Foreground=Brushes.White, FontWeight=FontWeights.Bold };
        var times = new CommercialTimePicker { Margin=new Thickness(22,2,0,0) };
        var panel = new StackPanel { Margin=new Thickness(0,4,0,6) };
        panel.Children.Add(channel);
        panel.Children.Add(times);
        list.Children.Add(panel);
        rows.Add(id,(channel,times));
        Refresh(id);
        channel.Click += (_,_) => Change(id, DaypartPolicy.All, channel.IsChecked==true ? DaypartPolicy.All : 0);
        times.Changed += () => Change(id, times.EditedBlocks, times.Mask);
    }

    void Refresh(string channel)
    {
        var assignments = CommercialTimeAssignments.Masks(Result,channel);
        var masks = files.Select(id => assignments.GetValueOrDefault(id)).ToArray();
        var row = rows[channel];
        row.Channel.IsChecked = masks.All(m => m!=0) ? true : masks.Any(m => m!=0) ? null : false;
        row.Times.SetMasks(masks);
        row.Times.Visibility = row.Channel.IsChecked==false ? Visibility.Collapsed : Visibility.Visible;
    }

    void Change(string channel, int blocks, int enabled)
    {
        Result = CommercialTimeAssignments.EditBlocks(Result,channel,files,blocks,enabled);
        if (channel==CommercialSelections.GeneralId)
            foreach (var id in rows.Keys) Refresh(id);
        else
            Refresh(channel);
    }
}
