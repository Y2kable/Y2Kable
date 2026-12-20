using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal static class LowResolutionForms
{
    internal static void Attach(Form form)
    {
        form.MinimumSize=new Size(400,280);
        form.Load+=(_,_)=>Constrain(form,Screen.FromControl(form).WorkingArea);
        form.DpiChanged+=(_,_)=>Constrain(form,Screen.FromControl(form).WorkingArea);
        var wheel=new WheelRouter(form);Application.AddMessageFilter(wheel);
        form.Disposed+=(_,_)=>Application.RemoveMessageFilter(wheel);
    }
    internal static void Constrain(Form form,Rectangle work)
    {
        form.MinimumSize=new Size(Math.Min(400,work.Width),Math.Min(280,work.Height));
        if(form.WindowState!=FormWindowState.Normal)return;
        form.Size=new Size(Math.Min(form.Width,work.Width),Math.Min(form.Height,work.Height));
        form.Location=new Point(Math.Clamp(form.Left,work.Left,work.Right-form.Width),Math.Clamp(form.Top,work.Top,work.Bottom-form.Height));
    }
    internal static Panel Scroll(Control parent,Control content,int minimumWidth=0,int minimumHeight=0)
    {
        parent.Controls.Remove(content);
        var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Name="AccessiblePageScroll",BackColor=parent.BackColor};
        content.Dock=DockStyle.None;content.Location=Point.Empty;
        scroll.Controls.Add(content);parent.Controls.Add(scroll);
        void Fit(){content.Size=new Size(Math.Max(minimumWidth,scroll.ClientSize.Width),Math.Max(minimumHeight,scroll.ClientSize.Height));}
        scroll.ClientSizeChanged+=(_,_)=>Fit();Fit();return scroll;
    }
    internal static void FitColumn(FlowLayoutPanel panel)
    {
        int width=Math.Max(100,panel.ClientSize.Width-panel.Padding.Horizontal-20);
        foreach(Control c in panel.Controls) {
            if(c is Label || c is CheckBox || c is RadioButton || c is Button)c.MaximumSize=new Size(width,0);
            if(c is ComboBox || c is TextBoxBase || c is FlowLayoutPanel || c is Button)c.Width=Math.Min(600,width);
            if(c is FlowLayoutPanel child){if(child.FlowDirection==FlowDirection.LeftToRight||child.FlowDirection==FlowDirection.RightToLeft)child.WrapContents=true;child.MaximumSize=new Size(width,0);FitColumn(child);}
        }
    }
    internal static void UpdateExtent(FlowLayoutPanel panel)
    {
        if(!panel.AutoScroll)return;
        panel.PerformLayout();
        int bottom=panel.Controls.Cast<Control>().Where(c=>c.Visible).Select(c=>c.Bottom+c.Margin.Bottom-panel.AutoScrollPosition.Y).DefaultIfEmpty(0).Max();
        var minimum=new Size(0,bottom+panel.Padding.Bottom+8);
        if(panel.AutoScrollMinSize!=minimum)panel.AutoScrollMinSize=minimum;
    }
    sealed class WheelRouter(Form form):IMessageFilter
    {
        public bool PreFilterMessage(ref Message message)
        {
            if(message.Msg!=0x020A || !form.Enabled)return false;
            var c=Control.FromChildHandle(message.HWnd);if(c?.FindForm()!=form)return false;
            // Lists and sliders retain their own wheel behavior. Otherwise route
            // wheel input from native fields to the nearest scrolling page.
            if(c is ListView || c is TrackBar || c is ComboBox {DroppedDown:true})return false;
            for(var p=c?.Parent;p!=null;p=p.Parent)if(p is ScrollableControl sc && sc.AutoScroll && sc.VerticalScroll.Visible){
                int delta=unchecked((short)(message.WParam.ToInt64()>>16));int y=-sc.AutoScrollPosition.Y;
                int maximum=Math.Max(0,sc.DisplayRectangle.Height-sc.ClientSize.Height);
                int lines=SystemInformation.MouseWheelScrollLines;if(lines==0)return false;
                int step=lines<0?sc.ClientSize.Height:lines*sc.Font.Height;
                int next=Math.Clamp(y-Math.Sign(delta)*step,0,maximum);
                if(next==y)continue;sc.AutoScrollPosition=new Point(-sc.AutoScrollPosition.X,next);return true;
            }
            return false;
        }
    }
}
