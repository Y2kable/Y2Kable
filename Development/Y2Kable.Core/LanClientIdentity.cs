using System.Text.Json;
namespace Y2Kable;

public static class LanClientIdentity
{
    public static string GetOrCreate(string dataRoot,ConnectionSettings? saved=null)
    {
        var path=Path.Combine(dataRoot,"client-identity.json");
        if(saved?.ClientId is {} known)return Validate(known);
        // Preserve an older paired PC's exact identity and therefore its Host profile.
        string? id=null;
        if(!string.IsNullOrEmpty(saved?.ProtectedToken)){
            var token=PairedHostAccess.Unprotect(saved.ProtectedToken);
            if(token.Length==97&&token[32]=='.')id=Validate(token[..32]);
        }
        if(File.Exists(path)){
            var stored=JsonSerializer.Deserialize<Identity>(File.ReadAllText(path))??throw new InvalidDataException("Client identity is unreadable. The file was preserved.");
            return id??Validate(stored.Id);
        }
        // Recover the public ID of an interrupted legacy setup without requesting a code.
        var enrollment=Path.Combine(dataRoot,"enrollment.json");
        if(id is null&&File.Exists(enrollment)){
            using var json=JsonDocument.Parse(File.ReadAllText(enrollment));
            if(json.RootElement.TryGetProperty("Id",out var value))id=Validate(value.GetString());
        }
        id??=Guid.NewGuid().ToString("N");Directory.CreateDirectory(dataRoot);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temp,JsonSerializer.Serialize(new Identity(id)));File.Move(temp,path);}
        catch(IOException) when(File.Exists(path)){return Validate(JsonSerializer.Deserialize<Identity>(File.ReadAllText(path))?.Id);}
        finally{if(File.Exists(temp))File.Delete(temp);}
        return id;
    }
    static string Validate(string? id)=>Guid.TryParseExact(id,"N",out _)?id!:throw new InvalidDataException("Client identity is invalid. Your existing settings were preserved.");
    sealed record Identity(string Id);
}
