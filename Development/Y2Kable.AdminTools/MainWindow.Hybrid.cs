using System.Windows;
using System.Windows.Controls;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;
public partial class MainWindow
{
    private void RefreshOfflineMode()
    {
        try {
            OfflineModeBox.IsChecked=HybridMaintenance.Enabled(new ChannelBrandingStore().Root);
            OfflineModeBox.IsEnabled=true;
        }
        catch(Exception ex) {
            OfflineModeBox.IsChecked=null;
            OfflineModeBox.IsEnabled=false;
            OperationStatusText.Text=ex.Message;
        }
    }
    private async void OfflineMode_Click(object sender,RoutedEventArgs e)
    {
        if(_operationRunning){RefreshOfflineMode();return;}
        var enabled=OfflineModeBox.IsChecked==true;
        OfflineModeBox.IsEnabled=false;
        try {
            await RunOperationAsync("Updating Offline Mode and affected schedules…",async token=>
                (true,await HybridMaintenance.RequestAsync(new ChannelBrandingStore().Root,enabled,token)));
        }
        finally {RefreshOfflineMode();}
    }
    private static T? ChooseProgramming<T>(Window owner,string title,IReadOnlyList<T> choices,Func<T,string> name) where T:class
    {
        var w=new Window{Title=title,Owner=owner,WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=440,Height=Math.Min(460,170+choices.Count*28),MinHeight=205,Background=owner.Background};
        var panel=new DockPanel{Margin=new Thickness(16)};w.Content=panel;
        var next=new Button{Content="Continue",IsDefault=true,Padding=new(16,5,16,5),HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,10,0,0)};
        DockPanel.SetDock(next,Dock.Bottom);panel.Children.Add(next);
        var list=new ListBox{ItemsSource=choices.Select(name).ToArray(),SelectedIndex=0};panel.Children.Add(list);
        next.Click+=(_,_)=>{if(list.SelectedIndex>=0)w.DialogResult=true;};list.MouseDoubleClick+=(_,_)=>{if(list.SelectedIndex>=0)w.DialogResult=true;};
        return w.ShowDialog()==true?choices[list.SelectedIndex]:null;
    }
    private static string? ChooseProgramSource(Window owner) =>
        ChooseProgramming(owner,"Add Program",new[]{"Media Library","Internet Archive"},name=>name);

    private Task OpenHybridSource(ChannelAssignment channel,ChannelBrandingStore store)
    {
        var owner=Application.Current.Windows.OfType<Window>().LastOrDefault(w=>w.IsActive)??this;
        var source=ChooseProgramSource(owner);
        if(source==null)return Task.CompletedTask;
        try{
            var editor=source=="Media Library"
                ? new ProgramAdderWindow((ProgramEditContext?)null,channel)
                : new ProgramAdderWindow(channel,store);
            editor.Owner=owner;editor.ShowDialog();
        }catch(Exception ex){MessageBox.Show(owner,ex.Message,"Add Program");}
        return Task.CompletedTask;
    }
}
