using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

internal static class Y2Appearance
{
    internal static readonly Color Background=Color.FromArgb(37,42,47), Panel=Color.FromArgb(52,58,64),
        Inset=Color.FromArgb(32,37,42), Blue=Color.FromArgb(23,59,104), Selected=Color.FromArgb(79,134,190),
        Silver=Color.FromArgb(201,207,209), Yellow=Color.FromArgb(244,240,154), Line=Color.FromArgb(89,97,104);
    static readonly ConditionalWeakTable<Control,object> styled=new();
    internal static void Apply(Control control)
    {
        if(styled.TryGetValue(control,out _))return;
        styled.Add(control,new object());
        control.Font=new Font("Arial",control.Font.Size,control.Font.Style);
        control.ForeColor=Color.FromArgb(246,247,248);
        if(control is not Button)control.BackColor=Panel;
        if(control is Label label && label.Font.Size>=14)label.ForeColor=Yellow;
        if(control is ComboBox combo){combo.BackColor=Silver;combo.ForeColor=Color.Black;combo.FlatStyle=FlatStyle.Flat;}
        if(control is TextBoxBase box){box.BackColor=Inset;box.ForeColor=Color.White;}
        if(control is NumericUpDown number){number.BackColor=Inset;number.ForeColor=Color.White;}
        if(control is ListView list){
            list.BackColor=Panel;list.ForeColor=Color.White;list.BorderStyle=BorderStyle.FixedSingle;list.OwnerDraw=true;
            list.DrawColumnHeader+=(_,e)=>{using var brush=new SolidBrush(Inset);e.Graphics.FillRectangle(brush,e.Bounds);TextRenderer.DrawText(e.Graphics,e.Header.Text,list.Font,Rectangle.Inflate(e.Bounds,-7,0),Color.White,TextFormatFlags.Left|TextFormatFlags.VerticalCenter);};
            list.DrawItem+=(_,e)=>{if(list.View!=View.Details)e.DrawDefault=true;};
            list.DrawSubItem+=(_,e)=>{using var brush=new SolidBrush(e.Item.Selected?Blue:Panel);e.Graphics.FillRectangle(brush,e.Bounds);TextRenderer.DrawText(e.Graphics,e.SubItem.Text,list.Font,Rectangle.Inflate(e.Bounds,-7,0),Color.White,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);};
        }
        foreach(Control child in control.Controls)Apply(child);
        control.ControlAdded+=(_,e)=>Apply(e.Control);
    }
    internal static GraphicsPath Round(Rectangle r,int radius)
    {
        var path=new GraphicsPath();int d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
        path.AddArc(r.Left,r.Top,d,d,180,90);path.AddArc(r.Right-d,r.Top,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);path.AddArc(r.Left,r.Bottom-d,d,d,90,90);path.CloseFigure();return path;
    }
}

internal sealed class Y2Button:Button
{
    internal bool Primary;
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

internal sealed class Y2Pages:TabControl
{
    protected override void WndProc(ref Message message){if(message.Msg==0x1328){message.Result=new IntPtr(1);return;}base.WndProc(ref message);}
}

internal sealed class SettingsHeader:Control
{
    readonly Image? logo;
    public SettingsHeader(){Dock=DockStyle.Top;Height=92;DoubleBuffered=true;using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Y2Ksettings.Brand.png");if(stream is not null){using var loaded=Image.FromStream(stream);logo=new Bitmap(loaded);}}
    protected override void OnPaint(PaintEventArgs e){
        using var gradient=new LinearGradientBrush(ClientRectangle,Color.FromArgb(163,168,171),Color.FromArgb(102,110,116),90f);e.Graphics.FillRectangle(gradient,ClientRectangle);
        if(logo is not null)e.Graphics.DrawImage(logo,new Rectangle(20,8,Math.Min(70,Height-16)*142/70,Math.Min(70,Height-16)),new Rectangle(365,244,2269,1123),GraphicsUnit.Pixel);
        using var small=new Font("Arial",9,FontStyle.Bold);using var large=new Font("Arial",22,FontStyle.Bold);
        TextRenderer.DrawText(e.Graphics,"LOCAL CONTROLS",small,new Point(180,22),Color.White,TextFormatFlags.NoPadding);
        TextRenderer.DrawText(e.Graphics,"SETTINGS",large,new Point(178,39),Color.White,TextFormatFlags.NoPadding);
        using var pen=new Pen(Color.FromArgb(20,24,27),2);e.Graphics.DrawLine(pen,0,Height-1,Width,Height-1);
    }
    protected override void Dispose(bool disposing){if(disposing)logo?.Dispose();base.Dispose(disposing);}
}

internal sealed partial class MapperForm
{
    void ApplyY2KableAppearance()
    {
        Y2Appearance.Apply(tabs!);
        BackColor=Y2Appearance.Background;
        tabs!.Appearance=TabAppearance.FlatButtons;tabs.SizeMode=TabSizeMode.Fixed;tabs.ItemSize=new Size(1,1);tabs.Multiline=true;
        var sidebar=new Panel{Dock=DockStyle.Left,Width=174,BackColor=Color.FromArgb(25,30,34),Padding=new Padding(12,18,12,0)};
        var nav=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,BackColor=sidebar.BackColor};sidebar.Controls.Add(nav);
        var buttons=new System.Collections.Generic.List<Button>();
        foreach(TabPage page in tabs.TabPages){var button=new Button{Text=page.Text,Width=148,Height=49,FlatStyle=FlatStyle.Flat,BackColor=Y2Appearance.Blue,ForeColor=Color.White,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(10,0,0,0),Margin=new Padding(0,0,0,1),Font=new Font("Arial",10,FontStyle.Bold),Cursor=Cursors.Hand};button.FlatAppearance.BorderSize=0;button.Click+=(_,_)=>tabs.SelectedTab=page;buttons.Add(button);nav.Controls.Add(button);}
        void Select(){for(int i=0;i<buttons.Count;i++)buttons[i].BackColor=tabs.SelectedIndex==i?Y2Appearance.Selected:Y2Appearance.Blue;}
        tabs.SelectedIndexChanged+=(_,_)=>Select();Select();Controls.Add(sidebar);var header=new SettingsHeader();Controls.Add(header);
        void FitNavigation(){bool compact=ClientSize.Width<800;sidebar.Width=compact?136:174;sidebar.Padding=new Padding(6,8,6,0);header.Height=compact?76:92;foreach(var b in buttons){b.Width=sidebar.Width-30;b.Height=compact?42:49;b.Padding=new Padding(4,0,0,0);}}
        ClientSizeChanged+=(_,_)=>FitNavigation();FitNavigation();
        actions.SizeChanged+=(_,_)=>{if(actions.Columns.Count>=2){actions.Columns[0].Width=Math.Max(150,(int)(actions.ClientSize.Width*.45));actions.Columns[1].Width=Math.Max(140,actions.ClientSize.Width-actions.Columns[0].Width-5);}};
        if(start is Y2Button startButton)startButton.Primary=true;if(learn is Y2Button learnButton)learnButton.Primary=true;
    }
}
