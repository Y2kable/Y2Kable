using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LibVLCSharp.Shared;
using LibVLCSharp.WPF;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed class CommercialPreviewWindow : Window
{
    LibVLC? vlc;LibVLCSharp.Shared.MediaPlayer? player;Media? media;
    readonly VideoView video=new();readonly TextBlock status=new(){Foreground=Brushes.White,Margin=new(12)};
    bool closed;Task? opening;
    public CommercialPreviewWindow(string path,string title)
    {
        Title="Preview · "+title;Width=850;Height=570;MinWidth=500;MinHeight=350;
        Background=new SolidColorBrush(Color.FromRgb(32,37,42));WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel();Content=root;var controls=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(10)};
        DockPanel.SetDock(controls,Dock.Bottom);root.Children.Add(controls);
        foreach(var (label,action) in new (string,Action)[]{("Play / pause",()=>{if(player is not null)player.Pause();}),("Replay",()=>{if(player is not null&&media is not null){player.Time=0;if(!player.IsPlaying)player.Play(media);}}),("Stop",()=>{if(player is not null){player.SetPause(true);player.Time=0;}})})
        {var b=new Button{Content=label,Padding=new(16,6,16,6),Margin=new(0,0,10,0)};b.Click+=(_,_)=>action();controls.Children.Add(b);}
        DockPanel.SetDock(status,Dock.Top);root.Children.Add(status);root.Children.Add(video);
        Loaded+=async(_,_)=>{opening=Open(path);await opening;};
        Closed+=async(_,_)=>{closed=true;if(opening is not null)await opening;video.MediaPlayer=null;await Task.Run(()=>{player?.Stop();player?.Dispose();media?.Dispose();vlc?.Dispose();});};
    }
    async Task Open(string path)
    {
        status.Text="Opening preview…";
        try
        {
            await Task.Run(()=>
            {
                var native=Path.Combine(Path.GetDirectoryName(Y2KableRuntimeConfig.Load().ClientExecutable)!,"libvlc","win-x64");
                LibVLCSharp.Shared.Core.Initialize(native);vlc=new LibVLC("--no-video-title-show","--audio-language=eng,en,any");
                player=new(vlc){EnableMouseInput=false,EnableKeyInput=false};media=new(vlc,path,ArchiveMedia.TryFrom(path,out _)?FromType.FromLocation:FromType.FromPath);
            });
            if(closed)return;video.MediaPlayer=player;
            if(!player!.Play(media!))throw new IOException("This file could not be previewed.");
            status.Text="Preview only — this does not assign or broadcast the video.";
        }
        catch(Exception ex){if(!closed)status.Text=ex.Message;}
    }
}
