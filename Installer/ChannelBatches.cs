namespace Y2Kable.Installer;

// The selection belongs to the whole inventory. Only create controls for the
// first batch and the batches that the viewport is about to reach.
internal sealed class ChannelBatches
{
    const int BatchSize=15;
    readonly ScrollableControl viewport;
    Action<int,int>? append;
    int count,shown;
    bool queued;
    Control? anchor;

    internal ChannelBatches(ScrollableControl viewport)
    {
        this.viewport=viewport;
        viewport.Scroll+=(_,_)=>Queue();
        viewport.SizeChanged+=(_,_)=>Queue();
        viewport.VisibleChanged+=(_,_)=>Queue();
    }

    internal void Reset()
    {
        if(anchor!=null)anchor.LocationChanged-=Moved;
        anchor=null;
        append=null;
        shown=count=0;
    }

    internal void Start(int total,Action<int,int> add)
    {
        Reset();
        count=total;
        append=add;
        Next();
        if(shown>=count)return;
        // AutoScrollPosition, focus navigation and mouse-wheel scrolling can
        // move child windows without raising the scrollbar's Scroll event.
        anchor=viewport.Controls[0];
        anchor.LocationChanged+=Moved;
        Queue();
    }

    void Moved(object? sender,EventArgs e)=>Queue();

    void Next()
    {
        int first=shown;
        shown=Math.Min(count,shown+BatchSize);
        append!(first,shown);
        if(shown==count)Reset();
    }

    void Queue()
    {
        if(queued || append==null || !viewport.Visible || !viewport.IsHandleCreated || viewport.Disposing)return;
        queued=true;
        viewport.BeginInvoke(new Action(()=>{
            queued=false;
            if(append==null || viewport.IsDisposed || viewport.Disposing || !viewport.Visible)return;
            // Wait for WinForms to finish scrolling and measuring wrapped text.
            var bounds=viewport.DisplayRectangle;
            if(bounds.Bottom-viewport.ClientSize.Height>viewport.LogicalToDeviceUnits(180))return;
            Next();
            Queue(); // A tall window may need another batch to fill it.
        }));
    }
}
