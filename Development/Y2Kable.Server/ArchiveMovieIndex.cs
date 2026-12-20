using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;

namespace Y2Kable.Server;

// VLC can seek just before the index immediately after reading the entire index.
// Keep one complete, validated end-of-file MP4 index, never a movie body.
internal sealed class ArchiveMovieIndex
{
    const int MaxIndexBytes = 8 * 1024 * 1024;
    const int MaxPrefixBytes = 4096;
    sealed record Entry(string Url, string ETag, long Total, long Start, byte[] Bytes);
    Entry? last;
    readonly SemaphoreSlim filling = new(1, 1);

    public async Task<bool> TrySend(HttpContext context, string url, HttpResponseMessage response,
        Stream stream, ReadOnlyMemory<byte> prefix, Func<CancellationToken,Task<HttpResponseMessage>> reopen, TimeSpan idle)
    {
        var h = response.Content.Headers;
        if (response.StatusCode != HttpStatusCode.PartialContent || response.Headers.ETag is not { IsWeak:false } tag ||
            h.ContentRange is not { Unit:"bytes", From:long start, To:long end, Length:long total } ||
            start <= 0 || end >= total || h.ContentEncoding.Count != 0 || h.ContentLength != end-start+1) return false;

        var token = context.RequestAborted;
        var cached = Volatile.Read(ref last);
        if (cached != null && cached.Url == url && cached.ETag == tag.Tag && cached.Total == total &&
            start >= cached.Start-MaxPrefixBytes && end >= cached.Start)
        {
            int leading = (int)Math.Max(0,cached.Start-start);
            if (leading > 0)
            {
                var bytes = new byte[leading];
                int copied = Math.Min(prefix.Length,leading);
                prefix[..copied].CopyTo(bytes);
                await ReadRest(stream, bytes.AsMemory(copied), token, idle);
                await context.Response.Body.WriteAsync(bytes,token);
            }
            long from = start+leading;
            await context.Response.Body.WriteAsync(cached.Bytes.AsMemory((int)(from-cached.Start),(int)(end-from+1)),token);
            return true;
        }

        long size = end-start+1;
        if (end != total-1 || size > MaxIndexBytes || prefix.Length < 8 ||
            !prefix.Span[4..8].SequenceEqual("moov"u8) || BinaryPrimitives.ReadUInt32BigEndian(prefix.Span) != size ||
            !filling.Wait(0)) return false;
        try
        {
            using var reads = CancellationTokenSource.CreateLinkedTokenSource(token);
            var bytes = new byte[(int)size];
            prefix.CopyTo(bytes);
            var first = ReadRest(stream,bytes.AsMemory(prefix.Length),reads.Token,idle);
            // Only a slow index gets a second chance via the original Archive address.
            // An ordinary video read never issues a speculative connection.
            var grace = Task.Delay(TimeSpan.FromSeconds(5),reads.Token);
            if (await Task.WhenAny(first,grace) == first && first.IsCompletedSuccessfully)
                await first;
            else
            {
                token.ThrowIfCancellationRequested();
                var alternate = ReadAlternate();
                try
                {
                    if (await Task.WhenAny(first,alternate) == first && first.IsCompletedSuccessfully)
                        await first;
                    else
                    {
                        try { bytes = await alternate; }
                        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
                        { await first; }
                    }
                }
                finally
                {
                    reads.Cancel();
                    try { await Task.WhenAll(first,alternate); }
                    catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException) { }
                }
            }
            reads.Cancel();
            token.ThrowIfCancellationRequested();
            Volatile.Write(ref last,new Entry(url,tag.Tag,total,start,bytes));
            await context.Response.Body.WriteAsync(bytes,token);
            return true;

            async Task<byte[]> ReadAlternate()
            {
                using var other = await reopen(reads.Token);
                if (other.StatusCode != HttpStatusCode.PartialContent || !tag.Equals(other.Headers.ETag) ||
                    !h.ContentRange.Equals(other.Content.Headers.ContentRange) || other.Content.Headers.ContentLength != size ||
                    other.Content.Headers.ContentEncoding.Count != 0)
                    throw new IOException("The Archive index changed during the seek.");
                var result = new byte[(int)size];
                await using var input = await other.Content.ReadAsStreamAsync(reads.Token);
                await ReadRest(input,result,reads.Token,idle);
                if (!result.AsSpan(0,prefix.Length).SequenceEqual(prefix.Span)) throw new IOException("Archive index header changed.");
                return result;
            }
        }
        finally { filling.Release(); }
    }

    static async Task ReadRest(Stream input, Memory<byte> remaining, CancellationToken token, TimeSpan idle)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        while (!remaining.IsEmpty)
        {
            deadline.CancelAfter(idle);
            int count = await input.ReadAsync(remaining,deadline.Token);
            if (count == 0) throw new EndOfStreamException();
            remaining = remaining[count..];
        }
    }
}
