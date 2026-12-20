using System.Text.Json;
using System.Xml;

namespace Y2Kable.Core;

public static class InternetGuide
{
    private sealed record Request(string Url, string? UserAgent = null, string? Referrer = null);
    private static readonly GuideCache<Request, Dictionary<string, InternetListing[]>> Feeds = new(4, TimeSpan.FromMinutes(15));
    private static readonly GuideCache<Request, IptvEntry[]> Playlists = new(4, TimeSpan.FromMinutes(15));
    private static readonly GuideCache<string, Dictionary<string, List<string>>> Directory = new(1, TimeSpan.FromHours(12));
    private const string DirectoryUrl = "https://iptv-org.github.io/api/guides.json";

    public static async Task<InternetListing[]> Get(IptvChannel channel,DateTimeOffset from,DateTimeOffset to,CancellationToken token=default)
    {
        try
        {
            if (channel.SourceId is {} secret) channel = new IptvCredentialStore().LoadSource(secret);
            if (channel.ProviderId is {} provider && string.IsNullOrWhiteSpace(channel.EpgUrl))
                channel = channel with { EpgUrl = new IptvCredentialStore().Load(provider).Epg() };
        }
        catch (IOException) { return InternetSource.FillGaps([],from,to); }

        var id = channel.EpgId;
        var url = channel.EpgUrl;
        IptvEntry? selected = null;
        if (string.IsNullOrWhiteSpace(url) && channel.PlaylistUrl is { Length: > 0 })
        {
            selected = await FindStation(channel, token).ConfigureAwait(false);
            url = selected?.EpgUrl;
            if (string.IsNullOrWhiteSpace(id)) id = selected?.Id;
        }
        if (string.IsNullOrWhiteSpace(id)) return InternetSource.FillGaps([],from,to);
        var primary = string.IsNullOrWhiteSpace(url) ? [] :
            await Listings(new Request(url, channel.UserAgent, channel.Referrer), id, token).ConfigureAwait(false);
        var slots = InternetSource.FillGaps(primary,from,to);
        if (channel.GuideFromPlaylist == false || channel.ProviderId is not null || !IsOfficialPlaylist(channel.PlaylistUrl)
            || id != channel.PlaylistId || slots.All(p=>p.Known)) return slots;

        // Older records did not distinguish a prefilled URL from one the user typed.
        // Only supplement an existing source when the exact station still advertises that same URL.
        if (channel.GuideFromPlaylist is null && !string.IsNullOrWhiteSpace(channel.EpgUrl))
        {
            selected = await FindStation(channel, token).ConfigureAwait(false);
            if (selected?.Id != id || selected.EpgUrl != channel.EpgUrl) return slots;
        }

        var directory = await Directory.Get(DirectoryUrl, key => InternetSource.ReadGuideResource(
            key, null, null, 64 * 1024 * 1024, ReadDirectory), token).ConfigureAwait(false);
        if (directory is null || !directory.TryGetValue(id, out var urls)) return slots;
        foreach (var candidate in urls)
        {
            if (candidate == url) continue;
            var extra = await Listings(new Request(candidate), id, token).ConfigureAwait(false);
            if (extra.Length == 0) continue;
            // Never replace an advertised listing or splice conflicting programmes into its gaps.
            var existing = slots.Where(p => p.Known).ToArray();
            var eligible = extra.Where(p=>p.Stop>from && p.Start<to &&
                !existing.Any(e=>e.DisplayStart<p.Stop && e.DisplayStop>p.Start)).ToArray();
            if (eligible.Length == 0) continue;
            slots = InternetSource.FillGaps(existing.Concat(eligible),from,to);
            if (slots.All(p=>p.Known)) break;
        }
        return slots;
    }

    private static async Task<IptvEntry?> FindStation(IptvChannel channel, CancellationToken token)
    {
        var request = new Request(channel.PlaylistUrl!, channel.UserAgent, channel.Referrer);
        var rows = await Playlists.Get(request, async key => InternetSource.Playlist(
            await InternetSource.Read(key.Url, default, key.UserAgent, key.Referrer).ConfigureAwait(false),
            InternetSource.Url(key.Url)), token).ConfigureAwait(false);
        var candidates = (rows ?? []).Where(e => string.IsNullOrEmpty(channel.PlaylistId)
            ? e.Name == channel.PlaylistName : e.Id == channel.PlaylistId).ToArray();
        var exact = candidates.Where(e => e.Name == channel.PlaylistName).Take(2).ToArray();
        return exact.Length == 1 ? exact[0] : candidates.Length == 1 ? candidates[0] : null;
    }

