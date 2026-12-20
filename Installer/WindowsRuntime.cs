using System.Diagnostics;
using System.Text.Json.Nodes;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Installer;

public sealed class WindowsRuntime : IInstallationRuntime
{
    public bool DesktopShortcuts {get;set;}=true;
    public string? ShortcutFolderOverride {get;set;}
    public bool OpenViewer {get;set;}=true;
    public bool TestPorts {get;set;}
    bool configureShortcuts;bool senderWasRunning;bool settingsWasRunning;
    static bool HasSettings(Installation i)=>i.Components.ContainsKey("Settings")&&File.Exists(Exe(i,"Settings"));
    static bool Core(Installation i)=>OptionalPrograms.Selected(i,i.Role);
    readonly List<(string Path,string Hash)> createdShortcuts=[];
    static readonly string PowerShell=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell/v1.0/powershell.exe");
    public static async Task Run(string exe,IEnumerable<string> arguments,string directory,CancellationToken token,int seconds=180)
    {
        var start=new ProcessStartInfo(exe){WorkingDirectory=directory,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var a in arguments)start.ArgumentList.Add(a);
        using var process=Process.Start(start)??throw new IOException("Could not start "+Path.GetFileName(exe));
        var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try{await process.WaitForExitAsync(timeout.Token);}catch{if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync(CancellationToken.None);throw;}
        await output;var detail=await error;if(process.ExitCode!=0)throw new IOException(Path.GetFileName(exe)+" did not finish. "+detail);
    }
    static Task Script(string root,string name,CancellationToken token,params string[] args)=>Run(PowerShell,["-NoLogo","-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",Path.Combine(root,name),..args],root,token);
    static Process? Start(string exe,string directory,params string[] args)
    {
        if(Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Any(p=>SamePath(p,exe)))return null;
        var start=new ProcessStartInfo(exe){WorkingDirectory=directory,UseShellExecute=false,CreateNoWindow=true};foreach(var arg in args)start.ArgumentList.Add(arg);return Process.Start(start);
    }
    static bool SamePath(Process process,string path){try{if(process.HasExited)return false;return process.MainModule?.FileName is {} actual&&Full(actual).Equals(Full(path),StringComparison.OrdinalIgnoreCase);}catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException){return false;}}
    static string Exe(Installation i,string component)=>component=="TunarrExe"?i.Components[component]:component is "Server" or "Portal"?ServiceNames.Installed(i,component):Path.Combine(i.Components[component],component switch{"Host"=>"Y2Kable.exe","Client"=>"Y2Kable.Client.exe","Sender"=>"Y2Kable.StreamSender.exe","Admin"=>"Y2Kable.AdminTools.exe","Settings"=>"Y2Ksettings.exe","Station"=>"Y2Kstation.exe",_=>"Y2Kable.Server.exe"});
    static IEnumerable<string> Helpers(Installation i)=>new[]{Path.Combine(i.Root,"StartupHelper/NetworkRecovery/Y2Kable.NetworkSupervisor.exe"),Path.Combine(i.Root,"StartupHelper/TunarrRecovery/Y2Kable.TunarrSupervisor.exe")}.Where(File.Exists);
    public void CheckCanStop(Installation i)
    {
        var processes=Process.GetProcesses().Where(p=>i.Components.Keys.Where(c=>OptionalPrograms.Selected(i,c)).Any(c=>c is "Server" or "Portal"?ServiceNames.Candidates(i,c).Any(e=>SamePath(p,e)):SamePath(p,Exe(i,c)))).ToArray();
        foreach(var process in processes)if(process.ProcessName is "Y2Kable.AdminTools" or "Y2Ksettings" or "Y2Kstation")
            if(process.MainWindowHandle!=IntPtr.Zero||process.ProcessName=="Y2Kstation")throw new IOException("Save your work and close Admin Tools, Settings and Station before updating. Your open work was preserved.");
    }
    public async Task Stop(Installation i,CancellationToken token)
    {

        CheckCanStop(i);
        var processes=Process.GetProcesses().Where(p=>i.Components.Keys.Where(c=>OptionalPrograms.Selected(i,c)).Any(c=>c is "Server" or "Portal"?ServiceNames.Candidates(i,c).Any(e=>SamePath(p,e)):SamePath(p,Exe(i,c)))).ToArray();
        settingsWasRunning|=processes.Any(p=>p.ProcessName=="Y2Ksettings");
        senderWasRunning|=processes.Any(p=>p.ProcessName=="Y2Kable.StreamSender");
        if(Core(i) && i.Role=="Host" && HasSettings(i) && Number(AppVersion(Exe(i,"Settings")))>=new Version(0,5,17,0))
            await Run(Exe(i,"Settings"),["--tunarr-hold",i.Root],i.Components["Settings"],token,15);
        if(Core(i))foreach(var helper in Helpers(i))await Run(helper,["--root",i.Root,"--hold"],Path.GetDirectoryName(helper)!,token,15);
        if(Core(i))foreach(var helper in Helpers(i).Where(h=>Path.GetFileName(h)=="Y2Kable.TunarrSupervisor.exe")) foreach(var old in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(helper))) using(old)
            if(SamePath(old,helper)){old.Kill();await old.WaitForExitAsync(token);}
        await Task.Delay(500,token);
        foreach(var process in processes){
            token.ThrowIfCancellationRequested();if(process.HasExited)continue;
            if(process.ProcessName=="Y2Ksettings")await Run(Exe(i,"Settings"),["--exit"],i.Components["Settings"],token,15);
            else if(process.ProcessName=="Y2Kable.StreamSender"){if(Number(AppVersion(Exe(i,"Sender")))>=new Version(0,2,0,0))await Run(Exe(i,"Sender"),["--exit"],i.Components["Sender"],token,10);else process.CloseMainWindow();}
            else if(process.ProcessName is "Y2Kable" or "Y2Kable.Client")process.CloseMainWindow();
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(2));
            try{await process.WaitForExitAsync(deadline.Token);}catch(OperationCanceledException) when(!token.IsCancellationRequested){if(!process.HasExited)process.Kill(process.ProcessName=="Y2Kable.StreamSender");await process.WaitForExitAsync(token);}
        }
    }
    public async Task ConfigureFresh(Installation i,CancellationToken token)
    {
        if(i.Role=="Sender"){configureShortcuts=true;return;}
        var viewerData=Path.Combine(i.Root,"Data",i.Role=="Host"?"Y2Kable":"Y2Kable Client");
        if(HasSettings(i))Write(Path.Combine(viewerData,"settings-path.json"),Exe(i,"Settings"));
        ConfigureStation(i);
        if(i.Role=="Host")await Script(i.Root,"Beta.ps1",token,TestPorts?["-Action","Initialize","-TestPorts"]:["-Action","Initialize"]);
        if(HasSettings(i))await Run(Exe(i,"Settings"),["--set-viewer",i.Player],i.Components["Settings"],token,30);
        Write(Path.Combine(i.Root,"setup-complete.json"),new{Location=i.Root,Role=i.Role=="Host"?"Full setup":"Client only",PcName=Environment.MachineName,Playback=i.Role=="Host"?"Local media files":"Direct Play",Station=i.Components.ContainsKey("Station")?"Set up Station":"",StationPath=i.Components.GetValueOrDefault("Station",""),Shortcut=DesktopShortcuts});
        configureShortcuts=true;
    }
    internal static void ConfigureStation(Installation i)
    {
        if(!OptionalPrograms.Present(i,"Station")||!i.Components.TryGetValue("Station",out var folder))return;
        Write(Path.Combine(InstallationOwnership.ViewerData(i),"aux-settings.json"),Exe(i,"Station"));
        Write(Path.Combine(i.Root,"station-location.json"),new{Mode=Full(folder)==Full(Path.Combine(i.Root,"Programs/Station"))?"bundled":"existing",Exe=Exe(i,"Station")});
    }
    public async Task ConfigureAdditions(Installation i,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(i.OptionalAdditions.Length>0)configureShortcuts=true;
        if(i.OptionalAdditions.Contains("Settings")&&HasSettings(i)&&File.Exists(i.Player))
            await Run(Exe(i,"Settings"),["--set-viewer",i.Player],i.Components["Settings"],token,30);
    }
    internal void CreateShortcuts(Installation i,bool senderOnly=false)
    {
        // Per-installation app shortcuts remain useful without desktop shortcuts.
        var shortcuts=ShortcutFolderOverride??Path.Combine(i.Root,"Shortcuts");Directory.CreateDirectory(shortcuts);
        foreach(var component in i.Components.Keys.Where(c=>OptionalPrograms.Selected(i,c)).Where(c=>!senderOnly||c=="Sender").Where(c=>c is "Host" or "Client" or "Admin" or "Settings" or "Station" or "Sender")){
            var title=component=="Sender"?"Y2Kable Stream Sender":component=="Admin"?"Y2Kable Admin Tools":component=="Settings"?"Y2Ksettings":component=="Station"?"Y2K Station":"Y2Kable "+component;
            if(!File.Exists(Exe(i,component)))continue;
            var startsHost=component is "Host" or "Admin";var target=startsHost?PowerShell:Exe(i,component);
            var arguments=startsHost?ScriptArguments(i.Root,"Beta.ps1","-Action "+(component=="Host"?"Watch":"Admin")):"";
            AddShortcut(shortcuts,title,target,arguments,Exe(i,component),i.Root);
            if(DesktopShortcuts&&ShortcutFolderOverride is null)AddShortcut(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),title,target,arguments,Exe(i,component),i.Root);
        }
        if(senderOnly||!Core(i))return;
        if(i.Role=="Sender")AddShortcut(shortcuts,"Stream Sender Guide",Path.Combine(i.Root,"Docs/AUX 3 - LAN Streaming Guide.txt"));
        else AddShortcut(shortcuts,"Y2Kable User Manual",Path.Combine(i.Root,ManualName));
        if(i.Role=="Host"){
            var serverTools=Path.Combine(shortcuts,"Server tools");
            AddShortcut(serverTools,"Start Y2Kable server",PowerShell,ScriptArguments(i.Root,"Beta.ps1","-Action Start"),Exe(i,"Admin"),i.Root);
            AddShortcut(serverTools,"Stop Y2Kable server",PowerShell,ScriptArguments(i.Root,"Stop-Y2Kable.ps1",""),Exe(i,"Admin"),i.Root);
            AddShortcut(serverTools,"Allow other PCs on my network",PowerShell,ScriptArguments(i.Root,"Network.ps1","-Mode Allow"),Exe(i,"Admin"),i.Root);
        }
    }
    static string ScriptArguments(string root,string file,string arguments)=>"-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File \""+Path.Combine(root,file)+"\" "+arguments;
    void AddShortcut(string directory,string name,string exe,string arguments="",string? icon=null,string? working=null)
    {
        Directory.CreateDirectory(directory);var target=Path.Combine(directory,name+".lnk");var suffix=2;
        while(File.Exists(target)){if(Discovery.ShortcutMatches(target,exe,arguments))return;target=Path.Combine(directory,name+" ("+suffix++ + ").lnk");}
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        try{dynamic link=shell.CreateShortcut(target);try{link.TargetPath=exe;link.Arguments=arguments;link.WorkingDirectory=working??Path.GetDirectoryName(exe);link.IconLocation=(icon??exe)+",0";if(exe==PowerShell)link.WindowStyle=7;link.Save();}finally{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);}}
        finally{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);}
        createdShortcuts.Add((target,Hash(target)));
    }
    public async Task StartAndVerify(Installation i,CancellationToken token)
    {
        if(!Core(i)){
            if(OptionalPrograms.Selected(i,"Settings") && settingsWasRunning && HasSettings(i))
                Start(Exe(i,"Settings"),i.Components["Settings"],"--startup");
            if(OptionalPrograms.Selected(i,"Sender"))await RestartSender(i,token);
            return;
        }
        if(i.Role=="Host")foreach(var folder in new[]{"Custom Channels","Exported Channels","Channel Bugs"})Directory.CreateDirectory(Path.Combine(i.Root,folder));
        if(i.Role=="Host"){
            ServiceFirewall.Update(i);
            if(!i.LegacyHost)await Script(i.Root,"Beta.ps1",token,"-Action","Start");
            else{
                var config=JsonNode.Parse(File.ReadAllText(Path.Combine(i.Root,"server-config.json")))!;
                var tunarr=Exe(i,"TunarrExe");Start(tunarr,Path.GetDirectoryName(tunarr)!,"--database",config["TunarrRoot"]!.ToString(),"--port",new Uri(config["TunarrBaseUrl"]!.ToString()).Port.ToString());
                Start(Exe(i,"Server"),i.Components["Server"]);
                await WaitForTelevision(config["HouseholdServerUrl"]!.ToString(),token);
                Start(Exe(i,"Portal"),i.Components["Portal"],"--viewer-config",i.PortalConfiguration??throw new IOException("The original portal configuration is unavailable."));
            }
            foreach(var helper in Helpers(i))Start(helper,Path.GetDirectoryName(helper)!,"--root",i.Root,"--start");
            // An already-running supervisor still needs its desired-state flag restored.
            foreach(var helper in Helpers(i)){
                var start=new ProcessStartInfo(helper){WorkingDirectory=Path.GetDirectoryName(helper)!,UseShellExecute=false,CreateNoWindow=true};foreach(var arg in new[]{"--root",i.Root,"--start"})start.ArgumentList.Add(arg);Process.Start(start)?.Dispose();
            }
            var saved=JsonNode.Parse(File.ReadAllText(Path.Combine(i.Root,"server-config.json")))!;
            var portal=JsonNode.Parse(File.ReadAllText(i.PortalConfiguration??Path.Combine(i.Root,"Data/Portal/viewer-config.json")))!;
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(4)};
            var deadline=DateTime.UtcNow.AddSeconds(60);Exception? last=null;
            while(DateTime.UtcNow<deadline){token.ThrowIfCancellationRequested();try{
                using var host=await http.GetAsync(saved["HouseholdServerUrl"]+"/api/v1/health",token);host.EnsureSuccessStatusCode();
                using var web=await http.GetAsync("http://127.0.0.1:"+portal["Port"]+"/.well-known/y2kable",token);web.EnsureSuccessStatusCode();last=null;break;
            }catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException){last=ex;await Task.Delay(500,token);}}
            if(last is not null)throw new IOException("The updated host services did not become ready. Recovery will restore the previous files.",last);
            foreach(var component in new[]{"Server","Portal","TunarrExe"})if(!Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe(i,component))).Any(p=>SamePath(p,Exe(i,component))))throw new IOException("The installed "+component+" process did not remain running.");
        }
        if(i.Role=="Sender"){
            if(OpenViewer){Start(i.Player,Path.GetDirectoryName(i.Player)!);await Task.Delay(1500,token);if(!Process.GetProcessesByName("Y2Kable.StreamSender").Any(p=>SamePath(p,i.Player)))throw new IOException("Updated Stream Sender did not remain running.");}return;
        }
        await RestartSender(i,token);
        if(HasSettings(i) && i.Role=="Host" && Number(AppVersion(Exe(i,"Settings")))>=new Version(0,5,17,0)) {
            var settingsStart=new ProcessStartInfo(Exe(i,"Settings")){WorkingDirectory=i.Components["Settings"],UseShellExecute=false,CreateNoWindow=true};
            foreach(var arg in new[]{"--startup","--tunarr-start",i.Root})settingsStart.ArgumentList.Add(arg);
            using var settingsCommand=Process.Start(settingsStart);
        } else if(HasSettings(i)&&OptionalPrograms.Selected(i,"Settings"))Start(Exe(i,"Settings"),i.Components["Settings"],"--startup");
        if(OpenViewer)Start(i.Player,Path.GetDirectoryName(i.Player)!);
        await Task.Delay(1200,token);
        if(HasSettings(i)&&OptionalPrograms.Selected(i,"Settings")&&!Process.GetProcessesByName("Y2Ksettings").Any(p=>SamePath(p,Exe(i,"Settings"))))throw new IOException("Updated Settings did not remain running.");
        if(OpenViewer&&!Process.GetProcessesByName(Path.GetFileNameWithoutExtension(i.Player)).Any(p=>SamePath(p,i.Player)))throw new IOException("The updated viewer did not remain running.");
    }
    internal static async Task WaitForTelevision(string url,CancellationToken token)
    {
        using var client=new HttpClient(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(2)};
        var deadline=DateTime.UtcNow.AddSeconds(60);
        while(true){
            token.ThrowIfCancellationRequested();
            try{using var response=await client.GetAsync(url.TrimEnd('/')+"/api/v1/health",token);response.EnsureSuccessStatusCode();return;}
            catch(Exception ex) when((ex is HttpRequestException or TaskCanceledException)&&!token.IsCancellationRequested&&DateTime.UtcNow<deadline){
                await Task.Delay(200,token);
            }
        }
    }
    async Task RestartSender(Installation i,CancellationToken token)
    {
        if(!senderWasRunning||!i.Components.ContainsKey("Sender"))return;
        var exe=Exe(i,"Sender");if(!File.Exists(exe))return;
        Start(exe,i.Components["Sender"]);await Task.Delay(1200,token);
        if(!Process.GetProcessesByName("Y2Kable.StreamSender").Any(p=>SamePath(p,exe)))throw new IOException("Stream Sender did not restart. Recovery will restore the previous files.");
    }
    public Task RestartPrevious(Installation i)=>i.Fresh?RestartSender(i,CancellationToken.None):StartAndVerify(i,CancellationToken.None);
    public void Register(Installation i)
    {
        try{if(configureShortcuts||i.SelectedComponents is not null)CreateShortcuts(i);else if(i.Components.ContainsKey("Sender"))CreateShortcuts(i,true);Discovery.Register(i);if(Core(i)||i.CompanionOnly)UninstallRegistration.Register(i);}
        catch{foreach(var link in createdShortcuts)if(File.Exists(link.Path)&&Hash(link.Path)==link.Hash)File.Delete(link.Path);throw;}
    }
}
