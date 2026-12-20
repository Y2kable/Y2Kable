using Y2Kable.Uninstall;
using Y2KableUpdater;
using static Y2Kable.Installer.PackagePaths;

namespace Y2Kable.Installer;

internal sealed class ComponentSetupWindow : Form
{
    sealed record Row(CheckBox Pick,TextBox PathBox,Label Version);
    readonly Dictionary<string,Row> rows=new();
    readonly ComboBox detected=new(){Name="Installations",DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top};
    readonly TableLayoutPanel body=new();
    readonly Label status=new(){Name="Status"};
    readonly CheckBox shortcuts=new(){Text="Create desktop shortcuts",Checked=true,AutoSize=true};
    readonly CheckBox cleanup=new(){Text="Remove disposable extracted setup files after success",AutoSize=true};
    readonly Y2Button apply=new(){Name="Action",Text="Install / Update Selected",Primary=true};
    readonly Y2Button cancel=new(){Text="Cancel"};
    readonly Y2Button restore=new(){Text="Restore previous version",Visible=false};
    readonly ProgressBar progress=new(){Dock=DockStyle.Top,Height=12};
    readonly ChannelSelections? channelPage;
    readonly TabControl? tabs;
    readonly TabPage? channelsTab;
    bool needsTarget;
    string? listedHost;
    readonly string source;
    readonly ReleasePackage package;
    readonly SetupEnvironment environment;
    readonly bool testPorts;
    Installation current;
    Installation[] senders=[];
    readonly bool routeFreshHost;
    bool synchronizing,edited,finished;
    CancellationTokenSource? operation;
    internal Installation? GuidedTarget {get;private set;}
    internal string[]? GuidedComponents {get;private set;}
    internal Dictionary<string,string>? GuidedPaths {get;private set;}
    internal bool DesktopShortcuts=>shortcuts.Checked;
    internal bool CleanupRequested=>cleanup.Enabled && cleanup.Checked;
    internal ComponentSetupWindow(string source,bool testPorts=false,SetupEnvironment? environment=null,Installation[]? known=null,Installation? target=null,bool routeHost=false)
    {
        needsTarget=routeHost && target==null;
        routeFreshHost=routeHost;
        this.source=Full(source);this.testPorts=testPorts;this.environment=environment??new SetupEnvironment();
        package=PackagePaths.Load(source);
        current=new Installation(this.environment.DefaultRoot(package.Role),package.Role,"0.0.0",[],"",true);
        SetupLayout.Begin(this);Text="Y2Kable "+package.Role+" Setup";ClientSize=new Size(720,580);
        MinimumSize=new Size(380,285);Font=new Font("Segoe UI",10);BackColor=Y2Appearance.Panel;ForeColor=Color.White;
        var scroller=UpdaterLayout.CreateContent(this,body);
        if(package.Role=="Host"){
            channelPage=new ChannelSelections(source,package);
            tabs=new TabControl{Dock=DockStyle.Fill};
            var main=new TabPage("Install / Update"){BackColor=BackColor,ForeColor=ForeColor};
            var channels=channelsTab=new TabPage("Channels"){BackColor=BackColor,ForeColor=ForeColor};
            main.Controls.Add(scroller);channels.Controls.Add(channelPage);
            tabs.TabPages.Add(main);tabs.TabPages.Add(channels);Controls.Add(tabs);
            tabs.SelectedIndexChanged+=(_,_)=>{if(tabs.SelectedIndex==1 && !string.Equals(listedHost,current.Root,StringComparison.OrdinalIgnoreCase))LoadChannelChoices();};
            channelPage.SelectionChanged+=(_,_)=>{if(!synchronizing)edited=true;Ready();};
            status.TextChanged+=(_,_)=>channelPage.SetStatus(status.Text);
        }
        body.RowCount=0;body.RowStyles.Clear();
        Add(new BrandedHeader(package.Role+" Setup"){Dock=DockStyle.Top});
        var hint=new Label();hint.Text="Choose the components to install or update. Unchecked components are left alone.";UpdaterLayout.Wrap(hint);Add(hint);
        Add(detected);detected.AccessibleName="Detected installations";detected.Visible=false;
        detected.SelectedIndexChanged+=(_,_)=>{if(!synchronizing&&detected.SelectedItem is Installation i){edited=true;needsTarget=false;Display(i);}};
        foreach(var name in new[]{package.Role,"Settings","Station","Sender"})CreateRow(name);
        Add(shortcuts);cleanup.Enabled=this.environment.AllowCleanup&&ExtractionCleanup.Disposable(source);cleanup.Checked=cleanup.Enabled;Add(cleanup);
        UpdaterLayout.Wrap(status);Add(status);Add(progress);
        var footer=UpdaterLayout.Footer(this);footer.Controls.Add(cancel);footer.Controls.Add(apply);footer.Controls.Add(restore);
        apply.Click+=async(_,_)=>await Run(false);restore.Click+=async(_,_)=>await Run(true);
        cancel.Click+=(_,_)=>{if(operation!=null)operation.Cancel();else Close();};
        FormClosing+=(_,e)=>{if(operation!=null){e.Cancel=true;operation.Cancel();}};
        Shown+=async(_,_)=>await Discover(known,target);
        synchronizing=true;rows[package.Role].PathBox.Text=this.environment.DefaultRoot(package.Role);synchronizing=false;
        ReloadRoot();SetupLayout.End(this);
    }
    void Add(Control c){c.Margin=new Padding(0,2,0,4);body.RowStyles.Add(new RowStyle(SizeType.AutoSize));body.Controls.Add(c,0,body.RowCount++);}
    void CreateRow(string name)
    {
        string title=name switch{"Settings"=>"Y2K Settings","Station"=>"Y2K Station","Sender"=>"Y2Kable Stream Sender",_=>"Y2Kable "+name};
        var group=new TableLayoutPanel{AutoSize=true,Dock=DockStyle.Top,ColumnCount=2,RowCount=3,Padding=new Padding(6,2,6,2)};
        group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));group.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var box=new CheckBox{Name="Select"+name,Text=title,Checked=name==package.Role||name=="Settings",AutoSize=true};
        var path=new TextBox{Name="Path"+name,AccessibleName=title+" installation location",Dock=DockStyle.Fill,Anchor=AnchorStyles.Left|AnchorStyles.Right,
            BackColor=Color.FromArgb(32,38,43),ForeColor=Color.White,BorderStyle=BorderStyle.FixedSingle};
        var browse=new Y2Button{Name="Browse"+name,Text="Browse…",AccessibleName="Browse for "+title};
        var info=new Label{ForeColor=Color.Gainsboro};UpdaterLayout.Wrap(info);
        group.Controls.Add(box,0,0);group.SetColumnSpan(box,2);group.Controls.Add(path,0,1);group.Controls.Add(browse,1,1);
        group.Controls.Add(info,0,2);group.SetColumnSpan(info,2);Add(group);rows[name]=new(box,path,info);
        box.CheckedChanged+=(_,_)=>{if(!synchronizing){edited=true;Ready();}};
        path.TextChanged+=(_,_)=>{if(!synchronizing){edited=true;finished=false;if(name==package.Role)needsTarget=false;Ready();}};
        path.Leave+=(_,_)=>{if(synchronizing)return;if(name==package.Role)ReloadRoot();else ShowVersion(name);};
        browse.Click+=(_,_)=>{var chosen=environment.Folder(this,"Choose the "+title+" installation folder",path.Text);
            if(chosen==null)return;path.Text=chosen;if(name==package.Role)ReloadRoot();else ShowVersion(name);};
    }
    async Task Discover(Installation[]? known,Installation? target)
    {
        try{
            var found=known??await environment.Find(package.Role,source);senders=await environment.Find("Sender",source);
            if(IsDisposed)return;
            synchronizing=true;try{detected.Items.AddRange(found);detected.Visible=found.Length>0;}finally{synchronizing=false;}
            if(!edited){if(target!=null)Display(target);else if(found.Length==1)Display(found[0]);else ReloadRoot();}
            if(found.Length>1&&!edited)status.Text="Choose a detected installation or enter its location below.";
        }catch(Exception ex){if(!IsDisposed)status.Text="Discovery could not finish. You can enter the locations below. "+ex.Message;}
    }
    bool ReloadRoot()
    {
        try{
            var next=ComponentPlan.At(rows[package.Role].PathBox.Text,package.Role);
            if(current.Components.Count==0||!InstallationOwnership.Same(next.Root,current.Root))Display(next);
            else{current=next;ShowVersion(package.Role);Ready();}
            return true;
        }catch(Exception ex){status.Text=ex.Message;return false;}
    }
    void LoadChannelChoices()
    {
        try{channelPage!.LoadHost(current);listedHost=current.Root;}
        catch(Exception ex){channelPage!.ShowError(ex.Message);listedHost=null;}
        Ready();
    }
    void Display(Installation i)
    {
        var retained=rows.Where(x=>current.Fresh&&i.Fresh&&current.Components.Count>0&&x.Key!=package.Role&&
            !string.Equals(x.Value.PathBox.Text,ComponentPlan.Suggested(current,x.Key),StringComparison.OrdinalIgnoreCase))
            .ToDictionary(x=>x.Key,x=>x.Value.PathBox.Text);
        synchronizing=true;
        try{
            current=i;
            if(routeFreshHost && tabs!=null && channelsTab!=null){
                bool allowChannels=!i.Fresh && !i.CompanionOnly;
                if(!allowChannels && tabs.TabPages.Contains(channelsTab))tabs.TabPages.Remove(channelsTab);
                if(allowChannels && !tabs.TabPages.Contains(channelsTab))tabs.TabPages.Add(channelsTab);
            }
            if(channelPage!=null && !string.Equals(listedHost,i.Root,StringComparison.OrdinalIgnoreCase)){
                if(tabs!.SelectedIndex==1)LoadChannelChoices();else{channelPage.ResetChoices();listedHost=null;}
            }
            foreach(var (name,row) in rows){
                row.PathBox.Text=name==package.Role?i.Root:ComponentPlan.Suggested(i,name);
                if(name=="Sender"&&!OptionalPrograms.Present(i,name)&&senders.Length==1)row.PathBox.Text=senders[0].Components["Sender"];
                if(retained.TryGetValue(name,out var custom))row.PathBox.Text=custom;
                ShowVersion(name);
            }
            detected.SelectedItem=detected.Items.Cast<Installation>().FirstOrDefault(x=>InstallationOwnership.Same(x.Root,i.Root));
            restore.Visible=InstallEngine.Pending(i.Root).Length>0;
            status.Text=restore.Visible?"Restore the interrupted operation before continuing.":"";
        }finally{synchronizing=false;}Ready();
    }
    void ShowVersion(string name)
    {
        var row=rows[name];
        try{var folder=name==package.Role?current.Components[name]:ComponentPlan.Folder(row.PathBox.Text);
            var exe=Path.Combine(folder,ComponentPlan.Exe(name));
            var state=File.Exists(exe)?"Installed "+AppVersion(exe):"Available to install";
            row.Version.Text=state+"     Package "+package.ComponentVersions[name];
        }catch(Exception){row.Version.Text="Check the location     Package "+package.ComponentVersions[name];}
    }
    void Ready(){
        apply.Enabled=!needsTarget&&operation==null&&!finished&&!restore.Visible&&(rows.Values.Any(r=>r.Pick.Checked)||channelPage?.HasSelection==true);
        cancel.Text=operation!=null?"Cancel":finished?"Close":"Cancel";
    }
    async Task Run(bool recovery)
    {
        if(needsTarget||operation!=null||!ReloadRoot())return;
        if(routeFreshHost && !recovery && (current.Fresh || current.CompanionOnly) && rows["Host"].Pick.Checked){
            GuidedTarget=current;
            GuidedComponents=rows.Where(r=>r.Value.Pick.Checked).Select(r=>r.Key).ToArray();
            GuidedPaths=rows.ToDictionary(r=>r.Key,r=>r.Value.PathBox.Text);
            Close();return;
        }
        var requests=channelPage?.Requests()??[];
        if(requests.Length>0 && !rows[package.Role].Pick.Checked && (current.Fresh||current.CompanionOnly)){
            status.Text="Select Y2Kable Host to install channels on this PC.";return;
        }
        if(!recovery && channelPage?.MissingSource(requests) is {} missing){status.Text=missing;return;}
        if(!recovery && requests.Any(r=>r.Action=="programming")){
            var count=requests.Count(r=>r.Action=="programming");
            var keep=new TaskDialogCommandLinkButton("Update programming only","Keep scheduling settings where possible.");
            var full=new TaskDialogCommandLinkButton("Apply full updates","Use the scheduling settings from the packages.");
            var choice=TaskDialog.ShowDialog(this,new TaskDialogPage{
                Caption="Confirm channel updates",Heading=$"Update {count} installed channel(s)?",
                Text="Programs removed or recreated by the author may require scheduling adjustments.",
                Buttons={keep,full,TaskDialogButton.Cancel},DefaultButton=keep,AllowCancel=true
            });
            if(choice!=keep && choice!=full)return;
            if(choice==full)requests=requests.Select(r=>r.Action=="programming"?r with{Action="full"}:r).ToArray();
        }
        var removeExtracted=cleanup.Enabled&&cleanup.Checked;
        operation=new();body.Enabled=false;if(channelPage!=null)channelPage.Enabled=false;restore.Enabled=false;Ready();
        try{
            var engine=new InstallEngine(environment.Runtime(shortcuts.Checked,testPorts));
            var reporter=new Progress<InstallProgress>(p=>{status.Text=p.Message;if(p.Total>0)progress.Value=Math.Clamp((int)(100d*p.Done/p.Total),0,100);});
            if(recovery){
                foreach(var record in InstallEngine.Pending(current.Root))await engine.Recover(record,reporter);
                Display(ComponentPlan.At(current.Root,package.Role));status.Text="Previous files restored.";return;
            }
            if(!rows.Values.Any(r=>r.Pick.Checked)){
                await Task.Run(()=>InstallEngine.RetainBundledChannels(source,current,package,operation.Token));
                await channelPage!.Apply(current,requests,m=>status.Text=m,operation.Token);
                listedHost=null;Display(current);status.Text="Selected channels updated.";return;
            }
            var plan=ComponentPlan.Prepare(current,package,rows.Where(x=>x.Value.Pick.Checked).Select(x=>x.Key).ToArray(),
                rows.ToDictionary(x=>x.Key,x=>x.Value.PathBox.Text),out var newer);
            string note=newer.Length==0?"":" Kept newer "+string.Join(", ",newer)+".";
            if(plan.SelectedComponents!.Length==0){
                if(package.Role=="Host" && !current.Fresh && !current.CompanionOnly)await Task.Run(()=>InstallEngine.RetainBundledChannels(source,current,package,operation.Token));
                if(requests.Length>0){await channelPage!.Apply(current,requests,m=>status.Text=m,operation.Token);listedHost=null;Display(current);}
                status.Text=("Selected changes complete. "+note).Trim();return;
            }
            var result=await Task.Run(()=>engine.Install(source,plan,reporter,operation.Token));
            current=result.Installation;
            if(requests.Length>0)await channelPage!.Apply(current,requests,m=>status.Text=m,operation.Token);
            listedHost=null;Display(current);finished=true;status.Text="Installed and verified: "+string.Join(", ",plan.SelectedComponents)+"."+note;
            if(removeExtracted){
                try{ExtractionCleanup.Schedule(ExtractionCleanup.Plan(source,package,Path.Combine(Path.GetDirectoryName(result.Journal)!,"extraction-cleanup.json")));}
                catch(Exception ex){status.Text+=" Extracted files kept. "+ex.Message;}
            }
        }catch(Exception ex){listedHost=null;if(channelPage!=null)try{Display(ComponentPlan.At(current.Root,package.Role));}catch(IOException){}status.Text=ex is OperationCanceledException?"Canceled.":ex.Message;restore.Visible=InstallEngine.Pending(current.Root).Length>0;}
        finally{operation.Dispose();operation=null;body.Enabled=true;if(channelPage!=null)channelPage.Enabled=true;restore.Enabled=true;Ready();}
    }
}
