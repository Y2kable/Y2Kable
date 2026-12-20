using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Drawing;
using Y2Kable.Themes;

internal static class ThemeSelfTests
{
    internal static void Run()
    {
        if(!AppPaths.Testing)throw new InvalidOperationException("A fixture root is required.");
        Directory.CreateDirectory(AppPaths.Root);var lines=new List<string>();
        void Check(bool value,string message){if(!value)throw new Exception(message);lines.Add("PASS "+message);File.WriteAllLines(Path.Combine(AppPaths.Root,"themes-results.txt"),lines);}
        try {
            using var page=new ThemesPage();using var form=new Form{ClientSize=new Size(1200,760),ShowInTaskbar=false};form.Controls.Add(page);form.CreateControl();page.CreateControl();
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            T Field<T>(string name)=>(T)typeof(ThemesPage).GetField(name,flags)!.GetValue(page)!;
            var list=Field<ComboBox>("themes");
            var names=list.Items.Cast<object>().Select(e=>e.ToString()).ToArray();
            Check(names.Length==12 && names.Contains("Christmas") && !names.Contains("Christmas 2")&&!names.Contains("Rose")&&!names.Contains("Classic Green"),"actual Themes dropdown has approved presets and no retired entries");
            var store=new ThemeStore(Path.Combine(AppPaths.Root,"ViewerFixture"));
            var gloss=Field<CheckBox>("gloss");var preview=Field<ThemePreview>("preview");
            Check(!gloss.Checked&&!store.GlossEnabled(),"Gloss defaults off in actual Settings checkbox");
            var originalTheme=File.ReadAllText(Path.Combine(store.Folder("Default"),"theme.json"));
            gloss.Checked=true;Application.DoEvents();
            Check(store.GlossEnabled()&&preview.Gloss,"checkbox immediately saves and applies to live preview");
            using(var reopened=new ThemesPage())Check(((CheckBox)typeof(ThemesPage).GetField("gloss",flags)!.GetValue(reopened)!).Checked,"reopening Settings restores Gloss checkbox");
            Y2Appearance.Apply(form);form.Show();form.Activate();
            var until=Environment.TickCount64+700;while(Environment.TickCount64<until){Application.DoEvents();System.Threading.Thread.Sleep(10);}
            var fontPart=Field<ComboBox>("fontPart");var fontFamily=Field<ComboBox>("fontFamily");
            fontPart.SelectedIndex=0;fontFamily.SelectedIndex=fontFamily.FindStringExact("Consolas");Application.DoEvents();
            Check(fontFamily.SelectedIndex>0&&Field<ThemeDefinition>("draft").Fonts["guide.title"]=="Consolas","Font region picker updates the existing theme draft");
            var stage=(System.Windows.Controls.Grid)typeof(ThemePreview).GetField("stage",flags)!.GetValue(preview)!;
            var title=(System.Windows.Controls.TextBlock)stage.FindName("GuideSelectedShowText");
            Check(title.FontFamily.Source=="Consolas","Existing interactive preview immediately renders the chosen family");
            fontPart.Parent!.Controls.OfType<Button>().Single(b=>b.Text=="Apply Font to All").PerformClick();Application.DoEvents();
            Check(Field<ThemeDefinition>("draft").Fonts.Count==ThemeFonts.Roles.Length,"Apply Font to All covers every supported region");
            fontPart.Parent.Controls.OfType<Button>().Single(b=>b.Text=="Restore all original fonts").PerformClick();Application.DoEvents();
            Check(Field<ThemeDefinition>("draft").Fonts.Count==0&&title.FontFamily.Source!="Consolas","Restore all removes overrides and restores the actual preview");
            // Discard unsaved preview edits before checking preset selection.
            typeof(ThemesPage).GetField("dirty",flags)!.SetValue(page,false);
            using(var shot=new Bitmap(form.Width,form.Height)) {using(var graphics=Graphics.FromImage(shot))graphics.CopyFromScreen(form.Location,Point.Empty,shot.Size);shot.Save(Path.Combine(AppPaths.Root,"gloss-settings.png"));}
            Check(File.ReadAllText(Path.Combine(store.Folder("Default"),"theme.json"))==originalTheme,"Gloss checkbox does not save or alter theme colors");
            gloss.Checked=false;Application.DoEvents();Check(!store.GlossEnabled()&&!preview.Gloss,"checkbox switches finish off immediately");
            form.Hide();

            foreach(string name in new[]{"DirecTV 1","DirecTV 2","DirecTV 3","Comcast","Time Warner 1","Time Warner 2","Cox","Dish Network","Christmas"}) {
                list.SelectedItem=list.Items.Cast<object>().Single(e=>e.ToString()==name);Application.DoEvents();
                Check(store.Load(store.SelectedId()).Definition.Name==name,"Settings selection saves and reloads "+name);
            }
            var roles=Field<ComboBox>("colorPart");Check(roles.Items.Cast<object>().Any(e=>e.ToString()=="Info top bar text")&&roles.Items.Cast<object>().Any(e=>e.ToString()=="Play / Pause button — text / icon"),"independent panel and icon colors available in editor");
            typeof(ThemesPage).GetMethod("Restore",flags)!.Invoke(page,null);Application.DoEvents();Check(store.SelectedId()=="Default","Settings Restore Default persists original theme");
            list.SelectedItem=list.Items.Cast<object>().Single(e=>e.ToString()=="Christmas");Application.DoEvents();
            roles.SelectedIndex=roles.Items.Cast<object>().Select((e,i)=>(e,i)).Single(p=>p.e.ToString()=="Info top bar text").i;
            Field<TextBox>("hex").Text="#ABCDEF";typeof(ThemesPage).GetMethod("CommitColor",flags)!.Invoke(page,new object[]{false});
            Check(Field<ThemeDefinition>("draft").Color("surface.infoHeaderText")=="#ABCDEF"&&store.Load(store.SelectedId()).Definition.Color("surface.infoHeaderText")=="#16703D","editing surface color stays in preview until saved");
            var delete=Field<Button>("deleteTheme");
            Check(delete is Y2Button,"Delete Theme uses the existing rounded Y2Kable button");
            Check(!delete.Enabled,"Delete Theme disabled for Christmas preset");
            foreach(var builtin in store.List().Where(t=>ThemeStore.IsBuiltIn(t.Id)).ToArray()) {
                bool refused=false;try{store.Delete(builtin.Id);}catch(InvalidOperationException){refused=true;}
                Check(refused&&Directory.Exists(store.Folder(builtin.Id)),"store protects built-in "+builtin.Name);
            }
            void Load(string id){store.Select(id);typeof(ThemesPage).GetMethod("LoadTheme",flags)!.Invoke(page,new object[]{id});Application.DoEvents();}
            void Delete(bool confirmed){((System.Threading.Tasks.Task)typeof(ThemesPage).GetMethod("DeleteThemeAsync",flags)!.Invoke(page,new object[]{confirmed})!).GetAwaiter().GetResult();Application.DoEvents();}
            var halloween=store.Load("Preset-Halloween");var sourceArtwork=ThemeStore.SafePath(halloween.Folder,halloween.Definition.Guide.Image!);var artworkBefore=File.ReadAllBytes(sourceArtwork);
            var custom=store.Save(new ThemeDefinition{Name="Delete custom fixture"},null,store.Folder("Default"),guideImage:sourceArtwork);Load(custom.Id);
            Check(delete.Enabled,"Delete Theme enabled for custom theme");
            var savedCustom=File.ReadAllText(Path.Combine(custom.Folder,"theme.json"));
            typeof(ThemesPage).GetField("dirty",flags)!.SetValue(page,true);
            Delete(false);
            Check(delete.Enabled&&Field<bool>("dirty")&&store.SelectedId()==custom.Id&&File.ReadAllText(Path.Combine(custom.Folder,"theme.json"))==savedCustom,"cancel preserves custom theme, selection and unsaved draft");
            using(var locked=new FileStream(store.Selection,FileMode.Open,FileAccess.Read,FileShare.None)) {
                bool refused=false;try{store.Delete(custom.Id);}catch(IOException){refused=true;}
                Check(refused&&Directory.Exists(custom.Folder),"unreadable selection prevents destructive changes");
            }
            var attributes=File.GetAttributes(store.Selection);
            try {
                File.SetAttributes(store.Selection,attributes|FileAttributes.ReadOnly);
                bool refused=false;try{store.Delete(custom.Id);}catch(UnauthorizedAccessException){refused=true;}
                Check(refused&&Directory.Exists(custom.Folder)&&store.SelectedId()==custom.Id,"failed fallback write restores removed theme and retains selection");
            }finally {File.SetAttributes(store.Selection,attributes);}
            var other=store.Save(new ThemeDefinition{Name="Keep other fixture"},null,store.Folder("Default"));
            store.SetGloss(true);Delete(true);
            Check(!Directory.Exists(custom.Folder)&&!store.List().Any(t=>t.Id==custom.Id),"confirmed custom deletion removes it from disk location and picker");
            Check(store.SelectedId()=="Default"&&Field<LoadedTheme>("loaded").Id=="Default"&&!delete.Enabled&&!Field<bool>("dirty"),"deleting selected theme resets selection, preview and dirty state to Default");
            Check(store.GlossEnabled()&&Directory.Exists(other.Folder),"deletion preserves Gloss and other custom themes");
            Check(Directory.EnumerateDirectories(store.Themes,".deleted-*").Any(d=>File.ReadAllText(Path.Combine(d,"theme.json"))==savedCustom),"deleted theme has a recoverable copy outside the picker");
            Check(File.ReadAllBytes(sourceArtwork).SequenceEqual(artworkBefore)&&Directory.EnumerateDirectories(store.Themes,".deleted-*").Any(d=>File.Exists(Path.Combine(d,custom.Definition.Guide.Image!))),"theme deletion keeps its artwork backup and leaves source artwork unchanged");
            Delete(true);Check(store.SelectedId()=="Default"&&Directory.Exists(store.Folder("Default")),"UI deletion handler also refuses built-in themes");
            var importedTheme=store.Import(Path.Combine(other.Folder,"theme.json"));Load(importedTheme.Id);Check(delete.Enabled,"imported themes are deletable custom themes");Delete(true);
            store.Select("Preset-Christmas");store.Delete(other.Id);Check(store.SelectedId()=="Preset-Christmas","deleting inactive custom theme leaves selected preset unchanged");
            bool unsafeRefused=false;try{store.Delete("../outside");}catch(Exception ex)when(ex is ArgumentException||ex is IOException||ex is InvalidOperationException){unsafeRefused=true;}Check(unsafeRefused,"deletion rejects paths outside theme storage");
            Load("Preset-Christmas");store.SetGloss(false);
            var personal=Path.Combine(AppPaths.Root,"UserProfile");
            var install=Path.Combine(Path.GetTempPath(),"Y2Kable-theme-launch-context");
            foreach(var edition in new[]{"Y2Kable","Y2Kable Client"})
            {
                var settingsView=new ThemeStore(Path.Combine(AppPaths.Root,"SettingsView",edition));
                settingsView.Select("Preset-Time-Warner-1");
                var copy=settingsView.Save(new ThemeDefinition{Name="User colors"},null,settingsView.Folder("Default"));
                var shared=new ThemeStore(ViewerThemeProfile.Open(settingsView.Root,install,personal));
                var player=new ThemeStore(ViewerThemeProfile.Open(Path.Combine(AppPaths.Root,"DesktopView",edition),install,personal));
                Check(player.SelectedId()=="Preset-Time-Warner-1" && player.Load(copy.Id).Definition.Name=="User colors",edition+" inherits the selected theme and custom copy across launch contexts");
                shared.Select(copy.Id);
                Check(player.SelectedId()==copy.Id,edition+" reads later changes and keeps them on reopen");
            }
            var portable=Path.Combine(AppPaths.Root,"Portable");
            Directory.CreateDirectory(portable);File.WriteAllText(Path.Combine(portable,".y2kable-beta"),"");
            var portableRoot=Path.Combine(portable,"Data","Y2Kable");
            Check(ViewerThemeProfile.Open(portableRoot,Path.Combine(portable,"Host"),personal)==portableRoot,"Portable themes stay in their own package");
            File.WriteAllLines(Path.Combine(AppPaths.Root,"themes-results.txt"),lines);
        }catch(Exception ex){lines.Add("FAIL "+ex);File.WriteAllLines(Path.Combine(AppPaths.Root,"themes-results.txt"),lines);Environment.ExitCode=1;}
    }
}
