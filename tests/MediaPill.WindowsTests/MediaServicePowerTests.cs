using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using MediaPill.Services;
using MediaPill.WindowsTests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace MediaPill.WindowsTests;

[Collection(WpfTestCollection.Name)]
public sealed class MediaServicePowerTests(WpfApplicationLifetime wpf, ITestOutputHelper output)
{
    [Fact]
    public void MediaServiceDoesNotOwnAPollTimer()
    {
        var fields = typeof(MediaService).GetFields(BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotContain(fields, f => typeof(ITimer).IsAssignableFrom(f.FieldType)
            || f.FieldType == typeof(DispatcherTimer) || f.FieldType == typeof(PeriodicTimer));
    }

    [Fact]
    public void HiddenPillUpdatesProgressWithoutStartingATimer()
    {
        using var settings = SettingsTestHelper.Override(new AppSettings { ShowPillProgress = true });
        using var ctx = new FlyoutTestContext(wpf);
        ctx.Invoke(() =>
        {
            // Never show the taskbar window or register real Windows shell hooks.
            var pill = new MainWindow(ctx.Media, ctx.Theme, ctx.Flyout);
            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var state = SyntheticMedia.PlayingSession(5000, 20000, false);
                typeof(MainWindow).GetField("_state", flags)!.SetValue(pill, state);
                var update = typeof(MainWindow).GetMethod("UpdatePillProgress", flags)!;
                update.Invoke(pill, null);
                var scale = (System.Windows.Media.ScaleTransform)pill.FindName("PillProgressScale");
                Assert.Equal(.25, scale.ScaleX);
                typeof(MainWindow).GetField("_state", flags)!.SetValue(pill, state with
                {
                    IsPlaying = true, TimelineLastUpdated = DateTimeOffset.UtcNow.AddSeconds(-5)
                });
                update.Invoke(pill, null);
                Assert.InRange(scale.ScaleX, .50, 1);
                var timers = typeof(MainWindow).GetFields(flags).Where(f => f.FieldType == typeof(DispatcherTimer));
                Assert.All(timers, f => Assert.False(((DispatcherTimer)f.GetValue(pill)!).IsEnabled));
            }
            finally { pill.Close(); }
        });
    }

    [Fact]
    public void VisiblePillTicksOnlyWhilePlayingAndNotInUltraLowPower()
    {
        var on = new AppSettings { ShowPillProgress = true };
        using var settings = SettingsTestHelper.Override(on);
        using var ctx = new FlyoutTestContext(wpf);
        ctx.Invoke(() =>
        {
            var pill = new MainWindow(ctx.Media, ctx.Theme, ctx.Flyout) { ShowActivated = false, Left = -32000, Top = -32000 };
            // Without this handler, showing the window attaches nothing to the real taskbar
            WindowEventTestHelper.SuppressSourceInitialized(pill);
            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var timer = (DispatcherTimer)typeof(MainWindow).GetField("_pillProgressTimer", flags)!.GetValue(pill)!;
                bool TicksWith(AppSettings options, bool playing)
                {
                    SettingsTestHelper.SetCurrent(options);
                    typeof(MainWindow).GetField("_state", flags)!.SetValue(pill,
                        SyntheticMedia.PlayingSession(5000, 20000, playing));
                    typeof(MainWindow).GetMethod("UpdatePillProgress", flags)!.Invoke(pill, null);
                    return timer.IsEnabled;
                }

                pill.Show();
                Assert.Equal(TimeSpan.FromSeconds(1), timer.Interval);
                Assert.True(TicksWith(on, playing: true));
                Assert.False(TicksWith(on, playing: false));
                Assert.True(TicksWith(on, playing: true));
                Assert.False(TicksWith(on with { UltraLowPower = true }, playing: true));
                Assert.True(TicksWith(on, playing: true));
                Assert.False(TicksWith(on with { ShowPillProgress = false }, playing: true));
            }
            finally { pill.Close(); }
        });
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task IdleFlyoutDoesNotTick(bool ultra, bool close)
    {
        using var settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = ultra });
        using var ctx = new FlyoutTestContext(wpf);
        ctx.ShowWithMedia(SyntheticMedia.PlayingSession(isPlaying: ultra || close));
        if (close) ctx.Invoke(ctx.Flyout.CloseFlyout);
        WpfTestHost.Pump(wpf.Dispatcher);
        var timer = wpf.Run(() => FlyoutReflection.ProgressTimer(ctx.Flyout));
        int ticks = 0;
        ctx.Invoke(() => timer.Tick += (_, _) => ticks++);
        var start = wpf.Run(ThreadCpuTime);
        await Task.Delay(2200);
        var cpu = wpf.Run(ThreadCpuTime) - start;
        output.WriteLine($"WPF UI thread CPU: {cpu.TotalMilliseconds:F2} ms over ~2.2 s; ticks: {ticks}");
        Assert.Equal(0, ticks);
        ctx.Invoke(() => Assert.False(timer.IsEnabled));
    }

    // CPU time is diagnostic only: the host, driver and system events vary between machines.
    private static TimeSpan ThreadCpuTime()
    {
        Assert.True(GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user));
        return TimeSpan.FromTicks(kernel + user);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit,
        out long kernel, out long user);
}