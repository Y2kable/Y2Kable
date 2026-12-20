using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Y2Kable.Core;
using Y2Kable.Presentation;
namespace Y2Kable.AdminTools;

public sealed class MusicChannelEditor : StackPanel
{
 const string LibraryType="Media Library", MusicType="Music", IptvType="IPTV", WeatherType="WeatherStar 4000+", ArchiveType="Internet Archive";
 readonly ComboBox type=new(){ItemsSource=new[]{LibraryType,MusicType,IptvType,WeatherType,ArchiveType},Foreground=Brushes.Black,Margin=new(0,5,0,8)};
 readonly StackPanel music=new();
 readonly TextBox description=new(){AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Height=72,MaxLength=4000,Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromRgb(32,37,42)),Padding=new(8),Margin=new(0,4,0,8)};
 readonly ObservableCollection<Row> rows=[];
 readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue};
 readonly MusicScreenVisual preview=new(){Height=320};
 readonly ComboBox pattern=new(){ItemsSource=new[]{"Soft angles","Wide bands","Soft curves"},MinWidth=150,Foreground=Brushes.Black};
 readonly ComboBox gradient=new(){ItemsSource=new[]{"Diagonal","Horizontal","Vertical"},MinWidth=150,Foreground=Brushes.Black};
 readonly ChannelBrandingStore store;
 readonly DataGrid grid;
 MusicBroadcast? original; MusicAppearance appearance=new(); ImageSource? logo; byte[]? pendingLogo;
 readonly ComboBox playbackMode=new(){ItemsSource=new[]{"In Order","Auto Shuffle Every Airing"},Foreground=Brushes.Black};
 string channelName; bool loading;
 public event EventHandler? TypeChanged;
 public void SelectImport()=>type.SelectedItem="Import Custom Channel";
 public bool IsImport=>Equals(type.SelectedItem,"Import Custom Channel");
 public void AllowCustomImport()=>type.ItemsSource=new[]{LibraryType,MusicType,IptvType,WeatherType,ArchiveType,"Import Custom Channel"};
 public void SelectLibrary()=>type.SelectedItem=LibraryType;
 public bool IsMusic=>Equals(type.SelectedItem,MusicType);
 public bool IsIptv=>Equals(type.SelectedItem,IptvType);
 public bool IsArchive=>Equals(type.SelectedItem,ArchiveType);
 public bool IsWeather=>Equals(type.SelectedItem,WeatherType);
 public void SelectArchive()=>type.SelectedItem=ArchiveType;
 public void SelectWeather()=>type.SelectedItem=WeatherType;
 public void SelectIptv()=>type.SelectedItem=IptvType;
 public sealed class Row : INotifyPropertyChanged
 {
  public event PropertyChangedEventHandler? PropertyChanged;
  MusicTrack track=null!; bool include=true;
  public MusicTrack Track {get=>track;set=>track=value;}
  public bool Include {get=>include;set{include=value;Notify(nameof(Include));}}
  public string Source=>track.Archive is null?"Local":"Internet Archive";
  public string Title {get=>track.Title;set{track=track with{Title=value??""};Notify(nameof(Title));}}
  public string Artist {get=>track.Artist;set{track=track with{Artist=value??""};Notify(nameof(Artist));}}
  public string Album {get=>track.Album;set{track=track with{Album=value??""};Notify(nameof(Album));}}
  void Notify(string name)=>PropertyChanged?.Invoke(this,new(name));
 }
 public MusicChannelEditor(MusicBroadcast? value,ChannelBrandingStore? brandingStore=null,string name="Music channel")
 {
  store=brandingStore??new();channelName=name;
  Children.Add(new TextBlock{Text="CHANNEL TYPE",Margin=new(0,10,0,0)});Children.Add(type);Children.Add(music);
  music.Children.Add(new TextBlock{Text="CHANNEL DESCRIPTION",Margin=new(0,8,0,0)});music.Children.Add(description);
  music.Children.Add(new TextBlock{Text="Shown in the guide and Info for every playlist block.",TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue,Margin=new(0,0,0,8)});
  music.Children.Add(new TextBlock{Text="CHANNEL PREVIEW",Margin=new(0,8,0,8)});music.Children.Add(preview);
  Button ActionButton(string label,Action action){var b=new Button{Content=label,Padding=new(10,6,10,6),Margin=new(0,4,8,4)};b.SetResourceReference(StyleProperty,"AdminSilverButton");b.Click+=(_,_)=>action();return b;}
  void Color(bool accent){var picker=new BannerColorWheel(accent?appearance.Accent:appearance.Background){Owner=Window.GetWindow(this)};if(picker.ShowDialog()==true){appearance=accent?appearance with{Accent=picker.Selected}:appearance with{Background=picker.Selected};Render();}}
  var colors=new WrapPanel{Margin=new(0,8,0,8)};
  colors.Children.Add(ActionButton("Background color…",()=>Color(false)));colors.Children.Add(ActionButton("Accent color…",()=>Color(true)));
  colors.Children.Add(ActionButton("Choose logo…",ChooseLogo));colors.Children.Add(ActionButton("Remove logo",()=>{pendingLogo=null;logo=null;appearance=appearance with{Logo=null};Render();}));music.Children.Add(colors);
  var styles=new WrapPanel{Margin=new(0,0,0,12)};
  styles.Children.Add(new TextBlock{Text="Pattern",Margin=new(0,4,8,0)});styles.Children.Add(pattern);
  styles.Children.Add(new TextBlock{Text="Gradient",Margin=new(16,4,8,0)});styles.Children.Add(gradient);music.Children.Add(styles);
  pattern.SelectionChanged+=(_,_)=>{if(!loading&&pattern.SelectedItem is string p){appearance=appearance with{Pattern=p};Render();}};
  gradient.SelectionChanged+=(_,_)=>{if(!loading&&gradient.SelectedItem is string g){appearance=appearance with{Gradient=g};Render();}};
  music.Children.Add(new TextBlock{Text="Add songs, then edit their title, artist and album below. Each Guide block plays the checked songs once. Saved order and rotation changes take effect at the next block.",TextWrapping=TextWrapping.Wrap,Foreground=Brushes.LightSteelBlue});
  var actions=new WrapPanel();
  actions.Children.Add(ActionButton("Add music folder…",async()=>{var p=new OpenFolderDialog{Title="Choose music folder"};if(p.ShowDialog()==true)await Scan(()=>new MusicScanner().Scan(p.FolderName,Progress()));}));
  actions.Children.Add(ActionButton("Add music files…",async()=>{var p=new OpenFileDialog{Title="Choose music files",Multiselect=true,Filter="Music files|*.mp3;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.wav;*.wma;*.aiff;*.alac"};if(p.ShowDialog()==true)await Scan(()=>new MusicScanner().ScanFiles(p.FileNames,Progress()));}));
  actions.Children.Add(ActionButton("Add Internet Archive link…",()=>{
   var picker=new ArchiveMusicWindow{Owner=Window.GetWindow(this)};if(picker.ShowDialog()==true)Append(picker.Selected);
  }));
  actions.Children.Add(ActionButton("Move up",()=>Move(-1)));actions.Children.Add(ActionButton("Move down",()=>Move(1)));
  actions.Children.Add(ActionButton("Shuffle Here",ShuffleHere));
  music.Children.Add(new TextBlock{Text="PLAYBACK ORDER"});music.Children.Add(playbackMode);
  music.Children.Add(actions);music.Children.Add(status);
  grid=new DataGrid{ItemsSource=rows,CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,Height=220,Foreground=Brushes.White,HeadersVisibility=DataGridHeadersVisibility.Column,RowHeight=34,Margin=new(0,8,0,12)};
  grid.Columns.Add(new DataGridCheckBoxColumn{Header="Use",Binding=new Binding("Include"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=45});
  foreach(var field in new[]{"Title","Artist","Album"})grid.Columns.Add(new DataGridTextColumn{Header=field=="Title"?"Song":field,Binding=new Binding(field){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},EditingElementStyle=(Style)FindResource("AdminTableEditor"),MinWidth=120,Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
  grid.Columns.Add(new DataGridTextColumn{Header="Source",Binding=new Binding(nameof(Row.Source)),IsReadOnly=true,Width=105});
  grid.SelectionChanged+=(_,_)=>Render();music.Children.Add(grid);
  type.SelectionChanged+=(_,_)=>{
   music.Visibility=IsMusic?Visibility.Visible:Visibility.Collapsed;
   TypeChanged?.Invoke(this,EventArgs.Empty);
  };
  Load(value);
 }
 IProgress<string> Progress()=>new Progress<string>(s=>status.Text=s);
 async Task Scan(Func<Task<MusicTrack[]>> scan){IsEnabled=false;try{var tracks=await scan();Append(tracks);status.Text=$"{rows.Count} songs. Uncheck any songs you do not want to include.";Render();}catch(Exception ex){status.Text=ex.Message;}finally{IsEnabled=true;}}
 void Append(IEnumerable<MusicTrack> tracks){var known=rows.Select(r=>r.Track.Id).ToHashSet();foreach(var track in tracks.Where(t=>known.Add(t.Id)))Add(track);Render();}
 void Move(int offset){if(grid.SelectedItem is not Row row)return;int index=rows.IndexOf(row);int target=index+offset;if(target<0||target>=rows.Count)return;rows.Move(index,target);grid.SelectedItem=row;grid.ScrollIntoView(row);Render();}
 void ShuffleHere(){
  grid.CommitEdit();var enabled=rows.Where(r=>r.Include).ToArray();Random.Shared.Shuffle(enabled);
  for(int i=0,j=0;i<rows.Count;i++)if(rows[i].Include)rows[i]=enabled[j++];
  Render();
 }
 void Add(MusicTrack track){var row=new Row{Track=track,Include=track.Enabled};row.PropertyChanged+=(_,_)=>Render();rows.Add(row);}
 public void SetChannelName(string name){channelName=name;Render();}
 public void Load(MusicBroadcast? value){loading=true;original=value;description.Text=value?.Description??"";playbackMode.SelectedIndex=value?.AutoShuffle==true?1:0;pendingLogo=null;appearance=value?.Appearance??new();logo=null;if(appearance.Logo is string id){try{logo=Image(File.ReadAllBytes(store.Images.PathFor(id)));}catch{status.Text="The saved logo is unavailable. Choose it again or remove it.";}}rows.Clear();foreach(var t in value?.Tracks??[])Add(t);pattern.SelectedItem=appearance.Pattern;gradient.SelectedItem=appearance.Gradient;type.SelectedItem=value is null?LibraryType:MusicType;loading=false;Render();}
 static BitmapImage Image(byte[] data){var image=new BitmapImage();using var stream=new MemoryStream(data);image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();image.Freeze();return image;}
 void ChooseLogo(){var picker=new OpenFileDialog{Title="Choose channel logo",Filter="PNG image|*.png"};if(picker.ShowDialog()!=true)return;try{var data=File.ReadAllBytes(picker.FileName);if(data.Length>8*1024*1024)throw new IOException("Choose a PNG smaller than 8 MB.");var image=Image(data);pendingLogo=data;logo=image;Render();}catch(Exception ex){status.Text=ex.Message;}}
 void Render(){if(loading)return;var selected=rows.Where(r=>r.Include).ToArray();var index=grid?.SelectedItem is Row r?Array.IndexOf(selected,r):0;if(index<0)index=0;preview.Update(appearance,channelName,selected.ElementAtOrDefault(index)?.Track,selected.Length>0?selected[(index+1)%selected.Length].Track:null,logo);}
 public MusicBroadcast? Draft(){if(!IsMusic)return null;grid.CommitEdit(DataGridEditingUnit.Cell,true);grid.CommitEdit(DataGridEditingUnit.Row,true);var now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
  var draft=MusicBroadcast.Stage(original,new MusicBroadcast(now,rows.Select(r=>r.Track with{Enabled=r.Include}).ToArray()){
   Appearance=appearance,Description=description.Text.Trim(),AutoShuffle=playbackMode.SelectedIndex==1
  },now);if(pendingLogo is not null)draft=draft with{Appearance=appearance with{Logo=store.Images.Import(pendingLogo)}};return draft;}
}
