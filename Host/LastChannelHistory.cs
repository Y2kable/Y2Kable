namespace Y2Kable;

// Track accepted channel selections by stable ID, including a tune still opening.
public sealed class LastChannelHistory
{
    public string? Current { get; private set; }
    public string? Previous { get; private set; }

    public void Selected(string id)
    {
        if (id == Current) return;
        Previous = Current;
        Current = id;
    }

    public string? Recall(string? selected, Func<string, bool> available, bool fromOnDemand = false)
    {
        // On Demand can return to the most recently selected live channel.
        if (Current is { } current && (fromOnDemand || current != selected) && available(current)) return current;
        return Previous is { } previous && previous != selected && available(previous) ? previous : null;
    }
}
