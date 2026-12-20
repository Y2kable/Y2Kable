using System.Windows;
using System.Windows.Controls;

namespace Y2Kable.AdminTools;

internal sealed class ChannelExportWindow : MetadataEditorWindow
{
    public ChannelExportWindow(string channel, Func<(int Bumpers,int Filler)> counts, Action<Window> review)
        : base("Export channel",channel,620,295,false)
    {
        var summary=new TextBlock { TextWrapping=TextWrapping.Wrap };
        Body.Children.Add(summary);
        void Update()
        {
            var (b,f)=counts();
            summary.Text=$"{b} attached bumper{(b==1?"":"s")} and {f} selected filler item{(f==1?"":"s")} will be included.";
        }
        Update();
        Footer.Children.Add(Button("Review filler",()=>{review(this);Update();}));
        var export=Button("Export",()=>DialogResult=true);
        export.SetResourceReference(FrameworkElement.StyleProperty,"AdminBlueButton");
        Footer.Children.Add(export);
    }
}
