using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// Programmatically authored setup forms use 96-DPI dimensions. Suspend layout
// until the entire tree exists so WinForms scales it once, including children.
internal static class SetupLayout
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control,object> prepared=new();
    internal static void Begin(Form form)
    {
        form.SuspendLayout();
        form.AutoScaleDimensions = new SizeF(96,96);
        form.AutoScaleMode = AutoScaleMode.Dpi;
    }
    internal static void End(Form form)
    {
        Prepare(form);
        form.ResumeLayout(true);
        form.Load += (_,_) => Fit(form);
        form.DpiChanged += (_,_) => form.BeginInvoke(new Action(()=> { if(!form.IsDisposed)Fit(form); }));
    }
    internal static void Prepare(Control root)
    {
        if(prepared.TryGetValue(root,out _))return;prepared.Add(root,new object());
        if(root is Button button) { button.AutoSize=true;button.AutoSizeMode=AutoSizeMode.GrowOnly; }
        foreach(Control child in root.Controls)Prepare(child);
        bool fitting=false;
        root.ControlAdded+=(_,e)=> {if(e.Control is {} child)Prepare(child);};
        root.Layout+=(_,_)=> {
            if(fitting)return;fitting=true;
            try {foreach(Control child in root.Controls) {
                if(child is not ButtonBase || !child.AutoSize)continue;
                int width=root.ClientSize.Width-root.Padding.Horizontal-child.Margin.Horizontal;
                if(width>0 && child.MaximumSize.Width!=width)child.MaximumSize=new Size(width,0);
            }}finally{fitting=false;}
        };
    }
    internal static void Fit(Form form)
    {
        var work=Screen.FromControl(form).WorkingArea;
        form.MinimumSize=new Size(Math.Min(form.MinimumSize.Width,work.Width),Math.Min(form.MinimumSize.Height,work.Height));
        var size=new Size(Math.Min(form.Width,work.Width),Math.Min(form.Height,work.Height));
        form.Bounds=new Rectangle(Math.Clamp(form.Left,work.Left,Math.Max(work.Left,work.Right-size.Width)),Math.Clamp(form.Top,work.Top,Math.Max(work.Top,work.Bottom-size.Height)),size.Width,size.Height);
    }
}

internal static class SetupPrompt
{
    internal static Form NameFolder(out TextBox input)
    {
        var form=Create("New media folder","Folder name",("Create folder",DialogResult.OK),("Cancel",DialogResult.Cancel));
        var body=(FlowLayoutPanel)form.Controls[0];
        input=new TextBox{Text="Y2Kable Media",Dock=DockStyle.Top,Margin=new Padding(0,0,0,12),BackColor=form.BackColor,ForeColor=form.ForeColor};
        body.Controls.Add(input);body.Controls.SetChildIndex(input,1);form.AcceptButton=(Button)body.Controls[2];form.CancelButton=(Button)body.Controls[3];return form;
    }
    internal static Form Create(string title,string message,params (string Text,DialogResult Result)[] choices)
    {
        var form=new Form{Text=title,ClientSize=new Size(620,220),StartPosition=FormStartPosition.CenterParent,Font=new Font("Segoe UI",10),BackColor=Color.FromArgb(52,59,65),ForeColor=Color.White};
        SetupLayout.Begin(form);
        var scroll=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(16),FlowDirection=FlowDirection.TopDown,WrapContents=false};
        var label=new Label{Text=message,AutoSize=true,Dock=DockStyle.Top,Margin=new Padding(0,0,0,12)};
        scroll.Controls.Add(label);
        foreach(var choice in choices){var button=new SetupButton{Text=choice.Text,DialogResult=choice.Result,AutoSize=true,Padding=new Padding(12,7,12,7),FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(25,65,108),ForeColor=Color.White};scroll.Controls.Add(button);}
        bool fitting=false;scroll.Layout+=(_,_)=>{if(fitting)return;fitting=true;try{
            int width=Math.Max(1,scroll.ClientSize.Width-scroll.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth);
            foreach(Control child in scroll.Controls){child.MaximumSize=new Size(Math.Max(1,width-child.Margin.Horizontal),0);if(child is TextBox)child.Width=width;}

        }finally{fitting=false;}};
        bool extentQueued=false;scroll.Layout+=(_,_)=>{if(extentQueued||!scroll.IsHandleCreated)return;extentQueued=true;scroll.BeginInvoke(new Action(()=>{try{if(!scroll.IsDisposed)scroll.AutoScrollMinSize=new Size(0,scroll.Padding.Vertical+scroll.Controls.Cast<Control>().Sum(c=>c.Height+c.Margin.Vertical));}finally{extentQueued=false;}}));};form.Controls.Add(scroll);SetupLayout.End(form);return form;
    }
}

