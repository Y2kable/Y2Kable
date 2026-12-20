using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Y2Kable.Themes;

// Uses an event-free copy of the shipped viewer's actual Guide/Info XAML.
// No user-authored XAML is ever parsed.
public sealed class ThemePreview : Viewbox
{
    readonly Grid stage;
    readonly FrameworkElement guide,info;
    readonly ThemePainter painter=new();
    bool painting;
    public event Action<string>? RoleSelected;
    static readonly DependencyProperty EditRoleProperty=DependencyProperty.RegisterAttached("EditRole",typeof(string),typeof(ThemePreview),new PropertyMetadata(null));
    public static string? FindEditRole(DependencyObject? element)
    {
        for(var p=element;p!=null;p=p is FrameworkContentElement content?content.Parent:VisualTreeHelper.GetParent(p))
            if(p.GetValue(EditRoleProperty) is string role)return role;
        return null;
    }
    static void Editable(FrameworkElement e,string role) {e.SetValue(EditRoleProperty,role);e.Cursor=System.Windows.Input.Cursors.Hand;e.ToolTip="Click to edit "+(ThemePalette.Roles.FirstOrDefault(r=>r.Key==role)?.Label??"program colors");}
    public ThemePreview()
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Y2Kable.Themes.Preview.xaml")!;
        stage=(Grid)XamlReader.Load(stream);Child=stage;Stretch=Stretch.Uniform;
        guide=(FrameworkElement)stage.FindName("GuideOverlay");info=(FrameworkElement)stage.FindName("ChannelBanner");
        ((RowDefinition)stage.FindName("GuideTopRow")).Height=new GridLength(382);
        ((ColumnDefinition)stage.FindName("GuidePreviewColumn")).Width=new GridLength(368.64);
        ((FrameworkElement)stage.FindName("GuideQuickActionsPanel")).Visibility=Visibility.Visible;
        var rows=(Grid)stage.FindName("GuideRowsPanel");rows.Width=1024;rows.ColumnDefinitions.Add(new(){Width=new GridLength(180)});rows.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        string[] titles={"Selected program","Kids program","Sports program","Movie"};
        string[] names={"Selected channel","Cartoons","Sports","Movies"};
        string[] colors={"#173B68","#4F86BE","#2F7B2D","#735095"};
        for(int i=0;i<4;i++) {
            rows.RowDefinitions.Add(new(){Height=new GridLength(68)});
            var label=new Border{Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A7ADB1")),BorderBrush=Brushes.Black,BorderThickness=new Thickness(0,0,1,1),Child=new TextBlock{Text=$"{8+i}\n{names[i]}",FontSize=15,FontWeight=FontWeights.SemiBold,Foreground=Brushes.Black,TextAlignment=TextAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5,0,10,0)}};ThemeSurfaces.SetActiveChannel(label,i==0);Grid.SetRow(label,i);rows.Children.Add(label);
            Editable(label,i==0?"surface.selectedChannel":"surface.channel");
            var row=new Grid();
            for(int j=0;j<3;j++){
                row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
                bool selected=i==0&&j!=1, favorite=i==0&&j!=0;
                string title=i==0?new[]{"Selected program","Favorite","Selected favorite"}[j]:titles[i];
                var b=new Border{Tag="ThemeProgramBlock",Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(selected?"#F4F09A":colors[i])),BorderBrush=new SolidColorBrush(Color.FromRgb(126,132,137)),BorderThickness=new Thickness(1),Padding=new Thickness(8,3,6,2),Child=new TextBlock{Text=title,Foreground=selected?Brushes.Black:Brushes.White,FontSize=15,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center}};
                ThemeSurfaces.SetIsFavorite(b,favorite);
                Editable(b,selected?"surface.selection":favorite?"surface.favoriteBackground":"category:"+new[]{"television","kids","sports","movies"}[i]);
                Grid.SetColumn(b,j);row.Children.Add(b);
            }
            Grid.SetRow(row,i);Grid.SetColumn(row,1);rows.Children.Add(row);
        }
        var times=(Grid)stage.FindName("GuideTimeHeaderPanel");
        ((FrameworkElement)stage.FindName("GuideTimelineHeader")).Width=1024;
        for(int i=0;i<3;i++){times.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});var text=new TextBlock{Text=new[]{"7:00 PM","7:30 PM","8:00 PM"}[i],Foreground=Brushes.White,FontSize=19,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)};Grid.SetColumn(text,i);times.Children.Add(text);}
        void Text(string n,string value)=>((TextBlock)stage.FindName(n)).Text=value;
        Text("GuideClockText","7:05 PM");Text("GuideSelectedShowText","The Office");Text("GuideSelectedChannelNumberText","8");Text("GuideSelectedChannelNameText","LBC");Text("GuideSelectedTimeText","Fri 10/30 · 7:00 PM – 7:30 PM");Text("GuideSelectedEpisodeText","Halloween");Text("GuideSelectedEpisodeCodeText","S02 E05");Text("GuideSelectedDescriptionText","Everyone prepares for the office Halloween party.");Text("GuideDayText","Fri 10/30");Text("GuideFooterText","TV GUIDE   •   ARROWS: BROWSE   •   ENTER: WATCH");
        Text("ShowNameText","The Office");Text("ChannelNumber","8");Text("ChannelName","LBC");Text("ClockText","7:05 PM");Text("ScheduleTimeText","7:00 PM – 7:30 PM");Text("EpisodeLineText","Halloween");Text("EpisodeCodeText","S02 E05");Text("DescriptionText","Everyone prepares for the office Halloween party.");((FrameworkElement)stage.FindName("StatusText")).Visibility=Visibility.Collapsed;
        using var logo=Assembly.GetExecutingAssembly().GetManifestResourceStream("Y2Kable.Themes.Logo.png")!;
        var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.StreamSource=logo;bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.EndInit();bitmap.Freeze();
        var cropped=new CroppedBitmap(bitmap,new Int32Rect(365,244,2269,1123));cropped.Freeze();
        void Logos(DependencyObject p){if(p is Image image && (string?)image.Tag=="ProductLogo")image.Source=cropped;for(int i=0;i<VisualTreeHelper.GetChildrenCount(p);i++)Logos(VisualTreeHelper.GetChild(p,i));}Logos(stage);
        stage.LayoutUpdated+=(_,_)=>Paint();ShowInfo(false);
        Text("GuideSelectedShowText","Selected program");Text("ShowNameText","Selected program");
        Text("GuideSelectedChannelNameText","Selected channel");Text("ChannelName","Selected channel");
        foreach(var n in new[]{"GuideFavoriteStar","EpisodeFavoriteStar"})((FrameworkElement)stage.FindName(n)).Visibility=Visibility.Collapsed;
        foreach(var row in rows.Children.OfType<Grid>())foreach(var cell in row.Children.OfType<Border>())
            if(cell.Child is TextBlock title)foreach(var star in title.Inlines.OfType<InlineUIContainer>().Select(i=>i.Child).OfType<TextBlock>())
                Editable(star,((SolidColorBrush)cell.Background).Color==Color.FromRgb(244,240,154)?"surface.selectedFavoriteStar":"favorite");
        ThemeSurfaces.Prepare(guide);ThemeSurfaces.Prepare(info);
        foreach(var name in ThemeSurfaces.Buttons)if(stage.FindName(name) is FrameworkElement button)Editable(button,"surface."+name+"Top");
        foreach(var (name,role) in new[]{("GuideClockText","surface.headerText"),("GuideSelectedShowText","surface.guideTitle"),("GuideSelectedDescriptionText","surface.guideInfoText"),("GuideFooterText","surface.footerText"),("GuideTimelineHeader","surface.timeTop"),("ShowNameText","surface.infoTitle"),("ClockText","surface.infoHeaderText"),("ScheduleTimeText","surface.infoText"),("DescriptionText","surface.infoText"),("GuideFavoriteStar","favorite"),("EpisodeFavoriteStar","favorite")})
            if(stage.FindName(name) is FrameworkElement e)Editable(e,role);
        // Give the surrounding panels a background target distinct from their text.
        foreach(var (name,role) in new[]{("GuideClockText","surface.headerTop"),("GuideSelectedShowText","surface.guideInfoTop"),("GuideFooterText","surface.footerTop"),("ShowNameText","surface.infoHeaderTop"),("ScheduleTimeText","surface.infoBodyTop")}) {
            var p=stage.FindName(name) as DependencyObject;
            while(p is not null && p is not Border)p=VisualTreeHelper.GetParent(p);
            if(p is FrameworkElement e)Editable(e,role);
        }
        stage.PreviewMouseLeftButtonDown+=(_,e)=>{if(e.OriginalSource is FrameworkElement target){var scope=info.Visibility==Visibility.Visible?info:guide;if(ThemeFonts.RoleFor(target,scope) is {} fontRole)FontRoleSelected?.Invoke(fontRole);}if(FindEditRole(e.OriginalSource as DependencyObject) is {} role){RoleSelected?.Invoke(role);e.Handled=true;}};
    }
    public event Action<string>? FontRoleSelected;
    public bool Gloss { get=>painter.Gloss; set {painter.Gloss=value;Paint();} }
    public void ShowInfo(bool value){guide.Visibility=value?Visibility.Collapsed:Visibility.Visible;info.Visibility=value?Visibility.Visible:Visibility.Collapsed;Paint();}
    public void UpdateTheme(ThemeDefinition theme,string folder,string? guideImage=null,string? infoImage=null){painter.SetTheme(theme,folder,guideImage,infoImage);info.VerticalAlignment=theme.InfoPosition=="Bottom"?VerticalAlignment.Bottom:VerticalAlignment.Top;Paint();}
    void Paint(){if(painting)return;painting=true;try{painter.Apply(guide,"Guide");painter.Apply(info,"Info");}finally{painting=false;}}
}
