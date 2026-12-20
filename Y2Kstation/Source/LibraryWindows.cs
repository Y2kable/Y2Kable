using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Y2Kstation {
public static class BackgroundWork {
 public static Task<T> Run<T>(Func<T> work){var result=new TaskCompletionSource<T>();var thread=new Thread(()=>{try{result.SetResult(work());}catch(Exception e){result.SetException(e);}}){IsBackground=true};thread.SetApartmentState(ApartmentState.STA);thread.Start();return result.Task;}
}
public class ScanProgressWindow:Window {
 public Exception Failure;public string Errors="";public int Added;
 public ScanProgressWindow(Window owner,Action work){Owner=owner;Title="Scanning library";Width=450;Height=170;MinWidth=250;MinHeight=140;MaxHeight=SystemParameters.WorkArea.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;ResizeMode=ResizeMode.NoResize;
  var panel=new StackPanel{Margin=new Thickness(22)};Content=panel;panel.Children.Add(new TextBlock{Text="Finding games and local artwork\u2026",TextWrapping=TextWrapping.Wrap,FontSize=17});panel.Children.Add(new ProgressBar{IsIndeterminate=true,Height=12,Margin=new Thickness(0,20,0,0)});bool done=false;Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){if(!done)e.Cancel=true;};Loaded+=async delegate{try{await BackgroundWork.Run(()=>{work();return true;});}catch(Exception e){Failure=e;}finally{done=true;Close();}};
 }
 public static void Scan(MainWindow owner,Window host=null){
  host=host??owner;
  string errors="";int added=0;var progress=new ScanProgressWindow(host,()=>{added=owner.Store.Scan(out errors);});progress.ShowDialog();
  if(progress.Failure!=null){owner.Reload();MessageBox.Show(host,"Could not complete the scan: "+progress.Failure.Message,"Y2K Station");return;}
  foreach(var choice in owner.Store.PendingChoices.ToArray()){
   var dialog=new LaunchChoiceWindow(host,choice);if(dialog.ShowDialog()==true){LocalLibraries.Remember(choice,dialog.Selected,dialog.Skip);if(!dialog.Skip)added+=LocalLibraries.Apply(owner.Store,choice.Folder,dialog.Selected);}
  }
  owner.Store.Save();owner.Reload();owner.Surface.ClearArt();MessageBox.Show(host,"Added "+added+" game(s). Existing edits and artwork were kept."+(String.IsNullOrWhiteSpace(errors)?"":"\n\n"+errors),"Y2K Station");
 }
}
public class LaunchChoiceWindow:Window {
 public LibraryCandidate Selected;public bool Skip;
 public LaunchChoiceWindow(Window owner,LibraryAmbiguity choice){Owner=owner;Title="Choose a game launcher";Width=680;Height=430;MinWidth=320;MinHeight=240;MaxHeight=SystemParameters.WorkArea.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;
  var root=new DockPanel{Margin=new Thickness(18)};Content=root;var title=new TextBlock{Text="Which launcher should open "+choice.Title+"?",TextWrapping=TextWrapping.Wrap,FontSize=18,Margin=new Thickness(0,0,0,12)};DockPanel.SetDock(title,Dock.Top);root.Children.Add(title);
  var foot=new WrapPanel{Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);var list=new ListBox{ItemsSource=choice.Candidates};root.Children.Add(list);
  var use=Ui.Button("Use Selected",()=>{Selected=list.SelectedItem as LibraryCandidate;if(Selected!=null)DialogResult=true;});use.IsEnabled=false;list.SelectionChanged+=delegate{use.IsEnabled=list.SelectedItem!=null;};foot.Children.Add(use);
  foot.Children.Add(Ui.Button("Skip this game",()=>{Skip=true;DialogResult=true;}));foot.Children.Add(Ui.Button("Decide later",()=>Close()));
 }
}
public static class Ui {
 public static Button Button(string label,Action action){var button=new Button{Content=label,Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,4,8,4),MinHeight=30};button.Click+=delegate{try{action();}catch(Exception e){MessageBox.Show(e.Message,"Y2K Station");}};return button;}
}
public class AddLibraryWindow:Window {
 readonly MainWindow owner;readonly ListBox libraries;readonly ComboBox kind;readonly CheckBox recursive;bool loading;
 public AddLibraryWindow(MainWindow parent){owner=parent;Owner=parent;Title="Add Library \u00b7 Y2K Station";Width=760;Height=480;MinWidth=340;MinHeight=270;MaxHeight=SystemParameters.WorkArea.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Wheel.Brush("#D9DFE3");LocalLibraries.Migrate(owner.Store.Data,owner.Store.Root);
  var root=new DockPanel{Margin=new Thickness(20)};Content=root;var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);header.Children.Add(new TextBlock{Text="Libraries",FontSize=25});header.Children.Add(new TextBlock{Text="Choose a folder. Station looks for Steam, GOG, PC games and game shortcuts, including subfolders.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,12)});
  var foot=new StackPanel();DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);var opts=new WrapPanel();foot.Children.Add(opts);kind=new ComboBox{ItemsSource=new[]{"Automatic","Steam","Shortcuts","PC games"},Width=150,Margin=new Thickness(0,7,12,7)};opts.Children.Add(kind);recursive=new CheckBox{Content="Search subfolders",Margin=new Thickness(0,12,0,0)};opts.Children.Add(recursive);
  var row=new WrapPanel();foot.Children.Add(row);row.Children.Add(Ui.Button("Add folder\u2026",Add));row.Children.Add(Ui.Button("Scan Libraries",()=>ScanProgressWindow.Scan(owner,this)));row.Children.Add(Ui.Button("Remove folder",Remove));row.Children.Add(Ui.Button("Revisit skipped games",()=>{var f=libraries.SelectedItem as LibraryFolder;if(f!=null){f.Decisions.RemoveAll(d=>d.Skip);owner.Store.Save();ScanProgressWindow.Scan(owner,this);}}));row.Children.Add(Ui.Button("Close",()=>Close()));
  foot.Children.Add(new TextBlock{Text="Removing a folder stops scanning it. Existing games and files stay in place.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)});
  libraries=new ListBox();root.Children.Add(libraries);Refresh();libraries.SelectionChanged+=delegate{loading=true;var f=libraries.SelectedItem as LibraryFolder;kind.IsEnabled=recursive.IsEnabled=f!=null;if(f!=null){kind.SelectedItem=f.Kind;recursive.IsChecked=f.Recursive;}loading=false;};
  kind.SelectionChanged+=delegate{if(loading)return;var f=libraries.SelectedItem as LibraryFolder;if(f!=null&&kind.SelectedItem!=null){f.Kind=(string)kind.SelectedItem;owner.Store.Save();}};
  recursive.Click+=delegate{var f=libraries.SelectedItem as LibraryFolder;if(f!=null){f.Recursive=recursive.IsChecked==true;owner.Store.Save();}};
  Loaded+=delegate{Add();};
 }
 void Refresh(){libraries.ItemsSource=null;libraries.ItemsSource=owner.Store.Data.Libraries;}
 void Add(){string path=FolderPicker.Show(this,"Choose a game library folder");if(path==null)return;var folder=LocalLibraries.AddFolder(owner.Store.Data,path);owner.Store.Save();Refresh();libraries.SelectedItem=folder;ScanProgressWindow.Scan(owner,this);}
 void Remove(){var f=libraries.SelectedItem as LibraryFolder;if(f==null)return;owner.Store.Data.Libraries.Remove(f);owner.Store.Data.Folders.RemoveAll(p=>LocalLibraries.Same(p,f.Path));owner.Store.Data.SteamFolders.RemoveAll(p=>LocalLibraries.Same(p,f.Path)||LocalLibraries.Within(p,f.Path));owner.Store.Save();Refresh();}
}
}
