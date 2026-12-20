using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Y2Kable.Layout {
// Keep a finite layout surface for grids and lists. Small screens scroll the
// surface instead of shrinking fonts or giving star-sized rows zero height.
public static class LowResolutionWindows {
 static readonly DependencyProperty Attached=DependencyProperty.RegisterAttached("Attached",typeof(bool),typeof(LowResolutionWindows),new PropertyMetadata(false));
 public static void WatchDialogs() {
  EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler(delegate(object sender,RoutedEventArgs e){
   var window=sender as Window;if(window==null||window.WindowStyle==WindowStyle.None||window.AllowsTransparency||window.GetType().Name=="MainWindow")return;
   if(window.Content is ScrollViewer)Attach(window,0,0);
   else Attach(window,Math.Max(360,Math.Min(800,Double.IsNaN(window.Width)?560:window.Width)-32),Math.Max(240,Math.Min(680,Double.IsNaN(window.Height)?440:window.Height)-40));
  }));
 }
 public static void Attach(Window window,double width,double height,bool measureContentHeight=false) {
  if((bool)window.GetValue(Attached))return;window.SetValue(Attached,true);
  Action prepare=delegate {
   var content=window.Content as FrameworkElement;
   if(content!=null && (width>0 || height>0)) {
    window.Content=null;
    var scroll=new ScrollViewer { Name="AccessibleWindowScroll",HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,CanContentScroll=false,Background=window.Background };
    content.HorizontalAlignment=HorizontalAlignment.Stretch;content.VerticalAlignment=VerticalAlignment.Stretch;
    scroll.Content=content;window.Content=scroll;
    bool fitting=false;
    Action fit=delegate {
     if(fitting)return;
     double w=scroll.ViewportWidth,h=scroll.ViewportHeight;
     if(w<=0||h<=0)return;
     fitting=true;try {
     content.Width=Math.Max(width,w);
     double minimumHeight=height;
     if(measureContentHeight) {
      // Measure wrapped fields and expanded sections at the actual width. Bound
      // list measurement so large libraries retain a finite, virtualized viewport.
      var bounded=new System.Collections.Generic.List<(FrameworkElement Element,object Local)>();
      void Bound(DependencyObject parent) {
       if(parent is DataGrid || parent is ListBox || parent is ListView) {
        var element=(FrameworkElement)parent;bounded.Add((element,(object)System.Windows.Data.BindingOperations.GetBindingBase(element,FrameworkElement.MaxHeightProperty)??element.ReadLocalValue(FrameworkElement.MaxHeightProperty)));
        element.SetCurrentValue(FrameworkElement.MaxHeightProperty,Math.Max(element.MinHeight,160));return;
       }
       for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)Bound(VisualTreeHelper.GetChild(parent,i));
      }
      Bound(content);content.Height=Double.NaN;
      content.Measure(new Size(Math.Max(width,w),Double.PositiveInfinity));minimumHeight=Math.Max(minimumHeight,content.DesiredSize.Height);
      foreach(var item in bounded) {
       if(item.Local==DependencyProperty.UnsetValue)item.Element.ClearValue(FrameworkElement.MaxHeightProperty);
       else if(item.Local is double maximum)item.Element.SetCurrentValue(FrameworkElement.MaxHeightProperty,maximum);
       else if(item.Local is System.Windows.Data.BindingBase binding)System.Windows.Data.BindingOperations.SetBinding(item.Element,FrameworkElement.MaxHeightProperty,binding);
      }
     }
     content.Height=Math.Max(minimumHeight,h);
     } finally {fitting=false;}
    };
    scroll.AddHandler(FrameworkElement.RequestBringIntoViewEvent,new RequestBringIntoViewEventHandler(delegate(object sender,RequestBringIntoViewEventArgs e){
     var target=e.TargetObject as FrameworkElement;if(target==null||target==scroll||!target.IsDescendantOf(scroll))return;
     scroll.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(delegate{
      if(!target.IsDescendantOf(scroll))return;
      var rect=target.TransformToAncestor(scroll).TransformBounds(new Rect(target.RenderSize));
      if(rect.Width<=scroll.ViewportWidth){if(rect.Left<0)scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset+rect.Left);else if(rect.Right>scroll.ViewportWidth)scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset+rect.Right-scroll.ViewportWidth);}
      if(rect.Height<=scroll.ViewportHeight){if(rect.Top<0)scroll.ScrollToVerticalOffset(scroll.VerticalOffset+rect.Top);else if(rect.Bottom>scroll.ViewportHeight)scroll.ScrollToVerticalOffset(scroll.VerticalOffset+rect.Bottom-scroll.ViewportHeight);}
     }));
    }),true);
    scroll.ScrollChanged+=delegate(object sender,ScrollChangedEventArgs e){if(e.ViewportWidthChange!=0||e.ViewportHeightChange!=0)fit();};
    scroll.SizeChanged+=delegate{fit();};
    if(measureContentHeight){
     content.Loaded+=delegate{fit();};
     RoutedEventHandler expanded=delegate{scroll.Dispatcher.BeginInvoke(new Action(()=>fit()));};
     content.AddHandler(Expander.ExpandedEvent,expanded);content.AddHandler(Expander.CollapsedEvent,expanded);
    }
   }
   window.SizeToContent=SizeToContent.Manual;Constrain(window,WorkingArea(window));
   var source=HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
   HwndSourceHook hook=delegate(IntPtr hwnd,int message,IntPtr wp,IntPtr lp,ref bool handled){
    if(message==0x007E||message==0x02E0||message==0x001A)window.Dispatcher.BeginInvoke(new Action(delegate{Constrain(window,WorkingArea(window));}));
    return IntPtr.Zero;
   };
   if(source!=null){source.AddHook(hook);window.Closed+=delegate{source.RemoveHook(hook);};}
  };
  if(new WindowInteropHelper(window).Handle==IntPtr.Zero)window.SourceInitialized+=delegate{prepare();};else prepare();
 }
 public static Rect WorkingArea(Window window) {
  var handle=new WindowInteropHelper(window).Handle;var info=new MonitorInfo {Size=Marshal.SizeOf(typeof(MonitorInfo))};
  if(handle==IntPtr.Zero||!GetMonitorInfo(MonitorFromWindow(handle,2),ref info))return SystemParameters.WorkArea;
  var source=HwndSource.FromHwnd(handle);var transform=source.CompositionTarget.TransformFromDevice;
  return new Rect(transform.Transform(new Point(info.Work.Left,info.Work.Top)),transform.Transform(new Point(info.Work.Right,info.Work.Bottom)));
 }
 public static void Constrain(Window window,Rect work) {
  window.MinWidth=Math.Min(360,work.Width);window.MinHeight=Math.Min(240,work.Height);
  if(window.WindowState!=WindowState.Normal)return;
  window.Width=Math.Min(Double.IsNaN(window.Width)?640:window.Width,work.Width);
  window.Height=Math.Min(Double.IsNaN(window.Height)?480:window.Height,work.Height);
  if(!Double.IsNaN(window.Left))window.Left=Math.Max(work.Left,Math.Min(window.Left,work.Right-window.Width));
  if(!Double.IsNaN(window.Top))window.Top=Math.Max(work.Top,Math.Min(window.Top,work.Bottom-window.Height));
 }
 [StructLayout(LayoutKind.Sequential)]struct Box {public int Left,Top,Right,Bottom;}
 [StructLayout(LayoutKind.Sequential)]struct MonitorInfo {public int Size;public Box Monitor,Work;public uint Flags;}
 [DllImport("user32.dll")]static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
 [DllImport("user32.dll",CharSet=CharSet.Auto)]static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
}
}
