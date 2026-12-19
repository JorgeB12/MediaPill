using MediaPill.Models;
using MediaPill.Services;
using MediaPill.WindowsTests.Infrastructure;
using Xunit;

namespace MediaPill.WindowsTests;

[Collection(WpfTestCollection.Name)]
public sealed class FlyoutWindowProgressTimerTests(WpfApplicationLifetime wpf)
{
    [Fact]
    public void Progress_timer_runs_only_when_visible_playing_and_duration_remaining()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var _settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = false });

        ctx.ShowWithMedia(SyntheticMedia.PlayingSession());

        ctx.Invoke(() => Assert.True(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));
    }

    [Fact]
    public void Progress_timer_stops_when_paused()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var _settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = false });

        ctx.ShowWithMedia(SyntheticMedia.PlayingSession());
        ctx.Invoke(() => Assert.True(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));

        ctx.Invoke(() => ctx.Flyout.UpdateMedia(SyntheticMedia.PlayingSession(isPlaying: false), forceResync: false));
        WpfTestHost.Pump(wpf.Dispatcher);

        ctx.Invoke(() => Assert.False(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));
    }

    [Fact]
    public void Progress_timer_stops_when_flyout_closed()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var _settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = false });

        ctx.ShowWithMedia(SyntheticMedia.PlayingSession());
        ctx.Invoke(() => Assert.True(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));

        ctx.Invoke(() => ctx.Flyout.CloseFlyout());
        WpfTestHost.Pump(wpf.Dispatcher);

        ctx.Invoke(() =>
        {
            Assert.False(ctx.Flyout.IsVisible);
            Assert.False(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout));
        });
    }

    [Fact]
    public void Progress_timer_stops_when_session_cleared()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var _settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = false });

        ctx.ShowWithMedia(SyntheticMedia.PlayingSession());
        ctx.Invoke(() => Assert.True(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));

        ctx.Invoke(() => ctx.Flyout.UpdateMedia(MediaState.Empty, forceResync: true));
        WpfTestHost.Pump(wpf.Dispatcher);

        ctx.Invoke(() =>
        {
            Assert.False(ctx.Flyout.IsVisible);
            Assert.False(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout));
        });
    }

    [Fact]
    public void Progress_timer_restarts_after_close_and_reopen()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var _settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = false });

        var state = SyntheticMedia.PlayingSession();
        ctx.ShowWithMedia(state);
        ctx.Invoke(() => Assert.True(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));

        ctx.Invoke(() => ctx.Flyout.CloseFlyout());
        WpfTestHost.Pump(wpf.Dispatcher);
        ctx.Invoke(() => Assert.False(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));

        ctx.ShowWithMedia(state with { IsPlaying = true });
        ctx.Invoke(() => Assert.True(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));
    }

    [Fact]
    public void Progress_timer_stops_at_track_end_and_when_duration_zero()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var _settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = false });

        ctx.ShowWithMedia(SyntheticMedia.PlayingSession(positionMs: 120_000, durationMs: 120_000));
        WpfTestHost.Pump(wpf.Dispatcher);

        ctx.Invoke(() => Assert.False(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));

        ctx.Invoke(() =>
            ctx.Flyout.UpdateMedia(SyntheticMedia.PlayingSession(positionMs: 10, durationMs: 0), forceResync: true));
        WpfTestHost.Pump(wpf.Dispatcher);

        ctx.Invoke(() => Assert.False(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));
    }

    [Fact]
    public void UltraLowPower_prevents_progress_timer_while_flyout_visible()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var _settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = true });

        ctx.ShowWithMedia(SyntheticMedia.PlayingSession());

        ctx.Invoke(() => Assert.False(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));
    }

    [Fact]
    public void UltraLowPower_toggle_stops_running_progress_timer()
    {
        using var ctx = new FlyoutTestContext(wpf);
        var baseline = new AppSettings { UltraLowPower = false };
        using var _settings = SettingsTestHelper.Override(baseline);

        ctx.ShowWithMedia(SyntheticMedia.PlayingSession());
        ctx.Invoke(() => Assert.True(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));

        var enabled = baseline with { UltraLowPower = true };
        SettingsTestHelper.SetCurrent(enabled);
        ctx.Invoke(() => SettingsTestHelper.RaiseChanged(baseline, enabled));
        WpfTestHost.Pump(wpf.Dispatcher);

        ctx.Invoke(() => Assert.False(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));
    }

    [Fact]
    public void Hidden_flyout_keeps_progress_timer_stopped_even_while_playing()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var _settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = false });

        ctx.Invoke(() => ctx.Flyout.UpdateMedia(SyntheticMedia.PlayingSession(), forceResync: true));
        WpfTestHost.Pump(wpf.Dispatcher);

        ctx.Invoke(() =>
        {
            Assert.False(ctx.Flyout.IsVisible);
            Assert.False(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout));
        });
    }

    [Fact]
    public void Flyout_at_rest_has_no_enabled_progress_timer_after_lifecycle()
    {
        using var ctx = new FlyoutTestContext(wpf);
        using var _settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = false });

        ctx.ShowWithMedia(SyntheticMedia.PlayingSession());
        ctx.Invoke(() => ctx.Flyout.UpdateMedia(SyntheticMedia.PlayingSession(isPlaying: false), forceResync: false));
        ctx.Invoke(() => ctx.Flyout.CloseFlyout());
        WpfTestHost.Pump(wpf.Dispatcher);

        ctx.Invoke(() => Assert.False(FlyoutReflection.IsProgressTimerEnabled(ctx.Flyout)));
    }
}