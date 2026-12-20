using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace Y2Kstation {
public class LaunchPreferences {
 public bool Fullscreen=true;
 public bool PlayStationStartup;
 public bool RespectDolphinStartup;
}
public class LaunchCommand {
 public string Target,Arguments,Directory;
}
public static class LaunchOptions {
 [DllImport("shell32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CommandLineToArgvW(string command,out int count);
 [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
 public static List<string> Split(string arguments){
  int count;IntPtr memory=CommandLineToArgvW("launcher.exe "+arguments,out count);
  if(memory==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
  try{var result=new List<string>();for(int i=1;i<count;i++)result.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(memory,i*IntPtr.Size)));return result;}finally{LocalFree(memory);}
 }
 public static string Quote(string value){
  if(value.Length>0&&!value.Any(c=>Char.IsWhiteSpace(c)||c=='"'))return value;
  var text=new StringBuilder("\"");int slashes=0;
  foreach(char c in value){if(c=='\\'){slashes++;continue;}text.Append('\\',c=='"'?slashes*2+1:slashes);text.Append(c);slashes=0;}
  text.Append('\\',slashes*2);return text.Append('"').ToString();
 }
 public static string Emulator(string path){
  string name=Path.GetFileNameWithoutExtension(path??"").ToLowerInvariant();
  if(name=="duckstation"||name.StartsWith("duckstation-"))return "DuckStation";
  if(name=="pcsx2"||name=="pcsx2-qt"||name.StartsWith("pcsx2-qtx64-"))return "PCSX2";
  if(name=="dolphin")return "Dolphin";
  if(name=="rmg")return "RMG";
  if(name=="rmg-k")return "RMG-K";
  if(name=="retroarch")return "RetroArch";
  if(name=="xenia"||name=="xenia_canary")return "Xenia";
  if(name=="rpcs3")return "RPCS3";
  if(name=="xemu")return "xemu";
  return "";
 }
 // Preferences are applied to a temporary command, never saved into a shortcut or emulator config.
 public static LaunchCommand Prepare(Game game,LaunchPreferences preferences){
  var original=new LaunchCommand{Target=game.Target,Arguments=game.LaunchArguments,Directory=String.IsNullOrEmpty(game.WorkingDirectory)?Path.GetDirectoryName(game.Target):game.WorkingDirectory};
  var resolved=ShortcutInfo.Read(game.Target);
  bool shortcut=Path.GetExtension(game.Target).Equals(".lnk",StringComparison.OrdinalIgnoreCase);
  string target=shortcut?resolved.Target:game.Target;
  string args=shortcut?resolved.Arguments:game.LaunchArguments;
  string directory=shortcut&&!String.IsNullOrEmpty(resolved.Directory)?resolved.Directory:!String.IsNullOrEmpty(game.WorkingDirectory)?game.WorkingDirectory:Path.GetDirectoryName(target);
  if(Store.Xex(target)){
   string associated=LaunchHealth.AssociatedApplication(".xex");
   if(Emulator(associated)!="Xenia")return original;
   args=Quote(target);target=associated;
   if(!shortcut||String.IsNullOrEmpty(resolved.Directory))directory=Path.GetDirectoryName(target);
  }
  string emulator=Emulator(target);if(emulator=="")return original;
  string adjusted=Arguments(emulator,args,preferences??new LaunchPreferences());
  if(adjusted==(args??""))return original;
  return new LaunchCommand{Target=target,Arguments=adjusted,Directory=directory};
 }
 static void RemoveFlags(List<string> args,params string[] flags){args.RemoveAll(a=>flags.Contains(a));}
 static void DolphinOption(List<string> args,string key,string value){
  for(int i=0;i<args.Count;i++){
   if((args[i]=="-C"||args[i]=="--config")&&i+1<args.Count&&args[i+1].StartsWith(key+"=",StringComparison.OrdinalIgnoreCase)){args.RemoveRange(i,2);i--;}
   else if(args[i].StartsWith("--config="+key+"=",StringComparison.OrdinalIgnoreCase)){args.RemoveAt(i);i--;}
  }
  args.InsertRange(0,new[]{"-C",key+"="+value});
 }
 public static string Arguments(string emulator,string raw,LaunchPreferences preferences){
  raw=raw??"";
  bool ps=emulator=="DuckStation"||emulator=="PCSX2";
  if(!preferences.Fullscreen&&!(ps&&preferences.PlayStationStartup)&&!(emulator=="Dolphin"&&!preferences.RespectDolphinStartup))return raw;
  var args=Split(raw);int separator=args.IndexOf("--");var tail=separator<0?new List<string>():args.GetRange(separator,args.Count-separator);if(separator>=0)args.RemoveRange(separator,args.Count-separator);
  if(ps){
   if(preferences.Fullscreen){RemoveFlags(args,"-fullscreen","-nofullscreen");args.Insert(0,"-fullscreen");}
   if(preferences.PlayStationStartup){RemoveFlags(args,"-fastboot","-slowboot");args.Insert(0,"-slowboot");}
  }else if(emulator=="Dolphin"){
   if(preferences.Fullscreen)DolphinOption(args,"Dolphin.Display.Fullscreen","True");
   if(!preferences.RespectDolphinStartup)DolphinOption(args,"Dolphin.Core.SkipIPL","True");
  }else if(GameSources.IsRmg(emulator)||emulator=="RetroArch"){
   if(preferences.Fullscreen){RemoveFlags(args,"-f","--fullscreen");args.Insert(0,"-f");}
  }else if(emulator=="Xenia"){
   if(preferences.Fullscreen){for(int i=0;i<args.Count;i++){if(args[i]=="--fullscreen"){args.RemoveAt(i);if(i<args.Count&&(args[i]=="true"||args[i]=="false"))args.RemoveAt(i);i--;}else if(args[i].StartsWith("--fullscreen=")){args.RemoveAt(i);i--;}}args.Add("--fullscreen=true");}
  }else if(emulator=="RPCS3"){
   if(preferences.Fullscreen){RemoveFlags(args,"--fullscreen","--no-gui");args.InsertRange(0,new[]{"--no-gui","--fullscreen"});}
  }else if(emulator=="xemu"){
   if(preferences.Fullscreen){RemoveFlags(args,"-full-screen");args.Insert(0,"-full-screen");}
  }else return raw;
  args.AddRange(tail);return String.Join(" ",args.Select(Quote));
 }
}
public class LaunchSettingsWindow:Window {
 public LaunchSettingsWindow(MainWindow owner){
  Owner=owner;Title="Launch settings · Y2Kstation";Width=590;SizeToContent=SizeToContent.Height;MaxHeight=SystemParameters.WorkArea.Height;ResizeMode=ResizeMode.NoResize;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Wheel.Brush("#D5DCE1");
  var panel=new StackPanel{Margin=new Thickness(26)};Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  panel.Children.Add(new TextBlock{Text="Launch settings",FontSize=25,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,20)});
  var preferences=owner.Store.Data.Launch??new LaunchPreferences();
  var fullscreen=Option(panel,"Launch emulators fullscreen",preferences.Fullscreen,"Opens supported emulators fullscreen on the display containing Y2K Station. Turn off to use the emulator's own display preference.");
  var playstation=Option(panel,"Show PlayStation / PlayStation 2 startup",preferences.PlayStationStartup,"Use the full console startup in DuckStation and PCSX2. Requires a compatible BIOS. Turn off to use the emulator's setting.");
  var dolphin=Option(panel,"Use Dolphin's configured GameCube startup",preferences.RespectDolphinStartup,"Enable after setting up the GameCube startup in Dolphin. Y2K Station will respect that setting. When off, games launch directly.");
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};panel.Children.Add(buttons);
  var save=new Button{Content="Save",IsDefault=true,MinWidth=90,Padding=new Thickness(12,7,12,7)};var cancel=new Button{Content="Cancel",IsCancel=true,MinWidth=90,Padding=new Thickness(12,7,12,7),Margin=new Thickness(8,0,0,0)};buttons.Children.Add(save);buttons.Children.Add(cancel);
  save.Click+=delegate{var before=owner.Store.Data.Launch;owner.Store.Data.Launch=new LaunchPreferences{Fullscreen=fullscreen.IsChecked==true,PlayStationStartup=playstation.IsChecked==true,RespectDolphinStartup=dolphin.IsChecked==true};try{owner.Store.Save();DialogResult=true;}catch(Exception e){owner.Store.Data.Launch=before;MessageBox.Show(this,e.Message,"Could not save launch settings");}};
 }
 static CheckBox Option(StackPanel panel,string title,bool value,string description){
  var checkbox=new CheckBox{Content=title,IsChecked=value,FontSize=15,FontWeight=FontWeights.SemiBold};panel.Children.Add(checkbox);
  panel.Children.Add(new TextBlock{Text=description,TextWrapping=TextWrapping.Wrap,FontSize=13,Margin=new Thickness(22,7,0,22)});return checkbox;
 }
}
}
