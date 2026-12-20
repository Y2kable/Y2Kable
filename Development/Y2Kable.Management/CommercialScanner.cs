using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class CommercialScanner(string probe)
{
    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".mpg", ".mpeg", ".m4v", ".ts", ".m2ts" };
    public static string FindProbe()
    {
        var candidates=new[]{Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.ResolveFilePath())!,"Tools"),Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.Load().TunarrRoot)!,"FFmpeg")};
        var root=candidates.FirstOrDefault(p=>Directory.Exists(p)&&Directory.EnumerateFiles(p,"ffprobe.exe",SearchOption.AllDirectories).Any()) ?? throw new FileNotFoundException("The media inspection tool is missing. Restore the complete Y2Kable package.");
        return Directory.EnumerateFiles(root,"ffprobe.exe",SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new IOException("FFprobe is missing from this installation.");
    }
    public async Task<CommercialLibrary> ScanAsync(CommercialLibrary library,string folder,IProgress<string>? progress=null,CancellationToken token=default)
    {
        folder=Path.GetFullPath(folder);
        if(!Directory.Exists(folder))throw new IOException("That commercial folder is unavailable.");
        var files=FilesIn(folder);
        var scanned=await ScanFilesAsync(library,files,progress,token);
        return scanned with{Folders=library.Folders.Append(folder).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()};
    }
    public static string[] FilesIn(string folder)=>Directory.EnumerateFiles(folder,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint})
        .Where(p=>Extensions.Contains(Path.GetExtension(p))).Select(Path.GetFullPath).ToArray();
    public async Task<CommercialLibrary> ScanFilesAsync(CommercialLibrary library,IEnumerable<string> paths,IProgress<string>? progress=null,CancellationToken token=default)
    {
        var incoming=paths.ToArray();
        foreach(var path in incoming.Where(p=>ArchiveMedia.TryFrom(p,out _)).Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            try{library=await ScanArchiveVideosAsync(library,await ArchiveCatalog.Load(path,token),progress,token);}
            catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
            catch(Exception){var id=CommercialLibraryStore.IdFor(path);library=library with{Items=library.Items.Select(i=>i.Id==id?i with{Status="Archive source unavailable"}:i).ToArray()};}
        }
        var files=incoming.Where(p=>!ArchiveMedia.TryFrom(p,out _)&&Extensions.Contains(Path.GetExtension(p))).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var result=library.Items.ToDictionary(i=>i.Id);var found=new HashSet<string>();
        for(int index=0;index<files.Length;index++)
        {
            token.ThrowIfCancellationRequested();var path=Path.GetFullPath(files[index]);var id=CommercialLibraryStore.IdFor(path);found.Add(id);
            var info=new FileInfo(path);var old=result.GetValueOrDefault(id);
            if(!info.Exists){if(old is not null)result[id]=old with{Status="Missing file",TunarrId=null};continue;}
            progress?.Report($"Checking {index+1} of {files.Length}: {info.Name}");
            if(old is {Ready:true} && old.Size==info.Length && old.ModifiedTicks==info.LastWriteTimeUtc.Ticks)continue;
            var item=new CommercialItem(id,path,Path.GetFileNameWithoutExtension(path),info.Length,info.LastWriteTimeUtc.Ticks,0,"","","Not checked",[],null){SeasonalTags=old?.SeasonalTags??[],ChannelSeasons=old?.ChannelSeasons??[]};
            try
            {
                var start=new ProcessStartInfo(probe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(var arg in new[]{"-v","error","-show_entries","format=duration:stream=codec_type,codec_name,width,height","-of","json",path})start.ArgumentList.Add(arg);
                using var process=Process.Start(start) ?? throw new IOException("Could not start media inspection.");
                var output=process.StandardOutput.ReadToEndAsync(token);var error=process.StandardError.ReadToEndAsync(token);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(20));
                try{await process.WaitForExitAsync(timeout.Token);}catch{if(!process.HasExited)process.Kill();throw;}
                var text=await output;await error;
                if(process.ExitCode!=0)throw new IOException("Unreadable or incomplete file");
                using var json=JsonDocument.Parse(text);var streams=json.RootElement.GetProperty("streams").EnumerateArray().ToArray();
                var video=streams.FirstOrDefault(s=>s.GetProperty("codec_type").GetString()=="video");
                var audio=streams.FirstOrDefault(s=>s.GetProperty("codec_type").GetString()=="audio");
                var duration=double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!,CultureInfo.InvariantCulture)*1000;
                if(video.ValueKind==JsonValueKind.Undefined||!double.IsFinite(duration)||duration<=0)throw new IOException("No playable video or duration");
                var unchanged=old is not null && old.Size==info.Length && old.ModifiedTicks==info.LastWriteTimeUtc.Ticks;
                item=item with {DurationMs=duration,VideoCodec=video.GetProperty("codec_name").GetString()??"unknown",AudioCodec=audio.ValueKind==JsonValueKind.Undefined?"none":audio.GetProperty("codec_name").GetString()??"unknown",Status="Ready",
                    Rules=old?.Rules??[],TunarrId=unchanged?old!.TunarrId:null};
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
            catch(Exception ex){item=item with{Status=ex is OperationCanceledException?"Inspection timed out":ex.Message,Rules=old?.Rules??[]};}
            result[id]=item;
        }
        return library with{Items=result.Values.OrderBy(i=>i.Title,StringComparer.OrdinalIgnoreCase).ToArray()};
    }
    public async Task<CommercialLibrary> ScanArchiveVideosAsync(CommercialLibrary library,IEnumerable<ArchiveVideo> videos,IProgress<string>? progress=null,CancellationToken token=default)
    {
        var result=library.Items.ToDictionary(i=>i.Id);
        foreach(var video in videos)
        {
            token.ThrowIfCancellationRequested();progress?.Report("Checking Archive video: "+video.Title);
            var source=new ArchiveMedia(video.Item,video.File);source.Validate();var old=result.GetValueOrDefault(source.Id);
            var duration=video.DurationMs>0?video.DurationMs:await ArchiveScheduling.ProbeDuration(source.Url,token);
            if(!double.IsFinite(duration)||duration<1000||duration>86400000)throw new IOException("Archive filler needs a duration between one second and 24 hours.");
            result[source.Id]=new(source.Id,source.Url,old?.Title??video.Title,0,0,duration,"Archive","stream","Ready",old?.Rules??[],old?.TunarrId)
                {ArchiveSource=source,RegistrationFile=old?.DurationMs==duration?old.RegistrationFile:null,SeasonalTags=old?.SeasonalTags??[],ChannelSeasons=old?.ChannelSeasons??[]};
        }
        return library with{Items=result.Values.OrderBy(i=>i.Title,StringComparer.OrdinalIgnoreCase).ToArray()};
    }
}
