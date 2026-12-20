using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using LibVLCSharp.Shared;

namespace Y2Kable;

// Caption lookup follows VLC's playback position, including pause/rewind.
// Network refreshes run independently; drawing never waits for the server.
public sealed class LiveSubtitleSession : IDisposable
{
    private readonly HttpClient _http = new(){Timeout=TimeSpan.FromSeconds(4)};
    private CancellationTokenSource _cancel = new();
    private Cue[] _cues=[];
    private string? _endpoint;
    private int _generation;
    private Task? _pending;
    private long _nextRefresh;
    public string? LastError {get;private set;}
    public sealed record Cue(double Start,double End,string Text);
    public sealed record Window(Cue[] Cues);
    public void Reset(string? mediaUrl,string? userAgent=null)
    {
        Interlocked.Increment(ref _generation);
        _cancel.Cancel();_cancel.Dispose();_cancel=new();
        _cues=[];_pending=null;_nextRefresh=0;_endpoint=null;LastError=null;
        _http.DefaultRequestHeaders.UserAgent.Clear();
        if(userAgent is not null)_http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        if(mediaUrl is not null && mediaUrl.Contains("/hls_direct_v2/stream.m3u8?captionClock=",StringComparison.Ordinal))
            _endpoint=mediaUrl.Replace("/stream.m3u8?","/captions.json?",StringComparison.Ordinal);
    }
    public string TextAt(long positionMs)
    {
        if(_endpoint is null || positionMs<0)return "";
        if(Stopwatch.GetTimestamp()>=_nextRefresh && (_pending is null||_pending.IsCompleted))
        {
            _nextRefresh=Stopwatch.GetTimestamp()+Stopwatch.Frequency*2;
            _pending=RefreshAsync(_endpoint,positionMs,_generation,_cancel.Token);
        }
        return string.Join('\n',Volatile.Read(ref _cues).Where(c=>positionMs>=c.Start&&positionMs<c.End)
            .Select(c=>Clean(c.Text)).Where(t=>t.Length>0).Distinct());
    }
    private async Task RefreshAsync(string endpoint,long position,int generation,CancellationToken token)
    {
        try
        {
            var window=await _http.GetFromJsonAsync<Window>(endpoint+"&positionMs="+position,token).ConfigureAwait(false);
            if(generation==_generation){Volatile.Write(ref _cues,window?.Cues??[]);LastError=null;}
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception e){if(generation==_generation)LastError=e.Message;}
    }
    public static bool Draw(MediaPlayer player,string text)
    {
        uint width=0,height=0;if(!player.Size(0,ref width,ref height) || width==0 || height==0)return false;
        var size=height>0 ? Math.Max(12,(int)Math.Round(height/24.0)) : 28;
        var limit=width>0 ? Math.Max(25,(int)(width*.88/(size*.56))) : 70;
        var lines=new List<string>();
        foreach(var line in text.Split('\n'))
        {
            var current="";
            foreach(var word in line.Split(' ',StringSplitOptions.RemoveEmptyEntries))
            {
                if(current.Length>0 && current.Length+word.Length+1>limit){lines.Add(current);current="";}
                current+=current.Length==0 ? word : " "+word;
            }
            if(current.Length>0)lines.Add(current);
        }
        // The video output can be recreated at a programme boundary. Reattach
        // the filter for each changed cue instead of trusting an old enabled flag.
        player.SetMarqueeInt(VideoMarqueeOption.Enable,0);
        player.SetMarqueeInt(VideoMarqueeOption.Enable,text.Length>0?1:0);
        player.SetMarqueeString(VideoMarqueeOption.Text,string.Join('\n',lines));
        player.SetMarqueeInt(VideoMarqueeOption.Size,size);
        player.SetMarqueeInt(VideoMarqueeOption.Position,8);
        player.SetMarqueeInt(VideoMarqueeOption.Color,0xffffff);
        player.SetMarqueeInt(VideoMarqueeOption.Opacity,255);
        player.SetMarqueeInt(VideoMarqueeOption.Timeout,0);
        return true;
    }
    public static string Clean(string value) => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(value,@"<[^>]*>",""),@"\{\\[^}]*\}","")).Replace("\u200b","").Trim();
    public void Dispose(){Interlocked.Increment(ref _generation);_cancel.Cancel();_cancel.Dispose();_http.Dispose();}
}
