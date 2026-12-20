using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Y2Kable.Core;

namespace Y2Kable;

internal static class ArchiveWarningReports
{
    static readonly SemaphoreSlim sending = new(1);
    static string QueueFolder(ConnectionSettings host) => Path.Combine(ClientRuntime.DataRoot, "Pending Archive warnings",
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(host.Server.ServerId+"|"+host.Server.CertificateSha256.ToUpperInvariant()))));

    public static void Enqueue(ArchiveWarning report)
    {
        try
        {
            var host = ClientRuntime.Settings ?? ClientRuntime.LoadSettings();
            if (host == null) return;
            var folder = QueueFolder(host);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"{report.Started.UtcTicks:D19}-{report.EventId:N}-{(report.Ended == null ? 0 : 1)}.json");
            File.WriteAllText(path+".tmp", JsonSerializer.Serialize(report));
            File.Move(path+".tmp", path, true);
            Flush(host);
        }
        catch (Exception ex) { PlaybackDiagnostics.Write("archive-warning-queue-failed",new {reason=ex.GetType().Name}); }
    }

    // Heartbeat also drains the queue after the Host comes back online.
    public static void Flush(ConnectionSettings host)
    {
        var folder=QueueFolder(host);
        if (!Directory.Exists(folder) || !sending.Wait(0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var http=ClientRuntime.Configured(host);
                http.Timeout=TimeSpan.FromSeconds(8);
                foreach (var path in Directory.EnumerateFiles(folder,"*.json").Order(StringComparer.Ordinal))
                {
                    using var body=new StringContent(await File.ReadAllTextAsync(path),Encoding.UTF8,"application/json");
                    using var response=await http.PostAsync("archive-warnings",body);
                    response.EnsureSuccessStatusCode();
                    File.Delete(path);
                }
            }
            catch (Exception ex) { PlaybackDiagnostics.Write("archive-warning-delivery-deferred",new {reason=ex.GetType().Name}); }
            finally { sending.Release(); }
        });
    }
}
