using System.IO;using System.IO.Pipes;using System.Diagnostics;using System.Text.Json;using System.Windows;using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
 private readonly CancellationTokenSource _settingsStop=new();
 private static string LocalOptionsPath=>Path.Combine(Path.GetDirectoryName(ScreenFitOptionsPath)!,"local-viewer.json");
 private void InitializeLocalSettings(){InitializeMusic();_=Task.Run(SettingsLoop);Closed+=(_,_)=>_settingsStop.Cancel();}
 private async Task SettingsLoop(){while(!_settingsStop.IsCancellationRequested)try{using var pipe=new NamedPipeServerStream("Y2Kable.Settings."+Environment.ProcessId,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);await pipe.WaitForConnectionAsync(_settingsStop.Token);using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_settingsStop.Token);timeout.CancelAfter(5000);using var reader=new StreamReader(pipe,leaveOpen:true);using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};var line=await reader.ReadLineAsync(timeout.Token);if(line is null||line.Length>32768)continue;using var json=JsonDocument.Parse(line);var command=json.RootElement.GetProperty("command").GetString();var result=command=="streams-manage"?await RequestStreamsManagement(json.RootElement):command is "offline-mode" or "offline-mode-status"?await RequestOfflineMode(json.RootElement,command=="offline-mode-status"):await Dispatcher.InvokeAsync(()=>SettingsCommand(command,json.RootElement));await writer.WriteLineAsync(JsonSerializer.Serialize(result));}catch(OperationCanceledException){}catch(Exception ex){Debug.WriteLine("Settings bridge: "+ex.Message);}}
 private async Task<object> RequestOfflineMode(JsonElement data,bool readOnly){
    try{var settings=ClientRuntime.LoadSettings()??throw new IOException("Pair this PC to your host first.");
        using var http=ClientRuntime.Configured(settings);http.Timeout=TimeSpan.FromMinutes(4);
        const string route="maintenance/offline-mode";
        if(readOnly){
            http.Timeout=TimeSpan.FromSeconds(5);
            using var state=await http.GetAsync(route,_settingsStop.Token);
            state.EnsureSuccessStatusCode();
            using var json=JsonDocument.Parse(await state.Content.ReadAsStringAsync());
            return new{ok=true,message=json.RootElement.GetProperty("enabled").GetBoolean()?"on":"off"};
        }
        var enabled=data.GetProperty("enabled").GetBoolean();
        var pin=data.GetProperty("pin").GetString();if(string.IsNullOrWhiteSpace(pin))return new{ok=false,error="Enter the host PIN."};
        using var response=await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http,route,new{pin,enabled});
        if(response.StatusCode==System.Net.HttpStatusCode.Forbidden)return new{ok=false,error="PIN not accepted. Check it and try again shortly."};
        if(!response.IsSuccessStatusCode)return new{ok=false,error="The host could not confirm Offline Mode. Check Maintenance on the host."};
        using var result=JsonDocument.Parse(await response.Content.ReadAsStringAsync());return new{ok=true,message=result.RootElement.GetProperty("message").GetString()};
    }catch(Exception){return new{ok=false,error="The host could not be reached to confirm this request."};}
 }
 private object SettingsCommand(string? command,JsonElement request){switch(command){
  case "theme-reload":return ReloadViewerTheme();
  case "status":return new{ok=true,edition="Client",screenFit=_screenFit,station=StationPath(),optical=LocalViewerOptions.Load(LocalOptionsPath),drives=LocalViewerOptions.Drives(),connection=(_connectionLost?"Disconnected — settings kept":"Connected")};
  case "screen-fit":Dispatcher.BeginInvoke(new Action(()=>{Activate();ShowScreenFit();}));return new{ok=true};
  case "station":if(request.TryGetProperty("path",out var selected)){var path=selected.GetString();if(path is null||!File.Exists(path)||!Path.GetFileName(path).Equals("Y2Kstation.exe",StringComparison.OrdinalIgnoreCase))return new{ok=false,error="Choose Y2Kstation.exe."};Directory.CreateDirectory(Path.GetDirectoryName(AuxSettingsPath)!);File.WriteAllText(AuxSettingsPath,JsonSerializer.Serialize(Path.GetFullPath(path)));}return new{ok=true};
  case "drive":var pathName=request.TryGetProperty("path",out var d)?d.GetString():null;var drive=LocalViewerOptions.Drives().SingleOrDefault(d=>d.Path==pathName);if(pathName is not null&&drive is null)return new{ok=false,error="Drive no longer available. Refresh drives."};new LocalViewerOptions(drive?.Path,drive?.Identity).Save(LocalOptionsPath);return new{ok=true};
  case "connection":Dispatcher.BeginInvoke(new Action(()=>{StopPlayback();new ConnectionWindow(true,()=>{}){Owner=this}.ShowDialog();EnforceCachedPolicy();if(!_bedtimeBlocked&&Channels.Length>0)PlayChannel(_channelIndex,skipPixelation:true);}));return new{ok=true};
  case "reset":Dispatcher.BeginInvoke(new Action(async()=>{_connectionLost=true;await ResetLocalConnectionAsync();})); return new{ok=true};
  default:return new{ok=false,error="Unknown settings action."};}}
 private void OpenLocalSettings()=>ClientSettingsLauncher.Open(this);
}
