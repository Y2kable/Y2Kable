using System.Diagnostics;
using System.Text.Json;
namespace Y2Kable.LanStream;

// Reuse the viewer's Host address and certificate, never its pairing token.
public static class ClientHostConnections {
 public static ServerAdvertisement[] Load() {
  var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
  var installations=new List<string>();
  try {
   var registry=Path.Combine(local,"Y2Kable","installations.json");
   if(File.Exists(registry))installations.AddRange(JsonSerializer.Deserialize<string[]>(File.ReadAllText(registry))??[]);
  }catch(Exception ex)when(ReadFailure(ex)){}
  var applications=new List<string>();
  foreach(var process in Process.GetProcessesByName("Y2Kable.Client"))using(process)try {
   if(process.MainModule?.FileName is {} exe)applications.Add(Path.GetDirectoryName(exe)!);
  }catch(Exception ex)when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException){}
  return Load(local,installations,applications);
 }
 public static ServerAdvertisement[] Load(string localData,IEnumerable<string> installations,IEnumerable<string> applicationDirectories) {
  var roots=new List<string>();
  void AddApplication(string directory) {
   for(var at=new DirectoryInfo(directory);at is not null;at=at.Parent)
    if(File.Exists(Path.Combine(at.FullName,".y2kable-beta"))){roots.Add(Path.Combine(at.FullName,"Data","Y2Kable Client"));return;}
  }
  foreach(var directory in applicationDirectories)try{AddApplication(directory);}catch(Exception ex)when(ReadFailure(ex)){}
  foreach(var installation in installations)try {
   using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(installation,"y2kable-installation.json")));
   var record=doc.RootElement;
   if(record.GetProperty("Role").GetString()!="Client")continue;
   if(record.TryGetProperty("Player",out var player)&&player.GetString() is {Length:>0} exe)AddApplication(Path.GetDirectoryName(exe)!);
   AddApplication(installation);
  }catch(Exception ex)when(ReadFailure(ex)){}
  roots.Add(Path.Combine(localData,"Y2Kable Client"));
  var found=new List<ServerAdvertisement>();
  foreach(var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
   foreach(var file in new[]{"connection.json","connection.json.bak"})try {
    var path=Path.Combine(root,file);if(!File.Exists(path))continue;
    using var doc=JsonDocument.Parse(File.ReadAllText(path));
    var host=doc.RootElement.GetProperty("Server").Deserialize<ServerAdvertisement>();
    if(host is null)continue;
    var preferences=SavedConnectionPreferences.ReadFor(root,host.ServerId);
    host=host with{Address=preferences.Address??host.Address};
    using var validation=PairedHostAccess.Pinned(host);
    found.Add(host);break;
   }catch(Exception ex)when(ReadFailure(ex)){}
  return found.DistinctBy(h=>(h.ServerId,h.Address)).ToArray();
 }
 static bool ReadFailure(Exception ex)=>ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException;
}
