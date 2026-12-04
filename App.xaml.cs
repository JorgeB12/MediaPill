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
    private Forms.ToolStripMenuItem? _showHideItem;
    private Forms.ToolStripMenuItem? _startupItem;
    private Forms.ToolStripMenuItem? _languageMenu;
    private Forms.ToolStripMenuItem? _langEnglishItem;
    private Forms.ToolStripMenuItem? _langSpanishItem;
    private Forms.ToolStripMenuItem? _openLogsItem;
    private Forms.ToolStripMenuItem? _artworkAccentItem;
    private Forms.ToolStripMenuItem? _marqueeItem;
    private Forms.ToolStripMenuItem? _allTaskbarsItem;
    private Forms.ToolStripMenuItem? _updatesItem;
    private Forms.ToolStripMenuItem? _exitItem;
    private Icon? _appIcon;
    private MainWindow? _mainWindow;
    private readonly List<MainWindow> _secondaryWindows = new();
    private string? _pendingUpdateUrl;
    private FlyoutWindow? _flyoutWindow;
    private MediaService? _mediaService;
    private ThemeService? _themeService;

    protected override async void OnStartup(StartupEventArgs e)
    {
        RegisterGlobalExceptionHandlers();

        _singleInstanceMutex = new Mutex(
            initiallyOwned: true,
            name: SingleInstanceMutexName,
            createdNew: out bool createdNew);
        _ownsMutex = createdNew;

        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        base.OnStartup(e);

        _themeService = new ThemeService();
        _mediaService = new MediaService();
        _flyoutWindow = new FlyoutWindow(_mediaService, _themeService);
        _mediaService.PriorityAppKey = SettingsService.Current.PriorityApp;
        SettingsService.Changed += OnSettingsChanged;

        _mainWindow = new MainWindow(_mediaService, _themeService, _flyoutWindow);
        _mainWindow.TaskbarRecreated += SyncSecondaryPills;
        _mainWindow.Show();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        SetupTrayIcon();
        SyncSecondaryPills();
        _ = CheckForUpdatesOnStartupAsync();
        Log.Info($"MediaPill {typeof(App).Assembly.GetName().Version} started");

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
            if (previous.PriorityApp != next.PriorityApp && _mediaService is not null)
            {
                _mediaService.PriorityAppKey = next.PriorityApp;
                _ = _mediaService.RefreshAsync();
            }

            if (previous.ShowOnAllTaskbars != next.ShowOnAllTaskbars)
            {
                SyncSecondaryPills();
            }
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
        if (!settings.CheckForUpdates || DateTimeOffset.UtcNow - settings.LastUpdateCheck < TimeSpan.FromDays(1))
        {
            return;
        }

        // Don't compete with startup work (or a fresh logon's network setup)
        await Task.Delay(TimeSpan.FromSeconds(45));

        var update = await UpdateService.CheckAsync();
        SettingsService.Update(x => x with { LastUpdateCheck = DateTimeOffset.UtcNow });
        if (update is null || _trayIcon is null) return;

        Log.Info($"Update available: {update.Tag}");
        _pendingUpdateUrl = update.Url;
        _trayIcon.ShowBalloonTip(
            8000,
            LocalizationService.UpdateAvailableTitle,
            LocalizationService.UpdateAvailableBody(update.Version.ToString(3)),
            Forms.ToolTipIcon.Info);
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

        var menu = new Forms.ContextMenuStrip();

        _showHideItem = new Forms.ToolStripMenuItem(LocalizationService.ShowHide);
        _showHideItem.Click += (_, _) => ToggleWindowVisibility();
        menu.Items.Add(_showHideItem);

        _startupItem = new Forms.ToolStripMenuItem(LocalizationService.StartWithWindows)
        {
            CheckOnClick = true,
            Checked = StartupService.IsEnabled()
        };
        _startupItem.Click += (_, _) =>
        {
            if (!StartupService.SetEnabled(_startupItem.Checked))
            {
                _startupItem.Checked = StartupService.IsEnabled();
            }
        };
        menu.Items.Add(_startupItem);

        _languageMenu = new Forms.ToolStripMenuItem(LocalizationService.Language);
        _langEnglishItem = new Forms.ToolStripMenuItem("English");
        _langEnglishItem.Click += (_, _) => LocalizationService.SetLanguage(AppLanguage.English);

        _langSpanishItem = new Forms.ToolStripMenuItem("Español");
        _langSpanishItem.Click += (_, _) => LocalizationService.SetLanguage(AppLanguage.Spanish);

        _languageMenu.DropDownItems.Add(_langEnglishItem);
        _languageMenu.DropDownItems.Add(_langSpanishItem);
        menu.Items.Add(_languageMenu);

        menu.Items.Add(new Forms.ToolStripSeparator());

        _artworkAccentItem = SettingToggle(s => s.ArtworkAccent, (s, on) => s with { ArtworkAccent = on });
        _marqueeItem = SettingToggle(s => s.TitleMarquee, (s, on) => s with { TitleMarquee = on });
        _allTaskbarsItem = SettingToggle(s => s.ShowOnAllTaskbars, (s, on) => s with { ShowOnAllTaskbars = on });
        _updatesItem = SettingToggle(s => s.CheckForUpdates, (s, on) => s with { CheckForUpdates = on });
        menu.Items.Add(_artworkAccentItem);
        menu.Items.Add(_marqueeItem);
        menu.Items.Add(_allTaskbarsItem);
        menu.Items.Add(_updatesItem);

        menu.Items.Add(new Forms.ToolStripSeparator());

        _openLogsItem = new Forms.ToolStripMenuItem(LocalizationService.OpenLogs);
        _openLogsItem.Click += (_, _) => Log.OpenLogFolder();
        menu.Items.Add(_openLogsItem);

        menu.Items.Add(new Forms.ToolStripSeparator());

        _exitItem = new Forms.ToolStripMenuItem(LocalizationService.Exit);
        _exitItem.Click += (_, _) => Shutdown();
        menu.Items.Add(_exitItem);

        // Start with Windows can be changed outside the app (Task Manager); re-read it on open
        menu.Opening += (_, _) =>
        {
            if (_startupItem is not null) _startupItem.Checked = StartupService.IsEnabled();
        };

        UpdateTrayLocalization();
        LocalizationService.LanguageChanged += OnLanguageChanged;

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _appIcon,
            Text = "MediaPill",
            Visible = true,
            ContextMenuStrip = menu
        };

        _trayIcon.BalloonTipClicked += (_, _) =>
        {
            if (_pendingUpdateUrl is not null) UpdateService.OpenInBrowser(_pendingUpdateUrl);
        };
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ToggleWindowVisibility();
            }
        };
    }

    /// <summary>A checkable tray item bound to one boolean setting.</summary>
    private static Forms.ToolStripMenuItem SettingToggle(
        Func<AppSettings, bool> read, Func<AppSettings, bool, AppSettings> write)
    {
        var item = new Forms.ToolStripMenuItem
        {
            CheckOnClick = true,
            Checked = read(SettingsService.Current)
        };
        item.Click += (_, _) => SettingsService.Update(s => write(s, item.Checked));
        return item;
    }

    private void OnLanguageChanged(AppLanguage _)
    {
        Dispatcher.BeginInvoke(UpdateTrayLocalization);
    }

    private void UpdateTrayLocalization()
    {
        if (_showHideItem is not null) _showHideItem.Text = LocalizationService.ShowHide;
        if (_startupItem is not null) _startupItem.Text = LocalizationService.StartWithWindows;
        if (_languageMenu is not null) _languageMenu.Text = LocalizationService.Language;
        if (_artworkAccentItem is not null) _artworkAccentItem.Text = LocalizationService.ArtworkAccent;
        if (_marqueeItem is not null) _marqueeItem.Text = LocalizationService.TitleMarquee;
        if (_allTaskbarsItem is not null) _allTaskbarsItem.Text = LocalizationService.ShowOnAllTaskbars;
        if (_updatesItem is not null) _updatesItem.Text = LocalizationService.CheckForUpdates;
        if (_openLogsItem is not null) _openLogsItem.Text = LocalizationService.OpenLogs;
        if (_exitItem is not null) _exitItem.Text = LocalizationService.Exit;

        bool isSpanish = LocalizationService.CurrentLanguage == AppLanguage.Spanish;
        if (_langEnglishItem is not null) _langEnglishItem.Checked = !isSpanish;
        if (_langSpanishItem is not null) _langSpanishItem.Checked = isSpanish;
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
                return new Icon(stream);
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
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        SettingsService.Changed -= OnSettingsChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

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
