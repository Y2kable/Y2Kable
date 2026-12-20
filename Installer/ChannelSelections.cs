using System.Diagnostics;
using System.Text.Json;
using static Y2Kable.Installer.PackagePaths;

namespace Y2Kable.Installer;

internal sealed class ChannelSelections : FlowLayoutPanel
{
    const string Prefix="Programs/Server/Starter Channels/";
    const string Warning="Programming-only updates preserve existing scheduling settings where possible. Programs removed or recreated by the channel author may require manual scheduling adjustments.";
    sealed record Choice(string Label,string Action,string? Target=null){public override string ToString()=>Label;}
    internal sealed record Starter(string Folder, Guid Vin, string Name, int Version, string Description, string? Thumbnail);
    internal sealed record Request(string Folder,string Action,string? Target);
    internal const string General="Internet Archive General Filler";
    internal const string GeneralFolder=Prefix+General;
    internal bool HasGeneral=>package.Files.Any(f=>f.Path==GeneralFolder+"/general.json");
    CheckBox? general;
    readonly string source;
    readonly ReleasePackage package;
    sealed class Row(Starter starter,string title,Choice[] options,int selected)
    {
        public Starter Starter {get;}=starter;
        public string Title {get;}=title;
        public Choice[] Options {get;}=options;
        public int Index {get;set;}=selected;
        public Choice Current=>Options[Index];
        public ComboBox? Box {get;set;}
    }
    readonly List<Row> rows=[];
    readonly ChannelBatches batches;
    bool synchronizing;
    readonly HashSet<Guid> installedVins=[];
    Starter[] inventory=[];
    public static string? MissingSource(Starter[] list,Func<string,bool> selected,HashSet<Guid>? installed=null)
    {
        foreach(var (vin,sources,name) in Y2Kable.Sharing.ChannelPackageFiles.Dependencies){
            if(!list.Any(x=>x.Vin==vin && selected(x.Folder)))continue;
            var missing=sources.Where(id=>installed?.Contains(id)!=true && !list.Any(x=>x.Vin==id && selected(x.Folder)))
                .Select(id=>list.FirstOrDefault(x=>x.Vin==id)?.Name ?? id.ToString()).ToArray();
            if(missing.Length>0)return name+" requires "+string.Join(", ",missing)+". Select the missing channels or leave "+name+" out.";
        }
        return null;
    }
    internal string? MissingSource(Request[] requests)=>MissingSource(inventory,f=>requests.Any(r=>r.Folder==f),installedVins);
    readonly Label warning=new(){Text=Warning,AutoSize=true,MaximumSize=new Size(490,0)};
    readonly Label status=new(){AutoSize=true,MaximumSize=new Size(490,0),AccessibleName="Channel operation status"};
    public void SetStatus(string message){status.Text=message;status.Visible=message.Length>0;}
    public event EventHandler? SelectionChanged;
    public bool HasSelection=>Requests().Length>0;

