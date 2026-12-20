using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Y2Kable.AdminTools;

internal sealed record ImportDraftRow(ProgramCandidate Candidate, string SeasonText, string EpisodeText, string ImportStatus = "");
internal sealed record ImportDraft(int Version, ProgramAnalysis Analysis, ProgramImportRequest Request,
    string YearText, ImportDraftRow[] Rows, DateTimeOffset SavedAt)
{
    // Unchecked sources belong only to this private draft, never to a saved
    // assignment or a channel export. Keep prepared clips in their exact positions.
    public Dictionary<string, ProgramBumperChoice[]>? PendingBumpers { get; init; }
}

internal static class ImportSessionStore
{
    internal static string Root => Path.Combine(BetaPaths.LocalData(), "Y2Kable", "AdminTools", "Imports");
    internal static string LogPath => Path.Combine(Root, "Import.log");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    internal static string Save(ImportDraft draft, string? root = null)
    {
        root ??= Root;
        Directory.CreateDirectory(root);
        var identity = Path.GetFullPath(draft.Analysis.SelectionPath).TrimEnd('\\', '/').ToUpperInvariant();
        var label = Path.GetFileNameWithoutExtension(draft.Analysis.SelectionPath.TrimEnd('\\', '/'));
        label = string.Concat(label.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (label.Length > 55) label = label[..55];
        var name = label + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..12];
        var path = Path.Combine(root, name + ".y2import.json");
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(draft, Json));
            File.Move(pending, path, true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
        return path;
    }
    internal static ImportDraft Read(string path)
    {
        var draft = JsonSerializer.Deserialize<ImportDraft>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("This saved import is empty.");
        if (draft.Version != 1 || draft.Request.EditContext is not null || draft.Rows.Length == 0)
            throw new InvalidDataException("This is not a supported unfinished import.");
        if (!string.Equals(draft.Analysis.SelectionPath, draft.Request.SourceFolder, StringComparison.OrdinalIgnoreCase)
            || draft.Rows.Select(r => r.Candidate.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != draft.Rows.Length)
            throw new InvalidDataException("This saved import contains conflicting file entries.");
        return draft;
    }
    internal static string FailureMessage(Exception error, bool userStopped = false) => userStopped
        ? "Stopped by you. Your reviewed choices are kept."
        : error is OperationCanceledException or TimeoutException
            ? "The server request timed out. This was not a cancellation by you. Check that Tunarr is running, then retry. Your reviewed choices are kept."
            : "Could not finish: " + error.Message + " Your reviewed choices are kept. See Open import log for details.";
    internal static void Log(string stage, string details)
    {
        // Logging must not conceal the original error if the log destination is unavailable.
        try
        {
            Directory.CreateDirectory(Root);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 4_000_000)
                File.Move(LogPath, LogPath + ".previous", true);
            File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} | {stage}\n{details}\n\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
