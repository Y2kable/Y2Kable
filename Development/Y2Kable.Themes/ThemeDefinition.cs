using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Y2Kable.Themes;

public sealed class ThemeBackground
{
    public string? Image { get; set; }
    public string Placement { get; set; } = "Tile";
    public double Size { get; set; } = 96;
    public double Opacity { get; set; } = .5;
}

public sealed class ThemeDefinition
{
    public Dictionary<string,string> Fonts { get; set; } = new();
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "Default";
    public Dictionary<string,string> Colors { get; set; } = ThemePalette.DefaultColors();
    public ThemeBackground Guide { get; set; } = new();
    public ThemeBackground Info { get; set; } = new();
    public bool SameBackground { get; set; } = true;
    public string InfoPosition { get; set; } = "Top";
    public bool FavoriteStar { get; set; } = true;
    public bool FavoriteTiles { get; set; } = false;
    public string ProgramBlockMode { get; set; } = "Original";
    public string ProgramBlockColor { get; set; } = "#173B68";
    public bool ProgramBlockArtwork { get; set; } = true;
    public Dictionary<string,string> ProgramColors { get; set; } = new() {
        ["television"]="#173B68",["sports"]="#2F7B2D",["kids"]="#4F86BE",["movies"]="#735095"
    };
    public ThemeDefinition Copy() => JsonSerializer.Deserialize<ThemeDefinition>(JsonSerializer.Serialize(this,Json),Json)!;
    public static readonly JsonSerializerOptions Json = new() { WriteIndented=true, PropertyNamingPolicy=JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive=true };
    public void Validate()
    {
        if(Fonts is null || Fonts.Any(p=>!ThemeFonts.Roles.Any(r=>r.Key==p.Key)||string.IsNullOrWhiteSpace(p.Value)||p.Value.Length>200||p.Value.Any(char.IsControl)))throw new ArgumentException("Invalid theme font selection.");
        if(InfoPosition is not ("Top" or "Bottom"))throw new ArgumentException("Choose Top or Bottom for the info banner.");
        if(Version!=1)throw new ArgumentException("This theme version is not supported.");
        if(string.IsNullOrWhiteSpace(Name)||Name.Length>80)throw new ArgumentException("Give the theme a name of 1–80 characters.");
        if(Colors is null||Guide is null||Info is null)throw new ArgumentException("Theme colors and backgrounds cannot be null.");
        if(ProgramBlockMode is not ("Themed" or "Original" or "Custom"))throw new ArgumentException("Choose Themed, Original, or Custom program block colors.");
        if(ProgramBlockColor is null||!Regex.IsMatch(ProgramBlockColor,"^#[0-9a-fA-F]{6}$"))throw new ArgumentException("Invalid program block color.");
        if(ProgramColors is null||ProgramColors.Any(p=>!new[]{"television","sports","kids","movies"}.Contains(p.Key)||p.Value is null||!Regex.IsMatch(p.Value,"^#[0-9a-fA-F]{6}$")))throw new ArgumentException("Invalid program category colors.");
        foreach(var color in Colors)
            if(!ThemePalette.Roles.Any(r=>r.Key==color.Key)||color.Value is null||!Regex.IsMatch(color.Value,"^#[0-9a-fA-F]{6}$"))
                throw new ArgumentException("Invalid theme color: "+color.Key+". Use a supported color name and #RRGGBB.");
        foreach(var background in new[]{Guide,Info}) {
            if(background.Placement is not ("Tile" or "Scramble" or "Fit" or "Fill" or "Center"))throw new ArgumentException("Background placement must be Tile, Scramble, Fit, Fill, or Center.");
            if(!double.IsFinite(background.Size)||background.Size<16||background.Size>640)throw new ArgumentException("Image size must be between 16 and 640.");
            if(!double.IsFinite(background.Opacity)||background.Opacity<0||background.Opacity>1)throw new ArgumentException("Image opacity must be between 0 and 1.");
        }
    }
    public string Color(string key)=>Colors.TryGetValue(key,out var color)?color:
        key=="surface.selectedFavoriteStar"?Color(Colors.ContainsKey("surface.selectionText")?"surface.selectionText":"darkText"):
        ThemePalette.Roles.First(r=>r.Key==key).Value;
    public bool HasChanges => Fonts.Count>0 || InfoPosition!="Top" || !FavoriteStar || FavoriteTiles || ThemeSurfaces.HasOverrides(this) || ProgramBlockMode!="Original" || Guide.Image is not null || (!SameBackground && Info.Image is not null) ||
        ThemePalette.Roles.Any(r=>!Color(r.Key).Equals(r.Value,StringComparison.OrdinalIgnoreCase));
}

public static class ThemePalette
{
    public sealed record Role(string Key,string Label,string Value);
    public static readonly Role[] LegacyRoles = {
        new("panel","Panel background","#343A40"),new("silverTop","Panel gradient — top","#A3A8AB"),
        new("silverMiddle","Panel gradient — middle","#8B9195"),new("silverBottom","Panel gradient — bottom","#666E74"),
        new("channelColumn","Channel column","#A7ADB1"),new("television","Primary buttons","#173B68"),
        new("sports","Guide — sports","#2F7B2D"),new("kids","Secondary buttons","#4F86BE"),new("movies","Guide — movies","#735095"),
        new("highlight","Selection / titles","#F4F09A"),new("text","Main text","#FFFFFF"),new("darkText","Selection text / grid gaps","#000000"),
        new("channelText","Channel names and numbers","#000000"),new("accentText","Accent labels","#173B68"),
        new("infoTime","Info time","#E4E7E9"),new("mutedText","Info description","#D5D9DC"),new("statusText","Status text","#BFC4C7"),
        new("description","Guide description","#F0F2F3"),new("favorite","Favorite star","#F4C542"),
        new("frame","Panel borders","#090A0B"),new("divider","Header dividers","#4A4F53"),new("gridLine","Guide cell borders","#7E8489"),
        new("buttonBorder","Button borders","#3F4346"),new("buttonBlackTop","Menu button — top","#242627"),
        new("buttonBlackBottom","Menu button — bottom","#080909"),new("buttonSilverTop","Action button — top","#D9DCDE"),
        new("buttonSilverBottom","Action button — bottom","#A3A9AD"),new("osd","Volume / mute / AUX","#18C95A"),
        new("progress","Playback progress","#F7F299"),new("progressTrack","Progress track","#171C20"),
        new("progressBorder","Progress border","#81888D"),new("entryBackground","Channel number background","#343B40"),
        new("onDemandBorder","On Demand item borders","#5F676D")
    };
    public static readonly Role[] Roles = LegacyRoles.Concat(ThemeSurfaces.Roles()).ToArray();
    public static Dictionary<string,string> DefaultColors()=>LegacyRoles.ToDictionary(r=>r.Key,r=>r.Value);
}
