namespace Y2Kable;

// The viewer remembers an explicit choice. Unset preserves existing program tags.
public sealed class TemporaryPictureCrop
{
    public bool? Choice { get; private set; }
    public bool HasChoice => Choice.HasValue;
    public bool Enabled => Choice == true;
    public void Toggle() => Choice = !Enabled;
    public void Restore(bool? value) => Choice = value;
    public void Reset() => Choice = null;
    public void Observe(string identity) { }
    public bool Resolve(bool saved) => Choice ?? saved;
}
