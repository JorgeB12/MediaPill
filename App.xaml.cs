using System.Drawing;
using System.Threading;
using System.Windows;
using MediaPill.Services;
using Forms = System.Windows.Forms;

namespace MediaPill;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Global\MediaPill_SingleInstance_Mutex";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ToolStripMenuItem? _showHideItem;
    private Forms.ToolStripMenuItem? _startupItem;
    private Forms.ToolStripMenuItem? _languageMenu;
    private Forms.ToolStripMenuItem? _langEnglishItem;
    private Forms.ToolStripMenuItem? _langSpanishItem;
    private Forms.ToolStripMenuItem? _exitItem;
    private Icon? _appIcon;
    private MainWindow? _mainWindow;
    private FlyoutWindow? _flyoutWindow;
    private MediaService? _mediaService;
    private ThemeService? _themeService;

    protected override async void OnStartup(StartupEventArgs e)
    {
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
        _mainWindow = new MainWindow(_mediaService, _themeService, _flyoutWindow);
        _mainWindow.Show();

        SetupTrayIcon();
        await _mediaService.StartAsync();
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

        _exitItem = new Forms.ToolStripMenuItem(LocalizationService.Exit);
        _exitItem.Click += (_, _) => Shutdown();
        menu.Items.Add(_exitItem);

        UpdateTrayLocalization();
        LocalizationService.LanguageChanged += OnLanguageChanged;

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _appIcon,
            Text = "MediaPill",
            Visible = true,
            ContextMenuStrip = menu
        };

        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ToggleWindowVisibility();
            }
        };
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
        if (_exitItem is not null) _exitItem.Text = LocalizationService.Exit;

        bool isSpanish = LocalizationService.CurrentLanguage == AppLanguage.Spanish;
        if (_langEnglishItem is not null) _langEnglishItem.Checked = !isSpanish;
        if (_langSpanishItem is not null) _langSpanishItem.Checked = isSpanish;
    }

    private void ToggleWindowVisibility()
    {
        if (_mainWindow is null) return;
        _mainWindow.SetUserHidden(!_mainWindow.IsHiddenByUser);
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
        LocalizationService.LanguageChanged -= OnLanguageChanged;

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
