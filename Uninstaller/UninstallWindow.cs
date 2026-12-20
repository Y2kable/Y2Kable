using System.Drawing.Drawing2D;
using Y2Kable.Installer;
using Y2KableUpdater;
using static Y2Kable.Installer.PackagePaths;
namespace Y2Kable.Uninstall;

internal sealed record UninstallTestContext(string Index,ClientSearchEnvironment Search,string Reports,IRemovalRuntime Runtime);
internal sealed class UninstallWindow:Form
{
    readonly bool testing,preview;readonly string root;readonly UninstallTestContext? testContext;
    readonly HashSet<string> manualCandidates=new(StringComparer.OrdinalIgnoreCase);
    readonly Y2Button chooseClient=new(){Text="Choose Client...",AutoSize=true},chooseFolder=new(){Text="Choose Folder...",AutoSize=true},retry=new(){Text="Search again",AutoSize=true},usePath=new(){Text="Use location",AutoSize=true};
    readonly TextBox manualPath=new(){PlaceholderText="Or paste a Client shortcut, EXE, or folder path",Dock=DockStyle.Fill};
    int searchRevision;bool preparing,manualBusy;
    string IndexPath=>testContext?.Index??Discovery.RegistryFile;
    ClientDiscoveryResult Discover()=>ClientRemovalDiscovery.Scan(IndexPath,environment:testContext?.Search,additionalCandidates:manualCandidates.ToArray());
    readonly TableLayoutPanel body=new();readonly Label heading=new(),description=new(),status=new();
    readonly RadioButton keep=new(){Text="Uninstall, keep my data",Checked=true,AutoSize=true},remove=new(){Text="Uninstall, remove my data",AutoSize=true};
    readonly Label keepHint=new(){Text="Remove the applications. Keep preferences, connections, channels and Station games/saves for a later reinstall."},removeHint=new(){Text="Remove the applications and their owned data. Shared locations and original media are protected."};
    readonly Y2Button primary=new(){AutoSize=true,MinimumSize=new(150,40),Margin=new(6,2,0,2)},back=new(){AutoSize=true,MinimumSize=new(110,40),Margin=new(6,2,0,2)};readonly ProgressBar progress=new(){Height=18,Dock=DockStyle.Top,Visible=false};
    readonly TextBox detail=new(){Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Height=150,Dock=DockStyle.Top,BorderStyle=BorderStyle.FixedSingle};
    Installation[] targets=[],known=[];string[] discoveryWarnings=[],discoveredRoots=[];RemovalPlan[] plans=[];CancellationTokenSource? operation;int step;bool complete;
    public UninstallWindow(string root,bool testing,bool preview=false,UninstallTestContext? testContext=null)
    {
        SetupLayout.Begin(this);
        this.root=root;this.testing=testing;this.preview=preview;this.testContext=testContext;
        Text=testing?"Y2Kable Test Client Uninstaller":"Y2Kable Uninstaller";ClientSize=new(760,470);MinimumSize=new(360,280);StartPosition=FormStartPosition.CenterScreen;
        BackColor=Color.FromArgb(52,58,64);ForeColor=Color.White;Font=new("Segoe UI",10);AutoScaleMode=AutoScaleMode.Dpi;
        UpdaterLayout.CreateContent(this,body);body.RowCount=0;body.RowStyles.Clear();
        Add(new ProductHeader(testing?"TEST CLIENT UNINSTALLER":"UNINSTALL"){Height=84,Dock=DockStyle.Top});
        heading.Font=new(Font.FontFamily,17,FontStyle.Bold);Add(heading);Add(description);Add(keep);
        Add(keepHint);
        Add(remove);Add(removeHint);
        if(testing){
            var choices=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};choices.Controls.AddRange([chooseClient,chooseFolder,retry]);Add(choices);
            var pathRow=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2};pathRow.ColumnStyles.Add(new(SizeType.Percent,100));pathRow.ColumnStyles.Add(new(SizeType.AutoSize));pathRow.Controls.Add(manualPath,0,0);pathRow.Controls.Add(usePath,1,0);Add(pathRow);
            manualPath.BackColor=Color.FromArgb(37,44,49);manualPath.ForeColor=Color.White;
            chooseClient.Click+=async(_,_)=>{using var picker=new OpenFileDialog{Title="Choose the Client shortcut or installed application",Filter="Client or shortcut|Y2Kable.Client.exe;*.lnk|All files|*.*",DereferenceLinks=false};if(picker.ShowDialog(this)==DialogResult.OK)await AddManual(picker.FileName);};
            chooseFolder.Click+=async(_,_)=>{using var picker=new FolderBrowserDialog{Description="Choose a Client folder or a parent folder to search inside",UseDescriptionForTitle=true};if(picker.ShowDialog(this)==DialogResult.OK)await AddManual(picker.SelectedPath);};
            usePath.Click+=async(_,_)=>await AddManual(manualPath.Text);retry.Click+=async(_,_)=>await FindTargets();
            manualPath.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await AddManual(manualPath.Text);}};
        }
        Add(detail);Add(status);Add(progress);detail.BackColor=Color.FromArgb(37,44,49);detail.ForeColor=Color.White;
        if(testing)foreach(var c in body.Controls.Cast<Control>().Skip(3).Take(4))c.Visible=false;
        var footer=UpdaterLayout.Footer(this);primary.Text=testing?"Remove test Clients":"Continue";back.Text="Cancel";footer.Controls.Add(back);footer.Controls.Add(primary);
        primary.Click+=async(_,_)=>await Next();back.Click+=(_,_)=>{if(operation is not null){operation.Cancel();status.Text="Canceling preparation safely…";}else if(step>0&&!complete){step=0;Options();}else Close();};
        FormClosing+=(_,e)=>{if(operation is not null){e.Cancel=true;operation.Cancel();}};
        AcceptButton=primary;CancelButton=back;
        Shown+=async(_,_)=>{if(!preview)await FindTargets();};
        heading.Text=testing?"Reset Client connection testing":"How would you like to uninstall?";
        description.Text=testing?"Run this tool from any folder. It finds installed Clients automatically. If yours is missing, choose its usual shortcut, EXE, or installed folder below. Removal resets its Host connection; the Host, Settings, Station, Stream Sender and media stay.":"Choose what to keep. This affects only the installation shown below.";
        if(preview){Text="Y2Kable Client Uninstaller";detail.Text="Y2Kable Client 0.3.29\r\nC:\\Y2Kable Client\r\nStation library, managed games and saves: C:\\Y2Kable Client\\Programs\\Station\\Data";status.Text="Ready.";}
        else primary.Enabled=false;
        SetupLayout.End(this);
    }
    void Add(Control c){if(c is Label label)UpdaterLayout.Wrap(label);c.Margin=new(0,4,0,5);body.Controls.Add(c,0,body.RowCount++);}
    async Task FindTargets()
    {
        if(operation is not null||preparing||manualBusy||complete)return;
        var revision=++searchRevision;status.Text="Searching for installed Clients... Manual selection is available above.";
        try{
            if(testing){var result=await Task.Run(Discover);if(revision==searchRevision)ApplyDiscovery(result);return;}
            targets=await Task.Run(()=>new[]{Read<Installation>(Path.Combine(root,"y2kable-installation.json"))});
            if(!testing&&(targets[0].Role is not("Host" or "Client")||!InstallationOwnership.Same(targets[0].Root,root)))throw new IOException("This record belongs to a different installation.");
            if(!testing)Text="Y2Kable "+targets[0].Role+" Uninstaller";
            if(!testing&&targets[0].PendingRemoval is {} pending&&File.Exists(pending)){
                var previous=Read<RemovalJournal>(pending);remove.Checked=previous.Plan.Mode==RemovalMode.RemoveData;keep.Enabled=remove.Enabled=false;
            }
            detail.Text=string.Join(Environment.NewLine+Environment.NewLine,targets.Select(i=>"Y2Kable "+i.Role+" "+i.Version+Environment.NewLine+i.Root));
            primary.Enabled=targets.Length>0;status.Text=targets.Length==0?"No installed standalone Clients were found. The Host and extracted setup packages are not removed.":testing?$"Found {targets.Length} Client installation(s). One action removes all detected versions.":"Ready. Keep my data is selected.";
        }catch(Exception ex){status.Text=ex.Message;primary.Enabled=false;}
    }
    internal void ApplyDiscovery(ClientDiscoveryResult result)
    {
        targets=result.Clients;known=result.Known;discoveryWarnings=result.Warnings;discoveredRoots=result.Roots;
        detail.Text=string.Join(Environment.NewLine+Environment.NewLine,targets.Select(i=>"Y2Kable Client "+(i.Version=="0.0.0"?"(verified older installation)":i.Version)+Environment.NewLine+i.Root).Concat(discoveryWarnings));
        primary.Enabled=targets.Length>0;
        status.Text=targets.Length==0?"Client not found automatically. Choose Client, Choose Folder, or paste its location above. You do not need to move this uninstaller.":$"Found {targets.Length} Client installation(s)."+(discoveryWarnings.Length>0?" Unreadable saved records were bypassed; verified Clients can still be removed.":" Ready to remove.");
    }
    internal async Task AddManual(string path){
        if(operation is not null||preparing||manualBusy||complete)return;
        manualBusy=true;var revision=++searchRevision;ManualEnabled(false);primary.Enabled=false;status.Text="Checking the selected location and its subfolders...";
        try{
            var notes=new List<string>();var candidates=await Task.Run(()=>ClientLocator.ManualCandidates(path,notes));
            var result=await Task.Run(()=>ClientRemovalDiscovery.Scan(IndexPath,candidates));
            if(IsDisposed||revision!=searchRevision)return;
            if(result.Clients.Length==0){status.Text="That location could not be verified as an installed standalone Client. Choose its usual Client shortcut or installation folder. Host applications and setup downloads are not removed.";detail.Text=string.Join(Environment.NewLine,result.Warnings);return;}
            manualCandidates.UnionWith(result.Clients.Select(i=>i.Player));manualPath.Text=path;
            ApplyDiscovery(new(targets.Concat(result.Clients).DistinctBy(i=>Full(i.Player),StringComparer.OrdinalIgnoreCase).ToArray(),known.Concat(result.Known).DistinctBy(i=>Full(i.Root),StringComparer.OrdinalIgnoreCase).ToArray(),discoveryWarnings.Concat(result.Warnings).Concat(notes).Distinct().ToArray(),discoveredRoots.Concat(result.Roots).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()));
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException){if(!IsDisposed)status.Text=ex.Message;}
        finally{manualBusy=false;if(!IsDisposed){ManualEnabled(!complete);primary.Enabled=complete||targets.Length>0;}}
    }
    void ManualEnabled(bool value){foreach(var c in new Control[]{chooseClient,chooseFolder,retry,manualPath,usePath})c.Enabled=value;}
    internal int FoundCount=>targets.Length;
    internal bool Completed=>complete;
    internal string StatusText=>status.Text;
    internal Task SearchForCheck()=>FindTargets();
    internal Task RemoveForCheck()=>Next();
    internal void PasteForCheck(string value){manualPath.Text=value;usePath.PerformClick();}
    internal void ClickRemoveForCheck()=>primary.PerformClick();
    void Options(){keep.Visible=remove.Visible=keepHint.Visible=removeHint.Visible=!testing;primary.Text=testing?"Remove test Clients":"Continue";back.Text="Cancel";heading.Text=testing?"Reset Client connection testing":"How would you like to uninstall?";description.Text=testing?"Run this tool from any folder. It finds installed Clients automatically. If yours is missing, choose its usual shortcut, EXE, or installed folder below. Removal resets its Host connection; the Host, Settings, Station, Stream Sender and media stay.":"Choose what to keep. This affects only the installation shown below.";}
    async Task Next()
    {
        if(preview)return;if(complete){Close();return;}if(operation is not null||preparing||manualBusy)return;++searchRevision;preparing=true;primary.Enabled=false;ManualEnabled(false);
        try{
            if(step==0){
                if(testing)ApplyDiscovery(await Task.Run(()=>ClientRemovalDiscovery.Scan(IndexPath,targets.Select(i=>i.Player).Concat(manualCandidates).ToArray())));
                else known=InstallationOwnership.Known(Discovery.RegistryFile);
                if(targets.Length==0)return;
                // Exclude all removal targets when checking for other installations that share a
                // connection.
                var peers=testing?known.Where(i=>!targets.Any(t=>InstallationOwnership.Same(i.Root,t.Root))).ToArray():known;
                plans=targets.Select(i=>RemovalPlanner.Build(i,testing?RemovalMode.TestClient:remove.Checked?RemovalMode.RemoveData:RemovalMode.KeepData,peers)).ToArray();
                if(testing){await Run();return;}
                ShowReview();return;
            }
            if(step==1&&remove.Checked){ShowWarning();return;}
            await Run();
        }catch(Exception ex){status.Text=ex.Message;}
        finally{preparing=false;primary.Enabled=complete||targets.Length>0;ManualEnabled(!complete);}
    }
    void ShowReview()
    {
        step=1;keep.Visible=remove.Visible=keepHint.Visible=removeHint.Visible=false;heading.Text="Confirm uninstallation";
                description.Text=remove.Checked?"Application files and the owned data listed below will be removed. Original media and shared locations stay in place.":"Application files will be removed. Your data stays at the locations listed below and can be used by a later reinstall.";
                detail.Text=string.Join(Environment.NewLine,plans.SelectMany(p=>new[]{p.Installation.Root,$"{p.Files.Length} selected files"}.Concat(p.Data.Select(d=>(remove.Checked&&d.Owned?"Remove: ":"Keep: ")+d.Description+" - "+d.Path)).Concat(p.Retained)));
                primary.Text=remove.Checked?"Continue":"Uninstall";back.Text="Back";
    }
    void ShowWarning(){step=2;heading.Text="Permanently remove my data?";description.Text="This deletes the selected installation's owned preferences and data, including its managed Station games and saves where listed. These cannot be restored after completion. External games, original media and shared data are kept.";primary.Text="Delete data and uninstall";}
    internal void PreviewConfirmation(bool delete,bool warning=false)
    {
        remove.Checked=delete;
        var i=new Installation(@"C:\Y2Kable Client","Client","0.3.29",new(),@"C:\Y2Kable Client\Programs\Client\Y2Kable.Client.exe");
        plans=[new(i,delete?RemovalMode.RemoveData:RemovalMode.KeepData,[],[],[new(@"C:\Y2Kable Client\Data\Y2Kable Client","Client preferences",true,true),new(@"C:\Y2Kable Client\Programs\Station\Data","Station library, managed games and saves",true,true)],[])];
        ShowReview();if(warning)ShowWarning();
    }
    async Task Run()
    {
        operation=new();primary.Enabled=false;back.Text="Cancel";progress.Visible=true;progress.Style=ProgressBarStyle.Marquee;
        var reports=new List<string>();var engine=new RemovalEngine(testContext?.Runtime??new RemovalRuntime());
        var reporting=new Progress<string>(s=>status.Text=s);
        try{
            foreach(var reviewed in plans){
                var plan=reviewed;bool finishedPrevious=false;
                var location=Path.Combine(testContext?.Reports??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Y2Kable/Uninstall reports"),InstallationOwnership.Id(plan.Installation));
                // Recovery is scoped to this same installation and engine-created
                // journal folder. No arbitrary command-line deletion plans.
                if(Directory.Exists(location))foreach(var file in Directory.EnumerateFiles(location,"journal.json",SearchOption.AllDirectories)){
                    NoLinks(file);var previous=Read<RemovalJournal>(file);
                    if(!InstallationOwnership.Same(previous.Plan.Installation.Root,plan.Installation.Root))throw new IOException("An unrelated recovery record was preserved.");
                    if(previous.State is not("Complete" or "RolledBack")){
                        await Task.Run(()=>engine.Recover(file,reporting));
                        var recovered=Read<RemovalJournal>(file);
                        if(recovered.State=="Complete"){reports.Add(file);finishedPrevious=true;}
                        else plan=RemovalPlanner.Build(Read<Installation>(Path.Combine(plan.Installation.Root,"y2kable-installation.json")),plan.Mode,testing?known:InstallationOwnership.Known(Discovery.RegistryFile));
                    }
                }
                if(finishedPrevious)continue;
                var journal=Path.Combine(location,Guid.NewGuid().ToString("N"),"journal.json");
                if(testing)ClientRemovalDiscovery.RememberForReinstall(IndexPath,discoveredRoots,Path.GetDirectoryName(journal)!);
                reports.Add(await Task.Run(()=>engine.Execute(plan,journal,reporting,operation.Token)));
            }
            complete=true;heading.Text=testing?"Ready for a fresh Client connection":"Uninstallation complete";
            description.Text=testing?"Run the new Client setup. It can reinstall the detected Client location; its next launch starts Host discovery.":"The selected applications were removed. Any preserved data and files are listed below. Run the matching setup to reinstall this location.";
            detail.Text=string.Join(Environment.NewLine,plans.SelectMany(p=>p.Retained).Concat(reports.Select(p=>"Removal report: "+p)));
            status.Text="Completed. Shared resources and unrecognized files were protected.";primary.Text="Close";back.Visible=false;
        }catch(Exception ex){status.Text=(ex is OperationCanceledException?"Canceled. ":"Removal did not complete. ")+ex.Message;primary.Text="Try again";}
        finally{operation.Dispose();operation=null;primary.Enabled=true;progress.Style=ProgressBarStyle.Blocks;progress.Value=complete?100:0;progress.Visible=complete;}
    }
    internal void CheckButtonPainting(string output)
    {
        if(!primary.Enabled)throw new Exception("Recovered Client discovery left the removal action disabled.");
        var lines=new List<string>();
        foreach(bool enabled in new[]{true,false})foreach(bool focused in new[]{false,true}){
            primary.Enabled=enabled;if(focused&&enabled)primary.Focus();else back.Focus();Application.DoEvents();
            using var bitmap=new Bitmap(primary.Width,primary.Height);primary.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));
            foreach(var point in new[]{new Point(0,0),new Point(bitmap.Width-1,0),new Point(0,bitmap.Height-1),new Point(bitmap.Width-1,bitmap.Height-1)})
                if(bitmap.GetPixel(point.X,point.Y).ToArgb()!=primary.Parent!.BackColor.ToArgb())throw new Exception("Button corner is not painted with the surrounding panel color.");
            bitmap.Save(Path.Combine(output,$"Button-{enabled}-{focused}.png"));lines.Add($"PASS button enabled={enabled}, focused={focused}: corners match surrounding panel");
        }
        File.WriteAllLines(Path.Combine(output,"button-passed.txt"),lines);primary.Enabled=true;
    }
    internal void CheckLayout(Size size,string output)
    {
        Bounds=new Rectangle(Point.Empty,size);PerformLayout();
        if(primary.Parent is null||!ClientRectangle.Contains(RectangleToClient(primary.RectangleToScreen(primary.ClientRectangle))))throw new Exception("Uninstall action is clipped at "+size);
        if(testing&&!complete)foreach(var button in new[]{chooseClient,chooseFolder,retry,usePath})if(!ClientRectangle.Contains(RectangleToClient(button.RectangleToScreen(button.ClientRectangle))))throw new Exception("Manual selection is clipped at "+size);
        using var bitmap=new Bitmap(Width,Height);DrawToBitmap(bitmap,new Rectangle(0,0,Width,Height));bitmap.Save(output);
    }
}

