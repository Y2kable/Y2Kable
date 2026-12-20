using System.Drawing.Drawing2D;
namespace Y2Kable.Uninstall;
internal static class Y2Appearance {
 internal static readonly Color Panel=Color.FromArgb(52,58,64),Silver=Color.FromArgb(201,207,209),Blue=Color.FromArgb(23,59,104),Line=Color.FromArgb(89,97,104);
    internal static GraphicsPath Round(Rectangle r,int radius)
    {
        var path=new GraphicsPath();int d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
        path.AddArc(r.Left,r.Top,d,d,180,90);path.AddArc(r.Right-d,r.Top,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);path.AddArc(r.Left,r.Bottom-d,d,d,90,90);path.CloseFigure();return path;
    }
}
internal sealed class Y2Button:Button
{
    internal bool Primary=false;
    bool over;
    public Y2Button(){FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;UseVisualStyleBackColor=false;Cursor=Cursors.Hand;BackColor=Y2Appearance.Silver;ForeColor=Color.Black;Font=new Font("Arial",9,FontStyle.Bold);SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);}
    public override Size GetPreferredSize(Size proposedSize){var size=MaximumSize.Width>0?TextRenderer.MeasureText(Text,Font,new Size(Math.Max(20,MaximumSize.Width-32),0),TextFormatFlags.WordBreak):TextRenderer.MeasureText(Text,Font);return new Size(Math.Max(MinimumSize.Width,size.Width+32),Math.Max(MinimumSize.Height,Math.Max(36,size.Height+14)));}
    protected override void OnMouseEnter(EventArgs e){over=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){over=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnPaint(PaintEventArgs e){
        e.Graphics.Clear(Parent?.BackColor??Y2Appearance.Panel);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        var bounds=new Rectangle(1,1,Math.Max(2,Width-3),Math.Max(2,Height-3));using var shape=Y2Appearance.Round(bounds,13);
        var color=Primary?Y2Appearance.Blue:Y2Appearance.Silver;if(over&&Enabled)color=ControlPaint.Light(color,.18f);if(!Enabled)color=Y2Appearance.Line;
        using var fill=new SolidBrush(color);using var border=new Pen(Color.FromArgb(20,24,27),2);e.Graphics.FillPath(fill,shape);e.Graphics.DrawPath(border,shape);
        TextRenderer.DrawText(e.Graphics,Text,Font,Rectangle.Inflate(ClientRectangle,-8,-3),Enabled?(Primary?Color.White:Color.Black):Color.FromArgb(185,190,193),TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(ClientRectangle,-6,-6));
    }
}
