using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;

namespace Y2Kable.Themes;

public sealed record LoadedTheme(string Id,string Folder,ThemeDefinition Definition);
public sealed class ThemeStore
{
    public string Root { get; }
    public string Themes => Path.Combine(Root,"Themes");
    public static bool IsBuiltIn(string id)=>id.Equals("Default",StringComparison.OrdinalIgnoreCase)||ThemePresets.All().Any(p=>p.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
    public string Selection => Path.Combine(Root,"appearance.json");
    public ThemeStore(string root) { Root=Path.GetFullPath(root); }
    public void EnsureDefault()
    {
        var folder=Folder("Default");Directory.CreateDirectory(folder);
        if(!File.Exists(Path.Combine(folder,"theme.json")))Atomic(Path.Combine(folder,"theme.json"),JsonSerializer.Serialize(new ThemeDefinition(),ThemeDefinition.Json));
        var readme=Path.Combine(folder,"README.txt");
        if(!File.Exists(readme))File.WriteAllText(readme,"Y2Kable Default theme\r\n\r\nThis file is a shareable copy of the built-in appearance.\r\nImport a copy or use Save Theme in Settings to make your own version.\r\nRestore Default always restores the original Y2Kable look.\r\n");
        foreach(var preset in ThemePresets.All()) {
            var presetFolder=Folder(preset.Id);Directory.CreateDirectory(presetFolder);
            var file=Path.Combine(presetFolder,"theme.json");
            // Seed artwork before its definition. Preserve customized themes and selection.
            bool categoryUpgrade=ThemePresets.IsOriginalDirecTV2(preset.Id,file);
            bool favoriteUpgrade=ThemePresets.IsOriginalTimeWarner1(preset.Id,file);
            bool osdUpgrade=ThemePresets.IsOriginalDishOsd(preset.Id,file);
            bool infoUpgrade=ThemePresets.IsOriginalComcastInfo(preset.Id,file);
            bool christmasUpgrade=ThemePresets.IsOriginalChristmasInfo(preset.Id,file);
            bool upgrade=christmasUpgrade||infoUpgrade||ThemePresets.IsOriginalHalloween(preset.Id,file)||categoryUpgrade||favoriteUpgrade||osdUpgrade;
            if(!File.Exists(file)||upgrade) {
                ThemePresets.WriteAssets(preset.Id,presetFolder,preset.Theme);
                if(upgrade)File.Copy(file,file+(christmasUpgrade?".before-blue-white-info.bak":infoUpgrade?".before-bottom-info.bak":osdUpgrade?".before-green-osd.bak":favoriteUpgrade?".before-color-favorites.bak":categoryUpgrade?".before-category-colors.bak":".before-bundled-artwork.bak"),true);
                Atomic(file,JsonSerializer.Serialize(preset.Theme,ThemeDefinition.Json));
            }
        }
    }
    public IEnumerable<(string Id,string Name)> List()
    {
        EnsureDefault();yield return ("Default","Default");
        foreach(var folder in Directory.EnumerateDirectories(Themes).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase)) {
            var id=Path.GetFileName(folder);if(id.Equals("Default",StringComparison.OrdinalIgnoreCase)||id.StartsWith(".")||Retired(id))continue;
            if(!File.Exists(Path.Combine(folder,"theme.json")))continue;
            string name;
            try{name=Read(folder).Name;}catch{name=id+" (needs attention)";}
            yield return (id,name);
        }
    }
    static bool Retired(string id)=>id is "Preset-Rose" or "Preset-Classic-Green";
    public string SelectedId()
    {
        if(!File.Exists(Selection))return "Default";
        using var doc=JsonDocument.Parse(File.ReadAllText(Selection));var id=doc.RootElement.GetProperty("theme").GetString()??"Default";return Retired(id)?"Default":id;
    }
    public LoadedTheme Load(string id)
    {
        EnsureDefault();var folder=Folder(id);
        var definition=id.Equals("Default",StringComparison.OrdinalIgnoreCase)?new ThemeDefinition():Read(folder);
        ValidateImages(folder,definition);return new(id,folder,definition);
    }
    public string Folder(string id)
    {
        if(string.IsNullOrWhiteSpace(id)||id!=Path.GetFileName(id)||id is "." or ".."||id.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
            throw new ArgumentException("Invalid theme folder name.");
        return SafePath(Themes,id);
    }
    JsonObject Appearance() => File.Exists(Selection) ? JsonNode.Parse(File.ReadAllText(Selection)) as JsonObject ?? throw new IOException("Invalid appearance settings.") : new JsonObject();
    public bool GlossEnabled() => Appearance()["y2kGloss"]?.GetValue<bool>() ?? false;
    public void SetGloss(bool enabled) { var settings=Appearance();settings["y2kGloss"]=enabled;if(settings["theme"] is null)settings["theme"]="Default";Directory.CreateDirectory(Root);Atomic(Selection,settings.ToJsonString(ThemeDefinition.Json)); }
    public void Select(string id) { Load(id);var settings=Appearance();settings["theme"]=id;Atomic(Selection,settings.ToJsonString(ThemeDefinition.Json)); }
    public void RestoreDefault()
    {
        EnsureDefault();var path=Path.Combine(Themes,"Default","theme.json");
        var value=JsonSerializer.Serialize(new ThemeDefinition(),ThemeDefinition.Json);
        if(File.ReadAllText(path)!=value){File.Copy(path,path+".bak",true);Atomic(path,value);}Select("Default");
    }
    static ThemeDefinition Read(string folder)
    {
        var file=SafePath(folder,"theme.json");if(new FileInfo(file).Length>262144)throw new IOException("Theme settings file is too large.");
        var t=JsonSerializer.Deserialize<ThemeDefinition>(File.ReadAllText(file),ThemeDefinition.Json)??throw new IOException("The theme file is empty.");t.Validate();return t;
    }
    public static string SafePath(string folder,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative)||relative.Contains(':')||relative.Split('/','\\').Any(s=>s is ".." or "."))throw new IOException("Theme files must stay inside their own folder.");
        var root=Path.GetFullPath(folder);var result=Path.GetFullPath(Path.Combine(root,relative));
        if(!result.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Theme path escapes its folder.");
        var current=result;
        while(current.Length>=root.Length) {
            if((File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)throw new IOException("Theme folders cannot contain shortcuts or linked folders.");
            current=Path.GetDirectoryName(current)??"";
        }
        return result;
    }
    public static BitmapSource ReadImage(string file)
    {
        if(!new[]{".png",".jpg",".jpeg",".bmp"}.Contains(Path.GetExtension(file).ToLowerInvariant()))throw new IOException("Choose a PNG, JPEG, or BMP image.");
        if(new FileInfo(file).Length>16*1024*1024)throw new IOException("Theme images must be 16 MB or smaller.");
        using var stream=File.OpenRead(file);
        var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        var frame=decoder.Frames[0];
        if(frame.PixelWidth>4096||frame.PixelHeight>4096||frame.PixelWidth<1||frame.PixelHeight<1)throw new IOException("Theme images must be no larger than 4096 × 4096.");
        var image=BitmapFrame.Create(frame);image.Freeze();
        // Copy pixels to detach completely from the file/decoder before returning.
        var format=new System.Windows.Media.Imaging.FormatConvertedBitmap(image,System.Windows.Media.PixelFormats.Pbgra32,null,0);
        int stride=format.PixelWidth*4;var pixels=new byte[stride*format.PixelHeight];format.CopyPixels(pixels,stride,0);
        var detached=BitmapSource.Create(format.PixelWidth,format.PixelHeight,96,96,format.Format,null,pixels,stride);detached.Freeze();return detached;
    }
    static void ValidateImages(string folder,ThemeDefinition theme)
    {
        foreach(var bg in new[]{theme.Guide,theme.Info})if(bg.Image is not null)ReadImage(SafePath(folder,bg.Image));
    }
    public LoadedTheme Save(ThemeDefinition draft,string? existingId,string sourceFolder,string? guideImage=null,string? infoImage=null)
    {
        var theme=draft.Copy();theme.Validate();
        var id=existingId;
        if(string.IsNullOrEmpty(id)||IsBuiltIn(id)) {
            if(theme.Name.Equals("Default",StringComparison.OrdinalIgnoreCase))theme.Name="Default copy";
            var clean=new string(theme.Name.Where(c=>!Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim().TrimEnd('.');
            if(clean.Length==0)clean="My Theme";id="Theme-"+clean+"-"+Guid.NewGuid().ToString("N")[..6];
        }
        var folder=Folder(id);Directory.CreateDirectory(folder);
        void Asset(ThemeBackground background,string? selected) {
            if(selected is null && background.Image is null)return;
            var source=selected??SafePath(sourceFolder,background.Image!);ReadImage(source);
            var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))).ToLowerInvariant();
            var relative="assets/"+hash+Path.GetExtension(source).ToLowerInvariant();var dest=SafePath(folder,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);if(!File.Exists(dest))File.Copy(source,dest);background.Image=relative;
        }
        Asset(theme.Guide,guideImage);Asset(theme.Info,infoImage);ValidateImages(folder,theme);
        var path=Path.Combine(folder,"theme.json");if(File.Exists(path))File.Copy(path,path+".bak",true);
        Atomic(path,JsonSerializer.Serialize(theme,ThemeDefinition.Json));
        File.WriteAllText(Path.Combine(folder,"SHARING.txt"),"Share this entire folder, including assets. Recipients can import theme.json or a ZIP of this folder in Y2Ksettings > Themes.\r\nImage size uses 640x480 reference pixels. Opacity changes only the artwork.\r\n");
        return new(id,folder,theme);
    }
    public LoadedTheme Import(string path)
    {
        if(!Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase)) {
            if(!Path.GetFileName(path).Equals("theme.json",StringComparison.OrdinalIgnoreCase))throw new IOException("Choose the theme.json file inside the shared theme folder.");
            var source=Path.GetDirectoryName(Path.GetFullPath(path))!;var theme=Read(source);ValidateImages(source,theme);return Save(theme,null,source);
        }
        Directory.CreateDirectory(Themes);var scratch=Path.Combine(Themes,".import-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(scratch);
        try {
            using var zip=ZipFile.OpenRead(path);
            if(zip.Entries.Count>200||zip.Entries.Sum(e=>e.Length)>64*1024*1024)throw new IOException("Theme ZIP is too large (maximum 200 files / 64 MB).");
            var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in zip.Entries) {
                var dest=SafePath(scratch,entry.FullName.TrimEnd('/','\\'));
                if(!used.Add(dest))throw new IOException("Theme ZIP contains duplicate file names.");
                if((entry.ExternalAttributes>>16&0xF000)==0xA000)throw new IOException("Linked files are not allowed in a theme ZIP.");
                if(entry.Name.Length==0){Directory.CreateDirectory(dest);continue;}
                var ext=Path.GetExtension(dest).ToLowerInvariant();
                if(!new[]{".json",".png",".jpg",".jpeg",".bmp",".txt"}.Contains(ext))throw new IOException("A theme ZIP can contain settings, images and text files only.");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);entry.ExtractToFile(dest);
            }
            var definitions=Directory.GetFiles(scratch,"theme.json",SearchOption.AllDirectories);
            if(definitions.Length!=1)throw new IOException("The ZIP must contain exactly one theme.json file.");
            return Import(definitions[0]);
        } finally { Directory.Delete(scratch,true); }
    }
    public void Delete(string id)
    {
        if(IsBuiltIn(id)||Retired(id)||id.StartsWith(".",StringComparison.Ordinal))
            throw new InvalidOperationException("Only custom themes can be deleted.");
        var folder=Folder(id); // Validates that the source is inside Themes and is not a link.
        if(!Directory.Exists(folder))throw new IOException("This theme no longer exists. Reload the theme list.");
        var selected=SelectedId();
        var removed=SafePath(Themes,".deleted-"+Guid.NewGuid().ToString("N"));
        // Move the complete theme, including its own artwork, out of the picker.
        // Keep a recoverable copy; never touch images outside this theme folder.
        Directory.Move(folder,removed);
        try {
            if(string.Equals(selected,id,StringComparison.OrdinalIgnoreCase))Select("Default");
        } catch {
            Directory.Move(removed,folder);
            throw;
        }
    }
    static void Atomic(string file,string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {File.WriteAllText(temp,text);File.Move(temp,file,true);} finally {if(File.Exists(temp))File.Delete(temp);}
    }
}