    public ChannelSelections(string source,ReleasePackage package)
    {
        this.source=source;this.package=package;
        batches=new(this);
        Dock=DockStyle.Fill;AutoScroll=true;WrapContents=false;FlowDirection=FlowDirection.TopDown;Padding=new Padding(12);
    }
    int RowWidth=>Math.Max(160,ClientSize.Width-Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-10);
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        SuspendLayout();
        try{
            foreach(var row in Controls.OfType<StarterChannelRow>())FitCard(row);
            foreach(var header in Controls.OfType<BrandedHeader>())header.Width=RowWidth;
        }finally{ResumeLayout(true);}
    }
    void FitCard(StarterChannelRow row)=>row.Fit(RowWidth);
    public void ResetChoices()
    {
        batches.Reset();
        AutoScrollPosition=Point.Empty;
        foreach(var child in Controls.Cast<Control>().Where(c=>c!=warning && c!=status).ToArray())child.Dispose();
        Controls.Clear();rows.Clear();general=null;installedVins.Clear();inventory=[];
    }
    public void ShowError(string message){ResetChoices();Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(450,0),Text="Channel list unavailable. "+message});}
    public void LoadHost(Installation host)
    {
        SuspendLayout();
        try{LoadOptions(host);}finally{ResumeLayout(true);}
    }
    void LoadOptions(Installation host){
        ResetChoices();Controls.Add(new BrandedHeader("Channels"){Width=RowWidth,Height=64});
        var policyRoot=Path.Combine(File.Exists(Path.Combine(host.Root,".y2kable-beta"))?Path.Combine(host.Root,"Data"):Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Y2Kable","AdminTools","channels");
        var editions=new List<(Guid Vin,string Id,int Full,int Programming)>();
        if(!host.Fresh && Directory.Exists(policyRoot))
            foreach(var path in Directory.EnumerateFiles(policyRoot,"*.json")){
                if(!Guid.TryParse(Path.GetFileNameWithoutExtension(path),out var id))continue;
                using var doc=JsonDocument.Parse(File.ReadAllText(path));var p=doc.RootElement;
                if(p.TryGetProperty("channelVin",out var v)&&Guid.TryParse(v.GetString(),out var vin))
                    editions.Add((vin,id.ToString(),p.GetProperty("fullVersion").GetInt32(),p.GetProperty("programmingVersion").GetInt32()));
            }
        if(HasGeneral){
            general=new CheckBox{AutoSize=true,Text=General,AccessibleName=General};
            general.CheckedChanged+=(_,_)=>SelectionChanged?.Invoke(this,EventArgs.Empty);
            Controls.Add(general);
        }
        inventory=Inventory().ToArray();
        var bar=new FlowLayoutPanel{AutoSize=true,WrapContents=false};
        var bulk=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=210,AccessibleName="Apply to All"};
        bulk.Items.AddRange(["Select action","Install / Update All","Do Nothing"]);
        bulk.SelectedIndex=0;
        bar.Controls.Add(new Label{Text="Apply to All",AutoSize=true,Margin=new Padding(0,7,10,0)});
        bar.Controls.Add(bulk);Controls.Add(bar);
        void Changed(){
            if(synchronizing)return;
            synchronizing=true;
            try{
                if(bulk.SelectedIndex>0 && rows.Any(r=>r.Index!=(bulk.SelectedIndex==1?1:0)))
                    bulk.SelectedIndex=0;
                warning.Visible=Requests().Any(r=>r.Action=="programming");
            }finally{synchronizing=false;}
            SelectionChanged?.Invoke(this,EventArgs.Empty);
        }
        foreach(var starter in inventory){
            var (folder,vin,name,version,_,_)=starter;
            var matches=editions.Where(e=>e.Vin==vin).ToArray();
            // A local author's original channel can have the VIN as its actual
            // identity without an imported edition. Never install over it.
            bool original=!host.Fresh && matches.Length==0 &&
                File.Exists(Path.Combine(host.Root,"Channel Branding",vin+".json"));
            bool installed=original || matches.Length>0;
            if(installed)installedVins.Add(vin);
            var choices=new List<Choice>{new("Do Nothing","none")};
            var state=installed?"Installed":"Available to install";
            if(!installed)choices.Add(new("Install","install"));
            else if(original || matches.Length>1){
                choices.Add(new("Update","skip"));
                state+=original?" · local original kept":" · choose a copy to update";
            }
            foreach(var e in matches){
                var label=matches.Length>1?" ("+e.Id+")":"";
                bool newer=version>=e.Full && version>e.Programming;
                if(matches.Length==1)state+=" · programming v"+e.Programming+", full v"+e.Full+
                    (newer?"":version<Math.Max(e.Full,e.Programming)?" · newer installed":" · current");
                if(newer || matches.Length==1)
                    choices.Add(new("Update"+label,newer?"programming":"skip",e.Id));
            }
            rows.Add(new(starter,name+"  ·  v"+version+"  ·  "+state,choices.ToArray(),installed?1:0));
        }
        void Append(int first,int end)
        {
            SuspendLayout();
            try{
                for(int i=first;i<end;i++){
                    var row=rows[i];
                    var title=new Label{AutoSize=true,Text=row.Title,UseMnemonic=false};
                    var card=new StarterChannelRow(row.Starter,title);FitCard(card);Controls.Add(card);
                    var box=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=300,DropDownWidth=440,AccessibleName=row.Starter.Name+" channel action"};
                    box.Items.AddRange(row.Options);
                    box.SelectedIndex=row.Index;
                    row.Box=box;
                    box.SelectedIndexChanged+=(_,_)=>{
                        if(box.SelectedIndex<0)return;
                        row.Index=box.SelectedIndex;
                        Changed();
                    };
                    Controls.Add(box);
                }
                Controls.SetChildIndex(warning,Controls.Count-1);
                Controls.SetChildIndex(status,Controls.Count-1);
            }finally{ResumeLayout(true);}
        }
        bulk.SelectedIndexChanged+=(_,_)=>{
            if(synchronizing || bulk.SelectedIndex<=0)return;
            synchronizing=true;
            try{
                foreach(var row in rows){
                    row.Index=bulk.SelectedIndex==1?1:0;
                    if(row.Box!=null)row.Box.SelectedIndex=row.Index;
                }
            }
            finally{synchronizing=false;}
            Changed();
        };
        if(rows.Count==0)Controls.Add(new Label{AutoSize=true,Text="No versioned channels in this package."});
        Controls.Add(warning);warning.Visible=Requests().Any(r=>r.Action=="programming");Controls.Add(status);
        batches.Start(rows.Count,Append);
    }
    internal IEnumerable<Starter> Inventory()
    {
        foreach(var file in package.Files.Where(f=>f.Path.StartsWith(Prefix,StringComparison.Ordinal)&&f.Path.EndsWith("/channel.json",StringComparison.Ordinal))){
            using var input=File.OpenRead(Blob(file));
            using var doc=JsonDocument.Parse(input);
            var p=doc.RootElement;
            if(!p.TryGetProperty("ChannelVin",out var prop)||!Guid.TryParse(prop.GetString(),out var vin))continue;
            var version=p.GetProperty("ChannelVersion").GetInt32();var name=p.GetProperty("Name").GetString();
            var folder=file.Path[..^"/channel.json".Length];
            var description=p.TryGetProperty("Description",out var d)?d.GetString():"";
            string? asset=null;
            if(p.TryGetProperty("Branding",out var branding) && branding.TryGetProperty("DefaultAsset",out var primary))
                asset=primary.GetString();
            if(asset==null && p.TryGetProperty("LogoAsset",out var logo))asset=logo.GetString();
            var image=asset==null?null:package.Files.FirstOrDefault(f=>f.Path==folder+"/Images/"+asset);
            yield return new Starter(folder,vin,name ?? throw new IOException("Missing channel name."),version,description??"",image==null?null:Blob(image));
        }
    }
    string Blob(PayloadFile f)
    {
        var blob=Child(source,"Payload/"+f.Sha256);
        if(!string.Equals(Hash(blob),f.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Damaged channel package. Extract the download again.");
        return blob;
    }
    public Request[] Requests()=>rows.Where(r=>r.Current.Action is not ("none" or "skip"))
        .Select(r=>new Request(r.Starter.Folder,r.Current.Action,r.Current.Target))
        .Concat(general?.Checked==true ? new Request[]{new(Prefix+General,"general-filler",null)} : []).ToArray();
    public async Task Apply(Installation host,Request[] requests,Action<string> report,CancellationToken token)
    {
        if(requests.Length==0)return;
        var server=Path.Combine(host.Components["Server"],"Y2Kable TV Service.exe");
        if(!File.Exists(server)||Number(AppVersion(server))<new Version(0,3,34,0))
            throw new IOException("Select the Host component to install channel update support first.");
        if(requests.Any(r=>r.Action=="general-filler") && Number(AppVersion(server))<new Version(0,3,38,0))
            throw new IOException("Update the Host component to install General Filler.");
        foreach(var request in requests.OrderBy(r=>r.Action!="general-filler").ThenBy(r=>Path.GetFileName(r.Folder) is "Atlas" or "Y2K Kids" or "Cartoon Clubhouse Max")){
            token.ThrowIfCancellationRequested();
            report("Applying "+Path.GetFileName(request.Folder)+"…");
            var temp=Directory.CreateTempSubdirectory("Y2Kable-channel-").FullName;
            try{
                foreach(var f in package.Files.Where(f=>f.Path.StartsWith(request.Folder+"/",StringComparison.Ordinal))){
                    var dest=Child(temp,f.Path[(request.Folder.Length+1)..]);Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(Blob(f),dest);
                }
                var start=new ProcessStartInfo(server){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,WorkingDirectory=host.Root};
                foreach(var arg in new[]{"--apply-channel-package",temp,request.Action})start.ArgumentList.Add(arg);
                if(request.Target!=null)start.ArgumentList.Add(request.Target);
                using var process=Process.Start(start)??throw new IOException("Could not open the Host channel updater.");
                var error=process.StandardError.ReadToEndAsync();await process.WaitForExitAsync();
                if(process.ExitCode!=0)throw new IOException("Channel update stopped. "+(await error).Trim());
            }finally{Directory.Delete(temp,true);}
        }
    }
}
