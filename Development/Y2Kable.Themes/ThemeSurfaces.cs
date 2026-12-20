using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Y2Kable.Themes;

// Optional, named surface colors. Legacy themes continue through the existing
// painter unchanged. These roles are persisted in the normal shareable JSON.
public static class ThemeSurfaces
{
    public static readonly DependencyProperty IsFavoriteProperty=DependencyProperty.RegisterAttached("IsFavorite",typeof(bool),typeof(ThemeSurfaces),new PropertyMetadata(false));
    public static void SetIsFavorite(DependencyObject element,bool value)
    {
        element.SetValue(IsFavoriteProperty,value);
        if(element is Border {Child:TextBlock title}) {
            var star=title.Inlines.OfType<InlineUIContainer>().Select(i=>i.Child).OfType<TextBlock>().FirstOrDefault(t=>t.Tag as string=="ThemeFavoriteStar");
            if(star is null&&value){star=new TextBlock{Text=" ★",Tag="ThemeFavoriteStar",FontSize=title.FontSize,FontWeight=title.FontWeight};title.Inlines.Add(new InlineUIContainer(star){BaselineAlignment=BaselineAlignment.Center});}
            if(star is not null)star.Visibility=value?Visibility.Visible:Visibility.Collapsed;
        }
    }
    public static bool GetIsFavorite(DependencyObject element)=>(bool)element.GetValue(IsFavoriteProperty);
    public static readonly DependencyProperty ActiveChannelProperty=DependencyProperty.RegisterAttached("ActiveChannel",typeof(bool),typeof(ThemeSurfaces),new PropertyMetadata(false));
    public static void SetActiveChannel(DependencyObject element,bool value)=>element.SetValue(ActiveChannelProperty,value);
    public static bool GetActiveChannel(DependencyObject element)=>(bool)element.GetValue(ActiveChannelProperty);
    static readonly DependencyProperty RegionProperty=DependencyProperty.RegisterAttached("Region",typeof(string),typeof(ThemeSurfaces),new PropertyMetadata(null));
    public static readonly string[] Buttons={"OnDemandLaunchButton","ResumeOnDemandButton","FavoritesOnDemandButton","PlayPauseQuickActionButton","ReplayTenQuickActionButton","LiveQuickActionButton","KidModeQuickActionButton"};
    public static IEnumerable<ThemePalette.Role> Roles()
    {
        foreach(var (key,label) in new[]{("header","Guide logo bar"),("guideInfo","Guide details"),("time","Guide timeline"),("footer","Guide footer"),("infoHeader","Info top bar"),("infoBody","Info details")}) {
            yield return new("surface."+key+"Top",label+" — gradient top","#A3A8AB");
            yield return new("surface."+key+"Bottom",label+" — gradient bottom","#666E74");
        }
        foreach(var (key,label,value) in new[]{
            ("headerText","Guide clock text","#FFFFFF"),("guideInfoText","Guide detail text","#FFFFFF"),("guideTitle","Guide show title","#F4F09A"),
            ("timeText","Guide timeline text","#FFFFFF"),("footerText","Guide footer text","#FFFFFF"),
            ("infoHeaderText","Info top bar text","#FFFFFF"),("infoTitle","Info show title","#F4F09A"),("infoText","Info detail text","#D5D9DC"),
            ("channel","Channel background","#A7ADB1"),("channelText","Channel label text","#000000"),
            ("selection","Selected program background","#F4F09A"),("selectionText","Selected program text","#000000"),
            ("selectedChannel","Selected channel background","#A7ADB1"),("selectedChannelText","Selected channel text","#000000"),
            ("favoriteBackground","Favorite program background","#173B68"),("favoriteText","Favorite program text","#FFFFFF"),
            ("selectedFavoriteStar","Selected favorite star","#000000")})
            yield return new("surface."+key,label,value);
        string[] labels={"On Demand","Resume","Favorites","Play / Pause","Replay","Live","Kid Mode"};
        for(int i=0;i<Buttons.Length;i++)foreach(var (suffix,label,value) in new[]{("Top","gradient top","#D9DCDE"),("Bottom","gradient bottom","#A3A9AD"),("Text","text / icon","#343A40"),("Border","border","#3F4346")})
            yield return new("surface."+Buttons[i]+suffix,labels[i]+" button — "+label,value);
    }
    public static bool HasOverrides(ThemeDefinition theme)=>theme.FavoriteTiles || theme.Colors.Keys.Any(k=>k.StartsWith("surface.",StringComparison.Ordinal));
    public static bool IsProgram(DependencyObject e)=>e.GetType().Name=="GuideProgramCell" || e is FrameworkElement f && f.Tag as string=="ThemeProgramBlock";
    static DependencyObject? Parent(DependencyObject e)=>VisualTreeHelper.GetParent(e);
    static Border? NearestBorder(DependencyObject? e){for(;e!=null;e=Parent(e))if(e is Border b)return b;return null;}
    public static void Prepare(FrameworkElement root)
    {
        if(root.Name is not ("GuideOverlay" or "ChannelBanner"))return;
        // VLC moves live overlays outside the window's XAML name scope. Resolve named regions from the
        // overlay tree after reparenting.
        void Visit(DependencyObject item)
        {
            if(item is FrameworkElement element) {
                string? region=(root.Name,element.Name) switch {
                    ("GuideOverlay","GuideClockText")=>"header",
                    ("GuideOverlay","GuideSelectedShowText")=>"guideInfo",
                    ("GuideOverlay","GuideFooterText")=>"footer",
                    ("ChannelBanner","ShowNameText")=>"infoHeader",
                    ("ChannelBanner","ScheduleTimeText")=>"infoBody",
                    _=>null
                };
                if(region is not null && NearestBorder(element) is {} border)border.SetValue(RegionProperty,region);
                if(root.Name=="GuideOverlay" && element.Name=="GuideTimelineHeader" && Parent(element) is {} parent)parent.SetValue(RegionProperty,"time");
            }
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)Visit(VisualTreeHelper.GetChild(item,i));
        }
        Visit(root);
    }
    public static string? Resolve(FrameworkElement element,DependencyProperty property,ThemeDefinition theme,Func<FrameworkElement,DependencyProperty,Brush?> original)
    {
        if(element.Tag as string=="ThemeFavoriteStar") {
            for(var parent=Parent(element);parent is not null;parent=Parent(parent))if(parent is FrameworkElement cell&&IsProgram(cell)) {
                element.Visibility=GetIsFavorite(cell)&&theme.FavoriteStar?Visibility.Visible:Visibility.Collapsed;
                if(property==TextBlock.ForegroundProperty)return Selected(original(cell,Border.BackgroundProperty))?"selectedFavoriteStar":"favoriteStar";
                break;
            }
        }
        bool bg=property==Panel.BackgroundProperty||property==Border.BackgroundProperty||property==Control.BackgroundProperty;
        bool fg=property==TextBlock.ForegroundProperty||property==Control.ForegroundProperty||property==Shape.FillProperty;
        string? key=null;
        if(bg && element.GetValue(RegionProperty) is string own)key="gradient:"+own;
        for(DependencyObject? p=element;p!=null;p=Parent(p)) {
            if(p is not FrameworkElement e)continue;
            if(Buttons.Contains(e.Name)) {
                key=bg&&e==element?"gradient:"+e.Name:fg?e.Name+"Text":property==Border.BorderBrushProperty&&e==element?e.Name+"Border":key;break;
            }
            if(e is Border cell && Parent(e) is FrameworkElement rows && rows.Name=="GuideRowsPanel" && Grid.GetColumn(cell)==0) {
                bool selected=GetActiveChannel(cell)||Selected(original(cell,Border.BackgroundProperty));
                if(bg&&cell==element)key=selected?"selectedChannel":"channel";
                if(fg)key=selected?"selectedChannelText":"channelText";
                break;
            }
            if(IsProgram(e)) {
                bool selected=Selected(original(e,Border.BackgroundProperty));
                if(selected){if(bg&&e==element)key="selection";if(fg)key="selectionText";}
                else if(GetIsFavorite(e)&&theme.FavoriteTiles) {
                    if(bg&&e==element)key="favoriteBackground";if(fg)key="favoriteText";
                }
                break;
            }
            if(fg && e.GetValue(RegionProperty) is string region) {
                key=element.Name switch {
                    "GuideSelectedShowText"=>"guideTitle","ShowNameText"=>"infoTitle",
                    "GuideFavoriteStar" or "EpisodeFavoriteStar"=>null,
                    _=>region switch {"header"=>"headerText","guideInfo"=>"guideInfoText","time"=>"timeText","footer"=>"footerText","infoHeader"=>"infoHeaderText","infoBody"=>"infoText",_=>null}
                };break;
            }
        }
        if(key is null)return null;
        if(key.StartsWith("gradient:",StringComparison.Ordinal))return (theme.Colors.ContainsKey("surface."+key[9..]+"Top")||theme.Colors.ContainsKey("surface."+key[9..]+"Bottom"))?key:null;
        return key is "favoriteBackground" or "favoriteText" || theme.Colors.ContainsKey("surface."+key)?key:null;
    }
    static bool Selected(Brush? brush)=>brush is SolidColorBrush s && s.Color==Color.FromRgb(244,240,154);
    public static Brush Brush(ThemeDefinition theme,string key)
    {
        if(key=="favoriteStar"){var star=new SolidColorBrush((Color)ColorConverter.ConvertFromString(theme.Color("favorite")));star.Freeze();return star;}
        Color C(string part)=>(Color)ColorConverter.ConvertFromString(theme.Color("surface."+part));
        Brush brush=key.StartsWith("gradient:",StringComparison.Ordinal)?new LinearGradientBrush(C(key[9..]+"Top"),C(key[9..]+"Bottom"),90):new SolidColorBrush(C(key));
        brush.Freeze();return brush;
    }
}
