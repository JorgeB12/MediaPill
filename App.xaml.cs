using System.Drawing;
using System.Threading;
using System.Windows;
using MediaPill.Services;
using Forms = System.Windows.Forms;

namespace MediaPill;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\MediaPill_SingleInstance_Mutex";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private Forms.NotifyIcon? _trayIcon;
    private TrayWindow? _trayWindow;
    private Icon? _appIcon;
    private MainWindow? _mainWindow;
    private readonly List<MainWindow> _secondaryWindows = new();
    private UpdateInfo? _pendingUpdate;
    private bool _installingUpdate;
    private Action? _balloonClickAction;
    private FlyoutWindow? _flyoutWindow;
    private MediaService? _mediaService;
    private AudioOutputs? _audioOutputs;
    private ThemeService? _themeService;

    protected override async void OnStartup(StartupEventArgs e)
    {
        RegisterGlobalExceptionHandlers();

        _singleInstanceMutex = new Mutex(
            initiallyOwned: true,
            name: SingleInstanceMutexName,
            createdNew: out bool createdNew);
        _ownsMutex = createdNew;

        bool afterUpdate = e.Args.Any(a => string.Equals(a, "--updated", StringComparison.OrdinalIgnoreCase));
        if (!createdNew)
        {
            // Right after an update the previous copy may still be closing: wait for it briefly.
            // (A copy that crashed leaves the mutex abandoned, which also hands it to us.)
            try
            {
                _ownsMutex = _singleInstanceMutex.WaitOne(afterUpdate ? TimeSpan.FromSeconds(15) : TimeSpan.Zero);
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
            }
        }

        if (!_ownsMutex)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        base.OnStartup(e);

        _themeService = new ThemeService();
        _mediaService = new MediaService();
        _audioOutputs = new AudioOutputs(_mediaService);
        _audioOutputs.Configure();
        _flyoutWindow = new FlyoutWindow(_mediaService, _themeService) { Outputs = _audioOutputs };
        _mediaService.PriorityAppKey = SettingsService.Current.PriorityApp;
        SettingsService.Changed += OnSettingsChanged;

        _mainWindow = new MainWindow(_mediaService, _themeService, _flyoutWindow);
        _mainWindow.TaskbarRecreated += SyncSecondaryPills;
        _mainWindow.Show();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;

        SetupTrayIcon();
        SyncSecondaryPills();
        _ = CheckForUpdatesOnStartupAsync();
        _ = UpdateService.CleanupAfterUpdateAsync();
        Log.Info($"MediaPill {typeof(App).Assembly.GetName().Version} started{(afterUpdate ? " (just updated)" : string.Empty)}");

        if (afterUpdate)
        {
            ShowBalloon(LocalizationService.UpdatedTitle, LocalizationService.UpdatedBody(UpdateService.CurrentVersion.ToString(3)), null);
        }

        try
        {
            await _mediaService.StartAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Media service failed to start", ex);
        }
    }

    private void OnSettingsChanged(AppSettings previous, AppSettings next)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_mediaService is not null && (previous.PriorityApp != next.PriorityApp ||
                previous.IgnoredApps != next.IgnoredApps || previous.MusicOnly != next.MusicOnly))
            {
                _mediaService.PriorityAppKey = next.PriorityApp;
                _ = _mediaService.RefreshAsync();
            }

            if (previous.ShowOnAllTaskbars != next.ShowOnAllTaskbars)
            {
                SyncSecondaryPills();
            }
            if (previous.PauseOnDisconnect != next.PauseOnDisconnect ||
                previous.ResumeOnReconnect != next.ResumeOnReconnect) _audioOutputs?.Configure();
        });
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume) RecoverAfterInterruption("resume");
    }

    private void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock
            or Microsoft.Win32.SessionSwitchReason.ConsoleConnect
            or Microsoft.Win32.SessionSwitchReason.RemoteConnect
            or Microsoft.Win32.SessionSwitchReason.SessionLogon)
        {
            RecoverAfterInterruption(e.Reason.ToString());
        }
    }

    /// <summary>
    /// After sleep, unlock or a remote desktop switch: media sessions and taskbar geometry may have
    /// changed while we weren't looking. Wait for the shell to settle, then re-read everything.
    /// </summary>
    private void RecoverAfterInterruption(string reason)
    {
        Dispatcher.BeginInvoke(async () =>
        {
            Log.Info($"Refreshing after {reason}");
            await Task.Delay(TimeSpan.FromSeconds(2));

            if (_mediaService is not null) await _mediaService.ReconnectAsync();
            _audioOutputs?.Configure();
            SyncSecondaryPills();
            _mainWindow?.RefreshPlacement();
            foreach (var pill in _secondaryWindows) pill.RefreshPlacement();
        });
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // Explorer creates/destroys secondary taskbars a moment after the display change
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(1500);
            SyncSecondaryPills();
        });
    }

    /// <summary>
    /// Keeps one pill per secondary-monitor taskbar (Shell_SecondaryTrayWnd) when "Show on all taskbars"
    /// is enabled; closes pills whose taskbar disappeared.
    /// </summary>
    private void SyncSecondaryPills()
    {
        if (_mediaService is null || _themeService is null || _flyoutWindow is null || _mainWindow is null) return;

        var wanted = SettingsService.Current.ShowOnAllTaskbars
            ? TaskbarHelper.GetSecondaryTaskbarHandles()
            : new List<IntPtr>();

        foreach (var window in _secondaryWindows.ToList())
        {
            if (!wanted.Contains(window.SecondaryTaskbarHandle))
            {
                window.Close();
                _secondaryWindows.Remove(window);
            }
        }

        foreach (var hwnd in wanted)
        {
            if (_secondaryWindows.Any(w => w.SecondaryTaskbarHandle == hwnd)) continue;

            var pill = new MainWindow(_mediaService, _themeService, _flyoutWindow, hwnd);
            if (_mainWindow.IsHiddenByUser)
            {
                pill.SetUserHidden(true);
            }
            else
            {
                pill.Show();
            }
            _secondaryWindows.Add(pill);
        }

        if (wanted.Count > 0 || _secondaryWindows.Count > 0)
        {
            Log.Info($"Secondary taskbar pills: {_secondaryWindows.Count}");
        }
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        var settings = SettingsService.Current;
        if (settings.UltraLowPower || !settings.CheckForUpdates || DateTimeOffset.UtcNow - settings.LastUpdateCheck < TimeSpan.FromDays(1))
        {
            return;
        }

        // Don't compete with startup work (or a fresh logon's network setup)
        await Task.Delay(TimeSpan.FromSeconds(45));
        if (SettingsService.Current.UltraLowPower || !SettingsService.Current.CheckForUpdates) return;

        var update = await UpdateService.CheckAsync();
        SettingsService.Update(x => x with { LastUpdateCheck = DateTimeOffset.UtcNow });
        if (update is null || _trayIcon is null) return;

        Log.Info($"Update available: {update.Tag} (installable in place: {update.CanInstall})");
        _pendingUpdate = update;
        _trayWindow?.SetUpdate(update, _installingUpdate);

        ShowBalloon(
            LocalizationService.UpdateAvailableTitle,
            update.CanInstall
                ? LocalizationService.UpdateAvailableBody(update.Version.ToString(3))
                : LocalizationService.UpdateAvailableDownloadBody(update.Version.ToString(3)),
            () => _ = InstallPendingUpdateAsync());
    }

    private void ShowBalloon(string title, string body, Action? onClick)
    {
        if (_trayIcon is null) return;
        _balloonClickAction = onClick;
        _trayIcon.ShowBalloonTip(8000, title, body, Forms.ToolTipIcon.Info);
    }

    /// <summary>
    /// Downloads and verifies the new version, swaps the executable and restarts into it. If the
    /// release can't be installed in place (missing files, no write access to the folder), the
    /// download page opens instead.
    /// </summary>
    private async Task InstallPendingUpdateAsync()
    {
        var update = _pendingUpdate;
        if (update is null || _installingUpdate) return;

        if (!update.CanInstall)
        {
            UpdateService.OpenInBrowser(update.Url);
            return;
        }

        _installingUpdate = true;
        if (_trayIcon is not null) _trayIcon.Text = LocalizationService.Updating;
        _trayWindow?.SetUpdate(update, true);

        try
        {
            string exe = await Task.Run(() => UpdateService.InstallAsync(update));
            Log.Info($"Installed {update.Tag}; restarting");

            // Close the single-instance mutex completely so the new copy (even an older build that
            // doesn't wait for it) starts as the only instance, then leave
            if (_singleInstanceMutex is not null)
            {
                if (_ownsMutex) _singleInstanceMutex.ReleaseMutex();
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
                _ownsMutex = false;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--updated") { UseShellExecute = false });
            Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error($"Could not install {update.Tag}", ex);
            ShowBalloon(LocalizationService.UpdateFailedTitle, LocalizationService.UpdateFailedBody, null);
            UpdateService.OpenInBrowser(update.Url);
        }
        finally
        {
            _installingUpdate = false;
            if (_trayIcon is not null) _trayIcon.Text = "MediaPill";
            _trayWindow?.SetUpdate(update, false);
        }
    }

    private void RegisterGlobalExceptionHandlers()
    {
        // UI-thread exceptions (including those escaping async void event handlers):
        // log and keep the widget alive instead of crashing silently.
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled UI exception", args.Exception);
            args.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error($"Fatal unhandled exception (terminating={args.IsTerminating})",
                args.ExceptionObject as Exception);
        };
    }

    private void SetupTrayIcon()
    {
        _appIcon = LoadAppIcon();
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _appIcon,
            Text = "MediaPill",
            Visible = true
        };

        _trayIcon.BalloonTipClicked += (_, _) => _balloonClickAction?.Invoke();
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ToggleWindowVisibility();
            }
            else if (args.Button == Forms.MouseButtons.Right)
            {
                ShowTrayMenu();
            }
        };
    }

    private void ShowTrayMenu()
    {
        if (_mediaService is null || _themeService is null || _mainWindow is null || _flyoutWindow is null) return;
        _trayWindow?.Close();
        _trayWindow = new TrayWindow(_mediaService, _themeService, _flyoutWindow,
            !_mainWindow.IsHiddenByUser, ToggleWindowVisibility, InstallPendingUpdateAsync, Shutdown);
        _trayWindow.Closed += (_, _) => _trayWindow = null;
        _trayWindow.SetUpdate(_pendingUpdate, _installingUpdate);
        _trayWindow.OpenAt(Forms.Cursor.Position);
    }

    private void ToggleWindowVisibility()
    {
        if (_mainWindow is null) return;
        bool hide = !_mainWindow.IsHiddenByUser;
        _mainWindow.SetUserHidden(hide);
        foreach (var pill in _secondaryWindows)
        {
            pill.SetUserHidden(hide);
        }
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var resourceInfo = GetResourceStream(new Uri("pack://application:,,,/Assets/MediaPill.ico"));
            if (resourceInfo?.Stream is not null)
            {
                using var stream = resourceInfo.Stream;
                return new Icon(stream, Forms.SystemInformation.SmallIconSize);
            }
        }
        catch { }

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                var extracted = Icon.ExtractAssociatedIcon(exePath);
                if (extracted is not null) return extracted;
            }
        }
        catch { }

        return SystemIcons.Application;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex) Log.Info("MediaPill exiting");
        _trayWindow?.Close();
        SettingsService.Changed -= OnSettingsChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;

        foreach (var pill in _secondaryWindows) pill.Close();
        _secondaryWindows.Clear();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _appIcon?.Dispose();
        _appIcon = null;

        _flyoutWindow?.Close();
        _flyoutWindow = null;

        _mainWindow?.Close();
        _mainWindow = null;

        _audioOutputs?.Dispose();
        _mediaService?.Dispose();
        _mediaService = null;

        _themeService?.Dispose();
        _themeService = null;

        if (_singleInstanceMutex is not null)
        {
            if (_ownsMutex)
            {
                try
                {
                    _singleInstanceMutex.ReleaseMutex();
                }
                catch { }
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }
}
