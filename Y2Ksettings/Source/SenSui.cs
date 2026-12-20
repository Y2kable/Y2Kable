using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.IO;
using System.Diagnostics;
using System.ComponentModel;
using System.Collections.Generic;
using System.Text;
using Microsoft.Win32;

namespace SenSui {
static class Trace {
 public static readonly string Folder=Path.Combine(AppPaths.Root,"SenSuiMargin");
 public static void Log(string message){try{Directory.CreateDirectory(Folder);File.AppendAllText(Path.Combine(Folder,"events.log"),DateTime.Now.ToString("s")+" "+message+Environment.NewLine);}catch{}}
 public static void Status(string message){try{Directory.CreateDirectory(Folder);File.WriteAllText(Path.Combine(Folder,"status.txt"),message);}catch{}}
}

class Native {
 [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
 public struct DD {public int cb;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string name;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string desc;public int flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string id;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string key;}
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern bool EnumDisplayDevices(string name,int index,ref DD dd,int flags);
 [DllImport("user32.dll")]public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
 [DllImport("user32.dll",SetLastError=true)]public static extern bool SetWindowDisplayAffinity(IntPtr w,uint affinity);
 [DllImport("user32.dll")]public static extern bool SetLayeredWindowAttributes(IntPtr w,uint color,byte alpha,uint flags);
 [DllImport("user32.dll",SetLastError=true)]public static extern bool SetWindowPos(IntPtr w,IntPtr after,int x,int y,int cx,int cy,uint flags);
 [DllImport("user32.dll")]public static extern IntPtr GetDC(IntPtr w);
 [DllImport("user32.dll")]public static extern int ReleaseDC(IntPtr w,IntPtr dc);
 [DllImport("gdi32.dll",SetLastError=true)]public static extern bool BitBlt(IntPtr dst,int x,int y,int width,int height,IntPtr src,int sx,int sy,uint rop);
 public delegate void WinEvent(IntPtr hook,uint ev,IntPtr window,int obj,int child,uint thread,uint time);
 [DllImport("user32.dll")]public static extern IntPtr SetWinEventHook(uint min,uint max,IntPtr module,WinEvent callback,uint process,uint thread,uint flags);
 [DllImport("user32.dll")]public static extern bool UnhookWinEvent(IntPtr hook);
 [DllImport("user32.dll")]public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")]public static extern IntPtr GetTopWindow(IntPtr w);
 [DllImport("user32.dll")]public static extern IntPtr GetWindow(IntPtr w,uint cmd);
 public static bool Above(IntPtr first,IntPtr second){for(IntPtr w=GetTopWindow(IntPtr.Zero);w!=IntPtr.Zero;w=GetWindow(w,2)){if(w==first)return true;if(w==second)return false;}return false;}

 public static bool IsSupported(string hardware,string friendly){string name=(hardware+" "+friendly).Replace(" ","").Replace("-","").ToUpperInvariant();return name.Contains("GSV0200")||name.Contains("HDMI4KDEV")||name.Contains("HJW1836")||name.Contains("MACROSILICON")||name.Contains("MARCOSILICON");}
 public static List<DisplayTarget> Targets(){
  List<DisplayTarget> result=new List<DisplayTarget>();
  for(int j=0;j<32;j++){DD d=new DD();d.cb=Marshal.SizeOf(d);if(!EnumDisplayDevices(null,j,ref d,0))break;if((d.flags&1)==0)continue;
   DD m=new DD();m.cb=Marshal.SizeOf(m);if(!EnumDisplayDevices(d.name,0,ref m,1))continue;
   string[] parts=(m.id??"").Split('#');string hardware=parts.Length>1?parts[1]:m.id;string friendly="";string key=parts.Length>2?parts[1]+"|"+parts[2]:d.name;
   if(parts.Length>2){try{using(RegistryKey registry=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\"+parts[1]+"\\"+parts[2]+@"\Device Parameters")){
    byte[] edid=registry==null?null:registry.GetValue("EDID") as byte[];
    if(edid!=null&&edid.Length>=128)foreach(int offset in new int[]{54,72,90,108})if(edid[offset]==0&&edid[offset+1]==0&&edid[offset+2]==0&&edid[offset+3]==0xfc&&edid[offset+4]==0){friendly=Encoding.ASCII.GetString(edid,offset+5,13).Trim('\0',' ','\r','\n');if(friendly.Length>0)break;}
   }}catch(Exception e){Trace.Log("Display name lookup: "+e.Message);}}
   if(friendly.Length==0)friendly=hardware??m.desc;
   foreach(Screen screen in Screen.AllScreens)if(screen.DeviceName==d.name)result.Add(new DisplayTarget{Key=key,DeviceName=d.name,Hardware=hardware,Name=friendly,Bounds=screen.Bounds,Primary=screen.Primary,Supported=IsSupported(hardware,friendly)});
  }return result;
 }
 public static DisplayTarget Target(){List<DisplayTarget> matches=Targets().FindAll(delegate(DisplayTarget t){return t.Supported;});if(matches.Count!=1)throw new Exception("Choose the CRT display in the display list.");return matches[0];}

}


class DisplayTarget {
 public string Key,DeviceName,Hardware,Name;public Rectangle Bounds;public bool Primary,Supported;
 public override string ToString(){return Name+" — "+Bounds.Width+" × "+Bounds.Height+(Primary?" (primary)":"");}
}
class Insets {
 public int Left=10,Right=0,Top=0,Bottom=0;
 public Rectangle Destination(Size size){if(Left<0||Right<0||Top<0||Bottom<0||size.Width-Left-Right<32||size.Height-Top-Bottom<32)throw new ArgumentException("Leave at least 32 pixels of picture width and height.");return new Rectangle(Left,Top,size.Width-Left-Right,size.Height-Top-Bottom);}
 public override string ToString(){return "Left="+Left+", Right="+Right+", Top="+Top+", Bottom="+Bottom;}
}
class Picture : Form {
 readonly Rectangle target; readonly Bitmap capture; readonly Bitmap output; readonly Graphics cg;readonly Graphics og;
 readonly Timer frames=new Timer();int frame=0;bool closing=false;DateTime retryAt=DateTime.MinValue;public Insets PaddingPixels=new Insets();public MarginRendering Rendering=MarginRendering.Sharp;public string Error=null;public int Frames {get{return frame;}}
 public int CaptureFailures=0;public int FaultsToInject=0;Native.WinEvent foregroundCallback;IntPtr foregroundHook;
 public Picture(Rectangle area) {
  target=area;AutoScaleMode=AutoScaleMode.None;FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;Bounds=area;TopMost=true;
  SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);
  capture=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb);output=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb);
  cg=Graphics.FromImage(capture);og=Graphics.FromImage(output);
  CaptureAndRender();frames.Interval=16;frames.Tick+=delegate{
   if(closing||DateTime.UtcNow<retryAt)return;
   try{if(FaultsToInject>0){FaultsToInject--;throw new Win32Exception("Injected capture failure for recovery test");}
    CaptureAndRender();if(Error!=null){Trace.Log("Capture recovered after "+CaptureFailures+" failures");Error=null;}if(!Visible)Show();Invalidate();
   }catch(Exception e){CaptureFailures++;if(Error!=e.Message)Trace.Log("Capture retry: "+e);Error=e.Message;retryAt=DateTime.UtcNow.AddMilliseconds(250);if(Visible)Hide();}
  };
 }
 protected override bool ShowWithoutActivation{get{return true;}}
 protected override CreateParams CreateParams {get{CreateParams p=base.CreateParams;p.ExStyle|=0x08000000|0x00000080|0x00080000|0x00000020;return p;}}
 protected override void OnHandleCreated(EventArgs e) {
  base.OnHandleCreated(e);Native.SetLayeredWindowAttributes(Handle,0,255,2);
  if(!Native.SetWindowDisplayAffinity(Handle,0x11))throw new Exception("Windows could not exclude the preview from its own capture ("+Marshal.GetLastWin32Error()+").");
 }
 protected override void OnShown(EventArgs e){base.OnShown(e);frames.Start();KeepAbove();
  if(foregroundHook==IntPtr.Zero){foregroundCallback=delegate{if(!closing&&Visible&&Error==null)KeepAbove();};foregroundHook=Native.SetWinEventHook(3,3,IntPtr.Zero,foregroundCallback,0,0,0);}
 }
 public void KeepAbove(){if(!closing&&IsHandleCreated&&Visible&&Error==null)Native.SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,0x0013);}
 void CaptureAndRender() {
  IntPtr source=Native.GetDC(IntPtr.Zero);if(source==IntPtr.Zero)throw new Win32Exception();
  IntPtr dest=IntPtr.Zero;
  try{dest=cg.GetHdc();if(!Native.BitBlt(dest,0,0,target.Width,target.Height,source,target.Left,target.Top,0x40CC0020))throw new Win32Exception();}
  finally{if(dest!=IntPtr.Zero)cg.ReleaseHdc(dest);Native.ReleaseDC(IntPtr.Zero,source);}
  MarginRenderer.Draw(og,capture,PaddingPixels,Rendering);
  frame++;

 }
 public Color SourcePixel(int x,int y){return capture.GetPixel(x,y);}public Color OutputPixel(int x,int y){return output.GetPixel(x,y);}
 protected override void OnPaint(PaintEventArgs e){if(!closing)e.Graphics.DrawImageUnscaled(output,0,0);}
 protected override void Dispose(bool disposing){if(disposing&&!closing){closing=true;frames.Stop();frames.Dispose();if(foregroundHook!=IntPtr.Zero)Native.UnhookWinEvent(foregroundHook);cg.Dispose();og.Dispose();capture.Dispose();output.Dispose();}base.Dispose(disposing);}
}



