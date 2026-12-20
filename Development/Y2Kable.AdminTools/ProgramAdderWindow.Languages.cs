using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    private readonly MediaLanguageProbe _languageProbe = new();
    private async Task InspectLanguagesAsync(CancellationToken token)
    {
        RefreshLanguageSummary();
        int index = 0;
        foreach (var row in _rows)
        {
            token.ThrowIfCancellationRequested();
            SetStatus($"Reading audio/subtitle tracks {++index} of {_rows.Count}…", NormalBrush);
            try { row.SetLanguageTracks(await _languageProbe.ReadAsync(row.FullPath, token)); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is System.IO.IOException or OperationCanceledException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception) { row.SetLanguageError("Tracks unavailable: " + ex.Message); }
        }
    }
    private void RefreshLanguageSummary()
    {
        var p=LanguagePreferences.Read(_showTags) ?? new();
        LanguageSummaryText.Text=$"{LanguagePreferences.Name(p.Audio)} preferred · Available audio as fallback · " +
            (p.Subtitles=="off"?"Subtitles off":$"{LanguagePreferences.Name(p.SubtitleLanguage)} subtitles ({(p.Subtitles=="auto"?"automatic":"always")})");
    }
    private void ShowLanguages_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || _rows.Count == 0) return;
        var dialog = new LanguagePickerWindow("Program languages", LanguagePreferences.Read(_showTags) ?? new(),
            _rows.Select(r => r.LanguageTracks).ToArray(), false) { Owner = DialogHost };
        if (dialog.ShowDialog() != true) return;
        _showTags = LanguagePreferences.Set(_showTags, dialog.Preference); _showTagsEdited = true;
        foreach (var row in _rows) row.SetInheritedTags(_showTags);
        RefreshLanguageSummary();
        UpdateReviewSummary();
    }
    private void FileLanguages_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || (sender as FrameworkElement)?.DataContext is not ProgramCandidateRow row) return;
        var dialog = new LanguagePickerWindow(row.Title, LanguagePreferences.Resolve(_showTags, row.OwnTags), [row.LanguageTracks], true) { Owner = DialogHost };
        if (dialog.ShowDialog() == true) row.SetLanguagePreference(dialog.Preference);
    }
}

internal sealed class LanguagePickerWindow : MetadataEditorWindow
{
    public LanguagePreference? Preference { get; private set; }
    private sealed record Choice(string Code, string Label, int? Track = null) { public override string ToString() => Label; }
    public LanguagePickerWindow(string title, LanguagePreference current, MediaLanguageTrack[][] files, bool fileMode)
        : base("Languages", title, 730, 530)
    {
        Preference = current;
        var panel = new StackPanel();
        ComboBox Picker(string label, IEnumerable<Choice> choices, string code, int? track = null)
        {
            panel.Children.Add(new TextBlock { Text = label, Foreground = Brushes.White, Margin = new Thickness(0, 12, 0, 5) });
            var list = choices.ToList();
            if (!list.Any(c => c.Code == code && c.Track == track)) list.Add(new(code, LanguagePreferences.Name(code) + " (not found)", track));
            var box = new ComboBox { ItemsSource = list, SelectedItem = list.First(c => c.Code == code && c.Track == track), Foreground = Brushes.Black, MinHeight = 30 };
            panel.Children.Add(box); return box;
        }
        IEnumerable<Choice> Languages(string kind) => files.SelectMany(f => f).Where(t => t.Kind == kind).Select(t => t.Language).Append("eng").Distinct().OrderBy(LanguagePreferences.Name)
            .Select(code => new Choice(code, $"{LanguagePreferences.Name(code)} — {files.Count(f => f.Any(t => t.Kind == kind && t.Language == code))} of {files.Length} files"));
        IEnumerable<Choice> TrackChoices(string kind) => fileMode ? files.SelectMany(f => f).Where(t => t.Kind == kind).Select(t => new Choice(t.Language, t.Label, t.Index)) : [];
        var audio = Picker("Preferred audio", Languages("audio").Concat(TrackChoices("audio")), current.Audio, current.AudioTrack);
        var mode = Picker("Subtitles", new[] { new Choice("auto", "Automatic — when audio is not English"), new Choice("off", "Off"), new Choice("always", "Always") }, current.Subtitles);
        var subtitle = Picker("Subtitle language / track", Languages("subtitle").Concat(TrackChoices("subtitle")), current.SubtitleLanguage, current.SubtitleTrack);
        panel.Children.Add(new TextBlock { Text = "If preferred audio is unavailable, use an available audio track. Automatic subtitles prefer full English dialogue; no subtitles are downloaded. Direct Play supports text subtitles; picture-based subtitles need normal playback. Save this program to apply changes.", TextWrapping = TextWrapping.Wrap, Foreground = Silver, Margin = new Thickness(0, 15, 0, 10) });
        if (fileMode)
        {
            foreach (var track in files.SelectMany(f => f)) panel.Children.Add(new TextBlock { Text = track.Kind + ": " + track.Label, TextWrapping = TextWrapping.Wrap, Foreground = Silver });
            Footer.Children.Add(Button("Use program default", () => { Preference = null; DialogResult = true; }));
        }
        Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Footer.Children.Add(Button("Save", () =>
        {
            var a = (Choice)audio.SelectedItem; var m = (Choice)mode.SelectedItem; var s = (Choice)subtitle.SelectedItem;
            Preference = new(a.Code, m.Code, s.Code, a.Track, s.Track); DialogResult = true;
        }));
    }
}
