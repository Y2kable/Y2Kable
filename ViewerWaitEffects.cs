using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Y2Kable;

// Shared by the two desktop viewers. Nothing here opens media or consults the server.
internal sealed class ViewerWaitEffects(Grid overlay, ImageBrush picture)
{
    readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    int generation;
    FrameworkElement? logo;
    bool direct, refreshing;
    static readonly Lazy<Task<BitmapSource>> artwork = new(() => Task.Run(LoadLogo));

    public void Start(bool directTune)
    {
        Stop();
        direct = directTune;
        timer.Interval = TimeSpan.FromSeconds(direct ? 4 : 10);
        timer.Tick += Tick;
        timer.Start();
    }

    public void Stop()
    {
        generation++;
        timer.Stop();
        timer.Tick -= Tick;
        refreshing = false;
        if (logo != null)
        {
            overlay.Children.Remove(logo);
            logo = null;
        }
    }

    async void Tick(object? sender, EventArgs args)
    {
        if (refreshing || !timer.IsEnabled) return;
        int current = generation;
        refreshing = true;
        try
        {
            if (direct)
            {
                timer.Stop();
                var image = await artwork.Value;
                if (current != generation) return;
                logo = Logo(image);
                overlay.Children.Add(logo);
            }
            else
            {
                // Reuse the displayed pixels. A tune from a stopped decoder may have no snapshot.
                var source = picture.ImageSource as BitmapSource;
                var next = await Task.Run(() => Rearrange(source));
                if (current != generation || source != picture.ImageSource) return;
                picture.ImageSource = next;
                overlay.Visibility = Visibility.Visible;
            }
        }
        catch (Exception) { /* Cosmetic failure leaves the original tuning surface intact. */ }
        finally { if (current == generation) refreshing = false; }
    }

    // A native 640x480 capture uses 16x12 blocks. The same 4:3 picture
    // cropped from widescreen can be 480x360. Scale both axes by the final
    // picture height so the initial breakup and every shuffle share a grid.
    internal static (int Width, int Height) TileSize(int pictureHeight) =>
        (Math.Max(1, (pictureHeight + 15) / 30), Math.Max(1, (pictureHeight + 20) / 40));

    static BitmapSource Rearrange(BitmapSource? source)
    {
        // Swap a few adjacent tiles rather than progressively degrading the snapshot.
        int w = source?.PixelWidth ?? 640, h = source?.PixelHeight ?? 360;
        var (tileWidth, tileHeight) = TileSize(h);
        int tileBytes = tileWidth * 4;
        int stride = w * 4;
        var data = new byte[stride * h];
        var random = Random.Shared;
        if (source != null)
        {
            if (source.Format != PixelFormats.Bgr32)
                source = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
            source.CopyPixels(data, stride, 0);
        }
        for (int y = 0; y + tileHeight <= h; y += tileHeight)
        for (int x = 0; x + tileWidth <= w; x += tileWidth)
        {
            if (random.Next(5) != 0) continue;
            int offset = y * stride + x * 4;
            if (source == null)
            {
                byte shade = (byte)random.Next(6, 28);
                for (int j = 0; j < tileHeight; j++) data.AsSpan(offset + j * stride, tileBytes).Fill(shade);
                continue;
            }
            int other = x + tileWidth * random.Next(-3, 4);
            if (other < 0 || other + tileWidth > w || other == x) continue;
            for (int j = 0; j < tileHeight; j++)
            {
                int a = offset + j * stride, b = a + (other - x) * 4;
                for (int k = 0; k < tileBytes; k++) (data[a+k], data[b+k]) = (data[b+k], data[a+k]);
            }
        }
        var frame = BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,data,stride);
        frame.Freeze();
        return frame;
    }

    static BitmapSource LoadLogo()
    {
        using var stream = typeof(ViewerWaitEffects).Assembly.GetManifestResourceStream("Y2Kable.Themes.Logo.png");
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 384;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    static FrameworkElement Logo(BitmapSource image)
    {
        var tilt = new RotateTransform();
        var art = new Canvas { Width=320, Height=160, RenderTransformOrigin=new Point(.5,.5), RenderTransform=tilt };
        var motion = new DoubleAnimation(-5,5,TimeSpan.FromSeconds(2))
        {
            EasingFunction = new SineEase { EasingMode=EasingMode.EaseInOut },
            AutoReverse=true, RepeatBehavior=RepeatBehavior.Forever
        };
        var shifts = new List<(TranslateTransform Transform, DoubleAnimationUsingKeyFrames Keys)>();
        // A short stepped offset at each reversal, with no displacement between turns.
        int[] edges = [0,42,56,64,94,110,120,160];
        int[] offsets = [0,9,-6,0,-11,5,0];
        for (int i=0; i<offsets.Length; i++)
        {
            int y=edges[i], height=edges[i+1]-y;
            var strip = new Border { Width=320,Height=height,Background=new ImageBrush(image)
                { Viewbox=new Rect(0,y/160d,1,height/160d), Stretch=Stretch.Fill } };
            Canvas.SetTop(strip,y);
            art.Children.Add(strip);
            if (offsets[i]==0) continue;
            var shift=new TranslateTransform();
            strip.RenderTransform=shift;
            var keys = new DoubleAnimationUsingKeyFrames { Duration=TimeSpan.FromSeconds(2), RepeatBehavior=RepeatBehavior.Forever };
            void Step(int ms,double x) => keys.KeyFrames.Add(new DiscreteDoubleKeyFrame(x,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms))));
            Step(0,0); Step(1880,offsets[i]); Step(1940,-offsets[i]*.6); Step(1999,0);
            shifts.Add((shift,keys));
        }
        art.Loaded += (_,_) => {
            tilt.BeginAnimation(RotateTransform.AngleProperty,motion);
            foreach (var pair in shifts) pair.Transform.BeginAnimation(TranslateTransform.XProperty,pair.Keys);
        };
        art.Unloaded += (_,_) => {
            tilt.BeginAnimation(RotateTransform.AngleProperty,null);
            foreach (var pair in shifts) pair.Transform.BeginAnimation(TranslateTransform.XProperty,null);
        };
        // Scale with the actual video area, including its guide preview.
        var panel = new Grid { IsHitTestVisible=false };
        foreach (int part in new[]{44,12,44}) panel.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(part,GridUnitType.Star)});
        var box = new Viewbox {Child=art,Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center};
        Grid.SetColumn(box,1);
        panel.Children.Add(box);
        return panel;
    }

    public static Border WarningBar()
    {
        var slide = new TranslateTransform();
        var block = new Border { Width=42,Background=new SolidColorBrush(Color.FromRgb(255,211,39)),
            HorizontalAlignment=HorizontalAlignment.Left,RenderTransform=slide };
        var track = new Border { Width=244,Height=12,Margin=new Thickness(0,22,0,0),
            Background=new SolidColorBrush(Color.FromRgb(9,37,80)),BorderThickness=new Thickness(1),
            BorderBrush=new SolidColorBrush(Color.FromRgb(118,153,192)),
            Child=new Grid { ClipToBounds=true,Children={block} } };
        track.Loaded += (_,_) => slide.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-42,242,TimeSpan.FromSeconds(2)) { RepeatBehavior=RepeatBehavior.Forever });
        track.Unloaded += (_,_) => slide.BeginAnimation(TranslateTransform.XProperty,null);
        return track;
    }
}
