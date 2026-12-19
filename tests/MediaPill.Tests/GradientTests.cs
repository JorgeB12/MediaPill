using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class GradientTests
{
    [Fact]
    public void ExtractsTwoDistinctColorsFromBgra()
    {
        byte[] pixels = [0, 0, 255, 255, 0, 0, 255, 255, 255, 0, 0, 255];
        var primary = ArtworkColor.Dominant(pixels, out var secondary);
        Assert.Equal(((byte)255, (byte)0, (byte)0), primary);
        Assert.Equal(((byte)0, (byte)0, (byte)255), secondary);
    }

    [Fact]
    public void SingleHueDoesNotInventAnotherColor()
    {
        ArtworkColor.Dominant([0, 0, 255, 255], out var secondary);
        Assert.Null(secondary);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BoundsContrastEvenWithExtremeArtwork(bool subtle)
    {
        Assert.True(ArtworkColor.Background((0, 0, 0), true, subtle).R >= 200);
        Assert.True(ArtworkColor.Background((255, 255, 255), false, subtle).R <= 66);
    }
}
