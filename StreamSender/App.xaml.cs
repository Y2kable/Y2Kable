using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
namespace Y2Kable.StreamSender;
public partial class App:Application {
 Mutex? instance;EventWaitHandle? exit,activate;DispatcherTimer? commands;
 [DllImport("user32.dll")]static extern bool AllowSetForegroundWindow(uint processId);
 protected override void OnStartup(StartupEventArgs e){base.OnStartup(e);
  if(Array.Exists(e.Args,a=>a=="--exit")){try{using var signal=EventWaitHandle.OpenExisting("Local\\Y2Kable.StreamSender.Exit");signal.Set();}catch(WaitHandleCannotBeOpenedException){}Shutdown();return;}
  // Create the event before electing the first instance, so rapid second launches cannot lose activation.
  activate=new(false,EventResetMode.AutoReset,"Local\\Y2Kable.StreamSender.Activate");
  instance=new Mutex(true,"Local\\Y2Kable.StreamSender.Instance",out var first);
  if(!first){AllowSetForegroundWindow(uint.MaxValue);activate.Set();Shutdown();return;}
  exit=new(false,EventResetMode.AutoReset,"Local\\Y2Kable.StreamSender.Exit");
  Y2Kable.Layout.LowResolutionWindows.WatchDialogs();var window=new SenderWindow();MainWindow=window;window.Show();
  commands=new(){Interval=TimeSpan.FromMilliseconds(100)};commands.Tick+=(_,_)=>{if(exit.WaitOne(0)){window.ExitForUpdate();return;}if(activate.WaitOne(0))window.Restore();};commands.Start();
 }
 protected override void OnExit(ExitEventArgs e){commands?.Stop();exit?.Dispose();activate?.Dispose();instance?.Dispose();base.OnExit(e);}
}
