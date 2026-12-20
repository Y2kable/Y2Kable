using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using Y2Kable.Core;
using Y2Kable.Shared;

internal static class StreamsPage
{
    internal static void Build(TabPage page)
    {
        var host=new ElementHost{Dock=DockStyle.Fill};page.Controls.Add(host);
        StreamsManagerView? view=null;string? target=null;Form? owner=null;
        void Refresh()
        {
            var visible=page.Visible&&page.FindForm()?.Visible==true;
            if(!visible){view?.SetActive(false);return;}
            var selected=ViewerSettings.SelectedPath;
            if(view is null||target!=selected)
            {
                view?.Dispose();target=selected;
                var client=ClientRecovery.IsClient(selected);
                Func<StreamsRequest,Task<StreamsSnapshot>> send;
                if(client){var connection=new StreamsClientConnection(ViewerSettings.ViewerRoot(selected,PortableDataPaths.LocalData()));send=r=>connection.SendAsync(r);}
                else send=r=>Task.Run(()=>{
                    if(string.IsNullOrWhiteSpace(selected))throw new IOException("Choose this PC’s Y2Kable application on the Setup page first.");
                    var config=Y2KableRuntimeConfig.ResolveFilePath(Path.GetDirectoryName(selected),PortableDataPaths.LocalData());
                    if(!File.Exists(config))throw new IOException("The host setup could not be found. Check the Y2Kable application selected on the Setup page.");
                    return new StreamsLibrary(Path.GetDirectoryName(config)).Apply(r);
                });
                view=new StreamsManagerView(send,client){NativeOwner=()=>page.FindForm()?.Handle??IntPtr.Zero};host.Child=view;
            }
            view.SetActive(true);
            if(owner is null&&page.FindForm() is Form form){owner=form;form.VisibleChanged+=(_,_)=>{if(!form.Visible){view?.LockAccess();view?.SetActive(false);}else Refresh();};form.FormClosed+=(_,_)=>view?.Dispose();}
        }
        page.VisibleChanged+=(_,_)=>Refresh();page.Disposed+=(_,_)=>view?.Dispose();
    }
}