internal sealed class ProductHeader:SetupHeader
{
    public ProductHeader(string caption):base(LoadLogo(),caption,19){}
    static Image LoadLogo(){using var stream=typeof(ProductHeader).Assembly.GetManifestResourceStream("Y2Kable.Brand.png")!;return new Bitmap(stream);}
}
internal static class UiChecks
{
    static ClientDiscoveryResult RecoverFixture(string output){
        var root=Path.GetFullPath(Path.Combine(output,"Discovery fixture"));Directory.CreateDirectory(root);
        var exe=Path.Combine(root,"Y2Kable.Client.exe");File.WriteAllText(exe,"disposable UI fixture; not executable");
        var i=new Installation(root,"Client","0.3.29",new(){{"Client",root}},exe){Files=[new("Programs/Client/Y2Kable.Client.exe",exe,Hash(exe),new FileInfo(exe).Length)]};
        Write(Path.Combine(root,"y2kable-installation.json"),i);var index=Path.Combine(output,"damaged-index.json");File.WriteAllBytes(index,new byte[16]);
        return ClientRemovalDiscovery.Scan(index,[exe]);
    }
    public static void Run(string output){Directory.CreateDirectory(output);foreach(var test in new[]{false,true})foreach(var size in new[]{new Size(640,440),new Size(800,560),new Size(1920,1040)}){using var window=new UninstallWindow("C:\\Disposable",test,true);window.Show();Application.DoEvents();window.CheckLayout(size,Path.Combine(output,$"{(test?"Tester":"Client")}-{size.Width}.png"));
        if(test&&size.Width==640){window.ApplyDiscovery(RecoverFixture(output));window.CheckLayout(size,Path.Combine(output,"Recovered-discovery-640.png"));window.CheckButtonPainting(output);}if(!test){window.PreviewConfirmation(false);window.CheckLayout(size,Path.Combine(output,$"Keep-{size.Width}.png"));window.PreviewConfirmation(true);window.CheckLayout(size,Path.Combine(output,$"Remove-{size.Width}.png"));window.PreviewConfirmation(true,true);window.CheckLayout(size,Path.Combine(output,$"Confirm-{size.Width}.png"));}window.Close();}File.WriteAllText(Path.Combine(output,"passed.txt"),"Fifteen rendered layout checks passed. 640x440 and 800x560 and 1920x1040 reserve taskbar space; no actual display mode was changed.");}
}
