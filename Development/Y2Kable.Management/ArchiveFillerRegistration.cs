using System.Diagnostics;
using System.Globalization;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

// Tunarr indexes local media only. Its existing schedule needs a real native media
// identity and duration. A tiny, generated reassurance clip supplies that identity;
// the Y2Kable timeline resolves it to the original Archive URL at playback time.
public static class ArchiveFillerRegistration
{
    internal static Func<string,string?,bool> ScheduledFillerMatcher(CommercialLibraryStore store)
    {
        var items=store.Load().Items;
        var ids=items.Select(i=>i.TunarrId).OfType<string>().ToHashSet();
        var paths=items.Select(i=>i.RegistrationFile??i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Removed Archive ads may still be in yesterday's lineup. Their local
        // registration clips are reserved for filler and must never become shows.
        var cache=Path.GetFullPath(Path.Combine(store.Root,"Archive Registration"))+Path.DirectorySeparatorChar;
        return (id,path)=>ids.Contains(id) || path is not null &&
            (paths.Contains(path)||path.StartsWith(cache,StringComparison.OrdinalIgnoreCase));
    }
    static readonly SemaphoreSlim Gate=new(1);
    public static async Task<string> Prepare(CommercialItem item,string root,CancellationToken token)
    {
        item.ArchiveSource!.Validate();
        var directory=Path.Combine(root,"Archive Registration",item.Id);
        var target=Path.Combine(directory,Math.Ceiling(item.DurationMs).ToString(CultureInfo.InvariantCulture)+"-v2.mp4");
        await Gate.WaitAsync(token);
        try{
            if(File.Exists(target))return target;
            Directory.CreateDirectory(directory);
            var text=Path.Combine(directory,"notice.txt");
            await File.WriteAllTextAsync(text,"We'll Be Right Back\n\nThe scheduled intermission / advertisement\nis unavailable due to a connection issue.\n\nYour channel is operating normally and\nprogramming will resume as scheduled.\n\nNo action is required.",token);
            string FilterPath(string p)=>p.Replace("\\","/").Replace(":","\\:").Replace("'","\\'");
            var font=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts),"arial.ttf");
            var ffmpeg=Path.Combine(Path.GetDirectoryName(CommercialScanner.FindProbe())!,"ffmpeg.exe");
            var temp=Path.Combine(directory,Guid.NewGuid().ToString("N")+"-v2.mp4");
            var start=new ProcessStartInfo(ffmpeg){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
            foreach(var arg in new[]{"-v","error","-nostdin","-f","lavfi","-i","color=c=0x194780:s=640x480:r=1","-f","lavfi","-i","anullsrc=r=32000:cl=mono","-vf",$"drawtext=fontfile='{FilterPath(font)}':textfile='{FilterPath(text)}':fontcolor=white:fontsize=21:line_spacing=8:x=(w-text_w)/2:y=(h-text_h)/2","-t",(Math.Ceiling(item.DurationMs/1000)).ToString(CultureInfo.InvariantCulture),"-c:v","libx264","-preset","ultrafast","-pix_fmt","yuv420p","-g","30","-c:a","aac","-b:a","16k","-metadata","comment=Y2Kable Archive "+item.Id,"-movflags","+faststart","-y",temp})start.ArgumentList.Add(arg);
            try{
                using var process=Process.Start(start)??throw new IOException("Could not prepare Archive filler.");
                var stderr=process.StandardError.ReadToEndAsync();var stdout=process.StandardOutput.ReadToEndAsync();
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromMinutes(2));
                try{await process.WaitForExitAsync(deadline.Token);}catch{if(!process.HasExited)process.Kill();await process.WaitForExitAsync(CancellationToken.None);throw;}
                var error=await stderr;await stdout;
                if(process.ExitCode!=0||!File.Exists(temp))throw new IOException("Could not prepare Archive filler: "+error);
                File.Move(temp,target);return target;
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }finally{Gate.Release();}
    }
}
