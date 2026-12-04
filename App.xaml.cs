using System.Drawing;
using System.Threading;
using System.Windows;
using MediaPill.Helpers;
using MediaPill.Services;
using Forms = System.Windows.Forms;

namespace MediaPill;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\MediaPill_SingleInstance_Mutex";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private Forms.NotifyIcon? _trayIcon;
    private readonly TrayMenuRenderer _trayRenderer = new();
    private readonly Dictionary<Forms.ToolStripItem, char> _trayGlyphs = new();
    private Forms.ToolStripMenuItem? _headerItem;
    private Forms.ToolStripMenuItem? _nowPlayingItem;
    private Forms.ToolStripMenuItem? _showHideItem;
    private Forms.ToolStripMenuItem? _startupItem;
    private Forms.ToolStripMenuItem? _languageMenu;
    private Forms.ToolStripMenuItem? _langEnglishItem;
    private Forms.ToolStripMenuItem? _langSpanishItem;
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

        using (var screen = Graphics.FromHwnd(IntPtr.Zero))
        {
            _trayRenderer.Scale = screen.DpiX / 96f;
        }

        float scale = _trayRenderer.Scale;
        int iconPx = (int)Math.Round(16 * scale);
        var itemPadding = new Forms.Padding(0, (int)(5 * scale), 0, (int)(5 * scale));

        var menu = new Forms.ContextMenuStrip
        {
            Renderer = _trayRenderer,
            Font = new Font("Segoe UI", 10f),
            ImageScalingSize = new System.Drawing.Size(iconPx, iconPx),
            ShowCheckMargin = false,
            ShowImageMargin = true,
            Padding = new Forms.Padding(0, (int)(4 * scale), 0, (int)(4 * scale))
        };

        Forms.ToolStripMenuItem Item(string text, char glyph, EventHandler? onClick = null)
        {
            var item = new Forms.ToolStripMenuItem(text) { Padding = itemPadding };
            if (glyph != '\0') _trayGlyphs[item] = glyph;
            if (onClick is not null) item.Click += onClick;
            return item;
        }

        _headerItem = new Forms.ToolStripMenuItem("MediaPill")
        {
            Tag = TrayMenuRenderer.LabelTag,
            Padding = itemPadding,
            Image = new Icon(_appIcon, iconPx, iconPx).ToBitmap()
        };
        menu.Items.Add(_headerItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        _nowPlayingItem = Item(string.Empty, '\uE8D6');
        _nowPlayingItem.Enabled = false;
        menu.Items.Add(_nowPlayingItem);

        _showHideItem = Item(LocalizationService.ShowHide, '\uE890', (_, _) => ToggleWindowVisibility());
        menu.Items.Add(_showHideItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        _startupItem = new Forms.ToolStripMenuItem(LocalizationService.StartWithWindows)
        {
            CheckOnClick = true,
            Checked = StartupService.IsEnabled(),
            Padding = itemPadding
        };
        _startupItem.Click += (_, _) =>
        {
            if (!StartupService.SetEnabled(_startupItem.Checked))
            {
                _startupItem.Checked = StartupService.IsEnabled();
            }
        };
        menu.Items.Add(_startupItem);

        _artworkAccentItem = SettingToggle(s => s.ArtworkAccent, (s, on) => s with { ArtworkAccent = on }, itemPadding);
        _marqueeItem = SettingToggle(s => s.TitleMarquee, (s, on) => s with { TitleMarquee = on }, itemPadding);
        _allTaskbarsItem = SettingToggle(s => s.ShowOnAllTaskbars, (s, on) => s with { ShowOnAllTaskbars = on }, itemPadding);
        _updatesItem = SettingToggle(s => s.CheckForUpdates, (s, on) => s with { CheckForUpdates = on }, itemPadding);
        menu.Items.Add(_artworkAccentItem);
        menu.Items.Add(_marqueeItem);
        menu.Items.Add(_allTaskbarsItem);
        menu.Items.Add(_updatesItem);

        _languageMenu = Item(LocalizationService.Language, '\uE774');
        _langEnglishItem = new Forms.ToolStripMenuItem("English") { Padding = itemPadding };
        _langEnglishItem.Click += (_, _) => LocalizationService.SetLanguage(AppLanguage.English);
        _langSpanishItem = new Forms.ToolStripMenuItem("Español") { Padding = itemPadding };
        _langSpanishItem.Click += (_, _) => LocalizationService.SetLanguage(AppLanguage.Spanish);
        _languageMenu.DropDownItems.Add(_langEnglishItem);
        _languageMenu.DropDownItems.Add(_langSpanishItem);
        _languageMenu.DropDown.Renderer = _trayRenderer;
        _languageMenu.DropDown.Font = menu.Font;
        _languageMenu.DropDown.Padding = menu.Padding;
        _languageMenu.DropDown.Opened += (_, _) => RoundCorners(_languageMenu.DropDown.Handle);
        menu.Items.Add(_languageMenu);
        menu.Items.Add(new Forms.ToolStripSeparator());

        _exitItem = Item(LocalizationService.Exit, '\uE7E8', (_, _) => Shutdown());
        menu.Items.Add(_exitItem);

        menu.Opening += (_, _) =>
        {
            // Start with Windows can be changed outside the app (Task Manager); re-read it on open
            if (_startupItem is not null) _startupItem.Checked = StartupService.IsEnabled();
            UpdateNowPlayingItem();
            RefreshTrayVisuals();
        };
        menu.Opened += (_, _) => RoundCorners(menu.Handle);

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

    /// <summary>Re-renders icons and checkboxes for the current Windows theme and setting states.</summary>
    private void RefreshTrayVisuals()
    {
        _trayRenderer.IsLight = _themeService?.Current.IsLightTheme ?? false;
        int iconPx = (int)Math.Round(16 * _trayRenderer.Scale);

        foreach (var (item, glyph) in _trayGlyphs)
        {
            var color = item.Enabled ? (System.Drawing.Color?)null : _trayRenderer.Muted;
            ReplaceImage(item, _trayRenderer.Icon(glyph, iconPx, color));
        }

        foreach (var toggle in new[] { _startupItem, _artworkAccentItem, _marqueeItem, _allTaskbarsItem, _updatesItem })
        {
            if (toggle is not null) ReplaceImage(toggle, _trayRenderer.Checkbox(toggle.Checked, iconPx));
        }
    }

    private static void ReplaceImage(Forms.ToolStripItem item, Image image)
    {
        var old = item.Image;
        item.Image = image;
        old?.Dispose();
    }

    private void UpdateNowPlayingItem()
    {
        if (_nowPlayingItem is null) return;

        var state = _mediaService?.CurrentState;
        string text = state is { HasSession: true }
            ? LocalizationService.TrackBy(
                string.IsNullOrWhiteSpace(state.Title) ? LocalizationService.NowPlaying : state.Title,
                state.Artist)
            : LocalizationService.NoMediaPlaying;

        const int maxLength = 42;
        _nowPlayingItem.Text = text.Length > maxLength ? text[..(maxLength - 1)].TrimEnd() + "…" : text;
    }

    private static void RoundCorners(IntPtr hwnd)
    {
        int round = 2; // DWMWCP_ROUND
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaWindowCornerPreference, ref round, sizeof(int));
    }

    /// <summary>A checkable tray item bound to one boolean setting.</summary>
    private static Forms.ToolStripMenuItem SettingToggle(
        Func<AppSettings, bool> read, Func<AppSettings, bool, AppSettings> write, Forms.Padding padding)
    {
        var item = new Forms.ToolStripMenuItem
        {
            CheckOnClick = true,
            Checked = read(SettingsService.Current),
            Padding = padding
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
