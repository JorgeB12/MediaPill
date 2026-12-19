namespace MediaPill.Services;

/// <summary>Pure playback-position math shared by the media service and the flyout progress bar.</summary>
public static class TimelineMath
{
    public static bool ShouldAnimateProgress(bool visible, bool hasSession, bool playing,
        bool ultraLowPower, double positionMs, double durationMs) =>
        visible && hasSession && playing && !ultraLowPower && positionMs < durationMs && durationMs > 0;

    /// <summary>
    /// Converts raw GSMTC timeline properties into (raw position, interpolated position, duration) in ms.
    /// GSMTC only updates Position occasionally, so while playing we add the time elapsed since
    /// LastUpdatedTime — unless that elapsed time is implausible (longer than the track), which means
    /// the source stopped reporting and we shouldn't extrapolate.
    /// </summary>
    public static (double RawPositionMs, double PositionMs, double DurationMs) Compute(
        TimeSpan start,
        TimeSpan end,
        TimeSpan position,
        DateTimeOffset lastUpdated,
        bool isPlaying,
        DateTimeOffset now)
    {
        double durationMs = end > start ? (end - start).TotalMilliseconds : 0;
        double rawMs = position > start ? (position - start).TotalMilliseconds : 0;

        double posMs = rawMs + ElapsedSince(lastUpdated, isPlaying, durationMs, now);
        if (durationMs > 0 && posMs > durationMs)
        {
            posMs = durationMs;
        }

        return (Math.Max(0, rawMs), Math.Max(0, posMs), durationMs);
    }

    /// <summary>
    /// Position "right now" for a state captured earlier: raw position plus elapsed time while playing,
    /// otherwise the last known interpolated position. Clamped to [0, duration].
    /// </summary>
    public static double InstantPosition(
        double rawPositionMs,
        double lastPositionMs,
        double durationMs,
        DateTimeOffset lastUpdated,
        bool isPlaying,
        DateTimeOffset now)
    {
        double pos = rawPositionMs;
        if (isPlaying && lastUpdated > DateTimeOffset.UnixEpoch)
        {
            pos += ElapsedSince(lastUpdated, isPlaying, durationMs, now);
        }
        else if (lastPositionMs > pos)
        {
            pos = lastPositionMs;
        }

        return durationMs > 0 ? Math.Clamp(pos, 0, durationMs) : Math.Max(0, pos);
    }

    private static double ElapsedSince(DateTimeOffset lastUpdated, bool isPlaying, double durationMs, DateTimeOffset now)
    {
        if (!isPlaying || lastUpdated <= DateTimeOffset.UnixEpoch) return 0;

        double elapsedMs = (now - lastUpdated).TotalMilliseconds;
        return elapsedMs > 0 && (durationMs <= 0 || elapsedMs <= durationMs) ? elapsedMs : 0;
    }
}
