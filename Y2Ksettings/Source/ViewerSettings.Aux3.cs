using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Text.Json;
using Y2Kable.LanStream;
internal static partial class ViewerSettings {
 static void BuildAux3(FlowLayoutPanel panel){
  MapperForm.Note(panel,"AUX 3 · LAN video streaming",15);
  var status=MapperForm.Note(panel,"");var details=MapperForm.Note(panel,"");
  void Refresh(){try{var path=Path.Combine(LocalRoot,"aux3-status.json");
   if(!File.Exists(path)){status.Text="Offline · open Y2Kable to make this receiver available.";details.Text="";return;}
   using var doc=JsonDocument.Parse(File.ReadAllText(path));var updated=doc.RootElement.GetProperty("Updated").GetDateTimeOffset();
   if(DateTimeOffset.UtcNow-updated>TimeSpan.FromSeconds(5)){status.Text="Offline · open Y2Kable to make this receiver available.";details.Text="";return;}
   var state=doc.RootElement.GetProperty("Status");status.Text="Online · "+state.GetProperty("Detail").GetString();
   string name=state.GetProperty("StreamName").GetString()??"";details.Text=name.Length>0?"Stream: "+name:"No stream selected.";
  }catch(IOException){status.Text="Checking receiver status…";}catch(JsonException){status.Text="Checking receiver status…";}catch(UnauthorizedAccessException){status.Text="Receiver status could not be read.";}}
  MapperForm.Note(panel,"Choose this PC once in Stream Sender. It remembers your selection and reconnects automatically. Select AUX 3 here to watch. Leaving AUX 3 pauses the stream. F8 uses your existing Screen Fit values. The game controller stays connected to the sending PC.");
  var timer=new System.Windows.Forms.Timer{Interval=1000};timer.Tick+=(_,_)=>Refresh();panel.Disposed+=(_,_)=>{timer.Stop();timer.Dispose();};Refresh();timer.Start();
 }
 static void BuildAux3KidMode(FlowLayoutPanel panel){
  MapperForm.Note(panel,"Kid Mode",15);
  var hide=new CheckBox{Text="Hide AUX 3 in Kid Mode",AutoSize=true,ForeColor=Color.White};
  var status=MapperForm.Note(panel,"");try{hide.Checked=ReceiverOptions.Load(LocalRoot).HideInKidMode;}catch(Exception ex){status.Text=ex.Message;}
  panel.Controls.Add(hide);hide.CheckedChanged+=(_,_)=>{try{(ReceiverOptions.Load(LocalRoot) with{HideInKidMode=hide.Checked}).Save(LocalRoot);status.Text="Saved.";}catch(Exception ex){status.Text=ex.Message;}};
 }
}
