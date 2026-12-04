using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class KnownAppsTests
{
    [Theory]
    [InlineData("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", "Apple Music")]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("MSEdge", "Edge")]
    [InlineData("Chrome", "Chrome")]
    [InlineData("308046B0AF4A39CB", "308046B0AF4A39CB")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Media Player")]
    [InlineData("vlc.exe", "VLC")]
    [InlineData("Contoso.Player_abc123!App", "Player")]
    [InlineData("foobar2000.exe", "foobar2000")]
    [InlineData("", "System Audio")]
    [InlineData(null, "System Audio")]
    public void GetDisplayName_maps_known_and_unknown_apps(string? appId, string expected)
    {
        Assert.Equal(expected, KnownApps.GetDisplayName(appId));
    }

    [Theory]
    [InlineData("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", true)]
    [InlineData("AppleMusic.exe", true)]
    [InlineData("Spotify.exe", false)]
    [InlineData(null, false)]
    public void IsAppleMusic_detects_apple_music(string? appId, bool expected)
    {
        Assert.Equal(expected, KnownApps.IsAppleMusic(appId));
    }

    [Theory]
    [InlineData("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", "AppleMusic")]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("foobar2000.exe", "foobar2000")]
    [InlineData("Contoso.Player_abc123!App", "Contoso.Player_abc123")]
    public void GetCandidateProcessNames_returns_first_candidate(string appId, string expected)
    {
        Assert.Equal(expected, KnownApps.GetCandidateProcessNames(appId).First());
    }

    [Fact]
    public void GetCandidateProcessNames_is_empty_for_blank_id()
    {
        Assert.Empty(KnownApps.GetCandidateProcessNames("  "));
    }

    [Fact]
    public void GetAudioProcessNames_includes_helper_processes()
    {
        Assert.Equal(
            new[] { "AppleMusic", "AMPLibraryAgent" },
            KnownApps.GetAudioProcessNames("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App"));
        Assert.Equal(new[] { "Spotify" }, KnownApps.GetAudioProcessNames("Spotify.exe"));
    }

    [Fact]
    public void Is_compares_against_key_case_insensitively()
    {
        Assert.True(KnownApps.Is("Spotify.exe", "SPOTIFY"));
        Assert.False(KnownApps.Is("Spotify.exe", null));
        Assert.False(KnownApps.Is("Spotify.exe", "applemusic"));
    }
}
