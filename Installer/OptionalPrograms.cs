namespace Y2Kable.Installer;

// A suggested directory or an old receipt is not evidence that an optional
// application is installed. Explicit additions exist only in this setup plan.
internal static class OptionalPrograms
{
    internal static readonly string[] Names = ["Station", "Sender"];
    internal static string Executable(string name) => name == "Settings" ? "Y2Ksettings.exe" : name == "Station" ? "Y2Kstation.exe" : "Y2Kable.StreamSender.exe";
    internal static bool Present(Installation i, string name) => i.Components.TryGetValue(name, out var folder) && File.Exists(Path.Combine(folder, Executable(name)));
    internal static bool Selected(Installation i,string component) =>
        i.SelectedComponents is null || i.SelectedComponents.Contains(component is "Admin" or "Portal" or "Server" or "TunarrExe" ? i.Role : component);

    internal static bool InScope(Installation i,string logical)
    {
        var parts=logical.Split('/');
        if(parts.Length>=3 && parts[0]=="Programs")return Selected(i,parts[1]);
        if((logical==InstallationOwnership.UninstallerName(i.Role)||logical==".y2kable-beta") && i.Fresh)return true;
        return Selected(i,i.Role);
    }
    internal static bool Includes(Installation i, string logical)
    {
        var parts = logical.Replace('\\', '/').Split('/');
        return parts.Length < 3 || parts[0] != "Programs" || !Names.Contains(parts[1]) || i.Components.ContainsKey(parts[1]);
    }
    internal static Installation Plan(Installation i)
    {
        if (i.Role == "Sender" || i.SelectedComponents is not null) return i;
        var parts = new Dictionary<string, string>(i.Components);
        foreach (var name in Names)
        {
            if (i.OptionalAdditions.Contains(name)) continue;
            if (Present(i, name)) continue;
            parts.Remove(name);
            var bundled = Path.Combine(i.Root, "Programs", name);
            if (!i.Fresh && File.Exists(Path.Combine(bundled, Executable(name)))) parts[name] = bundled;
        }
        var result = i with { Components = parts, SenderInstallationRoot = parts.ContainsKey("Sender") ? i.SenderInstallationRoot : null };
        // Missing applications' remnants are preserved on disk, not retired by
        // the update's obsolete-file cleanup or relocated through fallback paths.
        return result with { Files = i.Files.Where(f => Includes(result, f.LogicalPath)).ToArray() };
    }
}
