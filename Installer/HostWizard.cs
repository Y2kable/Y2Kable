using System.Diagnostics;
using Y2Kable.Installer;
using Y2Kable.Core;

namespace Y2KableSetupPreview3;

internal sealed partial class SetupWindow
{
    readonly string source;
    readonly SetupEnvironment environment;
    readonly ReleasePackage package;
    readonly bool testPorts;
    readonly HashSet<string> selected;
    readonly Dictionary<string,string> customPaths=new();
    readonly ChannelSelections.Starter[] inventory;
    readonly CheckBox installAll=new(){Text="Install All",AccessibleName="Install All",AutoSize=true,Font=Type(10.5f,true)};
    bool syncingChannels;
    readonly ChannelBatches channelBatches;
    readonly ChannelSelections channels;
    Installation target;
    Installation? installed;
    bool cleanup;
    readonly bool allowCleanup;
    string? journal,existingStation;
    internal Installation? UpdateTarget {get;private set;}

    internal SetupWindow(string source,SetupEnvironment environment,Installation target,bool testPorts,
        string[]? components,Dictionary<string,string>? paths,bool shortcuts,bool cleanup)
    {
        this.source=source;this.environment=environment;this.target=target;this.testPorts=testPorts;
        package=PackagePaths.Load(source);
        channels=new ChannelSelections(source,package);
        channelBatches=new(scroll);
        inventory=channels.Inventory().ToArray();
        selectedChannels.UnionWith(inventory.Select(s=>s.Folder));
        installAll.Checked=inventory.Length>0;
        installAll.CheckedChanged+=(_,_)=>{
            if(syncingChannels)return;
            syncingChannels=true;
            try{
                if(installAll.Checked)selectedChannels.UnionWith(inventory.Select(s=>s.Folder));
                else selectedChannels.ExceptWith(inventory.Select(s=>s.Folder));
                foreach(var row in page.Controls.OfType<StarterChannelRow>())
                    foreach(var box in row.Controls.OfType<CheckBox>())box.Checked=installAll.Checked;
            }finally{syncingChannels=false;}
        };
        selected=new(components??["Host","Settings"]);
        if(paths!=null)foreach(var (name,path) in paths)
            if(name!="Host" && !InstallationOwnership.Same(path,ComponentPlan.Suggested(target,name)))customPaths[name]=path;
        location=target.Root;shortcut=shortcuts;this.cleanup=cleanup;
        allowCleanup=environment.AllowCleanup && ExtractionCleanup.Disposable(source);
        InitializeWizard();Text="Y2Kable Host Setup";
        Disposed+=(_,_)=>{channels.Dispose();installAll.Dispose();};
    }

    void BuildSteps()
    {
        steps.AddRange([("welcome","Welcome"),("location","Installation"),("player","Host & player"),("media","Media library"),
            ("channels","Channels"),("tour","Admin Tools tour"),("review","Review"),("finish","Finish")]);
    }
    string Destination(string name)=>customPaths.GetValueOrDefault(name) ??
        (InstallationOwnership.Same(location,target.Root) ? ComponentPlan.Suggested(target,name) : Path.Combine(location,"Programs",name));

