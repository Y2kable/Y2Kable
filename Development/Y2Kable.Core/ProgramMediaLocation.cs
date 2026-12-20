namespace Y2Kable.Core;

/// <summary>New registrations keep their actual folder; older catalogs retain their original root mapping.</summary>
public static class ProgramMediaLocation
{
    // Fresh installations can have no legacy root. Keep an absolute identity in
    // legacy bookkeeping fields; LibraryFolder remains the authoritative location.
    public static string RelativeOrAbsolute(string? legacyRoot, string path) =>
        string.IsNullOrWhiteSpace(legacyRoot) ? Path.GetFullPath(path) : Path.GetRelativePath(legacyRoot, path);
    public static string? Resolve(string legacyRoot, string? relative, string? folder)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(folder))
                return Path.IsPathFullyQualified(folder) ? Path.GetFullPath(folder) : null;
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || string.IsNullOrWhiteSpace(legacyRoot)) return null;
            var root = Path.GetFullPath(legacyRoot);
            var path = Path.GetFullPath(Path.Combine(root, relative));
            return path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
}
