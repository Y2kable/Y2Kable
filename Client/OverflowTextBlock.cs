using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using System.Windows.Media;

namespace Y2Kable;

// Scroll only overflowing text, keeping the layout and hit target fixed.
public class OverflowTextBlock : TextBlock
{
    public static readonly DependencyProperty WidthReferenceProperty = DependencyProperty.Register(
        nameof(WidthReference), typeof(string), typeof(OverflowTextBlock),
        new FrameworkPropertyMetadata(null, (d, _) => ((OverflowTextBlock)d).RefreshReferenceWidth()));
    public bool FitHorizontalRow {get;set;}
    public string? WidthReference { get => (string?)GetValue(WidthReferenceProperty); set => SetValue(WidthReferenceProperty, value); }
    static readonly Stopwatch Time = Stopwatch.StartNew();
    // VLC reparents its overlay after Loaded. A shared low-frequency observer
    // waits for the real adorner layer and notices theme/text changes without
    // forcing a layout on every animation frame.
    static readonly HashSet<OverflowTextBlock> Observed = new();
    static readonly DispatcherTimer Observer = CreateObserver();
    static DispatcherTimer CreateObserver()
    {
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=(_,_)=>{foreach(var text in Observed.ToArray())text.Check();};
        return timer;
    }
    static readonly Dictionary<string, (double Start, double Seen)> Phases = new();
    OverflowAdorner? overlay;
    AdornerLayer? layer;
    double originalOpacity=1;
    bool hiding;
    bool ticking, referenceSizing;
    string? renderKey, phaseKey;
    FormattedText? full;
    bool overflowing;
    double distance, phaseStart;
    public bool IsOverflowing => overflowing;
    public double ScrollDistance => distance;
    public double CurrentOffset => overflowing ? OffsetAt(Time.Elapsed.TotalSeconds-phaseStart, distance) : 0;
    public OverflowTextBlock()
    {
        TextTrimming = TextTrimming.CharacterEllipsis;
        Loaded += (_, _) => { Observed.Add(this);Observer.Start();Check(); };
        Unloaded += (_, _) => { Observed.Remove(this);if(Observed.Count==0)Observer.Stop();Stop(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) Stop(); else Dispatcher.BeginInvoke(Check); };
    }
    void RefreshReferenceWidth()
    {
        if(referenceSizing||WidthReference is null)return;
        referenceSizing=true;
        try { double width=Format(WidthReference).WidthIncludingTrailingWhitespace+Padding.Left+Padding.Right;if(Math.Abs(MaxWidth-width)>.1)MaxWidth=width; }
        finally {referenceSizing=false;}
    }
    void Check()
    {
        RefreshReferenceWidth();
        if(FitHorizontalRow && WidthReference is null && Parent is StackPanel horizontal && horizontal.Orientation==Orientation.Horizontal && horizontal.ActualWidth>0 && double.IsNaN(Width))
        {
            double other=horizontal.Children.OfType<FrameworkElement>().Where(c=>c!=this && c.Visibility!=Visibility.Collapsed).Sum(c=>c.DesiredSize.Width);
            double allocated=System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(horizontal).Width-horizontal.Margin.Left-horizontal.Margin.Right;
            if(!double.IsNaN(horizontal.Width))allocated=Math.Min(allocated,horizontal.Width);
            double available=Math.Max(1,Math.Min(horizontal.ActualWidth,allocated)-other-Margin.Left-Margin.Right);
            if(Math.Abs(MaxWidth-available)>.5)MaxWidth=available;
        }
        if(!IsLoaded||!IsVisible){Stop();return;}
        if(overlay is null)
        {
            layer=AdornerLayer.GetAdornerLayer(this);
            if(layer is null)return;
            overlay=new OverflowAdorner(this){IsHitTestVisible=false};layer.Add(overlay);
        }
        UpdateState();
    }
    sealed class OverflowAdorner(OverflowTextBlock owner):Adorner(owner)
    {
        public bool Drawing;
        protected override void OnRender(DrawingContext dc){if(Drawing)owner.DrawOverflow(dc);}
    }
    FormattedText Format(string text) => new(text, CultureInfo.CurrentUICulture, FlowDirection,
        new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground ?? Brushes.White,
        VisualTreeHelper.GetDpi(this).PixelsPerDip);
    string ContentText(List<(int Start,int Length,TextBlock Child)> children)
    {
        var value = new StringBuilder();
        void Read(Inline inline)
        {
            if (inline is Run run) value.Append(run.Text);
            else if (inline is LineBreak) value.Append('\n');
            else if (inline is Span span) foreach (var item in span.Inlines) Read(item);
            else if (inline is InlineUIContainer ui && ui.Child is TextBlock child)
            { int start=value.Length; value.Append(child.Text); children.Add((start,value.Length-start,child)); }
        }
        foreach (var item in Inlines) Read(item);
        return value.Length == 0 ? Text ?? "" : value.ToString();
    }
    void UpdateState()
    {
        double width = Math.Max(0, ActualWidth-Padding.Left-Padding.Right);
        double height = Math.Max(0, ActualHeight-Padding.Top-Padding.Bottom);
        if (!IsVisible || width < 1 || height < 1) { Stop(); return; }
        var children = new List<(int Start,int Length,TextBlock Child)>();
        string text = ContentText(children);
        string key = string.Join("|",text,width.ToString("F2",CultureInfo.InvariantCulture),height.ToString("F2",CultureInfo.InvariantCulture),FontFamily,FontSize,FontStyle,FontWeight,FontStretch,Foreground,TextWrapping,LineHeight,VisualTreeHelper.GetDpi(this).PixelsPerDip,
            string.Join(";",children.Select(c=>$"{c.Start}:{c.Child.Foreground}:{c.Child.FontSize}")));
        if (renderKey != key)
        {
            RestoreOriginal(); renderKey=key;
            var fitted=Format(text);
            foreach(var child in children)if(child.Length>0){fitted.SetFontSize(child.Child.FontSize,child.Start,child.Length);fitted.SetFontWeight(child.Child.FontWeight,child.Start,child.Length);}
            if (TextWrapping != TextWrapping.NoWrap) fitted.MaxTextWidth=width;
            if (!double.IsNaN(LineHeight)) fitted.LineHeight=LineHeight;
            overflowing = text.Length>0 && (fitted.Height>height+1 || fitted.WidthIncludingTrailingWhitespace>width+.5);
            full = Format(text.Replace('\r',' ').Replace('\n',' '));
            foreach(var child in children) if(child.Length>0)
            { full.SetFontSize(child.Child.FontSize,child.Start,child.Length); full.SetForegroundBrush(child.Child.Foreground,child.Start,child.Length); full.SetFontWeight(child.Child.FontWeight,child.Start,child.Length); }
            distance=Math.Max(0,full.WidthIncludingTrailingWhitespace-width);
            overflowing &= distance>.5;
            if (overflowing)
            {
                double now=Time.Elapsed.TotalSeconds;
                // Recreated guide cells retain their phase during ordinary guide refreshes.
                phaseKey=string.Join("|",text,width.ToString("F1",CultureInfo.InvariantCulture),FontFamily,FontSize,FontWeight);
                phaseStart=Phases.TryGetValue(phaseKey,out var saved) && now-saved.Seen<120 ? saved.Start : now;
                Phases[phaseKey]=(phaseStart,now);
                if(Phases.Count>1024) foreach(var old in Phases.OrderBy(p=>p.Value.Seen).Take(256).Select(p=>p.Key).ToArray())Phases.Remove(old);
            }
        }
        if (!overflowing || full is null) { StopAnimation(); return; }
        if(overlay is null)return;
        if(!ticking) { CompositionTarget.Rendering+=Tick;ticking=true; }
        RenderFrame();
    }
    void RenderFrame()
    {
        if(overlay is null)return;
        bool moving=CurrentOffset>0;
        if(moving&&!hiding){originalOpacity=Opacity;SetCurrentValue(OpacityProperty,0d);hiding=true;}
        else if(!moving)RestoreOriginal();
        overlay.Drawing=moving;overlay.IsHitTestVisible=false;overlay.InvalidateVisual();
    }
    void DrawOverflow(DrawingContext dc)
    {
        if(full is null)return;
        double width=Math.Max(0,ActualWidth-Padding.Left-Padding.Right),height=Math.Max(0,ActualHeight-Padding.Top-Padding.Bottom);
        dc.PushClip(new RectangleGeometry(new Rect(Padding.Left,Padding.Top,width,height)));
        dc.PushOpacity(originalOpacity);
        if(Background is not null)dc.DrawRectangle(Background,null,new Rect(RenderSize));
        dc.DrawText(full,new Point(Padding.Left-CurrentOffset,Padding.Top));
        dc.Pop();dc.Pop();
    }
    public static double OffsetAt(double seconds,double overflow)
    {
        if(overflow<=0)return 0;
        const double pause=1.6,speed=35;
        double travel=overflow/speed,period=pause+travel+pause;
        double time=Math.Max(0,seconds)%period;
        return time<=pause?0:Math.Min(overflow,(time-pause)*speed);
    }
    void Tick(object? sender,EventArgs e) { if(!IsVisible)Stop();else {if(phaseKey is not null)Phases[phaseKey]=(phaseStart,Time.Elapsed.TotalSeconds);RenderFrame();} }
    void RestoreOriginal(){if(hiding){SetCurrentValue(OpacityProperty,originalOpacity);hiding=false;}}
    void StopAnimation(){if(ticking)CompositionTarget.Rendering-=Tick;ticking=false;RestoreOriginal();if(overlay is not null){overlay.Drawing=false;overlay.InvalidateVisual();}}
    void Stop(){StopAnimation();if(overlay is not null){layer?.Remove(overlay);overlay=null;layer=null;}renderKey=null;}
}
