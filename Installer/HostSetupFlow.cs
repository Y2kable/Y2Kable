using Y2Kable.AdminTools;
using Y2Kable.Core;
using HostWizard = Y2KableSetupPreview3.SetupWindow;

namespace Y2Kable.Installer;

internal static class HostSetupFlow
{
    internal static void Run(string source,bool testPorts,SetupEnvironment environment)
    {
        Installation[] found;
        bool discoveryComplete=true;
        try{found=environment.Find("Host",source).GetAwaiter().GetResult();}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){
            found=[];discoveryComplete=false;
            MessageBox.Show("Choose your Host location to continue. "+ex.Message,"Y2Kable Host Setup");
        }
        Installation? target=found.Length==1 ? found[0] : null;
        if(discoveryComplete && found.Length==0){
            try{target=ComponentPlan.At(environment.DefaultRoot("Host"),"Host");}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){
                MessageBox.Show("Select the location of your Host installation. "+ex.Message,"Y2Kable Host Setup");
            }
        }
        string[]? selected=null;
        Dictionary<string,string>? paths=null;
        bool shortcuts=true;
        bool cleanup=environment.AllowCleanup && ExtractionCleanup.Disposable(source);
        var guided=target!=null && (target.Fresh || target.CompanionOnly) && InstallEngine.Pending(target.Root).Length==0;
        while(true){
            if(guided){
                using var wizard=new HostWizard(source,environment,target!,testPorts,selected,paths,shortcuts,cleanup);
                wizard.ShowDialog();
                if(wizard.UpdateTarget==null)return;
                target=wizard.UpdateTarget;
                guided=false;
            }else{
                using var updater=new ComponentSetupWindow(source,testPorts,environment,found,target,true);
                updater.ShowDialog();
                target=updater.GuidedTarget;
                if(target==null)return;
                selected=updater.GuidedComponents;
                paths=updater.GuidedPaths;
                shortcuts=updater.DesktopShortcuts;
                cleanup=updater.CleanupRequested;
                guided=true;
            }
        }
    }
}

internal sealed record HostPreferences(string PcName,string Playback,string ParentMedia,string? ExistingStation,bool Shortcuts)
{
    internal void Save(Installation host)
    {
        if(ExistingStation!=null){
            if(!File.Exists(ExistingStation))throw new IOException("The selected Station is no longer available.");
            PackagePaths.Write(Path.Combine(host.Root,"station-location.json"),new{Mode="existing",Exe=ExistingStation});
            PackagePaths.Write(Path.Combine(InstallationOwnership.ViewerData(host),"aux-settings.json"),ExistingStation);
        }
        PackagePaths.Write(Path.Combine(host.Root,"setup-complete.json"),new{Location=host.Root,Role="Full setup",
            PcName,Playback,ParentMedia,Shortcut=Shortcuts,Station=ExistingStation!=null?"Use existing Station":
            OptionalPrograms.Present(host,"Station")?"Set up Station":"Skip Station",
            StationPath=ExistingStation==null?host.Components.GetValueOrDefault("Station",""):Path.GetDirectoryName(ExistingStation)});
        new ParentMediaFolderStore(Path.Combine(host.Root,"server-config.json")).Save(ParentMedia);
        var store=new FamilySettingsStore(Path.Combine(InstallationOwnership.ViewerData(host),"AdminTools","family-controls.json"));
        var id=store.EnsureServerProfile();
        var settings=store.Load();
        // Local playback has no streaming override. An explicit false means FFmpeg.
        bool? directPlay=Playback switch {
            "Local media files" => null,
            "Direct Play" => true,
            "FFmpeg" => false,
            _ => throw new ArgumentException("Choose a playback mode.")
        };
        store.Save(settings with{Clients=settings.Clients.Select(c=>c.Id==id.ProfileId
            ? c with{Name=PcName,LocalPlayback=directPlay is null,DirectPlay=directPlay} : c).ToList()},settings.Revision);
        PackagePaths.Write(Path.Combine(host.Root,"playback-settings.json"),new PlaybackSettings(directPlay==true){
            Mode=directPlay switch { null=>"Local", true=>"Direct", false=>"Normal" }});
    }
}
