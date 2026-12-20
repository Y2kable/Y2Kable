using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Y2Kable;
public partial class MainWindow
{
    private bool _auxActive, _auxLaunched, _remoteActivating, _auxPreviousTopmost;
    private Grid _auxOverlay=null!;
    private RasterText _auxLettering=null!;
    private TextBlock _auxStatus=null!;
    private StackPanel _auxOptions=null!;
    private DispatcherTimer _auxTimer=null!;
    private readonly DispatcherTimer _auxLabelTimer=new(){Interval=TimeSpan.FromMilliseconds(2500)};
    private static string AuxSettingsPath => Path.Combine(Path.GetDirectoryName(ScreenFitOptionsPath)!,"aux-settings.json");
    private void InitializeAux()
    {
        _auxOverlay=new Grid{Background=Brushes.Black,Visibility=Visibility.Collapsed};
        Panel.SetZIndex(_auxOverlay,1800);
        var lettering=_auxLettering=new RasterText{Text="AUX",Foreground=new SolidColorBrush(Color.FromRgb(24,201,90)),FontSize=48,
            HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,26,32,0)};
        _auxOverlay.Children.Add(lettering);
        _auxLabelTimer.Tick+=(_,_)=>{_auxLabelTimer.Stop();_auxLettering.Visibility=Visibility.Collapsed;};
        var options=_auxOptions=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(24)};
        _auxStatus=new OverflowTextBlock{Text="Opening Y2Kstation…",Foreground=Brushes.White,FontSize=16,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center};
        options.Children.Add(_auxStatus);
        var browse=new Button{Content="Choose Y2Kstation…",Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,12,0,0),HorizontalAlignment=HorizontalAlignment.Center};
        browse.Click+=(_,_)=>{if(_auxInput==2)LaunchDisc();else ChooseStation();};options.Children.Add(browse);_auxOverlay.Children.Add(options);VideoInputSurface.Children.Add(_auxOverlay);
        _auxTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
        _auxTimer.Tick+=(_,_)=>{_auxTimer.Stop();if(_auxActive&&!_bedtimeBlocked&&!_fakePowerOff){if(_auxInput==2)LaunchDisc();else LaunchAuxStation();}};
        Activated+=(_,_)=>{if(_auxActive&&_auxInput==1&&_auxLaunched&&!_remoteActivating)LeaveAux(true);};
        Closed+=(_,_)=>{_auxLabelTimer.Stop();_auxTimer.Stop();CloseDisc();CloseAux3();};
        var receiver=Aux3Runtime.Get(Path.GetDirectoryName(ScreenFitOptionsPath)!);
        receiver.Changed+=Aux3AvailabilityChanged;Closed+=(_,_)=>receiver.Changed-=Aux3AvailabilityChanged;
    }
    private void EnterAux()
    {
        if(_auxInput==3&&Aux3Hidden)return;
        if(!_playbackReady||_fakePowerOff||_bedtimeBlocked)return;
        if(_auxActive){if(_auxLaunched&&_auxInput==1)LaunchAuxStation();return;}
        SaveCurrentOnDemandProgress();
        if(IsOnDemandVisible)ExitOnDemand();
        if(GuideOverlay.Visibility==Visibility.Visible)HideGuide();
        ClearChannelNumber();StopPlayback();++_tuneGeneration;_bannerRequest.Cancel();
        _onDemandPlaying=false;_onDemandPlaybackReady=false;_currentOnDemandItem=null;_onDemandProgressTimer.Stop();
        _auxActive=true;_auxLaunched=false;_auxPreviousTopmost=Topmost;if(_auxInput==1)Topmost=false;
        // Keep the VideoView overlay window visible; root-level WPF content is hidden behind its native surface.
        PlayerView.Visibility=Visibility.Visible;UpdateVideoViewport();ChannelBanner.Visibility=Visibility.Collapsed;
        if(_auxInput==3){_auxLettering.Visibility=Visibility.Collapsed;_auxTimer.Stop();_auxOverlay.Visibility=Visibility.Visible;_auxOptions.Visibility=Visibility.Collapsed;OpenAux3();return;}
        _auxLettering.Visibility=Visibility.Visible;_auxLabelTimer.Stop();_auxLabelTimer.Start();
        _auxLettering.Text=_auxInput==2?"AUX 2":"AUX 1";
        _auxStatus.Text=_auxInput==2?"Reading disc…":"Opening Y2Kstation…";
        while(_auxOptions.Children.Count>2)_auxOptions.Children.RemoveAt(2);
        ((Button)_auxOptions.Children[1]).Content=_auxInput==2?"Retry disc":"Choose Y2Kstation…";
        try{_auxOptions.Visibility=StationPath() is null?Visibility.Visible:Visibility.Collapsed;}catch{_auxOptions.Visibility=Visibility.Visible;}
        if(_auxInput==2)_auxOptions.Visibility=Visibility.Visible;
        _auxOverlay.Visibility=Visibility.Visible;
        _auxTimer.Stop();_auxTimer.Start();
    }
    private void LeaveAux(bool resume)
    {
        if(!_auxActive)return;
        _auxActive=false;_auxLaunched=false;CloseAux3();++_discGeneration;CloseDisc();_discWindow=null;
        _auxActive=false;_auxLaunched=false;_auxLabelTimer.Stop();_auxTimer.Stop();_auxOverlay.Visibility=Visibility.Collapsed;
        Topmost=_auxPreviousTopmost;PlayerView.Visibility=Visibility.Visible;
        EnforceCachedPolicy();
        if(resume && !_bedtimeBlocked && !_fakePowerOff && Channels.Length>0)PlayChannel(_channelIndex,skipPixelation:true);
    }
    private string? StationPath()
    {
        if(File.Exists(AuxSettingsPath))
        {
            var saved=JsonSerializer.Deserialize<string>(File.ReadAllText(AuxSettingsPath));
            if(!string.IsNullOrWhiteSpace(saved)&&File.Exists(saved))return Path.GetFullPath(saved);
        }
        foreach(var candidate in new[]{Path.Combine(AppContext.BaseDirectory,"Y2K Station","Y2Kstation.exe"),Path.Combine(AppContext.BaseDirectory,"..","Y2K Station","Y2Kstation.exe")})
            if(File.Exists(candidate))return Path.GetFullPath(candidate);
        return null;
    }
    private void ChooseStation()
    {
        var picker=new OpenFileDialog{Title="Choose Y2Kstation on this PC",Filter="Y2Kstation|Y2Kstation.exe",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        Directory.CreateDirectory(Path.GetDirectoryName(AuxSettingsPath)!);
        var temp=AuxSettingsPath+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(picker.FileName));File.Move(temp,AuxSettingsPath,true);
        if(_auxActive){_auxLaunched=false;_auxStatus.Text="Opening Y2Kstation…";_auxTimer.Stop();_auxTimer.Start();}
    }
    private void LaunchAuxStation()
    {
        if(!_auxActive)return;
        try
        {
            // Station owns its process tree and chooses whether to activate its menu or game.
            nint existing=0;
            AuxNative.EnumWindows((window,_)=>{if(AuxNative.GetProp(window,"Y2Kstation.Aux.v1")==0x59324131&&AuxNative.IsStationWindow(window))existing=window;return true;},0);
            if(existing!=0)
            {
                _auxLaunched=true;
                AuxNative.GetWindowThreadProcessId(existing,out var pid);AuxNative.AllowSetForegroundWindow(pid);
                AuxNative.PostMessage(existing,AuxNative.RegisterWindowMessage("Y2Kstation.Activate.v1"),new WindowInteropHelper(this).Handle,0);
                _auxStatus.Text="Y2Kstation is open. Change channel to return to television.";
                return;
            }
            var path=StationPath();
            if(path is null){_auxOptions.Visibility=Visibility.Visible;_auxStatus.Text="Choose Y2Kstation on this PC to finish setting up AUX.";return;}
            // Older Station copies have no activation hook. Reuse their window rather than relaunching them.
            foreach(var process in Process.GetProcessesByName("Y2Kstation"))
            using(process)
            {
                if(process.MainWindowHandle!=0){_auxLaunched=true;AuxNative.Foreground(process.MainWindowHandle);return;}
            }
            _auxLaunched=true;
            using var launched=Process.Start(new ProcessStartInfo(path){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(path)!,
                Arguments="--aux-window "+new WindowInteropHelper(this).Handle.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)});
            _auxStatus.Text="Y2Kstation is open. Change channel to return to television.";
        }
        catch(Exception ex){_auxLaunched=false;_auxOptions.Visibility=Visibility.Visible;_auxStatus.Text="Y2Kstation could not open: "+ex.Message;}
    }
    private void ActivateForRemote()
    {
        if (_residentHidden) return;
        _remoteActivating=true;
        try { if(WindowState==WindowState.Minimized)WindowState=_isFullscreen?WindowState.Maximized:WindowState.Normal;Show();AuxNative.Foreground(new WindowInteropHelper(this).Handle);Activate(); }
        finally{_remoteActivating=false;}
    }
    private static class AuxNative
    {
        public delegate bool EnumCallback(nint window,nint parameter);
        public static bool IsStationWindow(nint window)
        {
            GetWindowThreadProcessId(window,out var pid);
            try{using var process=Process.GetProcessById(checked((int)pid));return string.Equals(Path.GetFileName(process.MainModule?.FileName),"Y2Kstation.exe",StringComparison.OrdinalIgnoreCase);}
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or OverflowException){return false;}
        }
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumCallback callback,nint parameter);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern nint GetProp(nint window,string name);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] public static extern bool PostMessage(nint hwnd,uint message,nint wparam,nint lparam);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint window,out uint process);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(uint process);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
        [DllImport("user32.dll")] static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint window,int command);
        [DllImport("user32.dll")] static extern bool IsIconic(nint window);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from,uint to,bool attach);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        public static void Foreground(nint window)
        {
            if(IsIconic(window))ShowWindowAsync(window,9);
            if(SetForegroundWindow(window))return;
            var current=GetCurrentThreadId();var foreground=GetWindowThreadProcessId(GetForegroundWindow(),out _);
            var attached=foreground!=0&&foreground!=current&&AttachThreadInput(current,foreground,true);
            try{SetForegroundWindow(window);}finally{if(attached)AttachThreadInput(current,foreground,false);}
        }
    }
}
