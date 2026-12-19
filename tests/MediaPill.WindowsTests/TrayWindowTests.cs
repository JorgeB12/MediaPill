using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaPill.Services;
using MediaPill.WindowsTests.Infrastructure;
using Xunit;
using L = MediaPill.Services.LocalizationService;

namespace MediaPill.WindowsTests;

[Collection(WpfTestCollection.Name)]
public class TrayWindowTests(WpfApplicationLifetime wpf)
{
    [Theory]
    [InlineData(AppLanguage.Spanish)]
    [InlineData(AppLanguage.English)]
    public void MenuGroupsOptionsAndKeepsChangesInPlace(AppLanguage language)
    {
        using var settings = SettingsTestHelper.Override(new AppSettings { UltraLowPower = true, IgnoredApps = ["chrome"] });
        using var ctx = new FlyoutTestContext(wpf);
        ctx.Invoke(() =>
        {
            var languageField = typeof(L).GetField("_currentLanguage", BindingFlags.Static | BindingFlags.NonPublic)!;
            var initial = L.CurrentLanguage;
            languageField.SetValue(null, language);
            bool toggled = false;
            var tray = new TrayWindow(ctx.Media, ctx.Theme, ctx.Flyout, true,
                () => toggled = true, () => Task.CompletedTask, () => { });
            T Row<T>(string label) where T : FrameworkElement =>
                tray.Rows.Children.OfType<T>().Single(item => AutomationProperties.GetName(item) == label);
            void Click(string label) => Row<Button>(label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try
            {
                tray.ShowActivated = false;
                tray.Topmost = false;
                tray.Left = tray.Top = -32000;
                tray.Show();
                Assert.True(Assert.IsAssignableFrom<BitmapSource>(tray.AppLogo.Source).PixelWidth >= tray.AppLogo.Width * 2);
                Assert.Equal(2, tray.Rows.Children.OfType<CheckBox>().Count());
                Assert.Equal(Visibility.Collapsed, tray.Play.Visibility);
                Row<CheckBox>(L.ShowPill).RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Assert.True(toggled);
                tray.ShowMedia(SyntheticMedia.PlayingSession() with { Title = "Mar de fondo", Artist = "Luna Sur" });
                Assert.Equal(Visibility.Visible, tray.Play.Visibility);
                Assert.Equal("Mar de fondo", tray.Track.Text);
                ShowLayout(tray, language, "home");

                Click(L.Appearance);
                Assert.Equal(L.Appearance, tray.Heading.Text);
                Assert.False(Row<CheckBox>(L.TrackTransitions).IsEnabled);
                Assert.False(Row<CheckBox>(L.TitleMarquee).IsEnabled);
                Assert.True(Row<CheckBox>(L.ArtworkBackground).IsEnabled);
                ShowLayout(tray, language, "appearance");
                tray.BackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Click(L.Playback);
                Assert.False(Row<CheckBox>(L.ResumeOnReconnect).IsEnabled);
                ShowLayout(tray, language, "playback");
                Click(L.Ignore);
                Assert.True(Row<CheckBox>("Chrome").IsChecked);
                ShowLayout(tray, language, "ignore");
                tray.BackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(L.Playback, tray.Heading.Text);
                tray.Navigate(TrayWindow.Page.Taskbar);
                Assert.Equal(3, tray.Rows.Children.OfType<CheckBox>().Count());
                tray.Navigate(TrayWindow.Page.General);
                Assert.False(Row<CheckBox>(L.CheckForUpdates).IsEnabled);
                Assert.NotNull(Row<Button>("Español"));
                Assert.NotNull(Row<Button>("English"));
                tray.Navigate(TrayWindow.Page.Home);
                tray.SetUpdate(new UpdateInfo(new Version(1, 2, 3), "v1.2.3", "https://example.org"), false);
                Assert.True(Row<Button>(L.InstallUpdate("1.2.3")).IsEnabled);
            }
            finally
            {
                tray.Close();
                languageField.SetValue(null, initial);
            }
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [Fact]
    public void ClosingWhileActiveDoesNotCloseTwice()
    {
        const int wmActivate = 0x0006;
        using var ctx = new FlyoutTestContext(wpf);
        ctx.Invoke(() =>
        {
            var errors = new List<Exception>();
            System.Windows.Threading.DispatcherUnhandledExceptionEventHandler onError = (_, e) =>
            {
                errors.Add(e.Exception);
                e.Handled = true;
            };
            wpf.Dispatcher.UnhandledException += onError;
            try
            {
                var tray = new TrayWindow(ctx.Media, ctx.Theme, ctx.Flyout, true,
                    () => { }, () => Task.CompletedTask, () => { })
                { ShowActivated = false, Topmost = false, Left = -32000, Top = -32000 };
                bool closed = false, deactivated = false;
                tray.Show();
                var hwnd = new System.Windows.Interop.WindowInteropHelper(tray).Handle;
                // Drive activation through messages so the test doesn't depend on the desktop's foreground window
                SendMessage(hwnd, wmActivate, 1, 0);
                Assert.True(tray.IsActive);
                tray.Deactivated += (_, _) => deactivated = true;
                tray.Closed += (_, _) => closed = true;
                tray.Closing += (_, _) => SendMessage(hwnd, wmActivate, 0, 0);

                tray.Close();

                Assert.Empty(errors);
                Assert.True(deactivated);
                Assert.True(closed);
            }
            finally { wpf.Dispatcher.UnhandledException -= onError; }
        });
    }

    private static void ShowLayout(TrayWindow tray, AppLanguage language, string page)
    {
        var root = tray.PanelRoot;
        tray.UpdateLayout();
        Assert.InRange(root.ActualHeight, 100, tray.MaxHeight);
        Assert.True(tray.Scroll.ExtentWidth <= tray.Scroll.ViewportWidth + 1);
        if (page != "ignore") Assert.True(tray.Scroll.ScrollableHeight <= 1);
        if (Environment.GetEnvironmentVariable("MEDIAPILL_TRAY_PREVIEW") != "1") return;
        var png = new PngBitmapEncoder();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(Path.GetTempPath(), $"MediaPill-{language}-{page}.png"));
        png.Save(output);
    }

    [Theory]
    [InlineData(1900, 1070, 0, 0, 8)]
    [InlineData(-1900, 20, -1920, 0, 12)]
    [InlineData(1890, -35, 0, -1080, 16)]
    public void MenuStaysOnMonitor(int x, int y, int left, int top, int gap)
    {
        var area = new System.Drawing.Rectangle(left, top, 1920, 1032);
        var result = TrayWindow.Place(new System.Drawing.Point(x, y), area, 480, 660, gap);
        Assert.InRange(result.X, area.Left + gap, area.Right - 480 - gap);
        Assert.InRange(result.Y, area.Top + gap, area.Bottom - 660 - gap);
    }
}
