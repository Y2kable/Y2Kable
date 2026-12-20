using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Y2Kable.Themes;

// Optional family overrides only. Original size, weight, overflow and layout remain owned by the viewer.
public static class ThemeFonts
{
    public sealed record Role(string Key,string Label);
    public static readonly Role[] Roles = {
        new("guide.title","Guide show title"),new("guide.details","Guide descriptions and details"),
        new("guide.channels","Guide channel labels"),new("guide.programs","Guide program tiles"),
        new("guide.time","Guide clock and timeline"),new("guide.controls","Guide controls and footer"),
        new("ondemand.title","On Demand title"),new("ondemand.details","On Demand descriptions"),
        new("ondemand.items","On Demand list and buttons"),new("ondemand.controls","On Demand clock and footer"),
        new("info.title","Info show title"),new("info.details","Info descriptions and episode details"),
        new("info.channel","Info channel and clock"),new("transport","Playback controls")
    };
    sealed class State { public FontFamily Original=null!; public FontFamily? Applied; }
    static readonly ConditionalWeakTable<TextBlock,State> states=new();
    static readonly Lazy<Dictionary<string,FontFamily>> installed=new(()=>Fonts.SystemFontFamilies
        .GroupBy(f=>f.Source,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase));
    public static string[] InstalledFamilies()=>installed.Value.Keys.OrderBy(n=>n,StringComparer.CurrentCultureIgnoreCase).ToArray();
    public static string? RoleFor(FrameworkElement element,FrameworkElement root)
    {
        var n=element.Name;
        if(n.Contains("Star")||element.Tag as string=="ThemeFavoriteStar")return null;
        if(root.Name=="ChannelBanner")return n=="ShowNameText"?"info.title":n is "ChannelNumber" or "ChannelName" or "ClockText"?"info.channel":"info.details";
        if(root.Name=="OnDemandOverlay")return n.Contains("Title")||n.Contains("Show")?"ondemand.title":n.Contains("Description")||n.Contains("Episode")||n.Contains("Detail")?"ondemand.details":n.Contains("Clock")||n.Contains("Footer")?"ondemand.controls":"ondemand.items";
        if(root.Name=="TransportPanel")return "transport";
        if(root.Name!="GuideOverlay")return null;
        if(n=="GuideSelectedShowText")return "guide.title";
        if(n.StartsWith("GuideSelected"))return "guide.details";
        if(n.Contains("Clock")||n=="GuideDayText")return "guide.time";
        for(DependencyObject? p=element;p!=null&&p!=root;p=VisualTreeHelper.GetParent(p)) {
            if(p is FrameworkElement f) {
                if(f.Name is "GuideTimeHeaderPanel" or "GuideTimelineHeader")return "guide.time";
                if(ThemeSurfaces.IsProgram(f))return "guide.programs";
                if(f is Border && VisualTreeHelper.GetParent(f) is FrameworkElement rows&&rows.Name=="GuideRowsPanel")return Grid.GetColumn(f)==0?"guide.channels":"guide.programs";
            }
        }
        return "guide.controls";
    }
    public static void Apply(TextBlock text,FrameworkElement root,ThemeDefinition theme)
    {
        var role=RoleFor(text,root);if(role is null)return;
        if(!states.TryGetValue(text,out var state)) {
            if(!theme.Fonts.ContainsKey(role))return;
            states.Add(text,state=new(){Original=text.FontFamily});
        }
        if(state.Applied is not null&&!Equals(text.FontFamily,state.Applied))state.Original=text.FontFamily;
        var family=theme.Fonts.TryGetValue(role,out var name)&&installed.Value.TryGetValue(name,out var found)?found:state.Original;
        if(!Equals(text.FontFamily,family))text.SetCurrentValue(TextBlock.FontFamilyProperty,family);
        state.Applied=family;
    }
}
