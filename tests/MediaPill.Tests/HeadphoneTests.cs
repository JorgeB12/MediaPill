using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class HeadphoneTests
{
    [Theory]
    [InlineData(3, "USB", true)]
    [InlineData(5, "Bluetooth", true)]
    [InlineData(null, "Auriculares", true)]
    [InlineData(null, "AirPods Pro", true)]
    [InlineData(1, "Speakers", false)]
    [InlineData(9, "HDMI", false)]
    public void DetectsPrivateAudio(int? factor, string name, bool expected) =>
        Assert.Equal(expected, HeadphonePolicy.IsHeadphones(factor, name));

    [Fact]
    public void OnlyPlayingOnLostDefaultHeadphonesIsPaused()
    {
        var policy = new HeadphonePolicy();
        policy.SetDefault("buds", 0);
        Assert.False(policy.ShouldPause("buds", true, false, 10));
        Assert.False(policy.ShouldPause("other", true, true, 10));
        Assert.False(policy.ShouldPause("buds", false, true, 10));
        Assert.True(policy.ShouldPause("buds", true, true, 10));
        policy.SetDefault("speakers", 20);
        Assert.True(policy.ShouldPause("buds", true, true, 30));
        Assert.False(policy.ShouldPause("buds", true, true, 3000));
    }

    [Fact]
    public void ResumeOnlyWhenSameDefaultAndPausedTrackReturnPromptly()
    {
        var policy = new HeadphonePolicy();
        policy.SetDefault("buds", 0);
        Assert.False(policy.CanResume("other", true, true, 300));
        Assert.False(policy.CanResume("buds", false, true, 300));
        Assert.False(policy.CanResume("buds", true, false, 300));
        Assert.False(policy.CanResume("buds", true, true, 300001));
        Assert.True(policy.CanResume("buds", true, true, 300));
    }
}
