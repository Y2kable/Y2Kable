using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Drawing;
using System.Runtime.InteropServices;

internal static partial class ViewerSettings
{
    static string PathFile => Path.Combine(AppPaths.Root, "client-path.txt");
    static bool IsViewer(string path) => File.Exists(path) && (Path.GetFileName(path).Equals("Y2Kable.exe", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).Equals("Y2Kable.Client.exe", StringComparison.OrdinalIgnoreCase));
    static string SavedPath { get { try { return File.Exists(PathFile) ? File.ReadAllText(PathFile).Trim() : ""; } catch { return ""; } } }
    internal static string ResolvePath(string saved, string baseDirectory, string[] running)
    {
        if (IsViewer(saved)) return Path.GetFullPath(saved);
        // Only inspect the package itself, never scan drives or unrelated installations.
        foreach (var folder in new[] { baseDirectory, Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(baseDirectory)) })
        {
            if (folder == null) continue;
            var local = new[] { Path.Combine(folder, "Y2Kable.Client.exe"), Path.Combine(folder, "Y2Kable.exe") }.Where(IsViewer).ToArray();
            if (local.Length == 1) return local[0];
            if (local.Length > 1) break;
        }
        var active = running.Where(IsViewer).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return active.Length == 1 ? active[0] : "";
    }
    static string[] RunningPaths() => Process.GetProcesses().Where(p => p.ProcessName is "Y2Kable" or "Y2Kable.Client").Select(p => { using (p) { try { return p.MainModule?.FileName ?? ""; } catch { return ""; } } }).Where(p => p.Length > 0).ToArray();
    internal static string SelectedPath => ResolvePath(SavedPath, AppContext.BaseDirectory, IsViewer(SavedPath) ? Array.Empty<string>() : RunningPaths());
    internal static void Remember(string path) { if (!IsViewer(path)) throw new IOException("Select Y2Kable.exe or Y2Kable.Client.exe."); Directory.CreateDirectory(AppPaths.Root); File.WriteAllText(PathFile, Path.GetFullPath(path)); }
    internal static void Initialize()
    {
        if (AppPaths.Testing) return;
        // F9 launches Settings while its calling viewer is still the foreground app.
        GetWindowThreadProcessId(GetForegroundWindow(), out var id);
        try { using var p = Process.GetProcessById((int)id); var path = p.MainModule?.FileName ?? ""; if (IsViewer(path)) { Remember(path); return; } } catch { }
        var selected = SelectedPath;
        if (selected.Length > 0) Remember(selected);
    }
    internal static bool Matches(nint window) { var path = SelectedPath; if (path.Length == 0) return true; GetWindowThreadProcessId(window, out var id); try { using var p = Process.GetProcessById((int)id); return string.Equals(p.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase); } catch { return false; } }
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint id);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    internal static string ViewerRoot(string selected, string localData)
    {
        localData = PortableDataPaths.Resolve(Path.GetDirectoryName(Path.GetFullPath(selected))!, localData);
        if (Path.GetFileName(selected).Equals("Y2Kable.Client.exe", StringComparison.OrdinalIgnoreCase)) return Path.Combine(localData, "Y2Kable Client");
        if (Path.GetFileName(selected).Equals("Y2Kable.exe", StringComparison.OrdinalIgnoreCase)) return Path.Combine(localData, "Y2Kable");
        throw new IOException("Use Troubleshooting to locate your Y2Kable installation.");
    }
    static string LocalRoot => AppPaths.Testing ? Path.Combine(AppPaths.Root,"ViewerFixture") : ViewerRoot(SelectedPath, PortableDataPaths.LocalData());
    internal static void BuildPlayback(TabPage page,FlowLayoutPanel panel)
    {
        BuildAux3KidMode(panel);
        MapperForm.Note(panel,"TV playback",15);
        var mode=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=360,ForeColor=Color.Black,BackColor=Color.White};
        mode.Items.AddRange(new object[]{"Local Playback","Direct Play","Normal (FFmpeg)"});panel.Controls.Add(mode);
        var status=MapperForm.Note(panel,"");
        void Refresh(){try{
            var path=Path.Combine(LocalRoot,"playback-settings.json");
            string? selected=null;
            if(File.Exists(path)){using var doc=JsonDocument.Parse(File.ReadAllText(path));if(doc.RootElement.TryGetProperty("Mode",out var value))selected=value.GetString();if(selected is null&&doc.RootElement.TryGetProperty("DirectPlay",out var dp))selected=dp.GetBoolean()?"Direct":"Normal";}
            if(selected is null){
                if(Path.GetFileName(SelectedPath).Equals("Y2Kable.Client.exe",StringComparison.OrdinalIgnoreCase)){
                    var connectionFile=Path.Combine(LocalRoot,"connection.json");
                    if(File.Exists(connectionFile)){using var c=JsonDocument.Parse(File.ReadAllText(connectionFile));if(c.RootElement.TryGetProperty("DirectPlay",out var direct))selected=direct.GetBoolean()?"Direct":"Normal";if(c.RootElement.TryGetProperty("Server",out var srv)&&srv.TryGetProperty("ServerId",out var sid)&&SavedConnectionPreferences.ReadFor(LocalRoot,sid.GetString()??"").DirectPlay is {} pref)selected=pref?"Direct":"Normal";}
                }else {
                    for(var dir=new DirectoryInfo(Path.GetDirectoryName(SelectedPath));dir!=null;dir=dir.Parent){
                        if(!File.Exists(Path.Combine(dir.FullName,"server-config.json")))continue;
                        var legacy=Path.Combine(dir.FullName,"playback-settings.json");
                        if(File.Exists(legacy)){using var c=JsonDocument.Parse(File.ReadAllText(legacy));selected=c.RootElement.TryGetProperty("Mode",out var m)?m.GetString():null;if(selected is null&&c.RootElement.TryGetProperty("DirectPlay",out var d))selected=d.GetBoolean()?"Direct":"Normal";}
                        break;
                    }
                }
            }
            mode.SelectedIndex=selected switch{"Local"=>0,"Normal"=>2,"Direct"=>1,_=>Path.GetFileName(SelectedPath).Equals("Y2Kable.Client.exe",StringComparison.OrdinalIgnoreCase)?1:0};
        }catch(Exception ex){status.Text=ex.Message;}}
        MapperForm.ActionButton(panel,"Save playback mode",()=>{
            try{
                var path=Path.Combine(LocalRoot,"playback-settings.json");Directory.CreateDirectory(LocalRoot);
                var doc=File.Exists(path)?System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject():new System.Text.Json.Nodes.JsonObject();
                doc["Mode"]=mode.SelectedIndex switch{0=>"Local",1=>"Direct",_=>"Normal"};doc["DirectPlay"]=mode.SelectedIndex==1;
                var temp=path+".tmp";File.WriteAllText(temp,doc.ToJsonString());File.Move(temp,path,true);
                status.Text=mode.SelectedIndex==0?"Saved. Local Playback needs access to the scheduled media files.":"Saved. The viewer applies this playback mode automatically.";
            }catch(Exception ex){status.Text=ex.Message;}
        });
        page.VisibleChanged+=(_,_)=>{if(page.Visible)Refresh();};Refresh();
        BuildExternalStreaming(page, panel);
        BuildReturnToTv(page, panel);
    }
    internal static void BuildExternalStreaming(TabPage page, FlowLayoutPanel panel)
    {
        MapperForm.Note(panel,"External Streaming — IPTV / Internet Archive / WeatherStar",15);
        var route = new ComboBox { Name="ExternalStreamingRoute", DropDownStyle=ComboBoxStyle.DropDownList, Width=360, ForeColor=Color.Black, BackColor=Color.White };
        route.Items.AddRange(new object[]{"Via Y2Kable Host", "Direct Internet"}); panel.Controls.Add(route);
        MapperForm.Note(panel,"Via Y2Kable Host: your host retrieves video and weather data and passes them over your local network. Only the host needs internet access.");
        MapperForm.Note(panel,"Direct Internet: this PC retrieves video and weather data itself and needs internet access. Your host still provides the channels and guide.");
        var status = MapperForm.Note(panel,"");
        string FilePath() => Path.Combine(LocalRoot,"external-streaming.json");
        void RefreshExternal() { try { route.SelectedIndex=Y2Kable.Core.ExternalStreamingSettings.Load(FilePath()).Route=="direct"?1:0; } catch { route.SelectedIndex=-1; status.Text="Choose and save an external streaming route."; } }
        MapperForm.ActionButton(panel,"Save external streaming",()=>{
            try {
                if(route.SelectedIndex<0)throw new IOException("Choose an external streaming route.");
                new Y2Kable.Core.ExternalStreamingSettings(route.SelectedIndex==1?"direct":"host").Save(FilePath());
                status.Text="Saved for this PC. Applies the next time you tune an IPTV, Internet Archive or WeatherStar channel.";
            } catch(Exception ex) { status.Text=ex.Message; }
        });
        page.VisibleChanged+=(_,_)=>{if(page.Visible)RefreshExternal();}; RefreshExternal();
    }
    internal static void SaveStation(string root, string path)
    {
        if (!File.Exists(path) || !Path.GetFileName(path).Equals("Y2Kstation.exe",StringComparison.OrdinalIgnoreCase)) throw new IOException("Select Y2Kstation.exe.");
        Directory.CreateDirectory(root);var file=Path.Combine(root,"aux-settings.json");var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(Path.GetFullPath(path)));File.Move(temp,file,true); }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
    public static void Build(TabPage page)
    {
        var panel=MapperForm.Column(page);
        MapperForm.Note(panel,"Configure AUX inputs here",20);
        var status=MapperForm.Note(panel,""); status.Visible=false; status.TextChanged+=(_,_)=>status.Visible=status.Text.Length>0;
        void Button(string name, Action action) => MapperForm.ActionButton(panel,name,()=>{try{action();}catch(Exception ex){status.Text=ex.Message;}});
        MapperForm.Note(panel,"AUX 1 · Station",15);
        var station=MapperForm.Note(panel,""); station.Visible=false; station.TextChanged+=(_,_)=>station.Visible=station.Text.Length>0;
        Button("Locate Y2K Station…",()=>{using var d=new OpenFileDialog{Filter="Y2Kstation|Y2Kstation.exe",CheckFileExists=true};if(d.ShowDialog()==DialogResult.OK){SaveStation(LocalRoot,d.FileName);station.Text=d.FileName;status.Text="Station location saved. Used next time you enter AUX 1.";}});
        MapperForm.Note(panel,"AUX 2 · Optical drive",15);
        var drives=new ComboBox{ForeColor=Color.Black,BackColor=Color.White,DropDownStyle=ComboBoxStyle.DropDownList,Width=300};panel.Controls.Add(drives);
        var driveStatus=MapperForm.Note(panel,""); driveStatus.Visible=false; driveStatus.TextChanged+=(_,_)=>driveStatus.Visible=driveStatus.Text.Length>0;
        void RefreshDrives()
        {
            drives.Enabled=false;
            try {
                var available=Y2Kable.Core.LocalViewerOptions.Drives();
                var saved=Y2Kable.Core.LocalViewerOptions.Load(Path.Combine(LocalRoot,"local-viewer.json"));
                drives.Items.Clear();drives.Items.Add("Automatic");foreach(var d in available)drives.Items.Add(d.Path);
                if(saved.OpticalPath!=null&&!drives.Items.Contains(saved.OpticalPath))drives.Items.Add(saved.OpticalPath+" (unavailable)");
                drives.SelectedIndex=saved.OpticalPath==null?0:Math.Max(0,drives.FindString(saved.OpticalPath));
                drives.Enabled=available.Length>0||saved.OpticalPath!=null;
                driveStatus.Text=available.Length>0?"":"No optical drives detected on this computer.";
            } catch(Exception ex){driveStatus.Text=ex.Message;}
        }
        drives.SelectionChangeCommitted+=(_,_)=>{
            try {
                var path=drives.SelectedIndex<=0?null:drives.Text.Replace(" (unavailable)","");
                var drive=Y2Kable.Core.LocalViewerOptions.Drives().SingleOrDefault(d=>d.Path==path);
                if(path!=null&&drive==null)throw new IOException("That drive is unavailable. Choose Automatic or reconnect the drive.");
                new Y2Kable.Core.LocalViewerOptions(drive?.Path,drive?.Identity).Save(Path.Combine(LocalRoot,"local-viewer.json"));
                status.Text="Optical drive saved. Used next time you enter AUX 2.";
            }catch(Exception ex){status.Text=ex.Message;RefreshDrives();}
        };
        Button("Refresh drives",RefreshDrives);
        BuildAux3(panel);
        var connection=new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FlowDirection=FlowDirection.TopDown,WrapContents=false};panel.Controls.Add(connection);
        MapperForm.Note(connection,"Client connection",15);
        var server=MapperForm.Note(connection,"");
        MapperForm.Note(connection,"Server IP address (blank = automatic)");
        var address=new TextBox{Width=360,ForeColor=Color.Black,BackColor=Color.White};connection.Controls.Add(address);

        var mode=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=360,ForeColor=Color.Black,BackColor=Color.White};mode.Items.AddRange(new object[]{"Direct Play","Buffered streaming (FFmpeg)"});
        string? serverId=null;
        var save=MapperForm.ActionButton(connection,"Save connection preferences",()=>{
            try {new SavedConnectionPreferences(serverId,string.IsNullOrWhiteSpace(address.Text)?null:address.Text.Trim(),SavedConnectionPreferences.ReadFor(LocalRoot,serverId??"").DirectPlay).Save(LocalRoot);status.Text="Connection preferences saved. Applied when Y2Kable starts or reconnects.";}
            catch(Exception ex){status.Text=ex.Message;}
        });
        void Refresh()
        {
            RefreshDrives();
            try {
                var root=LocalRoot;var stationFile=Path.Combine(root,"aux-settings.json");
                station.Text=File.Exists(stationFile)?JsonSerializer.Deserialize<string>(File.ReadAllText(stationFile))??"":"";
                var isClient=Path.GetFileName(SelectedPath).Equals("Y2Kable.Client.exe",StringComparison.OrdinalIgnoreCase); connection.Visible=isClient;
                if(isClient){
                    var file=Path.Combine(root,"connection.json");serverId=null;string name="Not connected yet. Choose your Host in Y2Kable.";bool direct=true;
                    if(File.Exists(file)){using var json=JsonDocument.Parse(File.ReadAllText(file));var stored=json.RootElement;var srv=stored.GetProperty("Server");serverId=srv.GetProperty("ServerId").GetString();name="Saved server: "+srv.GetProperty("ServerName").GetString();direct=!stored.TryGetProperty("DirectPlay",out var dp)||dp.GetBoolean();}
                    var prefs=SavedConnectionPreferences.ReadFor(root,serverId??"");server.Text=name;address.Enabled=serverId!=null;address.Text=prefs.Address??"";mode.SelectedIndex=(prefs.DirectPlay??direct)?0:1;save.Enabled=true;
                }
            }catch(Exception ex){status.Text=ex.Message;save.Enabled=false;}
        }
        var advanced=new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FlowDirection=FlowDirection.TopDown,WrapContents=false,Visible=false};
        Button("Troubleshooting…",()=>advanced.Visible=!advanced.Visible);panel.Controls.Add(advanced); panel.Controls.Remove(connection); advanced.Controls.Add(connection);
        var selected=MapperForm.Note(advanced,SelectedPath.Length==0?"Locate Y2Kable if it was installed separately.":SelectedPath);
        MapperForm.ActionButton(advanced,"Locate Y2Kable…",()=>{try{using var d=new OpenFileDialog{Filter="Y2Kable application|Y2Kable.exe;Y2Kable.Client.exe",CheckFileExists=true};if(d.ShowDialog()==DialogResult.OK){Remember(d.FileName);selected.Text=d.FileName;Refresh();}}catch(Exception ex){status.Text=ex.Message;}});
        MapperForm.ActionButton(advanced,"Use automatic detection",()=>{try{if(File.Exists(PathFile))File.Delete(PathFile);Initialize();selected.Text=SelectedPath;Refresh();}catch(Exception ex){status.Text=ex.Message;}});
        page.VisibleChanged+=(_,_)=>{if(page.Visible)Refresh();};
        Refresh();
    }
}
