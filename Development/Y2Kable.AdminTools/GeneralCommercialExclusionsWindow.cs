using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;

public sealed class GeneralCommercialExclusionsWindow : MetadataEditorWindow
{
    public CommercialLibrary Result{get;private set;}
    internal readonly ComboBox Mode=new(){MinWidth=300,Margin=new(0,0,0,12)};
    internal readonly Dictionary<string,CommercialTimePicker> Pickers=[];
    readonly string[] selected;
    bool loading;
    public GeneralCommercialExclusionsWindow(CommercialLibrary library,IReadOnlyDictionary<string,string> channels,string[] selected)
        :base("General commercial exclusions","Checked times exclude General filler items. Channel-specific ads remain available.",940,710)
    {
        Result=library;this.selected=selected;
        var panel=new StackPanel();Body.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Mode.Items.Add("Entire General pool · including future ads");
        if(selected.Length>0)Mode.Items.Add($"Only the {selected.Length} selected filler items");
        panel.Children.Add(Mode);
        foreach(var c in channels.Where(c=>c.Key!=CommercialSelections.GeneralId).Concat(library.Channels.Where(c=>!channels.ContainsKey(c.ChannelId)).Select(c=>new KeyValuePair<string,string>(c.ChannelId,c.ChannelId))))
        {
            var row=new StackPanel{Margin=new(0,0,0,14)};
            row.Children.Add(new TextBlock{Text=c.Value,FontWeight=FontWeights.Bold,Foreground=Brushes.White});
            var picker=new CommercialTimePicker();Pickers[c.Key]=picker;row.Children.Add(picker);panel.Children.Add(row);
            picker.Changed+=()=>
            {
                if(loading)return;
                if(Mode.SelectedIndex==0)Result=CommercialSelections.ExcludeGeneral(Result,c.Key,picker.Mask);
                else
                {
                    // Mixed boxes preserve each file's previous choice until explicitly changed.
                    foreach(var id in this.selected)
                    {
                        int mask=CommercialSelections.Channel(Result,c.Key).GeneralFileExclusions.GetValueOrDefault(id);
                        for(int i=0;i<5;i++)if(picker.Times[i].IsChecked is bool value)mask=value?mask|(1<<i):mask&~(1<<i);
                        Result=CommercialSelections.ExcludeGeneralFiles(Result,c.Key,[id],mask);
                    }
                }
            };
        }
        Mode.SelectionChanged+=(_,_)=>Load();Mode.SelectedIndex=0;
        Footer.Children.Add(Button("Save exclusions",()=>{CommercialSelections.Validate(Result);DialogResult=true;}));
    }
    void Load()
    {
        loading=true;
        foreach(var entry in Pickers)
        {
            var c=CommercialSelections.Channel(Result,entry.Key);
            entry.Value.SetMasks(Mode.SelectedIndex==0?[c.GeneralExcludedBlocks]:selected.Select(id=>c.GeneralFileExclusions.GetValueOrDefault(id)));
        }
        loading=false;
    }
}
