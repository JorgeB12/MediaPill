using MediaPill.Models;

namespace MediaPill.WindowsTests.Infrastructure;

internal static class SyntheticMedia
{
    public static MediaState PlayingSession(
        double positionMs = 30_000,
        double durationMs = 180_000,
        bool isPlaying = true,
        bool hasSession = true) =>
        new(
            HasSession: hasSession,
            SourceAppId: "MediaPill.Tests.Synthetic",
            SourceDisplayName: "Synthetic Player",
            Title: "Synthetic Track",
            Artist: "Test Artist",
            Album: string.Empty,
            ThumbnailBytes: null,
            IsPlaying: isPlaying,
            CanSeek: true,
            RawPositionMs: positionMs,
            PositionMs: positionMs,
            DurationMs: durationMs,
            TimelineLastUpdated: DateTimeOffset.UtcNow,
            LastUpdated: DateTimeOffset.UtcNow,
            SessionIndex: 0,
            SessionCount: 1);
}