using System.Windows;
namespace Y2Kable.AdminTools;
internal static class CompactWindowLayout {
 internal static void Attach(Window window,bool usePreferredSize=false) {
  // The program editor owns its complete form viewport. Keep monitor/DPI
  // constraints, but do not wrap it in a second, competing form scroller.
  if(window is ProgramAdderWindow){Y2Kable.Layout.LowResolutionWindows.Attach(window,0,0);return;}
  // Preferred opening sizes are independent of minimum layout sizes.
  bool main=window is MainWindow;
  Y2Kable.Layout.LowResolutionWindows.Attach(window,main?760:540,main?520:360,measureContentHeight:!main);
 }
 // Keep progress in the visible window even when compact layouts scroll the whole form.
 internal static void PinActivity(Window window, FrameworkElement progress)
 {
  window.SourceInitialized += (_,_) =>
  {
   if(window.Content is not FrameworkElement surface || progress.Parent is not System.Windows.Controls.Panel parent)return;
   parent.Children.Remove(progress);
   window.Content=null;
   var shell=new System.Windows.Controls.DockPanel();
   System.Windows.Controls.DockPanel.SetDock(progress,System.Windows.Controls.Dock.Bottom);
   shell.Children.Add(progress);
   shell.Children.Add(surface);
   window.Content=shell;
  };
 }
 internal static void WatchDialogs(){
  EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,e)=>{
   if(sender is Window w && w.GetType().Assembly==typeof(App).Assembly)Attach(w,usePreferredSize:true);
  }));
 }
}
