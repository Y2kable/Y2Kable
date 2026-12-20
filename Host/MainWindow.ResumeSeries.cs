using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Y2Kable.Core;
namespace Y2Kable;
public partial class MainWindow
{
    private static string SeriesDataRoot => Path.Combine(BetaPaths.LocalData(), "Y2Kable");
    private readonly SeriesResumeHistory _seriesHistory = new(Path.Combine(SeriesDataRoot, "resume-series.json"));
    private static string ForgetKeyPath => Path.Combine(SeriesDataRoot, "forget-series-key.txt");
    private Key ForgetSeriesKey { get { try { return Enum.TryParse<Key>(File.ReadAllText(ForgetKeyPath), out var key) && key is Key.Delete or Key.F6 or Key.F7 ? key : Key.Delete; } catch(IOException) { return Key.Delete; } } }
    private IReadOnlyList<OnDemandCatalogItem> RecentOnDemandSeries()
    {
        var playable = FlattenOnDemand(_onDemandCatalog).Where(i => i.Kind != "MOVIE").ToArray();
        return _seriesHistory.Read().Select(r => playable.FirstOrDefault(i => i.Path.Equals(r.Path, StringComparison.OrdinalIgnoreCase)))
            .OfType<OnDemandCatalogItem>().ToArray();
    }
    private static string HistoryKey(OnDemandCatalogItem item) => item.ImportOrigin?.ChannelId is {} origin ? $"archive://{origin}/{item.SeriesTitle}" : item.SeriesTitle;
    private void RememberOpenedSeries(OnDemandCatalogItem item)
    {
        if (_onDemandPlayMode!=OnDemandPlayMode.Normal || item.Kind == "MOVIE" || string.IsNullOrWhiteSpace(item.SeriesTitle)) return;
        try { _seriesHistory.Open(HistoryKey(item), item.Path, item.Title); }
        catch (Exception ex) when(ex is IOException or UnauthorizedAccessException) { ShowPlaybackNotice("Could not save series history."); }
    }
    private void ForgetSelectedSeries()
    {
        if (!IsOnDemandVisible || _onDemandCategory != OnDemandCategory.ResumeSeries || _onDemandView != OnDemandView.Items || _onDemandVisibleItems.Count == 0) return;
        var item = _onDemandVisibleItems[Wrap(_onDemandSelectionIndex, _onDemandVisibleItems.Count)];
        try { _seriesHistory.Forget(HistoryKey(item)); OpenOnDemandCategory(OnDemandCategory.ResumeSeries); }
        catch (Exception ex) when(ex is IOException or UnauthorizedAccessException) { ShowPlaybackNotice("Could not forget this series. Try again."); }
    }
    private void ForgetSeries_Click(object sender, RoutedEventArgs e) => ForgetSelectedSeries();
}
