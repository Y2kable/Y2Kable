using Y2Kable.Installer;
using System.Drawing.Drawing2D;
using Y2Kable.Uninstall;

namespace Y2KableSetupPreview3;

// First-time Host setup only. The updater and other roles use separate layouts.
internal sealed partial class SetupWindow
{
    static readonly Color Gold=Color.FromArgb(247,227,155), Ink=Color.FromArgb(32,38,43),
        Soft=Color.FromArgb(207,215,222), Blue=Color.FromArgb(23,59,104), ActiveBlue=Color.FromArgb(79,134,190);
    static readonly string IconFace=FontFamily.Families.Any(f=>f.Name=="Segoe Fluent Icons")?"Segoe Fluent Icons":"Segoe MDL2 Assets";
    static readonly string[] Glyphs=["\uE80F","\uE896","\uE7F4","\uE8B7","\uE8FD","\uE7C4","\uE9D5","\uE73E"];
    readonly HashSet<string> visited=[];
    int Px(int v)=>LogicalToDeviceUnits(v);
    static Font Type(float pts,bool bold=false)=>new("Arial",pts,bold?FontStyle.Bold:FontStyle.Regular);

    sealed class WizardHeader:Control
    {
        readonly Image logo;
        internal WizardHeader(){
            using var stream=typeof(WizardHeader).Assembly.GetManifestResourceStream("Y2Kable.Installer.Brand.png")!;
            using var image=new Bitmap(stream);
            logo=image.Clone(new Rectangle(365,244,2269,1123),image.PixelFormat);
            DoubleBuffered=true;AccessibleName="Y2Kable Host Setup";
        }
        protected override void OnPaint(PaintEventArgs e){
            if(Width<1||Height<1)return;
            var g=e.Graphics;
            using var fill=new LinearGradientBrush(ClientRectangle,Color.FromArgb(163,168,171),Color.FromArgb(102,110,116),90f);
            g.FillRectangle(fill,ClientRectangle);
            int P(int v)=>LogicalToDeviceUnits(v);
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            int h=Math.Min(P(68),Height-P(10));
            g.DrawImage(logo,new Rectangle(P(94)-h,(Height-h)/2,h*2,h));
            g.DrawLine(Pens.DimGray,P(182),Height/2-P(14),P(182),Height/2+P(14));
            using var font=Type(16.5f,true);
            TextRenderer.DrawText(g,"HOST SETUP",font,new Rectangle(P(201),0,Math.Max(1,Width-P(201)),Height),Color.White,TextFormatFlags.VerticalCenter);
        }
        protected override void Dispose(bool disposing){if(disposing)logo.Dispose();base.Dispose(disposing);}
    }

