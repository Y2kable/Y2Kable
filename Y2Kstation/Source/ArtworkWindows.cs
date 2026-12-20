using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace Y2Kstation {
public class ArtworkPickerWindow:Window {
 readonly string folder;readonly CancellationTokenSource cancel=new CancellationTokenSource();readonly ObservableCollection<ArtworkItem> rows=new ObservableCollection<ArtworkItem>();
 readonly TextBlock status;readonly Button more,ok;readonly ListBox list;List<string> files=new List<string>();int position,unreadable;bool loading;string searchNotes="";
 public string SelectedPath;
 public ArtworkPickerWindow(Window owner,string root){folder=root;Owner=owner;Title="Choose artwork · Y2K Station";Width=760;Height=580;MinWidth=320;MinHeight=240;MaxHeight=SystemParameters.WorkArea.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Wheel.Brush("#D9DFE3");
  var panel=new DockPanel{Margin=new Thickness(16)};Content=panel;status=new TextBlock{Text="Searching images…",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};DockPanel.SetDock(status,Dock.Top);panel.Children.Add(status);
  var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(buttons,Dock.Bottom);panel.Children.Add(buttons);more=Ui.Button("Load more images",()=>LoadMore());buttons.Children.Add(more);more.IsEnabled=false;ok=Ui.Button("OK",()=>{var selected=list.SelectedItem as ArtworkItem;if(selected!=null){SelectedPath=selected.Path;DialogResult=true;}});ok.IsEnabled=false;buttons.Children.Add(ok);buttons.Children.Add(Ui.Button("Cancel",()=>Close()));
  list=new ListBox{ItemsSource=rows,HorizontalContentAlignment=HorizontalAlignment.Stretch};VirtualizingStackPanel.SetIsVirtualizing(list,true);VirtualizingStackPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
  list.ItemTemplate=(DataTemplate)XamlReader.Parse("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Grid Margin='6'><Grid.ColumnDefinitions><ColumnDefinition Width='108'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions><Image Source='{Binding Thumbnail}' Width='96' Height='80' Stretch='Uniform'/><StackPanel Grid.Column='1' VerticalAlignment='Center'><TextBlock Text='{Binding Name}' FontWeight='Bold' TextWrapping='Wrap'/><TextBlock Text='{Binding Location}' TextWrapping='Wrap'/><TextBlock Text='{Binding Size}' FontSize='11'/></StackPanel></Grid></DataTemplate>");panel.Children.Add(list);list.SelectionChanged+=delegate{ok.IsEnabled=list.SelectedItem!=null;};
  Closed+=delegate{cancel.Cancel();};Loaded+=async delegate{try{var errors=new List<string>();files=await BackgroundWork.Run(()=>LocalArtwork.ImageFiles(folder,errors,cancel.Token));if(cancel.IsCancellationRequested)return;searchNotes=errors.Count>0?" Search notes: "+String.Join("; ",errors.Take(3)):"";status.Text=(files.Count==0?"No supported image files were found in this folder or its subfolders.":files.Count+" image files found. Select a thumbnail, then OK.")+searchNotes;LoadMore();}catch(OperationCanceledException){}catch(Exception e){if(!cancel.IsCancellationRequested)status.Text="Could not search this folder: "+e.Message;}};
 }
 async void LoadMore(){if(loading||position>=files.Count||cancel.IsCancellationRequested)return;loading=true;more.IsEnabled=false;
  try{int end=Math.Min(position+100,files.Count);while(position<end){cancel.Token.ThrowIfCancellationRequested();string file=files[position++];try{var row=await BackgroundWork.Run(()=>LocalArtwork.Read(file,folder));if(cancel.IsCancellationRequested)return;rows.Add(row);}catch(OperationCanceledException){throw;}catch{unreadable++;}}
   status.Text=rows.Count+" images shown · "+(files.Count-position)+" remaining"+(unreadable>0?" · "+unreadable+" corrupt or unsupported images skipped (WebP requires a Windows decoder).":". Select an image, then OK.");if(rows.Count==0&&position==files.Count)status.Text="Image files were found, but Windows could not decode them. They may be corrupt or require an image codec.";
   status.Text+=searchNotes;
  }catch(OperationCanceledException){}finally{loading=false;more.IsEnabled=position<files.Count&&!cancel.IsCancellationRequested;}}
}
public class CoverArtWindow:Window {
 readonly MainWindow owner;readonly Store store;readonly ComboBox games;readonly Image preview;readonly TextBlock status,location;readonly Button save;readonly WrapPanel actions;readonly TextBox matchKey;
 Game selected;CoverChoice draft;CoverResult result;bool dirty,loading,closed;int request;
 public CoverArtWindow(MainWindow parent){owner=parent;store=parent.Store;Owner=parent;Title="Cover Art · Y2K Station";Width=760;Height=570;MinWidth=340;MinHeight=270;MaxHeight=SystemParameters.WorkArea.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Wheel.Brush("#D9DFE3");
  var root=new DockPanel{Margin=new Thickness(18)};Content=root;var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);header.Children.Add(new TextBlock{Text="Cover Art",FontSize=26,Margin=new Thickness(0,0,0,8)});games=new ComboBox{ItemsSource=store.Data.Games,Padding=new Thickness(7)};header.Children.Add(games);
  var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);footer.Children.Add(Ui.Button("Cancel",()=>Close()));save=Ui.Button("Save",SaveChoice);footer.Children.Add(save);
  var body=new StackPanel();root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});actions=new WrapPanel{Margin=new Thickness(0,12,0,8)};body.Children.Add(actions);
  actions.Children.Add(Ui.Button("Find Artwork Automatically",Find));actions.Children.Add(Ui.Button("Browse Folder",()=>Browse(false)));actions.Children.Add(Ui.Button("Choose Image",ChooseImage));actions.Children.Add(Ui.Button("Y2K Station Covers",()=>Browse(true)));
  preview=new Image{Height=220,Stretch=Stretch.Uniform};body.Children.Add(new Border{Background=Wheel.Brush("#14283D"),Padding=new Thickness(10),Child=preview});status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,4)};body.Children.Add(status);location=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=11};body.Children.Add(location);
  var advanced=new Expander{Header="Optional artwork match",Margin=new Thickness(0,10,0,0)};body.Children.Add(advanced);var options=new StackPanel();advanced.Content=options;options.Children.Add(new TextBlock{Text="Game ID or cover filename (without extension)",TextWrapping=TextWrapping.Wrap});matchKey=new TextBox{Margin=new Thickness(0,4,0,0)};options.Children.Add(matchKey);
  games.SelectionChanged+=delegate{if(loading)return;var next=games.SelectedItem as Game;if(next==selected)return;if(dirty&&MessageBox.Show(this,"Discard unsaved artwork changes?",Title,MessageBoxButton.YesNo)!=MessageBoxResult.Yes){loading=true;games.SelectedItem=selected;loading=false;return;}selected=next;LoadSaved();};
  games.SelectedItem=store.Data.Games.FirstOrDefault(g=>parent.Current!=null&&g.Id==parent.Current.Id)??store.Data.Games.FirstOrDefault();if(selected==null){status.Text="Add a game to choose its artwork.";actions.IsEnabled=save.IsEnabled=false;}Closed+=delegate{closed=true;request++;};
 }
 void LoadSaved(){request++;dirty=false;if(selected==null)return;Covers.Migrate(selected);draft=selected.Cover.Copy();matchKey.Text=draft.MatchKey;result=new CoverResult{Path=File.Exists(selected.Art)?selected.Art:"",Message="Current saved artwork. Choose an action above to change it."};ShowResult();}
 void ShowResult(){preview.Source=null;status.Text=result.Message;location.Text=result.Found?result.Path:"";if(result.Found)try{preview.Source=ArtFinder.Decode(result.Path);}catch(Exception e){status.Text="Could not preview image: "+e.Message;}save.IsEnabled=dirty;}
 async void Find(){if(selected==null)return;int ticket=++request;var game=selected;var choice=new CoverChoice{Mode="auto",Emulator=draft.Emulator,MatchKey=matchKey.Text.Trim()};actions.IsEnabled=save.IsEnabled=false;status.Text="Looking for local artwork…";
  try{var found=await BackgroundWork.Run(()=>Covers.Resolve(store,game,choice));if(closed||ticket!=request)return;draft=choice;result=found;dirty=true;ShowResult();}catch(Exception e){if(!closed)status.Text="Could not search artwork: "+e.Message;}finally{if(!closed)actions.IsEnabled=true;}}
 void Browse(bool own){if(selected==null)return;string path=own?Path.Combine(store.Root,"Covers"):FolderPicker.Show(this,"Choose a folder to search for artwork",LocalArtwork.InitialFolder(store,selected));if(path==null)return;Directory.CreateDirectory(own?path:Path.Combine(store.Root,"Covers"));var picker=new ArtworkPickerWindow(this,path);if(picker.ShowDialog()==true)Choose(picker.SelectedPath);}
 void ChooseImage(){if(selected==null)return;var dialog=new OpenFileDialog{Title="Choose Image",Filter=LocalArtwork.Filter,InitialDirectory=LocalArtwork.InitialFolder(store,selected)};if(dialog.ShowDialog(this)==true)Choose(dialog.FileName);}
 void Choose(string path){try{ArtFinder.Decode(path);request++;draft=new CoverChoice{Mode="image",Location=path,Emulator=selected.Cover.Emulator,MatchKey=matchKey.Text.Trim()};result=new CoverResult{Path=path,Message="Selected image. Save to keep it for this game."};dirty=true;ShowResult();}catch(Exception e){MessageBox.Show(this,"Could not open this image: "+e.Message,Title);}}
 void SaveChoice(){if(selected==null||!dirty||result==null)return;if(!result.Found&&MessageBox.Show(this,"No artwork was found. Use the generic disc or cartridge until artwork is available?",Title,MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
  try{Covers.Apply(store,selected,draft,result);dirty=false;owner.Surface.ClearArt();DialogResult=true;}catch(Exception e){MessageBox.Show(this,"Could not save artwork: "+e.Message,Title);}}
}
}
