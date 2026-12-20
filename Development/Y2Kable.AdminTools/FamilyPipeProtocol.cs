using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Y2Kable.AdminTools;

public sealed record FamilyDeviceStatus(string Id,string ProfileId,string Name,string ComputerName,bool Online,
    DateTimeOffset? LastSeen,bool Applied,string? PlaybackState,string? AppVersion,string? WebRoute=null,string? AppliedWebOverride=null);
public sealed record FamilyServerSnapshot(FamilySettings Settings,HouseholdServerIdentity Server,FamilyDeviceStatus[] Devices);
public sealed record FamilyPlayerReport(int ProcessId,DateTimeOffset ProcessStartedAt,string Revision,bool KidMode,bool BedtimeBlocked,bool DirectPlay) { public string? WebRoute {get;init;} public string? AppliedWebOverride {get;init;} public string? PlaybackMode {get;init;} public Y2Kable.Aux3ReceiverInfo? Aux3 {get;init;} }
public sealed record FamilyPipeRequest(string Operation,FamilySettings? Settings=null,string? Revision=null,FamilyPlayerReport? Player=null);
public sealed record FamilyPipeResponse(FamilyServerSnapshot? Snapshot=null,string? Error=null);

// Same-Windows-user desktop administration only. Never exposed over HTTP/LAN.
public static class FamilyPipeProtocol
{
    public static string Name(string stateFolder)=>"Y2Kable.Family."+Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Path.GetFullPath(stateFolder).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())))[..32];
    public static async Task Write<T>(Stream stream,T value,CancellationToken token)
    {
        var data=JsonSerializer.SerializeToUtf8Bytes(value);
        if(data.Length>1024*1024)throw new InvalidDataException("Family settings are too large.");
        await stream.WriteAsync(BitConverter.GetBytes(data.Length),token).ConfigureAwait(false);
        await stream.WriteAsync(data,token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
    public static async Task<T> Read<T>(Stream stream,CancellationToken token)
    {
        var header=new byte[4];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        var size=BitConverter.ToInt32(header);
        if(size is <1 or >1024*1024)throw new InvalidDataException("Invalid family settings message.");
        var data=new byte[size];await stream.ReadExactlyAsync(data,token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(data)??throw new InvalidDataException("Empty family settings response.");
    }
    public static async Task<FamilyServerSnapshot> Call(string pipeName,FamilyPipeRequest request)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            await Write(pipe,request,timeout.Token).ConfigureAwait(false);
            var result=await Read<FamilyPipeResponse>(pipe,timeout.Token).ConfigureAwait(false);
            if(result.Error is not null)throw new InvalidOperationException(result.Error);
            return result.Snapshot??throw new IOException("The family server returned no settings.");
        }
        catch(OperationCanceledException){throw new IOException("The household server is unavailable. Saved settings have not been replaced.");}
    }
}
