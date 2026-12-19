using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class PowerTests
{
    [Theory]
    [InlineData(true, true, true, false, 10, 100, true)]
    [InlineData(false, true, true, false, 10, 100, false)]
    [InlineData(true, false, true, false, 10, 100, false)]
    [InlineData(true, true, false, false, 10, 100, false)]
    [InlineData(true, true, true, true, 10, 100, false)]
    [InlineData(true, true, true, false, 100, 100, false)]
    [InlineData(true, true, true, false, 0, 0, false)]
    public void ClockRunsOnlyForVisiblePlayback(bool visible, bool session, bool playing,
        bool ultra, double position, double duration, bool expected) =>
        Assert.Equal(expected, TimelineMath.ShouldAnimateProgress(visible, session, playing, ultra, position, duration));
}
