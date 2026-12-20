using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;

// Read-only decoding. The cache is separate from program registration and never
// enables commercials or mutates a schedule. Only one bounded decode runs at once.
public sealed class NaturalBreakDetector(string probe,string ffmpeg)
{
    private static readonly SemaphoreSlim Gate=new(1,1);
    public TimeSpan TimeLimit {get;init;}=TimeSpan.FromMinutes(3);
    public async Task<NaturalBreakMetadata?> AnalyzeAsync(string path,IProgress<string>? progress=null,CancellationToken token=default)
    {
        await Gate.WaitAsync(token);
        try {
            if(NaturalBreakMetadata.Load(path) is {} cached)return cached;
            var info=new FileInfo(path);var size=info.Length;var ticks=info.LastWriteTimeUtc.Ticks;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeLimit);
            var metadata=await Run(probe,["-v","error","-show_entries","format=duration:stream=codec_type","-of","json",path],timeout.Token);
            using var json=JsonDocument.Parse(metadata.Output);
            var duration=double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!,CultureInfo.InvariantCulture)*1000;
            var streams=json.RootElement.GetProperty("streams").EnumerateArray().Select(s=>s.GetProperty("codec_type").GetString()).ToArray();
            if(!streams.Contains("video")||!double.IsFinite(duration)||duration<=0)return null;
            var args=new List<string>{"-hide_banner","-nostdin","-threads","1","-filter_threads","1","-i",path,"-map","0:v:0","-vf","scale=160:90,fps=12,blackdetect=d=0.12:pix_th=0.10:pic_th=0.98"};
            if(streams.Contains("audio"))args.AddRange(["-map","0:a:0","-af","silencedetect=n=-38dB:d=0.15"]);
            args.AddRange(["-sn","-dn","-progress","pipe:1","-nostats","-f","null","-"]);
            var result=await Run(ffmpeg,args,timeout.Token,progress,background:true);
            info.Refresh();if(info.Length!=size||info.LastWriteTimeUtc.Ticks!=ticks)return null;
            var candidates=Parse(result.Error,duration);
            var value=new NaturalBreakMetadata(NaturalBreakMetadata.CurrentVersion,size,ticks,duration,candidates);
            value.Save(path);return value;
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException or FormatException or KeyNotFoundException or OperationCanceledException or System.ComponentModel.Win32Exception){progress?.Report("Break analysis unavailable; continuing the normal import.");return null;}
        finally{Gate.Release();}
    }
    public async Task<NaturalBreakCandidate[]> AnalyzeRemoteAsync(string url,double duration,IProgress<string>? progress=null,CancellationToken token=default)
    {
        ArchiveCatalog.Address(url);
        if(!double.IsFinite(duration)||duration<=0||duration>86400000)throw new ArgumentException("Invalid episode duration.");
        await Gate.WaitAsync(token);
        try {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeLimit);
            var args=new[]{"-hide_banner","-nostdin","-threads","1","-filter_threads","1","-rw_timeout","15000000","-protocol_whitelist","http,https,tcp,tls","-i",url,
                "-map","0:v:0","-vf","scale=160:90,fps=12,blackdetect=d=0.12:pix_th=0.10:pic_th=0.98",
                "-map","0:a:0?","-af","silencedetect=n=-38dB:d=0.15","-sn","-dn","-progress","pipe:1","-nostats","-f","null","-"};
            var result=await Run(ffmpeg,args,timeout.Token,progress,background:true);
            // FFmpeg may report success on a truncated response. Never cache a
            // partial episode as a finished scan.
            var clocks=Regex.Matches(result.Output,@"out_time_us=(\d+)");
            var end=clocks.Count==0?0:double.Parse(clocks[^1].Groups[1].Value,CultureInfo.InvariantCulture)/1000;
            if(end<duration-Math.Max(2000,duration*.01))throw new IOException("The remote episode ended before the scan completed.");
            return Parse(result.Error,duration);
        }
        finally{Gate.Release();}
    }
    public static NaturalBreakCandidate[] Parse(string output,double duration)
    {
        double Number(string s)=>double.Parse(s,CultureInfo.InvariantCulture);
        var silence=new List<(double Start,double End)>();double? start=null;
        foreach(Match m in Regex.Matches(output,@"silence_(start|end):\s*([\d.]+)")){
            if(m.Groups[1].Value=="start")start=Number(m.Groups[2].Value);
            else if(start.HasValue){silence.Add((start.Value,Number(m.Groups[2].Value)));start=null;}
        }
        if(start.HasValue)silence.Add((start.Value,duration/1000));
        var candidates=new List<NaturalBreakCandidate>();var edge=Math.Min(60,duration/10000);
        foreach(Match m in Regex.Matches(output,@"black_start:([\d.]+)\s+black_end:([\d.]+)\s+black_duration:([\d.]+)")){
            var a=Number(m.Groups[1].Value);var b=Number(m.Groups[2].Value);var length=b-a;
            if(a<edge||b>duration/1000-edge||length<.12||length>4)continue;
            var overlap=silence.Select(s=>Math.Max(0,Math.Min(b,s.End)-Math.Max(a,s.Start))).DefaultIfEmpty().Max();
            // A dark scene or fade with continuing sound is retained only as a low
            // confidence candidate, never automatically used for advertisements.
            var confidence=overlap>=.15 && overlap>=length*.6 ? .9 : .4;
            candidates.Add(new((a+b)*500,confidence,length,overlap));
        }
        return candidates.OrderBy(c=>c.PositionMs).Take(1000).ToArray();
    }
    private static async Task<(string Output,string Error)> Run(string exe,IEnumerable<string> args,CancellationToken token,IProgress<string>? progress=null,bool background=false)
    {
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var arg in args)start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new IOException("Media inspection could not start.");
        if(background)try{process.PriorityClass=ProcessPriorityClass.BelowNormal;}catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
        var error=process.StandardError.ReadToEndAsync();
        async Task<string> Read(){var text=new System.Text.StringBuilder();while(await process.StandardOutput.ReadLineAsync() is {} line){if(text.Length>1_000_000)text.Clear();text.AppendLine(line);if(line.StartsWith("out_time="))progress?.Report("Checking natural breaks · "+line[9..].Split('.')[0]);}return text.ToString();}
        var output=Read();
        try{await process.WaitForExitAsync(token);}
        catch{if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync(CancellationToken.None);await Task.WhenAll(output,error);throw;}
        var stderr=await error;var stdout=await output;if(process.ExitCode!=0)throw new IOException("Media inspection failed.");return(stdout,stderr);
    }
}
