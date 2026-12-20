using System.IO.Compression;
using System.Xml;
using System.Text;

namespace Y2Kable.Core;

public static partial class InternetSource
{
    internal const int GuideLimit = 96 * 1024 * 1024;
    internal static XmlReaderSettings GuideXmlSettings() => new()
    {
        Async = true, DtdProcessing = DtdProcessing.Ignore, XmlResolver = null,
        MaxCharactersInDocument = GuideLimit, IgnoreComments = true, IgnoreProcessingInstructions = true
    };

    // Both limits also apply to chunked responses. All reads, including reads made by
    // XmlReader without a caller token, share the overall request deadline.
    internal static async Task<T> ReadGuideResource<T>(string url, string? userAgent, string? referrer,
        int byteLimit, Func<Stream, CancellationToken, Task<T>> parse)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, Url(url));
        if (!string.IsNullOrWhiteSpace(userAgent)) request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        if (!string.IsNullOrWhiteSpace(referrer)) request.Headers.Referrer = Url(referrer);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > byteLimit) throw new IOException("Guide download exceeds its size limit.");
        await using var network = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] prefix = new byte[2];
        var count = await network.ReadAtLeastAsync(prefix, 2, false, token).ConfigureAwait(false);
        using var input = new GuideStream(network, prefix.AsMemory(0,count), byteLimit, token);
        if (count != 2 || prefix[0] != 0x1f || prefix[1] != 0x8b)
            return await parse(input, token).ConfigureAwait(false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress, leaveOpen:true);
        using var expanded = new GuideStream(gzip, default, byteLimit, token);
        return await parse(expanded, token).ConfigureAwait(false);
    }

    private sealed class GuideStream(Stream source, ReadOnlyMemory<byte> prefix, long limit, CancellationToken deadline) : Stream
    {
        private long remaining = limit;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            deadline.ThrowIfCancellationRequested();
            int read;
            if (!prefix.IsEmpty)
            {
                read = Math.Min(prefix.Length, buffer.Length);
                prefix[..read].CopyTo(buffer);
                prefix = prefix[read..];
            }
            else read = await source.ReadAsync(buffer, deadline).ConfigureAwait(false);
            remaining -= read;
            if (remaining < 0) throw new IOException("Guide exceeds its size limit.");
            return read;
        }
        public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset,count),token).AsTask();
        public override int Read(byte[] buffer,int offset,int count) => ReadAsync(buffer,offset,count,deadline).GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count) => throw new NotSupportedException();
    }

    internal static async Task<Dictionary<string, InternetListing[]>> ParseGuideAsync(XmlReader reader, CancellationToken token)
    {
        var groups = new Dictionary<string, List<InternetListing>>(StringComparer.Ordinal);
        int count = 0;
        var textBuffer = new char[1024];
        if (await reader.MoveToContentAsync().ConfigureAwait(false) != XmlNodeType.Element || reader.Name != "tv")
            throw new XmlException("Expected an XMLTV document.");
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1 || reader.Name != "programme") continue;
            if (++count > 300_000) throw new IOException("Guide exceeds the programme limit.");
            var id = reader.GetAttribute("channel");
            var start = Date(reader.GetAttribute("start"));
            var stop = Date(reader.GetAttribute("stop"));
            if (string.IsNullOrEmpty(id) || id.Length > 512 || start is null || stop is null || stop <= start) continue;
            string? title = null, description = null;
            using (var programme = reader.ReadSubtree())
            {
                await programme.ReadAsync().ConfigureAwait(false);
                await programme.ReadAsync().ConfigureAwait(false);
                while (!programme.EOF)
                {
                    if (programme.NodeType == XmlNodeType.Element && programme.Depth == 1)
                    {
                        if (programme.Name == "title" && title is null)
                            title = (await ReadText(programme, textBuffer, 1024).ConfigureAwait(false)).Trim();
                        else if (programme.Name == "desc" && description is null)
                            description = await ReadText(programme, textBuffer, 4096).ConfigureAwait(false);
                        else await programme.SkipAsync().ConfigureAwait(false);
                    }
                    else if (!await programme.ReadAsync().ConfigureAwait(false)) break;
                }
            }
            if (!groups.TryGetValue(id, out var entries)) groups.Add(id, entries = []);
            entries.Add(new(string.IsNullOrEmpty(title) ? "Live Broadcast" : title, description ?? "", start.Value, stop.Value, !string.IsNullOrEmpty(title)));
        }
        return groups.ToDictionary(pair=>pair.Key, pair=>pair.Value.OrderBy(p=>p.Start).ToArray(), StringComparer.Ordinal);
    }

    private static async Task<string> ReadText(XmlReader reader, char[] buffer, int limit)
    {
        // XMLTV normally contains plain text. Preserve mixed text in provider feeds
        // and skip the remainder of unusually long descriptions without retaining it.
        using var field = reader.ReadSubtree();
        var text = new StringBuilder();
        while (await field.ReadAsync().ConfigureAwait(false))
        {
            if (field.NodeType is not (XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace)) continue;
            int read;
            while (text.Length < limit && (read = await field.ReadValueChunkAsync(buffer, 0,
                Math.Min(buffer.Length, limit - text.Length)).ConfigureAwait(false)) > 0)
                text.Append(buffer, 0, read);
        }
        field.Close();
        await reader.ReadAsync().ConfigureAwait(false);
        return text.ToString();
    }
}
