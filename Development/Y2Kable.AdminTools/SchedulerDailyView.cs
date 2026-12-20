using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Y2Kable.Core;

namespace Y2Kable.AdminTools;

public sealed partial class SchedulerView
{
    private DailyRulesPanel? dailyPanel, recurringPanel;
    private void AddDailyTabs(TabControl tabs)
    {
        dailyPanel = new(false, () => _book, () => _channels, () => _programs, DailyChanged, async () => await SaveAsync());
        recurringPanel = new(true, () => _book, () => _channels, () => _programs, DailyChanged, async () => await SaveAsync());
        tabs.Items.Add(new TabItem { Header = "Daily Schedules", Content = dailyPanel, Foreground = Brushes.Black });
        tabs.Items.Add(new TabItem { Header = "Recurring Playback", Content = recurringPanel, Foreground = Brushes.Black });
    }
    private void DailyChanged() { HasUnsavedChanges = true; RefreshDaily(); _status.Text = "Daily rules ready. Save and apply to update affected channels."; }
    private void RefreshDaily() { dailyPanel?.Reload(); recurringPanel?.Reload(); }
}

internal sealed class DailyRulesPanel : UserControl
{
    private readonly bool recurring;
    private readonly Func<SchedulerPlaybook> book;
    private readonly Func<ChannelChoice[]> channels;
    private readonly Func<ProgramInventoryRow[]> programs;
    private readonly Action changed;
    private readonly ComboBox channel = new() { MinWidth = 220, Margin = new(0, 0, 10, 0) };
    private readonly ComboBox day = new() { ItemsSource = Enum.GetValues<DayOfWeek>(), SelectedIndex = 1, MinWidth = 140 };
    private readonly ComboBox priority = new() { ItemsSource = new[] { "Use global priority", "Events take priority", "Daily programming takes priority" }, MinWidth = 230 };
    private readonly CheckBox global = new() { Content = "Globally, events take priority over daily programming", Foreground = Brushes.White, Margin = new(0, 8, 0, 8) };
    private readonly DataGrid grid = new() { AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single,
        Background = new SolidColorBrush(Color.FromRgb(45, 52, 58)), RowBackground = new SolidColorBrush(Color.FromRgb(51, 58, 64)), Foreground = Brushes.White, MinHeight = 160 };
    private readonly TextBlock details = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White, Margin = new(0, 10, 0, 0) };
    private DailyScheduleRule[] clipboard = [];
    private string? clipboardChannel;
    private bool loading;
    private string? Channel => (channel.SelectedItem as ChannelChoice)?.Id;
    public DailyRulesPanel(bool recurring, Func<SchedulerPlaybook> book, Func<ChannelChoice[]> channels,
        Func<ProgramInventoryRow[]> programs, Action changed, Action save)
    {
        this.recurring = recurring; this.book = book; this.channels = channels; this.programs = programs; this.changed = changed;
        var root = new Grid { Margin = new(14) }; Content = root;
        root.RowDefinitions.Add(new() { Height = GridLength.Auto }); root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) }); root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var top = new StackPanel(); root.Children.Add(top);
        SchedulerFields.Label(top, recurring ? "Set a show to continue from its next episode on selected days and times. These rules work without a custom daily lineup and repeat until disabled." :
            "Choose exact episodes, random episodes of a show, or episodes in sequence at fixed times. Unfilled times use normal channel programming. Current playback finishes before new rules take effect.");
        var selectors = new WrapPanel(); top.Children.Add(selectors); selectors.Children.Add(channel); if (!recurring) selectors.Children.Add(day);
        foreach (var c in new[] { channel, day, priority }) SchedulerLightItems.Apply(c);
        var buttons = new WrapPanel { Margin = new(0, 8, 0, 6) }; top.Children.Add(buttons);
        buttons.Children.Add(Button("Add time", () => Edit(null))); buttons.Children.Add(Button("Edit selected", () => Edit((grid.SelectedItem as DailyRow)?.Rule)));
        buttons.Children.Add(Button("Enable / disable", () => { if (grid.SelectedItem is DailyRow row) { row.Rule.Enabled = !row.Rule.Enabled; changed(); } }));
        buttons.Children.Add(Button("Remove", () => { if (grid.SelectedItem is DailyRow row && MessageBox.Show(Window.GetWindow(this), "Remove this saved rule? Save and apply will update its channel.", "Remove daily rule", MessageBoxButton.YesNo) == MessageBoxResult.Yes) { book().DailyRules.Remove(row.Rule); changed(); } }));
        if (!recurring)
        {
            buttons.Children.Add(Button("Copy day", () => { if (Channel is null) return; clipboardChannel = Channel; clipboard = book().DailyRules.Where(r => r.Channel == Channel && !r.Standalone && (r.Days & (1 << (int)(DayOfWeek)day.SelectedItem)) != 0).Select(SchedulerView.Copy).ToArray(); details.Text = $"Copied {clipboard.Length} rule(s). Choose Paste onto days to replace those days' daily rules."; }));
            buttons.Children.Add(Button("Paste onto days…", Paste));
            top.Children.Add(global); top.Children.Add(priority);
            global.Click += (_, _) => { if (!loading) { book().EventsOverrideDaily = global.IsChecked == true; changed(); } };
            priority.SelectionChanged += (_, _) =>
            {
                if (loading || Channel is null) return;
                book().DailyChannels.RemoveAll(p => p.Channel == Channel);
                if (priority.SelectedIndex > 0) book().DailyChannels.Add(new(Channel, priority.SelectedIndex == 1));
                changed();
            };
        }
        Grid.SetRow(grid, 1); root.Children.Add(grid);
        foreach (var (label, property, width) in new[] { ("START", "Time", 85d), ("PROGRAM", "Name", 220d), ("PLAYBACK", "Mode", 170d), ("DAYS", "Days", 160d), ("ACTIVE THROUGH", "Until", 170d), ("STATE", "State", 90d) })
            grid.Columns.Add(new DataGridTextColumn { Header = label, Binding = new Binding(property), Width = width });
        var style = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader)); style.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(29, 35, 40)))); style.Setters.Add(new Setter(ForegroundProperty, Brushes.White)); style.Setters.Add(new Setter(PaddingProperty, new Thickness(8))); grid.ColumnHeaderStyle = style;
        grid.MouseDoubleClick += (_, e) => { if (ItemsControl.ContainerFromElement(grid, e.OriginalSource as DependencyObject) is DataGridRow && grid.SelectedItem is DailyRow row) Edit(row.Rule); };
        var bottom = new StackPanel(); Grid.SetRow(bottom, 2); root.Children.Add(bottom); bottom.Children.Add(Button("Save and apply", save));
        bottom.Children.Add(new ScrollViewer { Content = details, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        channel.SelectionChanged += (_, _) => { if (!loading) Reload(); }; day.SelectionChanged += (_, _) => { if (!loading) Reload(); };
    }
    internal void Reload()
    {
        loading = true;
        try
        {
            var previous = Channel; channel.ItemsSource = channels(); channel.SelectedItem = channels().FirstOrDefault(c => c.Id == previous) ?? channels().FirstOrDefault();
            var preference = book().DailyChannels.FirstOrDefault(p => p.Channel == Channel);
            priority.SelectedIndex = preference is null ? 0 : preference.EventsTakePriority ? 1 : 2;
            global.IsChecked = book().EventsOverrideDaily;
            grid.ItemsSource = book().DailyRules.Where(r => r.Channel == Channel && r.Standalone == recurring && (recurring || (r.Days & (1 << (int)(DayOfWeek)day.SelectedItem)) != 0))
                .OrderBy(r => r.Time).Select(r => new DailyRow(r, programs().FirstOrDefault(p => p.Edit.LibraryFolder.Equals(r.Program, StringComparison.OrdinalIgnoreCase))?.Name ?? Path.GetFileName(r.Program))).ToArray();
            details.Text = "Sequential appearances continue where the last scheduled appearance left off. After the final episode, they return to the first. Skipped appearances do not spend episodes. Overlapping daily rules must be adjusted before saving.";
            if (Channel is { } id)
            {
                var clock = ClockScheduleStore.Load(Y2KableRuntimeConfig.Load().ProgramCatalogRoot, id);
                if (clock?.Daily is { } daily)
                {
                    var upcoming = daily.Occurrences.Count(o => o.Start >= DateTimeOffset.Now.ToUnixTimeMilliseconds());
                    details.Text += $"\nCurrent generated schedule: {upcoming} upcoming daily/recurring appearances.";
                    if (daily.Notices.Length > 0) details.Text += "\n" + string.Join("\n", daily.Notices);
                }
            }
        }
        catch (Exception ex) { details.Text = "Could not read daily rules: " + ex.Message; }
        finally { loading = false; }
    }
    private void Edit(DailyScheduleRule? rule)
    {
        if (Channel is null) { details.Text = "Choose a channel first."; return; }
        var available = programs().Where(p => p.Edit.EffectiveChannels.Any(c => c.ChannelId == Channel)).ToArray();
        if (available.Length == 0) { details.Text = "Add programs to this channel before creating its daily schedule."; return; }
        var draft = rule is null ? new DailyScheduleRule { Channel = Channel, Standalone = recurring, Mode = recurring ? "sequential" : "random", Days = recurring ? 127 : 1 << (int)(DayOfWeek)day.SelectedItem } : SchedulerView.Copy(rule);
        var dialog = new DailyRuleWindow(draft, available) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;
        var index = book().DailyRules.FindIndex(r => r.Id == draft.Id);
        if (index < 0) book().DailyRules.Add(dialog.Rule); else book().DailyRules[index] = dialog.Rule;
        changed();
    }
    private void Paste()
    {
        if (Channel is null || clipboardChannel != Channel) { details.Text = "Copy a day from this channel first."; return; }
        var dialog = new DailyPasteWindow(days => DailySchedules.PasteDay(book(), Channel, clipboard, days)) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) changed();
    }
    private static Button Button(string title, Action action) { var b = new Button { Content = title, Foreground = Brushes.Black, Padding = new(12, 7, 12, 7), Margin = new(3), HorizontalAlignment = HorizontalAlignment.Left }; b.Click += (_, _) => action(); return b; }
    private sealed record DailyRow(DailyScheduleRule Rule, string Name)
    {
        public string Time => DateTime.Today.Add(Rule.Time).ToString("h:mm tt");
        public string Mode => Rule.Mode == "exact" ? "Exact episode / movie" : Rule.Mode == "random" ? $"{Rule.Count} random episode(s)" : $"{Rule.Count} in sequence";
        public string Days => string.Join(", ", SchedulerFields.Days.Where(d => (Rule.Days & d.Flag) != 0).Select(d => d.Label));
        public string Until => Rule.Until is {} end ? end.AddDays(-1).ToString("MMM d, yyyy") : "Until disabled";
        public string State => !Rule.Enabled ? "Disabled" : Rule.Until <= DateTime.Today ? "Expired" : Rule.StartsOn > DateTime.Today ? "Starts " + Rule.StartsOn.ToString("MMM d") : "Active";
    }
}

