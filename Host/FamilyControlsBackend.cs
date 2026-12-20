using System.IO;
using System.Text.Json;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;

public interface IFamilyControlsBackend
{
    bool IsLive {get;}
    FamilyServerSnapshot Read();
    FamilyServerSnapshot Save(FamilySettings settings,string revision);
}
public sealed class LocalFamilyControlsBackend(FamilySettingsStore store):IFamilyControlsBackend
{
    public bool IsLive=>false;
    public FamilyServerSnapshot Read(){var server=store.EnsureServerProfile();return new(store.Load(),server,[]);}
    public FamilyServerSnapshot Save(FamilySettings settings,string revision)=>new(store.Save(settings,revision),store.ReadServerIdentity()!,[]);
}
public sealed class ServerFamilyControlsBackend(string pipeName):IFamilyControlsBackend
{
    public bool IsLive=>true;
    public Task<FamilyServerSnapshot> Report(FamilyPlayerReport report)=>FamilyPipeProtocol.Call(pipeName,new("player",Player:report));
    public FamilyServerSnapshot Read()=>FamilyPipeProtocol.Call(pipeName,new("get")).GetAwaiter().GetResult();
    public FamilyServerSnapshot Save(FamilySettings settings,string revision)=>FamilyPipeProtocol.Call(pipeName,new("save",settings,revision)).GetAwaiter().GetResult();
}
public static class FamilyControlsBackend
{
    public static IFamilyControlsBackend Installed()
    {
        var registration=Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath())!,"portal-service.json");
        if(!File.Exists(registration))return new LocalFamilyControlsBackend(new());
        using var service=JsonDocument.Parse(File.ReadAllText(registration));
        var path=service.RootElement.GetProperty("Configuration").GetString()!;
        using var config=JsonDocument.Parse(File.ReadAllText(path));
        var state=config.RootElement.TryGetProperty("ClientStatePath",out var value)?value.GetString():null;
        if(string.IsNullOrWhiteSpace(state))state=Path.Combine(Path.GetDirectoryName(path)!,"ClientConnections");
        return new ServerFamilyControlsBackend(FamilyPipeProtocol.Name(state));
    }
}
