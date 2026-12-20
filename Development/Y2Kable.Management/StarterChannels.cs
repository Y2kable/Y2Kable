using System.Text.Json;
using System.Text.Json.Nodes;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;

public sealed record StarterChannelReceipt(string Identity,string ChannelId,bool Complete)
{
    public bool OriginRecorded {get;init;}
}

public sealed partial class ChannelManagerService
{
    public Task ProvisionXtremeAsync(string seed) => ProvisionStarterAsync(seed,"Xtreme","xtreme-v1",true);
    public Task ProvisionPixelAsync(string seed) => ProvisionStarterAsync(seed,"PIXEL","pixel-v1",false);
    public Task ProvisionCartoonClubhouseAsync(string seed) => ProvisionStarterAsync(seed,"Cartoon Clubhouse","cartoon-clubhouse-archive-v1",false);

    private async Task ProvisionStarterAsync(string seed,string name,string identity,bool hidden)
    {
        EnsureSharingFolders();
        if(!File.Exists(Path.Combine(seed,"channel.json")))return;
        var state=Path.Combine(SharingRoot,"Data","Starter channels");Directory.CreateDirectory(state);
        var path=Path.Combine(state,identity+".json");
        using var gate=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var receipt=File.Exists(path)?JsonSerializer.Deserialize<StarterChannelReceipt>(File.ReadAllText(path)):null;
        if(receipt is {Complete:true,OriginRecorded:true})return;
        void Save(StarterChannelReceipt value){var tmp=path+".tmp";File.WriteAllText(tmp,JsonSerializer.Serialize(value));File.Move(tmp,path,true);}
        var package=ReadPackage(seed);
        var seedVideos=(package.Branding.Archive?.Videos??[]).Select(v=>v.Id).ToHashSet();
        var choices=await CloneChoicesAsync();
        bool HasSeedContent(string id) => Branding.Load(id)?.Archive?.Videos.Any(v=>seedVideos.Contains(v.Id))==true;
        var existingId=receipt?.ChannelId;
        if(receipt is null)
        {
            existingId=choices.FirstOrDefault(c=>c.Id==package.SourceChannel && c.Name.Equals(name,StringComparison.OrdinalIgnoreCase) && HasSeedContent(c.Id!))?.Id
                ??choices.FirstOrDefault(c=>c.Name.Equals(name,StringComparison.OrdinalIgnoreCase) && HasSeedContent(c.Id!) &&
                    (identity!="cartoon-clubhouse-archive-v1" || IsImportedChannel(c.Id!,Branding.Load(c.Id!))))?.Id;
        }
        if(existingId is not null && choices.Any(c=>c.Id==existingId) && Branding.Load(existingId) is not null)
        {
            if(HasSeedContent(existingId))
            {
                await RecordStarterOriginAsync(existingId,name,seedVideos);
                CopyStarterPackage(seed,name,package);
            }
            Save(new(identity,existingId,true){OriginRecorded=true});return;
        }
        if(receipt is {Complete:true}){Save(receipt with{OriginRecorded=true});return;}
        if(receipt is not null && choices.Any(c=>c.Id==receipt.ChannelId) && Branding.Load(receipt.ChannelId) is null)
        {using var abandoned=await _http.DeleteAsync("/api/channels/"+receipt.ChannelId);abandoned.EnsureSuccessStatusCode();}
        CopyStarterPackage(seed,name,package);
        receipt??=new(identity,Guid.NewGuid().ToString(),false);Save(receipt);
        var selected=await PrepareCustomChannelAsync(seed);
        var actual=await ImportPackageAsync(selected,new(name,selected.SuggestedNumber,package.Description,hidden,package.HideDuringKidMode,package.Branding),receipt.ChannelId,created=>{receipt=receipt with{ChannelId=created};Save(receipt);},requirePackagedMedia:true);
        Save(receipt with{ChannelId=actual,Complete=true,OriginRecorded=true});
    }

    private async Task RecordStarterOriginAsync(string id,string name,HashSet<string> seedVideos)
    {
        await ProgramImportService.MutationGate.WaitAsync();
        try
        {
            var branding=Branding.Load(id);
            if(branding?.Archive is not {} archive)return;
            var origin=new ChannelImportOrigin(Guid.Parse(id),name);
            if(archive.Videos.Any(v=>v.ImportOrigin is null && seedVideos.Contains(v.Id)))
                Branding.Save(id,branding with{Archive=archive with{Videos=archive.Videos.Select(v=>v.ImportOrigin is null && seedVideos.Contains(v.Id)?v with{ImportOrigin=origin}:v).ToArray()}},branding.Revision);
            var policy=ReadPolicy(id)??new JsonObject{["id"]=id,["hideDuringKidMode"]=false};
            if(policy["importedChannel"]?.GetValue<bool>()==true)return;
            policy["importedChannel"]=true;
            Directory.CreateDirectory(_root);
            var path=PolicyPath(id);var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllText(temp,policy.ToJsonString());File.Move(temp,path,true);
        }
        finally{ProgramImportService.MutationGate.Release();}
    }

    private void CopyStarterPackage(string seed,string name,CustomChannelPackage package)
    {
        var destination=Path.Combine(SharingRoot,"Custom Channels",name);
        if(Directory.Exists(destination))return;
        var temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";Directory.CreateDirectory(Path.Combine(temporary,"Images"));
        try
        {
            File.Copy(Path.Combine(seed,"channel.json"),Path.Combine(temporary,"channel.json"));
            foreach(var asset in package.Branding.Assets.Append(package.LogoAsset).OfType<string>().Distinct())
            {
                var source=Path.Combine(seed,"Images",asset);if(File.Exists(source))File.Copy(source,Path.Combine(temporary,"Images",asset));
            }
            var media=package.Filler.Where(f=>f.ArchiveSource is null).Select(f=>f.Path)
                .Concat(AttachedBumpers(package.Branding).Where(b=>b.ArchiveSource is null).Select(b=>b.Asset)).Distinct();
            foreach(var asset in media)
            {
                var target=new NetworkBumperAssets(Path.Combine(temporary,"Media")).PathFor(asset);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(PackageMedia(seed,asset),target);
            }
            ReadPackage(temporary);Directory.Move(temporary,destination);
        }
        finally{if(Directory.Exists(temporary))Directory.Delete(temporary,true);}
    }
}
