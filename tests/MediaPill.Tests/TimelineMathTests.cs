using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class TimelineMathTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Paused_track_reports_raw_position()
    {
        var (raw, pos, dur) = TimelineMath.Compute(
            TimeSpan.Zero, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(30),
            Now.AddSeconds(-10), isPlaying: false, Now);

        Assert.Equal(30_000, raw);
        Assert.Equal(30_000, pos);
        Assert.Equal(180_000, dur);
    }

    [Fact]
    public void Playing_track_interpolates_elapsed_time()
    {
        var (raw, pos, _) = TimelineMath.Compute(
            TimeSpan.Zero, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(30),
            Now.AddSeconds(-10), isPlaying: true, Now);

        Assert.Equal(30_000, raw);
        Assert.Equal(40_000, pos);
    }

    [Fact]
    public void Interpolation_is_clamped_to_duration()
    {
        var (_, pos, _) = TimelineMath.Compute(
            TimeSpan.Zero, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(55),
            Now.AddSeconds(-10), isPlaying: true, Now);

        Assert.Equal(60_000, pos);
    }

    [Fact]
    public void Stale_timestamp_longer_than_track_is_not_extrapolated()
    {
        var (_, pos, _) = TimelineMath.Compute(
            TimeSpan.Zero, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(10),
            Now.AddMinutes(-5), isPlaying: true, Now);

        Assert.Equal(10_000, pos);
    }

    [Fact]
    public void Non_zero_start_time_is_subtracted()
    {
        var (raw, _, dur) = TimelineMath.Compute(
            TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(65), TimeSpan.FromSeconds(15),
            DateTimeOffset.MinValue, isPlaying: true, Now);

        Assert.Equal(10_000, raw);
        Assert.Equal(60_000, dur);
    }

    [Fact]
    public void Unknown_duration_does_not_clamp()
    {
        var (_, pos, dur) = TimelineMath.Compute(
            TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromSeconds(30),
            Now.AddSeconds(-5), isPlaying: true, Now);

        Assert.Equal(0, dur);
        Assert.Equal(35_000, pos);
    }

    [Fact]
    public void InstantPosition_interpolates_while_playing()
    {
        double pos = TimelineMath.InstantPosition(30_000, 31_000, 180_000, Now.AddSeconds(-2), true, Now);
        Assert.Equal(32_000, pos);
    }

    [Fact]
    public void InstantPosition_uses_last_known_position_when_paused()
    {
        double pos = TimelineMath.InstantPosition(30_000, 31_000, 180_000, Now.AddSeconds(-2), false, Now);
        Assert.Equal(31_000, pos);
    }

    [Fact]
    public void InstantPosition_is_clamped()
    {
        Assert.Equal(180_000, TimelineMath.InstantPosition(200_000, 0, 180_000, DateTimeOffset.MinValue, false, Now));
        Assert.Equal(0, TimelineMath.InstantPosition(-5, -5, 0, DateTimeOffset.MinValue, false, Now));
    }
}
