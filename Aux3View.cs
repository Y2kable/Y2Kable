using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Y2Kable.LanStream;

namespace Y2Kable;
public static class Aux3Runtime {
 public static ReceiverService? Receiver {get;private set;}
 public static ReceiverService Get(string root){if(Receiver is null){Receiver=new(root);Receiver.Start();if(Application.Current is {} app)app.Exit+=(_,_)=>Shutdown();}return Receiver;}
 public static void Shutdown(){Receiver?.Dispose();Receiver=null;}
}
public sealed class Aux3View:Grid,IDisposable {
 readonly ReceiverService service;readonly Image picture=new(){Stretch=Stretch.Fill,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
 readonly TextBlock message=new(){Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,FontSize=20,Margin=new(24)};
 readonly RasterText inputLabel=new(){Text="AUX 3",Foreground=new SolidColorBrush(Color.FromRgb(24,201,90)),FontSize=40,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new(0,26,32,0),IsHitTestVisible=false};
 readonly long labelUntil=Environment.TickCount64+2500;
 readonly Border waiting;readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(400)};
 readonly object framesGate=new();VideoFrame? latest;StreamDecoder? decoder;WriteableBitmap? bitmap;StreamProfile? profile;ScreenFitOptions fit=new();bool full,closed;long lastFrame,lastPoll,retryAfter;float volume=1;string sessionId="";System.Threading.Tasks.Task decoderShutdown=System.Threading.Tasks.Task.CompletedTask;
 public long PresentedFrames {get;private set;}public long DiscardedFrames {get;private set;}
 public string DecoderName=>decoder?.Decoder??"Idle";
 public Aux3View(ReceiverService service){this.service=service;Background=Brushes.Black;ClipToBounds=true;Children.Add(picture);
  var panel=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};panel.Children.Add(new Image{Source=new BitmapImage(new Uri("pack://application:,,,/Assets/Y2Kable.png")),Width=160,Height=80});panel.Children.Add(message);
  waiting=new Border{Background=Brushes.Black,Child=panel};Children.Add(waiting);
  Children.Add(inputLabel);
  timer.Tick+=(_,_)=>Tick();CompositionTarget.Rendering+=Render;SizeChanged+=(_,_)=>ApplyFit();service.SetViewing(true);timer.Start();Tick();
 }
 public void Fit(ScreenFitOptions value,bool fullscreen){fit=value;full=fullscreen;ApplyFit();}
 public void SetVolume(int value,bool mute){volume=mute?0:Math.Clamp(value,0,100)/100f;if(decoder is not null)decoder.Volume=volume;}
 void UpdatePictureSource(){picture.Source=bitmap;}
 void ApplyFit(){if(profile is null||ActualWidth<=0||ActualHeight<=0)return;double aspect=(double)profile.Width/profile.Height*ScreenFitVideoGeometry.AspectScale(fit,full);picture.Width=Math.Min(ActualWidth,ActualHeight*aspect);picture.Height=picture.Width/aspect;}
 void Render(object? sender,EventArgs e)=>Tick();
 void Tick(){if(closed)return;long now=Environment.TickCount64;if(now>=labelUntil)inputLabel.Visibility=Visibility.Collapsed;VideoFrame? frame;lock(framesGate){frame=latest;latest=null;}
  if(frame is not null)using(frame){if(bitmap is null||bitmap.PixelWidth!=frame.Width||bitmap.PixelHeight!=frame.Height){bitmap=new(frame.Width,frame.Height,96,96,PixelFormats.Bgra32,null);UpdatePictureSource();}bitmap.WritePixels(new Int32Rect(0,0,frame.Width,frame.Height),frame.Bytes,frame.Width*4,0);lastFrame=now;PresentedFrames++;waiting.Visibility=Visibility.Collapsed;}
  if(now-lastPoll<400)return;lastPoll=now;var state=service.Status;
  if(state.StreamName.Length==0||state.State is "Disabled" or "Unavailable" or "Hidden"){StopDecoder();message.Text=state.Detail+"\nF9: Settings · A: next input";waiting.Visibility=Visibility.Visible;return;}
  if(decoder is not null&&sessionId!=state.SessionId){StopDecoder();retryAfter=0;}
  if(decoder is null&&decoderShutdown.IsCompleted&&now>=retryAfter){sessionId=state.SessionId;profile=new StreamProfile(state.StreamName,"Application",Width:state.Width,Height:state.Height,Fps:state.Fps,Audio:state.Audio){ContentWidth=state.ContentWidth,ContentHeight=state.ContentHeight};int port=MediaTools.FreeLoopbackPort();try{decoder=new(MediaTools.Executable,port,profile,Path.Combine(service.Root,"aux3-decoder.log")){Volume=volume};var current=decoder;decoder.Frame+=frame=>GotFrame(current,frame);decoder.Start();service.SetViewing(true,port);ApplyFit();message.Text="Connecting to "+state.StreamName+"…";}catch(Exception ex){message.Text=ex.Message;StopDecoder();retryAfter=now+3000;}}
  if(decoder?.Completion.IsCompleted==true){message.Text="Stream interrupted. Reconnecting…";StopDecoder();retryAfter=now+1500;}
  if(now-lastFrame>3000){waiting.Visibility=Visibility.Visible;message.Text=state.State=="Receiving"?"Connecting to "+state.StreamName+"…":"Waiting for "+state.StreamName+".\nKeep Stream Sender open on the sending PC.";}
 }
 void GotFrame(StreamDecoder source,VideoFrame frame){lock(framesGate){if(closed||!ReferenceEquals(decoder,source)){frame.Dispose();return;}var old=latest;latest=frame;if(old is not null){DiscardedFrames++;old.Dispose();}}}
 void StopDecoder(){if(decoder is null)return;var previous=decoder;decoder=null;previous.Dispose();decoderShutdown=ObserveShutdown(previous);lock(framesGate){latest?.Dispose();latest=null;}picture.Source=null;bitmap=null;lastFrame=0;service.SetViewing(true);}
 static async System.Threading.Tasks.Task ObserveShutdown(StreamDecoder previous){try{await previous.Completion;}catch(Exception ex){System.Diagnostics.Trace.WriteLine("AUX 3 decoder shutdown: "+ex.Message);}}
 public void Dispose(){lock(framesGate){if(closed)return;closed=true;}timer.Stop();CompositionTarget.Rendering-=Render;StopDecoder();service.SetViewing(false);lock(framesGate){latest?.Dispose();latest=null;}}
}

