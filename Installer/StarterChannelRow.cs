namespace Y2Kable.Installer;

internal sealed class StarterChannelRow : TableLayoutPanel
{
    readonly Label description;
    readonly Control title;
    readonly int artworkWidth;

    public StarterChannelRow(ChannelSelections.Starter starter, Control title)
    {
        this.title=title;
        AccessibleName=starter.Name+" starter channel";
        AutoSize=false;
        AutoSizeMode=AutoSizeMode.GrowAndShrink;
        BackColor=Color.FromArgb(48,56,63);
        ForeColor=Color.White;
        Padding=new Padding(8,5,8,5);
        ColumnCount=2; RowCount=2;
        artworkWidth=starter.Thumbnail==null?0:LogicalToDeviceUnits(70);
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,artworkWidth));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize)); RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if(starter.Thumbnail!=null)
        {
            var picture=new PictureBox{SizeMode=PictureBoxSizeMode.Zoom,Size=new Size(artworkWidth-8,LogicalToDeviceUnits(48)),Anchor=AnchorStyles.Left,AccessibleName=starter.Name+" channel bug"};
            picture.Disposed+=(_,_)=>picture.Image?.Dispose();
            picture.HandleCreated+=LoadOnce;
            void LoadOnce(object? sender,EventArgs args)
            {
                picture.HandleCreated-=LoadOnce;
                LoadThumbnail(picture,starter.Thumbnail);
            }
            Controls.Add(picture,0,0);SetRowSpan(picture,2);
        }
        title.ForeColor=Color.White;title.Margin=new Padding(2,1,2,0);
        Controls.Add(title,1,0);
        description=new Label{Text=starter.Description,UseMnemonic=false,AutoSize=true,ForeColor=Color.Gainsboro,Margin=new Padding(2,0,2,1)};
        Controls.Add(description,1,1);
        Fit(420);
    }

    // Decode at most two full-size originals at a time. The space for the
    // thumbnail is reserved so completing it never moves a row under the mouse.
    static readonly SemaphoreSlim decoders=new(2);
    static async void LoadThumbnail(PictureBox picture,string path)
    {
        await decoders.WaitAsync();
        try{
            if(picture.IsDisposed)return;
            var thumb=await Task.Run(()=>{
                using var source=Image.FromFile(path);
                double scale=96.0/Math.Max(source.Width,source.Height);
                return new Bitmap(source,Math.Max(1,(int)Math.Round(source.Width*scale)),
                    Math.Max(1,(int)Math.Round(source.Height*scale)));
            });
            if(picture.IsDisposed)thumb.Dispose();
            else picture.Image=thumb;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException
            or OutOfMemoryException or System.Runtime.InteropServices.ExternalException){
            // A failed preview must not close Setup. Apply still verifies each file.
            if(!picture.IsDisposed)picture.AccessibleDescription="Preview unavailable";
        }finally{decoders.Release();}
    }

    // Size cards once per width change. Letting each nested table autosize
    // while the parent measures its siblings can stall a long channel list.
    internal void Fit(int outer)
    {
        SuspendLayout();
        try{
        Width=outer;
        var width=Math.Max(90,ClientSize.Width-Padding.Horizontal-artworkWidth-8);
        var size=new Size(width,0);
        if(description.MaximumSize!=size)description.MaximumSize=size;
        if(title.MaximumSize!=size)title.MaximumSize=size;
        int textHeight=title.GetPreferredSize(size).Height+title.Margin.Vertical+
            description.GetPreferredSize(size).Height+description.Margin.Vertical;
        Height=Padding.Vertical+Math.Max(LogicalToDeviceUnits(54),textHeight+4);
        }finally{ResumeLayout(true);}
    }
}
