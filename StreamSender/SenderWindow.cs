using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Y2Kable.LanStream;
using Forms=System.Windows.Forms;

namespace Y2Kable.StreamSender;
public sealed class SenderWindow:Window {
 readonly string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Y2Kable Stream Sender");
 SenderSettings settings;readonly ComboBox mode=Combo(),sources=Combo(),sizes=Combo(),fps=Combo(),encoders=Combo(),profiles=Combo(),pictureMode=Combo();
 readonly TextBox name=Input();readonly DataGrid receivers=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,SelectionMode=DataGridSelectionMode.Single,SelectionUnit=DataGridSelectionUnit.FullRow,MinHeight=100,Height=150,HeadersVisibility=DataGridHeadersVisibility.Column,Background=Dark,Foreground=Brushes.White,RowBackground=Dark,AlternatingRowBackground=new SolidColorBrush(Color.FromRgb(39,45,50)),GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=Brushes.DimGray,BorderBrush=Brushes.Gray};readonly CheckBox audio=new(){Content="Send system audio (includes other apps)",Foreground=Brushes.White,IsChecked=true,Margin=new(0,8,0,8)};
 readonly TextBlock status=Text("Choose what to broadcast and a receiver."),details=Text("");
 readonly TextBlock selectedSource=Text("Choose an application or display below.");
 readonly Button start,apply;readonly Forms.NotifyIcon tray;CancellationTokenSource? streaming;SenderPipeline? pipeline;bool exiting,refreshingReceivers,discovering,restoring,restoringPicture,initialized,refreshingSources;
 readonly ReceiverDirectory directory;readonly System.Windows.Threading.DispatcherTimer discoveryTimer=new(){Interval=TimeSpan.FromSeconds(5)};
 readonly SemaphoreSlim transitions=new(1);readonly CancellationTokenSource lifetime=new();Task runTask=Task.CompletedTask;
 ReceiverAdvertisement[] available=[];

 readonly System.Collections.Generic.List<Control> configuration=[];
 static SolidColorBrush Dark=>new(Color.FromRgb(48,54,59));
 static TextBlock Text(string value)=>new(){Text=value,Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,6)};
 static TextBox Input()=>new(){MinHeight=30,Padding=new(6,3,6,3),Foreground=Brushes.White,Background=Dark,BorderBrush=Brushes.Gray};
 static ComboBox Combo()=>new(){MinHeight=30,Foreground=Brushes.Black,Background=Brushes.LightGray,Margin=new(0,2,0,4),HorizontalContentAlignment=HorizontalAlignment.Stretch};
 Button Button(string title,Action action){var b=new Button{Content=title,Style=(Style)FindResource("AdminSilverButton"),Padding=new(14,7,14,7),Margin=new(0,4,8,4)};b.Click+=(_,_)=>action();configuration.Add(b);return b;}
 public SenderWindow(string? dataRoot=null,bool autoDiscover=true){
  if(dataRoot is not null)root=dataRoot;
  settings=SenderSettings.Load(root);directory=new(settings.Hosts,ClientHostConnections.Load);
  if(settings.PreferredReceiver is null&&settings.Receivers.Length==1)settings=settings with{PreferredReceiver=settings.Receivers[0].Receiver};
  Title="Y2Kable Stream Sender";Background=Dark;Foreground=Brushes.White;FontFamily=new("Arial");FontSize=14;
  var area=SystemParameters.WorkArea;Width=Math.Min(720,area.Width);Height=Math.Min(790,area.Height);MinWidth=Math.Min(420,area.Width);MinHeight=Math.Min(320,area.Height);WindowStartupLocation=WindowStartupLocation.CenterScreen;
  var layout=new DockPanel{Background=Dark};var heading=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(16,8,16,8)};
  heading.Children.Add(new Image{Source=new BitmapImage(new Uri("pack://application:,,,/Assets/Y2Kable.png")),Width=130,Height=65,Margin=new(0,0,18,0)});
  heading.Children.Add(new TextBlock{Text="STREAM SENDER",FontSize=24,FontWeight=FontWeights.Bold,Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center});
  var header=new Border{Child=heading,Background=new LinearGradientBrush(Color.FromRgb(163,169,173),Color.FromRgb(93,101,107),90)};DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
  var panel=new StackPanel{Margin=new(16,10,16,16)};layout.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});Content=layout;
  void Field(string label,UIElement control){panel.Children.Add(Text(label));panel.Children.Add(control);}
  mode.ItemsSource=new[]{"Running Application","Entire Display"};mode.SelectedIndex=0;mode.SelectionChanged+=(_,_)=>RefreshSources();
  Field("Capture mode",mode);Field("Application / display to broadcast",sources);panel.Children.Add(selectedSource);
  pictureMode.ItemsSource=new[]{"Original","Crop to 4:3"};pictureMode.SelectedIndex=0;
  sources.SelectionChanged+=(_,_)=>{if(!refreshingSources){RestorePicture();UpdateSelectedSource();}};pictureMode.SelectionChanged+=(_,_)=>RememberPicture();
  Field("Picture",pictureMode);panel.Children.Add(Text("Crop to 4:3 keeps the center of the picture and removes the sides or top and bottom before streaming. The choice is remembered for this source. Use Apply changes to update a running stream."));
  panel.Children.Add(Button("Refresh applications / displays",RefreshSources));
  name.Text="Gaming PC";Field("Stream name",name);Field("Send to",receivers);
  receivers.Columns.Add(new DataGridTextColumn{Header="Y2Kable session",Binding=new System.Windows.Data.Binding("Name"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
  receivers.Columns.Add(new DataGridTextColumn{Header="PC",Binding=new System.Windows.Data.Binding("ComputerName"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
  receivers.Columns.Add(new DataGridTextColumn{Header="Status",Binding=new System.Windows.Data.Binding("Status"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
  var rowStyle=new Style(typeof(DataGridRow));rowStyle.Setters.Add(new Setter(DataGridRow.ForegroundProperty,Brushes.White));
  var selected=new Trigger{Property=DataGridRow.IsSelectedProperty,Value=true};selected.Setters.Add(new Setter(DataGridRow.BackgroundProperty,new SolidColorBrush(Color.FromRgb(29,70,113))));rowStyle.Triggers.Add(selected);receivers.RowStyle=rowStyle;
  var cellStyle=new Style(typeof(DataGridCell));cellStyle.Setters.Add(new Setter(DataGridCell.ForegroundProperty,Brushes.White));cellStyle.Setters.Add(new Setter(DataGridCell.BackgroundProperty,Brushes.Transparent));receivers.CellStyle=cellStyle;
  receivers.SelectionChanged+=(_,_)=>ReceiverSelected();
  var refreshButton=Button("Refresh receivers",()=>_=Discover());configuration.Remove(refreshButton);panel.Children.Add(refreshButton);
  panel.Children.Add(Text("Choose a PC once. Sender remembers it and reconnects automatically. Select AUX 3 on that PC to watch."));
  var basic=new Grid();basic.ColumnDefinitions.Add(new());basic.ColumnDefinitions.Add(new());sizes.ItemsSource=new[]{"640 × 480 (4:3)","854 × 480 (16:9)","1280 × 720 (16:9)","1920 × 1080 (16:9)"};sizes.SelectedIndex=0;fps.ItemsSource=new[]{"60 FPS","30 FPS"};fps.SelectedIndex=0;sizes.Margin=new(0,2,8,4);Grid.SetColumn(fps,1);basic.Children.Add(sizes);basic.Children.Add(fps);Field("Stream resolution / frame rate",basic);panel.Children.Add(audio);
  var advanced=new StackPanel();encoders.ItemsSource=new[]{"Auto","h264_nvenc","h264_qsv","h264_amf","libx264"};encoders.SelectedIndex=0;advanced.Children.Add(Text("Encoder"));advanced.Children.Add(encoders);advanced.Children.Add(Text("Auto tries hardware encoding first. If a game cannot be captured, select Entire Display. The controller stays connected to the gaming PC."));panel.Children.Add(new Expander{Header="Advanced",Foreground=Brushes.White,Content=advanced,Margin=new(0,6,0,8)});
  start=Button("Start stream",Toggle);configuration.Remove(start);configuration.AddRange([mode,sources,pictureMode,sizes,fps,encoders,profiles,name,audio]);var actions=new WrapPanel();actions.Children.Add(start);apply=Button("Apply changes",ApplyChanges);configuration.Remove(apply);actions.Children.Add(apply);panel.Children.Add(actions);panel.Children.Add(Text("Settings stay editable while connected. Apply changes restarts the stream with your new choices."));panel.Children.Add(status);panel.Children.Add(details);
  Field("Saved profiles",profiles);var saved=new WrapPanel();saved.Children.Add(Button("Save profile",SaveProfile));saved.Children.Add(Button("Load profile",LoadProfile));saved.Children.Add(Button("Remove profile",RemoveProfile));panel.Children.Add(saved);RefreshProfiles();
  tray=new Forms.NotifyIcon{Text="Y2Kable Stream Sender",Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??System.Drawing.SystemIcons.Application,Visible=true};var menu=new Forms.ContextMenuStrip();menu.Items.Add("Open Stream Sender",null,(_,_)=>Dispatcher.Invoke(Restore));menu.Items.Add("Stop stream",null,(_,_)=>Dispatcher.Invoke(()=>Stop()));menu.Items.Add("Exit",null,(_,_)=>Dispatcher.Invoke(()=>{exiting=true;Close();}));tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(Restore);
  Closing+=(_,e)=>{if(!exiting&&streaming is not null){e.Cancel=true;Hide();return;}Stop(false);lifetime.Cancel();discoveryTimer.Stop();tray.Visible=false;tray.Dispose();menu.Dispose();};
  StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized&&streaming is not null)Hide();};Loaded+=async(_,_)=>{if(initialized)return;initialized=true;RefreshSources();if(settings.LastProfile is {} last){ApplyProfile(last);RestorePicture();}UpdateReceiverRows();if(settings.ResumeRequested&&settings.LastProfile is {} resume&&settings.PreferredReceiver is not null)await StartRemembered(resume);if(autoDiscover&&!lifetime.IsCancellationRequested){await Discover();if(!lifetime.IsCancellationRequested)discoveryTimer.Start();}};
  discoveryTimer.Tick+=async(_,_)=>await Discover();
 }
 public void ExitForUpdate(){exiting=true;Close();}
 string Mode=>mode.SelectedIndex==1?"Display":"Application";
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool ShowWindow(nint handle,int command);
 public void Restore(){if(exiting)return;Show();WindowState=WindowState.Normal;ShowWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle,9);Activate();Focus();}
 void UpdateSelectedSource(){selectedSource.Text=sources.SelectedItem is CaptureSource source
  ? "Selected: "+source.Name+(source.Handle==0?" (not currently available; waiting for this source)":"")
  : Mode=="Application"?"Choose the application you want to broadcast. Open it first, then refresh if it is missing.":"Choose the display you want to broadcast.";}
 CaptureSource RememberedSource(StreamProfile p)=>new(p.Mode,p.SourceId,p.SourceName,0,0,0);
 void RefreshSources(){var selected=sources.SelectedItem as CaptureSource;refreshingSources=true;try{
  var list=Sources.List(Mode);CaptureSource? choice=null;
  if(selected?.Mode==Mode){choice=list.FirstOrDefault(s=>s.Handle==selected.Handle&&s.Id==selected.Id)??list.FirstOrDefault(s=>s.Id==selected.Id&&s.Name==selected.Name);
   var matches=list.Where(s=>s.Id==selected.Id).ToArray();choice??=matches.Length==1?matches[0]:null;
   if(choice is null){choice=selected with{Handle=0,Width=0,Height=0};list=list.Append(choice).ToArray();}}
  sources.ItemsSource=list;sources.SelectedItem=choice;
 }catch(Exception ex){status.Text=ex.Message;}finally{refreshingSources=false;RestorePicture();UpdateSelectedSource();}}
 void ApplyChanges(){try{var p=Draft();settings=settings with{LastProfile=p,PreferredReceiver=(ReceiverAdvertisement)receivers.SelectedItem};settings.Save(root);
  if(settings.ResumeRequested){_=StartRemembered(p);}else status.Text="Choices saved. Select Start stream when ready.";
 }catch(Exception ex){status.Text=ex.Message;}}
 async Task Discover(){if(discovering||lifetime.IsCancellationRequested)return;discovering=true;try{
  available=await directory.Discover(lifetime.Token,settings.PreferredReceiver);if(exiting||lifetime.IsCancellationRequested)return;
  var preferred=settings.PreferredReceiver;var current=available.FirstOrDefault(r=>r.Id==preferred?.Id);
  settings=settings with{Hosts=directory.Hosts,PreferredReceiver=current??preferred};settings.Save(root);UpdateReceiverRows();
  if(streaming is null)status.Text=available.Length==0?directory.Status:settings.PreferredReceiver is null?"Choose a receiver below. Your selection will be remembered.":"Ready for "+settings.PreferredReceiver.Name+". Starting here will not change its input.";
 }catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}catch(Exception ex){if(streaming is null)status.Text=ex.Message;}finally{discovering=false;}}
 void UpdateReceiverRows(){refreshingReceivers=true;try{
  var rows=available.Select(r=>r.Version<2?r with{Status="Update receiver"}:r).ToList();
  if(settings.PreferredReceiver is {} saved&&!rows.Any(r=>r.Id==saved.Id))rows.Add(saved with{Online=false,Status="Offline · remembered"});
  receivers.ItemsSource=rows;receivers.SelectedItem=rows.FirstOrDefault(r=>r.Id==settings.PreferredReceiver?.Id);
 }finally{refreshingReceivers=false;}}
 void ReceiverSelected(){if(refreshingReceivers||restoring||receivers.SelectedItem is not ReceiverAdvertisement receiver)return;
  var changed=settings.PreferredReceiver?.Id!=receiver.Id;settings=settings with{PreferredReceiver=receiver,LastProfile=settings.LastProfile is {} p?p with{ReceiverId=receiver.Id}:null};SaveSettings();
  if(changed&&streaming is not null&&settings.LastProfile is {} last)_=StartRemembered(last);
 }
 void RestorePicture(){
  if(restoring||sources.SelectedItem is not CaptureSource source)return;
  var saved=settings.PicturePreferences.FirstOrDefault(p=>p.Mode==source.Mode&&p.SourceId==source.Id&&p.SourceName==source.Name);
  var matches=settings.PicturePreferences.Where(p=>p.Mode==source.Mode&&p.SourceId==source.Id).ToArray();
  saved??=matches.Length==1?matches[0]:null;
  bool crop=saved?.Crop43??(settings.LastProfile is {} last&&last.Mode==source.Mode&&last.SourceId==source.Id&&last.SourceName==source.Name&&last.Crop43);
  restoringPicture=true;try{pictureMode.SelectedIndex=crop?1:0;}finally{restoringPicture=false;}
 }
 void RememberPicture(){
  if(restoring||restoringPicture||sources.SelectedItem is not CaptureSource source)return;
  var preference=new SenderPicturePreference(source.Mode,source.Id,source.Name,pictureMode.SelectedIndex==1);
  settings=settings with{PicturePreferences=settings.PicturePreferences.Where(p=>!(p.Mode==source.Mode&&p.SourceId==source.Id&&p.SourceName==source.Name)).Append(preference).ToArray()};SaveSettings();
 }
 void SaveSettings(){try{settings.Save(root);}catch(Exception ex){status.Text="Could not save Sender preferences: "+ex.Message;}}
 StreamProfile Draft(){if(sources.SelectedItem is not CaptureSource source)throw new IOException("Choose an application or display.");if(receivers.SelectedItem is not ReceiverAdvertisement receiver)throw new IOException("Choose a receiver.");var dimensions=sizes.SelectedIndex switch{1=>(854,480),2=>(1280,720),3=>(1920,1080),_=>(640,480)};var p=new StreamProfile(name.Text.Trim(),Mode,source.Id,source.Name,receiver.Id,dimensions.Item1,dimensions.Item2,fps.SelectedIndex==0?60:30,audio.IsChecked==true,encoders.SelectedItem as string??"Auto"){Crop43=pictureMode.SelectedIndex==1};p.Validate();return p;}
 void Toggle(){if(streaming is not null){Stop();return;}try{var p=Draft();settings=settings with{LastProfile=p,PreferredReceiver=(ReceiverAdvertisement)receivers.SelectedItem,ResumeRequested=true};settings.Save(root);_=StartRemembered(p);}catch(Exception ex){status.Text=ex.Message;}}
 async Task StartRemembered(StreamProfile profile){await transitions.WaitAsync();try{
  streaming?.Cancel();await runTask;if(exiting||lifetime.IsCancellationRequested||!settings.ResumeRequested)return;
  profile=settings.LastProfile??profile;if(settings.PreferredReceiver is null)return;
  streaming=new();start.Content="Stop stream";runTask=Run(profile,streaming);
 }finally{transitions.Release();}}
 async Task Run(StreamProfile profile,CancellationTokenSource request){try{
  while(!request.IsCancellationRequested){var receiver=settings.PreferredReceiver;if(receiver is null||receiver.Id!=profile.ReceiverId)break;
   string epoch="",usedEpoch="";nint capturingHandle=0;int capturingWidth=0,capturingHeight=0;
   try{status.Text="Connecting to "+receiver.Name+"…";
    if(Sources.Resolve(profile.Mode,profile.SourceId,profile.SourceName) is {} initialSource)profile=SenderPipeline.WithSourceSize(profile,initialSource);
    using var connection=await SenderConnection.Connect(receiver,settings.Id,profile,request.Token);var state=connection.LastStatus;
    while(!request.IsCancellationRequested){
     if(state.Active){var source=Sources.Resolve(profile.Mode,profile.SourceId,profile.SourceName);
      if(source is null){await ClearPipeline();epoch="";status.Text="Waiting for "+profile.SourceName+" to return.";}
      else if(epoch!=state.Epoch||pipeline is null||capturingHandle!=source.Handle||capturingWidth!=source.Width||capturingHeight!=source.Height){
       await ClearPipeline();var sized=SenderPipeline.WithSourceSize(profile,source);if(usedEpoch==state.Epoch||sized.ContentWidth!=profile.ContentWidth||sized.ContentHeight!=profile.ContentHeight){profile=sized;state=await connection.Prepare(profile,request.Token);epoch="";continue;}
       pipeline=new(profile,source,receiver,state,Path.Combine(root,"sender.log"));var current=pipeline;
       current.Changed+=message=>Dispatcher.BeginInvoke(()=>{if(pipeline==current)details.Text=message;});current.Start();epoch=state.Epoch;capturingHandle=source.Handle;capturingWidth=source.Width;capturingHeight=source.Height;usedEpoch=state.Epoch;
       status.Text="Streaming "+profile.SourceName+" to "+receiver.Name;tray.Text="Y2Kable Stream Sender: streaming";
      }
      if(pipeline?.Completion.IsCompleted==true){await pipeline.Completion;throw new IOException("Capture interrupted. Reconnecting automatically.");}
     }else{await ClearPipeline();epoch="";status.Text="Ready to send "+profile.SourceName+" to "+receiver.Name+". Select AUX 3 there to watch.";details.Text="Capture and encoding are paused.";tray.Text="Y2Kable Stream Sender: waiting for AUX 3";}
     await Task.Delay(500,request.Token);state=await connection.Poll(request.Token);
    }
   }catch(OperationCanceledException)when(request.IsCancellationRequested){break;}
   catch(Exception ex){status.Text="Waiting for "+receiver.Name+". "+ex.Message;details.Text="Your receiver and source are remembered. Reconnecting automatically.";tray.Text="Y2Kable Stream Sender: reconnecting";}
   finally{await ClearPipeline();}
   await Task.Delay(3000,request.Token);
  }
 }catch(OperationCanceledException)when(request.IsCancellationRequested){}finally{
  await ClearPipeline();if(streaming==request){streaming=null;tray.Text="Y2Kable Stream Sender: stopped";start.Content="Start stream";}request.Dispose();
 }}
 async Task ClearPipeline(){var previous=pipeline;pipeline=null;if(previous is null)return;previous.Dispose();try{await previous.Completion.WaitAsync(TimeSpan.FromSeconds(3));}catch(Exception ex)when(ex is IOException or OperationCanceledException or TimeoutException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException or InvalidOperationException){} }
 void Stop(bool clearIntent=true){if(clearIntent){settings=settings with{ResumeRequested=false};SaveSettings();}streaming?.Cancel();pipeline?.Dispose();status.Text="Stream stopped.";details.Text="";}
 void RefreshProfiles(){profiles.ItemsSource=settings.Profiles.Select(p=>p.Name).ToArray();}
 void SaveProfile(){try{var p=Draft();settings=settings with{Profiles=settings.Profiles.Where(x=>x.Name!=p.Name).Append(p).ToArray()};settings.Save(root);RefreshProfiles();profiles.SelectedItem=p.Name;status.Text="Profile saved.";}catch(Exception ex){status.Text=ex.Message;}}
 void LoadProfile(){if(profiles.SelectedItem is not string title)return;ApplyProfile(settings.Profiles.First(x=>x.Name==title));RememberPicture();status.Text=settings.ResumeRequested?"Profile loaded. Select Apply changes to use it.":"Profile loaded. Start when ready.";}
 void ApplyProfile(StreamProfile p){restoring=true;try{
  name.Text=p.Name;mode.SelectedIndex=p.Mode=="Display"?1:0;RefreshSources();var list=Sources.List(Mode);var matches=list.Where(x=>x.Id==p.SourceId).ToArray();var choice=matches.FirstOrDefault(x=>x.Name==p.SourceName)??(matches.Length==1?matches[0]:null);
  if(choice is null&&!string.IsNullOrWhiteSpace(p.SourceId)){choice=RememberedSource(p);list=list.Append(choice).ToArray();}sources.ItemsSource=list;sources.SelectedItem=choice;
  var receiver=available.FirstOrDefault(x=>x.Id==p.ReceiverId)??settings.Receivers.Select(x=>x.Receiver).FirstOrDefault(x=>x.Id==p.ReceiverId);
  if(receiver is not null)settings=settings with{PreferredReceiver=receiver};UpdateReceiverRows();sizes.SelectedIndex=p.Width switch{854=>1,1280=>2,1920=>3,_=>0};fps.SelectedIndex=p.Fps==60?0:1;audio.IsChecked=p.Audio;encoders.SelectedItem=p.Encoder;pictureMode.SelectedIndex=p.Crop43?1:0;
 }finally{restoring=false;UpdateSelectedSource();}}
 void RemoveProfile(){if(profiles.SelectedItem is not string title)return;settings=settings with{Profiles=settings.Profiles.Where(p=>p.Name!=title).ToArray()};settings.Save(root);RefreshProfiles();}
}
