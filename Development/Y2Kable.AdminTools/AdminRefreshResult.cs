namespace Y2Kable.AdminTools;

internal sealed record AdminRefreshResult(AdminSnapshot Snapshot,
    IReadOnlyList<ProgramInventoryRow>? Inventory, bool MediaOnline, string? InventoryError = null);
