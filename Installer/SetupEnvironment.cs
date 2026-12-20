using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Installer;

// Isolate environment discovery and native pickers so the real setup window can
// be exercised against disposable installations without touching a live PC.
internal class SetupEnvironment
{
    public virtual Task<Installation[]> Find(string role,string package)=>Task.Run(()=>Discovery.Find(role,package));
    public virtual string DefaultRoot(string role)=>Path.Combine(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!,role=="Sender"?"Y2Kable Stream Sender":"Y2Kable "+role);
    public virtual string? Folder(IWin32Window owner,string description,string path){using var picker=new FolderBrowserDialog{Description=description,UseDescriptionForTitle=true,SelectedPath=path,ShowNewFolderButton=true};return picker.ShowDialog(owner)==DialogResult.OK?picker.SelectedPath:null;}
    public virtual string? File(IWin32Window owner,string title,string filter){using var picker=new OpenFileDialog{Title=title,Filter=filter,CheckFileExists=true,DereferenceLinks=false};return picker.ShowDialog(owner)==DialogResult.OK?picker.FileName:null;}
    public virtual IInstallationRuntime Runtime(bool shortcuts,bool testPorts)=>new WindowsRuntime{DesktopShortcuts=shortcuts,TestPorts=testPorts};
    public virtual bool AllowCleanup=>true;
}
