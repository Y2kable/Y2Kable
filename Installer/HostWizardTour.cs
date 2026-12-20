using Y2Kable.Uninstall;

namespace Y2KableSetupPreview3;

internal sealed partial class SetupWindow
{
    const string SampleShow="Signal Patrol";
    readonly string[] episodeNames=["First Contact","Return Signal"];
    bool[] enabledEpisodes=[true,true],draftEpisodes=[true,true];
    bool programSaved,editingProgram,folderLoaded,editingChannel,assigned,foundShow;
    int tourTab;

    Section tourBody=null!;
    void RenderTour()
    {
        Intro("Try adding a show to a sample channel, or continue to Review at any time.");
        var card=new Section(1,panelColor){Flat=true};
        var tabs=Row(1,1,1);
        foreach(var (caption,index) in new[]{("Programs",0),("Channels",1),("Detailed Guide",2)}){
            var b=new Button{Text=caption,BackColor=tourTab==index?ActiveBlue:Blue,ForeColor=Color.White,
                Font=Type(10,true),Dock=DockStyle.Fill,FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,
                Margin=Padding.Empty,Height=Px(37)};
            b.FlatAppearance.BorderColor=Color.FromArgb(80,99,116);
            b.Click+=(_,_)=>{tourTab=index;ShowPage("tour");};tabs.Controls.Add(b,index,0);
        }
        card.Put(tabs);
        tourBody=new Section(Px(14),panelColor){Flat=true};
        if(tourTab==0)TourPrograms();else if(tourTab==1)TourChannels();else TourGuide();
        card.Put(tourBody);Add(card);
    }
    void Hint(string text)=>tourBody.Put(Caption(text,11,false,Gold),14);
    void SampleTable(string[] headings,params string[][] rows)
    {
        var table=Row(headings.Length==4?[29,24,30,17]:[12,33,55]);
        table.CellBorderStyle=TableLayoutPanelCellBorderStyle.Single;
        table.RowCount=rows.Length+1;
        for(int r=0;r<=rows.Length;r++){
            if(r>0)table.RowStyles.Add(new(SizeType.AutoSize));
            for(int c=0;c<headings.Length;c++){
                string value=r==0?headings[c].ToUpperInvariant():rows[r-1][c];
                var cell=Caption(value,r==0?8.5f:10,r==0,r==0?Soft:value=="Ready"?Color.FromArgb(157,219,165):Color.White);
                cell.Dock=DockStyle.Fill;cell.Padding=new(Px(7));
                cell.BackColor=r==0?Ink:r%2==1?panelColor:Color.FromArgb(48,55,60);
                table.Controls.Add(cell,c,r);
            }
        }
        tourBody.Put(table,10);
    }
    void TourPrograms()
    {
        tourBody.Put(Caption("Program Manager",13,true));
        tourBody.Put(Caption("Media library",10,false,Soft),6);
        if(editingProgram){
            var editor=new Section(Px(12),Color.FromArgb(41,47,53));
            editor.Put(Caption(programSaved?"Edit Signal Patrol":"Add a Program",12,true));
            editor.Put(Command("Select Folder",()=>{folderLoaded=true;ShowPage("tour");}),8,true);
            var save=Command(programSaved?"Save Changes":"Add Program",()=>{
                enabledEpisodes=[..draftEpisodes];programSaved=true;editingProgram=false;foundShow=false;ShowPage("tour");
            },true);
            void CanSave()=>save.Enabled=folderLoaded&&draftEpisodes.Any(v=>v);
            if(folderLoaded){
                editor.Put(Caption(@"Sample library\Signal Patrol  ·  TV Series",10,true,Gold),10);
                for(int i=0;i<episodeNames.Length;i++){
                    int index=i;
                    editor.Put(Option($"S01 E0{i+1}   {episodeNames[i]}",draftEpisodes[i],
                        v=>{draftEpisodes[index]=v;CanSave();}),8);
                }
            }
            var tools=new FlowLayoutPanel{AutoSize=true};
            tools.Controls.Add(Command("Cancel",()=>{editingProgram=false;ShowPage("tour");}));
            CanSave();tools.Controls.Add(save);editor.Put(tools,10);tourBody.Put(editor,10);
            Hint(folderLoaded?"Choose the episodes to include, then save the sample program.":"Select Folder to try the sample library. Your files stay untouched.");
            return;
        }
        tourBody.Put(Command(programSaved?"Edit Signal Patrol":"Add a Program",()=>{
            draftEpisodes=[..enabledEpisodes];editingProgram=true;folderLoaded=programSaved;ShowPage("tour");
        },true),10,true);
        var rows=new List<string[]>{new[]{"Harbor Desk","TV Series","2","Ready"}};
        if(programSaved)rows.Add([SampleShow,"TV Series",enabledEpisodes.Count(v=>v).ToString(),"Ready"]);
        SampleTable(["Program","Type","Files included","Status"],rows.ToArray());
        Hint(assigned?"Open Detailed Guide to see Signal Patrol on Beacon TV.":programSaved?"Open Channels to put Signal Patrol on Beacon TV.":"Add Signal Patrol from the sample folder and review its episodes.");
    }
    void TourChannels()
    {
        tourBody.Put(Caption("Channel Manager",13,true));
        tourBody.Put(Caption("Linear television",10,false,Soft),6);
        SampleTable(["No.","Channel","Programs"],["41","Beacon TV",assigned?"Harbor Desk, Signal Patrol":"Harbor Desk"],
            ["42","Kite Club","Cloud Runners"],["43","Grandstand","Movies and sports"]);
        tourBody.Put(Command("Edit programs on Beacon TV",()=>{editingChannel=!editingChannel;ShowPage("tour");},true),10,true);
        if(editingChannel){
            var editor=new Section(Px(10),Color.FromArgb(41,47,53));
            editor.Put(Caption("Beacon TV · Edit Programs",12,true));
            editor.Put(Caption(assigned?"Harbor Desk · Signal Patrol":"Harbor Desk",10,false,Soft),6);
            if(!programSaved)editor.Put(Command("Open Program Manager",()=>{tourTab=0;ShowPage("tour");}),8,true);
            else if(!assigned)editor.Put(Command("Add Signal Patrol",()=>{assigned=true;editingChannel=false;ShowPage("tour");},true),8,true);
            tourBody.Put(editor,8);
        }
        Hint(assigned?"Open Detailed Guide and find the show you added.":programSaved?"Add your saved series to channel 41.":"Add Signal Patrol in Programs to make it available here.");
    }
    sealed class GuideButton : Button
    {
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            g.Clear(ClientRectangle.Contains(PointToClient(MousePosition))?ControlPaint.Light(BackColor,.15f):BackColor);
            g.DrawRectangle(Pens.Gray,0,0,Width-1,Height-1);
            var bounds=Rectangle.Inflate(ClientRectangle,-4,0);
            TextRenderer.DrawText(g,Text,Font,bounds,ForeColor,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|
                TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-3,-3));
        }
    }
    sealed record TourTile(int Start,int End,string Title,string Kind,string Detail);
    static readonly Dictionary<string,Color> TileColors=new(){
        ["Series"]=Color.FromArgb(23,59,104),["Kids"]=Color.FromArgb(79,134,190),["Movie"]=Color.FromArgb(115,80,149),
        ["Sports"]=Color.FromArgb(47,123,45),["Filler"]=Color.FromArgb(137,105,24),["Bumper"]=Color.FromArgb(96,102,108)};
    static string TourTime(int minutes)=>new DateTime(2000,1,1,20,0,0).AddMinutes(minutes).ToString("h:mm tt");
    void TourGuide()
    {
        tourBody.Put(Caption("Detailed Guide",13,true));tourBody.Put(Caption("Read-only schedule. Click a tile for details.",10,false,Soft),6);
        var legend=new FlowLayoutPanel{AutoSize=true};
        foreach(var (kind,color) in TileColors){
            legend.Controls.Add(new Panel{Size=new(Px(12),Px(12)),BackColor=color,Margin=new(Px(4),Px(3),Px(3),0)});
            legend.Controls.Add(Caption(kind,9.5f));
        }
        tourBody.Put(legend,8);
        var viewer=new Panel{AutoScroll=true,Height=208*DeviceDpi/96};
        var table=new TableLayoutPanel{Location=Point.Empty,ColumnCount=2,RowCount=4,Width=760*DeviceDpi/96,Height=188*DeviceDpi/96,Margin=Padding.Empty};
        table.RowStyles.Add(new(SizeType.Percent,16));
        for(int row=1;row<table.RowCount;row++)table.RowStyles.Add(new(SizeType.Percent,28));
        table.ColumnStyles.Add(new(SizeType.Absolute,110*DeviceDpi/96));table.ColumnStyles.Add(new(SizeType.Percent,100));
        var ruler=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,Margin=Padding.Empty};
        for(int i=0;i<4;i++){ruler.ColumnStyles.Add(new(SizeType.Percent,25));ruler.Controls.Add(new Label{Text=TourTime(i*15),AutoSize=true},i,0);}
        table.Controls.Add(ruler,1,0);
        void Channel(int row,string name,params TourTile[] tiles){
            table.Controls.Add(new Label{Text=name,Font=Type(9.5f,true),Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft},0,row);
            var track=new TableLayoutPanel{ColumnCount=tiles.Length,RowCount=1,Dock=DockStyle.Fill,Margin=Padding.Empty};
            table.Controls.Add(track,1,row);
            foreach(var tile in tiles){
                track.ColumnStyles.Add(new(SizeType.Percent,Math.Min(60,tile.End)-Math.Max(0,tile.Start)));
                var button=new GuideButton{Text=tile.Title,Cursor=Cursors.Hand,AccessibleName=tile.Title,Font=Type(9,true),Dock=DockStyle.Fill,BackColor=TileColors[tile.Kind],ForeColor=Color.White,
                    Margin=Padding.Empty,FlatStyle=FlatStyle.Flat,UseVisualStyleBackColor=false,AutoEllipsis=true,Padding=Padding.Empty};
                button.FlatAppearance.BorderColor=Color.Gray;
                button.Click+=(_,_)=>{
                    MessageBox.Show(this,$"{tile.Detail}\n\n{name} · {tile.Kind}\n{TourTime(tile.Start)} – {TourTime(tile.End)} · {tile.End-tile.Start} min",tile.Title);
                    if(tile.Title==SampleShow){foundShow=true;ShowPage("tour");}
                };
                track.Controls.Add(button);
            }
        }
        var episodes=episodeNames.Where((_,i)=>enabledEpisodes[i]).ToArray();
        TourTile Beacon(int slot)=>new(slot*30,(slot+1)*30,assigned?SampleShow:"Harbor Desk","Series",assigned?
            (episodes[slot%episodes.Length]==episodeNames[0]?"S01 E01 · First Contact\nA relay crew tracks an unfamiliar transmission.":"S01 E02 · Return Signal\nThe crew traces the signal back to the harbor."):"The Evening Edition\nStories from the waterfront.");
        Channel(1,"41 · Beacon TV",Beacon(0),Beacon(1));
        Channel(2,"42 · Kite Club",new(0,24,"Cloud Runners","Kids","Paper Planes\nMira builds a glider for the hill race."),new(24,28,"Saturday Sneak Peek","Filler","A preview of next week’s cartoons."),new(28,30,"Kite Club Ident","Bumper","Station ident."),new(30,60,"Cloud Runners","Kids","High Flyers\nThe team takes its glider out in a crosswind."));
        Channel(3,"43 · Grandstand",new(-55,35,"The Long Way Home","Movie","Two travelers follow a forgotten rail line home."),new(35,125,"Harbor Cup Final","Sports","Beacon and North Shore meet in the championship game."));
        viewer.Controls.Add(table);
        viewer.SizeChanged+=(_,_)=>table.Width=Math.Max(Px(680),viewer.ClientSize.Width);
        tourBody.Put(viewer,8);
        Hint(foundShow?"You found Signal Patrol on Beacon TV. Continue to review your setup.":assigned?"Find the show you added and click it.":"Explore the sample schedule or add Signal Patrol to Beacon TV.");
    }
}
