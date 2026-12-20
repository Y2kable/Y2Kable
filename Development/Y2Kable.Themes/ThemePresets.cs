using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Y2Kable.Themes;

public static class ThemePresets
{
    public static IEnumerable<(string Id,ThemeDefinition Theme)> All()
    {
        yield return ("Preset-Halloween",Halloween());
        yield return ("Preset-Midnight-Blue",Make("Midnight Blue",new[]{
            "#15283B","#476580","#304B66","#1C324A","#29465E",
            "#193C5B","#245451","#2C5279","#45456B","#9FDCFF","#EDF7FF","#102536"}));
        foreach(var preset in ThemeCatalog.All())yield return (preset.Id,preset.Theme);
    }

    static Stream Resource(string name) => typeof(ThemePresets).Assembly.GetManifestResourceStream("Y2Kable.Themes.Halloween."+name)
        ?? throw new IOException("The bundled Halloween theme is missing: "+name);

    static ThemeDefinition Halloween()
    {
        using var stream=Resource("theme.json");
        var theme=JsonSerializer.Deserialize<ThemeDefinition>(stream,ThemeDefinition.Json)!;
        theme.Validate();return theme;
    }

    // Upgrade only the untouched original preset; edited themes remain the user's own.
    internal static bool IsOriginalHalloween(string id,string file)
    {
        if(id!="Preset-Halloween"||!File.Exists(file))return false;
        try {
            var existing=JsonSerializer.Deserialize<ThemeDefinition>(File.ReadAllText(file),ThemeDefinition.Json);
            var original=Make("Halloween",new[]{
                "#442266","#704290","#543078","#32184C","#442266",
                "#442266","#51306B","#603880","#37204E","#FF9900","#FFF3E8","#21102E"});
            return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(existing,ThemeDefinition.Json),JsonSerializer.SerializeToNode(original,ThemeDefinition.Json));
        } catch {return false;}
    }

    internal static bool IsOriginalDirecTV2(string id,string file)
    {
        if(id!="Preset-DirecTV-2"||!File.Exists(file))return false;
        try {
            var existing=JsonSerializer.Deserialize<ThemeDefinition>(File.ReadAllText(file),ThemeDefinition.Json);
            var original=ThemeCatalog.All().Single(p=>p.Id==id).Theme.Copy();
            original.ProgramBlockMode="Themed";original.ProgramBlockColor="#75517E";
            foreach(var key in new[]{"television","kids","sports","movies"}) {
                original.Colors[key]="#75517E";original.ProgramColors[key]="#75517E";
            }
            return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(existing,ThemeDefinition.Json),JsonSerializer.SerializeToNode(original,ThemeDefinition.Json));
        } catch {return false;}
    }

    internal static bool IsOriginalTimeWarner1(string id,string file)
    {
        if(id!="Preset-Time-Warner-1"||!File.Exists(file))return false;
        try {
            var existing=JsonSerializer.Deserialize<ThemeDefinition>(File.ReadAllText(file),ThemeDefinition.Json);
            var original=ThemeCatalog.All().Single(p=>p.Id==id).Theme.Copy();
            original.FavoriteStar=true;original.FavoriteTiles=false;
            return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(existing,ThemeDefinition.Json),JsonSerializer.SerializeToNode(original,ThemeDefinition.Json));
        } catch {return false;}
    }

    internal static bool IsOriginalDishOsd(string id,string file)
    {
        if(id!="Preset-Dish-2000s"||!File.Exists(file))return false;
        try {
            var existing=JsonSerializer.Deserialize<ThemeDefinition>(File.ReadAllText(file),ThemeDefinition.Json);
            var original=ThemeCatalog.All().Single(p=>p.Id==id).Theme.Copy();
            original.Colors["osd"]="#CFF7FF";
            return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(existing,ThemeDefinition.Json),JsonSerializer.SerializeToNode(original,ThemeDefinition.Json));
        } catch {return false;}
    }

    internal static bool IsOriginalComcastInfo(string id,string file)
    {
        if(id!="Preset-Comcast"||!File.Exists(file))return false;
        try {
            var existing=JsonSerializer.Deserialize<ThemeDefinition>(File.ReadAllText(file),ThemeDefinition.Json);
            var original=ThemeCatalog.All().Single(p=>p.Id==id).Theme.Copy();
            original.InfoPosition="Top";
            return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(existing,ThemeDefinition.Json),JsonSerializer.SerializeToNode(original,ThemeDefinition.Json));
        } catch {return false;}
    }

    internal static bool IsOriginalChristmasInfo(string id,string file)
    {
        if(id!="Preset-Christmas"||!File.Exists(file))return false;
        try {
            var existing=JsonSerializer.Deserialize<ThemeDefinition>(File.ReadAllText(file),ThemeDefinition.Json);
            var original=ThemeCatalog.All().Single(p=>p.Id==id).Theme.Copy();
            original.Colors["surface.infoHeaderTop"]="#125333";
            original.Colors["surface.infoHeaderBottom"]="#083D25";
            foreach(var previousText in new[]{"#FF666E","#FF2020"}) {
                original.Colors["surface.infoTitle"]=previousText;
                original.Colors["surface.infoHeaderText"]=previousText;
                if(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(existing,ThemeDefinition.Json),JsonSerializer.SerializeToNode(original,ThemeDefinition.Json)))return true;
            }
            return false;
        } catch {return false;}
    }

    internal static void WriteAssets(string id,string folder,ThemeDefinition theme)
    {
        if(id!="Preset-Halloween")return;
        var path=ThemeStore.SafePath(folder,theme.Guide.Image!);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if(File.Exists(path))return;
        using var input=Resource("bat.png");
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        input.CopyTo(output);
    }

    static ThemeDefinition Make(string name,string[] values)
    {
        var theme=new ThemeDefinition{Name=name};
        string[] keys={"panel","silverTop","silverMiddle","silverBottom","channelColumn",
            "television","sports","kids","movies","highlight","text","darkText"};
        for(int i=0;i<keys.Length;i++)theme.Colors[keys[i]]=values[i];
        theme.ProgramBlockMode="Themed";theme.ProgramBlockColor=values[5];
        theme.Colors["channelText"]=values[10];theme.Colors["accentText"]=values[9];
        for(int i=5;i<=8;i++)theme.ProgramColors[keys[i]]=values[i];
        foreach(var key in new[]{"infoTime","mutedText","statusText","description"})theme.Colors[key]=values[10];
        foreach(var key in new[]{"osd","progress","favorite"})theme.Colors[key]=values[9];
        foreach(var key in new[]{"frame","buttonBorder","buttonBlackBottom","progressTrack"})theme.Colors[key]=values[11];
        foreach(var key in new[]{"divider","gridLine","progressBorder","onDemandBorder"})theme.Colors[key]=values[1];
        theme.Colors["entryBackground"]=values[0];theme.Colors["buttonBlackTop"]=values[3];
        // The other presets remain colors only and all presets are editable.
        return theme;
    }
}
