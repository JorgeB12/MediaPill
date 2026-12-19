using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class SourceFilterTests
{
    [Theory]
    [InlineData("chrome.exe", false, "CHROME", false)]
    [InlineData("AppleInc.AppleMusic_xyz!App", true, "applemusic", false)]
    [InlineData("SpotifyAB.SpotifyMusic_xyz!App", true, "chrome", true)]
    [InlineData("Unknown.App", true, "chrome", false)]
    [InlineData("Unknown.App", false, "unknown.app", false)]
    [InlineData("Unknown.App", false, "chrome", true)]
    [InlineData("chrome.exe", true, "spotify", false)]
    public void AppliesFilterBeforeSelection(string app, bool music, string ignored, bool expected) =>
        Assert.Equal(expected, KnownApps.IsAllowed(app, music, [ignored]));

    [Fact]
    public void RemovingPinnedAppReturnsToAutomaticSelection()
    {
        SessionInfo[] sessions = [new("chrome.exe", true), new("Spotify.exe", true)];
        var filtered = sessions.Where(s => KnownApps.IsAllowed(s.AppId, false, ["chrome"])).ToArray();
        var selected = SessionSelector.Select(filtered, "chrome.exe", "chrome.exe", null);
        Assert.Null(selected.PinnedAppId);
        Assert.Equal("Spotify.exe", filtered[selected.Index].AppId);
    }
}