// The same receiver and Screen Fit classes remain reachable without a Host.
public sealed class OfflineAux3Window:Window {
 readonly DispatcherTimer kidTimer=new(){Interval=TimeSpan.FromMilliseconds(300)};readonly Aux3View view;readonly Grid content=new();readonly string root;ScreenFitOptions fit;bool full;Rect restoreBounds;int volume=50;bool muted;Y2Kable.RemoteInput.PlayerBridge? remote;
 public OfflineAux3Window(string root,Action<Window>? openSettings=null){this.root=root;Title="Y2Kable · AUX 3";Background=Brushes.Black;Width=Math.Min(960,SystemParameters.WorkArea.Width);Height=Math.Min(720,SystemParameters.WorkArea.Height);MinWidth=240;MinHeight=180;WindowStartupLocation=WindowStartupLocation.CenterScreen;
  fit=ScreenFitOptions.Load(Path.Combine(root,"screen-fit.json"),Path.Combine(root,"fullscreen-border.txt"));view=new(Aux3Runtime.Get(root));view.SetVolume(volume,muted);content.Children.Add(view);Content=content;SizeChanged+=(_,_)=>Fit();Closed+=(_,_)=>{kidTimer.Stop();remote?.Dispose();view.Dispose();};
  kidTimer.Tick+=(_,_)=>{if(Aux3Runtime.Get(root).IsHidden)Close();};Loaded+=(_,_)=>{if(Aux3Runtime.Get(root).IsHidden)Close();else kidTimer.Start();};
  SourceInitialized+=(_,_)=>remote=new(this,()=>IsActive,input=>{if(input.Packet.Released)return;switch(input.Action){case Y2Kable.RemoteInput.RemoteAction.Aux:case Y2Kable.RemoteInput.RemoteAction.Back:case Y2Kable.RemoteInput.RemoteAction.ChannelUp:case Y2Kable.RemoteInput.RemoteAction.ChannelDown:Close();break;case Y2Kable.RemoteInput.RemoteAction.Crop43:break;case Y2Kable.RemoteInput.RemoteAction.Fullscreen:if(!input.Repeat)Toggle();break;case Y2Kable.RemoteInput.RemoteAction.VolumeUp:volume=Math.Min(100,volume+1);muted=false;break;case Y2Kable.RemoteInput.RemoteAction.VolumeDown:volume=Math.Max(0,volume-1);muted=false;break;case Y2Kable.RemoteInput.RemoteAction.Mute:if(!input.Repeat)muted=!muted;break;}view.SetVolume(volume,muted);},()=>{},()=>{Show();Activate();});
  PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.F8){e.Handled=true;new ScreenFitDialog(fit,next=>{fit=next;fit.Save(Path.Combine(root,"screen-fit.json"));Fit();}){Owner=this}.ShowDialog();}
   else if(e.Key==System.Windows.Input.Key.F9){e.Handled=true;if(!e.IsRepeat)openSettings?.Invoke(this);}
   else if(e.Key is System.Windows.Input.Key.F11 or System.Windows.Input.Key.Escape){e.Handled=true;if(!e.IsRepeat)Toggle();}
   else if(e.Key is System.Windows.Input.Key.VolumeUp or System.Windows.Input.Key.Add or System.Windows.Input.Key.OemPlus){volume=Math.Min(100,volume+1);muted=false;view.SetVolume(volume,muted);e.Handled=true;}
   else if(e.Key is System.Windows.Input.Key.VolumeDown or System.Windows.Input.Key.Subtract or System.Windows.Input.Key.OemMinus){volume=Math.Max(0,volume-1);muted=false;view.SetVolume(volume,muted);e.Handled=true;}
   else if(e.Key is System.Windows.Input.Key.M or System.Windows.Input.Key.VolumeMute){if(!e.IsRepeat)muted=!muted;view.SetVolume(volume,muted);e.Handled=true;}
   else if(e.Key==System.Windows.Input.Key.C){e.Handled=true;}
   else if(e.Key is System.Windows.Input.Key.A or System.Windows.Input.Key.Back){e.Handled=true;Close();}
  };
 }
 void Toggle(){if(!full){restoreBounds=new(Left,Top,ActualWidth,ActualHeight);var screen=System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle).Bounds;var dpi=VisualTreeHelper.GetDpi(this);WindowState=WindowState.Normal;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;Left=screen.Left/dpi.DpiScaleX;Top=screen.Top/dpi.DpiScaleY;Width=screen.Width/dpi.DpiScaleX;Height=screen.Height/dpi.DpiScaleY;Topmost=true;full=true;}else{full=false;Topmost=false;WindowStyle=WindowStyle.SingleBorderWindow;ResizeMode=ResizeMode.CanResize;Left=restoreBounds.Left;Top=restoreBounds.Top;Width=restoreBounds.Width;Height=restoreBounds.Height;}Fit();}
 void Fit(){content.Margin=fit.Inset(full,ActualWidth,ActualHeight);view.Fit(fit,full);}
}
