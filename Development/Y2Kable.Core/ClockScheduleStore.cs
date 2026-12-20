using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Y2Kable.Core;

public sealed record ClockScheduleState(string ChannelId, long StartTime, int OffsetMinutes, string TimeZoneId, string LineupHash)
{
    public NetworkSpan[]? Networks { get; init; }
    public long? EventRefreshAfter { get; init; }
    public DatedEventSpan[]? Events { get; init; }
    public DailyScheduleState? Daily { get; init; }
}
public sealed record DatedEventSpan(string Id, long Start, long End)
{
    public bool Automatic { get; init; }
    public string[] SuppressedIds { get; init; } = [];
    public string Type { get; init; } = "";
    public string[] ItemIds { get; init; } = [];
    public double[] Durations { get; init; } = [];
}

public static class ClockScheduleStore
{
    public static string Folder(string catalog) => Path.Combine(Path.GetDirectoryName(catalog)!, "Clock Schedules");
    public static string FilePath(string catalog,string channel)
    {
        if (channel.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || channel.Contains("..")) throw new IOException("Invalid channel identity.");
        return Path.Combine(Folder(catalog),channel+".json");
    }
    public static ClockScheduleState? Load(string catalog,string channel)
    {
        if(Guid.TryParse(channel,out _) && new ChannelBrandingStore().Load(channel)?.Archive is {} archive) return archive.Clock;
        var path=FilePath(catalog,channel);
        return File.Exists(path) ? JsonSerializer.Deserialize<ClockScheduleState>(File.ReadAllText(path))
            ?? throw new IOException("The saved clock schedule is unreadable.") : null;
    }
    public static void Save(string catalog,string channel,ClockScheduleState? state)
    {
        var path=FilePath(catalog,channel);
        if(state is null) { if(File.Exists(path))File.Delete(path); return; }
        Directory.CreateDirectory(Folder(catalog));
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(state));
        File.Move(temp,path,true);
    }
    public static string Hash(JsonArray lineup)
    {
        var text=string.Join("\n",lineup.Select(n => $"{n?["type"]}|{n?["id"]}|{Duration(n).ToString("R",CultureInfo.InvariantCulture)}|{n?["startOffsetMs"]}|{n?["fillerConfig"]}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
    public static double Duration(JsonNode? n)
    {
        var node=n?["durationMs"] ?? n?["duration"];
        if(node is null)return 0;
        if(node is JsonValue value)
        {
            if(value.TryGetValue<double>(out var number))return number;
            if(value.TryGetValue<long>(out var integer))return integer;
            if(value.TryGetValue<int>(out var small))return small;
            if(value.TryGetValue<decimal>(out var precise))return (double)precise;
        }
        throw new InvalidDataException("A schedule entry has an invalid duration.");
    }
    public static JsonObject Gap(JsonNode? original) => new() { ["type"]="flex", ["duration"]=Duration(original) };
    // This record is derived timing metadata, not a revision lock on Tunarr.
    // Callers still validate complete lineups and recheck live state before writing.
    // Never reuse relative network spans after the underlying timeline changes.
    public static ClockScheduleState? Reconcile(string catalog,string channel,JsonArray lineup,long? startTime=null)
    {
        var state=Load(catalog,channel);
        if(state is null)return null;
        var hash=Hash(lineup);
        return state with { LineupHash=hash, StartTime=startTime ?? state.StartTime,
            Networks=state.LineupHash==hash ? state.Networks : null };
    }
    public static ClockScheduleState? Verify(string catalog,string channel,JsonArray lineup)
    {
        var state=Load(catalog,channel);
        if(state is not null && state.LineupHash!=Hash(lineup))
            throw new IOException("This timed channel changed outside its saved setup. Review its lineup before replacing the time-of-day schedule.");
        return state;
    }
}