internal sealed class DailyPasteWindow : MetadataEditorWindow
{
    public DailyPasteWindow(Action<int> paste) : base("Paste daily schedule", "Selected days' daily rules will be replaced. Standalone recurring rules stay unchanged.", 620, 400)
    {
        var panel = new StackPanel(); Body.Children.Add(panel);
        var days = SchedulerFields.Checks(panel, "Paste onto these days", SchedulerFields.Days, 0);
        Footer.Children.Add(Button("Paste", () => { try { paste(SchedulerFields.Mask(days)); DialogResult = true; } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Paste daily schedule"); } }));
    }
}

internal sealed class DailyRuleWindow : MetadataEditorWindow
{
    public DailyScheduleRule Rule { get; private set; }
    public DailyRuleWindow(DailyScheduleRule rule, ProgramInventoryRow[] programs) : base(rule.Standalone ? "Recurring episode playback" : "Daily schedule time", "Use local server time. Save and apply in Scheduler commits the rule and rebuilds affected channels.", 800, 720)
    {
        Rule = rule; var panel = new StackPanel(); Body.Children.Add(SchedulerFields.Scroll(panel));
        var show = SchedulerRuleWindow.Combo(panel, "Program", programs.Select(p => (object)new ProgramChoice(p)).ToArray(), Math.Max(0, Array.FindIndex(programs, p => p.Edit.LibraryFolder.Equals(rule.Program, StringComparison.OrdinalIgnoreCase))));
        var days = SchedulerFields.Checks(panel, "Days", SchedulerFields.Days, rule.Days);
        var time = SchedulerFields.Field(panel, "Start time (24-hour HH:mm)", rule.Time.ToString(@"hh\:mm"));
        var mode = SchedulerRuleWindow.Combo(panel, "Episode selection", new object[] { "Choose an exact episode / movie", "Choose episodes randomly", "Continue episodes in order" }, rule.Mode == "exact" ? 0 : rule.Mode == "random" ? 1 : 2);
        if (rule.Standalone) mode.IsEnabled = false;
        var episode = SchedulerRuleWindow.Combo(panel, "Exact episode / starting episode", [], -1);
        var count = SchedulerRuleWindow.Combo(panel, "Consecutive episodes per appearance", new object[] { 1, 2, 3 }, rule.Count - 1);
        SchedulerFields.Label(panel, "In order continues between appearances and wraps to the first episode after the series ends. Event-preempted appearances leave progression unchanged.");
        SchedulerFields.Label(panel, "Start date"); var start = new DatePicker { SelectedDate = rule.StartsOn }; panel.Children.Add(start);
        var repeat = SchedulerRuleWindow.Combo(panel, "After two weeks", new object[] { "Repeat Until Disabled", "Return to Normal" }, rule.Until is null ? 0 : 1); repeat.IsEnabled = !rule.Standalone;
        SchedulerFields.Label(panel, "Return to Normal ends at midnight 14 days after the start date. Rebuilding does not extend that date. Other active recurring rules continue.");
        var enabled = new CheckBox { Content = "Rule enabled", IsChecked = rule.Enabled, Foreground = Brushes.White, Margin = new(0, 12, 0, 12) }; panel.Children.Add(enabled);
        void Episodes()
        {
            if (show.SelectedItem is not ProgramChoice choice) return;
            var p = choice.Program;
            var m = ArchiveSchedulerLibrary.Manifest(p);
            var choices = (m?.Items ?? []).Where(i => i.Enabled && (mode.SelectedIndex == 0 || i.Kind == ProgramItemKind.Episode && i.Season > 0 && i.Episode > 0))
                .OrderBy(i => i.Season).ThenBy(i => i.Episode).Select(i => new Episode(i.Id, i.Kind == ProgramItemKind.Movie ? i.Title : $"S{i.Season:00}E{i.Episode:00} · {i.Title}")).ToArray();
            var previous = (episode.SelectedItem as Episode)?.Id ?? rule.EpisodeId;
            episode.ItemsSource = choices; episode.SelectedItem = choices.FirstOrDefault(e => e.Id == previous) ?? (previous is null ? choices.FirstOrDefault() : null);
            episode.IsEnabled = mode.SelectedIndex != 1; count.IsEnabled = mode.SelectedIndex != 0; if (!count.IsEnabled) count.SelectedIndex = 0;
        }
        show.SelectionChanged += (_, _) => { episode.SelectedItem = null; rule.EpisodeId = null; Episodes(); }; mode.SelectionChanged += (_, _) => Episodes(); Episodes();
        Footer.Children.Add(Button("Use this rule", () =>
        {
            try
            {
                if (show.SelectedItem is not ProgramChoice choice || !TimeSpan.TryParseExact(time.Text.Trim(), @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var clock)) throw new IOException("Choose a program and enter a time such as 21:00.");
                var p = choice.Program;
                var from = start.SelectedDate?.Date ?? throw new IOException("Choose a start date.");
                Rule = rule with { Program = p.Edit.LibraryFolder, Days = SchedulerFields.Mask(days), Time = clock, Mode = mode.SelectedIndex == 0 ? "exact" : mode.SelectedIndex == 1 ? "random" : "sequential",
                    EpisodeId = mode.SelectedIndex == 1 ? null : (episode.SelectedItem as Episode)?.Id, Count = count.SelectedIndex + 1, StartsOn = from, Until = repeat.SelectedIndex == 1 ? from.AddDays(14) : null, Enabled = enabled.IsChecked == true };
                Rule.Validate(); DialogResult = true;
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Daily schedule rule", MessageBoxButton.OK, MessageBoxImage.Information); }
        }));
    }
    private sealed record Episode(string Id, string Label) { public override string ToString() => Label; }
    private sealed record ProgramChoice(ProgramInventoryRow Program) { public override string ToString() => Program.Name; }
}
