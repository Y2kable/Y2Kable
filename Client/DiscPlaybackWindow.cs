using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Y2Kable.RemoteInput;

namespace Y2Kable;

// Embedded in the viewer. VideoView's transparent overlay is tracked for keyboard/IR focus.
public sealed class DiscPlaybackView : Grid, IDisposable
{
    readonly LibVLC vlc;
    readonly LibVLCSharp.Shared.MediaPlayer player;
    readonly LibVLCSharp.WPF.VideoView view;
    readonly Grid overlay = new();
    readonly Border message;
    readonly TextBlock status = new OverflowTextBlock() { Foreground = Brushes.White, FontSize = 22, TextWrapping = TextWrapping.Wrap };
    readonly Border picker;
    readonly ListBox list = new() { FontSize = 22, Background = new SolidColorBrush(Color.FromRgb(32,37,42)), Foreground = Brushes.White, MaxHeight = 420 };
    readonly TextBlock heading = new OverflowTextBlock() { Foreground = new SolidColorBrush(Color.FromRgb(250,245,150)), FontSize = 27, Margin = new Thickness(0,0,0,12) };
    readonly DispatcherTimer hide = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly DispatcherTimer startup = new() { Interval = TimeSpan.FromSeconds(45) };
    readonly string path;
    readonly bool audio;
    Action<int>? choose;
    bool closed, started, fallback, ready, failed, fallbackTitleSelected;
    int volume; bool muted,crop43;
    public void AttachVolume(FrameworkElement display){Panel.SetZIndex(display,3000);overlay.Children.Add(display);}
    public void DetachVolume(FrameworkElement display)=>overlay.Children.Remove(display);
    public bool Crop43=>crop43;
    public void SetCrop43(bool enabled){crop43=enabled;player.CropGeometry=enabled?"4:3":"";}
    public Window? OverlayWindow { get; private set; }
    public event Action<Window>? OverlayReady;
    public event Action? ReturnTv;
    public event Action? InputNext;
    public event Action<int,bool>? VolumeChanged;
    internal LibVLCSharp.Shared.MediaPlayer Playback => player;
    internal string StatusText => status.Text;
    internal bool ChoicesVisible => picker.Visibility == Visibility.Visible;
    public Task Shutdown { get; private set; } = Task.CompletedTask;

