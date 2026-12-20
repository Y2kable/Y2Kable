using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Y2Kstation {
// Separate clocks: switching between F11 and Start cannot accumulate hold time.
public sealed class SessionMenuGesture {
 sealed class Hold {
  bool down,blocked,fired;double since;
  public bool Pressed,Long;
  public void Reset(){down=false;blocked=true;fired=false;Pressed=Long=false;}
  public void Update(bool value,double now){
   Pressed=Long=false;if(!value){down=false;blocked=false;fired=false;return;}
   if(blocked)return;if(!down){down=true;since=now;Pressed=true;}
   if(!fired&&now-since>=3){fired=true;Long=true;}
  }
 }
 readonly Hold keyboard=new Hold(),controller=new Hold();string device="";
 public void Reset(){keyboard.Reset();controller.Reset();device="";}
 // 1 opens; 2 dismisses. Releasing the opening hold never dismisses the menu.
 public int Update(bool f11,bool start,bool allowed,bool open,string identity,double now){
  if(!allowed){Reset();return 0;}
  if(identity!=device){device=identity;controller.Reset();}
  keyboard.Update(f11,now);controller.Update(start,now);
  if(open)return keyboard.Pressed||controller.Pressed?2:0;
  return keyboard.Long||controller.Long?1:0;
 }
}

// Only F11 is intercepted, and only for Station's current owned game session.
// Keep this callback short: no rendering, process discovery or controller polling.
public sealed class SessionMenuKey : IDisposable {
 delegate IntPtr Hook(int code,IntPtr message,IntPtr data);
 readonly Hook callback;readonly Func<bool> allowed;IntPtr handle;bool down,captured;
 public bool Down {get{return handle!=IntPtr.Zero?down:(GetAsyncKeyState(0x7A)&0x8000)!=0;}}
 public bool Installed {get{return handle!=IntPtr.Zero;}}
 public SessionMenuKey(Func<bool> scope){allowed=scope;callback=Read;handle=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);}
 IntPtr Read(int code,IntPtr message,IntPtr data){
  if(code>=0&&Marshal.ReadInt32(data)==0x7A){
   int msg=message.ToInt32();bool release=msg==0x101||msg==0x105;
   if(release){bool consume=captured;down=false;captured=false;if(consume)return new IntPtr(1);}
   else if(msg==0x100||msg==0x104){try{if(allowed()){down=true;captured=true;return new IntPtr(1);}}catch{}down=false;}
  }
  return CallNextHookEx(handle,code,message,data);
 }
 public static bool KeyDown(int key){return (GetAsyncKeyState(key)&0x8000)!=0;}
 public void Dispose(){if(handle!=IntPtr.Zero){UnhookWindowsHookEx(handle);handle=IntPtr.Zero;}down=false;}
 [DllImport("user32.dll",SetLastError=true)]static extern IntPtr SetWindowsHookEx(int type,Hook callback,IntPtr module,uint thread);
 [DllImport("user32.dll")]static extern bool UnhookWindowsHookEx(IntPtr hook);
 [DllImport("user32.dll")]static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
 [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern IntPtr GetModuleHandle(string name);
}

public sealed class SessionMenuWindow : Window {
 readonly Button closeGame,resume;readonly TextBlock hint;bool ready,closing;int selected;
 public event Action CloseGame,ResumeGame;
 public SessionMenuWindow(MainWindow owner,string title){
  Owner=owner;Title="Game menu · Y2K Station";Width=660;Height=365;MinWidth=0;MinHeight=0;
  WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;Topmost=true;
  WindowStartupLocation=WindowStartupLocation.Manual;Background=Wheel.Brush("#0B2035");
  var frame=new Border{Background=Background,BorderBrush=Wheel.Brush("#ABBFCB"),BorderThickness=new Thickness(2),Padding=new Thickness(25)};Content=frame;
  var panel=new StackPanel();frame.Child=panel;
  panel.Children.Add(new TextBlock{Text="Y2K Station",FontSize=27,FontWeight=FontWeights.SemiBold,Foreground=Wheel.Brush("#D3A4FF"),Effect=new DropShadowEffect{Color=Color.FromRgb(167,79,239),BlurRadius=13,ShadowDepth=0,Opacity=.8}});
  panel.Children.Add(new TextBlock{Text=title,FontSize=17,Foreground=Wheel.Brush("#B4CDDF"),TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,8,0,17)});
  closeGame=Make("✕  Close game and return to Y2K Station",()=>{if(ready&&!closing&&CloseGame!=null)CloseGame();});
  resume=Make("△  Resume game",()=>{if(ready&&!closing&&ResumeGame!=null)ResumeGame();});
  panel.Children.Add(closeGame);panel.Children.Add(resume);
  panel.Children.Add(new TextBlock{Text="Unsaved progress will be lost when the game closes.",FontSize=13,Foreground=Wheel.Brush("#B4CDDF"),Margin=new Thickness(0,12,0,0),TextWrapping=TextWrapping.Wrap});
  hint=new TextBlock{Text="Release the held button to choose.",FontSize=13,Foreground=Wheel.Brush("#B4CDDF"),Margin=new Thickness(0,9,0,0),TextWrapping=TextWrapping.Wrap};panel.Children.Add(hint);
  closeGame.GotKeyboardFocus+=delegate{selected=0;Paint();};resume.GotKeyboardFocus+=delegate{selected=1;Paint();};
  PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
   if(e.Key==Key.F11){e.Handled=true;return;}
   if(e.Key==Key.Escape||e.Key==Key.Back){e.Handled=true;if(ready&&!closing&&!e.IsRepeat&&ResumeGame!=null)ResumeGame();}
   else if(e.Key==Key.Up||e.Key==Key.Down){e.Handled=true;if(ready&&!closing&&!e.IsRepeat)Move();}
   else if(e.Key==Key.Enter){e.Handled=true;if(ready&&!closing&&!e.IsRepeat)Choose();}
  };
  SetReady(false);Paint();
 }
 Button Make(string label,Action action){var button=new Button{Content=label,FontSize=17,Padding=new Thickness(15,12,15,12),Margin=new Thickness(0,4,0,4),HorizontalContentAlignment=HorizontalAlignment.Left};button.Click+=delegate{action();};return button;}
 void Paint(){foreach(var button in new[]{closeGame,resume}){bool active=button==(selected==0?closeGame:resume);button.Background=Wheel.Brush(active?"#204765":"#142F46");button.Foreground=Wheel.Brush(active?"#FFF7AB":"#A9C6DF");button.BorderBrush=Wheel.Brush(active?"#FFF3A2":"#7894A8");button.BorderThickness=new Thickness(active?2:1);}}
 public void SetReady(bool value){ready=value;closeGame.IsEnabled=resume.IsEnabled=value&&!closing;if(value)hint.Text="F11 / Start: resume   ·   Enter / ✕: select";}
 public void Move(){if(!ready||closing)return;selected=1-selected;Paint();}
 public void Choose(){if(!ready||closing)return;if(selected==0){if(CloseGame!=null)CloseGame();}else if(ResumeGame!=null)ResumeGame();}
 public void ShowClosing(){closing=true;SetReady(false);hint.Text="Closing game…";}
 public void PositionOver(IntPtr gameWindow){
  var screen=System.Windows.Forms.Screen.FromHandle(gameWindow).Bounds;
  var source=PresentationSource.FromVisual(Owner);var transform=source==null?Matrix.Identity:source.CompositionTarget.TransformFromDevice;
  double w=screen.Width*transform.M11,h=screen.Height*transform.M22;
  bool crt=DisplayScaling.PixelStretch(screen.Width,screen.Height,((MainWindow)Owner).Store.Data.DisplayMode)>1;
  Width=crt?660:Math.Min(660,w*.94);Height=crt?365:Math.Min(365,h*.94);
  Left=screen.Left*transform.M11+(w-Width)/2;Top=screen.Top*transform.M22+(h-Height)/2;
 }
}

