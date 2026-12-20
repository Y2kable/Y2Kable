using System.Text.Json;

namespace Y2Kable.Core;

// Labels are deliberately outside the playbook: changing a label never invokes scheduling.
public sealed class ScheduledEventNames(string? path = null)
{
    private readonly string _path = path ?? Path.Combine(Y2KableRuntimeConfig.Load().LibraryRoot, "Scheduler", "event-names.json");
    public Dictionary<string,string> Load() => File.Exists(_path)
        ? JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(_path)) ?? new() : new();
    public static string Key(string channel,string id) => channel + "/" + id;
    public void Save(string channel,string id,string name)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var gate=new FileStream(_path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var names=Load();
        // Empty is a meaningful override: use the content name even for a previously named custom event.
        names[Key(channel,id)]=name.Trim();
        var temp=_path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(names,new JsonSerializerOptions{WriteIndented=true}));File.Move(temp,_path,true); }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
    public static string FromContent(IEnumerable<(string Show,string Title,bool Movie)> content)
    {
        var parts=content.Select(c=>(Text:c.Movie?c.Title:c.Show,c.Movie)).Where(c=>!string.IsNullOrWhiteSpace(c.Text)).Distinct().ToArray();
        return parts.Length==0 ? "Scheduled event" : string.Join(parts.Any(p=>p.Movie)&&parts.Any(p=>!p.Movie)?" → ":" + ",parts.Select(p=>p.Text));
    }
    public static bool IsPlaceholder(string? name,string channelName) => string.IsNullOrWhiteSpace(name) || name is "New event" or "Automatic event" || name==channelName+" event";
}
