using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class ChannelBugEditor : StackPanel
{
    private readonly ChannelBrandingStore _store;
    private readonly ChannelBranding _original;
    private readonly List<BugRow> _scheduled = [];
    private readonly StackPanel _rows = new();
    private readonly TextBlock _error = new() { Foreground = Brushes.Gold, TextWrapping = TextWrapping.Wrap };
    private readonly BugRow _normal;
    private UpNextEditor? _upNext;
    private readonly CheckBox _bugHalf = new() { Content="Bug at 50% opacity", Foreground=Brushes.White, Margin=new(0,0,0,8) };
    private bool _opacityEdited;
    private double BugOpacity => _opacityEdited ? (_bugHalf.IsChecked==true ? 50 : 100) : _original.Opacity;
    public string? ExpectedRevision { get; }
    public ChannelBugEditor(ChannelBrandingStore store, string channel, ChannelBranding? initial = null)
    {
        _store = store;
        var saved = store.Load(channel);
        ExpectedRevision = saved?.Revision;
        _original = initial ?? saved ?? new("", TimeZoneInfo.Local.Id, null, []);
        Children.Add(new TextBlock { Text = "CHANNEL BUG", Margin = new(0, 16, 0, 8) });
        _bugHalf.IsChecked=_original.Opacity==50;
        _bugHalf.Checked+=(_,_)=>UpdateBugOpacity();
        _bugHalf.Unchecked+=(_,_)=>UpdateBugOpacity();
        Children.Add(_bugHalf);
        _normal = new(this, _original.DefaultAsset, false, 0);
        Children.Add(_normal);
        Children.Add(new TextBlock { Text = "NETWORK BLOCKS", Margin = new(0, 14, 0, 6), FontWeight = FontWeights.Bold });
        Children.Add(_rows);
        foreach (var row in _original.Scheduled) Add(row.Asset, row.Blocks, row);
        var add = MakeButton("Add network block", () => { if (_scheduled.Count < 5) Add(null, 0); });
        add.HorizontalAlignment = HorizontalAlignment.Left; add.Margin = new(0, 8, 0, 8); Children.Add(add);
        Children.Add(new TextBlock { Text = "The current episode or paired group finishes before the network changes. An optional opening bumper plays once, with the bug hidden. Adjacent hours stay together; returning to the normal channel has no bumper. Hours use the server’s clock. Saving changed network blocks rebuilds this channel’s schedule.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightSteelBlue });
        Children.Add(_error);
        _upNext=new UpNextEditor(_original.UpNext);Children.Add(_upNext);
        _upNext.SetBugOpacity(BugOpacity);
        _upNext.SetLogo(_normal.Asset is {} logo ? BugRow.LoadImage(_store.Images.PathFor(logo)) : null);
    }
    private void UpdateBugOpacity()
    {
        _opacityEdited=true;
        _upNext?.SetBugOpacity(BugOpacity);
        _normal.SetOpacity(BugOpacity);
        foreach(var row in _scheduled)row.SetOpacity(BugOpacity);
    }
    private void Add(string? asset, int blocks, ScheduledChannelBug? saved=null)
    {
        var row = new BugRow(this, asset, true, blocks, saved); _scheduled.Add(row); _rows.Children.Add(row);
    }
    public ChannelBranding Draft()
    {
        var result = _original with { DefaultAsset = _normal.Asset, Opacity=BugOpacity, UpNext=_upNext?.Value ?? _original.UpNext,
            Scheduled = _scheduled.Select(r => new ScheduledChannelBug(r.Asset, r.Blocks)
                {HideDuringKidMode=r.HideForKids.IsChecked==true,Id=r.NetworkId,Name=r.NetworkName.Text.Trim(),OpeningBumper=r.Bumper,UpNext=r.Banner?.Value ?? new()}).ToArray() };
        result.Validate(); return result;
    }
    public async Task<ChannelBranding> PrepareDraftAsync()
    {
        _=Draft();
        foreach(var row in _scheduled.Where(r=>r.PendingBumper is not null))
        {
            row.Bumper=await new NetworkBumperService(_store).PrepareAsync(row.PendingBumper!);
            row.PendingBumper=null;
        }
        return Draft();
    }
    private static Button MakeButton(string text, Action action)
    {
        var button = new Button { Content = text, Padding = new(10, 4, 10, 4), Margin = new(5, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(201,205,208)), Foreground = new SolidColorBrush(Color.FromRgb(32,37,42)) };
        button.Click += (_, _) => action(); return button;
    }
    private sealed class BugRow : Border
    {
        public string? Asset { get; private set; }
        public string NetworkId { get; }
        public CheckBox HideForKids {get;} = new(){Content="Hide in Kid Mode",Foreground=Brushes.White,Margin=new(0,0,0,8)};
        public TextBox NetworkName { get; } = new() { Margin=new(0,0,0,8), Padding=new(6),
            Background=new SolidColorBrush(Color.FromRgb(32,37,42)), Foreground=Brushes.White, BorderBrush=Brushes.Gray };
        public NetworkBumper? Bumper { get; set; }
        public string? PendingBumper { get; set; }
        public UpNextEditor? Banner { get; private set; }
        private readonly List<CheckBox> _blocks = [];
        private Image? _preview;
        internal void SetOpacity(double value){if(_preview is not null)_preview.Opacity=Math.Clamp(value/100,0,1);Banner?.SetBugOpacity(value);}
        public int Blocks => _blocks.Select((c, i) => c.IsChecked == true ? 1 << i : 0).Aggregate(0, (a,b) => a|b);
        public BugRow(ChannelBugEditor owner, string? asset, bool scheduled, int blocks, ScheduledChannelBug? saved=null)
        {
            NetworkId=saved?.Id ?? Guid.NewGuid().ToString("N"); Bumper=saved?.OpeningBumper;
            Asset = asset; Padding = new(8); Margin = new(0, 0, 0, 6);
            BorderBrush = new SolidColorBrush(Color.FromRgb(90,99,105)); BorderThickness = new(1);
            var panel = new StackPanel(); Child = panel;
            if(scheduled)
            {
                panel.Children.Add(new TextBlock{Text="Network name",Margin=new(0,0,0,4)});
                NetworkName.Text=saved?.Name ?? "";panel.Children.Add(NetworkName);
                HideForKids.IsChecked=saved?.HideDuringKidMode==true;
                panel.Children.Add(HideForKids);
            }
            var line = new DockPanel(); panel.Children.Add(line);
            var preview = new Image { Width = 56, Height = 44, Stretch = Stretch.Uniform, Margin = new(0,0,10,0) };
            _preview=preview; SetOpacity(owner.BugOpacity);
            RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
            var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            void Refresh()
            {
                label.Text = Asset is null ? (scheduled ? "Choose a bug image" : "No normal bug") : (scheduled ? "Network bug" : "Normal bug");
                preview.Source = Asset is not null && File.Exists(owner._store.Images.PathFor(Asset))
                    ? LoadImage(owner._store.Images.PathFor(Asset)) : null;
            }
            var browse = MakeButton("Browse…", () =>
            {
                var dialog = new OpenFileDialog { Title = "Choose channel bug", InitialDirectory=Path.Combine(Path.GetDirectoryName(owner._store.Root)!,"Channel Bugs"), Filter = "PNG images|*.png", CheckFileExists = true };
                if (dialog.ShowDialog(Window.GetWindow(owner)) != true) return;
                try
                {
                    _ = LoadImage(dialog.FileName); // Reject corrupt images before saving settings.
                    Asset = owner._store.Images.Import(File.ReadAllBytes(dialog.FileName)); Refresh();
                    label.Text = Path.GetFileName(dialog.FileName); owner._error.Text = "";
                    Banner?.SetLogo(LoadImage(owner._store.Images.PathFor(Asset)));
                    if(!scheduled)owner._upNext?.SetLogo(LoadImage(owner._store.Images.PathFor(Asset)));
                }
                catch (Exception ex) { owner._error.Text = ex.Message; }
            });
            var remove = MakeButton(scheduled ? "Remove" : "Clear", () =>
            {
                if (scheduled) { owner._scheduled.Remove(this); owner._rows.Children.Remove(this); }
                else { Asset = null; Refresh(); owner._upNext?.SetLogo(null); }
            });
            DockPanel.SetDock(remove, Dock.Right); line.Children.Add(remove);
            DockPanel.SetDock(browse, Dock.Right); line.Children.Add(browse);
            line.Children.Add(preview); line.Children.Add(label); Refresh();
            if (scheduled)
            {
                var choices = new WrapPanel { Margin = new(0,8,0,0) }; panel.Children.Add(choices);
                for (int i=0; i<5; i++)
                {
                    var box = new CheckBox { Content = ChannelBranding.BlockLabels[i].Replace(" · ", "\n"),
                        Foreground = Brushes.White, Margin = new(0,4,14,4), IsChecked = (blocks & (1<<i)) != 0 };
                    choices.Children.Add(box); _blocks.Add(box);
                }
                panel.Children.Add(new TextBlock{Text="Opening bumper (optional)",Margin=new(0,10,0,5)});
                var bumperLine=new WrapPanel();panel.Children.Add(bumperLine);
                var bumperLabel=new TextBlock{Text=Bumper?.Title ?? "No opening bumper",VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
                var clearBumper=MakeButton("Clear",()=>{Bumper=null;PendingBumper=null;bumperLabel.Text="No opening bumper";});
                var previewBumper=MakeButton("Preview",()=>
                {
                    var path=PendingBumper ?? (Bumper is {} b ? b.ArchiveSource?.Url??owner._store.Bumpers.PathFor(b.Asset) : null);
                    if(path is null)return;
                    new CommercialPreviewWindow(path,"Opening bumper"){Owner=Window.GetWindow(owner)}.Show();
                });
                var chooseBumper=MakeButton("Browse…",()=>
                {
                    var picker=new OpenFileDialog{Title="Choose opening bumper",Filter="Video files|"+string.Join(";",NetworkBumperAssets.Extensions.Select(e=>"*"+e)),CheckFileExists=true};
                    if(picker.ShowDialog(Window.GetWindow(owner))!=true)return;
                    PendingBumper=picker.FileName;Bumper=null;bumperLabel.Text=Path.GetFileName(picker.FileName);
                });
                var archiveBumper=MakeButton("Add Internet Archive Link...",()=>{var dialog=new ArchiveAddressWindow(true,""){Owner=Window.GetWindow(owner)};if(dialog.ShowDialog()!=true)return;PendingBumper=dialog.Address;Bumper=null;bumperLabel.Text=dialog.Address;});
                foreach(var button in new[]{chooseBumper,archiveBumper,previewBumper,clearBumper}){button.Margin=new(0,0,5,5);bumperLine.Children.Add(button);}
                panel.Children.Add(bumperLabel);
                Banner=new UpNextEditor(saved?.UpNext ?? new(),true);
                Banner.SetLogo(Asset is not null ? LoadImage(owner._store.Images.PathFor(Asset)) : null);
                Banner.SetBugOpacity(owner.BugOpacity);
                var bannerSettings=new Expander{Header="Block Up Next banner",Content=Banner,Foreground=Brushes.White,Margin=new(0,12,0,0)};
                panel.Children.Add(bannerSettings);
            }
        }
        internal static BitmapImage LoadImage(string path)
        {
            using var stream = File.OpenRead(path); var image = new BitmapImage(); image.BeginInit();
            image.StreamSource = stream; image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 192;
            image.EndInit(); image.Freeze(); return image;
        }
    }
}
