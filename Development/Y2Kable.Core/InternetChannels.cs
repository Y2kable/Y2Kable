using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
namespace Y2Kable.Core;
public sealed record IptvChannel(string Url,string? PlaylistUrl=null,string? PlaylistId=null,string? PlaylistName=null,string? EpgUrl=null,string? EpgId=null)
{
    public string? UserAgent {get;init;}
    public string? Referrer {get;init;}
    // Null preserves existing saved sources whose origin was not recorded.
    public bool? GuideFromPlaylist {get;init;}
    public string? SourceId {get;init;}
    public string? ProviderId {get;init;}
    public int? ProviderStreamId {get;init;}
    public string ProviderFormat {get;init;}="m3u8";
    public void Validate(){if(!string.IsNullOrWhiteSpace(EpgUrl)){InternetSource.Url(EpgUrl);if(string.IsNullOrWhiteSpace(EpgId))throw new ArgumentException("Enter the XMLTV channel ID.");}if(SourceId is not null){if(!Guid.TryParse(SourceId,out _))throw new ArgumentException("Invalid protected station identity.");return;}if(ProviderId is not null){if(!Guid.TryParse(ProviderId,out _)||ProviderStreamId is not >0||ProviderFormat is not ("ts" or "m3u8"))throw new ArgumentException("Choose a valid provider station.");return;}InternetSource.Url(Url);if(!string.IsNullOrWhiteSpace(PlaylistUrl))InternetSource.Url(PlaylistUrl);if(!string.IsNullOrWhiteSpace(EpgUrl)){InternetSource.Url(EpgUrl);if(string.IsNullOrWhiteSpace(EpgId))throw new ArgumentException("Enter the XMLTV channel ID.");}}
}
public sealed record IptvEntry(string Name,string Url,string Id,string Group)
{ public string? UserAgent {get;init;} public string? Referrer {get;init;} public string? EpgUrl {get;init;} }
public sealed record InternetListing(string Title,string Description,DateTimeOffset Start,DateTimeOffset Stop,bool Known=true)
{ public DateTimeOffset DisplayStart {get;init;}=Start;public DateTimeOffset DisplayStop {get;init;}=Stop; }
public static partial class InternetSource
{
    static readonly HttpClient http=new(new HttpClientHandler{AutomaticDecompression=DecompressionMethods.All}){Timeout=TimeSpan.FromSeconds(20)};
    public static Uri Url(string text){if(!Uri.TryCreate(text,UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https")||string.IsNullOrWhiteSpace(uri.Host)||text.Any(char.IsControl))throw new ArgumentException("Enter a complete HTTP or HTTPS address.");return uri;}
    public static async Task<string> Read(string url,CancellationToken token=default,string? userAgent=null,string? referrer=null)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(20));token=deadline.Token;
        using var request=new HttpRequestMessage(HttpMethod.Get,Url(url));
        if(!string.IsNullOrWhiteSpace(userAgent))request.Headers.TryAddWithoutValidation("User-Agent",userAgent);
        if(!string.IsNullOrWhiteSpace(referrer))request.Headers.Referrer=Url(referrer);
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>32*1024*1024)throw new IOException("This source exceeds the 32 MB listing limit.");
        await using var stream=await response.Content.ReadAsStreamAsync(token);using var output=new MemoryStream();var buffer=new byte[65536];int n;
        while((n=await stream.ReadAsync(buffer,token))>0){if(output.Length+n>32*1024*1024)throw new IOException("This source exceeds the 32 MB listing limit.");output.Write(buffer,0,n);}
        output.Position=0;
        if(output.Length>=2&&output.GetBuffer()[0]==0x1f&&output.GetBuffer()[1]==0x8b){
            using var gzip=new System.IO.Compression.GZipStream(output,System.IO.Compression.CompressionMode.Decompress,true);using var expanded=new MemoryStream();
            while((n=await gzip.ReadAsync(buffer,token))>0){if(expanded.Length+n>32*1024*1024)throw new IOException("Expanded guide exceeds the 32 MB listing limit.");expanded.Write(buffer,0,n);}
            expanded.Position=0;return await new StreamReader(expanded).ReadToEndAsync(token);
        }
        return await new StreamReader(output).ReadToEndAsync(token);
    }
    public static IptvEntry[] Playlist(string text,Uri? source=null)
    {
        if(text.Contains("#EXT-X-TARGETDURATION",StringComparison.OrdinalIgnoreCase)||text.Contains("#EXT-X-STREAM-INF",StringComparison.OrdinalIgnoreCase))return source is null?throw new IOException("This file is a video manifest. Paste its network URL as the station stream URL."):[new(source.Host,source.AbsoluteUri,"","")];
        var header=text.Split('\n').FirstOrDefault(l=>l.TrimStart('\uFEFF',' ','\t').StartsWith("#EXTM3U",StringComparison.OrdinalIgnoreCase))??"";
        var guide=Attribute(header,"url-tvg");if(string.IsNullOrWhiteSpace(guide))guide=Attribute(header,"x-tvg-url");
        string? epgUrl=null;
        if(!string.IsNullOrWhiteSpace(guide)) {
            // Multiple advertised feeds require an explicit choice, never guess
            // which account/feed supplies the selected station.
            var feeds=guide.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            if(feeds.Length==1&&Uri.TryCreate(source,feeds[0],out var feed)&&feed.Scheme is "http" or "https")epgUrl=feed.AbsoluteUri;
        }
        var rows=new List<IptvEntry>();string name="",id="",group="";string? userAgent=null,referrer=null;
        foreach(var raw in text.Split('\n'))
        {
            var line=raw.Trim();if(line.Length==0)continue;
            if(line.StartsWith("#EXTINF:",StringComparison.OrdinalIgnoreCase))
            {
                // The delimiter is the first comma outside quoted attributes.
                bool quoted=false;int comma=-1;for(int i=0;i<line.Length;i++){if(line[i]=='"')quoted=!quoted;if(line[i]==','&&!quoted){comma=i;break;}}
                name=comma<0?"":line[(comma+1)..].Trim();id=Attribute(line,"tvg-id");group=Attribute(line,"group-title");continue;
            }
            if(line.StartsWith("#EXTVLCOPT:http-user-agent=",StringComparison.OrdinalIgnoreCase)){userAgent=line[(line.IndexOf('=')+1)..];continue;}
            if(line.StartsWith("#EXTVLCOPT:http-referrer=",StringComparison.OrdinalIgnoreCase)){referrer=line[(line.IndexOf('=')+1)..];continue;}
            if(line.StartsWith('#'))continue;
            if(Uri.TryCreate(source,line,out var uri)&&uri.Scheme is "http" or "https")rows.Add(new(name.Length==0?uri.Host:name,uri.AbsoluteUri,id,group){UserAgent=userAgent,Referrer=referrer,EpgUrl=epgUrl});
            name=id=group="";userAgent=referrer=null;
        }
        if(rows.Count==0)throw new IOException("No playable HTTP/HTTPS entries were found in this playlist.");return rows.ToArray();
    }
    static string Attribute(string line,string key)=>Regex.Match(line,Regex.Escape(key)+"=\"([^\"]*)\"",RegexOptions.IgnoreCase).Groups[1].Value;
    public static async Task<string> Resolve(IptvChannel channel,CancellationToken token=default)
        => (await ResolvePlayback(channel,token)).Url;
    public static async Task<IptvChannel> ResolvePlayback(IptvChannel channel,CancellationToken token=default)
    {
        channel.Validate();if(channel.SourceId is {} secret)channel=new IptvCredentialStore().LoadSource(secret);if(channel.ProviderId is not null)throw new IOException("This provider requires host source resolution.");if(string.IsNullOrWhiteSpace(channel.PlaylistUrl))return channel;
        var entries=Playlist(await Read(channel.PlaylistUrl,token),Url(channel.PlaylistUrl));
        var candidates=entries.Where(e=>!string.IsNullOrEmpty(channel.PlaylistId)?e.Id==channel.PlaylistId:e.Name==channel.PlaylistName).ToArray();
        var exact=candidates.Where(e=>e.Name==channel.PlaylistName).Take(2).ToArray();
        var selected=exact.Length==1?exact[0]:(candidates.Length==1?candidates[0]:null);
        if(selected is null)throw new IOException("The selected station is no longer uniquely listed. Select it again in Edit Channel.");
        return channel with{Url=selected.Url,UserAgent=selected.UserAgent??channel.UserAgent,Referrer=selected.Referrer??channel.Referrer};
    }
    public static InternetListing[] Xmltv(string xml,string id)
    {
        using var reader = XmlReader.Create(new StringReader(xml), GuideXmlSettings());
        var guide = ParseGuideAsync(reader, CancellationToken.None).GetAwaiter().GetResult();
        return guide.GetValueOrDefault(id) ?? [];
    }
    static DateTimeOffset? Date(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;var parts=value.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);if(parts[0].Length!=14)return null;
        if(!DateTime.TryParseExact(parts[0],"yyyyMMddHHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))return null;
        var zone=parts.Length==1?"+0000":parts[1];if(!Regex.IsMatch(zone,"^[+-][0-9]{4}$"))return null;
        if(!int.TryParse(zone[1..3],out var h)||!int.TryParse(zone[3..5],out var m)||h>14||m>59)return null;
        try{return new DateTimeOffset(time,new TimeSpan(h,m,0)*(zone[0]=='-'?-1:1));}catch(ArgumentException){return null;}
    }
    public static InternetListing[] FillGaps(IEnumerable<InternetListing> source,DateTimeOffset from,DateTimeOffset to)
    {
        var result=new List<InternetListing>();var cursor=from;
        foreach(var item in source.Where(p=>p.Stop>from&&p.Start<to&&p.Stop>p.Start).OrderBy(p=>p.Start).ThenBy(p=>p.Stop))
        {
            if(item.Stop<=cursor)continue;if(item.Start>cursor)result.Add(new("Live Broadcast","",cursor,item.Start,false));
            var start=item.Start>cursor?item.Start:cursor;var end=item.Stop<to?item.Stop:to;result.Add(item with{Start=start,Stop=end});cursor=end;if(cursor>=to)break;
        }
        if(cursor<to)result.Add(new("Live Broadcast","",cursor,to,false));return result.ToArray();
    }
}
