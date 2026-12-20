// Use the nearest marked installation's Data folder, falling back to local application data.
internal static class BetaPaths {
    internal static string LocalData() => Resolve(System.AppContext.BaseDirectory, System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData));
    internal static string Resolve(string applicationDirectory, string fallback) {
        for (var d = new System.IO.DirectoryInfo(applicationDirectory); d != null; d = d.Parent)
            if (System.IO.File.Exists(System.IO.Path.Combine(d.FullName, ".y2kable-beta")))
                return System.IO.Path.Combine(d.FullName, "Data");
        return fallback;
    }
}
