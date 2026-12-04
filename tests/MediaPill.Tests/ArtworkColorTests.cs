using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class ArtworkColorTests
{
    private static byte[] Pixels(params (byte R, byte G, byte B, int Count)[] runs)
    {
        var list = new List<byte>();
        foreach (var (r, g, b, count) in runs)
        {
            for (int i = 0; i < count; i++)
            {
                list.AddRange(new byte[] { b, g, r, 255 });
            }
        }
        return list.ToArray();
    }

    [Fact]
    public void Grayscale_artwork_has_no_dominant_color()
    {
        var px = Pixels((0, 0, 0, 50), (128, 128, 128, 50), (255, 255, 255, 50));
        Assert.Null(ArtworkColor.Dominant(px));
    }

    [Fact]
    public void Picks_the_vivid_color_over_gray_background()
    {
        var px = Pixels((40, 40, 40, 80), (220, 30, 30, 20));
        var c = ArtworkColor.Dominant(px);
        Assert.NotNull(c);
        Assert.Equal((220, 30, 30), (c!.Value.R, c.Value.G, c.Value.B));
    }

    [Fact]
    public void Picks_the_hue_with_most_weight()
    {
        var px = Pixels((20, 60, 230, 60), (230, 200, 20, 30));
        var c = ArtworkColor.Dominant(px)!.Value;
        Assert.True(c.B > c.R && c.B > c.G, $"expected blue, got {c}");
    }

    [Fact]
    public void Transparent_pixels_are_ignored()
    {
        var px = new byte[] { 0, 0, 255, 0, 0, 0, 255, 0 }; // red but alpha 0
        Assert.Null(ArtworkColor.Dominant(px));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForTheme_keeps_lightness_readable(bool light)
    {
        foreach (var color in new (byte, byte, byte)[] { (10, 0, 40), (250, 250, 200), (200, 30, 30) })
        {
            var (r, g, b) = ArtworkColor.ForTheme(color, light);
            double lum = (Math.Max(r, Math.Max(g, b)) + Math.Min(r, Math.Min(g, b))) / 2.0 / 255.0;
            if (light) Assert.InRange(lum, 0.28, 0.47);
            else Assert.InRange(lum, 0.58, 0.77);
        }
    }

    [Theory]
    [InlineData(false, 232)]
    [InlineData(true, 56)]
    public void ForTheme_gives_monochrome_artwork_a_neutral_tint(bool light, byte expected)
    {
        Assert.Equal((expected, expected, expected), ArtworkColor.ForTheme(ArtworkColor.Monochrome, light));
        Assert.Equal((expected, expected, expected), ArtworkColor.ForTheme((30, 30, 32), light));
    }

    [Theory]
    [InlineData(255, 0, 0, 0)]
    [InlineData(0, 255, 0, 120)]
    [InlineData(0, 0, 255, 240)]
    public void ToHsv_hue(byte r, byte g, byte b, double expectedHue)
    {
        Assert.Equal(expectedHue, ArtworkColor.ToHsv(r, g, b).H, 3);
    }
}
