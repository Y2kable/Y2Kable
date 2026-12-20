using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

// Store changes as per-block additions and exclusions against the inherited schedule.
internal static class CommercialTimeAssignments
{
    public static CommercialLibrary Apply(CommercialLibrary library, string channel, IEnumerable<string> files, int mask)
    {
        if(mask < 0 || (mask & ~31) != 0) throw new ArgumentException("Invalid time blocks.");
        var ids=files.Distinct().ToArray();
        if(ids.Any(id=>!library.Items.Any(i=>i.Id==id))) throw new ArgumentException("A selected commercial is missing from the library.");
        if(ids.Length==0)return library;
        foreach(var block in CommercialSelections.Blocks)
        {
            if((mask & block)!=0)
            {
                var selection=CommercialSelections.Selection(CommercialSelections.Channel(library,channel),block);
                // Explicitly enabling selected files in a disabled block must not
                // revive the previously disabled collection of unrelated files.
                if(selection.Source=="disabled")library=CommercialSelections.Set(library,channel,block,new("manual"));
                library=CommercialSelections.Add(library,channel,block,ids);
            }
            else library=CommercialSelections.Remove(library,channel,block,ids);
        }
        return library;
    }
    // Change only the boxes the user touched. Other hours may be mixed or inherited.
    internal static CommercialLibrary EditBlocks(CommercialLibrary library, string channel, string[] files, int edited, int enabled)
    {
        foreach (var block in CommercialSelections.Blocks.Where(b => (edited & b)!=0))
        {
            var scheduled=CommercialSelections.Resolve(library,channel,block);
            bool turnOn=(enabled & block)!=0;
            var changed=files.Where(id => scheduled.Contains(id)!=turnOn).ToArray();
            if (changed.Length==0) continue;
            if (!turnOn)
            {
                library=CommercialSelections.Remove(library,channel,block,changed);
                continue;
            }
            var settings=CommercialSelections.Channel(library,channel);
            var selection=CommercialSelections.Selection(settings,block);
            if (selection.Source=="disabled")
            {
                if (channel!=CommercialSelections.GeneralId)
                    library=CommercialSelections.ExcludeGeneral(library,channel,settings.GeneralExcludedBlocks|block);
                library=CommercialSelections.Set(library,channel,block,new("manual"));
            }
            library=CommercialSelections.Add(library,channel,block,changed);
            // A shared file may be excluded or only air at other hours in General.
            // In that case the explicit channel check needs its own addition.
            var remaining=changed.Except(CommercialSelections.Resolve(library,channel,block)).ToArray();
            if (remaining.Length>0)
            {
                if (channel!=CommercialSelections.GeneralId)
                {
                    var exclusions=CommercialSelections.Channel(library,channel).GeneralFileExclusions;
                    foreach (var group in remaining.GroupBy(id=>exclusions.GetValueOrDefault(id)&~block))
                        library=CommercialSelections.ExcludeGeneralFiles(library,channel,group,group.Key);
                }
                selection=CommercialSelections.Selection(CommercialSelections.Channel(library,channel),block);
                library=CommercialSelections.Set(library,channel,block,selection with{Additions=selection.Added.Union(remaining).ToArray(),Exclusions=selection.Excluded.Except(remaining).ToArray()});
            }
        }
        return library;
    }
    public static Dictionary<string,int> Masks(CommercialLibrary library,string channel)
    {
        var result=new Dictionary<string,int>();
        foreach(var block in CommercialSelections.Blocks)
            foreach(var id in CommercialSelections.Resolve(library,channel,block))result[id]=result.GetValueOrDefault(id)|block;
        return result;
    }
    public static Dictionary<string,string> Origins(CommercialLibrary library,string channel)
    {
        var shared=CommercialSelections.GeneralItems(library);
        var own=channel==CommercialSelections.GeneralId?new HashSet<string>():CommercialSelections.Blocks.SelectMany(b=>CommercialSelections.Resolve(library,channel,b,false)).ToHashSet();
        return library.Items.ToDictionary(i=>i.Id,i=>channel==CommercialSelections.GeneralId?"General":shared.Contains(i.Id)?(own.Contains(i.Id)?"General + channel":"General"):"Channel only");
    }
    public static string Describe(int mask)=>mask==31?"All day":mask==0?"Not scheduled":string.Join(", ",CommercialSelections.Blocks.Select((b,i)=>(b,i)).Where(x=>(mask&x.b)!=0).Select(x=>ChannelBranding.BlockLabels[x.i].Split('·')[0].Trim()));
}

// Shared checkbox behavior for channel files, library assignments and playlists.
internal sealed class CommercialTimePicker : WrapPanel
{
    internal readonly CheckBox All=new(){Content="All day",Foreground=Brushes.White,Margin=new(0,4,18,8)};
    internal readonly CheckBox[] Times=ChannelBranding.BlockLabels.Select(label=>new CheckBox{Content=label,Foreground=Brushes.White,Margin=new(0,4,18,8)}).ToArray();
    bool updating;
    public event Action? Changed;
    public int Mask=>Times.Select((box,i)=>box.IsChecked==true?1<<i:0).Aggregate(0,(a,b)=>a|b);
    internal int EditedBlocks { get; private set; }
    public bool Mixed=>Times.Any(b=>b.IsChecked is null);
    public CommercialTimePicker()
    {
        Children.Add(All);foreach(var box in Times)Children.Add(box);
        All.Click+=(_,_)=>{if(updating)return;EditedBlocks=DaypartPolicy.All;SetMasks([All.IsChecked==true?31:0]);Changed?.Invoke();};
        foreach(var box in Times)box.Click+=(_,_)=>{if(updating)return;EditedBlocks=1<<Array.IndexOf(Times,box);updating=true;All.IsChecked=Mixed?null:Mask==31;updating=false;Changed?.Invoke();};
    }
    public void SetMasks(IEnumerable<int> values)
    {
        var masks=values.ToArray();updating=true;
        for(int i=0;i<Times.Length;i++)Times[i].IsChecked=masks.Length==0?false:masks.All(m=>(m&(1<<i))!=0)?true:masks.All(m=>(m&(1<<i))==0)?false:null;
        All.IsChecked=Mixed?null:Mask==31;updating=false;
    }
}
