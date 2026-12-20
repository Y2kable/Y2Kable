using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Y2Kable.Core;

/// <summary>Admin Tools' server-wide organization preference, shared with portable setup.
/// This never changes MediaRoot, catalog paths, media sources or schedules.</summary>
public sealed class ParentMediaFolderStore
{
    readonly string path;
    public ParentMediaFolderStore(string? configurationPath = null) =>
        path = Path.GetFullPath(configurationPath ?? Y2KableRuntimeConfig.ResolveFilePath());

    public string Read()
    {
        var config = ReadConfig();
        // Empty means explicitly cleared; missing/null inherits an explicitly saved legacy root.
        return (config["ParentMediaFolder"]?.GetValue<string>() ??
                config["MediaRoot"]?.GetValue<string>() ?? "").Trim();
    }

    JsonObject ReadConfig()
    {
        _ = Y2KableRuntimeConfig.Load(path); // Refuse damaged/unsupported installation settings.
        return JsonNode.Parse(File.ReadAllText(path))?.AsObject()
            ?? throw new InvalidDataException("The server settings could not be read.");
    }

    public static (string Folder, string? Error) Check(string? selected)
    {
        if (string.IsNullOrWhiteSpace(selected)) return ("", null);
        try
        {
            if (!Path.IsPathFullyQualified(selected))
                return ("", "Choose a complete folder location.");
            var full = Path.GetFullPath(selected.Trim());
            if (!Directory.Exists(full)) return (full, "This folder is unavailable. Its drive may be disconnected, or the folder may no longer exist.");
            // Exists alone does not prove that this account can browse the directory.
            using var entries = Directory.EnumerateFileSystemEntries(full).GetEnumerator();
            _ = entries.MoveNext();
            return (full, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        { return (selected, "Windows could not open this folder. Check its location and access permissions."); }
    }

    public void Save(string? selected)
    {
        var checkedFolder = Check(selected);
        if (checkedFolder.Error is not null) throw new IOException(checkedFolder.Error);
        // Reload under a common lock; preserve unknown fields and concurrent parent-folder edits.
        using var gate = new Mutex(false, "Local\\Y2Kable.ParentMedia." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))));
        try { gate.WaitOne(); } catch (AbandonedMutexException) { }
        try
        {
            var config = ReadConfig();
            config["ParentMediaFolder"] = checkedFolder.Folder;
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Replace(temporary, path, path + ".bak");
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { gate.ReleaseMutex(); }
    }

    public static string Create(string parent, string name)
    {
        var check = Check(parent);
        if (check.Error is not null || check.Folder.Length == 0)
            throw new IOException(check.Error ?? "Choose where to create the folder.");
        var leaf = name.Trim();
        if (leaf.Length == 0 || leaf is "." or ".." || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Enter a folder name without slashes or special path characters.");
        var folder = Path.Combine(check.Folder, leaf);
        Directory.CreateDirectory(folder);
        return folder;
    }

    public string BrowseStart()
    {
        try { var choice = Check(Read()); if (choice.Error is null && choice.Folder.Length > 0) return choice.Folder; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }
}
