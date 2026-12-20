using System;
using System.IO;
// Look for the portable marker in parent directories because each viewer can live in a component
// subfolder.
internal static class PortableDataPaths
{
    internal static string LocalData() => Resolve(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    internal static string Resolve(string applicationDirectory, string fallback)
    {
        for (var directory = new DirectoryInfo(applicationDirectory); directory != null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, ".y2kable-beta")))
                return Path.Combine(directory.FullName, "Data");
        return fallback;
    }
}
