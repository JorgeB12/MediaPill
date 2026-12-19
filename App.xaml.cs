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
    private readonly Dictionary<Forms.ToolStripMenuItem, Func<string>> _options = new();
    private Forms.ToolStripMenuItem? _headerItem;
    private Forms.ToolStripMenuItem? _nowPlayingItem;
    private Forms.ToolStripMenuItem? _showHideItem;
    private Forms.ToolStripMenuItem? _startupItem;
    private Forms.ToolStripMenuItem? _languageMenu;
    private Forms.ToolStripMenuItem? _sourcesMenu;
    private Forms.ToolStripMenuItem? _langEnglishItem;
    private Forms.ToolStripMenuItem? _langSpanishItem;
    private Forms.ToolStripMenuItem? _artworkAccentItem;
    private Forms.ToolStripMenuItem? _marqueeItem;
    private Forms.ToolStripMenuItem? _allTaskbarsItem;
    private Forms.ToolStripMenuItem? _updatesItem;
    private Forms.ToolStripMenuItem? _hideIdleItem;
    private Forms.ToolStripMenuItem? _pillProgressItem;
    private Forms.ToolStripMenuItem? _exitItem;
    private Icon? _appIcon;
    private MainWindow? _mainWindow;
    private readonly List<MainWindow> _secondaryWindows = new();
    private UpdateInfo? _pendingUpdate;
    private bool _installingUpdate;
    private Action? _balloonClickAction;
    private Forms.ToolStripMenuItem? _installUpdateItem;
    private FlyoutWindow? _flyoutWindow;
    private MediaService? _mediaService;
    private AudioOutputs? _audioOutputs;
    private Forms.ToolStripMenuItem? _resumeItem;
    private Forms.ToolStripMenuItem? _transitionsItem;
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
        UpdateTrayLocalization();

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
        if (_installUpdateItem is not null) _installUpdateItem.Enabled = false;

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
            if (_installUpdateItem is not null) _installUpdateItem.Enabled = true;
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

        Forms.ToolStripMenuItem Option(Func<string> label, Func<AppSettings, bool> read, Func<AppSettings, bool, AppSettings> write)
        {
            var item = SettingToggle(read, write, itemPadding);
            _options.Add(item, label);
            menu.Items.Add(item);
            return item;
        }
        Option(() => LocalizationService.UltraLowPower, s => s.UltraLowPower, (s, on) => s with { UltraLowPower = on });
        _transitionsItem = Option(() => LocalizationService.TrackTransitions, s => s.TrackTransitions, (s, on) => s with { TrackTransitions = on });
        Option(() => LocalizationService.ArtworkBackground, s => s.ArtworkBackground, (s, on) => s with { ArtworkBackground = on });
        Option(() => LocalizationService.ShowSourceBadge, s => s.ShowSourceBadge, (s, on) => s with { ShowSourceBadge = on });
        Option(() => LocalizationService.PauseOnDisconnect, s => s.PauseOnDisconnect, (s, on) => s with { PauseOnDisconnect = on });
        _resumeItem = Option(() => LocalizationService.ResumeOnReconnect, s => s.ResumeOnReconnect, (s, on) => s with { ResumeOnReconnect = on });
        _sourcesMenu = Item(LocalizationService.Sources, '\uE8D6');
        _sourcesMenu.DropDown.Renderer = _trayRenderer;
        _sourcesMenu.DropDown.Font = menu.Font;
        _sourcesMenu.DropDownItems.Add("…");
        _sourcesMenu.DropDownOpening += (_, _) => PopulateSources(_sourcesMenu);
        menu.Items.Add(_sourcesMenu);

        _artworkAccentItem = SettingToggle(s => s.ArtworkAccent, (s, on) => s with { ArtworkAccent = on }, itemPadding);
        _marqueeItem = SettingToggle(s => s.TitleMarquee, (s, on) => s with { TitleMarquee = on }, itemPadding);
        _allTaskbarsItem = SettingToggle(s => s.ShowOnAllTaskbars, (s, on) => s with { ShowOnAllTaskbars = on }, itemPadding);
        _updatesItem = SettingToggle(s => s.CheckForUpdates, (s, on) => s with { CheckForUpdates = on }, itemPadding);
        _hideIdleItem = SettingToggle(s => s.HideWhenNoMedia, (s, on) => s with { HideWhenNoMedia = on }, itemPadding);
        _pillProgressItem = SettingToggle(s => s.ShowPillProgress, (s, on) => s with { ShowPillProgress = on }, itemPadding);
        menu.Items.Add(_artworkAccentItem);
        menu.Items.Add(_marqueeItem);
        menu.Items.Add(_pillProgressItem);
        menu.Items.Add(_hideIdleItem);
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

        _installUpdateItem = Item(string.Empty, '\uE896', (_, _) => _ = InstallPendingUpdateAsync());
        _installUpdateItem.Visible = false;
        menu.Items.Add(_installUpdateItem);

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

        _trayIcon.BalloonTipClicked += (_, _) => _balloonClickAction?.Invoke();
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ToggleWindowVisibility();
            }
        };
    }

    private void PopulateSources(Forms.ToolStripMenuItem menu)
    {
        if (_mediaService is not { } media) return;
        var settings = SettingsService.Current;
        var items = menu.DropDownItems;
        foreach (var item in items.Cast<Forms.ToolStripItem>().ToArray()) item.Dispose();
        items.Clear();

        items.Add(new Forms.ToolStripMenuItem(LocalizationService.Automatic, null,
            async (_, _) => await media.UseAutomaticSelectionAsync()) { Checked = !media.IsPinned });
        items.Add(new Forms.ToolStripMenuItem(LocalizationService.MusicOnly, null,
            (_, _) => SettingsService.Update(s => s with { MusicOnly = !s.MusicOnly }))
            { Checked = settings.MusicOnly, ToolTipText = "Apple Music, Spotify, TIDAL, YouTube Music" });
        items.Add(new Forms.ToolStripSeparator());
        items.Add(new Forms.ToolStripMenuItem(LocalizationService.Ignore) { Enabled = false });

        var keys = KnownApps.All.Select(a => a.Key).Concat(media.GetSourceKeys()).Concat(settings.IgnoredApps)
            .Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string key in keys)
        {
            var label = KnownApps.All.FirstOrDefault(a => a.Key == key)?.DisplayName ?? KnownApps.GetDisplayName(key);
            var comparer = StringComparer.OrdinalIgnoreCase;
            items.Add(new Forms.ToolStripMenuItem(label.Replace("&", "&&"), null, (_, _) =>
                SettingsService.Update(s => s with
                {
                    IgnoredApps = s.IgnoredApps.Contains(key, comparer)
                        ? s.IgnoredApps.Where(k => !comparer.Equals(k, key)).ToArray()
                        : [.. s.IgnoredApps, key]
                })) { Checked = settings.IgnoredApps.Contains(key, comparer) });
        }
    }

    /// <summary>Re-renders icons and checkboxes for the current Windows theme and setting states.</summary>
    private void RefreshTrayVisuals()
    {
        if (_updatesItem is not null) _updatesItem.Enabled = !SettingsService.Current.UltraLowPower;
        if (_transitionsItem is not null) _transitionsItem.Enabled = !SettingsService.Current.UltraLowPower;
        if (_resumeItem is not null) _resumeItem.Enabled = SettingsService.Current.PauseOnDisconnect;
        if (_marqueeItem is not null) _marqueeItem.Enabled = !SettingsService.Current.UltraLowPower;
        _trayRenderer.IsLight = _themeService?.Current.IsLightTheme ?? false;
        int iconPx = (int)Math.Round(16 * _trayRenderer.Scale);

        foreach (var (item, glyph) in _trayGlyphs)
        {
            var color = item.Enabled ? (System.Drawing.Color?)null : _trayRenderer.Muted;
            ReplaceImage(item, _trayRenderer.Icon(glyph, iconPx, color));
        }

        foreach (var toggle in new[] { _startupItem, _artworkAccentItem, _marqueeItem, _pillProgressItem, _hideIdleItem, _allTaskbarsItem, _updatesItem }.Concat(_options.Keys))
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
        foreach (var (item, label) in _options) item.Text = label();
        if (_showHideItem is not null) _showHideItem.Text = LocalizationService.ShowHide;
        if (_startupItem is not null) _startupItem.Text = LocalizationService.StartWithWindows;
        if (_languageMenu is not null) _languageMenu.Text = LocalizationService.Language;
        if (_sourcesMenu is not null) _sourcesMenu.Text = LocalizationService.Sources;
        if (_artworkAccentItem is not null) _artworkAccentItem.Text = LocalizationService.ArtworkAccent;
        if (_marqueeItem is not null) _marqueeItem.Text = LocalizationService.TitleMarquee;
        if (_allTaskbarsItem is not null) _allTaskbarsItem.Text = LocalizationService.ShowOnAllTaskbars;
        if (_updatesItem is not null) _updatesItem.Text = LocalizationService.CheckForUpdates;
        if (_hideIdleItem is not null) _hideIdleItem.Text = LocalizationService.HideWhenNoMedia;
        if (_pillProgressItem is not null) _pillProgressItem.Text = LocalizationService.ShowPillProgress;
        if (_exitItem is not null) _exitItem.Text = LocalizationService.Exit;
        if (_installUpdateItem is not null)
        {
            _installUpdateItem.Visible = _pendingUpdate is not null;
            if (_pendingUpdate is not null)
            {
                _installUpdateItem.Text = LocalizationService.InstallUpdate(_pendingUpdate.Version.ToString(3));
            }
        }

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
