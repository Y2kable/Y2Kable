namespace Y2Kable.Contracts;

public sealed record ChannelWriteRequest(string? Name, int? Number, string? Logo, bool? Hidden,
    bool? HideDuringKidMode, bool ExpectedHidden, bool ExpectedHideDuringKidMode);
public sealed record OnDemandWriteRequest(bool? Included, string[]? Tags, string? ExpectedRevision);
public sealed record ClientFamilyPolicyContract(string Id, string Name, bool KidMode, bool Bedtime,
    string Start, string End, string? ComputerName);
public sealed record FamilyWriteRequest(string ExpectedRevision, string TimeZoneId,
    IReadOnlyList<ClientFamilyPolicyContract> Clients);
public sealed record PinWriteRequest(string ExpectedRevision, string? CurrentPin, string NewPin);
public sealed record FamilySettingsContract(string Revision, string TimeZoneId,
    IReadOnlyList<ClientFamilyPolicyContract> Clients, bool PinSet);
public sealed record CatalogItemContract(string Title, string Kind, string Duration, string Description,
    string? MediaId, string? StreamUrl, IReadOnlyList<CatalogItemContract> Children) { public bool OutOfRotation {get;init;} public string SourceLabel {get;init;}=""; }
public sealed record ServerHealthContract(string Status, string Service, string Machine, bool LocalOnly,
    DateTimeOffset CheckedAt);
public sealed record OperationResultContract(bool Succeeded, string Message);