internal sealed class SetupButton : Button
{
    public override Size GetPreferredSize(Size proposedSize)
    {
        var preferred=base.GetPreferredSize(proposedSize);
        int width=MaximumSize.Width>0?MaximumSize.Width:proposedSize.Width>0?proposedSize.Width:preferred.Width;
        int gap=(int)Math.Ceiling(16*DeviceDpi/96d);
        var text=TextRenderer.MeasureText(Text,Font,new Size(Math.Max(1,width-Padding.Horizontal-gap),0),TextFormatFlags.WordBreak);
        return new Size(Math.Min(width,Math.Max(MinimumSize.Width,Math.Max(preferred.Width,text.Width+Padding.Horizontal+gap))),
            Math.Max(MinimumSize.Height,Math.Max(preferred.Height,text.Height+Padding.Vertical+gap)));
    }
}

// Custom painting must use the same DPI as native controls. The title can wrap
// and the header grows to contain it, including on a small high-DPI desktop.
internal class SetupHeader : Control
{
    readonly Image logo;
    readonly string? subtitle;
    readonly int logoWidth,leftPadding;
    protected SetupHeader(Image image,string title,float fontSize=21,string? subtitle=null,string family="Segoe UI",int logoWidth=129,int leftPadding=12)
    {
        logo=image;Text=title;Font=new Font(family,fontSize,FontStyle.Bold);this.subtitle=subtitle;this.logoWidth=logoWidth;this.leftPadding=leftPadding;
        DoubleBuffered=true;AutoSize=true;AccessibleName="Y2Kable — "+title;
    }
    int Px(int value)=>(int)Math.Ceiling(value*DeviceDpi/96d);
    int LogoWidth(int width)=>Math.Max(1,Math.Min(Px(logoWidth),width/3));
    Font SubtitleFont()=>new Font(Font.FontFamily,Font.Size*9/20,FontStyle.Bold);
    int SubtitleHeight(int width){if(subtitle is null)return 0;using var font=SubtitleFont();return TextRenderer.MeasureText(subtitle,font,new Size(width,0),TextFormatFlags.WordBreak).Height+Px(4);}
    public override Size GetPreferredSize(Size proposedSize)
    {
        int width=proposedSize.Width>1?proposedSize.Width:Math.Max(1,Width);
        int textWidth=Math.Max(1,width-LogoWidth(width)-Px(leftPadding+24));
        var text=TextRenderer.MeasureText(Text,Font,new Size(textWidth,0),TextFormatFlags.WordBreak);
        return new Size(width,Math.Max(Px(84),text.Height+SubtitleHeight(textWidth)+Px(20)));
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);int height=GetPreferredSize(new Size(Width,0)).Height;
        if(AutoSize&&Height!=height)Height=height;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if(Width<=0||Height<=0)return;
        using var background=new LinearGradientBrush(ClientRectangle,Color.FromArgb(163,168,171),Color.FromArgb(102,110,116),90f);
        e.Graphics.FillRectangle(background,ClientRectangle);
        int width=LogoWidth(Width),height=width*1123/2269,left=Px(leftPadding),textLeft=left+width+Px(12);
        e.Graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
        e.Graphics.DrawImage(logo,new Rectangle(left,(Height-height)/2,width,height),new Rectangle(365,244,2269,1123),GraphicsUnit.Pixel);
        int textWidth=Math.Max(1,Width-textLeft-Px(12)),subHeight=SubtitleHeight(textWidth);
        int titleHeight=TextRenderer.MeasureText(Text,Font,new Size(textWidth,0),TextFormatFlags.WordBreak).Height;
        int top=Math.Max(Px(8),(Height-subHeight-titleHeight)/2);
        if(subtitle is not null){using var font=SubtitleFont();TextRenderer.DrawText(e.Graphics,subtitle,font,new Rectangle(textLeft,top,textWidth,subHeight),Color.White,TextFormatFlags.WordBreak);}
        TextRenderer.DrawText(e.Graphics,Text,Font,new Rectangle(textLeft,top+subHeight,textWidth,titleHeight),Color.White,TextFormatFlags.WordBreak);
    }
    protected override void Dispose(bool disposing){if(disposing)logo.Dispose();base.Dispose(disposing);}
}
