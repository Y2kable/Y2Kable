using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.Versioning;
namespace Y2Kable.Core;
public sealed record XtreamProvider(string BaseUrl,string Username,string Password)
{
    public override string ToString()=>"Xtream provider (credentials protected)";
    public Uri Base(){var uri=InternetSource.Url(BaseUrl.Trim().TrimEnd('/')+"/");if(!string.IsNullOrEmpty(uri.UserInfo)||!string.IsNullOrEmpty(uri.Query)||!string.IsNullOrEmpty(uri.Fragment))throw new ArgumentException("Enter the provider address without a username, password or query string.");return uri;}
    public void Validate(){Base();if(string.IsNullOrWhiteSpace(Username)||string.IsNullOrWhiteSpace(Password)||Username.Any(char.IsControl)||Password.Any(char.IsControl))throw new ArgumentException("Enter the provider username and password.");}
    public string Api(string action="")=>new Uri(Base(),"player_api.php").AbsoluteUri+"?username="+Uri.EscapeDataString(Username)+"&password="+Uri.EscapeDataString(Password)+(action.Length==0?"":"&action="+action);
    public string Epg()=>new Uri(Base(),"xmltv.php").AbsoluteUri+"?username="+Uri.EscapeDataString(Username)+"&password="+Uri.EscapeDataString(Password);
    public string Stream(int id,string format)=>new Uri(Base(),"live/"+Uri.EscapeDataString(Username)+"/"+Uri.EscapeDataString(Password)+"/"+id+"."+(format=="ts"?"ts":"m3u8")).AbsoluteUri;
}
public sealed record XtreamStation(int Id,string Name,string EpgId,string Category,string Format);
public sealed class IptvCredentialStore
{
    readonly string root;public IptvCredentialStore(string? directory=null){root=directory??Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath())!,"IPTV Credentials");}
    string PathFor(string id)=>Guid.TryParse(id,out var guid)?Path.Combine(root,guid.ToString("D")+".bin"):throw new ArgumentException("Invalid provider identity.");
    public string Save(XtreamProvider provider)
    {
        provider.Validate();return SaveValue(provider);
    }
    public string SaveSource(IptvChannel source){source.Validate();return SaveValue(source);}
    string SaveValue<T>(T value)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();Directory.CreateDirectory(root);var id=Guid.NewGuid().ToString();var bytes=JsonSerializer.SerializeToUtf8Bytes(value);
        try{File.WriteAllBytes(PathFor(id),ProtectedData.Protect(bytes,Encoding.UTF8.GetBytes("Y2Kable IPTV v1"),DataProtectionScope.CurrentUser));return id;}finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    public XtreamProvider Load(string id)=>LoadValue<XtreamProvider>(id);
    public IptvChannel LoadSource(string id)=>LoadValue<IptvChannel>(id);
    T LoadValue<T>(string id)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();byte[]? bytes=null;
        try{bytes=ProtectedData.Unprotect(File.ReadAllBytes(PathFor(id)),Encoding.UTF8.GetBytes("Y2Kable IPTV v1"),DataProtectionScope.CurrentUser);return JsonSerializer.Deserialize<T>(bytes)??throw new IOException();}
        catch(Exception ex)when(ex is IOException or CryptographicException or JsonException){throw new IOException("Provider credentials cannot be opened by this host account. Enter them again in Admin Tools.");}
        finally{if(bytes is not null)CryptographicOperations.ZeroMemory(bytes);}
    }
}
public static class XtreamApi
{
    public static async Task<XtreamStation[]> Channels(XtreamProvider provider,CancellationToken token=default)
    {
        provider.Validate();try{
            using var login=JsonDocument.Parse(await InternetSource.Read(provider.Api(),token));
            if(!login.RootElement.TryGetProperty("user_info",out var info)||!info.TryGetProperty("auth",out var auth)||auth.ToString()!="1")throw new IOException("The provider did not accept these credentials.");
            var format=info.TryGetProperty("allowed_output_formats",out var formats)&&formats.ValueKind==JsonValueKind.Array&&!formats.EnumerateArray().Any(v=>v.ToString()=="m3u8")?"ts":"m3u8";
            using var data=JsonDocument.Parse(await InternetSource.Read(provider.Api("get_live_streams"),token));if(data.RootElement.ValueKind!=JsonValueKind.Array)throw new IOException("The provider returned an unsupported channel list.");
            return data.RootElement.EnumerateArray().Select(c=>{
                int.TryParse(c.TryGetProperty("stream_id",out var id)?id.ToString():"",out var value);
                string Text(string key)=>c.TryGetProperty(key,out var p)?p.ToString():"";
                return new XtreamStation(value,Text("name"),Text("epg_channel_id"),Text("category_id"),format);
            }).Where(c=>c.Id>0&&c.Name.Length>0).ToArray();
        }catch(OperationCanceledException){throw;}catch(Exception ex)when(ex is HttpRequestException or JsonException){throw new IOException("Could not read the provider’s channel list. Check the address, credentials and connection.");}
    }
}
