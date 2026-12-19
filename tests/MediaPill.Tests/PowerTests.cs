using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class PowerTests
{
    [Theory]
    [InlineData(true, true, true, 10, 100, true)]
    [InlineData(false, true, true, 10, 100, false)]
    [InlineData(true, false, true, 10, 100, false)]
    [InlineData(true, true, false, 10, 100, false)]
    [InlineData(true, true, true, 100, 100, false)]
    [InlineData(true, true, true, 0, 0, false)]
    public void ClockRunsOnlyForVisiblePlayback(bool visible, bool session, bool playing,
        double position, double duration, bool expected) =>
        Assert.Equal(expected, TimelineMath.ShouldAnimateProgress(visible, session, playing, position, duration));
}
