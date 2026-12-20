namespace Y2KableUpdater;

// Shared updater layout and mouse-wheel routing. Each window handles its own installation and
// recovery.
internal static class UpdaterLayout
{
    internal static UpdaterScrollPanel CreateContent(Form form, TableLayoutPanel body)
    {
        var scroll=new UpdaterScrollPanel {Name="UpdaterScroll",Dock=DockStyle.Fill,
            AutoScroll=true,TabStop=false,BackColor=form.BackColor};
        body.Name="UpdaterContent";body.Dock=DockStyle.Top;
        body.AutoSize=true;body.AutoSizeMode=AutoSizeMode.GrowAndShrink;
        body.Margin=Padding.Empty;body.Padding=new Padding(12,8,12,8);
        body.ColumnCount=1;body.RowCount=7;
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<7;i++)body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles[6]=new RowStyle(SizeType.Percent,100);
        scroll.Controls.Add(body);form.Controls.Add(scroll);
        // Restrict the auto-sized table to the viewport width, allowing rows to
        // grow vertically instead of creating an off-screen right-hand column.
        void FitWidth() {
            int width=Math.Max(1,scroll.ClientSize.Width);
            if(body.MaximumSize.Width!=width)body.MaximumSize=new Size(width,0);
            if(body.MinimumSize.Height!=scroll.ClientSize.Height)body.MinimumSize=new Size(0,scroll.ClientSize.Height);
        }
        scroll.ClientSizeChanged+=(_,_)=>FitWidth();FitWidth();
        form.Load+=(_,_)=>ConstrainInitialBounds(form,Screen.FromControl(form).WorkingArea);
        var wheel=new WheelRouter(form,scroll);Application.AddMessageFilter(wheel);
        form.Disposed+=(_,_)=>Application.RemoveMessageFilter(wheel);
        return scroll;
    }

    internal static void ConstrainInitialBounds(Form form,Rectangle work)
    {
        // WorkingArea excludes the taskbar, including custom taskbars. Apply
        // after automatic DPI scaling so the physical window fits the screen.
        form.MinimumSize=new Size(Math.Min(form.MinimumSize.Width,work.Width),Math.Min(form.MinimumSize.Height,work.Height));
        var size=new Size(Math.Min(form.Width,work.Width),Math.Min(form.Height,work.Height));
        form.StartPosition=FormStartPosition.Manual;
        form.Bounds=new Rectangle(work.X+(work.Width-size.Width)/2,work.Y+(work.Height-size.Height)/2,size.Width,size.Height);
    }

    internal static void Wrap(Label label,Padding? padding=null)
    {
        label.AutoSize=true;label.Dock=DockStyle.Top;label.Margin=Padding.Empty;
        label.Padding=padding??Padding.Empty;label.UseMnemonic=false;
    }

    internal static FlowLayoutPanel Footer(Form form)
    {
        var footer=new FlowLayoutPanel {Name="UpdaterActions",Dock=DockStyle.Bottom,
            AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=true,
            FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(8,6,8,8),Margin=Padding.Empty,
            BackColor=form.BackColor};
        form.Controls.Add(footer);return footer;
    }

    sealed class WheelRouter(Form form,UpdaterScrollPanel scroll):IMessageFilter
    {
        public bool PreFilterMessage(ref Message message)
        {
            const int MouseWheel=0x020A;
            if(message.Msg!=MouseWheel || form.IsDisposed || !form.Enabled || !scroll.VerticalScroll.Visible)return false;
            if(Control.FromChildHandle(message.HWnd)?.FindForm()!=form)return false;
            long point=message.LParam.ToInt64();
            var screenPoint=new Point(unchecked((short)point),unchecked((short)(point>>16)));
            if(!scroll.RectangleToScreen(scroll.ClientRectangle).Contains(screenPoint))return false;
            int delta=unchecked((short)(message.WParam.ToInt64()>>16));
            // Native edit fields otherwise swallow the wheel. When the outer
            // page reaches its end, leave the message for a scrollable log.
            return scroll.ScrollWheel(delta);
        }
    }
}

internal sealed class UpdaterScrollPanel:Panel
{
    int wheelRemainder;
    internal bool ScrollWheel(int delta)
    {
        if(!VerticalScroll.Visible || delta==0)return false;
        int current=-AutoScrollPosition.Y;
        int maximum=Math.Max(0,DisplayRectangle.Height-ClientSize.Height);
        if(delta>0 && current==0 || delta<0 && current>=maximum)return false;
        int lines=SystemInformation.MouseWheelScrollLines;
        if(lines==0)return false;
        wheelRemainder+=delta;int notches=wheelRemainder/120;wheelRemainder%=120;
        if(notches==0)return true;
        int step=lines<0?ClientSize.Height:Math.Max(1,lines)*Font.Height;
        AutoScrollPosition=new Point(0,Math.Clamp(current-notches*step,0,maximum));
        return true;
    }
}
