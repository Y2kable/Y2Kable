using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Y2Kable.AdminTools;

public sealed record ClientFamilyPolicy(string Id, string Name, bool KidMode = false,
    bool Bedtime = false, string Start = "22:00", string End = "07:00", string? ComputerName = null)
{ public string? WebRoute { get; init; } public bool? DirectPlay { get; init; } public bool LocalPlayback { get; init; } public int? ChannelSettleMilliseconds { get; init; } }
public sealed record HouseholdServerIdentity(string InstallationId, string ProfileId);
public sealed record HouseholdPin(string Salt, string Hash, int Iterations = 600_000)
{
    public void Validate()
    {
        try
        {
            if (Iterations is < 100_000 or > 2_000_000 || Convert.FromBase64String(Salt).Length != 16 || Convert.FromBase64String(Hash).Length != 32)
                throw new InvalidDataException("Stored PIN information is invalid. The file was left untouched.");
        }
        catch (Exception ex) when (ex is FormatException or ArgumentNullException)
        { throw new InvalidDataException("Stored PIN information is invalid. The file was left untouched."); }
    }
    public static bool IsValid(string pin) => pin.Length is >= 4 and <= 8 && pin.All(c => c is >= '0' and <= '9');
    public static HouseholdPin Create(string pin)
    {
        if (!IsValid(pin)) throw new ArgumentException("Use 4–8 digits for the PIN.");
        var salt = RandomNumberGenerator.GetBytes(16);
        return new(Convert.ToBase64String(salt), Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(pin, salt, 600_000, HashAlgorithmName.SHA256, 32)));
    }
    public bool Verify(string pin)
    {
        if (!IsValid(pin) || Iterations is < 100_000 or > 2_000_000) return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(Hash),
                Rfc2898DeriveBytes.Pbkdf2(pin, Convert.FromBase64String(Salt), Iterations, HashAlgorithmName.SHA256, 32));
        }
        catch (FormatException) { return false; }
    }
}
public sealed record FamilySettings(int SchemaVersion, string Revision, string TimeZoneId,
    List<ClientFamilyPolicy> Clients, HouseholdPin? Pin)
{
    public static FamilySettings Empty() => new(1, "", TimeZoneInfo.Local.Id,
        [new("local-" + Environment.MachineName, Environment.MachineName, ComputerName: Environment.MachineName)], null);
}

public sealed class FamilySettingsStore
{
    public string FilePath { get; }
    public string ServerIdentityPath => Path.ChangeExtension(FilePath, ".server.json");
    public FamilySettingsStore(string? path = null) => FilePath = path ?? Path.Combine(
        BetaPaths.LocalData(), "Y2Kable", "AdminTools", "family-controls.json");

    public FamilySettings Load()
    {
        if (!File.Exists(FilePath)) return FamilySettings.Empty();
        var settings = JsonSerializer.Deserialize<FamilySettings>(File.ReadAllText(FilePath))
            ?? throw new InvalidDataException("Family settings could not be read. The existing file was left untouched.");
        if (settings.SchemaVersion != 1 || settings.Clients is null || settings.Revision is null)
            throw new InvalidDataException("Unsupported family settings. The existing file was left untouched.");
        settings.Pin?.Validate();
        return settings;
    }

    public HouseholdServerIdentity? ReadServerIdentity()
    {
        if (!File.Exists(ServerIdentityPath)) return null;
        var identity = JsonSerializer.Deserialize<HouseholdServerIdentity>(File.ReadAllText(ServerIdentityPath));
        if (identity is null || !Guid.TryParse(identity.InstallationId, out _) || string.IsNullOrWhiteSpace(identity.ProfileId))
            throw new InvalidDataException("Server identity is invalid. The existing files were left untouched.");
        return identity;
    }

