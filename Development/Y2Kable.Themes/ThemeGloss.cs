using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Y2Kable.Themes;

// One opaque material for every color. It changes only brush rendering: no
// adorners, hit targets, layout, font, image, video or persisted palette changes.
public static class ThemeGloss
{
    sealed record Material(Color[] Face, Brush Original);
    static readonly ConditionalWeakTable<Brush, Material> materials = new();
    static readonly (double Position, double Light)[] reflection =
        { (0,.16), (.14,.07), (.36,.19), (.49,.09), (.53,-.13), (.75,-.045), (1,.035) };

    public static Brush? Original(Brush? brush) => brush is not null && materials.TryGetValue(brush,out var material) ? material.Original : brush;
    public static Brush? MaterialBackground(FrameworkElement element)
    {
        // The label of a button/edit box sits on its template face. A checkbox's
        // label sits beside its bullet, so it must use the surrounding panel.
        if(element is ButtonBase and not CheckBox and not RadioButton || element is TextBoxBase or PasswordBox or ComboBox) {
            Brush? TemplateFace(DependencyObject node) {
                if(node is Border border && IsMaterial(border.Background))return border.Background;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(TemplateFace(VisualTreeHelper.GetChild(node,i)) is {} found)return found;
                return null;
            }
            if(TemplateFace(element) is {} face)return face;
        }
        for(DependencyObject? p=element;p is not null;p=VisualTreeHelper.GetParent(p)) {
            Brush? b=p switch { Border border=>border.Background,Panel panel=>panel.Background,Control control=>control.Background,_=>null };
            if(IsMaterial(b))return b;
        }
        return null;
    }
    public static bool IsMaterial(Brush? brush) => brush is not null && materials.TryGetValue(brush, out _);
    public static bool Supports(Brush? brush) => brush is SolidColorBrush { Color.A: > 0 } ||
        brush is GradientBrush g && g.GradientStops.Count > 0 && g.GradientStops.All(s => s.Color.A > 0);
    public static bool IsMedia(FrameworkElement element) => element is Image ||
        element.GetType().Name is "VideoView" or "MediaElement";
    public static bool Pressed(FrameworkElement element)
    {
        for (DependencyObject? p=element; p is not null; p=VisualTreeHelper.GetParent(p))
        {
            if(p is ButtonBase button) return button.IsPressed;
            if(p is FrameworkElement e && ThemeSurfaces.Buttons.Contains(e.Name))
                return e.IsMouseOver && System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed;
        }
        return false;
    }
    // RGB interpolation toward white/black preserves the hue axis, including
    // saturated colors. All channels, colors and controls use these same rules.
    public static Color Tone(Color color,double amount)
    {
        byte Channel(byte value) => (byte)Math.Clamp(Math.Round(amount >= 0 ? value+(255-value)*amount : value*(1+amount)),0,255);
        return Color.FromRgb(Channel(color.R),Channel(color.G),Channel(color.B));
    }
    static Color Mix(Color a,Color b,double amount) => Color.FromRgb(
        (byte)Math.Round(a.R+(b.R-a.R)*amount), (byte)Math.Round(a.G+(b.G-a.G)*amount), (byte)Math.Round(a.B+(b.B-a.B)*amount));
    static Color Sample(Brush brush,double position)
    {
        if(brush is SolidColorBrush solid)return solid.Color;
        var gradient=(GradientBrush)brush;
        var stops=gradient.GradientStops.OrderBy(s=>s.Offset).ToArray();
        // Preserve the original gradient's direction and endpoints.
        if(gradient is LinearGradientBrush linear && linear.EndPoint.Y < linear.StartPoint.Y)position=1-position;
        if(position<=stops[0].Offset)return stops[0].Color;
        for(int i=1;i<stops.Length;i++)if(position<=stops[i].Offset)
            return Mix(stops[i-1].Color,stops[i].Color,(position-stops[i-1].Offset)/Math.Max(.0001,stops[i].Offset-stops[i-1].Offset));
        return stops[^1].Color;
    }
    static LinearGradientBrush Edge(Color color,bool pressed)
    {
        var edge=new LinearGradientBrush { StartPoint=new(0,0),EndPoint=new(1,1) };
        edge.GradientStops.Add(new(Tone(color,pressed?-.34:.48),0));
        edge.GradientStops.Add(new(Tone(color,pressed?-.16:.19),.46));
        edge.GradientStops.Add(new(Tone(color,pressed?.16:-.18),.54));
        edge.GradientStops.Add(new(Tone(color,pressed?.38:-.42),1));
        edge.Freeze();return edge;
    }
    public static Brush Border(Brush brush,bool pressed) => Supports(brush)?Edge(Sample(brush,.5),pressed):brush;
    static Geometry Outline(Rect rect,CornerRadius radius,double inset)
    {
        double x=rect.X+inset,y=rect.Y+inset,w=Math.Max(0,rect.Width-2*inset),h=Math.Max(0,rect.Height-2*inset);
        double Limit(double r)=>Math.Clamp(r-inset,0,Math.Min(w,h)/2);
        double tl=Limit(radius.TopLeft),tr=Limit(radius.TopRight),br=Limit(radius.BottomRight),bl=Limit(radius.BottomLeft);
        var path=new StreamGeometry();
        using(var c=path.Open()) {
            c.BeginFigure(new(x+tl,y),true,true);c.LineTo(new(x+w-tr,y),true,false);
            c.ArcTo(new(x+w,y+tr),new(tr,tr),0,false,SweepDirection.Clockwise,true,false);
            c.LineTo(new(x+w,y+h-br),true,false);c.ArcTo(new(x+w-br,y+h),new(br,br),0,false,SweepDirection.Clockwise,true,false);
            c.LineTo(new(x+bl,y+h),true,false);c.ArcTo(new(x,y+h-bl),new(bl,bl),0,false,SweepDirection.Clockwise,true,false);
            c.LineTo(new(x,y+tl),true,false);c.ArcTo(new(x+tl,y),new(tl,tl),0,false,SweepDirection.Clockwise,true,false);
        }
        path.Freeze();return path;
    }
    public static Brush Face(Brush brush,Size size,CornerRadius radius,bool pressed)
    {
        if(!Supports(brush)||size.Width<=0||size.Height<=0)return brush;
        var face=new LinearGradientBrush {StartPoint=new(0,0),EndPoint=new(0,1)};
        foreach(var (position,light) in reflection)
            face.GradientStops.Add(new(Tone(Sample(brush,position),pressed?light-.075:light),position));
        face.Freeze();
        var bounds=new Rect(size);var outer=Outline(bounds,radius,0);
        double bevel=Math.Min(2.4,Math.Min(size.Width,size.Height)/4);
        var inner=Outline(bounds,radius,bevel);
        var rim=new CombinedGeometry(GeometryCombineMode.Exclude,outer,inner);
        var drawing=new DrawingGroup();
        using(var dc=drawing.Open()) {
            dc.DrawGeometry(face,null,outer);
            dc.DrawGeometry(Edge(Sample(brush,.5),pressed),null,rim);
            // An inner seam makes the bevel a real edge rather than a face overlay.
            dc.DrawGeometry(null,new Pen(Edge(Sample(brush,.5),!pressed),.65),inner);
        }
        drawing.Freeze();
        var result=new DrawingBrush(drawing){Stretch=Stretch.Fill,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=bounds};
        result.Freeze();materials.Add(result,new(face.GradientStops.Select(s=>s.Color).ToArray(), brush));return result;
    }
    public static void CarryMaterial(Brush original,Brush composed)
    {
        if(materials.TryGetValue(original,out var material))materials.Add(composed,material);
    }
    static double Luminance(Color color)
    {
        double Linear(byte v){double c=v/255d;return c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);}
        return .2126*Linear(color.R)+.7152*Linear(color.G)+.0722*Linear(color.B);
    }
    public static double Contrast(Color a,Color b)
    {
        double x=Luminance(a),y=Luminance(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
    public static Brush? Readable(Brush? foreground,FrameworkElement element)
    {
        if(foreground is not SolidColorBrush text)return foreground;
        var background=MaterialBackground(element);
        if(background is null || !materials.TryGetValue(background,out var material))return foreground;
        double Score(Color c)=>material.Face.Min(face=>Contrast(c,face));
        if(Score(text.Color)>=4.5)return foreground;
        var color=Score(Colors.White)>Score(Colors.Black)?Colors.White:Colors.Black;
        if(Score(color)<=Score(text.Color))return foreground;
        var result=new SolidColorBrush(color);result.Freeze();return result;
    }
}
