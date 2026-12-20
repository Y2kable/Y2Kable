using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Y2Kable;

public sealed class ScreenFitDialog : Window
{
    private ScreenFitOptions current;
    private bool updating;
    private readonly ComboBox all = Picker("AllEdges"), sides = Picker("Sides"), vertical = Picker("TopBottom");
    private readonly ComboBox left=Picker("Left"),right=Picker("Right"),top=Picker("Top"),bottom=Picker("Bottom");
    private static ComboBox Picker(string name) => new() { Name = name, FontSize = 16, MinHeight = 30,
        Foreground = Brushes.Black, Background = Brushes.White, VerticalContentAlignment = VerticalAlignment.Center };

    public ScreenFitDialog(ScreenFitOptions initial, Action<ScreenFitOptions> apply, OverscanOptions? overscan = null, Action<OverscanOptions>? applyOverscan = null, BugPositionOptions? bugPosition=null, Action<BugPositionOptions>? applyBugPosition=null)
    {
        current = initial.Normalize();
        Title = "Screen Fit and Overscan"; Width = 400; Height = Math.Min(760,SystemParameters.WorkArea.Height-40); ResizeMode = ResizeMode.NoResize;
        PreviewKeyDown+=(_,e)=> {if(e.Key==System.Windows.Input.Key.F8){e.Handled=true;if(!e.IsRepeat)Close();}};
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(52,58,64)); Foreground = Brushes.White; FontFamily = new("Segoe UI"); FontSize = 14;
        var panel = new StackPanel { Margin = new Thickness(18) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text="Screen Fit",FontSize=20,FontWeight=FontWeights.Bold,Margin=new Thickness(0,0,0,10) });
        panel.Children.Add(new OverflowTextBlock { Text = "Adjust each edge independently. The picture can stretch to fit without moving the other edges.", TextWrapping = TextWrapping.Wrap, Margin = new(0,0,0,12) });
        foreach (var box in new[] { all, sides, vertical, left, right, top, bottom })
            for (var i = 0; i <= 12; i++) box.Items.Add(i == 0 ? "Off" : i + "%");
        all.Items.Add("Custom");
        sides.Items.Add("Custom");vertical.Items.Add("Custom");
        void Row(string label, ComboBox picker) {
            var row = new Grid { Margin = new(0,0,0,10) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(125) }); row.ColumnDefinitions.Add(new());
            row.Children.Add(new OverflowTextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(picker,1); row.Children.Add(picker); panel.Children.Add(row);
        }
        Row("All edges", all); Row("Sides", sides); Row("Top/bottom", vertical);
        Row("Left",left);Row("Right",right);Row("Top",top);Row("Bottom",bottom);
        panel.Children.Add(new OverflowTextBlock { Text = "Applies in fullscreen. Each side uses the selected amount. Saved on this computer.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new(0,2,0,12) });
        if(applyOverscan is not null)
        {
            var video=(overscan??new()).Normalize();
            panel.Children.Add(new TextBlock { Text="Overscan",FontSize=20,FontWeight=FontWeights.Bold,Margin=new Thickness(0,16,0,10) });
            panel.Children.Add(new TextBlock { Text="Zoom the picture into the black bars, including Screen Fit margins. Menus keep their size and position. Picture edges may be cropped.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10) });
            var zoom=Picker("VideoZoom");for(int i=0;i<=100;i++)zoom.Items.Add(i==0?"Off":i+"%");zoom.SelectedIndex=video.ZoomPercent;Row("Video zoom",zoom);
            void ChangeVideo() { try { var next=new OverscanOptions(Math.Max(0,zoom.SelectedIndex));applyOverscan(next);video=next; } catch(Exception ex) { MessageBox.Show(this,"Could not save overscan: "+ex.Message,"Overscan"); } }
            zoom.SelectionChanged+=(_,_)=>ChangeVideo();
            var resetVideo=new Button { Content="Reset Overscan",Padding=new Thickness(10,6,10,6),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,14),Foreground=Brushes.Black };
            resetVideo.Click+=(_,_)=>{zoom.SelectedIndex=0;};panel.Children.Add(resetVideo);
        }
        if(applyBugPosition is not null){
            var placement=(bugPosition??new()).Normalize();
            panel.Children.Add(new TextBlock{Text="Channel bug position",FontSize=20,FontWeight=FontWeights.Bold,Margin=new(0,12,0,10)});
            panel.Children.Add(new TextBlock{Text="Move the logo down when Screen Fit margins put it too high. Down moves toward the physical bottom of the screen, including below the fitted picture. Up moves it higher. The whole logo stays on screen. Saved on this PC.",TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,10)});
            var anchor=Picker("BugCorner");foreach(var label in new[]{"Channel default","Bottom right","Bottom left","Top right","Top left"})anchor.Items.Add(label);anchor.SelectedIndex=Array.IndexOf(BugPositionOptions.Anchors,placement.Anchor);
            var horizontal=Picker("BugHorizontal");var verticalBug=Picker("BugVertical");for(int n=0;n<=80;n++)horizontal.Items.Add((n/2d).ToString("0.#")+"%");for(int n=-80;n<=80;n++)verticalBug.Items.Add(n==0?"No adjustment":(n>0?"Down ":"Up ")+(Math.Abs(n)/2d).ToString("0.#")+"%");
            horizontal.SelectedIndex=(int)Math.Round(placement.HorizontalInset*2);verticalBug.SelectedIndex=80+(int)Math.Round(placement.VerticalOffset*2);
            Row("Corner",anchor);Row("Side inset",horizontal);Row("Move down / up",verticalBug);
            void SaveBug(){horizontal.IsEnabled=anchor.SelectedIndex>0;try{applyBugPosition(new(BugPositionOptions.Anchors[Math.Max(0,anchor.SelectedIndex)],Math.Max(0,horizontal.SelectedIndex)/2d,placement.VerticalInset,(verticalBug.SelectedIndex-80)/2d));}catch(Exception ex){MessageBox.Show(this,"Could not save bug position: "+ex.Message,"Channel bug position");}}
            horizontal.IsEnabled=anchor.SelectedIndex>0;
            anchor.SelectionChanged+=(_,_)=>SaveBug();horizontal.SelectionChanged+=(_,_)=>SaveBug();verticalBug.SelectionChanged+=(_,_)=>SaveBug();
            var resetBug=new Button{Content="Reset Bug Position",Padding=new(10,6,10,6),HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,0,0,14),Foreground=Brushes.Black};resetBug.Click+=(_,_)=>{placement=new();anchor.SelectedIndex=0;horizontal.SelectedIndex=4;verticalBug.SelectedIndex=80;SaveBug();};panel.Children.Add(resetBug);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var reset = new Button { Name="Reset", Content="Reset Fit", Width=85, Height=30, Foreground=Brushes.Black, Margin=new(0,0,8,0) };
        var done = new Button { Content="Done", Width=85, Height=30, Foreground=Brushes.Black, IsDefault=true, IsCancel=true };
        buttons.Children.Add(reset); buttons.Children.Add(done); panel.Children.Add(buttons);
        void Sync() { updating=true;
            left.SelectedIndex=current.Left!.Value;right.SelectedIndex=current.Right!.Value;top.SelectedIndex=current.Top!.Value;bottom.SelectedIndex=current.Bottom!.Value;
            sides.SelectedIndex=current.Left==current.Right?current.Left.Value:13;
            vertical.SelectedIndex=current.Top==current.Bottom?current.Top.Value:13;
            all.SelectedIndex=sides.SelectedIndex==vertical.SelectedIndex?sides.SelectedIndex:13; updating=false; }
        void Change(ScreenFitOptions next) {
            if (updating) return;
            try { apply(next); current=next.Normalize(); }
            catch (Exception ex) { MessageBox.Show(this,"Could not save screen fit: "+ex.Message,"Screen fit"); }
            Sync();
        }
        Sync();
        all.SelectionChanged += (_,_) => { if (!updating && all.SelectedIndex is >=0 and <=12) Change(new(all.SelectedIndex,all.SelectedIndex)); };
        sides.SelectionChanged += (_,_) => { if (!updating && sides.SelectedIndex is >=0 and <=12) Change(current with { Sides=sides.SelectedIndex,Left=sides.SelectedIndex,Right=sides.SelectedIndex }); };
        vertical.SelectionChanged += (_,_) => { if (!updating && vertical.SelectedIndex is >=0 and <=12) Change(current with { TopBottom=vertical.SelectedIndex,Top=vertical.SelectedIndex,Bottom=vertical.SelectedIndex }); };
        left.SelectionChanged+=(_,_)=>{if(!updating&&left.SelectedIndex>=0)Change(current with {Left=left.SelectedIndex});};
        right.SelectionChanged+=(_,_)=>{if(!updating&&right.SelectedIndex>=0)Change(current with {Right=right.SelectedIndex});};
        top.SelectionChanged+=(_,_)=>{if(!updating&&top.SelectedIndex>=0)Change(current with {Top=top.SelectedIndex});};
        bottom.SelectionChanged+=(_,_)=>{if(!updating&&bottom.SelectedIndex>=0)Change(current with {Bottom=bottom.SelectedIndex});};
        reset.Click += (_,_) => Change(new()); done.Click += (_,_) => Close();
    }
}
