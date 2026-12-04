using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class SessionSelectorTests
{
    private const string Apple = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";
    private const string Chrome = "Chrome";
    private const string Spotify = "Spotify.exe";

    private static SessionInfo S(string id, bool playing = false) => new(id, playing);

    [Fact]
    public void No_sessions_returns_minus_one_and_clears_pin()
    {
        var result = SessionSelector.Select(Array.Empty<SessionInfo>(), Spotify, null, KnownApps.AppleMusicKey);
        Assert.Equal(-1, result.Index);
        Assert.Null(result.PinnedAppId);
    }

    [Fact]
    public void Pinned_session_wins_even_if_another_is_playing()
    {
        var sessions = new[] { S(Apple, playing: true), S(Spotify) };
        var result = SessionSelector.Select(sessions, Spotify, Apple, KnownApps.AppleMusicKey);
        Assert.Equal(1, result.Index);
        Assert.Equal(Spotify, result.PinnedAppId);
    }

    [Fact]
    public void Pin_is_dropped_when_pinned_session_disappears()
    {
        var sessions = new[] { S(Chrome, playing: true) };
        var result = SessionSelector.Select(sessions, Spotify, Chrome, KnownApps.AppleMusicKey);
        Assert.Equal(0, result.Index);
        Assert.Null(result.PinnedAppId);
    }

    [Fact]
    public void Playing_priority_app_beats_playing_current_session()
    {
        var sessions = new[] { S(Chrome, playing: true), S(Apple, playing: true) };
        var result = SessionSelector.Select(sessions, null, Chrome, KnownApps.AppleMusicKey);
        Assert.Equal(1, result.Index);
    }

    [Fact]
    public void Paused_priority_app_does_not_beat_playing_session()
    {
        var sessions = new[] { S(Apple), S(Chrome, playing: true) };
        var result = SessionSelector.Select(sessions, null, Apple, KnownApps.AppleMusicKey);
        Assert.Equal(1, result.Index);
    }

    [Fact]
    public void Priority_rule_can_be_disabled()
    {
        var sessions = new[] { S(Chrome, playing: true), S(Apple, playing: true) };
        var result = SessionSelector.Select(sessions, null, Chrome, priorityAppKey: null);
        Assert.Equal(0, result.Index);
    }

    [Fact]
    public void Priority_can_be_another_app()
    {
        var sessions = new[] { S(Apple, playing: true), S(Spotify, playing: true) };
        var result = SessionSelector.Select(sessions, null, Apple, "spotify");
        Assert.Equal(1, result.Index);
    }

    [Fact]
    public void Playing_current_session_preferred_over_other_playing()
    {
        var sessions = new[] { S(Chrome, playing: true), S(Spotify, playing: true) };
        var result = SessionSelector.Select(sessions, null, Spotify, KnownApps.AppleMusicKey);
        Assert.Equal(1, result.Index);
    }

    [Fact]
    public void Nothing_playing_falls_back_to_current_then_first()
    {
        var sessions = new[] { S(Chrome), S(Spotify) };
        Assert.Equal(1, SessionSelector.Select(sessions, null, Spotify, null).Index);
        Assert.Equal(0, SessionSelector.Select(sessions, null, "gone", null).Index);
        Assert.Equal(0, SessionSelector.Select(sessions, null, null, null).Index);
    }

    [Theory]
    [InlineData(0, 1, 3, 1)]
    [InlineData(2, 1, 3, 0)]
    [InlineData(0, -1, 3, 2)]
    [InlineData(5, -1, 3, 1)]
    [InlineData(0, 1, 0, -1)]
    public void Cycle_wraps_around(int current, int delta, int count, int expected)
    {
        Assert.Equal(expected, SessionSelector.Cycle(current, delta, count));
    }
}
