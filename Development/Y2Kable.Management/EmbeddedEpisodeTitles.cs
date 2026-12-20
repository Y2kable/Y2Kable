using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Y2Kable.AdminTools;

public sealed partial class ProgramImportService
{
    private readonly Dictionary<string,(long Size,long Modified,string? Json)> _embeddedTitles=new(StringComparer.OrdinalIgnoreCase);
    public async Task<ProgramAnalysis> ReadEmbeddedTitlesAsync(ProgramAnalysis analysis,CancellationToken token=default,IProgress<string>? progress=null)
    {
        string probe;
        try{probe=CommercialScanner.FindProbe();}catch(IOException){return analysis;}
        var files=new List<ProgramCandidate>();int index=0;
        foreach(var file in analysis.Files)
        {
            token.ThrowIfCancellationRequested();index++;
            if(!Path.GetExtension(file.FullPath).Equals(".mkv",StringComparison.OrdinalIgnoreCase))
            {files.Add(file);continue;}
            progress?.Report($"Reading episode metadata {index} of {analysis.Files.Count}…");
            var info=new FileInfo(file.FullPath);string? jsonMetadata=null;
            if(_embeddedTitles.TryGetValue(file.FullPath,out var cached) && cached.Size==info.Length && cached.Modified==info.LastWriteTimeUtc.Ticks)jsonMetadata=cached.Json;
            else
            {
                var start=new ProcessStartInfo(probe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(var arg in new[]{"-v","error","-show_entries","format_tags","-of","json",file.FullPath})start.ArgumentList.Add(arg);
                try
                {
                    using var process=Process.Start(start) ?? throw new IOException("Could not read embedded metadata.");
                    var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    try{await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);}
                    catch{if(!process.HasExited)process.Kill();await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);throw;}
                    var json=await output;await error;
                    if(process.ExitCode==0)jsonMetadata=json;
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
                catch(Exception ex)when(ex is IOException or JsonException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
                _embeddedTitles[file.FullPath]=(info.Length,info.LastWriteTimeUtc.Ticks,jsonMetadata);
            }
            files.Add(jsonMetadata is null ? file : MergeEmbeddedMetadata(file, jsonMetadata, analysis.SuggestedTitle));
        }
        return analysis with{Files=files};
    }
    internal static ProgramCandidate MergeEmbeddedMetadata(ProgramCandidate file, string json, string showTitle)
    {
        using var document=JsonDocument.Parse(json);
        if(!document.RootElement.TryGetProperty("format",out var format) || !format.TryGetProperty("tags",out var tags))return file;
        string? Value(params string[] keys) => keys.Select(key=>tags.EnumerateObject().FirstOrDefault(p=>p.Name.Equals(key,StringComparison.OrdinalIgnoreCase)).Value)
            .Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString()?.Trim()).FirstOrDefault(v=>!string.IsNullOrWhiteSpace(v) && v.Length<=65536);
        var result=file;
        var title=EmbeddedTitle(json);
        title=string.IsNullOrWhiteSpace(title)?null:CleanAutomaticEpisodeTitle(title,showTitle);
        if(!file.HasOwnedNfo && !file.TitleEdited && file.TitleSource!="saved" && !string.IsNullOrWhiteSpace(title) &&
            !string.Equals(title,showTitle,StringComparison.OrdinalIgnoreCase) && !IsGenericDiscTitle(title))
            result=result with{Title=title,TitleSource="embedded",TitleNeedsSave=true};
        if(!file.SummaryManual && string.IsNullOrWhiteSpace(file.Summary) && Value("SYNOPSIS","DESCRIPTION","SUMMARY") is {} summary)
            result=result with{Summary=summary,SummaryEdited=true,MetadataSource="embedded"};
        if(file.Kind==ProgramItemKind.Episode)
        {
            if(!file.Season.HasValue && int.TryParse(Value("SEASON_NUMBER","SEASON"),out var season) && season>=0 && season<=999)
                result=result with{Season=season};
            if(!file.Episode.HasValue && int.TryParse(Value("EPISODE_NUMBER","EPISODE"),out var episode) && episode>=1 && episode<=9999)
                result=result with{Episode=episode};
        }
        var extra=file.ExtraMetadata is null?new System.Xml.Linq.XElement("episodedetails"):System.Xml.Linq.XElement.Parse(file.ExtraMetadata);
        if(extra.Element("aired") is null && DateTime.TryParseExact(Value("DATE_RELEASED","AIRDATE"),"yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var date))
            extra.SetElementValue(file.Kind==ProgramItemKind.Movie?"premiered":"aired",date.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));
        return result with{ExtraMetadata=extra.ToString(System.Xml.Linq.SaveOptions.DisableFormatting)};
    }

    // A DVD's volume label is often copied into every episode container.
    // Match the entire label so titles mentioning discs or seasons survive.
    internal static bool IsGenericDiscTitle(string? title) => title is not null && Regex.IsMatch(title,
        @"^(?:(?:season|series|disc|disk|dvd|vol(?:ume)?)[\s._:#-]*(?:\d{1,3}|[ivxlcdm]{1,6})[\s._:/-]*)+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string? EmbeddedTitle(string json)
    {
        using var doc=JsonDocument.Parse(json);
        if(!doc.RootElement.TryGetProperty("format",out var format)||!format.TryGetProperty("tags",out var tags))return null;
        foreach(var wanted in new[]{"EPISODE_TITLE","EPISODE/TITLE","TITLE"})
        foreach(var property in tags.EnumerateObject())
            if(property.Name.Equals(wanted,StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind==JsonValueKind.String)
            {
                var value=property.Value.GetString()?.Trim();
                if(!string.IsNullOrWhiteSpace(value) && value.Length<=1000 && !value.Any(char.IsControl))return value;
            }
        return null;
    }
}
