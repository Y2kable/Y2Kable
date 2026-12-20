using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
namespace Y2Kable;
public partial class MainWindow
{
    internal static void AppendSourceLabel(TextBlock title,string label)
    {
        if(string.IsNullOrEmpty(label))return;
        var source=new TextBlock{Text=" ("+label+")",Tag="SourceAnnotation",FontSize=title.FontSize*.72,FontWeight=FontWeights.Normal};
        source.SetBinding(TextBlock.ForegroundProperty,new Binding(nameof(TextBlock.Foreground)){Source=title});
        title.Inlines.Add(new InlineUIContainer(source){BaselineAlignment=BaselineAlignment.Center});
    }
}
