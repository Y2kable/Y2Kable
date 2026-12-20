using Y2Kable.Uninstall;
using Y2Kable.Core;

namespace Y2KableSetupPreview3;

internal sealed partial class SetupWindow : Form
{
    readonly Color panelColor=Color.FromArgb(52,58,64);
    readonly FlowLayoutPanel chapters=new(){Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new(10,15,10,10),BackColor=Color.FromArgb(30,37,43)};
    readonly Panel scroll=new(){AutoScroll=true,Dock=DockStyle.Fill};
    readonly TableLayoutPanel page=new(){Dock=DockStyle.Top,AutoSize=true,ColumnCount=1,Padding=new(34)};
    readonly Label stepLabel=new(){AutoSize=true,Anchor=AnchorStyles.Left};
    readonly Y2Button next=new(){Primary=true},back=new(),exit=new();
    readonly List<(string Id,string Name)> steps=[];
    readonly HashSet<string> selectedChannels=new(StringComparer.OrdinalIgnoreCase);
    string current="welcome",location="",pcName=Environment.MachineName,playback="Local media files",parentMedia="";
    bool shortcut=true,running,complete;
    Label? status;
    ProgressBar? progress;
    Button? runButton,cancelRun;
    CancellationTokenSource? operation;
    bool CoreSelected=>selected.Contains("Host");
    bool Available(string id)=>CoreSelected || id is "welcome" or "location" or "review" or "install" or "finish";

