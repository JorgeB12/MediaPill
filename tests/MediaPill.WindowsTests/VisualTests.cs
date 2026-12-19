using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaPill.Services;
using MediaPill.WindowsTests.Infrastructure;
using Xunit;

namespace MediaPill.WindowsTests;

[Collection(WpfTestCollection.Name)]
public class VisualTests(WpfApplicationLifetime wpf)
{
    [Fact]
    public void BadgeFollowsSourceAndClearsOnDisable()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var settings = SettingsTestHelper.Override(new AppSettings { ShowSourceBadge = true });
        ctx.Invoke(() =>
        {
            var state = SyntheticMedia.PlayingSession() with { SourceAppId = "SyntheticPlayerA" };
            var badge = (Border)ctx.Flyout.FindName("FlyoutBadge");
            ctx.Flyout.UpdateMedia(state, true);
            Assert.Equal(Visibility.Visible, badge.Visibility);
            Assert.NotNull(badge.Child);
            ctx.Flyout.UpdateMedia(state with { SourceAppId = "SyntheticPlayerB" }, false);
            Assert.Equal("SyntheticPlayerB", badge.Tag);
            SettingsTestHelper.SetCurrent(new AppSettings { ShowSourceBadge = false });
            ctx.Flyout.UpdateMedia(state, true);
            Assert.Equal(Visibility.Collapsed, badge.Visibility);
            Assert.Null(badge.Child);
        });
    }

    [Fact]
    public void BadgeIconLosesItsMarginAndDarkCircle()
    {
        wpf.Run(() =>
        {
            // 30x30 transparent canvas with a 10x8 opaque glyph at (10, 12)
            var pixels = new byte[30 * 30 * 4];
            for (int y = 12; y < 20; y++)
                for (int x = 10; x < 20; x++)
                    pixels[(y * 30 + x) * 4 + 3] = 255;
            var padded = BitmapSource.Create(30, 30, 96, 96, PixelFormats.Bgra32, null, pixels, 120);
            var trimmed = Helpers.SourceBadge.TrimMargin(padded);
            Assert.Equal((10, 8), (trimmed.PixelWidth, trimmed.PixelHeight));

            var empty = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, new byte[64], 16);
            Assert.Same(empty, Helpers.SourceBadge.TrimMargin(empty));

            var badge = new Border { Background = Brushes.Black };
            Helpers.SourceBadge.ShowIcon(badge, trimmed);
            Assert.Null(badge.Background);
            Assert.Same(trimmed, Assert.IsType<Image>(badge.Child).Source);
        });
    }

    [Fact]
    public void ArtworkGradientIsCachedAndClearedForMissingArt()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var settings = SettingsTestHelper.Override(new AppSettings { ArtworkBackground = true });
        ctx.Invoke(() =>
        {
            using var bytes = new System.IO.MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32,
                null, new byte[] { 0, 0, 255, 255, 255, 0, 0, 255 }, 8)));
            encoder.Save(bytes);
            var state = SyntheticMedia.PlayingSession() with { ThumbnailBytes = bytes.ToArray() };
            ctx.Flyout.UpdateMedia(state, true);
            var tint = ctx.Flyout.Resources["FlyoutTintBrush"];
            if (!SystemParameters.HighContrast) Assert.True(Assert.IsType<LinearGradientBrush>(tint).IsFrozen);
            ctx.Flyout.UpdateMedia(state with { PositionMs = 400 }, false);
            Assert.Same(tint, ctx.Flyout.Resources["FlyoutTintBrush"]);
            ctx.Flyout.UpdateMedia(state with { ThumbnailBytes = null }, false);
            Assert.IsType<SolidColorBrush>(ctx.Flyout.Resources["FlyoutTintBrush"]);
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void TitleMotionRespectsSettingsAndDoesNotRestartForProgress(bool ultra, bool enabled)
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var settings = SettingsTestHelper.Override(new AppSettings
            { UltraLowPower = ultra, TrackTransitions = enabled });
        var state = SyntheticMedia.PlayingSession();
        ctx.ShowWithMedia(state);
        ctx.Invoke(() =>
        {
            var title = (TextBlock)ctx.Flyout.FindName("FlyoutTitleText");
            var next = state with { Title = "New track" };
            ctx.Flyout.UpdateMedia(next, false);
            var transform = title.RenderTransform;
            Assert.Equal(!ultra && enabled && SystemParameters.ClientAreaAnimation, transform is TranslateTransform);
            ctx.Flyout.UpdateMedia(next with { PositionMs = 8000 }, false);
            Assert.Same(transform, title.RenderTransform);
        });
    }
}