public sealed class SessionMenuController : IDisposable {
 readonly MainWindow owner;readonly BackgroundSession session;readonly Stopwatch clock=Stopwatch.StartNew();
 readonly SessionMenuGesture gesture=new SessionMenuGesture();readonly ControllerAutoSwitch profiles=new ControllerAutoSwitch();
 readonly SessionMenuKey keyboard;SessionMenuWindow menu;bool returning,disposed,ready;
 HashSet<string> previous=new HashSet<string>();string lastDevice="";double openedAt;
 public bool Blocking {get{return menu!=null||returning;}}
 public SessionMenuController(MainWindow window,BackgroundSession owned){
  owner=window;session=owned;keyboard=new SessionMenuKey(()=>!disposed&&owner.Running&&!owner.Busy&&!session.Closing&&session.OwnsForeground);
  if(!keyboard.Installed)owner.Loaded+=delegate{owner.Toast("F11 interception is unavailable; the saved controller Start binding is still available.");};
 }
 public void Pulse(){
  if(disposed)return;
  if(session.Closing){if(menu!=null)menu.ShowClosing();return;}
  bool scope=owner.Running&&!owner.Busy&&session.GameAlive&&(session.OwnsForeground||(menu!=null&&Native.ForegroundProcess()==0&&clock.Elapsed.TotalSeconds-openedAt<.35));
  if(!scope){gesture.Reset();previous.Clear();profiles.Reset();if(menu!=null)CloseMenu(false);if(returning){returning=false;session.SetOverlay(false);}return;}
  var pads=Pads.Read(owner.Store.Data.Controller.Deadzone);
  if(profiles.Update(owner.Store.Data,pads,Pads.InventoryReady,DateTime.UtcNow))owner.Save();
  var layout=owner.Store.Data.Controller;var pad=ControllerBindings.Choose(pads,layout);
  bool start=ControllerBindings.Held(pad,layout.Start),f11=keyboard.Down;
  string identity=pad==null?"":pad.Device+"|"+layout.Start;
  if(returning){gesture.Reset();if(!f11&&!start&&!ControllerBindings.Held(pad,layout.Select)&&!ControllerBindings.Held(pad,layout.Back)){returning=false;session.ReturnToGame();}return;}
  int action=gesture.Update(f11,start,true,menu!=null,identity,clock.Elapsed.TotalSeconds);
  if(action==1){Open();previous=pad==null?new HashSet<string>():new HashSet<string>(pad.Held);lastDevice=identity;return;}
  if(action==2){CloseMenu(true);return;}
  if(menu==null)return;
  if(identity!=lastDevice){lastDevice=identity;ready=false;menu.SetReady(false);previous.Clear();}
  bool select=ControllerBindings.Held(pad,layout.Select),back=ControllerBindings.Held(pad,layout.Back);
  if(!ready){if(!f11&&!start&&!select&&!back&&!SessionMenuKey.KeyDown(13)&&!SessionMenuKey.KeyDown(27)){ready=true;menu.SetReady(true);}previous=pad==null?new HashSet<string>():new HashSet<string>(pad.Held);return;}
  var before=new PadState{Held=previous};
  if(back&&!ControllerBindings.Held(before,layout.Back)){CloseMenu(true);return;}
  if(select&&!ControllerBindings.Held(before,layout.Select))menu.Choose();
  else if((ControllerBindings.Held(pad,layout.Up)&&!ControllerBindings.Held(before,layout.Up))||(ControllerBindings.Held(pad,layout.Down)&&!ControllerBindings.Held(before,layout.Down)))menu.Move();
  previous=pad==null?new HashSet<string>():new HashSet<string>(pad.Held);
 }
 void Open(){
  if(menu!=null)return;IntPtr foreground=Native.GetForegroundWindow();ready=false;openedAt=clock.Elapsed.TotalSeconds;
  menu=new SessionMenuWindow(owner,owner.Current.Title);menu.PositionOver(foreground);
  menu.ResumeGame+=()=>CloseMenu(true);
  menu.CloseGame+=()=>{menu.ShowClosing();session.CloseOwnedGame("Game menu requested return to Station.",false);};
  menu.Closed+=delegate{if(menu!=null){menu=null;returning=true;gesture.Reset();}};
  menu.Show();menu.Activate();Native.SetForegroundWindow(new WindowInteropHelper(menu).Handle);session.SetOverlay(true);
  if(owner.Store.Data.Sound)Sounds.Play("select");
 }
 void CloseMenu(bool resume){
  var old=menu;menu=null;if(old!=null){old.Topmost=false;old.Close();}
  gesture.Reset();previous.Clear();ready=false;returning=resume;
  if(!resume)session.SetOverlay(false);
 }
 public void Ended(){CloseMenu(false);returning=false;profiles.Reset();}
 public void Dispose(){if(disposed)return;disposed=true;Ended();keyboard.Dispose();}
}
}
