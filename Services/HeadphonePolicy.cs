namespace MediaPill.Services;

/// <summary>Only removal of the default headphones counts, never a manual output switch.</summary>
public sealed class HeadphonePolicy
{
    private string _current = "";
    private string _previous = "";
    private long _changedAt;

    public static bool IsHeadphones(int? formFactor, string name)
    {
        // Windows EndpointFormFactor: Headphones, Headset.
        if (formFactor is 3 or 5) return true;
        string[] hints = ["headphone", "headset", "auricular", "audífono", "audifono", "airpods", "earbuds", "cascos"];
        return hints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));
    }

    public void SetDefault(string id, long now)
    {
        if (string.Equals(_current, id, StringComparison.OrdinalIgnoreCase)) return;
        _previous = _current;
        _current = id;
        _changedAt = now;
    }

    public bool ShouldPause(string removedId, bool headphones, bool playing, long now)
    {
        // Windows can report the new default before the old device's removal.
        return headphones && playing && removedId.Length > 0 &&
            (string.Equals(removedId, _current, StringComparison.OrdinalIgnoreCase) ||
             (now - _changedAt <= 2000 && string.Equals(removedId, _previous, StringComparison.OrdinalIgnoreCase)));
    }

    public bool CanResume(string id, bool active, bool samePausedTrack, long elapsedMs) =>
        active && samePausedTrack && elapsedMs is >= 0 and <= 300_000 &&
        string.Equals(id, _current, StringComparison.OrdinalIgnoreCase);
}
