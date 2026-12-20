using System;
using System.IO;
using System.Threading;

namespace Y2Kable.Themes;

// Desktop apps and apps opened by a packaged launcher can see different
// physical copies of LocalAppData. Give both processes one per-user library.
internal static class ViewerThemeProfile
{
    internal static string Open(string legacyRoot, string viewerDirectory, string? userHome = null)
    {
        for (var dir = new DirectoryInfo(viewerDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, ".y2kable-beta")))
                return legacyRoot;

        var role = Path.GetFileName(Path.TrimEndingDirectorySeparator(legacyRoot));
        var home = userHome ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var root = Path.Combine(home, ".y2kable", "Appearance", role);
        var previous = new ThemeStore(legacyRoot);
        var current = new ThemeStore(root);
        using var gate = new Mutex(false, @"Local\Y2Kable.ThemeMigration."+role);
        try { if (!gate.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("The theme library is busy. Try again."); }
        catch (AbandonedMutexException) { }
        try
        {
            if (Directory.Exists(previous.Themes))
            {
                foreach (var directory in Directory.EnumerateDirectories(previous.Themes))
                {
                    var id = Path.GetFileName(directory);
                    if (id.StartsWith(".") || ThemeStore.IsBuiltIn(id) || id is "Preset-Classic-Green" or "Preset-Rose") continue;
                    if (File.Exists(Path.Combine(current.Folder(id), "theme.json")) || !File.Exists(Path.Combine(directory,"theme.json"))) continue;
                    try
                    {
                        var old = previous.Load(id);
                        current.Save(old.Definition, id, old.Folder);
                    }
                    catch (Exception error) when (error is IOException or ArgumentException or System.Text.Json.JsonException or NotSupportedException)
                    {
                        System.Diagnostics.Debug.WriteLine("Could not import theme "+id+": "+error.Message);
                    }
                }
            }
            if (!File.Exists(current.Selection) && File.Exists(previous.Selection))
                {current.Select(previous.SelectedId());current.SetGloss(previous.GlossEnabled());}
        }
        finally { gate.ReleaseMutex(); }
        return root;
    }
}
