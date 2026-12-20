using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace Y2Kable.AdminTools;

public sealed class ChannelAssignmentRow(ChannelAssignment assignment) : INotifyPropertyChanged
{
    internal List<ProgramBumperChoice> BumperChoices {get;set;} = assignment.PreShowBumpers.Select(b=>new ProgramBumperChoice(b.NetworkKey,b.Video,null,b.PlayAll)).ToList();
    public string BumperLabel => BumperChoices.Count==0 ? "No bumper" : BumperChoices.Count==1 ? BumperChoices[0].Title : BumperChoices.Count+" bumpers";
    internal void BumpersChanged()=>Changed();
    private FrequencyChoice _frequency = FrequencyChoice.All.Single(f => f.Value == assignment.Frequency);
    private DaypartFrequencies _blocks = assignment.EffectiveTimeBlockFrequencies;
    public IReadOnlyList<DaypartFrequencyChoice> BlockFrequencies => DaypartFrequencyChoice.All;
    private DaypartFrequencyChoice Choice(int flag) => BlockFrequencies.Single(c => c.Value == _blocks.At(flag));
    public DaypartFrequencyChoice Morning { get => Choice(1); set { _blocks = _blocks with { Morning=value.Value }; Changed(); } }
    public DaypartFrequencyChoice Day { get => Choice(2); set { _blocks = _blocks with { Day=value.Value }; Changed(); } }
    public DaypartFrequencyChoice Evening { get => Choice(4); set { _blocks = _blocks with { Evening=value.Value }; Changed(); } }
    public DaypartFrequencyChoice Night { get => Choice(8); set { _blocks = _blocks with { Night=value.Value }; Changed(); } }
    public DaypartFrequencyChoice LateNight { get => Choice(16); set { _blocks = _blocks with { LateNight=value.Value }; Changed(); } }
    private void Changed() => PropertyChanged?.Invoke(this, new(null));
    public string ChannelId => assignment.ChannelId;
    private ChannelChoice _currentIdentity = assignment.Choice;
    public string ChannelLabel => _currentIdentity.ToString();
    public void ResolveIdentity(IEnumerable<ChannelChoice> channels)
    {
        var current = channels.FirstOrDefault(c => c.Id == ChannelId);
        if (current is null) return;
        _currentIdentity = current;
        PropertyChanged?.Invoke(this, new(nameof(ChannelLabel)));
    }
    public IReadOnlyList<FrequencyChoice> Frequencies => FrequencyChoice.All;
    public FrequencyChoice Frequency
    {
        get => _frequency;
        set { _frequency = value; PropertyChanged?.Invoke(this, new(nameof(Frequency))); }
    }
    public ChannelAssignment ToAssignment() => assignment with
    {
        Number = _currentIdentity.Number, Name = _currentIdentity.Name, Frequency = Frequency.Value,
        TimeOfDay = 0, TimeBlockFrequencies = _blocks,
        PreShowBumpers = BumperChoices.Where(b => b.Video is not null)
            .Select(b => new Y2Kable.Core.ProgramBumper(b.Video!, b.NetworkKey) { PlayAll = b.PlayAll }).ToArray()
    };
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class ProgramAdderWindow
{
    private readonly ObservableCollection<ChannelAssignmentRow> _channelRows = [];
    private IReadOnlyList<ChannelAssignment> _originalChannels = [];
    private DateTimeOffset? _programRevision;
    private bool _restoringChannels;
    private IReadOnlyList<ChannelChoice> _currentChannelChoices = [];
    internal void RefreshChannelIdentities(IReadOnlyList<ChannelChoice> channels)
    {
        _currentChannelChoices = channels;
        foreach (var row in _channelRows) row.ResolveIdentity(channels);
    }
    private void AddInitialChannel()
    {
        if (_initialChannel is null || _channelRows.Any(r => r.ChannelId == _initialChannel.ChannelId)) return;
        _channelRows.Add(new(_initialChannel));
        _channelRows.Last().ResolveIdentity(_currentChannelChoices);
        UpdateChannelsSummary();
    }
    private void RestoreChannels(IReadOnlyList<ChannelAssignment> assignments)
    {
        _restoringChannels = true;
        _channelRows.Clear();
        foreach (var assignment in assignments) _channelRows.Add(new(assignment));
        foreach (var row in _channelRows) row.ResolveIdentity(_currentChannelChoices);
        _originalChannels = assignments.ToArray();
        _restoringChannels = false;
        UpdateChannelsSummary();
    }
    private void LoadSavedChannels(ProgramImportService.ProgramManifest? saved)
    {
        _programRevision = saved?.UpdatedAt;
        RestoreChannels(_editContext?.Channels ?? saved?.EffectiveChannels ?? _editContext?.EffectiveChannels ?? []);
        AddInitialChannel();
        if (saved is not null && _editContext is null)
        {
            ScheduleCombo.SelectedItem = _schedules.FirstOrDefault(s => s.Id == saved.ScheduleMode) ?? _schedules[0];
            OnDemandCheckBox.IsChecked = saved.IncludeOnDemand;
        }
    }
    private void RemoveChannel_Click(object sender, RoutedEventArgs e)
    {
        if (_operationRunning || (sender as FrameworkElement)?.DataContext is not ChannelAssignmentRow row) return;
        _channelRows.Remove(row);
        UpdateChannelsSummary();
    }
    private void UpdateChannelsSummary()
    {
        if (ChannelSummary is null) return;
        ChannelSummary.Text = _channelAssignmentsUnverified ? ChannelVerificationWarning
            : _archiveContext is not null && _channelRows.Count==0 ? "No channels selected. Saving removes this program from its current channel." : _channelRows.Count == 0
            ? "Library only — no channels selected. Removing a saved channel takes this program out of that channel when you save."
            : "Overall inherits this channel’s Overall Frequency. Choose a different frequency or Don’t Air for any time block. Hours use the server’s clock; an episode may finish afterward. Frequencies are relative weights, not airtime percentages.";
        UpdateImportAvailability();
    }
    private void AddSelectedChannel()
    {
        if (_operationRunning || _restoringChannels || ChannelCombo?.SelectedItem is not ChannelChoice { IsLibraryOnly: false } choice) return;
        if (!_channelRows.Any(r => r.ChannelId == choice.Id)) _channelRows.Add(new(new(choice.Id!, choice.Number, choice.Name)));
        ChannelCombo.SelectedIndex = 0;
        UpdateChannelsSummary();
    }
}