    public DiscPlaybackView(string path, bool audio, int volume, bool mute)
    {
        this.path = path; this.audio = audio; this.volume = Math.Clamp(volume,0,100); muted = mute;
        Background = Brushes.Black;
        vlc = new LibVLC(PlaybackAudioPolicy.Options("--audio-language=eng,en,any", "--menu-language=en", "--no-osd", "--no-video-title-show"));
        player = new(vlc) { Volume = this.volume * 2, Mute = mute, EnableKeyInput = false, EnableMouseInput = true };
        if(!PlaybackAudioPolicy.Enable(player))PlaybackDiagnostics.Write("audio-leveling-unavailable",new{source="disc"});
        view = new() { MediaPlayer = player, Content = overlay };
        Children.Add(view);
        message = new Border { Child = status, Background = new SolidColorBrush(Color.FromArgb(220,32,37,42)),
            Padding = new Thickness(18), Margin = new Thickness(28), VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false };
        overlay.Children.Add(message);
        var panel = new StackPanel(); panel.Children.Add(heading); panel.Children.Add(list);
        panel.Children.Add(new OverflowTextBlock { Text = "↑ ↓ Choose    OK Select    Back Close", Foreground = Brushes.White, FontSize = 16, Margin = new Thickness(0,12,0,0) });
        picker = new Border { Child = panel, Background = new SolidColorBrush(Color.FromArgb(245,52,58,64)), Padding = new Thickness(24),
            Margin = new Thickness(32), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        overlay.Children.Add(picker);
        list.MouseDoubleClick += (_,_) => Choose();
        hide.Tick += (_,_) => { hide.Stop(); if (!failed) message.Visibility = Visibility.Collapsed; };
        startup.Tick += (_,_) => { startup.Stop(); if (!ready) TryFallback(); };
        player.Playing += (_,_) => OnUi(() => { ready = true; failed = false; startup.Stop(); SetCrop43(crop43); player.Volume = this.volume * 2; player.Mute = muted;
            if (fallback && !audio && !fallbackTitleSelected) { fallbackTitleSelected = true; PlayMainFeature(); }
            ShowStatus(audio ? "AUX 2 · Audio CD" : "AUX 2 · DVD    Arrows + OK: disc menu    Q: controls"); });
        player.EncounteredError += (_,_) => OnUi(TryFallback);
        player.EndReached += (_,_) => OnUi(() => ShowStatus("Playback finished. Back: DVD menu · Q: controls", true));
        overlay.Loaded += (_,_) =>
        {
            var window = Window.GetWindow(overlay);
            if (window is not null && window != Window.GetWindow(this) && window != OverlayWindow)
            { OverlayWindow = window; OverlayReady?.Invoke(window); }
        };
        Loaded += (_,_) => { if (!started) { started = true; Dispatcher.BeginInvoke(Open, DispatcherPriority.Loaded); } };
    }
    void OnUi(Action action) { if (!closed) Dispatcher.BeginInvoke(() => { if (!closed) action(); }); }
    internal static string DiscLocation(string path, bool audio, bool simple = false)
    {
        var full = Path.GetFullPath(path).Replace('\\','/');
        return (audio ? "cdda:///" : simple ? "dvdsimple:///" : "dvd:///") + full;
    }
    void Open()
    {
        if (closed) return;
        ready = false; failed = false; fallbackTitleSelected = false; ShowStatus("Opening disc…", true); startup.Start();
        using var media = new Media(vlc, DiscLocation(path, audio, fallback), FromType.FromLocation);
        if (!audio) media.AddOption(":dvdnav-menu");
        if (!player.Play(media)) TryFallback();
    }
    void TryFallback()
    {
        if (closed || failed) return;
        startup.Stop();
        if (!audio && !fallback) { fallback = true; Open(); return; }
        failed = true;
        ShowStatus("This disc could not play. Q opens Retry or Return to TV. Check that the disc is a readable DVD or audio CD.", true);
    }
    void ShowStatus(string text, bool persistent = false)
    {
        status.Text = text; message.Visibility = Visibility.Visible; hide.Stop(); if (!persistent) hide.Start();
    }
    void Progress(string label) => ShowStatus($"{label}   {TimeSpan.FromMilliseconds(Math.Max(0,player.Time)):hh\\:mm\\:ss} / {TimeSpan.FromMilliseconds(Math.Max(0,player.Length)):hh\\:mm\\:ss}");
    void Pause() { if (player.IsPlaying) player.SetPause(true); else player.SetPause(false); Progress(player.IsPlaying ? "Playing" : "Paused"); }
    void Menu()
    {
        picker.Visibility = Visibility.Collapsed;
        if (audio) return;
        // Reopen through dvdnav to request the disc's title/root menu, never a guessed title index.
        fallback = false; Open();
    }
    void ShowChoices(string title, string[] labels, Action<int> action)
    {
        heading.Text = title; choose = action; list.ItemsSource = labels; list.SelectedIndex = labels.Length > 0 ? 0 : -1;
        picker.Visibility = Visibility.Visible; hide.Stop(); message.Visibility = Visibility.Collapsed;
    }
    void Choose()
    {
        var index = list.SelectedIndex; if (index < 0) return;
        var action = choose; picker.Visibility = Visibility.Collapsed; action?.Invoke(index);
    }
    void Controls()
    {
        var actions = new List<(string Name,Action Run)> { ("Play / Pause", Pause), ("Previous chapter / track", Previous), ("Next chapter / track", Next) };
        if (!audio) { actions.Add(("DVD main menu", Menu)); actions.Add(("Play main feature", () => PlayMainFeature())); actions.Add(("Choose title", Titles)); actions.Add(("Audio language", () => Tracks(false))); actions.Add(("Subtitles", () => Tracks(true))); }
        actions.Add(("Retry disc", () => { fallback = false; Open(); })); actions.Add(("Return to TV", () => ReturnTv?.Invoke()));
        ShowChoices("DISC CONTROLS", actions.Select(a => a.Name).ToArray(), i => actions[i].Run());
    }
    void Previous() { if (audio) player.Title = Math.Max(0,player.Title-1); else player.PreviousChapter(); Progress("Previous"); }
    void Next() { if (audio) player.Title = Math.Min(Math.Max(0,player.TitleCount-1),player.Title+1); else player.NextChapter(); Progress("Next"); }
    void Titles()
    {
        var titles = player.TitleDescription;
        if (titles.Length == 0) { ShowStatus("No titles available yet. Try again after the disc opens."); return; }
        ShowChoices("DISC TITLES", titles.Select((t,i) => $"{i+1} · {t.Name}").ToArray(), i => player.Title = titles[i].Id);
    }
    [StructLayout(LayoutKind.Sequential)] struct NativeTitle { public long Duration; public nint Name; public uint Flags; }
    [DllImport("libvlc", CallingConvention=CallingConvention.Cdecl)] static extern int libvlc_media_player_get_full_title_descriptions(nint player, out nint titles);
    [DllImport("libvlc", CallingConvention=CallingConvention.Cdecl)] static extern void libvlc_title_descriptions_release(nint titles, uint count);
    bool PlayMainFeature()
    {
        var count = libvlc_media_player_get_full_title_descriptions(player.NativeReference, out var ptr);
        if (count <= 0) return false;
        try
        {
            var titles = Enumerable.Range(0,count).Select(i => (Index:i, Title:Marshal.PtrToStructure<NativeTitle>(Marshal.ReadIntPtr(ptr,i*IntPtr.Size))))
                .Where(t => t.Title.Duration > 0 && (t.Title.Flags & 1) == 0).OrderByDescending(t => t.Title.Duration).ToArray();
            if (titles.Length == 0) return false;
            player.Title = titles[0].Index; picker.Visibility = Visibility.Collapsed; return true;
        }
        finally { libvlc_title_descriptions_release(ptr,(uint)count); }
    }
    void Tracks(bool subtitles)
    {
        var tracks = subtitles ? player.SpuDescription : player.AudioTrackDescription;
        if (tracks.Length == 0) { ShowStatus("No tracks available yet."); return; }
        ShowChoices(subtitles ? "SUBTITLES" : "AUDIO LANGUAGE", tracks.Select(t => t.Name).ToArray(), i => { if(subtitles) player.SetSpu(tracks[i].Id); else player.SetAudioTrack(tracks[i].Id); });
    }
    public static RemoteAction? KeyAction(Key key) => key switch
    {
        Key.Up => RemoteAction.Up, Key.Down => RemoteAction.Down, Key.Left => RemoteAction.Left, Key.Right => RemoteAction.Right,
        Key.Enter => RemoteAction.Select, Key.Back => RemoteAction.Back, Key.Q => RemoteAction.QuickMenu,
        Key.Space or Key.MediaPlayPause => RemoteAction.Pause, Key.OemComma => RemoteAction.Rewind, Key.OemPeriod => RemoteAction.Live,
        Key.C => RemoteAction.Crop43,
        Key.M or Key.VolumeMute => RemoteAction.Mute, Key.VolumeUp => RemoteAction.VolumeUp, Key.VolumeDown => RemoteAction.VolumeDown,
        _ => null
    };
    public static bool Repeats(RemoteAction action) => action is RemoteAction.Up or RemoteAction.Down or RemoteAction.Left or RemoteAction.Right or RemoteAction.VolumeUp or RemoteAction.VolumeDown;
    public void Handle(RemoteAction action)
    {
        if (closed) return;
        if (action==RemoteAction.Crop43){SetCrop43(!crop43);ShowStatus(crop43?"Manual 4:3":"Original size");return;}
        if (action is RemoteAction.ChannelUp or RemoteAction.ChannelDown) { ReturnTv?.Invoke(); return; }
        if (action == RemoteAction.Aux) { InputNext?.Invoke(); return; }
        if (action is RemoteAction.VolumeUp or RemoteAction.VolumeDown or RemoteAction.Mute)
        {
            if (action == RemoteAction.Mute) muted = !muted;
            else { muted = false; volume = Math.Clamp(volume + (action == RemoteAction.VolumeUp ? 1 : -1),0,100); }
            player.Volume = volume * 2; player.Mute = muted;
            VolumeChanged?.Invoke(volume,muted); ShowStatus(muted ? "MUTE" : $"VOLUME {volume}"); return;
        }
        if (action is RemoteAction.QuickMenu or RemoteAction.Info or RemoteAction.Guide)
        { if (ChoicesVisible) picker.Visibility = Visibility.Collapsed; else Controls(); return; }
        if (ChoicesVisible)
        {
            if (action == RemoteAction.Up) list.SelectedIndex = Math.Max(0,list.SelectedIndex-1);
            else if (action == RemoteAction.Down) list.SelectedIndex = Math.Min(list.Items.Count-1,list.SelectedIndex+1);
            else if (action == RemoteAction.Select) Choose();
            else if (action is RemoteAction.Back or RemoteAction.LastChannel) picker.Visibility = Visibility.Collapsed;
            if (list.SelectedItem is {} item) list.ScrollIntoView(item);
            return;
        }
        switch(action)
        {
            case RemoteAction.Pause: Pause(); break;
            case RemoteAction.Back: case RemoteAction.LastChannel: Menu(); break;
            case RemoteAction.Rewind: if(player.IsSeekable)player.Time=Math.Max(0,player.Time-10000); Progress("Rewind"); break;
            case RemoteAction.Live: if(player.IsSeekable)player.Time=Math.Min(Math.Max(0,player.Length-1),player.Time+10000); Progress("Forward"); break;
            case RemoteAction.Up: if(audio)Previous();else player.Navigate(1); break;
            case RemoteAction.Down: if(audio)Next();else player.Navigate(2); break;
            case RemoteAction.Left: if(audio)Previous();else player.Navigate(3); break;
            case RemoteAction.Right: if(audio)Next();else player.Navigate(4); break;
            case RemoteAction.Select: if(audio)Pause();else player.Navigate(0); break;
        }
    }
    public void Dispose()
    {
        if (closed) return; closed = true; startup.Stop(); hide.Stop(); view.MediaPlayer = null; view.Content = null;
        Shutdown = Task.Run(() => { player.Stop(); player.Dispose(); vlc.Dispose(); });
    }
}
