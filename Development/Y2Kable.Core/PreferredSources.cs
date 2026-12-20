using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace Y2Kable.Core;

public sealed record PreferredProgram(string Channel,string Key,string Name,string Label);
public sealed class PreferredSources
{
    readonly Dictionary<string,PreferredProgram> choices=new(StringComparer.OrdinalIgnoreCase);
    readonly string root;
    readonly string? snapshot;
    public string PathName=>Path.Combine(root,"On Demand","preferences.json");
    PreferredSources(string folder)
    {
        root=folder;
        if(!File.Exists(PathName))return;
        snapshot=File.ReadAllText(PathName);
        foreach(var row in JsonSerializer.Deserialize<PreferredProgram[]>(snapshot)??[])choices[row.Name.Trim()]=row;
    }
    public static PreferredSources Load(string root)=>new(root);
    public string Encode()=>JsonSerializer.Serialize(choices.Values);
    public static string Name(ArchiveVideo v)=>string.IsNullOrWhiteSpace(v.Show)?v.Item:v.Show;
    static string Key(ArchiveVideo v)=>string.IsNullOrEmpty(v.ProgramKey)
        ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Name(v)))).ToLowerInvariant():v.ProgramKey;
    public PreferredProgram? Find(string name)=>choices.GetValueOrDefault(name.Trim());
    public bool IsChoice(string channel,ArchiveVideo video)=>Find(Name(video)) is {} row && row.Channel==channel && row.Key==Key(video);
    public bool RemoveChannel(string channel){
        var removed=choices.Values.Where(x=>x.Channel==channel).ToArray();
        foreach(var x in removed)choices.Remove(x.Name.Trim());return removed.Length>0;
    }
    public void Set(string channel,string label,string oldName,string oldKey,ArchiveVideo? selected,bool preferred)
    {
        var old=Find(oldName);
        bool mine=old?.Channel==channel && old.Key==oldKey;
        if(!mine && (!preferred||selected==null))return;
        using var gate=new FileStream(Path.Combine(root,"settings.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if((File.Exists(PathName)?File.ReadAllText(PathName):null)!=snapshot)
            throw new IOException("Preferred sources changed. Reopen this Program and try again.");
        if(mine)choices.Remove(oldName.Trim());
        if(preferred && selected!=null){
            var name=Name(selected).Trim();
            choices[name]=new(channel,Key(selected),name,label);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        string tmp=PathName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(tmp,Encode());File.Move(tmp,PathName,true);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public IEnumerable<(string Channel,ArchiveVideo Video)> Filter((string Channel,ArchiveVideo Video)[] eligible)
    {
        if(choices.Count==0)return eligible;
        var active=eligible.Where(x=>IsChoice(x.Channel,x.Video)).Select(x=>Name(x.Video).Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return eligible.Where(x=>!active.Contains(Name(x.Video).Trim())||IsChoice(x.Channel,x.Video));
    }
}