    // Only server/admin startup calls this. Clients consume the advertised identity.
    // Keep identity separate from settings so older clients cannot erase it on save.
    public HouseholdServerIdentity EnsureServerProfile(string? machineName = null)
    {
        machineName ??= Environment.MachineName;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        using var writeLock = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var settings = Load();
        var identity = ReadServerIdentity();
        var profile = identity is not null ? settings.Clients.SingleOrDefault(c => c.Id == identity.ProfileId)
            : settings.Clients.FirstOrDefault(c => c.Id.Equals("local-" + machineName, StringComparison.OrdinalIgnoreCase))
                ?? settings.Clients.FirstOrDefault(c => string.Equals(c.ComputerName, machineName, StringComparison.OrdinalIgnoreCase));
        // An editable nickname is never evidence of which computer is the server.
        profile ??= new(identity?.ProfileId ?? "local-" + machineName, machineName, ComputerName: machineName);
        if (identity is null)
        {
            identity = new(Guid.NewGuid().ToString("N"), profile.Id);
            var temp = ServerIdentityPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temp, JsonSerializer.Serialize(identity)); File.Move(temp, ServerIdentityPath); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        var existing = settings.Clients.SingleOrDefault(c => c.Id == identity.ProfileId);
        if (existing is null || existing.ComputerName != machineName || !File.Exists(FilePath))
        {
            var updated = profile with { ComputerName = machineName };
            var clients = settings.Clients.Select(c => c.Id == identity.ProfileId ? updated : c).ToList();
            if (existing is null) clients.Add(updated);
            Write(settings with { Clients = clients });
        }
        return identity;
    }

    public FamilySettings Save(FamilySettings settings, string expectedRevision)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        // A second Admin Tools window must not silently replace a newer edit.
        using var writeLock = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = Load();
        if (current.Revision != expectedRevision) throw new InvalidOperationException("Family settings changed in another window. Reload before saving.");
        var identity = ReadServerIdentity();
        if (identity is not null)
        {
            if (settings.Clients.Count(c => c.Id == identity.ProfileId) != 1)
                throw new InvalidOperationException("The Server PC profile cannot be removed or replaced.");
            // A request may change parental settings and nickname, never the server's actual hostname.
            var hostname = current.Clients.Single(c => c.Id == identity.ProfileId).ComputerName;
            settings = settings with { Clients = settings.Clients.Select(c => c.Id == identity.ProfileId ? c with { ComputerName = hostname } : c).ToList() };
        }
        if (settings.Clients.Any(c => c.LocalPlayback && c.Id != identity?.ProfileId))
            throw new ArgumentException("Local media files is available only for the Server PC.");
        return Write(settings);
    }

    private FamilySettings Write(FamilySettings settings)
    {
        Validate(settings);
        var saved = settings with { Revision = Guid.NewGuid().ToString("N") };
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(saved, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(FilePath)) File.Replace(temporary, FilePath, FilePath + ".bak");
            else File.Move(temporary, FilePath);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return saved;
    }

    public static void Validate(FamilySettings settings)
    {
        settings.Pin?.Validate();
        if (settings.Clients.Any(c => string.IsNullOrWhiteSpace(c.Id) || string.IsNullOrWhiteSpace(c.Name)))
            throw new ArgumentException("Give each PC profile a name.");
        if (settings.Clients.Select(c => c.Id).Distinct().Count() != settings.Clients.Count)
            throw new ArgumentException("PC profiles must have unique identities.");
        foreach (var client in settings.Clients)
        {
            if (client.LocalPlayback && client.DirectPlay is not null) throw new ArgumentException($"{client.Name}: choose one playback mode.");
            if (client.WebRoute is not (null or "direct" or "host")) throw new ArgumentException("Unknown web content playback route.");
            if (client.ChannelSettleMilliseconds is not (null or 0 or 500 or 1000)) throw new ArgumentException($"{client.Name}: choose Use PC setting, Off, 0.5 seconds, or 1 second for pixelation.");
            var start = ParseTime(client.Start); var end = ParseTime(client.End);
            if (client.Bedtime && start == end) throw new ArgumentException($"{client.Name}: bedtime start and end must be different.");
        }
        if (settings.Clients.Any(c => c.KidMode) && settings.Pin is null)
            throw new ArgumentException("Set the household PIN before saving Kid Mode as enabled.");
        _ = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId);
    }

    public static TimeOnly ParseTime(string value) =>
        TimeOnly.TryParseExact(value.Trim(), ["H:mm", "HH:mm", "h:mm tt", "hh:mm tt", "h:mmtt", "hh:mmtt"],
            CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var result)
            ? result : throw new ArgumentException("Enter a time such as 22:00 or 10:00 PM.");

    public static bool IsWithinBedtime(ClientFamilyPolicy policy, TimeOnly time)
    {
        if (!policy.Bedtime) return false;
        var start = ParseTime(policy.Start); var end = ParseTime(policy.End);
        return start < end ? time >= start && time < end : start > end && (time >= start || time < end);
    }
}
