using System.Text.Json;
using System.Text.Json.Serialization;
using Y2Kable.Core;
namespace Y2Kable.Server;

// Machine-local portal and versioned client-connection settings; old viewer fields remain readable.
public sealed class NetworkConfig
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 9899;
    public bool ClientConnectionsEnabled {get;set;}
    public int ClientPort {get;set;}=9900;
    public int DiscoveryPort {get;set;}=9897;
    public string RuntimeConfigPath { get; set; } = "";
    public string FamilyPath { get; set; } = "";
    public string ClientStatePath { get; set; } = "";
    public string ViewingProfileId { get; set; } = "";
    public string PrototypeAccessCode { get; set; } = "";
    // Content stores must follow the explicitly configured host installation.
    // The portal can run outside that directory; ambient AppData discovery is wrong there.
    [JsonIgnore] public string ContentSettingsRoot => Path.GetDirectoryName(Path.GetFullPath(RuntimeConfigPath))!;
    [JsonIgnore] public string ServerId => "y2kable";
    [JsonIgnore] public string ServerName => "Y2Kable";
    [JsonIgnore] public string MediaRoot { get; set; } = "";
    [JsonIgnore] public string ProgramCatalogRoot { get; set; } = "";
    [JsonIgnore] public string LegacyLibraryPath { get; set; } = "";
    [JsonIgnore] public string ChannelPolicyRoot { get; set; } = "";
    [JsonIgnore] public string LibraryStateRoot { get; set; } = "";
    [JsonIgnore] public string TunarrBaseUrl { get; set; } = "";
    [JsonIgnore] public string HouseholdServerUrl { get; set; } = "http://127.0.0.1:9898";

    public static NetworkConfig Load(string path)
    {
        var c = JsonSerializer.Deserialize<NetworkConfig>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Invalid viewer settings.");
        if (c.Port is < 1 or > 65535 || c.Port == 9898 ||
            !Path.IsPathFullyQualified(c.RuntimeConfigPath) || !Path.IsPathFullyQualified(c.FamilyPath) ||
            string.IsNullOrWhiteSpace(c.ViewingProfileId))
            throw new InvalidDataException("Viewer requires a port other than management 9898, full paths, and an existing profile ID.");
        if(c.ClientConnectionsEnabled && (c.ClientPort is <1 or >65535 || c.ClientPort==c.Port || c.ClientPort==9898 || c.DiscoveryPort is <1 or >65535))
            throw new InvalidDataException("Choose a separate HTTPS client port and a valid discovery port.");
        c.PrototypeAccessCode ??= "";
        c.ClientStatePath = ClientStateDirectory.Resolve(path,c.ClientStatePath,c.FamilyPath);
        c.UseRuntime(Y2KableRuntimeConfig.Load(c.RuntimeConfigPath));
        _ = new Y2Kable.AdminTools.FamilySettingsStore(c.FamilyPath).Load();
        return c;
    }
    public void UseRuntime(Y2KableRuntimeConfig runtime)
    {
        TunarrBaseUrl = runtime.TunarrBaseUrl;
        HouseholdServerUrl = runtime.HouseholdServerUrl;
        MediaRoot = runtime.MediaRoot;
        ProgramCatalogRoot = runtime.ProgramCatalogRoot;
        LegacyLibraryPath = runtime.LegacyLibraryPath;
        LibraryStateRoot = Path.Combine(runtime.LibraryRoot, "Maintenance");
        ChannelPolicyRoot = Path.Combine(Path.GetDirectoryName(FamilyPath)!, "channels");
    }
}
