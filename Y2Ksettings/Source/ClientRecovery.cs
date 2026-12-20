using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class ClientRecovery
{
    internal static bool IsClient(string path) => File.Exists(path) && Path.GetFileName(path).Equals("Y2Kable.Client.exe",StringComparison.OrdinalIgnoreCase);
    internal static void Build(TabPage page,FlowLayoutPanel panel)
    {
        MapperForm.Note(panel,"Client PC",15);
        MapperForm.Note(panel,"Retry this PC's connection without erasing its saved connection.");
        var status=MapperForm.Note(panel,"");
        bool busy=false;
        Button? reset=null;
        CheckBox offline=new(){Text="Offline Mode",AutoSize=true,Enabled=false,CheckState=CheckState.Indeterminate,AutoCheck=false};
        TextBox pin=new(){PlaceholderText="Host PIN",UseSystemPasswordChar=true,Width=110,MaxLength=64,AccessibleName="Host PIN"};
        reset=MapperForm.ActionButton(panel,"Local Refresh",async()=>{
            if(busy||AppPaths.Testing)return;
            SetBusy(true);status.Text="Refreshing this PC…";
            try{status.Text=await ResetAsync(ViewerSettings.SelectedPath);}
            catch(Exception ex){status.Text=ex.Message;}
            finally{SetBusy(false);}
        });
        MapperForm.Note(panel,"Offline Mode",15);
        MapperForm.Note(panel,"Internet Archive channels play available local media only. Internet Archive filler is skipped on all channels. Enter your Host PIN to change this for everyone.");
        var line=new FlowLayoutPanel{AutoSize=true,WrapContents=true};panel.Controls.Add(line);
        line.Controls.Add(pin);
        line.Controls.Add(offline);
        void SetBusy(bool value){
            busy=value;
            reset.Enabled=pin.Enabled=!busy&&IsClient(ViewerSettings.SelectedPath);
            offline.Enabled=reset.Enabled&&offline.CheckState!=CheckState.Indeterminate;
        }
        async Task Refresh(){
            if(busy||AppPaths.Testing)return;
            SetBusy(true);
            offline.CheckState=CheckState.Indeterminate;
            try{
                if(!IsClient(ViewerSettings.SelectedPath)){status.Text="Available on client PCs only.";return;}
                status.Text="Checking Offline Mode…";
                var state=await ResetAsync(ViewerSettings.SelectedPath,readOnly:true);
                if(state is not ("on" or "off"))throw new IOException("Could not read Offline Mode.");
                offline.CheckState=state=="on"?CheckState.Checked:CheckState.Unchecked;
                status.Text="";
            }catch(Exception ex){status.Text=ex.Message;}
            finally{SetBusy(false);}
        }
        offline.Click+=async(_,_)=>{
            if(busy||AppPaths.Testing)return;
            if(pin.Text.Length==0){status.Text="Enter the Host PIN.";pin.Focus();return;}
            var enabled=!offline.Checked;
            var secret=pin.Text;pin.Clear();SetBusy(true);
            try{
                status.Text="Waiting for the Host…";
                status.Text=await ResetAsync(ViewerSettings.SelectedPath,secret,enabled);
                offline.Checked=enabled;
            }catch(Exception ex){
                SetBusy(false);
                await Refresh();
                status.Text=ex.Message;
            }finally{SetBusy(false);}
        };
        page.VisibleChanged+=async(_,_)=>{if(page.Visible)await Refresh();};
        if(page.Visible)_=Refresh();
    }
    internal static async Task<string> ResetAsync(string path,string? pin=null,bool? enabled=null,bool readOnly=false)
    {
        if(!IsClient(path))throw new InvalidOperationException("This reset is for a Y2Kable client PC only.");
        int? id=null;
        foreach(var p in Process.GetProcessesByName("Y2Kable.Client"))using(p){
            try{if(string.Equals(p.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase)){
                if(id!=null)throw new InvalidOperationException("More than one copy of this client is running. Close the extra copy first.");
                id=p.Id;
            }}catch(System.ComponentModel.Win32Exception){}catch(InvalidOperationException)when(p.HasExited){}
        }
        if(id is null){
            if(pin!=null||readOnly)throw new IOException("Open your connected Y2Kable Client, then try again.");
            Process.Start(new ProcessStartInfo(path){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(path)!});
            return "Client opened. It will reconnect using its saved connection.";
        }
        if(pin!=null||readOnly)return await SendCommandAsync("Y2Kable.Settings."+id.Value,pin,enabled,readOnly);
        await SendResetAsync("Y2Kable.Settings."+id.Value);
        return "Reset requested. The client will retry its saved connection.";
    }
    internal static async Task SendResetAsync(string pipeName)=>await SendCommandAsync(pipeName,null);
    internal static async Task<string> SendCommandAsync(string pipeName,string? pin,bool? enabled=null,bool readOnly=false)
    {
        using var timeout=new CancellationTokenSource(pin==null?TimeSpan.FromSeconds(6):TimeSpan.FromMinutes(5));
        using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
        try{
            await pipe.ConnectAsync(timeout.Token);
            using var reader=new StreamReader(pipe,leaveOpen:true);
            using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};
            var request=readOnly ? JsonSerializer.Serialize(new{command="offline-mode-status"}) :
                pin is null ? JsonSerializer.Serialize(new{command="reset"}) :
                JsonSerializer.Serialize(new{command="offline-mode",pin,enabled=enabled??throw new ArgumentException("Select On or Off.")});
            await writer.WriteLineAsync(request.AsMemory(),timeout.Token);
            var response=await reader.ReadLineAsync(timeout.Token);
            if(response is null)throw new IOException("The client closed before acknowledging the reset.");
            using var json=JsonDocument.Parse(response);
            if(!json.RootElement.TryGetProperty("ok",out var ok)||ok.ValueKind!=JsonValueKind.True)
                throw new IOException(json.RootElement.TryGetProperty("error",out var error)?error.GetString():"The client could not reset its connection.");
            return json.RootElement.TryGetProperty("message",out var message)?message.GetString()??"Complete.":"Complete.";
        }catch(OperationCanceledException){throw new IOException("The client did not respond. Close and reopen Y2Kable, then try again.");}
    }
}
