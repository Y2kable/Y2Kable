using Y2Kable.Installer;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Uninstall;
internal static class UiWorkflowChecks
{
    public static void Run(string output){
        output=Full(output);Directory.CreateDirectory(output);
        using var pump=new Form{Text="Isolated Y2Kable workflow test",ShowInTaskbar=false,Size=new(1,1),Opacity=0};
        pump.Shown+=async(_,_)=>{try{await Exercise(output);}catch(Exception ex){File.WriteAllText(Path.Combine(output,"error.txt"),ex.ToString());Environment.ExitCode=1;}finally{pump.Close();}};Application.Run(pump);
    }
    static async Task Exercise(string output){
        var package=Read<string>(Path.Combine(output,"package-path.json"));Load(package);
        var fixture=Path.Combine(output,"Disposable Client");if(Directory.Exists(fixture))throw new IOException("Use a new disposable test output.");
        var results=new List<string>();void Check(bool ok,string name){if(!ok)throw new Exception(name);results.Add("PASS "+name);File.WriteAllLines(Path.Combine(output,"progress.txt"),results);}
        var engine=new InstallEngine(new TestInstallRuntime());var progress=new Progress<InstallProgress>(p=>File.WriteAllText(Path.Combine(output,"stage.txt"),p.Message));
        var installed=await Task.Run(()=>engine.Install(package,Discovery.Fresh(fixture,"Client"),progress,CancellationToken.None));
        Check(File.Exists(installed.Installation.Player),"Full real Client payload installed in isolated folder");
        var second=Path.Combine(output,"Another Client");Directory.CreateDirectory(second);File.WriteAllText(Path.Combine(second,".y2kable-beta"),"");
        foreach(var file in new[]{installed.Installation.Player,Path.ChangeExtension(installed.Installation.Player,".dll")})File.Copy(file,Path.Combine(second,Path.GetFileName(file)));
        var data=InstallationOwnership.ViewerData(installed.Installation);Directory.CreateDirectory(data);File.WriteAllText(Path.Combine(data,"connection.json"),"saved test connection");File.WriteAllText(Path.Combine(data,"screen-fit.json"),"keep margins");
        var game=Path.Combine(installed.Installation.Components["Station"],"Data/Games/keep.rom");Directory.CreateDirectory(Path.GetDirectoryName(game)!);File.WriteAllText(game,"keep game");
        var index=Path.Combine(output,"broken-index.json");File.WriteAllBytes(index,new byte[32]);var empty=Path.Combine(output,"Empty search profile");Directory.CreateDirectory(empty);
        using var window=new UninstallWindow(output,true,false,new(index,new([empty],[],false),Path.Combine(output,"Reports"),new TestRemovalRuntime()));window.Show();
        await window.SearchForCheck();await Wait(()=>window.StatusText.StartsWith("Client not found automatically"),window);Check(window.FoundCount==0&&window.StatusText.Contains("Choose"),"No-result screen provides a manual next step");
        window.CheckLayout(new(640,440),Path.Combine(output,"No-result-640.png"));
        window.PasteForCheck(package);await Wait(()=>window.StatusText.Contains("extracted setup"),window);Check(window.FoundCount==0,"Selecting the download explains the mistake without accepting it");
        var shortcut=Path.Combine(output,"My usual TV shortcut.lnk");dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;try{dynamic link=shell.CreateShortcut(shortcut);try{link.TargetPath=installed.Installation.Player;link.Save();}finally{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);}}finally{System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);}
        window.PasteForCheck(shortcut);await Wait(()=>window.FoundCount==1,window);Check(true,"Use location button accepts a real Windows shortcut with corrupt index");
        window.PasteForCheck(output);window.ClickRemoveForCheck();await Wait(()=>window.FoundCount==2,window);
        Check(File.Exists(installed.Installation.Player),"Remove cannot run while a parent-folder search is still selecting Clients");
        Check(true,"One parent-folder selection finds both Clients without individual EXE selection");
        window.CheckLayout(new(640,440),Path.Combine(output,"Manual-ready-640.png"));
        window.ClickRemoveForCheck();await Wait(()=>window.Completed,window);Check(!File.Exists(installed.Installation.Player),"Actual Remove button retains manual choice and removes full Client files");
        Check(!File.Exists(Path.Combine(second,"Y2Kable.Client.exe")),"Same Remove action removes the second Client found inside the parent folder");
        Check(!File.Exists(Path.Combine(data,"connection.json"))&&File.ReadAllText(Path.Combine(data,"screen-fit.json"))=="keep margins"&&File.Exists(game),"Connection cleared while screen margins and Station game survive");
        Check(File.Exists(Path.Combine(installed.Installation.Components["Settings"],"Y2Ksettings.exe"))&&File.Exists(Path.Combine(installed.Installation.Components["Sender"],"Y2Kable.StreamSender.exe")),"Settings and Sender remain installed");
        Check(Read<string[]>(index).Contains(fixture),"Repaired index points setup at retained location");window.Close();
        var receipt=Discovery.Inspect(fixture,"Client");var restored=await Task.Run(()=>engine.Install(package,receipt,progress,CancellationToken.None));
        Check(File.Exists(restored.Installation.Player)&&!File.Exists(Path.Combine(data,"connection.json"))&&File.Exists(game),"Real full package reinstalls and preserves fresh-connection state and game");
        UiChecks.Run(Path.Combine(output,"Layouts"));Check(true,"Native layout and button checks pass at three resolutions");
        Write(Path.Combine(output,"results.json"),new{AllPassed=true,Count=results.Count,Checks=results,Scope="Actual published executable UI events and real full installer/removal file engines; service/process/registry hooks isolated. Windows on this PC, not a remote hardware test."});
    }
    static async Task Wait(Func<bool> ready,UninstallWindow window){var deadline=DateTime.UtcNow.AddMinutes(8);while(!ready()){if(window.StatusText.StartsWith("Removal did not complete"))throw new Exception(window.StatusText);if(DateTime.UtcNow>deadline)throw new TimeoutException(window.StatusText);await Task.Delay(50);}}
    sealed class TestRemovalRuntime:IRemovalRuntime{public Task Stop(RemovalPlan p,CancellationToken t)=>Task.CompletedTask;public void RemoveIntegration(RemovalPlan p){}}
    sealed class TestInstallRuntime:IInstallationRuntime{public Task Stop(Installation i,CancellationToken t)=>Task.CompletedTask;public Task ConfigureFresh(Installation i,CancellationToken t)=>Task.CompletedTask;public Task StartAndVerify(Installation i,CancellationToken t)=>Task.CompletedTask;public Task RestartPrevious(Installation i)=>Task.CompletedTask;public void Register(Installation i){}}
}
