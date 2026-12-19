using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MediaPill.Helpers;
using MediaPill.Services;
using Microsoft.Win32;
using MediaState = MediaPill.Models.MediaState;

namespace MediaPill;

public partial class MainWindow : Window
{
    private const double IdleTaskbarWidth = 42.0;
    private const double WindowHorizontalPadding = 8.0;
    private const int FlyoutHotkeyId = 0x4D50; // "MP"

    /// <summary>Candidate shortcuts, tried in order until one is free on this machine.</summary>
    private static readonly (uint Modifiers, uint Vk, string Label)[] HotkeyCandidates =
    {
        (NativeMethods.ModWin | NativeMethods.ModAlt, 0x4D, "Win + Alt + M"),
        (NativeMethods.ModWin | NativeMethods.ModAlt, 0x50, "Win + Alt + P"),
        (NativeMethods.ModControl | NativeMethods.ModShift | NativeMethods.ModAlt, 0x4D, "Ctrl + Shift + Alt + M"),
    };

    /// <summary>Label of the shortcut actually registered, or null if none could be (logged at startup).</summary>
    public static string? ActiveHotkeyLabel { get; private set; }
    private const float VolumeStep = 0.04f;

    private static readonly SolidColorBrush TransparentHitBrush =
        new(System.Windows.Media.Color.FromArgb(1, 0, 0, 0));

    private readonly MediaService _mediaService;
    private readonly ThemeService _themeService;
    private readonly FlyoutWindow _flyoutWindow;
    private readonly DispatcherTimer _skipFlashTimer;
    private readonly DispatcherTimer _volumeFlashTimer;
    private readonly NativeMethods.WinEventDelegate _winEventCallback;

    private HwndSource? _hwndSource;
    private uint _taskbarCreatedMsg;
    private uint _appBarCallbackMsg;
    private bool _appBarRegistered;
    private IntPtr _foregroundHook = IntPtr.Zero;
    private IntPtr _ownerTaskbarHwnd = IntPtr.Zero;
    private readonly IntPtr _secondaryTaskbarHwnd;
    private bool _hotkeyRegistered;

    private MediaState _state = MediaState.Empty;
    private byte[]? _lastThumbnailRef;
    private double _lastTaskbarTopDips;
    private bool _isTaskbarHovered;
    private bool _isFlashingNext;
    private bool _suppressNextFlyoutOpen;
    private bool _hiddenByUser;
    private bool _hiddenByFullscreen;
    private bool _hiddenByAutoHide;
    private IntPtr _taskbarMoveHook = IntPtr.Zero;
    private readonly NativeMethods.WinEventDelegate _taskbarMoveCallback;
    private uint _shellHookMsg;
    private readonly DispatcherTimer _layoutTimer;
    private readonly DispatcherTimer _pillProgressTimer;
    private bool _layoutMeasuring;

    public bool IsHiddenByUser => _hiddenByUser;

    /// <summary>Raised by the primary pill after explorer.exe restarts (taskbars were recreated).</summary>
    public event Action? TaskbarRecreated;

    /// <summary>True for the pill on the main taskbar; false for pills on secondary monitors.</summary>
    public bool IsPrimary => _secondaryTaskbarHwnd == IntPtr.Zero;

    public IntPtr SecondaryTaskbarHandle => _secondaryTaskbarHwnd;

    private const double MaxActiveWidth = 236.0;
    private const double CompactActiveWidth = 76.0; // artwork + play button only
    private const double MinWidthWithText = 150.0;

    /// <summary>Current width while media is present: shrinks when taskbar icons leave less room.</summary>
    private double _activeWidth = MaxActiveWidth;

    /// <summary>Free span on the taskbar (DIPs) measured through UI Automation, or null if unknown.</summary>
    private (double Left, double Right)? _slotDips;

