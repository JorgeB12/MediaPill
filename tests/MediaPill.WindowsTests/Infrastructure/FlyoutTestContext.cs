using System.Windows;
using MediaPill;
using MediaPill.Models;
using MediaPill.Services;

namespace MediaPill.WindowsTests.Infrastructure;

internal sealed class FlyoutTestContext : IDisposable
{
    private readonly WpfApplicationLifetime _lifetime;

    public MediaService Media { get; }
    public ThemeService Theme { get; }
    public FlyoutWindow Flyout { get; }

    public FlyoutTestContext(WpfApplicationLifetime lifetime)
    {
        _lifetime = lifetime;

        MediaService media = null!;
        ThemeService theme = null!;
        FlyoutWindow flyout = null!;

        _lifetime.Run(() =>
        {
            media = new MediaService();
            theme = new ThemeService();
            flyout = new FlyoutWindow(media, theme);
            ConfigureOffScreen(flyout);
            WindowEventTestHelper.SuppressDeactivatedAutoClose(flyout);
        });

        Media = media;
        Theme = theme;
        Flyout = flyout;
    }

    public static void ConfigureOffScreen(Window window)
    {
        window.Left = -32_000;
        window.Top = -32_000;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStyle = WindowStyle.ToolWindow;
        window.ResizeMode = ResizeMode.NoResize;
        window.Width = 340;
        window.Height = 144;
    }

    public void ShowWithMedia(MediaState state)
    {
        _lifetime.Run(() =>
        {
            // First pass may run while hidden; show, then sync again so SyncTimerState sees IsVisible.
            Flyout.UpdateMedia(state, forceResync: true);
            if (!Flyout.IsVisible)
            {
                Flyout.Show();
            }

            Flyout.UpdateMedia(state, forceResync: false);
        });
        WpfTestHost.Pump(_lifetime.Dispatcher);
    }

    public void Invoke(Action action) => _lifetime.Run(action);

    public void Dispose()
    {
        _lifetime.Run(() =>
        {
            if (Flyout.IsVisible)
            {
                Flyout.Hide();
            }

            Flyout.Close();
            Theme.Dispose();
            Media.Dispose();
        });
    }
}