    sealed class StepButton : Button
    {
        internal string Glyph="";
        internal bool Active,Done;
        bool hover;
        public StepButton(){
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
            Cursor=Cursors.Hand;UseMnemonic=false;Margin=Padding.Empty;
            DoubleBuffered=true;Font=Type(10.5f,true);
        }
        protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
        protected override void OnMouseLeave(EventArgs e){hover=false;Invalidate();base.OnMouseLeave(e);}
        protected override void OnPaint(PaintEventArgs e){
            int P(int v)=>LogicalToDeviceUnits(v);
            var g=e.Graphics;
            g.Clear(Active?ActiveBlue:!Enabled?Color.FromArgb(35,47,55):hover?Color.FromArgb(38,81,125):Blue);
            using var border=new Pen(Color.FromArgb(82,104,124));
            g.DrawRectangle(border,0,0,Width-1,Height);
            g.DrawLine(border,0,Height-1,Width,Height-1);
            if(Active){using var brush=new SolidBrush(Color.FromArgb(185,221,255));g.FillRectangle(brush,0,0,P(4),Height);}
            const TextFormatFlags flags=TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
            Color text=Enabled||Active?Color.White:Color.FromArgb(147,156,163);
            bool wide=Width>=P(173);
            bool icons=Width>=P(136);
            using var icon=new Font(IconFace,14);
            if(icons)TextRenderer.DrawText(g,Glyph,icon,new Rectangle(P(wide?13:6),0,P(21),Height),text,flags);
            int start=P(wide?45:icons?31:5);
            using var compact=Type(9.5f,true);
            TextRenderer.DrawText(g,Text,wide?Font:compact,new Rectangle(start,0,Math.Max(1,Width-start-P(wide?24:3)),Height),
                text,flags|TextFormatFlags.WordBreak);
            if(Done&&wide)TextRenderer.DrawText(g,"\uE73E",icon,new Rectangle(Width-P(23),0,P(20),Height),
                Color.FromArgb(194,223,207),flags);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-4,-4));
        }
    }

    // Each panel measures against its available width so descriptions wrap on small displays.
    sealed class Section : TableLayoutPanel
    {
        internal bool Hero;
        internal bool Flat;
        internal Section(int inset,Color background){
            DoubleBuffered=true;AutoSize=true;AutoSizeMode=AutoSizeMode.GrowAndShrink;
            ColumnCount=1;ColumnStyles.Add(new(SizeType.Percent,100));Padding=new(inset);
            BackColor=background;Margin=Padding.Empty;Dock=DockStyle.Top;
        }
        internal void Put(Control c,int gap=0,bool compact=false){
            c.Margin=new(0,RowCount==0?0:LogicalToDeviceUnits(gap),0,0);
            if(compact)c.Anchor=AnchorStyles.Left;else c.Dock=DockStyle.Top;
            RowStyles.Add(new(SizeType.AutoSize));Controls.Add(c,0,RowCount++);
        }
        protected override void OnPaintBackground(PaintEventArgs e){
            if(Width<4||Height<4)return;
            if(Flat){e.Graphics.Clear(BackColor);return;}
            var g=e.Graphics;g.Clear(Parent?.BackColor??BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
            using var r=Y2Appearance.Round(new Rectangle(0,0,Width-1,Height-1),LogicalToDeviceUnits(9));
            using Brush brush=Hero?new LinearGradientBrush(ClientRectangle,Color.FromArgb(52,60,67),Color.FromArgb(33,42,49),28f):new SolidBrush(BackColor);
            using var border=new Pen(Color.FromArgb(85,96,106));
            g.FillPath(brush,r);g.DrawPath(border,r);
        }
    }
    static Label Caption(string text,float size=11,bool bold=false,Color? color=null)=>new(){
        Text=text,AutoSize=true,UseMnemonic=false,Font=Type(size,bold),BackColor=Color.Transparent,
        ForeColor=color??Color.White,Margin=Padding.Empty};
    static Y2Button Command(string text,Action action,bool primary=false){
        var b=new Y2Button{Text=text,Primary=primary,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Font=Type(9.75f,true)};
        b.Click+=(_,_)=>action();return b;
    }
    static CheckBox Option(string text,bool value,Action<bool> change){
        var box=new CheckBox{Text=text,AutoSize=true,UseMnemonic=false,Checked=value,Font=Type(10.5f,true)};
        box.CheckedChanged+=(_,_)=>change(box.Checked);return box;
    }
    TableLayoutPanel Row(params float[] columns){
        var row=new TableLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=columns.Length,
            RowCount=1,Dock=DockStyle.Top,Margin=Padding.Empty,BackColor=Color.Transparent};
        foreach(var size in columns)row.ColumnStyles.Add(size==0?new(SizeType.AutoSize):size<0?new(SizeType.Absolute,Px((int)-size)):new(SizeType.Percent,size));
        row.RowStyles.Add(new(SizeType.AutoSize));return row;
    }
    void Intro(string text){
        var label=Caption(text,11,false,Soft);Add(label);label.Margin=new(0,0,0,Px(22));
    }
    void Welcome(){
        var hero=new Section(Px(31),Color.FromArgb(42,51,58)){Hero=true};
        var heading=Caption("Set up your Host",20,true,Gold);
        var body=Caption("This PC holds your lineup and sends it to the Y2Kable players in your home.",11,false,Color.FromArgb(226,231,235));
        heading.TextAlign=body.TextAlign=ContentAlignment.MiddleCenter;
        hero.Put(heading);hero.Put(body,13);Add(hero);hero.Margin=new(0,Px(2),0,Px(18));
        foreach(var (index,text) in new[]{(1,"Choose your apps and installation folders."),
            (4,"Set up playback, your media library and starter channels."),(5,"Try Admin Tools and review your choices.")}){
            var row=Row(-37,100);row.Padding=new(0,Px(10),0,Px(10));
            var glyph=Caption(Glyphs[index],14,false,Color.FromArgb(158,194,233));
            glyph.Font=new Font(IconFace,14);glyph.Anchor=AnchorStyles.Left;
            var label=Caption(text,11,false,Color.FromArgb(220,227,232));label.Anchor=AnchorStyles.Left|AnchorStyles.Right;
            row.Controls.Add(glyph,0,0);row.Controls.Add(label,1,0);
            if(index!=5)row.Paint+=Divider;
            Add(row);row.Margin=Padding.Empty;
        }
    }
    static void Divider(object? sender,PaintEventArgs e){
        var c=(Control)sender!;using var line=new Pen(Color.FromArgb(73,83,91));
        e.Graphics.DrawLine(line,0,c.Height-1,c.Width,c.Height-1);
    }
    TextBox Field(string name,string value,Action<string> change){
        var box=new TextBox{Text=value,AccessibleName=name,BackColor=Ink,ForeColor=Color.White,BorderStyle=BorderStyle.FixedSingle,
            Font=Type(11),Anchor=AnchorStyles.Left|AnchorStyles.Right,Margin=new(0,Px(5),Px(6),Px(5))};
        box.TextChanged+=(_,_)=>change(box.Text);return box;
    }
    TableLayoutPanel FolderRow(TextBox box,Action browse,string text="Browse…"){
        var row=Row(100,0);row.BackColor=panelColor;
        var button=Command(text,browse);button.Margin=Padding.Empty;
        row.Controls.Add(box,0,0);row.Controls.Add(button,1,0);return row;
    }
    void InstallationPage(){
        Intro("Choose the apps you want on this PC. You can edit any folder before continuing.");
        var card=new Section(1,panelColor){Flat=true};
        var title=Caption("Applications and destinations",10,true,Gold);title.BackColor=Ink;title.Padding=new(Px(13),Px(10),0,Px(10));card.Put(title);
        var linked=new Dictionary<string,TextBox>();
        bool following=false;
        foreach(var name in new[]{"Host","Settings","Station","Sender"}){
            var label=AppName(name);
            var block=new Section(Px(11),name is "Host" or "Station"?panelColor:Color.FromArgb(48,55,60));
            block.Flat=true;block.Paint+=Divider;card.Put(block);
            if(name=="Station"){
                block.Put(Caption(label,11,true));
                var mode=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Station setup",BackColor=Ink,ForeColor=Color.White,FlatStyle=FlatStyle.Flat};
                mode.Items.AddRange(["Skip Station","Install the included Station","Use an existing Station"]);
                mode.SelectedIndex=existingStation!=null?2:selected.Contains(name)?1:0;
                mode.SelectedIndexChanged+=(_,_)=>{
                    if(mode.SelectedIndex==2){
                        var chosen=environment.Folder(this,"Choose the folder containing Y2Kstation.exe",existingStation==null?Destination(name):Path.GetDirectoryName(existingStation)!);
                        if(chosen!=null && File.Exists(Path.Combine(chosen,"Y2Kstation.exe"))){existingStation=Path.Combine(chosen,"Y2Kstation.exe");selected.Remove(name);}
                        else if(chosen!=null)MessageBox.Show(this,"Choose the folder containing Y2Kstation.exe.");
                    }else{existingStation=null;if(mode.SelectedIndex==1)selected.Add(name);else selected.Remove(name);}
                    ShowPage(current);
                };
                block.Put(mode,8);
                if(existingStation!=null){block.Put(Caption("Linked Station: "+existingStation,10),6);continue;}
                if(!selected.Contains(name))continue;
            }else block.Put(Option(label,selected.Contains(name),v=>{
                if(v)selected.Add(name);else selected.Remove(name);
                if(name=="Host"){Chapters();Navigation();}
            }));
            bool host=name=="Host";
            var box=Field(host?"Installation folder":label+" location",host?location:Destination(name),v=>{
                if(following)return;
                if(!host){customPaths[name]=v;return;}
                location=v;
                if(!Path.IsPathFullyQualified(v))return;
                following=true;
                try{foreach(var (key,field) in linked)if(!customPaths.ContainsKey(key))field.Text=Path.Combine(v,"Programs",key);}
                finally{following=false;}
            });
            if(!host)linked.Add(name,box);
            var path=FolderRow(box,()=>Browse(host?"an installation folder":label,box.Text,v=>box.Text=v));
            path.BackColor=block.BackColor;path.Padding=new(Px(24),0,0,0);block.Put(path,6);
        }
        Add(card);
        Add(Option("Create desktop shortcuts",shortcut,v=>shortcut=v));
        if(allowCleanup)Add(Option("Remove disposable extracted setup files after success",cleanup,v=>cleanup=v));
    }
    static string AppName(string key)=>key switch{"Host"=>"Y2Kable Host","Sender"=>"Stream Sender",_=>"Y2K "+key};

    void PlayerPage(){
        Intro("Name this PC for PC Controls. Each PC has its own playback setting.");
        var pc=new Section(Px(17),panelColor);pc.Put(Caption("PC name",10,true));pc.Put(Field("PC name",pcName,v=>pcName=v),6);Add(pc);
        var modes=new Section(Px(18),panelColor);modes.Put(Caption("How do you want to watch TV on this Host PC?",13,true,Gold));
        foreach(var (mode,description) in new[]{
            ("Local media files","Recommended for watching on the Host. Opens your local media files directly."),
            ("Direct Play","Streams your media in its original format when supported."),
            ("FFmpeg","The Host converts the video as it streams. This uses more processing power.")}){
            var radio=new RadioButton{Text=mode,Checked=playback==mode,Font=Type(11,true),AutoSize=true};
            radio.CheckedChanged+=(_,_)=>{if(radio.Checked)playback=mode;};
            modes.Put(radio,14);
            var hint=Caption(description,10,false,Soft);hint.Padding=new(Px(22),0,0,Px(11));
            if(mode!="FFmpeg")hint.Paint+=Divider;
            hint.Click+=(_,_)=>radio.Checked=true;
            modes.Put(hint,4);
        }
        Add(modes);
    }
    void MediaPage(){
        Intro("Choose a folder now or set one later in Admin Tools.");
        var card=new Section(Px(18),panelColor);
        card.Put(Caption("Parent media folder (optional)",13,true,Gold));
        card.Put(Caption("Choose where Y2Kable starts browsing when you add a program. Check Library can also find shows and movies here that you haven’t added yet.",10,false,Soft),6);
        var path=Field("Parent media folder",parentMedia,_=>{});path.ReadOnly=true;
        card.Put(FolderRow(path,()=>PickMedia(false),"Select Existing Folder"),14);
        var tools=new FlowLayoutPanel{AutoSize=true};
        tools.Controls.Add(Command("Create New Folder",()=>PickMedia(true)));
        tools.Controls.Add(EditLink("Clear folder",()=>{parentMedia="";ShowPage("media");}));
        card.Put(tools,6);Add(card);
    }
    LinkLabel EditLink(string label,Action action){
        var link=new LinkLabel{Text=label,AutoSize=true,LinkColor=Color.FromArgb(201,227,255),ActiveLinkColor=Gold,
            Font=Type(10),Anchor=AnchorStyles.Left,Margin=new(Px(8),Px(9),0,Px(9))};
        link.LinkClicked+=(_,_)=>action();return link;
    }
    void ReviewPage(){
        Intro("Check your choices. Select Install when you’re ready.");
        var card=new Section(Px(17),panelColor);
        void Choice(string label,string value,string id){
            var row=Row(21,79,0);row.Padding=new(0,Px(4),0,Px(4));row.Paint+=Divider;
            var key=Caption(label,10,true,Soft);key.Anchor=AnchorStyles.Left;
            var data=Caption(value);data.Anchor=AnchorStyles.Left|AnchorStyles.Right;
            row.Controls.Add(key,0,0);row.Controls.Add(data,1,0);row.Controls.Add(EditLink("Edit",()=>ShowPage(id)),2,0);card.Put(row);
        }
        foreach(var name in new[]{"Host","Settings","Station","Sender"}){
            if(name=="Station"&&existingStation!=null)Choice("Y2K Station","Use existing · "+existingStation,"location");
            else if(selected.Contains(name))Choice(AppName(name),name=="Host"?location:Destination(name),"location");
        }
        Choice("Shortcuts",shortcut?"Desktop shortcuts enabled":"Installation folder only","location");
        if(allowCleanup)Choice("Setup files",cleanup?"Remove extracted files after success":"Keep extracted files","location");
        if(CoreSelected){
            Choice("Host & player",pcName+" · "+playback,"player");
            Choice("Media library",parentMedia.Length==0?"Choose later":parentMedia,"media");
            var names=inventory.Where(x=>selectedChannels.Contains(x.Folder)).Select(x=>x.Name).ToArray();
            Choice("Channels",names.Length==0?"None selected":string.Join(", ",names),"channels");
            if(channels.HasGeneral)Choice("General Filler",selectedChannels.Contains(ChannelSelections.GeneralFolder)?"Selected":"Not selected","channels");
        }
        Add(card);
    }
    void FinishPage(){
        var card=new Section(Px(20),panelColor);
        var tick=Caption("\uE73E",24,false,Color.FromArgb(157,219,165));tick.Font=new Font(IconFace,24);
        card.Put(tick);card.Put(Caption("You're all set.",18,true,Gold),10);
        card.Put(Caption(string.Join(" · ",selected.Select(AppName)),12,true),10);
        var actions=new FlowLayoutPanel{AutoSize=true};
        if(CoreSelected){
            card.Put(Caption("Open Admin Tools to manage your channels or open the Host to watch TV.",11,false,Soft),12);
            foreach(var app in new[]{"Admin","Host"}){
                var label=app=="Admin"?"Admin Tools":"Y2Kable Host";
                actions.Controls.Add(Command("Open "+label,()=>Open(Path.Combine(location,"Shortcuts","Y2Kable "+(app=="Admin"?"Admin Tools":"Host")+".lnk")),app=="Admin"));
            }
        }
        actions.Controls.Add(Command("Open shortcuts folder",()=>Open(Path.Combine(location,"Shortcuts"))));
        card.Put(actions,14);Add(card);
    }
}
