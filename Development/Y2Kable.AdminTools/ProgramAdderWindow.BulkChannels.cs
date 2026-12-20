namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    private void CopyBulkChannelsTo(ProgramAdderWindow destination, bool assignments, bool weights)
    {
        if (ReferenceEquals(this, destination) || (!assignments && !weights)) return;

        // Reuse matching destination rows, including pending bumper choices.
        // RestoreChannels would also replace the saved baseline for registration.
        var existing = destination._channelRows.ToArray();
        if (assignments) destination._channelRows.Clear();
        foreach (var source in _channelRows)
        {
            var row = existing.FirstOrDefault(r =>
                string.Equals(r.ChannelId, source.ChannelId, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                if (!assignments) continue;
                var channel = source.ToAssignment();
                row = new ChannelAssignmentRow(new(channel.ChannelId, channel.Number, channel.Name));
                row.ResolveIdentity(destination._currentChannelChoices);
            }
            if (weights)
            {
                // Copy the choices themselves to distinguish Overall from Don't Air.
                row.Frequency = source.Frequency;
                row.Morning = source.Morning;
                row.Day = source.Day;
                row.Evening = source.Evening;
                row.Night = source.Night;
                row.LateNight = source.LateNight;
            }
            if (assignments) destination._channelRows.Add(row);
        }
        destination.UpdateChannelsSummary();
    }
}
