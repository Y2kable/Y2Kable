using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Y2Kable.Core;

public sealed record SavedStream(string Id, string Name, string Link);
public sealed record StreamsSnapshot(string Revision, SavedStream[] Items);
public sealed record StreamsRequest(string Action, string? Pin = null, string? Revision = null, string? Id = null, string? Name = null, string? Link = null);

/// <summary>One host-owned library; revisions prevent lost edits across PCs.</summary>
public sealed class StreamsLibrary
{
    readonly string path;
    readonly string mutexName;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public StreamsLibrary(string? root = null)
    {
        path = Path.Combine(root ?? Path.GetDirectoryName(new ChannelBrandingStore().Root)!, "streams.json");
        mutexName = "Y2Kable.Streams." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
    }
    T Locked<T>(Func<T> work)
    {
        using var mutex = new Mutex(false, mutexName);
        bool acquired;
        try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); } catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new IOException("The External Video library is busy. Try again.");
        try { return work(); } finally { mutex.ReleaseMutex(); }
    }
    StreamsSnapshot Read() => File.Exists(path)
        ? JsonSerializer.Deserialize<StreamsSnapshot>(File.ReadAllText(path), Json) ?? throw new IOException("The External Video library could not be read.")
        : new("", []);
    public StreamsSnapshot Load() => Locked(Read);
    public StreamsSnapshot Apply(StreamsRequest request) => Locked(() =>
    {
        var current = Read();
        if (request.Action == "list") return current;
        if (request.Revision != current.Revision) throw new InvalidOperationException("The library changed on another PC. Reopen this entry and try again.");
        var items = current.Items.ToList();
        var index = items.FindIndex(i => i.Id == request.Id);
        if (request.Action is "edit" or "delete" && index < 0) throw new ArgumentException("This video no longer exists. Choose another entry.");
        if (request.Action == "delete") items.RemoveAt(index);
        else if (request.Action is "add" or "edit")
        {
            var name = request.Name?.Trim() ?? "";
            var link = request.Link?.Trim() ?? "";
            if (name.Length is < 1 or > 200 || name.Any(char.IsControl)) throw new ArgumentException("Enter a name of up to 200 characters.");
            ValidateLink(link);
            if (items.Count >= 2000 && request.Action == "add") throw new ArgumentException("The library has reached its 2,000-video limit.");
            var item = new SavedStream(index < 0 ? Guid.NewGuid().ToString("N") : items[index].Id, name, link);
            if (request.Action == "add") items.Add(item); else items[index] = item;
        }
        else throw new ArgumentException("Unknown External Video action.");
        var saved = new StreamsSnapshot(Guid.NewGuid().ToString("N"), items.ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, JsonSerializer.Serialize(saved, Json)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return saved;
    });
    public static Uri ValidateLink(string link)
    {
        if (link.Length > 8192 || link.Any(char.IsControl) || !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0)
            throw new ArgumentException("Enter an HTTP or HTTPS video or webpage link without a username or password in the address.");
        return uri;
    }
}
