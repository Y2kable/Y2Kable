using System.Text;
using System.Text.Json;
namespace Y2Kable.Core;

// Read-only WeatherStar dependencies. Never accept arbitrary proxy destinations.
public sealed record WeatherRequest(string Url,string Method="GET",string? Body=null,string? Range=null)
{
    static readonly HashSet<string> Hosts=new(StringComparer.OrdinalIgnoreCase){"api.weather.gov","forecast.weather.gov","www.spc.noaa.gov","radar.weather.gov","mesonet.agron.iastate.edu","hrrrzarr.s3.amazonaws.com","geocode.arcgis.com","data.rcc-acis.org","weatherstar.netbymatt.com"};
    public Uri Validate()
    {
        if(string.IsNullOrEmpty(Url)||Url.Length>4096||!Uri.TryCreate(Url,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.Port!=443||uri.UserInfo.Length!=0||!Hosts.Contains(uri.IdnHost)||uri.Fragment.Length!=0)throw new ArgumentException("Unsupported weather resource.");
        if(Method is not ("GET" or "HEAD" or "POST"))throw new ArgumentException("Unsupported weather request.");
        if(Method=="POST"&&(uri.IdnHost!="data.rcc-acis.org"||uri.AbsolutePath is not ("/StnData" or "/StnMeta")))throw new ArgumentException("Unsupported weather query.");
        if((Body?.Length??0)>8192||(Method!="POST"&&Body is not null))throw new ArgumentException("Invalid weather query.");
        if(Method=="POST"){using var parsed=JsonDocument.Parse(Body??"{}");if(parsed.RootElement.ValueKind!=JsonValueKind.Object)throw new ArgumentException("Invalid weather query.");}
        if(Range is not null&&!System.Net.Http.Headers.RangeHeaderValue.TryParse(Range,out _))throw new ArgumentException("Invalid weather range.");
        return uri;
    }
    public string Encode(){Validate();return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(this)).TrimEnd('=').Replace('+','-').Replace('/','_');}
    public static WeatherRequest Decode(string encoded)
    {
        if(encoded.Length is <1 or >16384||encoded.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='-'&&c!='_'))throw new ArgumentException("Invalid weather resource.");
        var raw=encoded.Replace('-','+').Replace('_','/');raw=raw.PadRight((raw.Length+3)/4*4,'=');
        var request=JsonSerializer.Deserialize<WeatherRequest>(Convert.FromBase64String(raw))??throw new ArgumentException("Invalid weather resource.");request.Validate();return request;
    }
}
