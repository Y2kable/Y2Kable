using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Y2Kable.Themes;

// Paints existing controls rather than replacing their layout or input handlers.
// Artwork is part of Background only: borders, text and content draw on top.
public sealed class ThemePainter
{
    sealed class PaintState { public Brush? Original,Applied;public bool Pressed;public int Revision;public Size Size;public Point Origin;public string? SurfaceKey; }
    readonly ConditionalWeakTable<DependencyObject,Dictionary<DependencyProperty,PaintState>> states=new();
    readonly Dictionary<string,BitmapSource> images=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<Color,Color> colors=new();
    ThemeDefinition theme=new();
    int revision;
    bool gloss;
    public bool Gloss { get=>gloss; set {if(gloss==value)return;gloss=value;revision++;} }
    sealed class InputWatch { public bool Pending; }
    readonly ConditionalWeakTable<FrameworkElement,InputWatch> inputWatches=new();
    void WatchInput(FrameworkElement root,string? kind,double units)
    {
        if(inputWatches.TryGetValue(root,out _))return;
        var watch=new InputWatch();inputWatches.Add(root,watch);
        void Queue(object sender,RoutedEventArgs args) {
            if(!Gloss||watch.Pending)return;watch.Pending=true;
            root.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render,new Action(()=>{watch.Pending=false;Apply(root,kind,units);}));
        }
        root.AddHandler(System.Windows.Input.Mouse.PreviewMouseDownEvent,new System.Windows.Input.MouseButtonEventHandler(Queue),true);
        root.AddHandler(System.Windows.Input.Mouse.PreviewMouseUpEvent,new System.Windows.Input.MouseButtonEventHandler(Queue),true);
        root.AddHandler(System.Windows.Input.Mouse.LostMouseCaptureEvent,new System.Windows.Input.MouseEventHandler(Queue),true);
        root.AddHandler(System.Windows.Input.Keyboard.PreviewKeyDownEvent,new System.Windows.Input.KeyEventHandler(Queue),true);
        root.AddHandler(System.Windows.Input.Keyboard.PreviewKeyUpEvent,new System.Windows.Input.KeyEventHandler(Queue),true);
    }
    public bool IsDefault=>!theme.HasChanges;
    public void SetTheme(ThemeDefinition definition,string folder,string? guideImage=null,string? infoImage=null)
    {
        definition.Validate();var next=new Dictionary<string,BitmapSource>(StringComparer.OrdinalIgnoreCase);
        foreach(var pair in new[]{("Guide",definition.Guide,guideImage),("Info",definition.Info,infoImage)})
            if(pair.Item3 is not null || pair.Item2.Image is not null)next[pair.Item1]=ThemeStore.ReadImage(pair.Item3??ThemeStore.SafePath(folder,pair.Item2.Image!));
        // Commit only after every color and image has validated/decoded.
        var palette=new Dictionary<Color,Color>();
        foreach(var role in ThemePalette.LegacyRoles.Where(r=>r.Key is not ("channelText" or "accentText")))palette[(Color)ColorConverter.ConvertFromString(role.Value)]=(Color)ColorConverter.ConvertFromString(definition.Color(role.Key));
        theme=definition.Copy();images.Clear();foreach(var p in next)images.Add(p.Key,p.Value);
        colors.Clear();foreach(var p in palette)colors.Add(p.Key,p.Value);revision++;
    }
    Color Recolor(Color value)
    {
        var opaque=Color.FromRgb(value.R,value.G,value.B);
        return colors.TryGetValue(opaque,out var mapped)?Color.FromArgb(value.A,mapped.R,mapped.G,mapped.B):value;
    }
    Brush? Recolor(Brush? brush)
    {
        if(brush is SolidColorBrush s) { var color=Recolor(s.Color);if(color==s.Color)return brush;var b=s.CloneCurrentValue();b.Color=color;b.Freeze();return b; }
        if(brush is GradientBrush g) {
            if(g.GradientStops.All(s=>Recolor(s.Color)==s.Color))return brush;
            var b=g.CloneCurrentValue();foreach(var stop in b.GradientStops)stop.Color=Recolor(stop.Color);b.Freeze();return b;
        }
        return brush;
    }
    static bool OpaqueSurface(Brush? b)=> b is SolidColorBrush s ? s.Color.A>0 : b is GradientBrush;
    static bool IsInteractive(DependencyObject element,FrameworkElement scope)
    {
        for(var p=element;p!=null && p!=scope;p=VisualTreeHelper.GetParent(p))
            if(p is System.Windows.Controls.Primitives.ButtonBase || p is FrameworkElement f && f.Name=="GuideQuickActionsPanel")return true;
        return false;
    }
    public void Apply(FrameworkElement root,string? backgroundKind=null,double unitsPerReferencePixel=1.6)
    {
        bool surfaces=true; ThemeSurfaces.Prepare(root); // Stars also need state-specific colors on the unmodified default theme.
        Brush? Original(FrameworkElement e,DependencyProperty p)=>states.TryGetValue(e,out var props)&&props.TryGetValue(p,out var state)?state.Original:e.GetValue(p) as Brush;
        void Visit(DependencyObject item,bool foregroundPass) {
            if(item is FrameworkElement e) {
                if(ThemeGloss.IsMedia(e))return;
                if(!foregroundPass) {
                    if(e is TextBlock fontText)ThemeFonts.Apply(fontText,root,theme);
                    if(e is Panel)Paint(e,Panel.BackgroundProperty,true);
                    if(e is Border){Paint(e,Border.BackgroundProperty,true);Paint(e,Border.BorderBrushProperty,false);}
                    if(e is Control){Paint(e,Control.BackgroundProperty,e is not System.Windows.Controls.Primitives.ButtonBase);Paint(e,Control.BorderBrushProperty,false);}
                } else {
                    if(e is Control)Paint(e,Control.ForegroundProperty,false);
                    if(e is TextBlock && e.Tag as string!="SourceAnnotation")Paint(e,TextBlock.ForegroundProperty,false);
                    if(e is Shape){Paint(e,Shape.FillProperty,false);Paint(e,Shape.StrokeProperty,false);}
                    if(e.GetType().Name=="RasterText" && e.GetType().GetField("ForegroundProperty",BindingFlags.Public|BindingFlags.Static)?.GetValue(null) is DependencyProperty osd)Paint(e,osd,false);
                }
            }
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)Visit(VisualTreeHelper.GetChild(item,i),foregroundPass);
        }
        void Paint(FrameworkElement e,DependencyProperty property,bool background) {
            var current=e.GetValue(property) as Brush;
            var entries=states.GetOrCreateValue(e);
            if(!entries.TryGetValue(property,out var state))entries[property]=state=new(){Original=ThemeGloss.Original(current)};
            else if(!ReferenceEquals(current,state.Applied))state.Original=ThemeGloss.Original(current); // normal selection/state change
            var kind=backgroundKind=="Info"&&!theme.SameBackground?"Info":"Guide";
            var bg=kind=="Info"?theme.Info:theme.Guide;
            bool programBlock=e.GetType().Name=="GuideProgramCell" || e.Tag as string=="ThemeProgramBlock";
            bool image=background && backgroundKind is not null && images.ContainsKey(kind) && bg.Opacity>0 &&
                OpaqueSurface(state.Original) && !IsInteractive(e,root) && e.Name is not ("GuidePreviewHost" or "OnDemandPreviewHost") &&
                (!programBlock || theme.ProgramBlockArtwork) &&
                (programBlock || !(state.Original is SolidColorBrush selection && selection.Color==Color.FromRgb(244,240,154)));
            Point origin=new();
            if(image && e!=root)try{origin=e.TransformToAncestor(root).Transform(new Point());}catch(InvalidOperationException){}
            var size=e.RenderSize;
            // WPF Background dependency properties share identity across owners.
            // Test the element type too: a CheckBox background belongs to its
            // bullet, not its label, and templated controls paint through Borders.
            bool face=(e is Panel || e is Border || e is Window) && property==Panel.BackgroundProperty;
            bool edge=e is Border && property==Border.BorderBrushProperty;
            bool pressed=Gloss && ThemeGloss.Pressed(e);
            var surfaceKey=surfaces?ThemeSurfaces.Resolve(e,property,theme,Original):null;
            if(ReferenceEquals(current,state.Applied)&&state.Revision==revision&&state.SurfaceKey==surfaceKey&&state.Pressed==pressed&&(!(image||Gloss&&face)||(state.Size==size&&state.Origin==origin)))return;
            var result=Recolor(state.Original);
            if(property==TextBlock.ForegroundProperty || property==Control.ForegroundProperty) {
                string? foreground=null;
                if(state.Original is SolidColorBrush accent && accent.Color==Color.FromRgb(23,59,104))foreground=theme.Color("accentText");
                for(var p=(DependencyObject)e;p!=null;p=VisualTreeHelper.GetParent(p)) {
                    var parent=VisualTreeHelper.GetParent(p);
                    if(p is Border cell && parent is FrameworkElement rows && rows.Name=="GuideRowsPanel" && Grid.GetColumn(cell)==0) {
                        var originalBackground=states.TryGetValue(cell,out var props)&&props.TryGetValue(Border.BackgroundProperty,out var cellState)?cellState.Original:cell.Background;
                        foreground=theme.Color(originalBackground is SolidColorBrush selected && selected.Color==Color.FromRgb(244,240,154)?"darkText":"channelText");break;
                    }
                }
                if(foreground is not null) {var value=(Color)ColorConverter.ConvertFromString(foreground);if(state.Original is SolidColorBrush original&&original.Color==value)result=original;else {var brush=new SolidColorBrush(value);brush.Freeze();result=brush;}}
            }
            if(background && programBlock && state.Original is SolidColorBrush program) {
                var category=ThemePalette.Roles.FirstOrDefault(r=>new[]{"television","sports","kids","movies"}.Contains(r.Key)&&
                    (Color)ColorConverter.ConvertFromString(r.Value)==program.Color);
                if(category is not null) {
                    string value=theme.ProgramBlockMode=="Themed"?theme.ProgramBlockColor:
                        theme.ProgramBlockMode=="Custom"&&theme.ProgramColors.TryGetValue(category.Key,out var custom)?custom:category.Value;
                    var color=(Color)ColorConverter.ConvertFromString(value);
                    if(color==program.Color)result=program;else {var brush=program.CloneCurrentValue();brush.Color=color;brush.Freeze();result=brush;}
                }
            }
            if(surfaceKey is not null)result=ThemeSurfaces.Brush(theme,surfaceKey);
            if(Gloss && face && e.Name is not ("OnDemandOverlay" or "GuidePreviewHost" or "OnDemandPreviewHost") && result is not null)result=ThemeGloss.Face(result,size,e is Border border?border.CornerRadius:new CornerRadius(),pressed);
            if(Gloss && edge && result is not null)result=ThemeGloss.Border(result,pressed);
            if(image && size.Width>0 && size.Height>0) {
                var baseBrush=result!;result=Compose(baseBrush,images[kind],bg,size,origin,unitsPerReferencePixel);
                ThemeGloss.CarryMaterial(baseBrush,result);
            }
            // Gloss changes surfaces only. Keep the same theme/state text and icon
            // colors as the matte finish, including custom palette choices.
            state.Pressed=pressed;state.SurfaceKey=surfaceKey;state.Applied=result;state.Revision=revision;state.Size=size;state.Origin=origin;
            if(!ReferenceEquals(current,result))e.SetCurrentValue(property,result);
        }
        // Resolve every face before text, including template faces below their controls.
        Visit(root,false);Visit(root,true);
    }
    public static Brush Compose(Brush color,BitmapSource image,ThemeBackground options,Size size,Point origin,double units)
    {
        var bounds=new Rect(size);var drawing=new DrawingGroup();
        using(var dc=drawing.Open()) {
            dc.DrawRectangle(color,null,bounds);
            if(options.Placement=="Scramble") {
                dc.PushClip(new RectangleGeometry(bounds));
                dc.PushOpacity(options.Opacity);
                foreach(var stamp in Scatter(size,origin,options.Size*units,image.PixelHeight/(double)image.PixelWidth)) {
                    var rect=stamp.Bounds;
                    // Mirror left/right only. The image always stays upright.
                    if(stamp.Mirror)dc.PushTransform(new ScaleTransform(-1,1,rect.X+rect.Width/2,rect.Y+rect.Height/2));
                    dc.DrawImage(image,rect);
                    if(stamp.Mirror)dc.Pop();
                }
                dc.Pop();dc.Pop();
            } else {
            var brush=new ImageBrush(image){Opacity=options.Opacity,AlignmentX=AlignmentX.Center,AlignmentY=AlignmentY.Center};
            if(options.Placement is "Tile" or "Center") {
                double w=options.Size*units,h=w*image.PixelHeight/image.PixelWidth;
                brush.ViewportUnits=BrushMappingMode.Absolute;brush.Stretch=Stretch.Fill;
                brush.Viewport=options.Placement=="Tile"?new Rect(-origin.X%w,-origin.Y%h,w,h):new Rect((size.Width-w)/2,(size.Height-h)/2,w,h);
                brush.TileMode=options.Placement=="Tile"?TileMode.Tile:TileMode.None;
            } else { brush.Stretch=options.Placement=="Fit"?Stretch.Uniform:Stretch.UniformToFill; }
            dc.DrawRectangle(brush,null,bounds);
            }
        }
        var result=new DrawingBrush(drawing){ViewportUnits=BrushMappingMode.Absolute,Viewport=bounds,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=bounds,Stretch=Stretch.Fill};result.Freeze();return result;
    }
    internal readonly record struct Stamp(Rect Bounds,bool Mirror);
    internal static IEnumerable<Stamp> Scatter(Size size,Point origin,double width,double aspect)
    {
        double height=width*aspect,stepX=width*1.65,stepY=Math.Max(width*.95,height*1.65);
        // Coordinate-derived randomness keeps the layout stable across redraws/reloads
        // and continuous across adjacent guide cells, at every viewer resolution.
        static double Random(int x,int y,uint salt) {
            uint v=unchecked((uint)x*0x9E3779B9u^(uint)y*0x85EBCA6Bu^salt);
            v^=v>>16;v=unchecked(v*0x7FEB352Du);v^=v>>15;v=unchecked(v*0x846CA68Bu);v^=v>>16;
            return v/(double)uint.MaxValue;
        }
        for(int y=(int)Math.Floor((origin.Y-height)/stepY)-1;y<=(int)Math.Ceiling((origin.Y+size.Height+height)/stepY)+1;y++)
        for(int x=(int)Math.Floor((origin.X-width)/stepX)-1;x<=(int)Math.Ceiling((origin.X+size.Width+width)/stepX)+1;x++) {
            double px=(x+.1+.8*Random(x,y,0x1234ABCDu))*stepX-width/2-origin.X;
            double py=(y+.1+.8*Random(x,y,0x9182EF01u))*stepY-height/2-origin.Y;
            var rect=new Rect(px,py,width,height);
            if(rect.IntersectsWith(new Rect(size)))yield return new Stamp(rect,Random(x,y,0xCBA94321u)>.5);
        }
    }
}
