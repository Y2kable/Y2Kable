using System.IO;
namespace Y2Kable;

// A bounded, temporary ring on this PC. Windows deletes the open spool even if
// the viewer crashes. High-bitrate channels must not evict a short pause just
// because a few minutes of video exceed a small in-memory cache.
internal sealed class RetainedSegmentStore(long capacity=2L*1024*1024*1024) : IAsyncDisposable
{
    private sealed record Entry(long Offset,int Length);
    private readonly Dictionary<long,Entry> entries=[];
    private readonly object gate=new();
    private readonly SemaphoreSlim io=new(1);
    private FileStream? file;
    private long cursor;
    private bool closed;
    public bool Contains(long sequence){lock(gate)return entries.ContainsKey(sequence);}
    public async Task<byte[]?> Read(long sequence,CancellationToken token)
    {
        await io.WaitAsync(token).ConfigureAwait(false);
        try{
            Entry? entry;lock(gate)entries.TryGetValue(sequence,out entry);
            if(closed||entry is null||file is null)return null;
            var bytes=new byte[entry.Length];var read=0;
            while(read<bytes.Length){var count=await RandomAccess.ReadAsync(file.SafeFileHandle,bytes.AsMemory(read),entry.Offset+read,token).ConfigureAwait(false);if(count==0)throw new IOException("Incomplete retained video segment.");read+=count;}
            return bytes;
        }finally{io.Release();}
    }
    public async Task Store(long sequence,byte[] bytes,CancellationToken token)
    {
        if(bytes.LongLength>capacity)throw new IOException("Video segment exceeds the retained buffer capacity.");
        await io.WaitAsync(token).ConfigureAwait(false);
        try{
            if(closed||Contains(sequence))return;
            file??=new FileStream(Path.Combine(Path.GetTempPath(),"Y2Kable-stream-"+Guid.NewGuid().ToString("N")+".tmp"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,1,FileOptions.Asynchronous|FileOptions.RandomAccess|FileOptions.DeleteOnClose);
            if(cursor+bytes.Length>capacity)cursor=0;
            var offset=cursor;var end=offset+bytes.Length;
            // Invalidate ranges before overwriting them, including when a disk
            // write is canceled or fails. Readers share io with the writer.
            lock(gate)foreach(var key in entries.Where(p=>p.Value.Offset<end&&p.Value.Offset+p.Value.Length>offset).Select(p=>p.Key).ToArray())entries.Remove(key);
            await RandomAccess.WriteAsync(file.SafeFileHandle,bytes,offset,token).ConfigureAwait(false);
            lock(gate)entries[sequence]=new(offset,bytes.Length);
            cursor=end;
        }finally{io.Release();}
    }
    public async ValueTask DisposeAsync()
    {
        await io.WaitAsync().ConfigureAwait(false);
        try{closed=true;lock(gate)entries.Clear();if(file is not null){await file.DisposeAsync().ConfigureAwait(false);file=null;}}
        finally{io.Release();}
    }
}
