using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Y2Kable.AdminTools;

internal static class LocalFolderScan
{
    // The whole-library endpoint can acknowledge a dropped request. The folder
    // endpoint reports contention, so callers can retry within their existing wait.
    internal static async Task<bool> TryStartAsync(HttpClient http, string sourceId, string libraryId,
        string folder, CancellationToken token)
    {
        var source = $"/api/media-sources/{sourceId}";
        var status = await http.GetFromJsonAsync<JsonObject>($"{source}/all/status", token);
        if (status?["state"]?.ToString() is "queued" or "in_progress") return false;

        using var response = await http.PostAsJsonAsync($"{source}/libraries/{libraryId}/scan-folder",
            new { folder }, token);
        if (response.StatusCode == HttpStatusCode.Conflict) return false;
        response.EnsureSuccessStatusCode();
        return true;
    }
}