class MarginControl : Form {
 bool initialized=false; Picture picture;string activeKey=null;readonly Label status=new Label();readonly Timer clock=new Timer();readonly ComboBox displays=new ComboBox();readonly ComboBox rendering=new ComboBox();
 readonly NumericUpDown left=new NumericUpDown(),right=new NumericUpDown(),top=new NumericUpDown(),bottom=new NumericUpDown();
 readonly System.Threading.EventWaitHandle stopSignal;readonly NotifyIcon tray=new NotifyIcon();int checks=0;bool wanted=false,shutdown=false,refreshing=false;DateTime retryAt=DateTime.MinValue;string preferredKey="";
 readonly string settings=Path.Combine(Trace.Folder,"settings.txt");
 readonly string renderingSettings=Path.Combine(Trace.Folder,"rendering.txt");
 MarginRendering Rendering => rendering.SelectedIndex==1?MarginRendering.Smooth:MarginRendering.Sharp;
 Insets Values(){return new Insets{Left=(int)left.Value,Right=(int)right.Value,Top=(int)top.Value,Bottom=(int)bottom.Value};}
 DisplayTarget Selected(){return displays.SelectedItem as DisplayTarget;}
 public MarginControl(System.Threading.EventWaitHandle signal){
  stopSignal=signal;Text="Margin settings";ClientSize=new Size(510,560);StartPosition=FormStartPosition.Manual;Location=new Point(Screen.PrimaryScreen.WorkingArea.Left+70,Screen.PrimaryScreen.WorkingArea.Top+60);
  Font=new Font("Segoe UI",10);FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;
  Label title=new Label{Text="Fit the Windows desktop inside the screen",Font=new Font("Segoe UI",14),Location=new Point(20,16),Size=new Size(475,32)};Controls.Add(title);
  displays.DropDownStyle=ComboBoxStyle.DropDownList;displays.SetBounds(20,58,385,30);Controls.Add(displays);
  Button refresh=new Y2Button{Text="Refresh",Location=new Point(415,57),Size=new Size(75,30)};refresh.Click+=delegate{RefreshTargets();};Controls.Add(refresh);
  AddMargin("Black strip on left:",left,105,10);AddMargin("Black strip on right:",right,145,0);AddMargin("Black strip on top:",top,185,0);AddMargin("Black strip on bottom:",bottom,225,0);
  Controls.Add(new Label{Text="Picture rendering:",Location=new Point(20,269),Size=new Size(200,26)});
  rendering.Name="MarginRendering";rendering.DropDownStyle=ComboBoxStyle.DropDownList;rendering.SetBounds(230,265,260,30);
  rendering.Items.AddRange(new object[]{"Sharp","Smooth"});rendering.SelectedIndex=0;Controls.Add(rendering);
  Controls.Add(new Label{Text="Sharp avoids blended pixels; fine text may look uneven.\nFits the full desktop without changing the display signal.",Font=new Font("Segoe UI",9),Location=new Point(20,304),Size=new Size(475,44)});
  Button apply=new Y2Button{Text="Apply / Resume",Name="ApplyMargins",Location=new Point(20,360),Size=new Size(150,34)};apply.Click+=delegate{Apply();};Controls.Add(apply);
  Button off=new Y2Button{Name="RestoreDesktop",Text="Restore original desktop",Location=new Point(182,360),Size=new Size(235,34)};off.Click+=delegate{wanted=false;Stop("Off. Original picture visible.");};Controls.Add(off);
  status.Name="MarginStatus";status.SetBounds(20,408,475,50);Controls.Add(status);
  Controls.Add(new Label{Text="Mouse clicks can be offset by the margins.\nWindowed / borderless games work best; fullscreen may bypass it.",Font=new Font("Segoe UI",9),Location=new Point(20,466),Size=new Size(475,42)});
  LoadSettings();
  rendering.SelectedIndex=MarginRenderer.Load(renderingSettings)==MarginRendering.Smooth?1:0;
  rendering.SelectedIndexChanged+=delegate{
   if(picture!=null&&!picture.IsDisposed)picture.Rendering=Rendering;
   try{MarginRenderer.Save(renderingSettings,Rendering);}catch(Exception e){Trace.Log("Rendering save: "+e.Message);}
  };
  displays.SelectedIndexChanged+=delegate{if(refreshing)return;wanted=false;Stop("Click Apply / Resume to use this display.");};
  tray.Icon=SystemIcons.Application;tray.Text="Margin settings";tray.Visible=false;ContextMenuStrip menu=new ContextMenuStrip();menu.Items.Add("Show controls",null,delegate{Show();WindowState=FormWindowState.Normal;Activate();});menu.Items.Add("Turn off",null,delegate{wanted=false;Stop("Off. Original picture visible.");});menu.Items.Add("Exit",null,delegate{Close();});tray.ContextMenuStrip=menu;tray.DoubleClick+=delegate{Show();WindowState=FormWindowState.Normal;Activate();};
  CheckBox resume=new CheckBox{Text="Resume these margins when Y2Ksettings starts",AutoSize=true,Name="ResumeMargins",Location=new Point(20,520),Checked=File.Exists(Path.Combine(Trace.Folder,"resume.txt"))};Controls.Add(resume);resume.CheckedChanged+=delegate{Directory.CreateDirectory(Trace.Folder);if(resume.Checked)File.WriteAllText(Path.Combine(Trace.Folder,"resume.txt"),"enabled");else if(File.Exists(Path.Combine(Trace.Folder,"resume.txt")))File.Delete(Path.Combine(Trace.Folder,"resume.txt"));};Shown+=delegate{StartBackground();};
  clock.Interval=250;clock.Tick+=delegate{
   if(stopSignal.WaitOne(0)){Close();return;}if(shutdown)return;
   if(picture!=null&&!picture.IsDisposed){picture.KeepAbove();status.Text=picture.Error==null?"On — "+Values()+"\nRestore original desktop removes these margins. Closing Settings keeps this active.":"Capture interrupted; retrying automatically.";}
   if(++checks%(wanted?4:20)==0){RefreshTargets();DisplayTarget selected=Selected();
    if(picture!=null&&!picture.IsDisposed&&(selected==null||selected.Key!=activeKey||selected.Bounds!=picture.Bounds))Stop("Display changed; waiting to reconnect.");
    if(wanted&&(picture==null||picture.IsDisposed)&&DateTime.UtcNow>=retryAt&&selected!=null)Apply();
    Trace.Status("Version=4\nTime="+DateTime.Now.ToString("s")+"\nWanted="+wanted+"\nDisplay="+(selected==null?"none":selected.Name)+"\nOverlay="+(picture!=null&&!picture.IsDisposed)+"\nFrames="+(picture==null?0:picture.Frames)+"\nCaptureFailures="+(picture==null?0:picture.CaptureFailures)+"\nMargins="+Values()+"\nRendering="+Rendering+"\nStatus="+status.Text);
   }
  };
 }
 internal void StartBackground(){if(initialized)return;initialized=true;wanted=false;RefreshTargets();status.Text="Choose a display, then Apply / Resume.";clock.Start();if(File.Exists(Path.Combine(Trace.Folder,"resume.txt"))&&!AppPaths.Testing)Apply();}
 void AddMargin(string label,NumericUpDown input,int y,int initial){Controls.Add(new Label{Text=label,Location=new Point(20,y+4),Size=new Size(200,26)});input.Minimum=0;input.Maximum=2000;input.Value=initial;input.SetBounds(230,y,85,30);Controls.Add(input);Controls.Add(new Label{Text="pixels",Location=new Point(330,y+4),Size=new Size(70,25)});input.ValueChanged+=delegate{if(refreshing)return;try{Insets v=Values();if(picture!=null&&!picture.IsDisposed){v.Destination(picture.ClientSize);picture.PaddingPixels=v;}SaveSettings();}catch(Exception e){wanted=false;Stop(e.Message);}};}
 void RefreshTargets(){string key=Selected()==null?preferredKey:Selected().Key;List<DisplayTarget> available=Native.Targets();DisplayTarget pick=available.Find(delegate(DisplayTarget t){return t.Key==key;});if(pick==null&&string.IsNullOrEmpty(key)){List<DisplayTarget> known=available.FindAll(delegate(DisplayTarget t){return t.Supported;});if(known.Count==1)pick=known[0];}
  string oldSignature="";foreach(DisplayTarget t in displays.Items)oldSignature+=t.Key+t.Bounds.ToString()+t.Name;string signature="";foreach(DisplayTarget t in available)signature+=t.Key+t.Bounds.ToString()+t.Name;
  if(oldSignature==signature)return;
  refreshing=true;try{displays.Items.Clear();foreach(DisplayTarget t in available)displays.Items.Add(t);displays.SelectedIndex=pick==null?-1:available.IndexOf(pick);}finally{refreshing=false;}
 }
 void Apply(){if(AppPaths.Testing)return;if(Process.GetProcessesByName("SenSui Margin").Length>0){status.Text="Exit the original margin utility before enabling this copy.";return;}wanted=true;Stop("");retryAt=DateTime.UtcNow.AddSeconds(1);try{DisplayTarget t=Selected();if(t==null)throw new Exception("Choose the CRT display above.");Insets v=Values();v.Destination(t.Bounds.Size);picture=new Picture(t.Bounds);picture.PaddingPixels=v;picture.Rendering=Rendering;activeKey=t.Key;picture.Show();SaveSettings();status.Text="On — "+v;}catch(Exception e){Trace.Log("Reconnect: "+e.Message);Stop(e.Message);}}
 void Stop(string message){Picture old=picture;picture=null;activeKey=null;if(old!=null&&!old.IsDisposed)old.Dispose();status.Text=message;}
 void LoadSettings(){refreshing=true;try{if(!File.Exists(settings))return;foreach(string line in File.ReadAllLines(settings)){string[] p=line.Split(new char[]{'='},2);if(p.Length!=2)continue;int number;if(p[0]=="Target")preferredKey=p[1];else if(int.TryParse(p[1],out number)&&number>=0&&number<=2000){if(p[0]=="Left")left.Value=number;if(p[0]=="Right")right.Value=number;if(p[0]=="Top")top.Value=number;if(p[0]=="Bottom")bottom.Value=number;}}}catch(Exception e){Trace.Log("Settings load: "+e.Message);}finally{refreshing=false;}}
 void SaveSettings(){try{Directory.CreateDirectory(Trace.Folder);DisplayTarget t=Selected();if(t!=null)preferredKey=t.Key;Insets v=Values();File.WriteAllLines(settings,new string[]{"Target="+preferredKey,"Left="+v.Left,"Right="+v.Right,"Top="+v.Top,"Bottom="+v.Bottom});}catch(Exception e){Trace.Log("Settings save: "+e.Message);}}
 void Cleanup(){if(shutdown)return;shutdown=true;wanted=false;clock.Stop();clock.Dispose();Stop("");tray.Visible=false;tray.Dispose();Trace.Status("Version=4\nStopped=true");Trace.Log("Closed cleanly");} protected override void OnFormClosed(FormClosedEventArgs e){Cleanup();base.OnFormClosed(e);} protected override void Dispose(bool disposing){if(disposing)Cleanup();base.Dispose(disposing);}
}

}