    void InitializeWizard()
    {
        SetupLayout.Begin(this);
        Font=Type(11);BackColor=Color.FromArgb(37,42,47);ForeColor=Color.White;
        AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new Size(1120,748);MinimumSize=new(500,340);LowResolutionForms.Attach(this);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty};
        root.ColumnStyles.Add(new(SizeType.Percent,100));
        root.RowStyles.Add(new(SizeType.Absolute,84));root.RowStyles.Add(new(SizeType.Percent,100));root.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(root);
        root.Controls.Add(new WizardHeader{Dock=DockStyle.Fill,Height=84,Margin=Padding.Empty},0,0);
        var body=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        body.ColumnStyles.Add(new(SizeType.Absolute,210));body.ColumnStyles.Add(new(SizeType.Percent,100));
        root.Controls.Add(body,0,1);body.Controls.Add(chapters,0,0);chapters.Margin=scroll.Margin=Padding.Empty;body.Controls.Add(scroll,1,0);
        scroll.Controls.Add(page);page.ColumnStyles.Add(new(SizeType.Percent,100));
        var footer=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=4,Padding=new(17,9,17,9),BackColor=Color.FromArgb(48,55,60),Margin=Padding.Empty};
        footer.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<3;i++)footer.ColumnStyles.Add(new(SizeType.AutoSize));
        root.Controls.Add(footer,0,2);footer.Controls.Add(stepLabel,0,0);
        stepLabel.Font=Type(9.75f);stepLabel.ForeColor=Soft;
        foreach(var button in new[]{exit,back,next}){button.AutoSize=true;button.Font=Type(9.75f,true);button.AutoSizeMode=AutoSizeMode.GrowAndShrink;footer.Controls.Add(button);}
        exit.Click+=(_,_)=>Close();back.Click+=(_,_)=>Navigate(-1);
        next.Click+=(_,_)=>{if(complete)Close();else if(current=="review"){ShowPage("install");if(current=="install")StartSetup();}else Navigate(1);};
        FormClosing+=(_,e)=>{if(running){e.Cancel=true;CancelSetup();}};
        body.SizeChanged+=(_,_)=>{
            int rail=Math.Min(Px(210),(int)(body.ClientSize.Width*.29f));
            if(body.ColumnStyles[0].Width!=rail)body.ColumnStyles[0].Width=rail;
            int header=Px(ClientSize.Height<Px(520)?54:ClientSize.Width<Px(790)?64:84);
            if(root.RowStyles[0].Height!=header)root.RowStyles[0].Height=header;
        };
        chapters.SizeChanged+=(_,_)=>{chapters.SuspendLayout();
            foreach(Control item in chapters.Controls){
                item.Width=ChapterWidth;
                item.Height=Px(chapters.ClientSize.Height<Px(392)?36:45);
            }
            chapters.ResumeLayout();};
        scroll.SizeChanged+=(_,_)=>ResizeText();
        BuildSteps();ShowPage("welcome");
        ResumeLayout(true);
        Load+=(_,_)=>SetupLayout.Fit(this);
        DpiChanged+=(_,_)=>BeginInvoke(()=>{if(!IsDisposed){SetupLayout.Fit(this);ResizeText();}});
    }
    int ChapterWidth=>Math.Max(85,chapters.ClientSize.Width-chapters.Padding.Horizontal);
    void Chapters()
    {
        chapters.SuspendLayout();
        try{
            for(int i=0;i<steps.Count;i++){
                var item=steps[i];
                if(i==chapters.Controls.Count){
                    var button=new StepButton{Text=item.Name,AccessibleName=item.Name,Tag=item.Id,Glyph=Glyphs[i],
                        Width=ChapterWidth,Height=Px(45)};
                    button.Click+=(_,_)=>ShowPage(item.Id);
                    chapters.Controls.Add(button);
                }
                var b=(StepButton)chapters.Controls[i];
                b.Active=item.Id==current || current=="install" && item.Id=="review";
                b.Done=visited.Contains(item.Id)&&!b.Active;
                b.Enabled=!running && installed==null && Available(item.Id) && item.Id!="finish";
                b.Invalidate();
            }
        }finally{chapters.ResumeLayout(true);}
    }
    void Navigation()
    {
        var list=steps.Where(x=>Available(x.Id)).ToList();
        stepLabel.Text=$"Step {list.FindIndex(x=>x.Id==(current=="install"?"review":current))+1} of {list.Count}";
        back.Text="Back";back.Enabled=current!="welcome"&&!running&&installed==null;back.Visible=!complete;
        exit.Text=running?"Cancel setup":"Cancel";exit.Visible=!complete;
        next.Text=complete?"Finish":current=="welcome"?"Get started":current=="review"?"Install":current=="tour"?"Continue":"Next";
        next.Enabled=!running&&current!="install";
    }
    void Navigate(int direction){
        var list=steps.Where(x=>Available(x.Id)).ToList();
        int at=list.FindIndex(x=>x.Id==(current=="install"?"review":current))+direction;
        if(at>=0&&at<list.Count)ShowPage(list[at].Id);
    }
    void Add(Control c){
        c.Dock=DockStyle.Top;c.Margin=new Padding(0,0,0,Px(9));
        page.RowStyles.Add(new(SizeType.AutoSize));page.Controls.Add(c,0,page.RowCount++);
    }
    Label Line(string text,float size=10,bool bold=false){
        var label=new Label{Text=text,UseMnemonic=false,AutoSize=true,Font=Type(size,bold)};
        Add(label);return label;
    }
    void Note(string text)=>Line(text).ForeColor=Color.FromArgb(210,220,228);
    Button ActionButton(string text,Action action){
        var button=new Y2Button{Text=text,AutoSize=true};button.Click+=(_,_)=>action();Add(button);
        button.Dock=DockStyle.None;button.Anchor=AnchorStyles.Left;return button;
    }
    void ResizeText(){
        if(scroll.ClientSize.Width<100)return;
        var inset=new Padding(Px(scroll.ClientSize.Width<Px(660)?16:34));if(page.Padding!=inset)page.Padding=inset;
        int width=Math.Max(100,scroll.ClientSize.Width-page.Padding.Horizontal);
        page.SuspendLayout();
        try{
        page.MaximumSize=new Size(Math.Max(1,scroll.ClientSize.Width),0);
        foreach(Control c in page.Controls)
            if(c is Y2Kable.Installer.StarterChannelRow row)row.Fit(width);
            else if(c is Label or RadioButton or CheckBox)c.MaximumSize=new Size(width,0);
        }finally{page.ResumeLayout(true);}
    }
    void PickMedia(bool create){
        var dir=environment.Folder(this,create?"Create a media folder inside":"Choose media library folder",parentMedia);
        if(dir==null)return;
        try{
            if(create){using var prompt=SetupPrompt.NameFolder(out var name);if(prompt.ShowDialog(this)!=DialogResult.OK)return;dir=ParentMediaFolderStore.Create(dir,name.Text);}
            var check=ParentMediaFolderStore.Check(dir);if(check.Error!=null)throw new IOException(check.Error);
            parentMedia=dir;ShowPage("media");
        }catch(Exception ex){MessageBox.Show(this,ex.Message,"Media library folder");}
    }
}
