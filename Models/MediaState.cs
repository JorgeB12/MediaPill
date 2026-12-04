namespace MediaPill.Models;

public enum RepeatMode
{
    None,
    Track,
    List
}

public sealed record MediaState(
    bool HasSession,
    string SourceAppId,
    string SourceDisplayName,
    string Title,
    string Artist,
    string Album,
    byte[]? ThumbnailBytes,
    bool IsPlaying,
    bool CanSeek,
    double RawPositionMs,
    double PositionMs,
    double DurationMs,
    DateTimeOffset TimelineLastUpdated,
    DateTimeOffset LastUpdated,
    int SessionIndex,
    int SessionCount,
    bool CanShuffle = false,
    bool IsShuffleActive = false,
    bool CanRepeat = false,
    RepeatMode Repeat = RepeatMode.None)
{
    public static MediaState Empty => new(
        HasSession: false,
        SourceAppId: string.Empty,
        SourceDisplayName: string.Empty,
        Title: string.Empty,
        Artist: string.Empty,
        Album: string.Empty,
        ThumbnailBytes: null,
        IsPlaying: false,
        CanSeek: false,
        RawPositionMs: 0,
        PositionMs: 0,
        DurationMs: 0,
        TimelineLastUpdated: DateTimeOffset.MinValue,
        LastUpdated: DateTimeOffset.UtcNow,
        SessionIndex: 0,
        SessionCount: 0);
}
