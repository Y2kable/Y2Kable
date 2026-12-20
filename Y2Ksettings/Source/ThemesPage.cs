using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using Y2Kable.Themes;

internal sealed class ThemesPage : UserControl
{
    sealed record Choice(string Id,string Name) { public override string ToString()=>Name; }
    ThemeStore store;
    LoadedTheme loaded;
    ThemeDefinition draft;
    string guideImage,infoImage;
    bool filling,dirty,busy;
    readonly ComboBox themes=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=260};
    readonly Button deleteTheme;
    readonly ComboBox fontPart=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly ComboBox fontFamily=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly ComboBox colorPart=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly TextBox hex=new(){Width=120};
    readonly Button swatch=new(){Text="Choose color…",AutoSize=true,FlatStyle=FlatStyle.Flat,UseVisualStyleBackColor=false};
    readonly ComboBox background=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly ComboBox blockMode=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly CheckBox gloss=new(){Text="Y2K Gloss",AutoSize=true};
    readonly Label glossDescription=new(){Text="Apply classic Y2K metallic sheen, beveled edges, and glossy depth to the interface.",AutoSize=true,MaximumSize=new Size(320,0)};
    readonly CheckBox blockArtwork=new(){Text="Show background artwork on program blocks",AutoSize=true};
    static readonly string[] categoryKeys={"television","sports","kids","movies"};
    // Editor-only entries write the existing program block settings, not Colors.
    static readonly ThemePalette.Role[] generalColors=new[] {
        new ThemePalette.Role("block:television","TV show tile background","#173B68"),
        new ThemePalette.Role("block:kids","Kids program tile background","#4F86BE"),
        new ThemePalette.Role("block:sports","Sports program tile background","#2F7B2D"),
        new ThemePalette.Role("block:movies","Movie tile background","#735095")
    }.Concat(ThemePalette.Roles.Where(r=>r.Key!="sports"&&r.Key!="movies")).ToArray();
    readonly CheckBox favoriteStar=new(){Text="Show favorite star",AutoSize=true};
    readonly Button normalFavorite=new(){Text="Use normal program color",AutoSize=true};
    readonly ComboBox infoPosition=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly CheckBox same=new(){Text="Use the same background for Guide and Info",AutoSize=true};
    readonly ComboBox placement=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly NumericUpDown size=new(){Minimum=16,Maximum=640,Increment=8,Width=100};
    readonly TrackBar opacity=new(){Minimum=0,Maximum=100,TickFrequency=25,Width=240,Height=40};
    readonly CheckBox half=new(){Text="50% image opacity",AutoSize=true};
    readonly Label imageName=new(){Text="No image",AutoSize=true,MaximumSize=new Size(280,0)};
    readonly Label status=new(){AutoSize=false,Dock=DockStyle.Fill,Padding=new Padding(8),Text=""};
    readonly Label target=new(){AutoSize=true};
    readonly ThemePreview preview=new();
    readonly RadioButton guideView=new(){Text="Guide",Checked=true,AutoSize=true};
    readonly RadioButton infoView=new(){Text="Info",AutoSize=true};
    public ThemesPage()
    {
        Dock=DockStyle.Fill;
        store=new ThemeStore(ViewerRoot());store.EnsureDefault();loaded=store.Load("Default");draft=loaded.Definition.Copy();
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=3,Padding=new Padding(12)};
        grid.ColumnStyles.Add(new(SizeType.Percent,48));grid.ColumnStyles.Add(new(SizeType.Percent,52));
        grid.RowStyles.Add(new(SizeType.AutoSize));grid.RowStyles.Add(new(SizeType.Percent,100));grid.RowStyles.Add(new(SizeType.Absolute,62));Controls.Add(grid);
        var top=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};grid.Controls.Add(top,0,0);grid.SetColumnSpan(top,2);
        top.Controls.Add(new Label{Text="Theme",AutoSize=true,Margin=new Padding(0,8,8,0)});top.Controls.Add(themes);
        Button(top,"Save Theme",()=>Save(false));Button(top,"Save as…",()=>Save(true));
        Button(top,"Import Theme…",Import);Button(top,"Reload",Reload);Button(top,"Restore Default",Restore);
        deleteTheme=MapperForm.ActionButton(top,"Delete Theme",DeleteTheme);
        deleteTheme.Enabled=false;
        Button(top,"Open Theme Location",()=>{Directory.CreateDirectory(loaded.Folder);Process.Start(new ProcessStartInfo("explorer.exe"){Arguments="\""+loaded.Folder+"\"",UseShellExecute=true});});
        Button(top,"Edit theme file",EditFile);
        top.Controls.Add(target);
        var left=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(0,12,12,0)};grid.Controls.Add(left,0,1);
        Label Heading(string s){var l=new Label{Text=s,AutoSize=true,ForeColor=Y2Appearance.Yellow,Font=new Font("Arial",13)};left.Controls.Add(l);return l;}
        Heading("Appearance");left.Controls.Add(gloss);left.Controls.Add(glossDescription);
        gloss.CheckedChanged+=async(_,_)=>{
            if(filling)return;
            gloss.Enabled=false;
            try {store.SetGloss(gloss.Checked);preview.Gloss=gloss.Checked;status.Text=await Notify();}
            catch(Exception ex){filling=true;gloss.Checked=preview.Gloss;filling=false;status.Text="Y2K Gloss could not be saved: "+ex.Message;}
            finally {gloss.Enabled=true;}
        };
        Heading("Fonts");
        fontPart.Items.AddRange(ThemeFonts.Roles.Select(r=>r.Label).ToArray());left.Controls.Add(fontPart);
        fontFamily.Items.Add("Original font");fontFamily.Items.AddRange(ThemeFonts.InstalledFamilies());left.Controls.Add(fontFamily);
        fontPart.SelectedIndexChanged+=(_,_)=>FillFont();
        fontFamily.SelectedIndexChanged+=(_,_)=>{if(filling||fontPart.SelectedIndex<0)return;var key=ThemeFonts.Roles[fontPart.SelectedIndex].Key;if(fontFamily.SelectedIndex<=0)draft.Fonts.Remove(key);else draft.Fonts[key]=fontFamily.Text;Changed();};
        Button(left,"Apply Font to All",()=>{foreach(var r in ThemeFonts.Roles){if(fontFamily.SelectedIndex<=0)draft.Fonts.Remove(r.Key);else draft.Fonts[r.Key]=fontFamily.Text;}Changed();});
        Button(left,"Restore original font",()=>{if(fontPart.SelectedIndex<0)return;draft.Fonts.Remove(ThemeFonts.Roles[fontPart.SelectedIndex].Key);FillFont();Changed();});
        Button(left,"Restore all original fonts",()=>{draft.Fonts.Clear();FillFont();Changed();});
        Heading("Colors");colorPart.Items.AddRange(generalColors.Select(r=>r.Label).ToArray());left.Controls.Add(colorPart);
        var colorRow=new FlowLayoutPanel{AutoSize=true,WrapContents=true};colorRow.Controls.Add(hex);colorRow.Controls.Add(swatch);left.Controls.Add(colorRow);
        Button(left,"Reset this color",ResetColor);
        left.Controls.Add(normalFavorite);
        normalFavorite.Click+=(_,_)=>{draft.FavoriteTiles=false;FillColor();Changed();status.Text="Favorites use normal program colors. Save Theme to apply.";};
        Heading("Program block colors");blockMode.Items.AddRange(new[]{"Use theme color","Keep original category colors","Customize each category"});left.Controls.Add(blockMode);
        left.Controls.Add(blockArtwork);
        Heading("Guide and info");
        left.Controls.Add(favoriteStar);
        left.Controls.Add(new Label{Text="Show info banner",AutoSize=true});infoPosition.Items.AddRange(new[]{"Top","Bottom"});left.Controls.Add(infoPosition);
        favoriteStar.CheckedChanged+=(_,_)=>{if(filling)return;draft.FavoriteStar=favoriteStar.Checked;Changed();};
        infoPosition.SelectedIndexChanged+=(_,_)=>{if(filling||infoPosition.SelectedIndex<0)return;draft.InfoPosition=infoPosition.SelectedItem.ToString();Changed();};
        preview.RoleSelected+=SelectPreviewRole;preview.FontRoleSelected+=key=>{var index=Array.FindIndex(ThemeFonts.Roles,r=>r.Key==key);if(index>=0)fontPart.SelectedIndex=index;};
        Heading("Background image");background.Items.AddRange(new[]{"Guide / On Demand","Info"});background.SelectedIndex=0;left.Controls.Add(background);left.Controls.Add(same);
        var files=new FlowLayoutPanel{AutoSize=true};Button(files,"Choose image…",ChooseImage);Button(files,"Clear",()=>{if(InfoBackground){draft.Info.Image=null;infoImage=null;}else{draft.Guide.Image=null;guideImage=null;}Changed();FillBackground();});left.Controls.Add(files);left.Controls.Add(imageName);
        placement.Items.AddRange(new[]{"Tile","Scramble","Fit","Fill","Center"});left.Controls.Add(placement);
        left.Controls.Add(new Label{Text="Image / tile width",AutoSize=true});left.Controls.Add(size);
        left.Controls.Add(new Label{Text="Image opacity",AutoSize=true});left.Controls.Add(opacity);left.Controls.Add(half);
        var right=new Panel{Dock=DockStyle.Fill,Padding=new Padding(6,12,0,0)};grid.Controls.Add(right,1,1);
        var controls=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true};controls.Controls.Add(guideView);controls.Controls.Add(infoView);Button(controls,"Larger preview",Enlarge);controls.Controls.Add(new Label{Text="Click a preview element to edit its color.",AutoSize=true});
        var host=new ElementHost{Dock=DockStyle.Fill,Child=preview,BackColor=Color.Black};right.Controls.Add(host);right.Controls.Add(controls);
        grid.Controls.Add(status,0,2);grid.SetColumnSpan(status,2);
        var themeScroll=LowResolutionForms.Scroll(this,grid);
        bool? narrow=null;
        void Reflow(){bool next=themeScroll.ClientSize.Width<650;if(narrow==next)return;narrow=next;grid.SuspendLayout();
            grid.ColumnStyles[0].Width=next?100:48;grid.ColumnStyles[1].Width=next?0:52;
            grid.RowStyles.Clear();grid.RowCount=next?4:3;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(next?SizeType.Absolute:SizeType.Percent,next?1320:100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute,next?300:62));if(next)grid.RowStyles.Add(new RowStyle(SizeType.Absolute,90));
            grid.SetCellPosition(right,new TableLayoutPanelCellPosition(next?0:1,next?2:1));grid.SetColumnSpan(right,next?2:1);grid.SetColumnSpan(left,next?2:1);
            grid.SetCellPosition(status,new TableLayoutPanelCellPosition(0,next?3:2));
            grid.MinimumSize=new Size(0,next?1860:520);grid.ResumeLayout(true);
        }
        themeScroll.ClientSizeChanged+=(_,_)=>Reflow();Reflow();
        left.SizeChanged+=(_,_)=>{int width=Math.Max(160,left.ClientSize.Width-30);foreach(Control c in left.Controls)if(c is ComboBox || c is FlowLayoutPanel || c==same || c==blockArtwork || c==opacity)c.Width=width;glossDescription.MaximumSize=new Size(width,0);imageName.MaximumSize=new Size(width,0);same.MaximumSize=new Size(width,0);blockArtwork.MaximumSize=new Size(width,0);};
        colorPart.SelectedIndexChanged+=(_,_)=>FillColor();
        blockMode.SelectedIndexChanged+=(_,_)=>{if(filling)return;var mode=new[]{"Themed","Original","Custom"}[blockMode.SelectedIndex];if(mode=="Custom")BeginCustomColors();else draft.ProgramBlockMode=mode;FillBlocks();FillColor();Changed();};
        blockArtwork.CheckedChanged+=(_,_)=>{if(filling)return;draft.ProgramBlockArtwork=blockArtwork.Checked;Changed();};
        swatch.Click+=(_,_)=>Guard(()=>{using var d=new ColorDialog{Color=ColorTranslator.FromHtml(hex.Text),FullOpen=true};if(d.ShowDialog(this)==DialogResult.OK){hex.Text=$"#{d.Color.R:X2}{d.Color.G:X2}{d.Color.B:X2}";CommitColor(true);}});
        hex.Validated+=(_,_)=>Guard(()=>CommitColor());hex.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){Guard(()=>CommitColor(true));e.SuppressKeyPress=true;}};
        background.SelectedIndexChanged+=(_,_)=>FillBackground();
        same.CheckedChanged+=(_,_)=>{if(filling)return;draft.SameBackground=same.Checked;if(same.Checked)background.SelectedIndex=0;Changed();FillBackground();};
        placement.SelectedIndexChanged+=(_,_)=>{if(filling)return;BackgroundOptions.Placement=placement.Text;size.Enabled=placement.Text is "Tile" or "Scramble" or "Center";Changed();};
        size.ValueChanged+=(_,_)=>{if(filling)return;BackgroundOptions.Size=(double)size.Value;Changed();};
        opacity.ValueChanged+=(_,_)=>{if(filling)return;BackgroundOptions.Opacity=opacity.Value/100d;filling=true;half.Checked=opacity.Value==50;filling=false;Changed();};
        half.CheckedChanged+=(_,_)=>{if(!filling)opacity.Value=half.Checked?50:100;};
        guideView.CheckedChanged+=(_,_)=>preview.ShowInfo(infoView.Checked);infoView.CheckedChanged+=(_,_)=>preview.ShowInfo(infoView.Checked);
        themes.SelectedIndexChanged+=async(_,_)=>{if(filling||busy||themes.SelectedItem is not Choice choice)return;if(!Discard()){FillList(loaded.Id);return;}await Run(async()=>{LoadTheme(choice.Id);store.Select(choice.Id);status.Text=await Notify();});};
        VisibleChanged+=(_,_)=>{if(!Visible)return;Guard(()=>{var root=ViewerRoot();if(root!=store.Root){if(!Discard())return;store=new ThemeStore(root);LoadTheme(store.SelectedId());}else {FillGloss();FillList(loaded.Id);FillColor();FillBlocks();}});};
        colorPart.SelectedIndex=0;
        try{LoadTheme(store.SelectedId());}catch(Exception ex){LoadTheme("Default");status.Text="Saved theme could not load: "+ex.Message;}
    }
    static string ViewerRoot()
    {
        if(AppPaths.Testing)return Path.Combine(AppPaths.Root,"ViewerFixture");
        var viewer=ViewerSettings.SelectedPath;
        var directory=string.IsNullOrEmpty(viewer)?AppContext.BaseDirectory:Path.GetDirectoryName(viewer)!;
        var legacy=string.IsNullOrEmpty(viewer)?Path.Combine(PortableDataPaths.LocalData(),"Y2Kable Client"):
            ViewerSettings.ViewerRoot(viewer,Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        return ViewerThemeProfile.Open(legacy,directory);
    }
    static void Button(FlowLayoutPanel panel,string text,Action action)=>MapperForm.ActionButton(panel,text,action);
    void Guard(Action action){try{action();}catch(Exception ex){status.Text=ex.Message;}}
    async Task Run(Func<Task> action){if(busy)return;busy=true;themes.Enabled=false;deleteTheme.Enabled=false;try{await action();}catch(Exception ex){status.Text=ex.Message;FillList(loaded.Id);}finally{busy=false;themes.Enabled=true;deleteTheme.Enabled=!ThemeStore.IsBuiltIn(loaded.Id);}}
    bool Discard()=>!dirty||MessageBox.Show(this,"Discard unsaved theme changes?","Themes",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)==DialogResult.OK;
    ThemePalette.Role Role()=>generalColors[Math.Max(0,colorPart.SelectedIndex)];
    static void Swatch(Button button,string value){var color=ColorTranslator.FromHtml(value);button.BackColor=color;button.ForeColor=(color.R*.299+color.G*.587+color.B*.114)>145?Color.Black:Color.White;}
    void FillBlocks(){filling=true;blockMode.SelectedIndex=Array.IndexOf(new[]{"Themed","Original","Custom"},draft.ProgramBlockMode);blockArtwork.Checked=draft.ProgramBlockArtwork;filling=false;}
    bool InfoBackground=>background.SelectedIndex==1&&!draft.SameBackground;
    ThemeBackground BackgroundOptions=>InfoBackground?draft.Info:draft.Guide;
    void FillList(string selected){filling=true;themes.Items.Clear();foreach(var item in store.List())themes.Items.Add(new Choice(item.Id,item.Name));themes.SelectedItem=themes.Items.Cast<Choice>().FirstOrDefault(c=>c.Id==selected);filling=false;deleteTheme.Enabled=!busy&&!ThemeStore.IsBuiltIn(selected);}
    void FillGloss(){filling=true;gloss.Checked=store.GlossEnabled();preview.Gloss=gloss.Checked;filling=false;}
    void LoadTheme(string id)
    {
        var next=store.Load(id);FillGloss();preview.UpdateTheme(next.Definition,next.Folder);loaded=next;draft=next.Definition.Copy();guideImage=infoImage=null;dirty=false;
        FillList(id);if(fontPart.SelectedIndex<0)fontPart.SelectedIndex=0;FillFont();FillColor();FillBlocks();FillBackground();filling=true;favoriteStar.Checked=draft.FavoriteStar;infoPosition.SelectedItem=draft.InfoPosition;filling=false;target.Text=store.Root.EndsWith("Y2Kable Client",StringComparison.OrdinalIgnoreCase)?"Client on this PC":"Host viewer on this PC";
    }
    string EditorColor()=>EditorColor(draft,Role());
    static string EditorColor(ThemeDefinition theme,ThemePalette.Role role)
    {
        if(!role.Key.StartsWith("block:"))return theme.Color(role.Key);
        string category=role.Key.Substring(6);
        return theme.ProgramBlockMode=="Themed"?theme.ProgramBlockColor:
            theme.ProgramBlockMode=="Custom"&&theme.ProgramColors.TryGetValue(category,out var value)?value:role.Value;
    }
    void FillFont(){if(draft is null||fontPart.SelectedIndex<0)return;filling=true;var saved=draft.Fonts.GetValueOrDefault(ThemeFonts.Roles[fontPart.SelectedIndex].Key);fontFamily.SelectedIndex=saved is null?0:fontFamily.FindStringExact(saved);if(fontFamily.SelectedIndex<0){fontFamily.Items.Add(saved);fontFamily.SelectedItem=saved;}filling=false;}
    void FillColor(){filling=true;hex.Text=EditorColor();Swatch(swatch,hex.Text);normalFavorite.Visible=Role().Key is "surface.favoriteBackground" or "surface.favoriteText";normalFavorite.Enabled=draft.FavoriteTiles;filling=false;}
    void BeginCustomColors()
    {
        // Snapshot the visible palette before changing mode, not the dormant
        // category defaults stored behind a theme's shared program color.
        if(draft.ProgramBlockMode=="Custom")return;
        foreach(var category in categoryKeys)
            draft.ProgramColors[category]=draft.ProgramBlockMode=="Themed"?draft.ProgramBlockColor:ThemePalette.Roles.First(r=>r.Key==category).Value;
        draft.ProgramBlockMode="Custom";
    }
    void WriteBlockColor(string key,string value)
    {
        BeginCustomColors();
        draft.ProgramColors[key.Substring(6)]=value;
        FillBlocks();
    }
    void ResetColor()
    {
        var r=Role();var saved=loaded.Definition;
        // The loaded theme is the last-saved baseline, refreshed after Save or
        // Reload. Never substitute the application's factory palette here.
        if(r.Key.StartsWith("block:")) {
            string value=EditorColor(saved,r);
            if(!string.Equals(EditorColor(),value,StringComparison.OrdinalIgnoreCase))WriteBlockColor(r.Key,value);
        }
        else if(saved.Colors.TryGetValue(r.Key,out var value))draft.Colors[r.Key]=value;
        else draft.Colors.Remove(r.Key); // Restore inheritance when no override was saved.
        if(r.Key is "surface.favoriteBackground" or "surface.favoriteText")draft.FavoriteTiles=saved.FavoriteTiles;
        FillBlocks();FillColor();Changed();
        status.Text="Reset to this theme's last-saved color. Save Theme to apply.";
    }
    void CommitColor(bool explicitEdit=false)
    {
        if(filling)return;string value=hex.Text.Trim().ToUpperInvariant();
        if(value.Length!=7||value[0]!='#'||!value.Skip(1).All(Uri.IsHexDigit))throw new ArgumentException("Use a six-digit color, such as #FF8800.");
        if(!explicitEdit&&string.Equals(EditorColor(),value,StringComparison.OrdinalIgnoreCase))return;
        string key=Role().Key;
        if(key is "surface.selection" or "surface.selectionText" or "surface.favoriteBackground" or "surface.favoriteText"){BeginCustomColors();FillBlocks();}
        if(key.StartsWith("block:"))WriteBlockColor(key,value);else draft.Colors[key]=value;
        bool enableFavorite=key is "surface.favoriteBackground" or "surface.favoriteText";
        if(enableFavorite)draft.FavoriteTiles=true;
        FillColor();Changed();
        if(enableFavorite)status.Text="Preview only — favorite tile coloring enabled. Save Theme to apply.";
    }
    void FillBackground(){filling=true;same.Checked=draft.SameBackground;var bg=BackgroundOptions;placement.SelectedItem=bg.Placement;size.Value=(decimal)bg.Size;size.Enabled=bg.Placement is "Tile" or "Scramble" or "Center";opacity.Value=(int)Math.Round(bg.Opacity*100);half.Checked=opacity.Value==50;imageName.Text=Path.GetFileName((InfoBackground?infoImage:guideImage)??bg.Image)??"No image";if(imageName.Text.Length==0)imageName.Text="No image";filling=false;}
    void Changed(){dirty=true;try{preview.UpdateTheme(draft,loaded.Folder,guideImage,infoImage);status.Text="Preview only — Save Theme to apply.";}catch(Exception ex){status.Text=ex.Message;}}
    void ChooseImage(){using var picker=new OpenFileDialog{Title="Choose a background image",Filter="Images|*.png;*.jpg;*.jpeg;*.bmp"};if(picker.ShowDialog(this)!=DialogResult.OK)return;ThemeStore.ReadImage(picker.FileName);if(InfoBackground)infoImage=picker.FileName;else guideImage=picker.FileName;Changed();FillBackground();}
    string AskName(string current)
    {
        using var dialog=new Form{Text="Save Theme",ClientSize=new Size(380,125),StartPosition=FormStartPosition.CenterParent,BackColor=Y2Appearance.Panel,ForeColor=Color.White};
        var name=new TextBox{Text=current,Left=16,Top=18,Width=345};var save=new Y2Button{Text="Save",DialogResult=DialogResult.OK,Left=220,Top=65,Width=140,Height=36};dialog.Controls.Add(name);dialog.Controls.Add(save);dialog.AcceptButton=save;
        return dialog.ShowDialog(this)==DialogResult.OK?name.Text:null;
    }
    async void Save(bool copy)
    {
        await Run(async()=>{CommitColor();var name=AskName(ThemeStore.IsBuiltIn(loaded.Id)?draft.Name+" — My copy":draft.Name);if(name is null)return;var value=draft.Copy();value.Name=name;var saved=store.Save(value,copy||ThemeStore.IsBuiltIn(loaded.Id)?null:loaded.Id,loaded.Folder,guideImage,infoImage);store.Select(saved.Id);LoadTheme(saved.Id);status.Text=await Notify();});
    }
    async void Reload(){if(!Discard())return;await Run(async()=>{LoadTheme(loaded.Id);store.Select(loaded.Id);status.Text=await Notify();});}
    async void DeleteTheme()
    {
        if(busy||ThemeStore.IsBuiltIn(loaded.Id))return;
        var message="Delete the custom theme \""+loaded.Definition.Name+"\"?\n\nY2Kable will switch to Default.";
        if(dirty)message+="\nUnsaved changes to this theme will be discarded.";
        await DeleteThemeAsync(MessageBox.Show(this,message,"Delete Theme",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes);
    }
    async Task DeleteThemeAsync(bool confirmed)
    {
        if(!confirmed||busy||ThemeStore.IsBuiltIn(loaded.Id))return;
        await Run(async()=>{store.Delete(loaded.Id);LoadTheme(store.SelectedId());status.Text="Theme deleted. "+await Notify();});
    }
    async void Restore(){if(!Discard())return;await Run(async()=>{store.RestoreDefault();LoadTheme("Default");status.Text=await Notify();});}
    async void Import(){if(!Discard())return;using var picker=new OpenFileDialog{Title="Import a shared theme",Filter="Y2Kable theme|theme.json;*.zip"};if(picker.ShowDialog(this)!=DialogResult.OK)return;await Run(async()=>{var theme=store.Import(picker.FileName);store.Select(theme.Id);LoadTheme(theme.Id);status.Text=await Notify();});}
    async void EditFile()
    {
        if(dirty){status.Text="Save Theme before editing its file.";return;}
        await Run(async()=>{
            if(ThemeStore.IsBuiltIn(loaded.Id)) {
                var name=AskName("My Theme");if(name is null)return;
                var copy=draft.Copy();copy.Name=name;var saved=store.Save(copy,null,loaded.Folder);
                store.Select(saved.Id);LoadTheme(saved.Id);status.Text=await Notify();
            }
            Process.Start(new ProcessStartInfo(Path.Combine(loaded.Folder,"theme.json")){UseShellExecute=true});
        });
    }
    void SelectPreviewRole(string key)
    {
        if(key.StartsWith("category:")) {
            key="block:"+key.Substring(9);
        }
        int index=Array.FindIndex(generalColors,r=>r.Key==key);
        if(index<0)return;colorPart.SelectedIndex=index;colorPart.Focus();
        if(colorPart.Parent is ScrollableControl scroll)scroll.ScrollControlIntoView(colorPart);
        status.Text="Editing: "+generalColors[index].Label;
    }
    void Enlarge(){using var dialog=new Form{Text="Theme preview",ClientSize=new Size(800,600),StartPosition=FormStartPosition.CenterParent};LowResolutionForms.Attach(dialog);var full=new ThemePreview{Gloss=gloss.Checked};full.UpdateTheme(draft,loaded.Folder,guideImage,infoImage);full.ShowInfo(infoView.Checked);full.RoleSelected+=key=>{SelectPreviewRole(key);dialog.Close();};dialog.Controls.Add(new ElementHost{Dock=DockStyle.Fill,Child=full});dialog.ShowDialog(this);}
    async Task<string> Notify()
    {
        if(AppPaths.Testing)return "Saved to the test viewer.";
        bool found=false;
        foreach(var p in Process.GetProcesses().Where(p=>p.ProcessName is "Y2Kable" or "Y2Kable.Client"))using(p) {
            string path;try{path=p.MainModule.FileName;}catch{continue;}
            if(!string.Equals(path,ViewerSettings.SelectedPath,StringComparison.OrdinalIgnoreCase))continue;found=true;
            using var timeout=new CancellationTokenSource(3000);using var pipe=new NamedPipeClientStream(".","Y2Kable.Settings."+p.Id,PipeDirection.InOut,PipeOptions.Asynchronous);
            try {await pipe.ConnectAsync(timeout.Token);using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};using var reader=new StreamReader(pipe,leaveOpen:true);await writer.WriteLineAsync("{\"command\":\"theme-reload\"}");var reply=await reader.ReadLineAsync(timeout.Token);using var json=JsonDocument.Parse(reply??"{}");if(!json.RootElement.TryGetProperty("ok",out var ok)||!ok.GetBoolean())throw new IOException(json.RootElement.TryGetProperty("error",out var error)?error.GetString():"Viewer did not accept the theme.");
                if(!json.RootElement.TryGetProperty("themeId",out var applied) || !string.Equals(applied.GetString(),loaded.Id,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The viewer did not confirm "+loaded.Definition.Name+". Check that Settings and the viewer are both up to date.");}
            catch(Exception ex){return "Saved. Viewer reload failed: "+ex.Message+" Reopen Y2Kable to retry.";}
        }
        return found?"Saved and applied to Y2Kable on this PC.":"Saved. Y2Kable will use this theme next time it opens.";
    }
}