    private static async Task<InternetListing[]> Listings(Request request,string id,CancellationToken token)
    {
        var guide = await Feeds.Get(request, key => InternetSource.ReadGuideResource(key.Url,key.UserAgent,key.Referrer,
            InternetSource.GuideLimit, async (stream,deadline) =>
            {
                using var reader = XmlReader.Create(stream, InternetSource.GuideXmlSettings());
                return await InternetSource.ParseGuideAsync(reader,deadline).ConfigureAwait(false);
            }),token).ConfigureAwait(false);
        return guide?.GetValueOrDefault(id) ?? [];
    }

    private static bool IsOfficialPlaylist(string? url)
    {
        if (!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme!="https" || !uri.IsDefaultPort) return false;
        return uri.Host=="iptv-org.github.io" && uri.AbsolutePath.StartsWith("/iptv/",StringComparison.Ordinal)
            || uri.Host=="raw.githubusercontent.com" && uri.AbsolutePath.StartsWith("/iptv-org/iptv/",StringComparison.Ordinal);
    }

    private sealed record Source(string? url,string? format);
    private sealed record GuideRow(string? channel,string? feed,Source[]? sources);
    private static async Task<Dictionary<string,List<string>>> ReadDirectory(Stream stream,CancellationToken token)
    {
        var result = new Dictionary<string,List<string>>(StringComparer.Ordinal);
        await foreach (var row in JsonSerializer.DeserializeAsyncEnumerable<GuideRow>(stream,cancellationToken:token).ConfigureAwait(false))
        {
            if (row?.channel is not {Length: >0} channel || row.sources is not {Length: >0} sources) continue;
            string id = string.IsNullOrEmpty(row.feed) ? channel : $"{channel}@{row.feed}";
            foreach (var source in sources.OrderByDescending(s=>s?.format=="GZIP"))
            {
                if (source?.format is not ("XML" or "GZIP") || !Uri.TryCreate(source.url,UriKind.Absolute,out var uri)
                    || uri.Scheme!="https" || uri.UserInfo.Length!=0) continue;
                if (!result.TryGetValue(id,out var links)) result.Add(id,links=[]);
                if (links.Count < 4 && !links.Contains(uri.AbsoluteUri)) links.Add(uri.AbsoluteUri);
            }
        }
        return result;
    }

    // Share in-flight downloads. Caller cancellation only ends that caller's wait.
    // Never evict a running refresh; bound both retained feeds and concurrent downloads.
    private sealed class GuideCache<TKey,TValue>(int capacity,TimeSpan lifetime) where TKey:notnull where TValue:class
    {
        private sealed class Entry
        {
            public TValue? Value;
            public DateTimeOffset Retry, LastUse;
            public Task<TValue?>? Loading;
        }
        private readonly Dictionary<TKey,Entry> entries = [];
        private readonly object sync = new();
        private readonly SemaphoreSlim downloads = new(2);

        public async Task<TValue?> Get(TKey key,Func<TKey,Task<TValue>> fetch,CancellationToken token)
        {
            while (true)
            {
                Task<TValue?>? load = null;
                Task? space = null;
                lock (sync)
                {
                    var now = DateTimeOffset.UtcNow;
                    if (!entries.TryGetValue(key,out var entry))
                    {
                        if (entries.Count >= capacity)
                        {
                            var idle = entries.Where(p=>p.Value.Loading is null or {IsCompleted:true}).OrderBy(p=>p.Value.LastUse).FirstOrDefault();
                            if (idle.Value is not null) entries.Remove(idle.Key);
                            else space = Task.WhenAny(entries.Values.Select(e=>e.Loading!));
                        }
                        if (space is null) entries.Add(key,entry=new());
                    }
                    if (entry is not null)
                    {
                        entry.LastUse=now;
                        if (entry.Retry>now) return entry.Value;
                        if (entry.Loading is null or {IsCompleted:true}) entry.Loading=Refresh(key,entry,fetch);
                        load=entry.Loading;
                    }
                }
                if (load is not null) return await load.WaitAsync(token).ConfigureAwait(false);
                await space!.WaitAsync(token).ConfigureAwait(false);
            }
        }

        private async Task<TValue?> Refresh(TKey key,Entry entry,Func<TKey,Task<TValue>> fetch)
        {
            await downloads.WaitAsync().ConfigureAwait(false);
            try
            {
                var value=await fetch(key).ConfigureAwait(false);
                lock(sync){entry.Value=value;entry.Retry=DateTimeOffset.UtcNow+lifetime;}
            }
            catch(Exception ex) when(ex is HttpRequestException or IOException or InvalidDataException or XmlException or JsonException or OperationCanceledException)
            {
                System.Diagnostics.Trace.TraceWarning("IPTV guide refresh failed ({0}).",ex.GetType().Name);
                lock(sync)entry.Retry=DateTimeOffset.UtcNow.AddMinutes(1);
            }
            finally { downloads.Release(); }
            return entry.Value;
        }
    }
}
