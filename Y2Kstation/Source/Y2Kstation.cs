using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Y2Kstation {
public class Game {
 public string LibraryKey="",InstallDirectory="",WorkingDirectory="",DiscoveredTarget="",DiscoveredArguments="",DiscoveredDirectory="",ContentStamp="";
 public string Id=Guid.NewGuid().ToString("N"), Title="", Platform="PlayStation 2", Backend="Existing shortcut", Target="", Art="", Origin="";
 public string SteamAppId="",SteamInstallDirectory="",SteamManifest="",SteamLibraryFolder=""; public string SourceId="", GamePath="", LaunchArguments="", SourceExecutable=""; public string CorePath="",RetroDatabase="",RetroLabel=""; public bool CoreOverride; public bool Demo; public CoverChoice Cover; public override string ToString(){return Title;}
}
public class ShortcutInfo {
 public string Target="", Arguments="", Directory="", Icon="";
 public static ShortcutInfo Read(string path) {
  var result=new ShortcutInfo();if(!Path.GetExtension(path).Equals(".lnk",StringComparison.OrdinalIgnoreCase)) {result.Target=path;return result;}
  object shell=null,link=null;
  try {shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));link=shell.GetType().InvokeMember("CreateShortcut",System.Reflection.BindingFlags.InvokeMethod,null,shell,new object[]{path});
   Func<string,string> get=name=>Convert.ToString(link.GetType().InvokeMember(name,System.Reflection.BindingFlags.GetProperty,null,link,null));
   result.Target=get("TargetPath");result.Arguments=get("Arguments");result.Directory=get("WorkingDirectory");result.Icon=get("IconLocation");
  }catch{}finally{if(link!=null&&Marshal.IsComObject(link))Marshal.FinalReleaseComObject(link);if(shell!=null&&Marshal.IsComObject(shell))Marshal.FinalReleaseComObject(shell);}return result;
 }
 public static ShortcutInfo ForGame(Game game){return Path.GetExtension(game.Target).Equals(".lnk",StringComparison.OrdinalIgnoreCase)?Read(game.Target):new ShortcutInfo{Target=game.Target,Arguments=game.LaunchArguments,Directory=String.IsNullOrEmpty(game.WorkingDirectory)?Path.GetDirectoryName(game.Target):game.WorkingDirectory};}
 public static string Identity(string path) {if(!File.Exists(path))return "path:"+Path.GetFullPath(path).ToUpperInvariant();var link=Read(path);if(!String.IsNullOrEmpty(link.Target))return link.Target.ToUpperInvariant()+"\n"+link.Arguments+"\n"+link.Directory.ToUpperInvariant();using(var hash=System.Security.Cryptography.SHA256.Create())using(var input=File.OpenRead(path))return "file:"+Convert.ToBase64String(hash.ComputeHash(input));}
}
public static class ArtFinder {
 public static BitmapSource Decode(string path){using(var stream=File.OpenRead(path)){var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);var frame=decoder.Frames.OrderByDescending(f=>(long)f.PixelWidth*f.PixelHeight).First();frame.Freeze();return frame;}}
}
public class PadLayout {
 public string Device="auto", Up="up", Down="down", Select="b4096", Back="b32768", Start=""; public string DeviceName="", DevicePath="", DeviceGuid=""; public int Deadzone=45;
}
public class Library {
 public List<LibraryFolder> Libraries=new List<LibraryFolder>();public bool LibraryFoldersMigrated;
 public int Version=1; public string StorageRoot="";
 public List<Game> Games=new List<Game>();
 public List<string> SteamFolders=new List<string>(); public List<VolumeProfile> VolumeProfiles=new List<VolumeProfile>(); public bool EmulatorVolume=true; public List<string> Folders=new List<string>(); public List<EmulatorSource> Sources=new List<EmulatorSource>(); public List<string> Excluded=new List<string>();
 public string Selected=""; public string DisplayMode="auto";
 public bool Sound=true; public LaunchPreferences Launch=new LaunchPreferences();
 public PadLayout Controller=new PadLayout(); public List<ControllerProfile> ControllerProfiles=new List<ControllerProfile>(); public string ControllerProfileId="";
}
public class Store {
 public List<LibraryAmbiguity> PendingChoices=new List<LibraryAmbiguity>();
 public string Root; public Library Data; public string Warning=""; public int RemovedShortcuts;
 public static JavaScriptSerializer Json=new JavaScriptSerializer { MaxJsonLength=8*1024*1024 };
 public Store(string root) {
  Root=root; Directory.CreateDirectory(root);
  foreach(string d in new[]{"Games","Artwork","Covers","Controller","Inbox"}) Directory.CreateDirectory(Path.Combine(root,d));
  string p=Path.Combine(root,"library.json");
  if(File.Exists(p)) { try { Data=Read(p); } catch { try { Data=Read(p+".bak"); Warning="Recovered your library from its backup."; } catch { File.Copy(p,p+".damaged-"+DateTime.Now.ToString("yyyyMMddHHmmss"),true); Warning="Your unreadable library was preserved. A fresh library is open."; } } }
  if(Data==null) Data=new Library(); PortableStorage.Relocate(Data,Root);LocalLibraries.Migrate(Data,Root); foreach(var game in Data.Games)FillArtwork(game); if(!Data.Folders.Contains(Path.Combine(Root,"Inbox")))Data.Folders.Insert(0,Path.Combine(Root,"Inbox"));
 }
 public static Library Read(string path) { var l=Json.Deserialize<Library>(File.ReadAllText(path)); if(l==null||l.Version!=1||l.Games==null||l.Folders==null) throw new Exception("Unsupported library"); if(l.Libraries==null)l.Libraries=new List<LibraryFolder>();if(l.SteamFolders==null)l.SteamFolders=new List<string>();if(l.VolumeProfiles==null)l.VolumeProfiles=new List<VolumeProfile>();if(l.Launch==null)l.Launch=new LaunchPreferences();if(l.Controller==null)l.Controller=new PadLayout();if(l.ControllerProfiles==null)l.ControllerProfiles=new List<ControllerProfile>();if(l.Sources==null)l.Sources=new List<EmulatorSource>();if(l.Excluded==null)l.Excluded=new List<string>(); l.Games=l.Games.Where(g=>g!=null&&!String.IsNullOrWhiteSpace(g.Id)&&g.Title!=null).GroupBy(g=>g.Id).Select(g=>g.First()).ToList(); foreach(var game in l.Games)Covers.Migrate(game); return l; }
 public void Save() { Data.Games=LibraryOrder.Games(Data); string p=Path.Combine(Root,"library.json"),tmp=p+"."+Guid.NewGuid().ToString("N")+".tmp"; File.WriteAllText(tmp,Json.Serialize(Data),Encoding.UTF8); if(File.Exists(p)) File.Replace(tmp,p,p+".bak"); else File.Move(tmp,p); }
 public const string LaunchFilter="Games and launch entries|*.lnk;*.exe;*.bat;*.cmd;*.xex|Xbox 360 games (*.xex)|*.xex";
 public static bool Supported(string p) { return new[]{".lnk",".exe",".bat",".cmd",".xex"}.Contains(Path.GetExtension(p).ToLowerInvariant()); }
 public static bool Xex(string path){return String.Equals(Path.GetExtension(path),".xex",StringComparison.OrdinalIgnoreCase);}
 public static bool Xbox360Target(string path){
  if(Xex(path))return true;
  var link=ShortcutInfo.Read(path);if(Xex(link.Target))return true;
  foreach(System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(link.Arguments??"","\"([^\"]+)\"|(\\S+)")){
   string value=m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value;
   if(Xex(value))return true;
  }
  return false;
 }
 public Game Import(string p,string platform) {
  p=Path.GetFullPath(p); if(!File.Exists(p)||!Supported(p)) throw new Exception("Choose a shortcut (.lnk), Xbox 360 game (.xex), application (.exe), or launch script (.bat/.cmd).");
  string identity=ShortcutInfo.Identity(p);
  Game old=Data.Games.FirstOrDefault(entry=>String.IsNullOrEmpty(entry.SourceId)&&(String.Equals(entry.Origin,p,StringComparison.OrdinalIgnoreCase)||String.Equals(entry.Target,p,StringComparison.OrdinalIgnoreCase)||(File.Exists(entry.Target)&&ShortcutInfo.Identity(entry.Target)==identity))); if(old!=null){if(LibraryReconcile.ManagedShortcut(this,old.Target)&&!File.Exists(old.Target)&&Path.GetExtension(p).Equals(".lnk",StringComparison.OrdinalIgnoreCase))File.Copy(p,old.Target);FillArtwork(old);return old;}
  var g=new Game { Title=Path.GetFileNameWithoutExtension(p), Platform=platform, Origin=p,Target=p,Backend=platform=="Xbox 360"?"":"Existing shortcut" };
  // Copy only shortcuts. Applications/scripts retain their original working directory and dependencies.
  string managed=Path.GetFullPath(Path.Combine(Root,"Games"))+Path.DirectorySeparatorChar;
  if(Path.GetExtension(p).Equals(".lnk",StringComparison.OrdinalIgnoreCase)&&!p.StartsWith(managed,StringComparison.OrdinalIgnoreCase)) { g.Target=Path.Combine(Root,"Games",g.Id+".lnk"); File.Copy(p,g.Target); }
  FillArtwork(g);
  Data.Games.Add(g); return g;
 }
 public string CopyArt(string p,string id) {var image=ArtFinder.Decode(p);string target=Path.Combine(Root,"Artwork",id+"-"+Guid.NewGuid().ToString("N")+".png");var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using(var stream=File.Create(target))encoder.Save(stream);return target;}
 public void FillArtwork(Game g){try{Covers.Refresh(this,g);}catch(Exception e){Warning="Artwork could not be refreshed: "+e.Message;}}
 public int Scan(out string errors) { int n=0; var failures=new List<string>(); foreach(string f in Data.Folders.Where(f=>!Data.LibraryFoldersMigrated||LocalLibraries.Same(f,Path.Combine(Root,"Inbox"))||LocalLibraries.Same(f,Path.Combine(Root,"Games"))).Concat(new[]{Path.Combine(Root,"Games")}).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()) { if(!Directory.Exists(f)){failures.Add("Folder unavailable: "+f);continue;} try { foreach(string p in Directory.GetFiles(f,"*",SearchOption.TopDirectoryOnly).Where(Supported).OrderBy(path=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileNameWithoutExtension(path),"^[a-fA-F0-9]{32}$")?1:0)) { if(Data.Excluded.Contains("manual:"+ShortcutInfo.Identity(p)))continue;int before=Data.Games.Count; Game g=Import(p,Detect(p)); n+=Data.Games.Count-before; if(Path.GetExtension(p).Equals(".lnk",StringComparison.OrdinalIgnoreCase)&&File.Exists(g.Target)&&!String.Equals(p,g.Target,StringComparison.OrdinalIgnoreCase))File.Copy(p,g.Target,true); } }catch(Exception e){failures.Add(e.Message);} } var local=LocalLibraries.Scan(this,System.Threading.CancellationToken.None);n+=local.Added;failures.AddRange(local.Errors);PendingChoices=local.Choices;n+=GameSources.Scan(this,failures);n+=SteamLibrary.Scan(this,failures);RemovedShortcuts=LibraryReconcile.Run(this,failures);foreach(var entry in Data.Games)FillArtwork(entry); Save();errors=String.Join("\n",failures);return n; }
 public static string Detect(string p) { if(Xbox360Target(p))return "Xbox 360"; var link=ShortcutInfo.Read(p);string emulator=LaunchOptions.Emulator(link.Target);if(emulator=="Dolphin")return "GameCube";if(emulator=="RPCS3")return "PlayStation 3";if(emulator=="PCSX2")return "PlayStation 2";if(emulator=="DuckStation")return "PlayStation";if(GameSources.IsRmg(emulator))return "Nintendo 64";if(emulator=="xemu")return "Xbox";if(emulator=="RetroArch")return "Other";p=(p+" "+link.Target+" "+link.Arguments).ToLowerInvariant(); if(p.Contains("gamecube"))return "GameCube";if(p.Contains("wii"))return "Wii";if(p.Contains("n64")||p.Contains("nintendo 64")||p.Contains("rmg"))return "Nintendo 64";if(p.Contains("duckstation")||p.Contains("ps1"))return "PlayStation";if(p.Contains("xemu")||p.Contains("xbox"))return "Xbox";if(p.Contains("pcsx2")||p.Contains("ps2"))return "PlayStation 2";return "PC"; }
}
public class PadState { public string Device,Name,Path="",Guid="",Serial="",AdapterKey=""; public int AdapterPort,AdapterPorts,AdapterSlot; public bool Standard; public HashSet<string> Held=new HashSet<string>(); public Dictionary<string,short> Axes=new Dictionary<string,short>(); public override string ToString(){return Name+(AdapterPorts>1?" · Port "+AdapterPort+" of "+AdapterPorts:"");} }
public static class Pads {
 [StructLayout(LayoutKind.Sequential)] struct XGame {public ushort Buttons;public byte LT,RT;public short LX,LY,RX,RY;}
 [StructLayout(LayoutKind.Sequential)] struct XState {public uint Packet;public XGame Game;}
 [DllImport("xinput1_4.dll")] static extern uint XInputGetState(uint i,out XState s);
 public static List<PadState> Read(int deadzone=45) {
  var list=SdlPads.Read(deadzone);list.AddRange(GameCubePads.Read(deadzone));
  for(uint i=0;i<4;i++) { XState s;try{if(XInputGetState(i,out s)!=0)continue;}catch{break;} var p=new PadState{Device="xinput:"+i,Name="XInput controller "+(i+1)+" (compatibility)"}; for(int b=1;b<=32768;b*=2)if((s.Game.Buttons&b)!=0)p.Held.Add("b"+b); if((s.Game.Buttons&1)!=0||s.Game.LY>15000)p.Held.Add("up"); if((s.Game.Buttons&2)!=0||s.Game.LY< -15000)p.Held.Add("down");list.Add(p); }
  // SDL already provides raw USB joystick adapters. Do not also poll WinMM:
  // joyGetPosEx's legacy DirectInput hotplug path can corrupt the native heap
  // when an adapter disappears (and cannot be recovered with a managed catch).
  return list;
 }
 public static bool InventoryReady {get{return SdlPads.InventoryReady&&GameCubePads.InventoryReady;}} public static bool Valid(PadLayout p) {return ControllerBindings.Valid(p);}

}
public static class Sounds {
 [DllImport("winmm.dll",CharSet=CharSet.Unicode)] static extern bool PlaySound(string file,IntPtr h,uint flags);
 public static string Root; public static bool Suppressed; public static void Stop(){PlaySound(null,IntPtr.Zero,0);}
 public static void Init(string root){Root=root;Directory.CreateDirectory(root);TraySound.Ensure(root);MenuSounds.Ensure(root);}
 public static void Play(string s){if(!Suppressed&&Root!=null)PlaySound(Path.Combine(Root,s=="step"?TraySound.FileName:s=="select"?MenuSounds.SelectFile:s=="back"?MenuSounds.BackFile:s+".wav"),IntPtr.Zero,0x20003);}
}
public static class Launcher {
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct SHELL {public int Size;public uint Mask;public IntPtr Window;[MarshalAs(UnmanagedType.LPWStr)]public string Verb,File,Parameters,Directory;public int Show;public IntPtr Instance,IDList;[MarshalAs(UnmanagedType.LPWStr)]public string Class;public IntPtr Key;public uint Hotkey;public IntPtr Icon,Process;}
 [DllImport("shell32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool ShellExecuteEx(ref SHELL s);
 [DllImport("kernel32.dll")]public static extern uint WaitForSingleObject(IntPtr h,uint t);
 [DllImport("kernel32.dll")]public static extern bool CloseHandle(IntPtr h);
 [DllImport("kernel32.dll")]public static extern bool GetExitCodeProcess(IntPtr h,out uint code);
 public static IntPtr Start(string path,IntPtr owner,string arguments=null,string workingDirectory=null){if(!File.Exists(path))throw new Exception("The launch target is missing. Open Library → Edit selected game to repair it.");var s=new SHELL{Size=Marshal.SizeOf(typeof(SHELL)),Mask=0x40|0x100,Window=owner,Verb="open",File=path,Parameters=arguments,Directory=String.IsNullOrEmpty(workingDirectory)?Path.GetDirectoryName(path):workingDirectory,Show=1};if(!ShellExecuteEx(ref s))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());return s.Process;}
}
public class MainWindow:Window {
 readonly ControllerAutoSwitch controllerAutoSwitch=new ControllerAutoSwitch();
 public Store Store; public LaunchHealth Health;Game launchedGame; public List<Game> Games;public int Index;public bool Confirm,Running,Busy,Full;public string Notice="",PadName="KEYBOARD + MOUSE";public Wheel Surface;
 DockPanel root;Menu menu;DispatcherTimer tick;DateTime lastStep=DateTime.MinValue,noticeUntil;HashSet<string> previous=new HashSet<string>();int heldDir;DateTime repeatAt;IntPtr gameProcess;bool wasActive,closeReady;DateTime launched;BackgroundSession session;SessionMenuController gameMenu;DisplayWatcher display;SteamLaunchWatch steamWatch;NativeVolume volume;string activeDevice="";
 public Game Current {get{return Games!=null&&Index>=0&&Index<Games.Count?Games[Index]:null;}}
 public MainWindow(Store store,bool test){Store=store;Health=new LaunchHealth(store);Title="Y2Kstation · Alpha 0.1.51";Width=1280;Height=780;MinWidth=800;MinHeight=530;WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=Brushes.Black;BuildMenu();Reload();Surface=new Wheel(this);var view=new Viewbox{Stretch=Stretch.Uniform,Child=Surface};var viewport=new Grid();viewport.Children.Add(view);viewport.SizeChanged+=delegate(object sender,SizeChangedEventArgs e){Surface.FitViewport(e.NewSize);};root.Children.Add(viewport);Content=root;PreviewKeyDown+=KeyDownHandler;Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(!closeReady&&session!=null&&session.GameAlive){e.Cancel=true;session.CloseOwnedGame("Station exit requested; closing owned game.");Hide();}};Closed+=delegate{if(tick!=null)tick.Stop();if(gameMenu!=null)gameMenu.Dispose();if(volume!=null)volume.Dispose();GameCubePads.Close();SdlPads.Close();if(session!=null)session.Dispose();if(gameProcess!=IntPtr.Zero)Launcher.CloseHandle(gameProcess);Save();};if(!test){new AuxActivation(this,delegate{if(session!=null&&session.GameAlive&&!session.Closing){if(gameMenu!=null)gameMenu.Ended();session.ReturnToGame();}else{ActivateFromCable();}});display=new DisplayWatcher(this,root);session=new BackgroundSession(Store.Root);volume=new NativeVolume(this,session);session.Expired+=delegate{closeReady=true;Close();};session.GameClosed+=delegate{FinishLaunch(true,true);};gameMenu=new SessionMenuController(this,session);Sounds.Init(Path.Combine(Store.Root,"Sounds"));Fullscreen(StartupFullscreen(Environment.GetCommandLineArgs()));tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(16)};tick.Tick+=Tick;tick.Start();} }
 // Desktop launches are windowed. AUX and explicit fullscreen are opt-in.
 public static bool StartupFullscreen(string[] args){return !args.Contains("--windowed")&&(args.Contains("--fullscreen")||AuxActivation.ReadSourceWindow(args)!=IntPtr.Zero);}
 public void ActivateFromCable(){Show();Fullscreen(true);Activate();}
 void BuildMenu(){root=new DockPanel();menu=new Menu{Background=Wheel.Brush("#C2CCD4"),Foreground=Brushes.Black};DockPanel.SetDock(menu,Dock.Top);root.Children.Add(menu);AddMenu("File",new[]{"Exit"},new Action[]{()=>Close()});AddMenu("Library",new[]{"Add Game…","Add RetroArch Game…","Add Library…","Game Sources…","Edit selected game…","Remove selected game","Rescan Library","Cover Art…","Open library folder"},new Action[]{AddGame,()=>{Back();Busy=true;try{RetroArchWindows.AddGame(this);}finally{Busy=false;}},AddLibrary,OpenSources,Edit,Remove,Rescan,OpenCoverArt,()=>Process.Start("explorer.exe",Store.Root)});AddMenu("Controller",new[]{"Controller settings…","Import Controller Config…","Export Controller Config…","Use XInput defaults"},new Action[]{MapController,ImportController,ExportController,()=>{Store.Data.Controller=new PadLayout();Store.Data.ControllerProfileId="";Save();Toast("XInput defaults restored: A selects; Y randomizes or cancels.");}});AddMenu("View",new[]{"Fullscreen    F11","Menu sounds On / Off"},new Action[]{()=>Fullscreen(!Full),()=>{Store.Data.Sound=!Store.Data.Sound;Save();Toast(Store.Data.Sound?"Menu sounds on":"Menu sounds off");}});AddDisplayMenu();AddMenu("Settings",new[]{"Emulator volume…","Launch settings…"},new Action[]{()=>{Back();Busy=true;try{new VolumeWindow(this).ShowDialog();}finally{Busy=false;}},()=>{Back();Busy=true;try{new LaunchSettingsWindow(this).ShowDialog();}finally{Busy=false;previous.Clear();}}});AddMenu("Help",new[]{"Controls & alpha notes"},new Action[]{Help});}
 void AddMenu(string title,string[] labels,Action[] actions){var parent=new MenuItem{Header=title};for(int i=0;i<labels.Length;i++){Action action=actions[i];var item=new MenuItem{Header=labels[i]};item.Click+=delegate{try{action();}catch(Exception e){Message(e.Message);}};parent.Items.Add(item);}menu.Items.Add(parent);}
 void AddDisplayMenu(){
  var choices=new MenuItem{Header="CRT picture shape"};((MenuItem)menu.Items[3]).Items.Add(choices);
  string[] labels={"Automatic (4:3 CRT)","Widescreen CRT (16:9)","Normal display (no CRT correction)"},values={"auto","crt-wide","standard"};
  for(int i=0;i<values.Length;i++){string value=values[i];var item=new MenuItem{Header=labels[i],IsCheckable=true};
   item.Click+=delegate{Store.Data.DisplayMode=value;Save();if(display!=null)display.Refresh();};
   choices.SubmenuOpened+=delegate{item.IsChecked=(Store.Data.DisplayMode??"auto")==value;};choices.Items.Add(item);
  }
 }
 public void Reload(){Reload(true);}
 void Reload(bool resetMotion){if(Health!=null)Health.Clear();Games=LibraryOrder.Games(Store.Data);Index=Math.Max(0,Games.FindIndex(g=>g.Id==Store.Data.Selected));Confirm=false;if(Surface!=null&&resetMotion)Surface.ResetMotion();}
 public void Save(){try{if(Games!=null&&Games.Count>0&&!Current.Demo)Store.Data.Selected=Current.Id;Store.Save();}catch(Exception e){Notice="Could not save: "+e.Message;noticeUntil=DateTime.Now.AddSeconds(15);}}
 public void Fullscreen(bool value){Full=value;bool crt=display!=null&&display.Corrected;MinWidth=value||crt?0:360;MinHeight=value||crt?0:240;WindowState=WindowState.Normal;WindowStyle=value?WindowStyle.None:WindowStyle.SingleBorderWindow;ResizeMode=value?ResizeMode.NoResize:ResizeMode.CanResize;menu.Visibility=value?Visibility.Collapsed:Visibility.Visible;if(value||crt)WindowState=WindowState.Maximized;}
 public void Toast(string s){Notice=s;noticeUntil=DateTime.Now.AddSeconds(6);if(Surface!=null)Surface.InvalidateVisual();}
 public void Message(string s){Busy=true;try{MessageBox.Show(this,s,"Y2Kstation",MessageBoxButton.OK,MessageBoxImage.Information);}finally{Busy=false;previous.Clear();}}
 public void Help(){Message("Y2Kstation Alpha 0.1.51\n\n↑ / ↓ or mouse wheel: cycle games\nEnter or click centered media: confirm\nEnter / ✕ Launch: launch\nBackspace / △: random on the wheel; cancel in the launch menu\nClick △ RANDOM: highlight a different random game without launching\nF11: fullscreen / windowed\nDuring a game: hold F11 or mapped Start for 3 seconds for the game menu\nTap F11 / Start again to resume\nEscape: cancel, or leave fullscreen\nCtrl+O: add a game or shortcut · F2: edit game\n\nController: XInput A selects; Y randomizes on the wheel or cancels a menu. Controller settings supports devices, profiles and individual controls. Fixed PS-style symbols remain on screen.\n\nAdd an existing working game shortcut. No ROMs or emulators are included. Library → Game Sources finds emulator folders or lets you add several folders per emulator. Add Game Shortcut remains available for manual entries.\n\nLibrary → Cover Art offers automatic emulator lookup, manual emulator artwork, and your own Y2Kstation Covers folder. Each game keeps its own source. Rescan refreshes saved sources. Some emulator formats require a manual image or game ID.\n\nSwitching away from both Station and its game mutes and pauses the game. Returning to either resets the timer. After five continuous minutes away, both close. Save your progress before leaving; online games may disconnect while paused. Background control requires Windows 11 and a new emulator process launched by Station. Pre-existing/shared emulator processes are left alone.");}
 public void Move(int direction,bool force=false){if(session!=null&&!IsActive)return;if(Busy||Confirm||Running||Games.Count<2)return;if(!force&&(DateTime.Now-lastStep).TotalMilliseconds<185)return;lastStep=DateTime.Now;Index=(Index+direction+Games.Count)%Games.Count;Surface.BeginMotion(direction);if(Store.Data.Sound)Sounds.Play("step");Save();}
 public void Select(){if(session!=null&&!IsActive)return;if(Busy)return;if(Running){if(session!=null)session.ReturnToGame();return;}if(Current==null)return;if(!Confirm){Confirm=true;if(Store.Data.Sound)Sounds.Play("select");Surface.InvalidateVisual();return;}Launch();}
 readonly Random randomGame=new Random();
 bool MenuOpen {get{return menu.Items.OfType<MenuItem>().Any(item=>item.IsSubmenuOpen);}}
 public void RandomGame(){
  if(Busy||Confirm||Running||MenuOpen||Games.Count<2||(session!=null&&!IsActive))return;
  int next=randomGame.Next(Games.Count-1);if(next>=Index)next++;
  int distance=next-Index;if(distance>Games.Count/2)distance-=Games.Count;else if(distance<-Games.Count/2)distance+=Games.Count;
  Index=next;Surface.BeginMotion(distance);if(Store.Data.Sound)Sounds.Play("step");Save();
 }
 // One fresh press has one meaning. Programmatic Back() remains cancel-only.
 public void BackOrRandom(bool repeat=false){if(repeat||Busy||Running)return;if(MenuOpen){foreach(var item in menu.Items.OfType<MenuItem>())item.IsSubmenuOpen=false;return;}if(Confirm)Back();else RandomGame();}
 public void Back(){if(Confirm){Confirm=false;if(Store.Data.Sound)Sounds.Play("back");Surface.InvalidateVisual();}}
 public void Launch(){if(Current==null){Back();return;}Confirm=false;Health.Clear(Current);GameCubePads.SetEnabled(false);try{if(SteamLibrary.Is(Current)){if(volume!=null)volume.Prepare(Current);steamWatch=new SteamLaunchWatch(Current);SteamLibrary.Launch(Current);launchedGame=Current;Running=true;launched=DateTime.Now;Save();Surface.InvalidateVisual();return;}XemuLibrary.Validate(Store,Current);RetroArchLibrary.Prepare(Store,Current);if(!String.IsNullOrEmpty(Current.GamePath)&&!((!String.IsNullOrEmpty(Current.CorePath)||Current.Backend=="RetroArch")?RetroArchLibrary.ContentExists(Current.GamePath):File.Exists(Current.GamePath)))throw new Exception("The game file is missing: "+Current.GamePath);var command=LaunchOptions.Prepare(Current,Store.Data.Launch);if(volume!=null)volume.Prepare(Current);var launchMonitor=Store.Data.Launch.Fullscreen?LaunchMonitor.Capture(new System.Windows.Interop.WindowInteropHelper(this).Handle):null;long launchStarted=DateTime.UtcNow.ToFileTimeUtc();gameProcess=Launcher.Start(command.Target,new System.Windows.Interop.WindowInteropHelper(this).Handle,command.Arguments,command.Directory);launchedGame=Current;Running=true;if(session!=null){try{session.Attach(gameProcess,launchStarted,launchMonitor);}catch(Exception trackingError){if(gameProcess==IntPtr.Zero)Running=false;Toast("Game launched, but background control is unavailable: "+trackingError.Message);}}launched=DateTime.Now;if(Store.Data.Sound)Sounds.Play("select");Save();}catch(Exception e){steamWatch=null;Health.Failed(Current,e.Message);Message("Couldn't launch "+Current.Title+".\n\n"+e.Message);}Surface.InvalidateVisual();}
 void FinishLaunch(bool focus,bool intentional=false){steamWatch=null;if(gameMenu!=null)gameMenu.Ended();Running=false;if(session!=null)session.ReleaseGame();uint exitCode=0;bool failed=!intentional&&gameProcess!=IntPtr.Zero&&Launcher.WaitForSingleObject(gameProcess,0)==0&&Launcher.GetExitCodeProcess(gameProcess,out exitCode)&&exitCode!=0;if(failed&&launchedGame!=null)Health.Failed(launchedGame,"Emulator exited with error "+exitCode+".");if(gameProcess!=IntPtr.Zero){Launcher.CloseHandle(gameProcess);gameProcess=IntPtr.Zero;}if(focus){WindowState=Full?WindowState.Maximized:WindowState.Normal;Activate();}Toast(failed?"Emulator exited with error "+exitCode+".":"Ready when you are.");}
 void KeyDownHandler(object sender,KeyEventArgs e){if(Busy)return;if(e.Key==Key.F11){if(!Running&&!e.IsRepeat)Fullscreen(!Full);e.Handled=true;return;}if(e.Key==Key.Escape){if(Confirm)Back();else if(Full)Fullscreen(false);e.Handled=true;return;}if((Keyboard.Modifiers&ModifierKeys.Control)!=0&&e.Key==Key.O){AddGame();e.Handled=true;return;}if(e.Key==Key.F2){Edit();e.Handled=true;return;}if(Running){if(e.Key==Key.Enter&&!e.IsRepeat){Select();e.Handled=true;}return;}if(e.Key==Key.Up||e.Key==Key.Down){Move(e.Key==Key.Up?-1:1);e.Handled=true;}else if(e.Key==Key.Enter){if(!e.IsRepeat)Select();e.Handled=true;}else if(e.Key==Key.Back){BackOrRandom(e.IsRepeat);e.Handled=true;}}
 void Tick(object sender,EventArgs e){GameCubePads.SetEnabled(!Running&&GameCubePads.Foreground);if(steamWatch!=null){IntPtr found=steamWatch.Find();if(found!=IntPtr.Zero){gameProcess=found;try{session.Attach(found,steamWatch.Earliest,null);}catch(Exception error){Toast("Game control unavailable: "+error.Message);}steamWatch=null;}else if(steamWatch.Expired){steamWatch=null;Running=false;Toast("Steam launch handed off. No new game window was found to control.");}}if(session!=null){session.Pulse();if(gameMenu!=null)gameMenu.Pulse();if(session.Closing||(gameMenu!=null&&gameMenu.Blocking)){wasActive=false;heldDir=0;previous.Clear();return;}if(session.Background){wasActive=false;heldDir=0;return;}if(session.Warning!=""){Toast(session.Warning);session.Warning="";}}Surface.Animate();if(!Running&&Current!=null&&Health.Refresh(Current))Surface.InvalidateVisual();if(Notice!=""&&DateTime.Now>noticeUntil){Notice="";Surface.InvalidateVisual();}if(Running&&gameProcess!=IntPtr.Zero&&Launcher.WaitForSingleObject(gameProcess,0)==0&&(session==null||!session.GameAlive)&&(DateTime.Now-launched).TotalSeconds>1){FinishLaunch(false);}bool active=IsActive&&!Busy;if(!active){wasActive=false;return;}var layout=Store.Data.Controller;var pads=Pads.Read(layout.Deadzone);if(controllerAutoSwitch.Update(Store.Data,pads,Pads.InventoryReady,DateTime.UtcNow)){layout=Store.Data.Controller;wasActive=false;heldDir=0;previous.Clear();Save();Toast("Controller profile: "+Store.Data.ControllerProfiles.First(p=>p.Id==Store.Data.ControllerProfileId).Name);pads=Pads.Read(layout.Deadzone);}var pad=ControllerBindings.Choose(pads,layout);if(layout.Device=="auto"&&GameCubePads.IsPad(pad))layout=GameCubePads.Layout(pad);if(pad==null){if(PadName!="KEYBOARD + MOUSE"){PadName="KEYBOARD + MOUSE";Surface.InvalidateVisual();}previous.Clear();heldDir=0;wasActive=false;return;}if(PadName!=pad.Name.ToUpperInvariant()){PadName=pad.Name.ToUpperInvariant();Surface.InvalidateVisual();}if(!wasActive||activeDevice!=pad.Device){previous=new HashSet<string>(pad.Held);wasActive=true;activeDevice=pad.Device;return;}bool sel=ControllerBindings.Held(pad,layout.Select),back=ControllerBindings.Held(pad,layout.Back);if(sel&&!ControllerBindings.Held(new PadState{Held=previous},layout.Select))Select();else if(back&&!ControllerBindings.Held(new PadState{Held=previous},layout.Back))BackOrRandom();int dir=ControllerBindings.Held(pad,layout.Up)?-1:ControllerBindings.Held(pad,layout.Down)?1:0;if(dir!=0){if(dir!=heldDir){Move(dir);repeatAt=DateTime.Now.AddMilliseconds(410);}else if(DateTime.Now>=repeatAt){Move(dir);repeatAt=DateTime.Now.AddMilliseconds(210);}}heldDir=dir;previous=new HashSet<string>(pad.Held);}
 public void AddGame(){Back();Busy=true;try{var p=new OpenFileDialog{DereferenceLinks=false,Title="Add a game or shortcut",Filter=Store.LaunchFilter,Multiselect=true};if(p.ShowDialog(this)!=true)return;foreach(string f in p.FileNames){Store.Data.Excluded.Remove("manual:"+ShortcutInfo.Identity(f));Game g=Store.Import(f,Store.Detect(f));Store.Data.Selected=g.Id;}SaveNew();if(p.FileNames.Length==1)Edit();else Toast("Added "+p.FileNames.Length+" entries. F2 edits the centered game.");}catch(Exception e){Message(e.Message);}finally{Busy=false;}}
 void SaveNew(){Store.Save();Reload();}
 public void AddFolder(){Back();Busy=true;try{string selected=FolderPicker.Show(this,"Choose a folder of game shortcuts",Path.Combine(Store.Root,"Games"));if(selected==null)return;if(!Store.Data.Folders.Contains(selected))Store.Data.Folders.Add(selected);string errors;int n=Store.Scan(out errors);Reload();Message("Added "+n+" new entries.\nExisting titles, platforms and artwork are preserved.\n"+errors);}finally{Busy=false;}}
 public void AddLibrary(){Back();Busy=true;try{new AddLibraryWindow(this).ShowDialog();}finally{Busy=false;}}
 public void Rescan(){Back();Busy=true;try{ScanProgressWindow.Scan(this);}finally{Busy=false;}}
 public void Remove(){if(Current==null)return;Busy=true;try{if(MessageBox.Show(this,"Remove “"+Current.Title+"” from this library?\nOnly this Y2Kstation entry is removed. Game files stay where they are. Rescans will keep this entry removed.","Remove game",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes)RemoveCurrent();}catch(Exception e){Message("Could not remove game: "+e.Message);}finally{Busy=false;}}
 void RemoveCurrent(){
  var removed=Current;if(removed==null)return;
  // Choose the visible neighbor before changing the list, including wraparound.
  var next=Games.Count>1?Games[(Index+Games.Count-1)%Games.Count]:null;
  string key=GameSources.EntryKey(removed),selected=Store.Data.Selected;
  var before=new List<Game>(Store.Data.Games);bool excluded=Store.Data.Excluded.Contains(key);
  try{
   if(!excluded)Store.Data.Excluded.Add(key);
   Store.Data.Games.Remove(removed);Store.Data.Selected=next==null?"":next.Id;
   Store.Save();
  }catch{Store.Data.Games=before;Store.Data.Selected=selected;if(!excluded)Store.Data.Excluded.Remove(key);throw;}
  Reload(next==null);
  if(next!=null){Surface.BeginRemovalMotion(before.Count);if(Store.Data.Sound)Sounds.Play("step");}
 }
 public void Edit(){if(Current==null)return;Busy=true;try{var editor=new GameEditor(this,Current);if(editor.ShowDialog()==true){SaveNew();Surface.ClearArt();}}finally{Busy=false;}}
 public void OpenSources(){Back();Busy=true;try{new GameSourcesWindow(this).ShowDialog();}finally{Busy=false;previous.Clear();}}
 public void OpenCoverArt(){Back();Busy=true;try{new CoverArtWindow(this).ShowDialog();Surface.ClearArt();}finally{Busy=false;previous.Clear();}}
 void MapController(){Busy=true;try{new MappingWindow(this).ShowDialog();Save();}finally{Busy=false;previous.Clear();wasActive=false;controllerAutoSwitch.Reset();}}
 void ImportController(){MapController();}
 void ExportController(){Busy=true;try{var d=new SaveFileDialog{Title="Export launcher controller layout",Filter="Y2Kstation layout|*.json",FileName="Y2Kstation-controller.json"};if(d.ShowDialog(this)==true)File.WriteAllText(d.FileName,Store.Json.Serialize(Store.Data.Controller));}finally{Busy=false;}}
}
public class GameEditor:Window {
 public GameEditor(MainWindow owner,Game game){Owner=owner;Title="Game details · Y2Kstation";Width=580;Height=game.Backend=="RetroArch"?780:625;MaxHeight=SystemParameters.WorkArea.Height;ResizeMode=ResizeMode.NoResize;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Wheel.Brush("#D5DCE1");var panel=new StackPanel{Margin=new Thickness(26)};Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  Action<string> label=s=>panel.Children.Add(new TextBlock{Text=s,Margin=new Thickness(0,12,0,5),FontWeight=FontWeights.SemiBold});
  label("Game title");var title=new TextBox{Text=game.Title,FontSize=17,Padding=new Thickness(7)};panel.Children.Add(title);
  label("Platform • controls the physical media shape");var platforms=new ComboBox{ItemsSource=GameSources.Platforms,IsEditable=true,Text=game.Platform,Padding=new Thickness(7)};panel.Children.Add(platforms);
  label("Emulator / launcher label");var backend=new TextBox{Text=game.Backend,Padding=new Thickness(7)};panel.Children.Add(backend);
  label("Existing launch target");var target=new TextBox{Text=game.Target,Padding=new Thickness(7)};panel.Children.Add(target);
  var browse=new Button{Content="Browse launch target…",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,5,0,0),Padding=new Thickness(10,4,10,4)};browse.Click+=delegate{var d=new OpenFileDialog{DereferenceLinks=false,Filter=Store.LaunchFilter};if(d.ShowDialog(this)==true){target.Text=d.FileName;if(Store.Xbox360Target(d.FileName))platforms.SelectedItem="Xbox 360";}};panel.Children.Add(browse);if(SteamLibrary.Is(game)){target.IsReadOnly=true;browse.IsEnabled=false;}
  TextBox arguments=null,working=null;
  if(!SteamLibrary.Is(game)&&!Path.GetExtension(game.Target).Equals(".lnk",StringComparison.OrdinalIgnoreCase)&&game.Backend!="RetroArch"){
   label("Launch arguments (optional)");arguments=new TextBox{Text=game.LaunchArguments,Padding=new Thickness(7)};panel.Children.Add(arguments);
   label("Working folder (optional)");working=new TextBox{Text=game.WorkingDirectory,Padding=new Thickness(7)};panel.Children.Add(working);
  }
  label("Cover art");panel.Children.Add(new TextBlock{Text="Use Library → Cover Art to choose an artwork source for this game.",TextWrapping=TextWrapping.Wrap});
  TextBox retroCore=null;CheckBox retroOverride=null;
  var retroSource=owner.Store.Data.Sources.FirstOrDefault(s=>s.Id==game.SourceId&&s.Emulator=="RetroArch");
  if(retroSource!=null){
   label("RetroArch core");retroCore=new TextBox{Text=game.CorePath,Padding=new Thickness(7)};panel.Children.Add(retroCore);
   retroOverride=new CheckBox{Content="Keep this core for this game when rescanning",IsChecked=game.CoreOverride,Margin=new Thickness(0,6,0,6)};panel.Children.Add(retroOverride);
   var chooseCore=new Button{Content="Choose core…",HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(10,5,10,5)};
   chooseCore.Click+=delegate{string chosen=RetroArchWindows.ChooseCore(this,retroSource,retroCore.Text);if(chosen!=null){retroCore.Text=chosen;retroOverride.IsChecked=true;}};panel.Children.Add(chooseCore);
  }
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,22,0,0)};var cancel=new Button{Content="Cancel",IsCancel=true,MinWidth=90,Padding=new Thickness(12,7,12,7),Margin=new Thickness(6,0,0,0)};var save=new Button{Content="Save game",IsDefault=true,MinWidth=110,Padding=new Thickness(12,7,12,7)};save.Click+=delegate{try{if(String.IsNullOrWhiteSpace(title.Text))throw new Exception("Enter a game title.");if(String.IsNullOrWhiteSpace(platforms.Text))throw new Exception("Choose a platform.");if(!SteamLibrary.Is(game)&&(!File.Exists(target.Text)||!Store.Supported(target.Text)))throw new Exception("Choose an existing shortcut, Xbox 360 game (.xex), application, or launch script.");if(retroSource!=null){string chosen=retroCore.Text.Trim().Trim('"');if(chosen!=""&&RetroArchLibrary.Core(retroSource,chosen)=="")throw new Exception("Choose an installed RetroArch core, or clear this field to use the playlist setting.");game.CorePath=chosen;game.CoreOverride=retroOverride.IsChecked==true;game.LaunchArguments=RetroArchLibrary.Arguments(retroSource,chosen,game.GamePath);}if(arguments!=null){game.LaunchArguments=arguments.Text;game.WorkingDirectory=working.Text.Trim().Trim('"');}game.Title=title.Text.Trim();game.Platform=platforms.Text.Trim();game.Backend=backend.Text.Trim();game.Target=target.Text;DialogResult=true;}catch(Exception e){MessageBox.Show(this,e.Message,"Game details");}};buttons.Children.Add(save);buttons.Children.Add(cancel);panel.Children.Add(buttons);
 }
}
public class Wheel:FrameworkElement {
 readonly ConsoleBackdrop backdrop=new ConsoleBackdrop();
 MainWindow app;Dictionary<string,BitmapSource> images=new Dictionary<string,BitmapSource>();readonly TrayMotion trayMotion=new TrayMotion();readonly Stopwatch motionClock=Stopwatch.StartNew();double motionTime,trayRotation;double motion {get{return trayMotion.Offset;}}Point pointer=new Point(-1,-1);
 static Typeface normal=new Typeface("Segoe UI"),bold=new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
 public Wheel(MainWindow a){app=a;Width=1280;Height=720;Focusable=true;MouseWheel+=delegate(object s,MouseWheelEventArgs e){app.Move(e.Delta>0?-1:1);e.Handled=true;};MouseMove+=delegate(object s,MouseEventArgs e){pointer=e.GetPosition(this);ToolTip=app.Current!=null&&new Rect(680,382+BodyOffset,510,36).Contains(pointer)?app.Health.Get(app.Current).Detail:null;Cursor=Cursors.Arrow;if(HitTraySlot(pointer).HasValue||pointer.Y>Height-62||app.Confirm)Cursor=Cursors.Hand;};MouseLeftButtonDown+=Click;}
 public static SolidColorBrush Brush(string s){return new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));}
 public static LinearGradientBrush Gradient(string a,string b,bool horizontal=false){return new LinearGradientBrush((Color)ColorConverter.ConvertFromString(a),(Color)ColorConverter.ConvertFromString(b),horizontal?0:90);}
 public static Brush Chrome(){var b=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(0,1)};b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#F1FAFF"),0));b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#9EADB9"),.44));b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#536779"),.49));b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#C6D8E5"),.96));return b;}
 static bool YellowAccent(string color){return color=="#F6F4CB"||color=="#F3F1D1"||color=="#F3EDAF"||color=="#F5F1CE"||color=="#FFFAE0"||color=="#FFF5C6";}
 const string BrandAccent="#D5A0FF",BrandGlow="AA55FF";
 readonly Dictionary<string,Tuple<BitmapSource,Rect>> textGlows=new Dictionary<string,Tuple<BitmapSource,Rect>>();
 bool lowResolution;
 readonly Dictionary<string,Geometry> lowTextShapes=new Dictionary<string,Geometry>();
 public bool LowResolution {get{return lowResolution;}set{if(lowResolution==value)return;lowResolution=value;RenderOptions.SetBitmapScalingMode(this,value?BitmapScalingMode.HighQuality:BitmapScalingMode.Unspecified);InvalidateVisual();}}
 void Text(DrawingContext d,string s,double x,double y,double size,string color,bool strong=false,double width=0){
  if(LowResolution&&size>=10&&size<24){y-=(24-size)/2;size=24;}
  var f=new FormattedText(s??"",CultureInfo.InvariantCulture,FlowDirection.LeftToRight,strong?bold:normal,size,Brush(color),1.0);
  if(width>0){f.MaxTextWidth=width;f.MaxTextHeight=140;f.Trimming=TextTrimming.CharacterEllipsis;}
  if((YellowAccent(color)||color==BrandAccent)&&!String.IsNullOrWhiteSpace(s)){
   string key=s+"\0"+size+"\0"+width+"\0"+strong+"\0"+color;
   Tuple<BitmapSource,Rect> cached;
   if(!textGlows.TryGetValue(key,out cached)){
    Geometry letters=f.BuildGeometry(new Point(0,0));Rect bounds=letters.Bounds;
    if(!bounds.IsEmpty){
     bounds.Inflate(19,19);bounds=new Rect(Math.Floor(bounds.X),Math.Floor(bounds.Y),Math.Ceiling(bounds.Width)+1,Math.Ceiling(bounds.Height)+1);
     var visual=new DrawingVisual();using(var halo=visual.RenderOpen()){halo.PushTransform(new TranslateTransform(-bounds.X,-bounds.Y));Glow(halo,letters,10,.65,color==BrandAccent?BrandGlow:"FFF5BC");halo.Pop();}
     var bitmap=new RenderTargetBitmap((int)Math.Ceiling(bounds.Width*2),(int)Math.Ceiling(bounds.Height*2),192,192,PixelFormats.Pbgra32);bitmap.Render(visual);bitmap.Freeze();
     cached=Tuple.Create((BitmapSource)bitmap,bounds);if(textGlows.Count>=64)textGlows.Clear();textGlows[key]=cached;
    }
   }
   if(cached!=null){Rect target=cached.Item2;target.Offset(x,y);if(LowResolution)d.PushOpacity(.55);d.DrawImage(cached.Item1,target);if(LowResolution)d.Pop();}
  }
  if(LowResolution){
   // Glyph outlines avoid text hinting being stretched across narrow CRT pixels.
   // Cache logical outlines; rasterize once at the final display transform.
   string key=s+"\0"+size+"\0"+width+"\0"+strong;
   Geometry shape;if(!lowTextShapes.TryGetValue(key,out shape)){shape=f.BuildGeometry(new Point());shape.Freeze();if(lowTextShapes.Count>=128)lowTextShapes.Clear();lowTextShapes[key]=shape;}
   d.PushTransform(new TranslateTransform(x,y));d.DrawGeometry(Brush(color),null,shape);d.Pop();
  }else d.DrawText(f,new Point(x,y));
 }
 void Line(DrawingContext d,double x,double y,double x2,double y2,string color,double thickness=1){if(YellowAccent(color))Glow(d,new LineGeometry(new Point(x,y),new Point(x2,y2)),10,.8);d.DrawLine(new Pen(Brush(color),thickness),new Point(x,y),new Point(x2,y2));}
 void Round(DrawingContext d,Rect r,Brush fill,string edge,double radius=16){if(YellowAccent(edge)||edge==BrandAccent)Glow(d,new RectangleGeometry(r,radius,radius),17,1,edge==BrandAccent?BrandGlow:"FFF5BC");d.DrawRoundedRectangle(fill,edge==null?null:new Pen(Brush(edge),1),r,radius,radius);}
 public void ClearArt(){images.Clear();textGlows.Clear();lowTextShapes.Clear();InvalidateVisual();}
 public void BeginMotion(int dir){Animate();trayRotation-=dir*TrayStep;trayMotion.Move(dir);motionTime=motionClock.Elapsed.TotalSeconds;InvalidateVisual();}
 public void BeginRemovalMotion(int previousCount){Animate();double distance=(double)Math.Min(10,Math.Max(1,app.Games.Count))/Math.Min(10,Math.Max(1,previousCount));trayRotation+=distance*TrayStep;trayMotion.Move(-distance);motionTime=motionClock.Elapsed.TotalSeconds;InvalidateVisual();}
 public void ResetMotion(){trayMotion.Reset();trayRotation=0;motionTime=motionClock.Elapsed.TotalSeconds;InvalidateVisual();}
 public void Animate(){double now=motionClock.Elapsed.TotalSeconds;bool active=trayMotion.Active;trayMotion.Advance(now-motionTime);motionTime=now;if(active)InvalidateVisual();}
 // Keep a fixed logical width and add vertical room on narrower displays.
 // Uniform Viewbox scaling preserves circular discs and cartridge proportions.
 public void FitViewport(Size available){
  if(available.Width<=0||available.Height<=0||Double.IsInfinity(available.Width)||Double.IsInfinity(available.Height))return;
  double height=Math.Max(720,Math.Min(1024,1280*available.Height/available.Width));
  if(Math.Abs(Height-height)<.01)return;
  Height=height;InvalidateVisual();
 }
 double BodyOffset {get{return (Height-720)/2;}}
 double FooterOffset {get{return Height-720;}}
 Rect TrayViewport {get{return new Rect(0,86-BodyOffset,640,Height-150);}}
 // Drawing and pointer input share the same local body/footer coordinates.
 internal string ControlAt(Point p){
  Point body=new Point(p.X,p.Y-BodyOffset),footer=new Point(p.X,p.Y-FooterOffset);
  if(app.Confirm){if(new Rect(410,435,225,60).Contains(body))return "select";if(new Rect(650,435,225,60).Contains(body))return "cancel";return null;}
  if(new Rect(1010,660,250,55).Contains(footer))return "fullscreen";
  if(new Rect(445,660,205,55).Contains(footer))return "random";
  if(new Rect(70,660,230,55).Contains(footer))return "cycle";
  if(app.Current==null&&new Rect(690,506,355,52).Contains(body))return "add";
  if(new Rect(310,660,130,55).Contains(footer)||new Rect(690,506,355,52).Contains(body))return "select";
  return null;
 }
 void Click(object s,MouseButtonEventArgs e){
  Point p=e.GetPosition(this);if(app.Busy)return;if(app.Running){if(new Rect(420,410+BodyOffset,440,62).Contains(p))app.Select();e.Handled=true;return;}
  string control=ControlAt(p);
  if(control=="add")app.AddGame();else if(control=="select")app.Select();else if(control=="cancel")app.Back();else if(control=="random"){if(e.ClickCount==1)app.RandomGame();}else if(control=="fullscreen")app.Fullscreen(!app.Full);else if(control=="cycle")app.Move(1);
  else if(!app.Confirm){int? slot=HitTraySlot(p);if(slot.HasValue){if(slot.Value==0)app.Select();else app.Move(slot.Value);}}
  e.Handled=true;
 }
 protected override void OnRender(DrawingContext d){base.OnRender(d);d.PushClip(new RectangleGeometry(new Rect(0,0,1280,Height)));backdrop.Draw(d,Height);
  d.PushTransform(new TranslateTransform(0,BodyOffset));
  DrawTray(d);
  DrawMediaOnTray(d);
  d.Pop();
  // Upper brand rail.
  d.DrawRectangle(Gradient("#183148","#0C253E",true),null,new Rect(0,0,1280,86));
  Line(d,0,85,1280,85,"#6F879B",1);
  var badgeSilver=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(0,1)};
  badgeSilver.GradientStops.Add(new GradientStop(Color.FromRgb(246,247,248),0));
  badgeSilver.GradientStops.Add(new GradientStop(Color.FromRgb(173,180,186),.30));
  badgeSilver.GradientStops.Add(new GradientStop(Color.FromRgb(82,92,102),.51));
  badgeSilver.GradientStops.Add(new GradientStop(Color.FromRgb(193,200,206),.88));
  badgeSilver.GradientStops.Add(new GradientStop(Color.FromRgb(235,239,242),1));
  Round(d,new Rect(410,11,460,64),badgeSilver,BrandAccent,32);
  var brandText=new FormattedText("Y2K Station",CultureInfo.InvariantCulture,FlowDirection.LeftToRight,bold,40,Brush(BrandAccent),1.0);
  Rect brandBounds=brandText.BuildGeometry(new Point(0,0)).Bounds;
  Text(d,"Y2K Station",640-brandBounds.X-brandBounds.Width/2,43-brandBounds.Y-brandBounds.Height/2,40,BrandAccent,true);
  Text(d,"α  0.1.51",1170,38,15,"#9DB1C5");
  Line(d,690,135,1190,135,"#426079");Text(d,"LIBRARY  /  YOUR GAMES",690,111,12,"#9FB6CE",true);
  var g=app.Current;string number=(g==null?0:app.Index+1).ToString("00")+" / "+app.Games.Count.ToString("00");Text(d,number,1138,111,12,"#9FB6CE");
  d.PushTransform(new TranslateTransform(0,BodyOffset));
  if(g==null){
   Text(d,"No games yet",688,253,44,"#F6F4CB",true,495);
   Text(d,"Add a game, or use Library → Game Sources\nto scan your emulator folders.",694,350,19,"#A3BED8",false,480);
   Round(d,new Rect(690,506,355,52),Gradient("#234B6E","#112D4D"),"#FFF5C6",26);Text(d,"ADD GAME",720,518,17,"#9BB9D0",true);Text(d,"CTRL+O",959,522,11,"#9BB9D0",true);
  }else{
  Text(d,g.Platform.ToUpperInvariant(),691,219,14,"#A3BED8",true);
  string title=g.Title.Replace("\n"," ");double size=title.Length>32?34:title.Length>22?40:48;
  Text(d,title,688,253,size,"#F6F4CB",true,495);
  var readiness=app.Health.Get(g);var statusLine=new LineGeometry(new Point(692,400),new Point(743,400));
  if(!readiness.Preview)Glow(d,statusLine,10,.8,readiness.GlowColor);
  d.DrawGeometry(null,new Pen(Brush(readiness.Color),3),statusLine);
  Text(d,g.Demo?"SAMPLE MEDIA  ·  EXPLORE THE WHEEL":LibraryOrder.SourceLabel(g,app.Store.Data).ToUpperInvariant(),761,391,11,"#A1BAD1",true,426);
  Round(d,new Rect(690,506,355,52),Gradient("#234B6E","#112D4D"),"#FFF5C6",26);Symbol(d,"cross",719,532,14);Text(d,"SELECT GAME",747,518,17,"#9BB9D0",true);Text(d,"ENTER",959,522,11,"#9BB9D0",true);
  if(g.Demo)Text(d,"Preview entries aren't installed games.\nF11 opens setup — add a working game shortcut.",694,578,13,"#A5B5C7",false,480);
  else if(!SteamLibrary.Is(g)&&!File.Exists(g.Target))Text(d,"Launch target missing · F2 to repair",694,582,14,"#EAB39E");
  }
  d.Pop();
  d.PushTransform(new TranslateTransform(0,FooterOffset));
  // Lower chrome strip and fixed PlayStation-era button iconography.
  d.DrawRectangle(Chrome(),null,new Rect(0,656,1280,64));Line(d,0,657,1280,657,"#ECF6FF",2);Line(d,0,661,1280,661,"#5E7286");
  Symbol(d,"dpad",81,691,16);Text(d,"CYCLE",111,680,16,"#12283E",true);
  Symbol(d,"cross",334,691,16);Text(d,"SELECT",365,680,16,"#12283E",true);
  Symbol(d,"triangle",464,691,16);Text(d,"RANDOM",494,680,16,"#12283E",true);
  Text(d,app.Full?"F11  ·  WINDOWED":"F11  ·  FULLSCREEN",1025,682,13,"#12283E",true,235);
  if(app.Notice!=""){Round(d,new Rect(470,601,740,39),Brush("#E0203147"),"#7892A7",12);Text(d,app.Notice,487,608,13,"#F3F1D1",false,700);}
  d.Pop();
  if(app.Confirm&&g!=null)DrawConfirm(d);
  if(app.Running){d.DrawRectangle(Brush("#E6071425"),null,new Rect(0,0,1280,Height));d.PushTransform(new TranslateTransform(0,BodyOffset));Text(d,"GAME IN PROGRESS",420,284,32,"#F6F4CB",true);Text(d,"Press Enter or select below to return.",420,343,20,"#CADDEB");Round(d,new Rect(420,410,440,62),Gradient("#234762","#101F35"),"#F5F1CE",24);Symbol(d,"cross",450,441,15);Text(d,"RETURN TO GAME",480,426,21,"#ACC7DA",true);d.Pop();}
  d.Pop();
 }

 double TrayStep {get{return 2*Math.PI/Math.Min(10,Math.Max(1,app.Games.Count));}}
 Point TrayPoint(double position){double angle=position*TrayStep;return new Point(455*Math.Cos(angle),365+455*Math.Sin(angle));}
 static double TrayRadius(double position){return 128;}
 static Brush LiquidSilver(){
  var silver=new LinearGradientBrush{StartPoint=new Point(.05,0),EndPoint=new Point(.92,1)};
  string[] colors={"#F4FCFF","#B7C7D4","#F9FFFF","#889BAE","#344B63","#DAE8F3","#FFFFFF","#9BADBF","#DBE9F3"};
  double[] stops={0,.18,.32,.44,.5,.57,.63,.8,1};
  for(int i=0;i<colors.Length;i++)silver.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(colors[i]),stops[i]));
  silver.Freeze();return silver;
 }
 void DrawTray(DrawingContext d){
  var center=new Point(0,365);
  // Rounded metal lip, dark separation seam, then a highly polished platter.
  d.DrawEllipse(Brush("#020914"),null,new Point(5,371),647,647);
  d.DrawEllipse(LiquidSilver(),new Pen(Brush("#C8E3F5"),2),center,640,640);
  d.DrawEllipse(Gradient("#263E55","#839DB2"),new Pen(Brush("#182E43"),2),center,625,625);
  d.DrawEllipse(LiquidSilver(),new Pen(Brush("#F0FAFF"),1.3),center,615,615);
  d.PushClip(new EllipseGeometry(center,613,613));
  // A pressed inner channel makes this one solid carousel, with close-fitting pockets.
  d.DrawEllipse(null,new Pen(Brush("#70889D"),2),center,312,312);
  d.DrawEllipse(null,new Pen(Brush("#DDEDF6"),1),center,309,309);
  // Wells and media use the same unwrapped, viewport-limited sequence.
  foreach(int seat in VisibleTraySlots()){
   double pos=seat+motion;
   Point point=TrayPoint(pos);double radius=TrayRadius(pos),r=radius+8;
   var game=app.Games[((app.Index+seat)%app.Games.Count+app.Games.Count)%app.Games.Count];
   if(!SteamLibrary.Is(game)&&game.Platform=="Nintendo 64"){
    d.PushTransform(new RotateTransform(pos*TrayStep*180/Math.PI,point.X,point.Y));
    double width=radius*2.22+14,height=radius*2.22*76.6/116+14;
    var pocket=new Rect(point.X-width/2,point.Y-height/2,width,height);
    d.DrawRoundedRectangle(Brush("#52697E"),new Pen(Brush("#F3FCFF"),1.8),pocket,15,15);
    pocket.Inflate(-3,-3);
    d.DrawRoundedRectangle(Gradient("#10263B","#536D85"),new Pen(Brush("#263C50"),3),pocket,12,12);
    d.Pop();continue;
   }
   d.DrawEllipse(Brush("#52697E"),new Pen(Brush("#F3FCFF"),1.8),point,r+3,r+3);
   d.DrawEllipse(Gradient("#10263B","#536D85"),new Pen(Brush("#263C50"),3),point,r,r);
   d.DrawEllipse(null,new Pen(Brush("#718EA5"),1),point,r-6,r-6);
   if(!SteamLibrary.Is(game)&&game.Platform=="GameCube"){
    double mini=radius*.81+5;
    d.DrawEllipse(Gradient("#203B50","#648198"),new Pen(Brush("#ACC6D8"),1.2),point,mini,mini);
   }
   d.DrawEllipse(LiquidSilver(),new Pen(Brush("#D7EAF8"),1),point,15,15);
   d.DrawEllipse(Brush("#172E44"),null,point,6,6);
  }
  // Central bearing stays fixed; small bolts visibly rotate around it.
  var hub=new Point(0,365);
  d.DrawEllipse(Brush("#273C52"),new Pen(Brush("#EDF9FF"),2),hub,66,66);
  d.DrawEllipse(LiquidSilver(),new Pen(Brush("#738B9E"),2),hub,60,60);
  d.DrawEllipse(Gradient("#F8FFFF","#829DB2"),new Pen(Brush("#F5FFFF"),1),hub,43,43);
  d.DrawEllipse(Brush("#263C50"),new Pen(Brush("#C6DDEB"),1),hub,14,14);
  d.DrawEllipse(Gradient("#E5F6FF","#7590A9"),null,hub,9,9);
  for(int i=0;i<6;i++){double a=i*Math.PI/3+trayRotation+motion*TrayStep;var p=new Point(hub.X+52*Math.Cos(a),hub.Y+52*Math.Sin(a));d.DrawEllipse(Brush("#415A70"),new Pen(Brush("#E6F6FF"),.7),p,2.5,2.5);}
  d.Pop();
 }
 List<int> VisibleTraySlots(){
  if(app.Games.Count==0)return new List<int>();
  int middle=(int)Math.Round(-motion);
  // Enough guard positions that a disc is fully hidden before its slot is recycled.
  int reach=(int)Math.Ceiling(Math.PI/TrayStep)+2;
  var seen=new HashSet<int>();var slots=new List<int>();
  foreach(int slot in Enumerable.Range(middle-reach,reach*2+1).OrderBy(s=>Math.Abs(s+motion))){
   double angle=(slot+motion)*TrayStep;
   if(Math.Abs(angle)>Math.PI*.5+.2)continue; // Never wrap another revolution into view.
   Point p=TrayPoint(slot+motion);double extent=TrayRadius(slot+motion)*1.4+20;
   if(p.X+extent<0||p.Y+extent<TrayViewport.Top||p.Y-extent>TrayViewport.Bottom)continue;
   int index=((app.Index+slot)%app.Games.Count+app.Games.Count)%app.Games.Count;
   if(seen.Add(index))slots.Add(slot);
  }
  return slots.OrderBy(s=>Math.Cos((s+motion)*TrayStep)).ToList();
 }
 void DrawMediaOnTray(DrawingContext d){
  d.PushClip(new RectangleGeometry(TrayViewport));
  foreach(int slot in VisibleTraySlots())DrawSlot(d,slot);
  d.Pop();
 }
 int? HitTraySlot(Point pointer){
  pointer=new Point(pointer.X,pointer.Y-BodyOffset);
  if(!TrayViewport.Contains(pointer))return null;
  foreach(int slot in VisibleTraySlots().AsEnumerable().Reverse()){
   double pos=slot+motion,r=TrayRadius(pos);Point center=TrayPoint(pos);
   int index=((app.Index+slot)%app.Games.Count+app.Games.Count)%app.Games.Count;
   var game=app.Games[index];Point p=new RotateTransform(-pos*TrayStep*180/Math.PI,center.X,center.Y).Transform(pointer);
   if(!SteamLibrary.Is(game)&&game.Platform=="Nintendo 64"){
    if(new Rect(center.X-r*1.11,center.Y-r*1.11*76.6/116,r*2.22,r*2.22*76.6/116).Contains(p))return slot;
   }else {if(!SteamLibrary.Is(game)&&game.Platform=="GameCube")r*=.81;double dx=p.X-center.X,dy=p.Y-center.Y;if(dx*dx+dy*dy<=r*r)return slot;}
  }
  return null;
 }
 void DrawSlot(DrawingContext d,int slot){
  double pos=slot+motion;Point p=TrayPoint(pos);double r=TrayRadius(pos);
  int index=((app.Index+slot)%app.Games.Count+app.Games.Count)%app.Games.Count;
  d.PushOpacity(.8+.2*Math.Max(0,Math.Cos(pos*TrayStep)));
  d.PushTransform(new RotateTransform(pos*TrayStep*180/Math.PI,p.X,p.Y));
  Media(d,app.Games[index],p.X,p.Y,r,slot==0);d.Pop();d.Pop();
 }
 BitmapSource Artwork(Game g){if(String.IsNullOrEmpty(g.Art))return null;BitmapSource image;if(images.TryGetValue(g.Art,out image))return image;try{var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.DecodePixelWidth=700;b.UriSource=new Uri(g.Art);b.EndInit();b.Freeze();images[g.Art]=b;return b;}catch{images[g.Art]=null;return null;}}
 void Glow(DrawingContext d,Geometry geo,double spread=17,double strength=1,string rgb="FFF5BC"){for(int k=17;k>0;k--){var pen=new Pen(Brush("#"+((int)((8+(17-k)*.65)*strength)).ToString("X2")+rgb),k*2*spread/17){LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};d.DrawGeometry(null,pen,geo);}}
 void Label(DrawingContext d,Game g,Rect r){var image=Artwork(g);if(image!=null){var brush=new ImageBrush(image){Stretch=Stretch.UniformToFill,AlignmentX=AlignmentX.Center,AlignmentY=AlignmentY.Center};d.DrawRectangle(brush,null,r);return;}int theme=g.Demo?app.Games.IndexOf(g):Math.Abs(g.Title.GetHashCode()%4);string[] a={"#102350","#192848","#281752","#08495E"},b={"#4EACCE","#43B1A2","#866BC5","#6886A7"};d.DrawRectangle(Gradient(a[theme%4],b[theme%4]),null,r);d.PushClip(new RectangleGeometry(r));for(int i=0;i<6;i++){var geometry=Geometry.Parse("M "+(r.X-40+i*45).ToString(CultureInfo.InvariantCulture)+","+(r.Bottom).ToString(CultureInfo.InvariantCulture)+" l 150,-300 28,0 -150,300 Z");d.DrawGeometry(Brush(i%2==0?"#30D2EFFF":"#15345183"),null,geometry);}d.DrawEllipse(null,new Pen(Brush("#88CDF0F5"),2),new Point(r.X+r.Width*.68,r.Y+r.Height*.33),r.Width*.23,r.Width*.23);var f=new FormattedText(g.Title.Replace("\n"," ").ToUpperInvariant(),CultureInfo.InvariantCulture,FlowDirection.LeftToRight,bold,r.Width*.087,Brush("#F5F9F7"),1.0){MaxTextWidth=r.Width*.8,MaxTextHeight=r.Height*.45,TextAlignment=TextAlignment.Center,Trimming=TextTrimming.CharacterEllipsis};d.DrawText(f,new Point(r.X+r.Width*.1,r.Y+r.Height*.52));Text(d,g.Demo?"Y2KSTATION  •  PREVIEW":"Y2KSTATION",r.X+r.Width*.16,r.Bottom-r.Height*.15,Math.Max(g.Platform=="Nintendo 64"?2.8:7,r.Width*.03),"#CFE7F4",true);d.Pop();}
 // N64 front proportions: 116 x 76.6 mm shell, 54.5 x 62.5 mm label.
 // The shell is kept at a fixed size; artwork is contained within its label recess.
 void Cartridge(DrawingContext d,Game game,double x,double y,double radius,bool selected){
  double scale=radius*2.22/116;
  d.PushTransform(new TranslateTransform(x-58*scale,y-38.3*scale));
  d.PushTransform(new ScaleTransform(scale,scale));
  var shell=Geometry.Parse("M 2,11 C 30,-3.67 86,-3.67 114,11 Q 116,12 116,15 L 116,73.6 Q 116,76.6 112.5,76.6 L 3.5,76.6 Q 0,76.6 0,73.6 L 0,15 Q 0,12 2,11 Z");
  if(selected)for(int k=17;k>0;k--)d.DrawGeometry(null,new Pen(Brush("#"+((int)(8+(17-k)*.65)).ToString("X2")+"FFF5BC"),k*2/scale),shell);
  d.PushTransform(new TranslateTransform(0,1.1));d.DrawGeometry(Brush("#55595C"),null,shell);d.Pop();
  d.DrawGeometry(Gradient("#B9BCBF","#8E9398"),new Pen(Brush(selected?"#F5ECC0":"#737C85"),.7),shell);
  // Slightly raised center panel and the two molded vertical seams.
  var center=Geometry.Parse("M 24,4 Q 58,-2.8 92,4 L 92,75.6 L 24,75.6 Z");
  d.DrawGeometry(Gradient("#C1C3C5","#A5A8AB"),null,center);
  Line(d,24,4.8,24,75.1,"#767C81",.75);Line(d,24.9,4.8,24.9,75.1,"#CDD0D2",.38);
  Line(d,92,4.8,92,75.1,"#757B80",.75);Line(d,92.9,4.8,92.9,75.1,"#C6C9CB",.38);
  // Lower side recesses.
  var left=Geometry.Parse("M .8,53.6 L 6,55.8 Q 9,57 9,60 L 9,75.7");
  var right=Geometry.Parse("M 115.2,53.6 L 110,55.8 Q 107,57 107,60 L 107,75.7");
  d.DrawGeometry(null,new Pen(Brush("#777D82"),.65),left);d.DrawGeometry(null,new Pen(Brush("#777D82"),.65),right);
  Line(d,9.7,60,9.7,75.5,"#BDC1C4",.4);Line(d,106.3,60,106.3,75.5,"#BDC1C4",.4);
  var well=new Rect(30.75,7.1,54.5,62.5);
  Round(d,new Rect(well.X-.8,well.Y-.8,well.Width+1.6,well.Height+1.6),Brush("#707579"),"#CCD0D2",3.8);
  Round(d,well,Brush("#979CA0"),null,3.2);
  var image=Artwork(game);
  if(image!=null){
   double fit=Math.Min(well.Width/image.PixelWidth,well.Height/image.PixelHeight);
   double width=image.PixelWidth*fit,height=image.PixelHeight*fit;
   // Draw the entire source at its own aspect ratio, including its printed borders.
   d.DrawImage(image,new Rect(well.X+(well.Width-width)/2,well.Y+(well.Height-height)/2,width,height));
  }else {d.PushClip(new RectangleGeometry(well,3.2,3.2));Label(d,game,well);d.Pop();}
  var topEdge=Geometry.Parse("M 2,11.4 C 30,-3.1 86,-3.1 114,11.4");
  d.DrawGeometry(null,new Pen(Brush("#D9DCDE"),.5),topEdge);
  Line(d,3,75.2,113,75.2,"#797F85",.6);
  d.Pop();d.Pop();
 }
 void Media(DrawingContext d,Game g,double x,double y,double radius,bool selected){if(!SteamLibrary.Is(g)&&g.Platform=="Nintendo 64"){Cartridge(d,g,x,y,radius,selected);return;}
  if(!SteamLibrary.Is(g)&&g.Platform=="GameCube")radius*=.81;var outer=new EllipseGeometry(new Point(x,y),radius,radius);var hole=new EllipseGeometry(new Point(x,y),radius*.14,radius*.14);var ring=new CombinedGeometry(GeometryCombineMode.Exclude,outer,hole);if(selected)Glow(d,outer);
  d.DrawGeometry(Chrome(),new Pen(Brush(selected?"#FFF5C6":"#B6D6E9"),2),ring);
  var printed=new CombinedGeometry(GeometryCombineMode.Exclude,new EllipseGeometry(new Point(x,y),radius-7,radius-7),new EllipseGeometry(new Point(x,y),radius*.20,radius*.20));d.PushClip(printed);Label(d,g,new Rect(x-radius,y-radius,radius*2,radius*2));var gloss=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(1,1)};gloss.GradientStops.Add(new GradientStop(Color.FromArgb(100,255,255,255),0));gloss.GradientStops.Add(new GradientStop(Colors.Transparent,.36));gloss.GradientStops.Add(new GradientStop(Color.FromArgb(5,255,255,255),.65));gloss.GradientStops.Add(new GradientStop(Color.FromArgb(100,214,246,255),1));d.DrawRectangle(gloss,null,new Rect(x-radius,y-radius,radius*2,radius*2));d.Pop();d.DrawEllipse(null,new Pen(Brush("#B0C9D8E4"),2),new Point(x,y),radius*.21,radius*.21);d.DrawEllipse(null,new Pen(Brush("#C0D3DDE5"),3),new Point(x,y),radius*.147,radius*.147);
 }
 void Symbol(DrawingContext d,string kind,double x,double y,double r){d.DrawEllipse(Gradient("#35434F","#101B28"),new Pen(Brush("#A3B5C5"),1),new Point(x,y),r,r);if(kind=="cross"){Line(d,x-r*.4,y-r*.4,x+r*.4,y+r*.4,"#A8C9FA",2.5);Line(d,x+r*.4,y-r*.4,x-r*.4,y+r*.4,"#A8C9FA",2.5);}else if(kind=="triangle"){var g=Geometry.Parse(String.Format(CultureInfo.InvariantCulture,"M {0},{1} L {2},{3} {4},{3} Z",x,y-r*.52,x+r*.52,y+r*.4,x-r*.52));d.DrawGeometry(null,new Pen(Brush("#87D3AF"),2),g);}else{Line(d,x,y-r*.6,x,y+r*.6,"#CDDCE9",3);Line(d,x-r*.25,y-r*.35,x,y-r*.62,"#CDDCE9",2);Line(d,x+r*.25,y-r*.35,x,y-r*.62,"#CDDCE9",2);Line(d,x-r*.25,y+r*.35,x,y+r*.62,"#CDDCE9",2);Line(d,x+r*.25,y+r*.35,x,y+r*.62,"#CDDCE9",2);}}
 void DrawConfirm(DrawingContext d){d.DrawRectangle(Brush("#C5030B18"),null,new Rect(0,0,1280,Height));d.PushTransform(new TranslateTransform(0,BodyOffset));Round(d,new Rect(356,211,568,308),Chrome(),"#F5F1CE",28);Round(d,new Rect(363,218,554,294),Gradient("#234762","#101F35"),"#516F86",22);Text(d,"READY TO PLAY?",410,249,13,"#ACC7DA",true);Text(d,app.Current.Title.Replace("\n"," "),408,282,30,"#F6F4CB",true,465);Text(d,app.Current.Demo?"Preview game · add your own shortcut to play.":SteamLibrary.Is(app.Current)?"Launch this game through Steam?":"Launch this game?",410,367,17,"#D2E0EA",false,460);Round(d,new Rect(410,435,225,60),Gradient("#F5F1D0","#BEC5B4"),"#FFFAE0",18);Symbol(d,"cross",441,465,16);Text(d,"Launch",469,440,20,"#132B40",true);Text(d,"ENTER",470,467,10,"#3C5364",true);Round(d,new Rect(650,435,225,60),Chrome(),"#A5B9C9",18);Symbol(d,"triangle",682,465,16);Text(d,"Cancel",710,440,20,"#132B40",true);Text(d,"BACKSPACE",711,467,10,"#3C5364",true);d.Pop();}
}
public static class Program {
 [STAThread]public static int Main(string[] args){try{if(args.Length>0&&args[0]=="--self-test")return Tests.Run(args[1],args.Length>2?args[2]:null);bool render=args.Length>0&&args[0]=="--render";string root=render?Path.Combine(Path.GetTempPath(),"Y2Kstation-preview-"+Guid.NewGuid().ToString("N")):PortableStorage.ResolveRoot(AppDomain.CurrentDomain.BaseDirectory);using(var mutex=new System.Threading.Mutex(false,"Local\\Y2Kstation-Alpha")){if(!render&&!mutex.WaitOne(0)){MessageBox.Show("Y2Kstation is already running. Find it on your taskbar.","Y2Kstation");return 0;}var application=new Application();DisplayWatcher.WatchDialogs();application.DispatcherUnhandledException+=delegate(object s,DispatcherUnhandledExceptionEventArgs e){try{Directory.CreateDirectory(root);File.AppendAllText(Path.Combine(root,"errors.log"),DateTime.Now+" "+e.Exception+"\n");}catch{}MessageBox.Show(e.Exception.Message,"Y2Kstation · unexpected error");e.Handled=true;};var store=new Store(root);var window=new MainWindow(store,render);if(render){if(args.Length>2&&args[2]=="confirm")window.Confirm=true;window.Surface.Measure(new Size(1280,720));window.Surface.Arrange(new Rect(0,0,1280,720));if(args.Length>2&&args[2]=="confirm")window.Confirm=true;window.Surface.InvalidateVisual();window.Surface.UpdateLayout();var image=new RenderTargetBitmap(1280,720,96,96,PixelFormats.Pbgra32);image.Render(window.Surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using(var f=File.Create(args[1]))encoder.Save(f);return 0;}if(store.Warning!="")window.Loaded+=delegate{window.Message(store.Warning);};application.Run(window);mutex.ReleaseMutex();}return 0;}catch(Exception e){if(args.Length>1)try{File.WriteAllText(args[1]+".error.txt",e.ToString());}catch{}MessageBox.Show(e.ToString(),"Y2Kstation couldn't start");return 1;}}
}
public static class Tests {
 static List<string> results=new List<string>();static void Check(bool condition,string name){if(!condition)throw new Exception("FAIL: "+name);results.Add("PASS: "+name);}
 public static int Run(string output,string fixture){string root=Path.Combine(Path.GetTempPath(),"Y2Kstation-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);try{var store=new Store(root);Check(store.Data.Games.Count==0,"New library is empty");string folder=Path.Combine(root,"fixtures");Directory.CreateDirectory(folder);string shortcut=Path.Combine(folder,"Example.lnk");File.WriteAllText(shortcut,"test-only non-executable placeholder");Game g=store.Import(shortcut,"GameCube");Check(g.Target!=shortcut&&File.Exists(g.Target),"Shortcut copied; original preserved");Check(store.Import(shortcut,"Wii")==g&&store.Data.Games.Count==1,"Repeat import deduplicates and preserves manual platform");g.Title="My custom title";store.Data.Selected=g.Id;store.Data.Folders.Add(folder);store.Save();var reopened=new Store(root);Check(reopened.Data.Games[0].Title==g.Title&&reopened.Data.Selected==g.Id,"Library and selected game survive restart");string errors;reopened.Scan(out errors);Check(reopened.Data.Games[0].Title==g.Title&&reopened.Data.Games[0].Platform=="GameCube","Rescan preserves title and platform overrides");File.Delete(shortcut);reopened.Scan(out errors);Check(reopened.Data.Games.Count==1&&File.Exists(g.Target),"Missing source does not erase imported shortcut");string rom=Path.Combine(folder,"test.iso");File.WriteAllText(rom,"not a game");bool reject=false;try{store.Import(rom,"Wii");}catch{reject=true;}Check(reject,"ROM files are not copied or imported as launch entries");Check(Pads.Valid(new PadLayout()),"Default controller layout validates");Check(!Pads.Valid(new PadLayout{Select="up"}),"Duplicate controller actions rejected");store.Save();File.WriteAllText(Path.Combine(root,"library.json"),"broken");var recovered=new Store(root);Check(recovered.Data.Games.Count==1&&recovered.Warning!="","Damaged library recovers from backup");var app=new Application();var w=new MainWindow(new Store(Path.Combine(root,"empty")),true);Check(w.Current==null&&w.Games.Count==0&&!w.Confirm,"First run has no fake games");w.Select();w.Launch();w.Edit();w.Remove();w.Move(1,true);Check(w.Current==null&&!w.Confirm&&!w.Running,"Empty-library controls are safe");w.Store.Data.Games.Add(new Game{Title="Fixture A"});w.Store.Data.Games.Add(new Game{Title="Fixture B"});w.Reload();int before=w.Index;w.Move(1,true);Check(w.Index==before+1,"Navigation moves one game");w.Select();Check(w.Confirm,"First select opens confirmation and does not launch");w.Move(1,true);Check(w.Index==before+1,"Confirmation blocks wheel changes");w.Back();Check(!w.Confirm&&w.Index==before+1,"Cancel returns to same centered game");w.Move(-1,true);w.Move(-1,true);Check(w.Index==w.Games.Count-1,"Wheel wraps at first entry");Sounds.Init(Path.Combine(root,"sounds"));Check(new FileInfo(Path.Combine(root,"sounds",TraySound.FileName)).Length>44,"Bundled wheel sound extracted as PCM WAV");if(fixture!=null){IntPtr process=Launcher.Start(fixture,IntPtr.Zero);Check(process!=IntPtr.Zero,"Shortcut launch returns a process handle");try{Check(Launcher.WaitForSingleObject(process,5000)==0,"Launched process exits and can be tracked for return");}finally{Launcher.CloseHandle(process);}}File.WriteAllLines(output,results);return 0;}catch(Exception e){results.Add(e.ToString());File.WriteAllLines(output,results);return 1;}}
}
}
