using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Y2Kstation {
public static class RetroArchWindows {
 public static string ChooseCore(Window owner,EmulatorSource source,string current){
  var window=new Window{Owner=owner,Title="RetroArch core",Width=610,Height=275,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Wheel.Brush("#D9DFE3")};
  var panel=new StackPanel{Margin=new Thickness(22)};window.Content=panel;
  panel.Children.Add(new TextBlock{Text="Choose an installed core",FontSize=22,FontWeight=FontWeights.SemiBold});
  var cores=RetroArchLibrary.Cores(source);if(!String.IsNullOrEmpty(current)&&cores.All(c=>!String.Equals(c.Path,current,StringComparison.OrdinalIgnoreCase)))cores.Add(new RetroCore{Path=current,Name=Path.GetFileNameWithoutExtension(current)});
  var pick=new ComboBox{ItemsSource=cores,Padding=new Thickness(8),Margin=new Thickness(0,15,0,8)};panel.Children.Add(pick);pick.SelectedItem=cores.FirstOrDefault(c=>c.Path==current)??cores.FirstOrDefault();
  panel.Children.Add(new TextBlock{Text=cores.Count==0?"No cores installed. Use RetroArch's Core Downloader, or choose a core DLL you already have.":"Choose the core for this game's system.",TextWrapping=TextWrapping.Wrap});
  string result=null;var buttons=new WrapPanel{Margin=new Thickness(0,15,0,0)};panel.Children.Add(buttons);
  buttons.Children.Add(Button("Browse…",()=>{var d=new OpenFileDialog{Title="Choose a RetroArch core",Filter="RetroArch core|*_libretro.dll",InitialDirectory=RetroArchLibrary.Folder(source,"libretro_directory","cores")};if(d.ShowDialog(window)==true){cores.Add(new RetroCore{Path=d.FileName,Name=Path.GetFileNameWithoutExtension(d.FileName)});pick.Items.Refresh();pick.SelectedItem=cores.Last();}}));
  buttons.Children.Add(Button("Use core",()=>{var selected=pick.SelectedItem as RetroCore;if(selected==null||!File.Exists(selected.Path)){MessageBox.Show(window,"Choose an installed core first.");return;}result=selected.Path;window.DialogResult=true;}));
  buttons.Children.Add(Button("Cancel",()=>window.Close()));window.ShowDialog();return result;
 }
 static Button Button(string title,Action action){var b=new Button{Content=title,Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,0)};b.Click+=delegate{try{action();}catch(Exception e){MessageBox.Show(e.Message,"RetroArch");}};return b;}
 public static void AddGame(MainWindow owner){CreateAddGame(owner).ShowDialog();}
 public static Window CreateAddGame(MainWindow owner){
  var existing=owner.Store.Data.Sources.FirstOrDefault(s=>s.Emulator=="RetroArch");
  var initial=existing??GameSources.Discover(owner.Store).FirstOrDefault(s=>s.Emulator=="RetroArch");
  var source=initial==null?new EmulatorSource{Emulator="RetroArch",Platform="Other"}:Store.Json.Deserialize<EmulatorSource>(Store.Json.Serialize(initial));
  var window=new Window{Owner=owner,Title="Add RetroArch Game",Width=680,Height=640,MaxHeight=SystemParameters.WorkArea.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Wheel.Brush("#D9DFE3")};
  var panel=new StackPanel{Margin=new Thickness(24)};window.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  Action<string> label=s=>panel.Children.Add(new TextBlock{Text=s,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,13,0,5)});
  label("RetroArch application");var executable=new TextBox{Text=source.Executable,Padding=new Thickness(7)};panel.Children.Add(executable);
  panel.Children.Add(Button("Choose RetroArch…",()=>{var d=new OpenFileDialog{Title="Choose RetroArch",Filter="RetroArch|retroarch.exe|Applications|*.exe"};if(d.ShowDialog(window)==true){executable.Text=d.FileName;source.Executable=d.FileName;GameSources.DetectConfig(source);}}));
  label("Game file");var content=new TextBox{Padding=new Thickness(7)};panel.Children.Add(content);
  label("Game title");var title=new TextBox{Padding=new Thickness(7)};panel.Children.Add(title);
  var pickFile=Button("Choose game…",()=>{var d=new OpenFileDialog{Title="Choose the game for this core",Filter="Game files|*.*"};if(d.ShowDialog(window)==true){content.Text=d.FileName;if(String.IsNullOrWhiteSpace(title.Text))title.Text=Path.GetFileNameWithoutExtension(d.FileName);}});panel.Children.Insert(5,pickFile);
  label("Core");var core=new TextBox{Text=source.CorePath,Padding=new Thickness(7)};panel.Children.Add(core);
  label("Platform");var platform=new ComboBox{ItemsSource=GameSources.Platforms,IsEditable=true,Text=source.Platform,Padding=new Thickness(7)};panel.Children.Add(platform);
  panel.Children.Insert(panel.Children.Count-2,Button("Choose core…",()=>{source.Executable=executable.Text.Trim().Trim('"');if(!File.Exists(source.Executable))throw new Exception("Choose RetroArch first.");string chosen=ChooseCore(window,source,core.Text);if(chosen!=null){core.Text=chosen;platform.Text=RetroArchLibrary.Platform(source,"",chosen);}}));
  var buttons=new WrapPanel{Margin=new Thickness(0,22,0,0)};panel.Children.Add(buttons);
  buttons.Children.Add(Button("Add game",()=>{
   source.Executable=Path.GetFullPath(executable.Text.Trim().Trim('"'));string file=Path.GetFullPath(content.Text.Trim().Trim('"')),chosen=RetroArchLibrary.Core(source,core.Text.Trim().Trim('"'));
   if(!File.Exists(source.Executable)||!source.Executable.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw new Exception("Choose the RetroArch application.");
   if(!File.Exists(file))throw new Exception("Choose an existing game file.");if(chosen=="")throw new Exception("Choose an installed RetroArch core.");
   if(String.IsNullOrWhiteSpace(title.Text)||String.IsNullOrWhiteSpace(platform.Text))throw new Exception("Enter the title and platform.");
   var saved=owner.Store.Data.Sources.FirstOrDefault(s=>s.Emulator=="RetroArch"&&String.Equals(s.Executable,source.Executable,StringComparison.OrdinalIgnoreCase));
   bool newSource=saved==null;if(newSource){GameSources.DetectConfig(source);saved=source;owner.Store.Data.Sources.Add(saved);}
   var previous=owner.Store.Data.Games.FirstOrDefault(g=>g.SourceId==saved.Id&&String.Equals(g.GamePath,file,StringComparison.OrdinalIgnoreCase));
   if(previous!=null){owner.Store.Data.Selected=previous.Id;owner.Store.Save();owner.Reload();window.DialogResult=true;return;}
   var game=new Game{Title=title.Text.Trim(),Platform=platform.Text.Trim(),Backend="RetroArch",Target=saved.Executable,SourceExecutable=saved.Executable,SourceId=saved.Id,GamePath=file,Origin=file,CorePath=chosen,CoreOverride=true,LaunchArguments=RetroArchLibrary.Arguments(saved,chosen,file),Cover=new CoverChoice{Emulator="RetroArch"}};
   owner.Store.Data.Excluded.Remove(GameSources.EntryKey(game));owner.Store.Data.Games.Add(game);owner.Store.Data.Selected=game.Id;owner.Store.FillArtwork(game);owner.Store.Save();owner.Reload();owner.Surface.ClearArt();window.DialogResult=true;
  }));buttons.Children.Add(Button("Cancel",()=>window.Close()));return window;
 }
}
}
