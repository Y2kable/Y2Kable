using System.Text.Json;

namespace Y2Kable.Core;

/// <summary>Service addresses and installation paths for this PC.</summary>
public sealed record Y2KableRuntimeConfig(
    int SchemaVersion,
    string TunarrBaseUrl,
    string HouseholdServerUrl,
    string MediaRoot,
    string LibraryRoot,
    string TunarrRoot,
    string TunarrExecutable,
    string ReserveHelper,
    string ClientExecutable,
    string HouseholdServerExecutable)
{
    public const int CurrentSchemaVersion = 1;

    // Optional browsing preference. MediaRoot remains the legacy catalog mapping.
    public string? ParentMediaFolder { get; init; }

    public static string DefaultFilePath => Path.Combine(
        BetaPaths.LocalData(),
        "Y2Kable", "server-config.json");

    public string ProgramCatalogRoot => Path.Combine(LibraryRoot, "Programs");
    public string LegacyLibraryPath => Path.Combine(LibraryRoot, "media-library.json");

    public static string ResolveFilePath(string? baseDirectory = null, string? localApplicationData = null)
    {
        // Check the installation tree first because launchers can see different application data
        // folders.
        for (var directory = new DirectoryInfo(baseDirectory ?? AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "server-config.json");
            if (File.Exists(candidate)) return candidate;
        }
        return Path.Combine(localApplicationData ?? BetaPaths.LocalData(), "Y2Kable", "server-config.json");
    }

    public static Y2KableRuntimeConfig Defaults()
    {
        var data=BetaPaths.LocalData();
        var portable=File.Exists(Path.Combine(Directory.GetParent(data)!.FullName,".y2kable-beta"));
        var installRoot=portable?Directory.GetParent(data)!.FullName:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Cable");
        return new(
        CurrentSchemaVersion,
        "http://127.0.0.1:8000",
        "http://127.0.0.1:9898",
        "",
        Path.Combine(installRoot, portable?"Library":"Y2Kable Library"),
        portable?Path.Combine(installRoot,"Data","Tunarr"):Path.Combine(installRoot,"Tunarr"),
        portable?Path.Combine(installRoot,"Tools","tunarr.exe"):Path.Combine(installRoot,"Tunarr","tunarr-v1.3.13-win-x64.exe"),
        Path.Combine(installRoot, "Tunarr", "y2kable-channel-reserve.ps1"),
        Path.Combine(installRoot, "Development", "Y2Kable", "bin", "Release", "net10.0-windows", "Y2Kable.exe"),
        Path.Combine(installRoot, "Development", "Y2Kable.Server", "bin", "Release", "net10.0-windows", "Y2Kable TV Service.exe"));
    }

    public static Y2KableRuntimeConfig Load(string? path = null)
    {
        path ??= ResolveFilePath();
        if (!File.Exists(path)) throw new FileNotFoundException(
            "Y2Kable installation settings are missing. Run the Y2Kable setup or launcher to repair the installation.", path);
        var value = JsonSerializer.Deserialize<Y2KableRuntimeConfig>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Y2Kable server settings could not be read. The existing file was left untouched.");
        // Preserve an explicitly absent legacy root; registered programs own their locations.
        value.Validate();
        return value;
    }

    public void Save(string? path = null)
    {
        Validate();
        path ??= ResolveFilePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
            throw new InvalidDataException("This Y2Kable server-settings version is not supported. Nothing was changed.");
        ValidateLoopbackHttp(TunarrBaseUrl, nameof(TunarrBaseUrl));
        ValidateLoopbackHttp(HouseholdServerUrl, nameof(HouseholdServerUrl));
        if (!string.IsNullOrWhiteSpace(MediaRoot) && !Path.IsPathFullyQualified(MediaRoot))
            throw new InvalidDataException("The legacy media location must be a full path when provided.");
        foreach (var path in new[] { LibraryRoot, TunarrRoot, TunarrExecutable, ReserveHelper, ClientExecutable, HouseholdServerExecutable })
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new InvalidDataException("Y2Kable installation locations must be full paths.");
    }

    private static void ValidateLoopbackHttp(string value, string name)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp || !uri.IsLoopback)
            throw new InvalidDataException($"{name} must currently be a local-only HTTP address.");
    }
}
