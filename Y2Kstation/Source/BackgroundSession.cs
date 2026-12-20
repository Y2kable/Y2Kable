using System;
using System.Diagnostics;
using System.IO;

namespace Y2Kstation {
public sealed class AwayTimer {
 public const double LimitSeconds=300;
 double since=-1;
 public double SecondsAway {get;private set;}
 public bool Update(bool active,double now){if(active){since=-1;SecondsAway=0;return false;}if(since<0)since=now;SecondsAway=Math.Max(0,now-since);return SecondsAway>=LimitSeconds;}
}
public sealed class BackgroundSession : IDisposable {
 readonly SessionProcesses game=new SessionProcesses();readonly SessionAudio audio=new SessionAudio();
 readonly Stopwatch clock=Stopwatch.StartNew();readonly AwayTimer away=new AwayTimer();
 readonly uint station=(uint)Process.GetCurrentProcess().Id;readonly string logPath;
 LaunchDisplay launchDisplay;double nextPoll,nextScan,closingSince,handoffUntil;bool closing,disposed,rootExitSeen,handoffTried,overlay,closeStation=true;IntPtr launchHandle;string lastFailure="";
 public bool Background {get;private set;}
 public bool GameAlive {get{if(!rootExitSeen&&launchHandle!=IntPtr.Zero&&Launcher.WaitForSingleObject(launchHandle,0)==0){game.Discover();rootExitSeen=true;}return game.Alive;}}
 public bool Closing {get{return closing;}}
 public string Warning="";
 public event Action Expired;
 public event Action GameClosed;
 public bool OwnsGameForeground {get{return !overlay&&!closing&&game.Contains(Native.ForegroundProcess());}} public bool OwnsForeground {get{uint pid=Native.ForegroundProcess();return pid==station||game.Contains(pid);}}
 public void SetOverlay(bool value){overlay=value;nextPoll=0;}
 public BackgroundSession(string root){logPath=Path.Combine(root,"session.log");}
 public void Attach(IntPtr handle,long earliest){Attach(handle,earliest,null);}
 public void Attach(IntPtr handle,long earliest,LaunchMonitor monitor){game.Dispose();rootExitSeen=false;launchHandle=handle;game.Attach(handle,earliest);launchDisplay=monitor==null?null:new LaunchDisplay(monitor,game.Contains,Log);nextScan=0;Log("Attached game: "+Native.GetProcessId(handle));}
 public void ReleaseGame(){launchDisplay=null;overlay=false;game.Dispose();launchHandle=IntPtr.Zero;audio.Restore();}
 public void ReturnToGame(){overlay=false;audio.Restore();Background=false;Sounds.Suppressed=false;away.Update(true,clock.Elapsed.TotalSeconds);game.Activate();}
 public void CloseOwnedGame(string reason,bool exitStation=true){
  if(disposed)return;if(closing){closeStation|=exitStation;return;}
  game.Discover();closeStation=exitStation;closing=true;closingSince=clock.Elapsed.TotalSeconds;Background=true;Sounds.Suppressed=true;Sounds.Stop();Log(reason);
  try{audio.Mute(pid=>pid==station||game.Contains(pid));}catch(Exception e){Failure("Could not mute closing session: "+e.Message);}
  game.CloseQuietly();
 }
 void Log(string message){try{if(File.Exists(logPath)&&new FileInfo(logPath).Length>256*1024)File.WriteAllText(logPath,"");File.AppendAllText(logPath,DateTime.Now.ToString("s")+" "+message+Environment.NewLine);}catch{}}
 void Failure(string message){if(lastFailure!=message){Warning=message;lastFailure=message;Log(message);}}
 public void Pulse(){
  if(disposed)return;double now=clock.Elapsed.TotalSeconds;if(now<nextPoll)return;nextPoll=now+.125;
  if(now>=nextScan){game.Discover();nextScan=now+1;}
  if(closing){game.HideWindows();if(!game.Alive||now-closingSince>=3){try{game.Terminate();}catch(Exception e){Failure(e.Message);}if(game.Alive){closingSince=now-2;return;}Log("Owned game shutdown complete.");if(closeStation){Dispose();if(Expired!=null)Expired();}else{closing=false;ReleaseGame();Background=false;Sounds.Suppressed=false;away.Update(true,now);if(GameClosed!=null)GameClosed();}}return;}
  if(launchDisplay!=null&&!overlay)launchDisplay.Pulse();
  uint foreground=Native.ForegroundProcess();
  bool active=foreground==station||game.Contains(foreground)||(launchHandle!=IntPtr.Zero&&Launcher.WaitForSingleObject(launchHandle,0)==258&&foreground==Native.GetProcessId(launchHandle));
  if(foreground!=0){handoffTried=false;handoffUntil=0;}
  bool expired=away.Update(active,now);
  if(active){
   if(overlay){Background=false;Sounds.Suppressed=false;try{audio.Mute(pid=>game.Contains(pid));game.Pause();}catch(Exception e){Failure("Game menu pause unavailable: "+e.Message);}return;}
   game.Resume();audio.Restore();if(Background){Background=false;Sounds.Suppressed=false;Log("Returned; timer reset, game resumed.");}return;
  }
  bool changed=!Background;Background=true;Sounds.Suppressed=true;if(changed){Sounds.Stop();Log("Away; muting and pausing.");}
  // Refresh while away to catch new audio endpoints/sessions and child processes.
  if(changed||now>=nextAudio){nextAudio=now+1;try{audio.Mute(pid=>pid==station||game.Contains(pid));}catch(Exception e){Failure("Could not mute this session: "+e.Message);}}
  // Windows clears the foreground handle during Alt+Tab, and waits for the new
  // GUI to acknowledge activation. Give it one bounded chance to respond. Audio
  // stays muted and the away timer keeps running until owned focus is confirmed.
  // A null foreground on a locked desktop must not leave a game running forever.
  if(foreground==0&&!handoffTried&&game.Alive){handoffTried=true;handoffUntil=now+.25;game.Resume();}
  if(now>=handoffUntil)try{game.Pause();}catch(Exception e){Failure("Background pause unavailable: "+e.Message);}
  if(expired)CloseOwnedGame("Five-minute deadline; closing owned game.");
 }
 double nextAudio;
 public void Dispose(){if(disposed)return;disposed=true;game.Dispose();audio.Dispose();Sounds.Suppressed=false;}
}
}
