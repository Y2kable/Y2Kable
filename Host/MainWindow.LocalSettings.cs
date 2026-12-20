using System.IO;using System.IO.Pipes;using System.Diagnostics;using System.Text.Json;using System.Windows;using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
 private readonly CancellationTokenSource _settingsStop=new();
 private static string LocalOptionsPath=>Path.Combine(Path.GetDirectoryName(ScreenFitOptionsPath)!,"local-viewer.json");
 private void InitializeLocalSettings(){InitializeMusic();_=Task.Run(SettingsLoop);Closed+=(_,_)=>_settingsStop.Cancel();}
 private async Task SettingsLoop(){while(!_settingsStop.IsCancellationRequested)try{using var pipe=new NamedPipeServerStream("Y2Kable.Settings."+Environment.ProcessId,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);await pipe.WaitForConnectionAsync(_settingsStop.Token);using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_settingsStop.Token);timeout.CancelAfter(5000);using var reader=new StreamReader(pipe,leaveOpen:true);using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};var line=await reader.ReadLineAsync(timeout.Token);if(line is null||line.Length>8192)continue;using var json=JsonDocument.Parse(line);var command=json.RootElement.GetProperty("command").GetString();var result=await Dispatcher.InvokeAsync(()=>SettingsCommand(command,json.RootElement));await writer.WriteLineAsync(JsonSerializer.Serialize(result));}catch(OperationCanceledException){}catch(Exception ex){Debug.WriteLine("Settings bridge: "+ex.Message);}}
 private object SettingsCommand(string? command,JsonElement request){switch(command){
  case "theme-reload":return ReloadViewerTheme();
  case "status":return new{ok=true,edition="Y2Kable Host",screenFit=_screenFit,station=StationPath(),optical=LocalViewerOptions.Load(LocalOptionsPath),drives=LocalViewerOptions.Drives(),connection="Local host"};
  case "screen-fit":Dispatcher.BeginInvoke(new Action(()=>{Activate();ShowScreenFit();}));return new{ok=true};
  case "station":if(request.TryGetProperty("path",out var selected)){var path=selected.GetString();if(path is null||!File.Exists(path)||!Path.GetFileName(path).Equals("Y2Kstation.exe",StringComparison.OrdinalIgnoreCase))return new{ok=false,error="Choose Y2Kstation.exe."};Directory.CreateDirectory(Path.GetDirectoryName(AuxSettingsPath)!);File.WriteAllText(AuxSettingsPath,JsonSerializer.Serialize(Path.GetFullPath(path)));}return new{ok=true};
  case "drive":var pathName=request.TryGetProperty("path",out var d)?d.GetString():null;var drive=LocalViewerOptions.Drives().SingleOrDefault(d=>d.Path==pathName);if(pathName is not null&&drive is null)return new{ok=false,error="Drive no longer available. Refresh drives."};new LocalViewerOptions(drive?.Path,drive?.Identity).Save(LocalOptionsPath);return new{ok=true};
  case "connection":return new{ok=false,error="This is the server PC viewer. Its services are managed through Admin Tools."};
  case "reset":Dispatcher.BeginInvoke(new Action(()=>{if(!_auxActive&&!_onDemandPlaying&&Channels.Length>0)PlayChannel(_channelIndex,skipPixelation:true);})); return new{ok=true};
  default:return new{ok=false,error="Unknown settings action."};}}
 private void OpenLocalSettings(){try{var pointer=Path.Combine(Path.GetDirectoryName(ScreenFitOptionsPath)!,"settings-path.json");var path=File.Exists(pointer)?JsonSerializer.Deserialize<string>(File.ReadAllText(pointer)):null;path??=Path.Combine(AppContext.BaseDirectory,"Y2Ksettings","Y2Ksettings.exe");if(!File.Exists(path))throw new IOException("Install the complete Y2Kable update to add Y2Ksettings.");Process.Start(new ProcessStartInfo(path){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(path)!});}catch(Exception ex){MessageBox.Show(this,ex.Message,"Y2Ksettings");}}
}