    public MainWindow(
        MediaService mediaService,
        ThemeService themeService,
        FlyoutWindow flyoutWindow,
        IntPtr secondaryTaskbarHwnd = default)
    {
        InitializeComponent();

        _secondaryTaskbarHwnd = secondaryTaskbarHwnd;

        _mediaService = mediaService;
        _themeService = themeService;
        _flyoutWindow = flyoutWindow;

        _mediaService.MediaChanged += OnMediaChanged;
        _themeService.ThemeChanged += OnThemeChanged;
        _flyoutWindow.FlyoutClosed += OnFlyoutClosed;
        LocalizationService.LanguageChanged += OnLanguageChanged;
        SettingsService.Changed += OnSettingsChanged;

        // Timer de un solo disparo (detenido en reposo) para mostrar brevemente el ícono de siguiente al clic derecho
        _skipFlashTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _skipFlashTimer.Tick += (_, _) =>
        {
            _skipFlashTimer.Stop();
            _isFlashingNext = false;
            UpdatePlaybackIcon();
        };

        // One-shot timer: shows "Volume NN%" in the artist line briefly after a wheel scroll
        _volumeFlashTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1200)
        };
        _volumeFlashTimer.Tick += (_, _) =>
        {
            _volumeFlashTimer.Stop();
            UpdateArtistLine();
        };

        _winEventCallback = OnForegroundChanged;
        _taskbarMoveCallback = OnTaskbarMoved;

        // Debounce for re-measuring the taskbar after windows open/close (icons animate in and out)
        _layoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _layoutTimer.Tick += (_, _) => MeasureTaskbarLayout();

        // Runs only while the progress line is on, visible, and something is playing
        _pillProgressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pillProgressTimer.Tick += (_, _) => UpdatePillProgress();

        _flyoutWindow.AccentChanged += OnAccentChanged;
        PillProgressFill.Background = _flyoutWindow.AccentBrush;

        SourceInitialized += (_, _) =>
        {
            ConfigureWindowStyles();

            _taskbarCreatedMsg = NativeMethods.RegisterWindowMessage("TaskbarCreated");
            _hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _hwndSource?.AddHook(WndProc);

            AttachToTaskbarPosition();
            UpdateHotkeyRegistration();
            RegisterAppBar();
            UpdateAutoHideTracking();

            // Window created/destroyed notifications tell us when taskbar buttons come and go
            var selfHwnd = new WindowInteropHelper(this).Handle;
            _shellHookMsg = NativeMethods.RegisterWindowMessage("SHELLHOOK");
            if (!NativeMethods.RegisterShellHookWindow(selfHwnd))
            {
                _shellHookMsg = 0;
            }
            ScheduleLayoutMeasure(TimeSpan.FromMilliseconds(200));

            _foregroundHook = NativeMethods.SetWinEventHook(
                NativeMethods.EventSystemForeground,
                NativeMethods.EventSystemForeground,
                IntPtr.Zero,
                _winEventCallback,
                0,
                0,
                NativeMethods.WinEventOutOfContext);
        };

        Loaded += (_, _) =>
        {
            ApplyTheme(_themeService.Current);
            AttachToTaskbarPosition();
            ApplyMediaState(_mediaService.CurrentState, forceResync: true);
            UpdateFullscreenVisibility();
        };

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        Closed += (_, _) =>
        {
            _skipFlashTimer.Stop();
            _volumeFlashTimer.Stop();
            _layoutTimer.Stop();
            _pillProgressTimer.Stop();
            _flyoutWindow.AccentChanged -= OnAccentChanged;
            StopAutoHideTracking();
            if (_shellHookMsg != 0)
            {
                NativeMethods.DeregisterShellHookWindow(new WindowInteropHelper(this).Handle);
            }
            if (_hotkeyRegistered)
            {
                NativeMethods.UnregisterHotKey(new WindowInteropHelper(this).Handle, FlyoutHotkeyId);
                _hotkeyRegistered = false;
            }
            UnregisterAppBar();
            _hwndSource?.RemoveHook(WndProc);
            if (_foregroundHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
            }
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _mediaService.MediaChanged -= OnMediaChanged;
            _themeService.ThemeChanged -= OnThemeChanged;
            _flyoutWindow.FlyoutClosed -= OnFlyoutClosed;
            LocalizationService.LanguageChanged -= OnLanguageChanged;
            SettingsService.Changed -= OnSettingsChanged;
        };

        ApplyTheme(_themeService.Current);
        ApplyLocalization();
    }

    private void OnSettingsChanged(AppSettings previous, AppSettings next)
    {
        Dispatcher.BeginInvoke(() =>
        {
            UpdateVisualState();
            if (previous.HideWhenNoMedia != next.HideWhenNoMedia)
            {
                AttachToTaskbarPosition();
            }
            if (previous.HotkeyEnabled != next.HotkeyEnabled)
            {
                UpdateHotkeyRegistration();
            }
            if (!next.TitleMarquee || next.UltraLowPower)
            {
                StopTitleMarquee();
            }
            if (previous.ShowSourceBadge != next.ShowSourceBadge) SourceBadge.Update(TaskbarBadge, _state.SourceAppId);
            UpdatePillProgress();
        });
    }

    /// <summary>Win + Alt + M toggles the flyout. Only the primary pill owns the hotkey.</summary>
    private void UpdateHotkeyRegistration()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !IsPrimary) return;

        bool want = SettingsService.Current.HotkeyEnabled;
        if (want && !_hotkeyRegistered)
        {
            foreach (var (mods, vk, label) in HotkeyCandidates)
            {
                if (NativeMethods.RegisterHotKey(hwnd, FlyoutHotkeyId, mods | NativeMethods.ModNoRepeat, vk))
                {
                    _hotkeyRegistered = true;
                    ActiveHotkeyLabel = label;
                    Log.Info($"Flyout hotkey registered: {label}");
                    break;
                }
            }

            if (!_hotkeyRegistered)
            {
                ActiveHotkeyLabel = null;
                Log.Warn("Could not register any flyout hotkey; all candidates are owned by other apps");
            }
        }
        else if (!want && _hotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(hwnd, FlyoutHotkeyId);
            _hotkeyRegistered = false;
            ActiveHotkeyLabel = null;
        }
    }

    /// <summary>Opens the flyout anchored to this pill, or closes it if open.</summary>
    public void ToggleFlyout()
    {
        if (!_state.HasSession) return;

        if (_flyoutWindow.IsVisible)
        {
            _flyoutWindow.CloseFlyout();
        }
        else
        {
            _flyoutWindow.UpdateMedia(_state, forceResync: true);
            _flyoutWindow.OpenAt(Left, _lastTaskbarTopDips, CurrentWorkArea());
        }

        UpdateVisualState();
    }

    private void OnLanguageChanged(AppLanguage _)
    {
        Dispatcher.BeginInvoke(ApplyLocalization);
    }

    private void ApplyLocalization()
    {
        TaskbarPlayButton.ToolTip = LocalizationService.PlayPause;
        System.Windows.Automation.AutomationProperties.SetName(TaskbarPlayButton, LocalizationService.PlayPause);
        TaskbarTitleText.Text = _state.HasSession
            ? (string.IsNullOrWhiteSpace(_state.Title) ? LocalizationService.NowPlaying : _state.Title)
            : LocalizationService.NoMediaPlaying;
    }

    private void OnThemeChanged(ThemePalette palette)
    {
        Dispatcher.BeginInvoke(() => ApplyTheme(palette));
    }

    private void ApplyTheme(ThemePalette palette)
    {
        Resources["TextPrimaryBrush"] = palette.TextPrimary;
        Resources["TextSecondaryBrush"] = palette.TextSecondary;
        Resources["ButtonHoverBrush"] = palette.ButtonHoverBg;
        Resources["ButtonPressedBrush"] = palette.ButtonPressedBg;
        Resources["ArtFallbackBgBrush"] = palette.ArtFallbackBg;
        Resources["ArtFallbackIconBrush"] = palette.ArtFallbackIcon;

        if (_lastThumbnailRef is null)
        {
            TaskbarArtworkBorder.Background = palette.ArtFallbackBg;
        }

        UpdateVisualState();
    }

    private void OnFlyoutClosed()
    {
        Dispatcher.BeginInvoke(UpdateVisualState);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmHotkey && wParam.ToInt32() == FlyoutHotkeyId)
        {
            handled = true;
            Dispatcher.BeginInvoke(ToggleFlyout);
            return IntPtr.Zero;
        }

        if (_shellHookMsg != 0 && (uint)msg == _shellHookMsg)
        {
            int code = wParam.ToInt32() & 0x7FFF;
            if (code is NativeMethods.HshellWindowCreated or NativeMethods.HshellWindowDestroyed or NativeMethods.HshellWindowReplaced)
            {
                ScheduleLayoutMeasure();
            }
            return IntPtr.Zero;
        }

        if (_appBarCallbackMsg != 0 && (uint)msg == _appBarCallbackMsg)
        {
            switch (wParam.ToInt32())
            {
                case NativeMethods.AbnFullScreenApp:
                    Dispatcher.BeginInvoke(OnShellFullscreenChanged);
                    break;
                case NativeMethods.AbnPosChanged:
                case NativeMethods.AbnStateChange:
                    Dispatcher.BeginInvoke(() =>
                    {
                        AttachToTaskbarPosition();
                        UpdateAutoHideTracking();
                        ReassertTopmostAfterShellRedraw();
                        ScheduleLayoutMeasure();
                    }, DispatcherPriority.Background);
                    break;
            }
            return IntPtr.Zero;
        }

        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            _ownerTaskbarHwnd = IntPtr.Zero;
            // Explorer restarted: its appbar list is gone, register again
            _appBarRegistered = false;
            Dispatcher.BeginInvoke(RegisterAppBar, DispatcherPriority.Background);
            if (IsPrimary)
            {
                Dispatcher.BeginInvoke(() => TaskbarRecreated?.Invoke(), DispatcherPriority.Background);
            }
            Dispatcher.BeginInvoke(() =>
            {
                AttachToTaskbarPosition();
                StopAutoHideTracking(); // explorer's process changed
                UpdateAutoHideTracking();
                UpdateFullscreenVisibility();
                ScheduleLayoutMeasure(TimeSpan.FromSeconds(1));
            }, DispatcherPriority.Background);
        }

        return IntPtr.Zero;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(AttachToTaskbarPosition, DispatcherPriority.Loaded);
        ScheduleLayoutMeasure();
    }

    public void SetUserHidden(bool hidden)
    {
        _hiddenByUser = hidden;
        if (_hiddenByUser)
        {
            _flyoutWindow.CloseFlyout();
        }
        else
        {
            UpdateFullscreenVisibility();
        }
        ApplyWindowVisibility();
    }

    private void OnForegroundChanged(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        Dispatcher.BeginInvoke(() =>
        {
            UpdateFullscreenVisibility();
            if (IsVisible)
            {
                EnsureAboveTaskbar();
            }
        });
    }

    /// <summary>
    /// Registers the pill as an appbar without reserving any screen space. The shell then sends
    /// ABN_FULLSCREENAPP when an app enters or leaves full screen (e.g. Chrome's F11 or a video),
    /// which doesn't change the foreground window and so isn't caught by the foreground hook.
    /// </summary>
    private void RegisterAppBar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || _appBarRegistered) return;

        if (_appBarCallbackMsg == 0)
        {
            _appBarCallbackMsg = NativeMethods.RegisterWindowMessage("MediaPill_AppBarNotify");
        }

        var data = new NativeMethods.AppBarData
        {
            CbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.AppBarData>(),
            HWnd = hwnd,
            UCallbackMessage = _appBarCallbackMsg
        };
        _appBarRegistered = NativeMethods.SHAppBarMessage(NativeMethods.AbmNew, ref data) != UIntPtr.Zero;
        if (!_appBarRegistered) Log.Warn("Could not register for full-screen notifications (ABM_NEW failed)");
    }

    private void UnregisterAppBar()
    {
        if (!_appBarRegistered) return;
        var data = new NativeMethods.AppBarData
        {
            CbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.AppBarData>(),
            HWnd = new WindowInteropHelper(this).Handle
        };
        NativeMethods.SHAppBarMessage(NativeMethods.AbmRemove, ref data);
        _appBarRegistered = false;
    }

    private async void OnShellFullscreenChanged()
    {
        UpdateFullscreenVisibility();

        // The window may still be animating into/out of full screen when the shell notifies us
        await Task.Delay(300);
        UpdateFullscreenVisibility();
        EnsureAboveTaskbar();
    }

    /// <summary>
    /// When the taskbar comes back (after full screen, or a taskbar change) it re-asserts its own
    /// z-order and can end up drawn over the pill: put the pill back on top once it has settled.
    /// </summary>
    private async void ReassertTopmostAfterShellRedraw()
    {
        EnsureAboveTaskbar();
        await Task.Delay(250);
        EnsureAboveTaskbar();
        await Task.Delay(750);
        EnsureAboveTaskbar();
    }

    private void UpdateFullscreenVisibility()
    {
        var selfHwnd = new WindowInteropHelper(this).Handle;
        var taskbarHwnd = GetTaskbarHandle();
        bool isFullscreen = TaskbarHelper.IsFullscreenAppActive(selfHwnd, taskbarHwnd);

        if (isFullscreen && !_hiddenByFullscreen)
        {
            _hiddenByFullscreen = true;
            Log.Debug("Full-screen app detected: hiding pill");
            _flyoutWindow.CloseFlyout();
            ApplyWindowVisibility();
        }
        else if (!isFullscreen && _hiddenByFullscreen)
        {
            _hiddenByFullscreen = false;
            Log.Debug("Full-screen app gone: showing pill");
            ApplyWindowVisibility();
        }
    }

    /// <summary>Single place that shows/hides the window: hidden by the user, by a full-screen app,
    /// or because an auto-hidden taskbar slid away.</summary>
    private void ApplyWindowVisibility()
    {
        bool show = !_hiddenByUser && !_hiddenByFullscreen && !_hiddenByAutoHide;
        if (show && !IsVisible)
        {
            Show();
            AttachToTaskbarPosition();
            SyncWithTaskbarSlide();
            ReassertTopmostAfterShellRedraw();
            UpdatePillProgress();
        }
        else if (!show && IsVisible)
        {
            Hide();
            _pillProgressTimer.Stop();
            StopTitleMarquee();
        }
    }

    /// <summary>Re-reads everything about the taskbar; used after sleep, unlock or a remote session.</summary>
    public void RefreshPlacement()
    {
        AttachToTaskbarPosition();
        UpdateAutoHideTracking();
        UpdateFullscreenVisibility();
        ReassertTopmostAfterShellRedraw();
        ScheduleLayoutMeasure();
    }

    // ---- Auto-hidden taskbar -------------------------------------------------------------------

    /// <summary>
    /// With "automatically hide the taskbar" on, the taskbar slides off screen; follow it (and hide
    /// with it) by watching its position. The hook only exists while auto-hide is on, and only for
    /// explorer's windows.
    /// </summary>
    private void UpdateAutoHideTracking()
    {
        var taskbar = GetTaskbarHandle();
        bool autoHide = taskbar != IntPtr.Zero && TaskbarHelper.IsTaskbarAutoHide();

        if (autoHide && _taskbarMoveHook == IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(taskbar, out uint explorerPid);
            _taskbarMoveHook = NativeMethods.SetWinEventHook(
                NativeMethods.EventObjectLocationChange,
                NativeMethods.EventObjectLocationChange,
                IntPtr.Zero,
                _taskbarMoveCallback,
                explorerPid,
                0,
                NativeMethods.WinEventOutOfContext | NativeMethods.WinEventSkipOwnProcess);
            Log.Info("Taskbar auto-hide is on: following the taskbar");
        }
        else if (!autoHide)
        {
            StopAutoHideTracking();
        }

        SyncWithTaskbarSlide();
    }

    private void StopAutoHideTracking()
    {
        if (_taskbarMoveHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_taskbarMoveHook);
            _taskbarMoveHook = IntPtr.Zero;
        }

        if (_hiddenByAutoHide)
        {
            _hiddenByAutoHide = false;
            ApplyWindowVisibility();
        }
    }

    private void OnTaskbarMoved(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (idObject != NativeMethods.ObjIdWindow || hwnd != GetTaskbarHandle()) return;
        SyncWithTaskbarSlide();
    }

    /// <summary>Hides the pill while less than half of the taskbar is on screen; otherwise rides along.</summary>
    private void SyncWithTaskbarSlide()
    {
        bool hidden = false;
        var taskbar = GetTaskbarHandle();

        if (_taskbarMoveHook != IntPtr.Zero && taskbar != IntPtr.Zero && NativeMethods.GetWindowRect(taskbar, out var tb))
        {
            var monitor = NativeMethods.MonitorFromWindow(taskbar, NativeMethods.MonitorDefaultToNearest);
            var info = new NativeMethods.MonitorInfo { CbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MonitorInfo>() };
            if (NativeMethods.GetMonitorInfo(monitor, ref info))
            {
                var mon = info.RcMonitor;
                int visibleHeight = Math.Min(tb.Bottom, mon.Bottom) - Math.Max(tb.Top, mon.Top);
                hidden = visibleHeight < (tb.Bottom - tb.Top) / 2;

                if (!hidden && IsVisible)
                {
                    double scaleY = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;
                    Top = tb.Top * scaleY;
                    _lastTaskbarTopDips = Top;
                }
            }
        }

        if (hidden != _hiddenByAutoHide)
        {
            _hiddenByAutoHide = hidden;
            ApplyWindowVisibility();
        }
    }

    // ---- Room next to the taskbar icons --------------------------------------------------------

    private void ScheduleLayoutMeasure(TimeSpan? delay = null)
    {
        _layoutTimer.Stop();
        _layoutTimer.Interval = delay ?? TimeSpan.FromMilliseconds(600);
        _layoutTimer.Start();
    }

    /// <summary>
    /// Measures the free gap next to the taskbar buttons (off the UI thread) and sizes the pill to fit:
    /// full width when there is room, shorter as icons pile up, and artwork + play only when tight.
    /// </summary>
    private async void MeasureTaskbarLayout()
    {
        _layoutTimer.Stop();
        if (_layoutMeasuring)
        {
            ScheduleLayoutMeasure();
            return;
        }

        var taskbar = GetTaskbarHandle();
        var self = new WindowInteropHelper(this).Handle;
        if (taskbar == IntPtr.Zero || self == IntPtr.Zero) return;

        bool centered = TaskbarHelper.IsTaskbarCentered();
        double scaleX = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;

        (int Left, int Right)? slot;
        _layoutMeasuring = true;
        try
        {
            slot = await Task.Run(() => TaskbarHelper.FindPillSlot(taskbar, self, centered));
        }
        finally
        {
            _layoutMeasuring = false;
        }

        _slotDips = slot is { } s ? (s.Left * scaleX, s.Right * scaleX) : null;

        double available = _slotDips is { } d ? d.Right - d.Left - 18.0 : MaxActiveWidth;
        double width = available >= MinWidthWithText
            ? Math.Floor(Math.Min(MaxActiveWidth, available))
            : CompactActiveWidth;

        if (Math.Abs(width - _activeWidth) >= 1 || slot is not null)
        {
            _activeWidth = width;
            UpdateVisualState();
            AttachToTaskbarPosition();
        }

        Log.Debug($"Taskbar slot (primary={IsPrimary}) = {(_slotDips is { } x ? $"{x.Left:0}-{x.Right:0}" : "unknown")} DIPs -> width {_activeWidth:0}");
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(AttachToTaskbarPosition, DispatcherPriority.Loaded);
    }

    private void ConfigureWindowStyles()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLong(
            hwnd,
            NativeMethods.GwlExStyle,
            exStyle | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate);
    }

    private void EnsureAboveTaskbar()
    {
        if (!IsVisible) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HwndTopMost,
            0,
            0,
            0,
            0,
            NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
    }

    private IntPtr GetTaskbarHandle()
    {
        if (IsPrimary) return TaskbarHelper.GetTaskbarHandle();
        return NativeMethods.IsWindow(_secondaryTaskbarHwnd) ? _secondaryTaskbarHwnd : IntPtr.Zero;
    }

    public void AttachToTaskbarPosition()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var taskbarHwnd = GetTaskbarHandle();

        if (hwnd != IntPtr.Zero && taskbarHwnd != IntPtr.Zero && taskbarHwnd != _ownerTaskbarHwnd)
        {
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlHwndParent, taskbarHwnd);
            _ownerTaskbarHwnd = taskbarHwnd;
        }

        if (taskbarHwnd != IntPtr.Zero && NativeMethods.GetWindowRect(taskbarHwnd, out var tbRect))
        {
            var source = PresentationSource.FromVisual(this);
            double scaleX = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;

            double tbTop = tbRect.Top * scaleY;
            double tbHeight = Math.Max(40.0, (tbRect.Bottom - tbRect.Top) * scaleY);
            double widgetWidth = _state.HasSession ? _activeWidth : IdleTaskbarWidth;

            Height = tbHeight;
            Width = widgetWidth + WindowHorizontalPadding;
            Left = _slotDips is { } slot
                ? (TaskbarHelper.IsTaskbarCentered() ? slot.Left + 8.0 : slot.Right - widgetWidth - 10.0)
                : TaskbarHelper.CalculateSafeLeftDips(taskbarHwnd, tbRect, scaleX, widgetWidth, IsPrimary);
            Top = tbTop;
            _lastTaskbarTopDips = tbTop;
            Log.Debug($"Attached (primary={IsPrimary}) tb=[{tbRect.Left},{tbRect.Top},{tbRect.Right},{tbRect.Bottom}] scale={scaleX:0.###} -> L={Left:0.#} T={Top:0.#} W={Width:0.#} H={Height:0.#}");
        }
        else
        {
            Log.Warn($"Taskbar not found (primary={IsPrimary}, taskbar=0x{taskbarHwnd.ToInt64():X}); using fallback position");
            Height = 48.0;
            Left = 8.0;
            Top = SystemParameters.PrimaryScreenHeight - Height;
            _lastTaskbarTopDips = Top;
        }

        EnsureAboveTaskbar();
    }

    private void OnMediaChanged(MediaState incoming)
    {
        Dispatcher.BeginInvoke(() => ApplyMediaState(incoming, forceResync: false));
    }

    private void ApplyMediaState(MediaState incoming, bool forceResync)
    {
        bool sessionPresenceChanged = incoming.HasSession != _state.HasSession;
        bool metadataChanged = sessionPresenceChanged || incoming.Title != _state.Title ||
            incoming.Artist != _state.Artist || incoming.Album != _state.Album ||
            incoming.SourceAppId != _state.SourceAppId;
        _state = incoming;

        if (IsPrimary) _flyoutWindow.UpdateMedia(_state, forceResync);
        UpdatePillProgress();
        UpdatePlaybackIcon();
        UpdateThumbnail(_state.HasSession ? _state.ThumbnailBytes : null);
        if (!metadataChanged && !forceResync) return;
        SourceBadge.Update(TaskbarBadge, _state.SourceAppId);

        string newTitle = _state.HasSession
            ? (string.IsNullOrWhiteSpace(_state.Title) ? LocalizationService.NowPlaying : _state.Title)
            : LocalizationService.NoMediaPlaying;
        bool titleChanged = newTitle != TaskbarTitleText.Text;
        TaskbarTitleText.Text = newTitle;
        if (titleChanged && _state.HasSession && !forceResync) TrackTransition.Title(TaskbarMetaPanel);

        UpdateArtistLine();

        // Only restart the marquee for a new title: media updates (position, playback events) arrive
        // several times per second and restarting on each one kept the title stuck at its start.
        if (_isTaskbarHovered && titleChanged)
        {
            Dispatcher.BeginInvoke(StartTitleMarquee, DispatcherPriority.Loaded);
        }

        UpdateVisualState();

        // The window width follows the pill (idle vs. active), so re-attach whenever presence flips
        if (sessionPresenceChanged)
        {
            AttachToTaskbarPosition();
        }
    }

    /// <summary>Work area (DIPs) of the monitor hosting the pill.</summary>
    private Rect CurrentWorkArea()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MonitorDefaultToNearest);
        var info = new NativeMethods.MonitorInfo { CbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        if (monitor != IntPtr.Zero && NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            var source = PresentationSource.FromVisual(this);
            double sx = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
            double sy = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;
            var r = info.RcWork;
            return new Rect(r.Left * sx, r.Top * sy, (r.Right - r.Left) * sx, (r.Bottom - r.Top) * sy);
        }

        return SystemParameters.WorkArea;
    }

    private void UpdateArtistLine()
    {
        if (_volumeFlashTimer.IsEnabled) return;

        TaskbarArtistText.Text = _state.HasSession
            ? (!string.IsNullOrWhiteSpace(_state.Artist)
                ? _state.Artist
                : (!string.IsNullOrWhiteSpace(_state.Album) ? _state.Album : _state.SourceDisplayName))
            : "MediaPill";
        UpdateTitleFade();
    }

    private async void TaskbarPill_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_state.HasSession) return;
        e.Handled = true;

        int notches = Math.Sign(e.Delta);
        if (notches == 0) return;

        float? level = await AudioVolumeService.AdjustAsync(_state.SourceAppId, notches * VolumeStep);
        if (level is null)
        {
            // No matching audio session (unknown app, or audio rendered by another process):
            // fall back to the system volume, which also shows the native Windows volume flyout.
            NativeMethods.SendMediaKey(notches > 0 ? NativeMethods.VkVolumeUp : NativeMethods.VkVolumeDown);
            return;
        }

        _volumeFlashTimer.Stop();
        TaskbarArtistText.Text = LocalizationService.VolumeLevel((int)Math.Round(level.Value * 100));
        UpdateTitleFade();
        _volumeFlashTimer.Start();
    }

    private void UpdatePlaybackIcon()
    {
        if (_isFlashingNext)
        {
            TaskbarPlayIcon.Visibility = Visibility.Collapsed;
            TaskbarPauseIcon.Visibility = Visibility.Collapsed;
            TaskbarNextFlashIcon.Visibility = Visibility.Visible;
            return;
        }

        TaskbarNextFlashIcon.Visibility = Visibility.Collapsed;
        TaskbarPlayIcon.Visibility = _state.IsPlaying ? Visibility.Collapsed : Visibility.Visible;
        TaskbarPauseIcon.Visibility = _state.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FlashNextIcon()
    {
        _isFlashingNext = true;
        UpdatePlaybackIcon();
        _skipFlashTimer.Stop();
        _skipFlashTimer.Start();
    }

    private void UpdateThumbnail(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            _lastThumbnailRef = null;
            TaskbarArtworkBorder.Background = _themeService.Current.ArtFallbackBg;
            TaskbarArtworkFallback.Visibility = Visibility.Visible;
            return;
        }

        if (ReferenceEquals(bytes, _lastThumbnailRef))
        {
            return;
        }

        try
        {
            using var ms = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 96;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();

            var brush = new ImageBrush(bitmap)
            {
                Stretch = Stretch.UniformToFill
            };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            brush.Freeze();

            _lastThumbnailRef = bytes;
            TrackTransition.Artwork(TaskbarOldArtwork, TaskbarArtworkBorder.Background);
            TaskbarArtworkBorder.Background = brush;
            TaskbarArtworkFallback.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not decode album artwork", ex);
            _lastThumbnailRef = null;
            TaskbarArtworkBorder.Background = _themeService.Current.ArtFallbackBg;
            TaskbarArtworkFallback.Visibility = Visibility.Visible;
        }
    }

    private void UpdateVisualState()
    {
        var palette = _themeService.Current;
        bool highlight = _isTaskbarHovered || _flyoutWindow.IsVisible;

        TaskbarPill.Background = highlight ? palette.TaskbarHoverBg : TransparentHitBrush;
        TaskbarPill.BorderBrush = highlight ? palette.TaskbarHoverBorder : System.Windows.Media.Brushes.Transparent;

        TaskbarPill.Visibility = !_state.HasSession && SettingsService.Current.HideWhenNoMedia
            ? Visibility.Hidden
            : Visibility.Visible;

        if (!_state.HasSession)
        {
            TaskbarPill.Width = IdleTaskbarWidth;
            TaskbarPill.Opacity = _isTaskbarHovered ? 0.85 : 0.45;
            TaskbarMetaPanel.Visibility = Visibility.Collapsed;
            TaskbarPlayButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            TaskbarPill.Width = _activeWidth;
            TaskbarPill.Opacity = 1.0;
            TaskbarMetaPanel.Visibility = _activeWidth >= MinWidthWithText ? Visibility.Visible : Visibility.Collapsed;
            TaskbarPlayButton.Visibility = Visibility.Visible;
        }
    }

    private void TaskbarPill_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isTaskbarHovered = true;
        UpdateVisualState();
        UpdatePillProgress();
        StartTitleMarquee();
    }

    private void TaskbarPill_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isTaskbarHovered = false;
        UpdateVisualState();
        StopTitleMarquee();
    }

    /// <summary>
    /// Scrolls a title once per hover.
    /// Runs only while hovered, so there is no idle CPU cost.
    /// </summary>
    private void StartTitleMarquee()
    {
        StopTitleMarquee();
        if (!_isTaskbarHovered || !TaskbarMetaPanel.IsVisible || !_state.HasSession ||
            !SettingsService.Current.TitleMarquee || SettingsService.Current.UltraLowPower ||
            !SystemParameters.ClientAreaAnimation) return;

        // The right edge is covered by the fade-out mask
        double visibleWidth = TaskbarMetaPanel.ActualWidth - TitleFadeWidth;
        double overflow = TaskbarTitleText.ActualWidth - visibleWidth;
        if (overflow <= 4) return;

        const double pixelsPerSecond = 32.0;
        var start = TimeSpan.FromMilliseconds(700);
        var glide = TimeSpan.FromSeconds(Math.Min(12, overflow / pixelsPerSecond));
        var hold = TimeSpan.FromMilliseconds(1200);
        var back = TimeSpan.FromMilliseconds(250);

        var anim = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames
        {
            FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
        };
        anim.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(0, TimeSpan.Zero));
        anim.KeyFrames.Add(new System.Windows.Media.Animation.LinearDoubleKeyFrame(0, start));
        anim.KeyFrames.Add(new System.Windows.Media.Animation.LinearDoubleKeyFrame(-overflow, start + glide));
        anim.KeyFrames.Add(new System.Windows.Media.Animation.LinearDoubleKeyFrame(-overflow, start + glide + hold));
        anim.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(0, start + glide + hold + back)
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase()
        });

        TaskbarTitleText.BeginAnimation(System.Windows.Controls.Canvas.LeftProperty, anim);
    }

    private const double TitleFadeWidth = 18.0;

    private void TaskbarMetaPanel_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTitleFade();

    /// <summary>Fades the right edge of the text only when the title or artist line runs into the play button.</summary>
    private void UpdateTitleFade()
    {
        double panel = TaskbarMetaPanel.ActualWidth;
        if (panel <= TitleFadeWidth) return;

        bool overflows = NaturalWidth(TaskbarTitleText) > panel || NaturalWidth(TaskbarArtistText) > panel;
        if (!overflows)
        {
            TaskbarMetaPanel.OpacityMask = null;
            return;
        }

        // Absolute coordinates: a relative brush would stretch over the full (unclipped) title,
        // putting the fade at the end of the text instead of at the panel's visible edge
        var mask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new System.Windows.Point(panel - TitleFadeWidth, 0),
            EndPoint = new System.Windows.Point(panel, 0)
        };
        mask.GradientStops.Add(new GradientStop(Colors.Black, 0));
        mask.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        mask.Freeze();
        TaskbarMetaPanel.OpacityMask = mask;
    }

    private double NaturalWidth(System.Windows.Controls.TextBlock text)
    {
        if (string.IsNullOrEmpty(text.Text)) return 0;
        var formatted = new FormattedText(
            text.Text,
            System.Globalization.CultureInfo.CurrentUICulture,
            text.FlowDirection,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
            text.FontSize,
            System.Windows.Media.Brushes.Black,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    private void OnAccentChanged(System.Windows.Media.Brush accent)
    {
        Dispatcher.BeginInvoke(() => PillProgressFill.Background = accent);
    }

    /// <summary>
    /// Shows/updates the optional progress line; ticks once a second only while it's useful.
    /// In ultra low power it is a snapshot on media, visibility and pointer events.
    /// </summary>
    private void UpdatePillProgress()
    {
        bool enabled = SettingsService.Current.ShowPillProgress && _state.HasSession && _state.DurationMs > 0;
        PillProgressTrack.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

        if (!enabled)
        {
            _pillProgressTimer.Stop();
            return;
        }

        double position = TimelineMath.InstantPosition(
            _state.RawPositionMs,
            _state.PositionMs,
            _state.DurationMs,
            _state.TimelineLastUpdated,
            _state.IsPlaying,
            DateTimeOffset.UtcNow);
        PillProgressScale.ScaleX = Math.Clamp(position / _state.DurationMs, 0, 1);

        bool tick = TimelineMath.ShouldAnimateProgress(IsVisible, _state.HasSession, _state.IsPlaying,
            SettingsService.Current.UltraLowPower, position, _state.DurationMs);
        if (tick && !_pillProgressTimer.IsEnabled) _pillProgressTimer.Start();
        else if (!tick) _pillProgressTimer.Stop();
    }

    private void StopTitleMarquee()
    {
        TaskbarTitleText.BeginAnimation(System.Windows.Controls.Canvas.LeftProperty, null);
        System.Windows.Controls.Canvas.SetLeft(TaskbarTitleText, 0);
    }

    private async void TaskbarPill_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_state.HasSession) return;

        // Middle click (wheel button) -> configurable action, Play / Pause by default
        if (e.ChangedButton == MouseButton.Middle)
        {
            e.Handled = true;
            await RunClickActionAsync(SettingsService.Current.MiddleClickAction);
        }
    }

    private async Task RunClickActionAsync(PillClickAction action)
    {
        switch (action)
        {
            case PillClickAction.PlayPause:
                await _mediaService.PlayPauseAsync();
                break;
            case PillClickAction.Next:
                FlashNextIcon();
                await _mediaService.NextAsync();
                break;
            case PillClickAction.Previous:
                await _mediaService.PreviousAsync();
                break;
        }
    }

    private async void TaskbarPill_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_state.HasSession) return;

        // Right click -> configurable action, Next track (with a brief >| flash) by default
        if (SettingsService.Current.RightClickAction == PillClickAction.None) return;
        e.Handled = true;
        await RunClickActionAsync(SettingsService.Current.RightClickAction);
    }

    private void TaskbarPill_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_state.HasSession) return;

        if (IsDescendantOf<System.Windows.Controls.Button>(e.OriginalSource as DependencyObject))
        {
            _suppressNextFlyoutOpen = false;
            return;
        }

        // Si la tarjeta estaba abierta (o acaba de cerrarse por Deactivated al presionar aquí),
        // suprimir la reapertura en MouseLeftButtonUp para que el segundo clic la cierre limpiamente
        _suppressNextFlyoutOpen = _flyoutWindow.IsVisible || _flyoutWindow.WasJustDeactivated;
        if (_suppressNextFlyoutOpen && _flyoutWindow.IsVisible)
        {
            _flyoutWindow.CloseFlyout();
        }
    }

    private void TaskbarPill_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_state.HasSession) return;

        if (IsDescendantOf<System.Windows.Controls.Button>(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (_suppressNextFlyoutOpen || _flyoutWindow.IsVisible || _flyoutWindow.WasJustDeactivated)
        {
            _suppressNextFlyoutOpen = false;
            _flyoutWindow.CloseFlyout();
        }
        else
        {
            _flyoutWindow.UpdateMedia(_state, forceResync: true);
            _flyoutWindow.OpenAt(Left, _lastTaskbarTopDips, CurrentWorkArea());
        }

        UpdateVisualState();
        e.Handled = true;
    }

    private static bool IsDescendantOf<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private async void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_state.HasSession) return;
        await _mediaService.PlayPauseAsync();
    }
}
