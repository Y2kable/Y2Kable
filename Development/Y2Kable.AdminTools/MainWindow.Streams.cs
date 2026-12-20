using System.Windows;
namespace Y2Kable.AdminTools;
public partial class MainWindow {
    private void Streams_Click(object sender,RoutedEventArgs e){
        var library=new Y2Kable.Core.StreamsLibrary();
        new Y2Kable.Shared.StreamsManagerWindow(request=>Task.Run(()=>library.Apply(request)),false){Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner}.ShowDialog();
    }
}