    void Browse(string name,string value,Action<string> change)
    {
        var chosen=environment.Folder(this,"Choose "+name,value);
        if(chosen!=null){change(chosen);ShowPage(current);}
    }
    bool CheckTarget()
    {
        target=ComponentPlan.At(location,"Host");
        if((target.Fresh||target.CompanionOnly) && InstallEngine.Pending(target.Root).Length==0)return true;
        UpdateTarget=target;DialogResult=DialogResult.OK;return false;
    }
    void ShowPage(string id)
    {
        if(running || complete && id!="finish" || installed!=null && !complete && id!="install")return;
        if(current=="location" && id!="location" && id!="welcome"){
            try{if(!CheckTarget())return;}
            catch(Exception ex){MessageBox.Show(this,ex.Message,"Installation location");return;}
        }
        if(!Available(id) || id=="finish"&&!complete)return;
        if(current=="location" && selected.Count==0 && id!="welcome"){MessageBox.Show(this,"Select at least one application.");return;}
        if(id is "review" or "install" && CoreSelected && string.IsNullOrWhiteSpace(pcName)){ShowPage("player");return;}
        channelBatches.Reset();
        current=id;visited.Add(id);page.SuspendLayout();
        installAll.Parent=null;
        try{
            while(page.Controls.Count>0)page.Controls[0].Dispose();
            page.RowCount=0;page.RowStyles.Clear();scroll.AutoScrollPosition=Point.Empty;
            Line(id switch{"install"=>"Installing","welcome"=>"Welcome to Y2Kable","channels"=>"Starter channels",
                "review"=>"Review your setup",_=>steps.First(s=>s.Id==id).Name},25,true);
            switch(id){
            case "welcome": Welcome();break;
            case "location": InstallationPage();break;
            case "player": PlayerPage();break;
            case "media": MediaPage();break;
            case "channels":
                Intro("Pick any channels you want in your starting lineup. You can add the others later in Admin Tools.");
                var options=new FlowLayoutPanel{AutoSize=true,BackColor=Ink,Padding=new(Px(8))};
                if(inventory.Length>0)options.Controls.Add(installAll);
                if(channels.HasGeneral)
                    options.Controls.Add(Option(ChannelSelections.General,selectedChannels.Contains(ChannelSelections.GeneralFolder),v=>{
                        if(v)selectedChannels.Add(ChannelSelections.GeneralFolder);else selectedChannels.Remove(ChannelSelections.GeneralFolder);
                    }));
                Add(options);
                channelBatches.Start(inventory.Length,AppendChannels);
                if(inventory.Length==0)Note("This package contains no starter channels.");
                break;
            case "tour":
                RenderTour();break;
            case "review": ReviewPage();break;
            case "install":
                Line(location,12,true);
                status=Line("Ready to install your selections.");
                progress=new ProgressBar{Height=22};Add(progress);
                runButton=ActionButton("Set up Y2Kable",StartSetup);
                cancelRun=ActionButton("Cancel setup",CancelSetup);cancelRun.Enabled=false;break;
            case "finish": FinishPage();break;
            }
        }finally{page.ResumeLayout(true);ResizeText();Chapters();Navigation();}
    }
    void AppendChannels(int first,int end)
    {
        page.SuspendLayout();
        try{
            for(int i=first;i<end;i++){
                var item=inventory[i];
                var box=new CheckBox{Text=item.Name+"  ·  v"+item.Version,Checked=selectedChannels.Contains(item.Folder),AutoSize=true,UseMnemonic=false};
                box.CheckedChanged+=(_,_)=>{
                    if(box.Checked)selectedChannels.Add(item.Folder);else selectedChannels.Remove(item.Folder);
                    if(syncingChannels)return;
                    syncingChannels=true;
                    try{installAll.Checked=inventory.All(row=>selectedChannels.Contains(row.Folder));}
                    finally{syncingChannels=false;}
                };
                box.Font=Type(11,true);
                var row=new StarterChannelRow(item,box);
                void Tint()=>row.BackColor=box.Checked?Color.FromArgb(25,62,101):panelColor;
                Tint();box.CheckedChanged+=(_,_)=>Tint();
                foreach(var label in row.Controls.OfType<Label>()){label.Font=Type(10);label.Click+=(_,_)=>box.Checked=!box.Checked;}
                Add(row);row.Margin=new Padding(0,0,0,1);
            }
            ResizeText();
        }finally{page.ResumeLayout(true);}
    }
    void Open(string path)
    {
        try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}
        catch(Exception ex){MessageBox.Show(this,ex.Message,"Could not open shortcut");}
    }
    async void StartSetup()
    {
        if(running || complete)return;
        if(CoreSelected && ChannelSelections.MissingSource(inventory,selectedChannels.Contains) is {} missing){
            ShowPage("channels");MessageBox.Show(this,missing,"Channel selection");return;
        }
        if(CoreSelected && string.IsNullOrWhiteSpace(pcName)){ShowPage("player");return;}
        if(ParentMediaFolderStore.Check(parentMedia).Error is {} message){MessageBox.Show(this,message,"Media folder");ShowPage("media");return;}
        if(installed==null){
            try{if(!CheckTarget())return;}
            catch(Exception ex){status!.Text=ex.Message;return;}
        }
        running=true;operation=new();Chapters();Navigation();runButton!.Enabled=false;cancelRun!.Enabled=true;
        var reporter=new Progress<InstallProgress>(p=>{
            if(current!="install" || !running || status!.IsDisposed)return;
            status.Text=p.Message;
            if(p.Total>0)progress!.Value=Math.Clamp((int)(100d*p.Done/p.Total),0,100);
        });
        try{
            if(installed==null){
                var paths=selected.ToDictionary(n=>n,n=>n=="Host"?location:Destination(n));
                var plan=ComponentPlan.Prepare(target,package,selected,paths,out _);
                var runtime=environment.Runtime(shortcut,testPorts);
                var preferences=new HostPreferences(pcName.Trim(),playback,parentMedia,existingStation,shortcut);
                if(runtime is WindowsRuntime windows)windows.OpenViewer=false;
                var engine=new InstallEngine(runtime){SaveFreshHostPreferences=preferences.Save};
                var result=await Task.Run(()=>engine.Install(source,plan,reporter,operation.Token));
                installed=result.Installation;journal=result.Journal;
            }
            if(CoreSelected)foreach(var folder in selectedChannels.OrderBy(x=>x!=ChannelSelections.GeneralFolder).ThenBy(x=>Path.GetFileName(x) is "Atlas" or "Y2K Kids" or "Cartoon Clubhouse Max").ToArray()){
                var request=new ChannelSelections.Request(folder,folder==ChannelSelections.GeneralFolder?"general-filler":"install-if-missing",null);
                await channels.Apply(installed,[request],m=>status!.Text=m,operation.Token);
            }
            if(cleanup && journal!=null)ExtractionCleanup.Schedule(ExtractionCleanup.Plan(source,package,
                Path.Combine(Path.GetDirectoryName(journal)!,"extraction-cleanup.json")));
            running=false;complete=true;ShowPage("finish");
        }catch(Exception ex){
            status!.Text=(installed==null?"Setup did not complete. ":"Host installed. Setup could not finish the remaining steps. ")+ex.Message;
        }finally{
            running=false;operation.Dispose();operation=null;
            if(!complete){runButton!.Enabled=true;runButton.Text="Retry";cancelRun!.Enabled=false;Chapters();Navigation();}
        }
    }
    void CancelSetup(){operation?.Cancel();}
}
