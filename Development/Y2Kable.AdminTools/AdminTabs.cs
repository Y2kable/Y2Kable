using System.Windows;
using System.Windows.Controls;

namespace Y2Kable.AdminTools;

internal static class AdminTabs
{
    internal static void Apply(TabControl tabs)
    {
        var styles=new ResourceDictionary{Source=new Uri("/Y2Kable.AdminTools;component/AdminTabStyles.xaml",UriKind.Relative)};
        tabs.Style=(Style)styles["AdminTabControl"];
        tabs.ClearValue(Control.BorderThicknessProperty);
        foreach(var item in tabs.Items.OfType<TabItem>())
        {
            item.ClearValue(Control.BackgroundProperty);
            item.ClearValue(Control.ForegroundProperty);
            item.Style=(Style)styles["AdminTabItem"];
        }
    }
}
