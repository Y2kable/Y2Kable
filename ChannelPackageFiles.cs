using System.Security.Cryptography;
using System.Text.Json;

namespace Y2Kable.Sharing;

// These are user-retained package folders. No channel database or service is opened here.
internal static class ChannelPackageFiles
{
    internal static readonly Guid Atlas = new("a65b6e5f-c8bf-588e-b1d4-1cb1dcbfa1d2");
    internal static readonly Guid[] AtlasSources = [
        new("a474df9f-13cc-53fc-8c77-952c55286707"), new("60ea4d74-fcfc-5b78-be96-3a165ba144c0"),
        new("52244fdd-23c1-5c76-bffc-ba554db1836e")];
    internal static readonly (Guid Vin, Guid[] Sources, string Name)[] Dependencies = [
        (Atlas, AtlasSources, "Atlas"),
        (new("3e4da960-1d34-56ce-9011-72db0c6bc26a"), [new("6cb62d38-9fb0-5be7-845e-a63910f573a0"),new("a8f2ca88-a5a4-4f96-a3e7-dac4b0dbaeac")], "Y2K Kids"),
        (new("583a9539-c615-59dd-a743-1619498fd799"), [new("b72fb31c-77b4-4b90-9a21-95306c27c3ef")], "Cartoon Clubhouse Max")
    ];
    internal sealed record Part(string Relative,string Source,string? Hash=null);
    static void NoLinks(string path)
    {
        for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
            if((Directory.Exists(p)||File.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Choose the actual channel package folder.");
    }
    static string Hash(string file){using var stream=File.OpenRead(file);return Convert.ToHexString(SHA256.HashData(stream));}
    internal static string RetainFolder(string hostRoot,string package,CancellationToken token)
    {
        var parts=new List<Part>{new("channel.json",Path.Combine(package,"channel.json"))};
        foreach(var name in new[]{"Images","Media"}){
            var folder=Path.Combine(package,name);
            if(!Directory.Exists(folder))continue;
            NoLinks(folder);
            foreach(var file in Directory.EnumerateFiles(folder,"*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false}))
                parts.Add(new(Path.GetRelativePath(package,file),file));
        }
        return Retain(hostRoot,parts,token);
    }
    internal static void RetainInstalled(string hostRoot,string server,CancellationToken token)
    {
        var seeds=Path.Combine(server,"Starter Channels");
        if(!Directory.Exists(seeds))return;
        foreach(var p in Directory.EnumerateDirectories(seeds))
            if(File.Exists(Path.Combine(p,"channel.json")))RetainFolder(hostRoot,p,token);
    }
    internal static string Retain(string hostRoot,IReadOnlyList<Part> parts,CancellationToken token)
    {
        var manifest=parts.Single(p=>p.Relative=="channel.json");
        NoLinks(manifest.Source);
        using var manifestStream=File.OpenRead(manifest.Source);
        using var doc=JsonDocument.Parse(manifestStream);
        var record=doc.RootElement;
        var version=record.TryGetProperty("ChannelVin",out var guid)&&guid.ValueKind==JsonValueKind.String;
        var id=(version?guid:record.GetProperty("SourceChannel")).GetGuid();
        var label=version?"v"+record.GetProperty("ChannelVersion").GetInt32():"legacy";
        var name=string.Concat((record.GetProperty("Name").GetString()??"Channel").Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c)).Trim().TrimEnd('.');
        var shelf=Path.Combine(hostRoot,"Custom Channels");NoLinks(shelf);Directory.CreateDirectory(shelf);
        // Prefix reserved DOS device names as well (e.g. CON).
        var stem=$"Channel - {name[..Math.Min(name.Length,64)]} - {label} ({id:D})";
        var inputs=parts.Select(p=>{
            token.ThrowIfCancellationRequested();NoLinks(p.Source);
            if(Path.IsPathRooted(p.Relative)||p.Relative.Contains(':')||p.Relative.Split('/','\\').Any(s=>s is "" or "." or ".."))
                throw new IOException("Invalid channel package file.");
            var hash=p.Hash??Hash(p.Source);
            return (p,hash);
        }).ToArray();
        var stage=Path.Combine(shelf,"."+Guid.NewGuid().ToString("N")+".tmp");
        try{
            for(int n=1;;n++){
                token.ThrowIfCancellationRequested();
                var dest=Path.Combine(shelf,n==1?stem:stem+" ("+n+")");NoLinks(dest);
                if(Directory.Exists(dest)){
                    // A locally edited edition is left alone. Repeated installs reuse identical copies.
                    if(inputs.All(x=>{var file=Path.Combine(dest,x.p.Relative);NoLinks(file);return File.Exists(file)&&Hash(file).Equals(x.hash,StringComparison.OrdinalIgnoreCase);}))return dest;
                    continue;
                }
                if(!Directory.Exists(stage)){
                    Directory.CreateDirectory(stage);
                    foreach(var (part,hash) in inputs){
                        token.ThrowIfCancellationRequested();
                        var file=Path.Combine(stage,part.Relative);Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                        File.Copy(part.Source,file);
                        if(!Hash(file).Equals(hash,StringComparison.OrdinalIgnoreCase))throw new IOException("Channel package changed while being copied.");
                    }
                }
                try{Directory.Move(stage,dest);return dest;}
                catch(IOException) when(Directory.Exists(dest)){n--;}
            }
        }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
    }
}
