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
        menu.Items.Add("Show / Hide", null, (_, _) => ToggleWindowVisibility());

        var startupItem = new Forms.ToolStripMenuItem("Start with Windows")
        {
            CheckOnClick = true,
            Checked = StartupService.IsEnabled()
        };
        startupItem.Click += (_, _) =>
        {
            if (!StartupService.SetEnabled(startupItem.Checked))
            {
                startupItem.Checked = StartupService.IsEnabled();
            }
        };
        menu.Items.Add(startupItem);

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Shutdown());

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
