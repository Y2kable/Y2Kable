using System.Diagnostics;
using System.Text.Json;
using Y2KableUpdater;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Installer;

internal static class Program
{
    [STAThread] static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();using var single=new Mutex(true,"Local\\Y2Kable.OfflineSetup",out var first);
        if(!first){MessageBox.Show("Y2Kable Setup is already open. Use that window to finish or cancel.","Y2Kable");return;}
        try{
            var source=AppContext.BaseDirectory;
            var testPorts=args.Contains("--test-ports");
            var role=PackagePaths.Load(source).Role;
            if(role=="Host") HostSetupFlow.Run(source,testPorts,new SetupEnvironment());
            else Application.Run(role=="Sender" ? new SetupWindow(source,testPorts) : new ComponentSetupWindow(source,testPorts));
        }
        catch(Exception ex){MessageBox.Show(ex.Message,"Y2Kable Setup",MessageBoxButtons.OK,MessageBoxIcon.Error);Environment.ExitCode=1;}
    }
}
public sealed class SetupWindow : Form
{
    readonly string source;readonly ReleasePackage package;readonly bool testPorts;readonly SetupEnvironment environment;
    bool synchronizing;int userRevision;Installation? lastExisting;
    readonly TableLayoutPanel body=new();readonly ComboBox installations=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly TextBox location=new(){ReadOnly=true},settings=new(){ReadOnly=true},station=new(){ReadOnly=true},sender=new(){ReadOnly=true};
    Installation[] senderCandidates=[];
    readonly CheckBox addStation=new(){Text="Add Station if not present",AutoSize=true,ForeColor=Color.White},addSender=new(){Text="Add StreamSender if not present",AutoSize=true,ForeColor=Color.White};
    readonly SetupButton stationBrowse=new(),senderBrowse=new();
    readonly Label introduction=new(),versions=new(),status=new();readonly ProgressBar progress=new();
    readonly CheckBox fresh=new(){Text="Install on a new PC",AutoSize=true},shortcuts=new(){Text="Create desktop shortcuts",AutoSize=true,Checked=true},cleanup=new(){Text="Remove disposable extracted setup files after success",AutoSize=true,Checked=true};
    readonly SetupButton action=new(),cancel=new(),recover=new();readonly SetupButton browse=new();
    Installation? selected;CancellationTokenSource? operation;bool complete;
    public SetupWindow(string root,bool isolatedPorts=false):this(root,isolatedPorts,new SetupEnvironment()){}
    internal SetupWindow(string root,bool isolatedPorts,SetupEnvironment environment)
    {
        SetupLayout.Begin(this);
        this.environment=environment;
        testPorts=isolatedPorts;source=Full(root);package=PackagePaths.Load(source);Text="Y2Kable "+(package.Role=="Sender"?"Stream Sender":package.Role)+" Setup";ClientSize=new Size(850,620);MinimumSize=new Size(460,300);StartPosition=FormStartPosition.CenterScreen;
        BackColor=Color.FromArgb(62,70,77);ForeColor=Color.White;Font=new Font("Segoe UI",10);AutoScaleMode=AutoScaleMode.Dpi;
        UpdaterLayout.CreateContent(this,body);
        body.RowCount=0;body.RowStyles.Clear();
        Add(new BrandedHeader((package.Role=="Sender"?"Stream Sender":package.Role)+" Setup"){Dock=DockStyle.Top,Height=82});
        Wrap(introduction,"Install or update this PC from this extracted package. No internet connection is needed.");Add(introduction);
        Wrap(versions,"Package version: "+package.Version);Add(versions);
        installations.Dock=DockStyle.Top;installations.SelectedIndexChanged+=(_,_)=>{if(!synchronizing&&installations.SelectedItem is Installation install){++userRevision;Select(install);}};Add(installations);
        Add(fresh);fresh.CheckedChanged+=(_,_)=>{
            if(synchronizing)return;++userRevision;
            if(fresh.Checked)PrepareFresh(environment.DefaultRoot(package.Role),true);
            else if(lastExisting is not null)Select(lastExisting);
            else{selected=null;complete=false;location.Clear();settings.Clear();station.Clear();sender.Clear();Ready(false);status.Text="Choose the existing installation you normally use.";}
        };
        AddPath("Installation location",location,browse,async()=>await Browse());
        if(package.Role!="Sender")AddPath("Settings location",settings,new SetupButton(),()=>ChangeComponent("Settings","Y2Ksettings.exe"));
        if(package.Role!="Sender"){
            AddPath("Station location",station,stationBrowse,()=>ChangeComponent("Station","Y2Kstation.exe"));Add(addStation);
            addStation.CheckedChanged+=(_,_)=>OptionalChanged("Station",addStation);
        }
        if(package.ComponentVersions.ContainsKey("Sender")&&package.Role!="Sender"){
            AddPath("Stream Sender location",sender,senderBrowse,()=>ChangeSender());Add(addSender);
            addSender.CheckedChanged+=(_,_)=>OptionalChanged("Sender",addSender);
        }
        shortcuts.Enabled=false;Add(shortcuts);
        cleanup.Enabled=environment.AllowCleanup&&ExtractionCleanup.Disposable(source);cleanup.Checked=cleanup.Enabled;Add(cleanup);
        var protection=new Label();Wrap(protection,package.Role=="Sender"?"Keeps your remembered receiver, source and saved profiles. Extract this package outside the installed Sender folder.":"Keeps saved Host connections, channels, libraries, settings, themes, Station saves and Stream Sender profiles. Save and close editors before updating. Downloaded ZIPs are always kept; USB and network sources are retained.");Add(protection);
        Wrap(status,"Locating existing "+package.Role+" installations…");Add(status);
        progress.Dock=DockStyle.Top;progress.Height=20;Add(progress);
        var footer=UpdaterLayout.Footer(this);Style(cancel,"Cancel");Style(action,"Update");Style(recover,"Restore previous version");recover.Width=210;recover.Visible=false;
        footer.Controls.Add(cancel);footer.Controls.Add(action);footer.Controls.Add(recover);
        cancel.Click+=(_,_)=>{if(operation is not null){operation.Cancel();status.Text="Canceling safely and restoring changed files…";}else Close();};
        action.Click+=async(_,_)=>await Apply();recover.Click+=async(_,_)=>await Recover();
        FormClosing+=(_,e)=>{if(operation is not null){e.Cancel=true;operation.Cancel();}};
        Shown+=async(_,_)=>await Discover();Ready(false);
        action.Name="Action";fresh.Name="Fresh";installations.Name="Installations";browse.Name="BrowseInstallation";
        location.Name="Location";settings.Name="Settings";station.Name="Station";sender.Name="Sender";status.Name="Status";
        addStation.Name="AddStation";addSender.Name="AddSender";
        SetupLayout.End(this);
    }
    async Task Discover()
    {
        var revision=userRevision;
        try{
            var senders=package.Role!="Sender"&&package.ComponentVersions.ContainsKey("Sender")?await environment.Find("Sender",source):[];
            var found=await environment.Find(package.Role,source);if(IsDisposed)return;
            senderCandidates=senders;synchronizing=true;
            try{installations.Items.AddRange(found.Cast<object>().ToArray());}finally{synchronizing=false;}
            // Discovery may finish after the user has already chosen a new PC
            // or a folder. Its results must never replace that choice.
            if(revision!=userRevision)return;
            if(found.Length==1)Select(found[0]);
            else if(found.Length==0)PrepareFresh(environment.DefaultRoot(package.Role));
            else status.Text="Several installations were found. Select the correct one before updating.";
        }catch(Exception ex){if(!IsDisposed&&revision==userRevision){PrepareFresh(environment.DefaultRoot(package.Role));status.Text="Automatic search could not finish: "+ex.Message+" Review these locations, or browse to an existing installation.";}}
    }
    void PrepareFresh(string path,bool explicitlyNew=false)
    {
        // An explicit request for another fresh installation must not snap back
        // to Update when the normal default already contains an installation.
        // Propose an unused sibling without creating or changing either folder.
        if(explicitlyNew){var preferred=path;var suffix=2;while(File.Exists(path)||Directory.Exists(path))path=preferred+" ("+suffix+++")";}
        synchronizing=true;try{fresh.Checked=true;installations.SelectedIndex=-1;}finally{synchronizing=false;}
        selected=null;complete=false;
        synchronizing=true;try{addStation.Checked=addSender.Checked=false;}finally{synchronizing=false;}
        location.Text=path;settings.Text=Path.Combine(path,"Programs/Settings");station.Clear();sender.Clear();
        introduction.Text="Install Y2Kable "+package.Role+" at these locations. Browse is optional.";versions.Text="Package version: "+package.Version;
        recover.Visible=false;Ready(false);
        try{ChooseLocation(path);}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException){status.Text=ex.Message;}
    }
    void ChooseLocation(string path)
    {
        path=Full(path);
        // A retained TestReset receipt is a reinstall, not a new empty folder.
        // Inspect only recognizes a matching installation and never claims
        // arbitrary files already present in the chosen directory.
        Installation next;
        if(Directory.Exists(path)&&Directory.EnumerateFileSystemEntries(path).Any()){
            try{next=Discovery.Inspect(path,package.Role);}
            catch(Exception ex) when(ex is IOException or JsonException or ArgumentException){
                try{next=Discovery.Fresh(path,package.Role);}catch(IOException){throw new IOException("That folder already contains files and could not be identified as a "+package.Role+" installation. Choose another installation location. Nothing was changed.",ex);}
            }
        }else next=Discovery.Fresh(path,package.Role);
        if(next.Fresh&&selected is {Fresh:true} old){
            var parts=new Dictionary<string,string>(next.Components);
            foreach(var key in new[]{"Settings","Station","Sender"})if(old.Components.TryGetValue(key,out var previous)&&Full(previous)!=Full(Path.Combine(old.Root,"Programs",key)))parts[key]=previous;
            next=next with{Components=parts,SenderInstallationRoot=old.SenderInstallationRoot,OptionalAdditions=old.OptionalAdditions};
        }
        Select(next);
    }

    internal bool Finished=>complete;
    internal Installation? Selection=>selected;
    void OptionalChanged(string component,CheckBox box)
    {
        if(synchronizing||operation is not null||selected is null)return;
        ++userRevision;
        var parts=new Dictionary<string,string>(selected.Components);
        var additions=selected.OptionalAdditions.Where(c=>c!=component).ToList();
        if(box.Checked){parts[component]=Path.Combine(selected.Root,"Programs",component);additions.Add(component);}
        else parts.Remove(component);
        Select(selected with{Components=parts,OptionalAdditions=additions.ToArray()});
    }
    void Add(Control control){control.Margin=new Padding(0,3,0,5);body.Controls.Add(control,0,body.RowCount++);}
    static void Wrap(Label label,string text){label.Text=text;UpdaterLayout.Wrap(label);}
    static void Style(Button button,string text){button.Text=text;button.Width=120;button.Height=36;button.FlatStyle=FlatStyle.Flat;button.BackColor=Color.FromArgb(25,65,108);button.ForeColor=Color.White;button.Margin=new Padding(6,2,0,2);}
    void AddPath(string label,TextBox field,Button button,Func<Task> click)
    {
        var line=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=2};line.ColumnStyles.Add(new(SizeType.Percent,100));line.ColumnStyles.Add(new(SizeType.AutoSize));
        var caption=new Label{Text=label,AutoSize=true};line.Controls.Add(caption,0,0);line.SetColumnSpan(caption,2);
        field.Dock=DockStyle.Fill;field.BackColor=BackColor;field.ForeColor=ForeColor;line.Controls.Add(field,0,1);Style(button,"Browse…");button.Width=105;button.Height=30;line.Controls.Add(button,1,1);
        button.Name="Browse"+label.Replace(" location","").Replace(" ","");
        button.Click+=async(_,_)=>{if(operation is not null)return;++userRevision;try{await click();}catch(Exception ex){status.Text=ex.Message;Ready(false);}};Add(line);
    }
    Task ChangeComponent(string component,string executable)
    {
        if(selected is null){status.Text="Choose the installation location first.";return Task.CompletedTask;}
        if(selected.Fresh||selected.OptionalAdditions.Contains(component)){
            var path=environment.Folder(this,"Choose the "+component+" installation folder",selected.Components[component]);
            if(path is not null){var map=new Dictionary<string,string>(selected.Components){[component]=Full(path)};Select(selected with{Components=map});}
            return Task.CompletedTask;
        }
        var chosen=environment.File(this,"Select existing "+executable,"Application or shortcut|"+executable+";*.lnk");
        if(chosen is not null){var path=Discovery.ResolveShortcut(chosen);if(!Path.GetFileName(path).Equals(executable,StringComparison.OrdinalIgnoreCase))throw new IOException("Choose "+executable+".");var map=new Dictionary<string,string>(selected.Components){[component]=Path.GetDirectoryName(path)!};Select(selected with{Components=map});}
        return Task.CompletedTask;
    }
    Task ChangeSender()
    {
        if(selected is null){status.Text="Choose the installation location first.";return Task.CompletedTask;}
        if(selected.Files.Any(f=>f.LogicalPath.StartsWith("Programs/Sender/",StringComparison.Ordinal))){status.Text="This installation already manages Stream Sender at the displayed location. It will be updated there.";return Task.CompletedTask;}
        var chosen=environment.Folder(this,"Choose a Stream Sender folder. An existing Sender will be reused.",selected.Components.GetValueOrDefault("Sender",""));
        if(chosen is not null){
            var path=Full(chosen);var exe=Path.Combine(path,"Y2Kable.StreamSender.exe");
            if(File.Exists(exe))Select(Discovery.WithSender(selected,Discovery.InspectSender(exe)));
            else {if(Directory.Exists(path)&&Directory.EnumerateFileSystemEntries(path).Any())throw new IOException("Choose an empty folder or an installed Stream Sender folder.");var map=new Dictionary<string,string>(selected.Components){["Sender"]=path};Select(selected with{Components=map,SenderInstallationRoot=null});}
        }
        return Task.CompletedTask;
    }
    Task Browse()
    {
        if(fresh.Checked){var path=environment.Folder(this,"Choose where to install Y2Kable "+package.Role,location.Text);if(path is not null)ChooseLocation(path);}
        else{var path=environment.File(this,"Choose your installed Y2Kable "+package.Role+" or its shortcut",package.Role=="Sender"?"Application or shortcut|Y2Kable.StreamSender.exe;*.lnk":package.Role=="Host"?"Application or shortcut|Y2Kable.exe;*.lnk":"Application or shortcut|Y2Kable.Client.exe;*.lnk");if(path is not null)Select(Discovery.Inspect(path,package.Role));}
        return Task.CompletedTask;
    }
    void Select(Installation installation)
    {
        installation=OptionalPrograms.Plan(installation);
        if(package.Role!="Sender" && package.ComponentVersions.ContainsKey("Sender")){
            if(!installation.Fresh&&!installation.Components.ContainsKey("Sender")){
                if(senderCandidates.Length==1)installation=Discovery.WithSender(installation,senderCandidates[0]);
            }
        }
        synchronizing=true;
        try{
            fresh.Checked=installation.Fresh;
            addStation.Checked=installation.OptionalAdditions.Contains("Station");addSender.Checked=installation.OptionalAdditions.Contains("Sender");
            if(installation.Fresh)installations.SelectedIndex=-1;
            else{if(!installations.Items.Contains(installation))installations.Items.Add(installation);installations.SelectedItem=installation;lastExisting=installation;}
        }finally{synchronizing=false;}
        selected=installation;complete=false;location.Text=installation.Root;settings.Text=installation.Components.GetValueOrDefault("Settings","");station.Text=installation.Components.GetValueOrDefault("Station","");sender.Text=installation.Components.GetValueOrDefault("Sender","");
        versions.Text=installation.Fresh?"Package version: "+package.Version:"Installed: "+installation.Version+"     New package: "+package.Version;
        introduction.Text=installation.Fresh?"Ready to install Y2Kable "+package.Role+" on this PC.":installation.State!="Installed"?"Ready to reinstall Y2Kable "+package.Role+" at its saved location.":"Y2Kable "+installation.Version+" is installed. Would you like to update this installation?";
        var pending=InstallEngine.Pending(installation.Root);recover.Visible=pending.Length>0;
        status.Text=pending.Length>0?"An interrupted update was found. Restore the previous version before continuing.":installation.Fresh?"Click Install to create these folders and install. Browse is optional.":"Ready — no application files changed.";
        Ready(pending.Length==0&&Number(installation.Version)<=Number(package.Version));
        if(Number(installation.Version)>Number(package.Version))status.Text="This installation is newer than the package. Downgrades are blocked.";
    }
    void Ready(bool ready){action.Enabled=ready&&operation is null&&!complete;action.Text=selected?.Fresh==true||selected is null&&fresh.Checked?"Install":selected is {State:not "Installed"}?"Reinstall":"Update";shortcuts.Enabled=selected is not null&&operation is null&&!complete;cancel.Text=complete?"Close":"Cancel";fresh.Enabled=installations.Enabled=browse.Enabled=operation is null;recover.Enabled=operation is null;
        foreach(var entry in new[]{("Station",addStation,stationBrowse),("Sender",addSender,senderBrowse)}){
            entry.Item2.Enabled=selected is not null&&operation is null&&!complete&&(!OptionalPrograms.Present(selected,entry.Item1)||selected.OptionalAdditions.Contains(entry.Item1));
            entry.Item3.Enabled=selected is not null&&operation is null&&!complete&&selected.Components.ContainsKey(entry.Item1);
        }
    }
    IProgress<InstallProgress> Progress()=>new Progress<InstallProgress>(p=>{status.Text=p.Message;progress.Style=p.Total>0?ProgressBarStyle.Blocks:ProgressBarStyle.Marquee;if(p.Total>0)progress.Value=Math.Clamp((int)(100d*p.Done/p.Total),0,100);});
    async Task Apply()
    {
        if(selected is null)return;operation=new();Ready(false);
        var runtime=environment.Runtime(shortcuts.Checked,testPorts);var engine=new InstallEngine(runtime);var reporting=Progress();
        try{
            var result=await Task.Run(()=>engine.Install(source,selected,reporting,operation.Token));
            complete=true;selected=result.Installation;status.Text=$"{package.Role} {package.Version} is installed and verified at {selected.Root}. {result.Identical} identical files were kept.";
            if(cleanup.Checked&&cleanup.Enabled){
                try{ExtractionCleanup.Schedule(ExtractionCleanup.Plan(source,package,Path.Combine(Path.GetDirectoryName(result.Journal)!,"extraction-cleanup.json")));status.Text+=" Extracted setup files will be cleaned up when you close this window. Your ZIP downloads are kept.";}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){status.Text+=" Installation succeeded; extracted setup files were kept: "+ex.Message;}
            }
            progress.Style=ProgressBarStyle.Blocks;progress.Value=100;
        }catch(Exception ex){status.Text=(ex is OperationCanceledException?"Canceled. ":"Installation did not complete. ")+ex.Message+" Recovery material was kept.";recover.Visible=InstallEngine.Pending(selected.Root).Length>0;}
        finally{operation.Dispose();operation=null;Ready(!complete&&!recover.Visible);}
    }
    async Task Recover()
    {
        if(selected is null)return;operation=new();Ready(false);
        try{var engine=new InstallEngine(environment.Runtime(shortcuts.Checked,testPorts));foreach(var journal in InstallEngine.Pending(selected.Root))await engine.Recover(journal,Progress());Select(selected.Fresh?Discovery.Fresh(selected.Root,package.Role):Discovery.Inspect(selected.Player,package.Role));status.Text="Previous files restored. You can retry the installation.";}
        catch(Exception ex){status.Text=ex.Message;}finally{operation.Dispose();operation=null;Ready(selected is not null&&!recover.Visible);}
    }
}
internal sealed class BrandedHeader:SetupHeader
{
    internal BrandedHeader(string workflow):base(LoadLogo(),workflow){}
    static Image LoadLogo(){using var resource=typeof(SetupWindow).Assembly.GetManifestResourceStream("Y2Kable.Installer.Brand.png")!;return new Bitmap(resource);}
}
