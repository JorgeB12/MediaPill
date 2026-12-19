using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MediaPill.Helpers;
using MediaPill.Services;
using MediaState = MediaPill.Models.MediaState;

namespace MediaPill;

public partial class FlyoutWindow : Window
{
    private const double SingleSessionHeight = 144.0;
    private const double MultiSessionHeight = 170.0;

    private readonly MediaService _mediaService;
    private readonly ThemeService _themeService;
    private readonly DispatcherTimer _progressTimer;
    internal AudioOutputs? Outputs { get; init; }

    private MediaState _state = MediaState.Empty;
    private double _displayPositionMs;
    private long _lastProgressTick;
    private byte[]? _lastThumbnailRef;
    private (byte R, byte G, byte B)? _artworkColor;
    private (byte R, byte G, byte B)? _secondaryColor;
    private double _anchorLeftDips;
    private double _anchorTaskbarTopDips;
    private bool _isScrubbing;
    private double _scrubPositionMs;
    private DateTimeOffset _lastDeactivatedAt = DateTimeOffset.MinValue;

    public bool WasJustDeactivated =>
        (DateTimeOffset.UtcNow - _lastDeactivatedAt).TotalMilliseconds < 400;

    public event Action? FlyoutClosed;

    /// <summary>Raised when the accent changes (new artwork, theme or setting); pills reuse it.</summary>
    public event Action<System.Windows.Media.Brush>? AccentChanged;

    public System.Windows.Media.Brush AccentBrush => (System.Windows.Media.Brush)Resources["AccentBrush"];

    public FlyoutWindow(MediaService mediaService, ThemeService themeService)
    {
        InitializeComponent();

        _mediaService = mediaService;
        _themeService = themeService;

        _progressTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _progressTimer.Tick += ProgressTimer_Tick;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) _progressTimer.Stop();
        };

        _themeService.ThemeChanged += OnThemeChanged;
        SettingsService.Changed += OnSettingsChanged;
        LocalizationService.LanguageChanged += OnLanguageChanged;

        SourceInitialized += (_, _) =>
        {
            ApplyWindowBackdropAndStyle();
            ApplyTheme(_themeService.Current);
        };

        Deactivated += (_, _) =>
        {
            _lastDeactivatedAt = DateTimeOffset.UtcNow;
            CloseFlyout();
        };

        Closed += (_, _) =>
        {
            CloseOutputs();
            _progressTimer.Stop();
            _themeService.ThemeChanged -= OnThemeChanged;
            SettingsService.Changed -= OnSettingsChanged;
            LocalizationService.LanguageChanged -= OnLanguageChanged;
        };

        ApplyTheme(_themeService.Current);
        ApplyLocalization();
    }

    private void OnLanguageChanged(AppLanguage _)
    {
        Dispatcher.BeginInvoke(ApplyLocalization);
    }

    private void ApplyLocalization()
    {
        Label(PrevSessionButton, LocalizationService.PreviousSession);
        Label(NextSessionButton, LocalizationService.NextSession);
        Label(FlyoutPrevButton, LocalizationService.Previous);
        Label(FlyoutPlayButton, LocalizationService.PlayPause);
        Label(FlyoutNextButton, LocalizationService.Next);
        Label(FlyoutShuffleButton, LocalizationService.Shuffle);
        Label(OutputButton, LocalizationService.Output);
        Label(OutputBack, LocalizationService.Back);
        OutputHeading.Text = LocalizationService.Output;
        SoundSettingsButton.Content = LocalizationService.SoundSettings;
        UpdateShuffleRepeat();

        if (_state.HasSession)
        {
            string focusTooltip = LocalizationService.SwitchToApp(_state.SourceDisplayName);
            Label(FlyoutTitleText, focusTooltip);
            Label(FlyoutArtworkBorder, focusTooltip);
            if (string.IsNullOrWhiteSpace(_state.Title))
            {
                FlyoutTitleText.Text = LocalizationService.NowPlaying;
            }
        }
        else
        {
            FlyoutTitleText.Text = LocalizationService.NoMediaPlaying;
        }
    }

    private void ApplyWindowBackdropAndStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GwlExStyle, exStyle | NativeMethods.WsExToolWindow);

        var margins = new NativeMethods.Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        NativeMethods.DwmExtendFrameIntoClientArea(hwnd, ref margins);

        int cornerPref = NativeMethods.DwmwcpRound;
        NativeMethods.DwmSetWindowAttribute(
            hwnd,
            NativeMethods.DwmwaWindowCornerPreference,
            ref cornerPref,
            Marshal.SizeOf<int>());

        int backdrop = NativeMethods.DwmsbtTransientWindow;
        NativeMethods.DwmSetWindowAttribute(
            hwnd,
            NativeMethods.DwmwaSystemBackdropType,
            ref backdrop,
            Marshal.SizeOf<int>());

        ApplyDwmDarkMode(_themeService.Current.IsLightTheme);
    }

    private void ApplyDwmDarkMode(bool isLightTheme)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int useDark = isLightTheme ? 0 : 1;
        NativeMethods.DwmSetWindowAttribute(
            hwnd,
            NativeMethods.DwmwaUseImmersiveDarkMode,
            ref useDark,
            Marshal.SizeOf<int>());
    }

    private void OnThemeChanged(ThemePalette palette)
    {
        Dispatcher.BeginInvoke(() => ApplyTheme(palette));
    }

    private void ApplyTheme(ThemePalette palette)
    {
        Resources["TextPrimaryBrush"] = palette.TextPrimary;
        Resources["TextSecondaryBrush"] = palette.TextSecondary;
        ApplyAccent(palette);
        Resources["ButtonHoverBrush"] = palette.ButtonHoverBg;
        Resources["ButtonPressedBrush"] = palette.ButtonPressedBg;
        Resources["TrackBgBrush"] = palette.TrackBg;
        Resources["ArtFallbackBgBrush"] = palette.ArtFallbackBg;
        Resources["ArtFallbackIconBrush"] = palette.ArtFallbackIcon;

        if (_lastThumbnailRef is null)
        {
            FlyoutArtworkBorder.Background = palette.ArtFallbackBg;
        }

        ApplyDwmDarkMode(palette.IsLightTheme);
    }

    public void UpdateMedia(MediaState incoming, bool forceResync)
    {
        bool trackChanged =
            incoming.HasSession != _state.HasSession ||
            incoming.SourceAppId != _state.SourceAppId ||
            incoming.Title != _state.Title ||
            incoming.Artist != _state.Artist ||
            incoming.Album != _state.Album;

        bool playStateChanged = incoming.IsPlaying != _state.IsPlaying;
        bool onlyTimeline = !trackChanged && !playStateChanged && !forceResync &&
            incoming.SessionCount == _state.SessionCount && incoming.SessionIndex == _state.SessionIndex &&
            incoming.CanSeek == _state.CanSeek && incoming.DurationMs == _state.DurationMs &&
            incoming.CanShuffle == _state.CanShuffle && incoming.IsShuffleActive == _state.IsShuffleActive &&
            incoming.CanRepeat == _state.CanRepeat && incoming.Repeat == _state.Repeat &&
            ReferenceEquals(incoming.ThumbnailBytes, _state.ThumbnailBytes);
        _state = incoming;
        if (trackChanged || forceResync) SourceBadge.Update(FlyoutBadge, _state.SourceAppId);

        if (!_state.HasSession)
        {
            CloseFlyout();
            UpdateThumbnail(null);
            return;
        }
        if (onlyTimeline && !PlayerPanel.IsVisible) return;

        double incomingInstantPos = ComputeInstantPositionMs(incoming);
        double drift = Math.Abs(incomingInstantPos - _displayPositionMs);
        if (!_isScrubbing && (forceResync || trackChanged || playStateChanged || !incoming.IsPlaying ||
            SettingsService.Current.UltraLowPower || drift > 1500.0 || _displayPositionMs >= incoming.DurationMs))
        {
            _displayPositionMs = incomingInstantPos;
            _lastProgressTick = Environment.TickCount64;
        }

        if (onlyTimeline)
        {
            UpdateProgressVisuals();
            SyncTimerState();
            return;
        }

        // Selector discreto de sesiones GSMTC (solo visible cuando hay >1 sesión activa)
        bool hasMultiple = _state.SessionCount > 1;
        SessionSelectorBar.Visibility = hasMultiple ? Visibility.Visible : Visibility.Collapsed;
        SourceAppText.Text = _state.SourceDisplayName;
        SessionCounterText.Text = $"{_state.SessionIndex + 1}/{_state.SessionCount}";

        double desiredHeight = hasMultiple ? MultiSessionHeight : SingleSessionHeight;
        if (Math.Abs(Height - desiredHeight) > 0.5)
        {
            Height = desiredHeight;
            if (IsVisible)
            {
                Top = Math.Max(8.0, _anchorTaskbarTopDips - Height - 10.0);
            }
        }

        string focusTooltip = LocalizationService.SwitchToApp(_state.SourceDisplayName);
        Label(FlyoutTitleText, focusTooltip);
        Label(FlyoutArtworkBorder, focusTooltip);

        FlyoutTitleText.Text = string.IsNullOrWhiteSpace(_state.Title) ? LocalizationService.NowPlaying : _state.Title;
        if (trackChanged && !forceResync) TrackTransition.Title(FlyoutTitleText);
        FlyoutArtistText.Text = !string.IsNullOrWhiteSpace(_state.Artist)
            ? _state.Artist
            : (!string.IsNullOrWhiteSpace(_state.Album) ? _state.Album : _state.SourceDisplayName);

        UpdateThumbnail(_state.ThumbnailBytes);

        // Seek condicional: solo interactivo en apps compatibles (no Apple Music)
        bool seekEnabled = _state.CanSeek && _state.DurationMs > 0;
        ProgressHitArea.IsHitTestVisible = seekEnabled;
        ProgressHitArea.Cursor = seekEnabled ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;

        FlyoutPlayIcon.Visibility = _state.IsPlaying ? Visibility.Collapsed : Visibility.Visible;
        FlyoutPauseIcon.Visibility = _state.IsPlaying ? Visibility.Visible : Visibility.Collapsed;

        UpdateShuffleRepeat();
        UpdateProgressVisuals();
        SyncTimerState();
    }

    private void UpdateShuffleRepeat()
    {
        // Hidden (not Collapsed) keeps prev / play / next centered when the app doesn't support them
        FlyoutShuffleButton.Visibility = _state.CanShuffle ? Visibility.Visible : Visibility.Hidden;
        FlyoutRepeatButton.Visibility = _state.CanRepeat ? Visibility.Visible : Visibility.Hidden;

        FlyoutShuffleButton.SetResourceReference(ForegroundProperty,
            _state.IsShuffleActive ? "AccentBrush" : "TextSecondaryBrush");

        bool repeatOn = _state.Repeat != Models.RepeatMode.None;
        FlyoutRepeatButton.SetResourceReference(ForegroundProperty,
            repeatOn ? "AccentBrush" : "TextSecondaryBrush");
        RepeatOneIcon.Visibility = _state.Repeat == Models.RepeatMode.Track ? Visibility.Visible : Visibility.Collapsed;
        RepeatAllIcon.Visibility = _state.Repeat == Models.RepeatMode.Track ? Visibility.Collapsed : Visibility.Visible;
        Label(FlyoutRepeatButton, _state.Repeat switch
        {
            Models.RepeatMode.Track => LocalizationService.RepeatOne,
            Models.RepeatMode.List => LocalizationService.RepeatAll,
            _ => LocalizationService.RepeatOff
        });
    }

    private static double ComputeInstantPositionMs(MediaState state) =>
        TimelineMath.InstantPosition(
            state.RawPositionMs,
            state.PositionMs,
            state.DurationMs,
            state.TimelineLastUpdated,
            state.IsPlaying,
            DateTimeOffset.UtcNow);

    public void OpenAt(double leftDips, double taskbarTopDips, Rect workArea)
    {
        if (!_state.HasSession) return;

        _anchorLeftDips = leftDips;
        _anchorTaskbarTopDips = taskbarTopDips;

        // Calcular posición instantánea al abrir la tarjeta antes de arrancar el timer de 100ms
        _displayPositionMs = ComputeInstantPositionMs(_state);
        _ = _mediaService.RefreshAsync();

        Height = _state.SessionCount > 1 ? MultiSessionHeight : SingleSessionHeight;

        // Keep the card on the monitor of the pill that opened it
        double minLeft = workArea.Left + 8.0;
        double maxLeft = Math.Max(minLeft, workArea.Right - Width - 8.0);
        Left = Math.Clamp(_anchorLeftDips, minLeft, maxLeft);
        Top = Math.Max(8.0, _anchorTaskbarTopDips - Height - 10.0);

        ContentRoot.Opacity = 1;
        SlideTransform.Y = 0;

        Show();
        Activate();

        if (SystemParameters.ClientAreaAnimation && !SettingsService.Current.UltraLowPower)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ContentRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
                { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            SlideTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(160))
                { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }

        Dispatcher.BeginInvoke(UpdateProgressVisuals, DispatcherPriority.Loaded);
        SyncTimerState();
    }

    public void CloseFlyout()
    {
        if (!IsVisible) return;

        _isScrubbing = false;
        CloseOutputs();
        _progressTimer.Stop();
        ContentRoot.BeginAnimation(OpacityProperty, null);
        SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        Hide();
        FlyoutClosed?.Invoke();
    }

    private void SyncTimerState()
    {
        if (TimelineMath.ShouldAnimateProgress(IsVisible && PlayerPanel.IsVisible, _state.HasSession, _state.IsPlaying,
            SettingsService.Current.UltraLowPower, _displayPositionMs, _state.DurationMs))
        {
            if (!_progressTimer.IsEnabled)
            {
                _lastProgressTick = Environment.TickCount64;
                _progressTimer.Start();
            }
        }
        else
        {
            if (_progressTimer.IsEnabled) _progressTimer.Stop();
        }
    }

    private void ProgressTimer_Tick(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        long elapsed = now - _lastProgressTick;
        _lastProgressTick = now;
        if (_isScrubbing) return;
        _displayPositionMs = Math.Min(_state.DurationMs, _displayPositionMs + elapsed);
        UpdateProgressVisuals();
        SyncTimerState();
    }

    private void UpdateProgressVisuals()
    {
        double duration = Math.Max(0, _state.DurationMs);
        double activePos = _isScrubbing ? _scrubPositionMs : _displayPositionMs;
        double clampedPos = duration > 0 ? Math.Clamp(activePos, 0, duration) : 0;
        double ratio = duration > 0 ? clampedPos / duration : 0;

        CurrentTimeText.Text = FormatTime(clampedPos);
        DurationTimeText.Text = FormatTime(duration);

        double trackWidth = ProgressTrack.ActualWidth;
        ProgressFill.Width = trackWidth > 0 ? trackWidth * ratio : 0;
    }

    private static string FormatTime(double ms)
    {
        var totalSeconds = Math.Max(0, (int)Math.Floor(ms / 1000.0));
        return $"{totalSeconds / 60}:{totalSeconds % 60:D2}";
    }

    private void UpdateThumbnail(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            if (_lastThumbnailRef is null) return;
            _lastThumbnailRef = null;
            _artworkColor = null;
            ApplyAccent(_themeService.Current);
            FlyoutArtworkBorder.Background = _themeService.Current.ArtFallbackBg;
            FlyoutArtworkFallback.Visibility = Visibility.Visible;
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
            TrackTransition.Artwork(FlyoutOldArtwork, FlyoutArtworkBorder.Background);
            FlyoutArtworkBorder.Background = brush;
            FlyoutArtworkFallback.Visibility = Visibility.Collapsed;

            _artworkColor = ExtractArtworkColor(bitmap);
            ApplyAccent(_themeService.Current);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not decode album artwork", ex);
            _lastThumbnailRef = null;
            _artworkColor = null;
            ApplyAccent(_themeService.Current);
            FlyoutArtworkBorder.Background = _themeService.Current.ArtFallbackBg;
            FlyoutArtworkFallback.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Progress bar and active toggles use the artwork's color, or the Windows accent as fallback.</summary>
    private void OnSettingsChanged(AppSettings previous, AppSettings next)
    {
        if (previous.ShowSourceBadge != next.ShowSourceBadge)
            Dispatcher.BeginInvoke(() => SourceBadge.Update(FlyoutBadge, _state.SourceAppId));
        if (previous.UltraLowPower != next.UltraLowPower)
        {
            Dispatcher.BeginInvoke(() => UpdateMedia(_state, forceResync: true));
        }
        if (previous.ArtworkAccent != next.ArtworkAccent || previous.ArtworkBackground != next.ArtworkBackground)
        {
            Dispatcher.BeginInvoke(() => ApplyAccent(_themeService.Current));
        }
    }

    private void ApplyAccent(ThemePalette palette)
    {
        Resources["FlyoutTintBrush"] = ArtworkTint(palette);
        var next = palette.Accent;
        if (_artworkColor is { } c && SettingsService.Current.ArtworkAccent)
        {
            var (r, g, b) = ArtworkColor.ForTheme(c, palette.IsLightTheme);
            var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            brush.Freeze();
            next = brush;
        }

        Resources["AccentBrush"] = TrackTransition.Accent(PlayerPanel, (SolidColorBrush)AccentBrush, next);
        AccentChanged?.Invoke(AccentBrush);
    }

    private System.Windows.Media.Brush ArtworkTint(ThemePalette palette)
    {
        if (!SettingsService.Current.ArtworkBackground || _artworkColor is not { } primary ||
            SystemParameters.HighContrast) return palette.FlyoutTintBg;

        var start = ArtworkColor.Background(_secondaryColor ?? primary, palette.IsLightTheme, subtle: true);
        var end = ArtworkColor.Background(primary, palette.IsLightTheme, subtle: false);
        var gradient = new LinearGradientBrush(
            System.Windows.Media.Color.FromArgb(225, start.R, start.G, start.B),
            System.Windows.Media.Color.FromArgb(225, end.R, end.G, end.B), -25);
        gradient.Freeze();
        return gradient;
    }

    private (byte R, byte G, byte B)? ExtractArtworkColor(BitmapSource source)
    {
        _secondaryColor = null;
        try
        {
            // Downsample to 24 px wide: plenty for a dominant color, and costs microseconds
            var small = new TransformedBitmap(source, new ScaleTransform(
                24.0 / source.PixelWidth, 24.0 / source.PixelWidth));
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int stride = bgra.PixelWidth * 4;
            var pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            return ArtworkColor.Dominant(pixels, out _secondaryColor) ?? ArtworkColor.Monochrome;
        }
        catch (Exception ex)
        {
            Log.Debug("Artwork color extraction failed", ex);
            return null;
        }
    }

    /// <summary>Tooltip plus the name screen readers announce (icon-only buttons have no text otherwise).</summary>
    private static void Label(FrameworkElement element, string text)
    {
        element.ToolTip = text;
        System.Windows.Automation.AutomationProperties.SetName(element, text);
    }

    /// <summary>
    /// Keyboard control: Esc closes, Space plays/pauses, Left/Right seek 5 s, Ctrl+Left/Right change
    /// track, Enter switches to the source app. Tab moves between the buttons.
    /// </summary>
    private async void Flyout_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (OutputPanel.IsVisible)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                OutputBack_Click(sender, e);
            }
            return;
        }
        bool onButton = e.OriginalSource is System.Windows.Controls.Button;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                CloseFlyout();
                break;

            case Key.Space when !onButton && _state.HasSession:
                e.Handled = true;
                await _mediaService.PlayPauseAsync();
                break;

            case Key.Enter when !onButton && _state.HasSession:
                e.Handled = true;
                _mediaService.FocusSourceApp();
                CloseFlyout();
                break;

            case Key.Left when ctrl && _state.HasSession:
                e.Handled = true;
                await _mediaService.PreviousAsync();
                break;

            case Key.Right when ctrl && _state.HasSession:
                e.Handled = true;
                await _mediaService.NextAsync();
                break;

            case Key.Left or Key.Right when _state.CanSeek && _state.DurationMs > 0:
                e.Handled = true;
                double step = e.Key == Key.Left ? -5000 : 5000;
                if (SettingsService.Current.UltraLowPower) _displayPositionMs = ComputeInstantPositionMs(_state);
                _displayPositionMs = Math.Clamp(_displayPositionMs + step, 0, _state.DurationMs);
                UpdateProgressVisuals();
                SyncTimerState();
                await _mediaService.SeekAsync(_displayPositionMs);
                break;
        }
    }

    private void OutputButton_Click(object sender, RoutedEventArgs e)
    {
        if (Outputs is null) return;
        PlayerPanel.Visibility = Visibility.Collapsed;
        OutputPanel.Visibility = Visibility.Visible;
        SyncTimerState();
        Outputs.DevicesChanged += RenderOutputs;
        Outputs.SetPickerOpen(true);
        RenderOutputs();
        OutputBack.Focus();
    }

    private void RenderOutputs()
    {
        if (Outputs is null) return;
        OutputHeading.Text = LocalizationService.Output;
        OutputList.Children.Clear();
        foreach (var output in Outputs.Devices)
        {
            var item = new System.Windows.Controls.Button
            {
                Style = (Style)Resources["FluentIconButtonStyle"],
                Width = double.NaN,
                Height = 30,
                Content = new System.Windows.Controls.TextBlock
                {
                    Text = (output.Selected ? "✓  " : "") + output.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Width = 270
                }
            };
            Label(item, output.Name);
            item.Click += (_, e) =>
            {
                if (output.Selected || Outputs.Select(output.Id)) OutputBack_Click(item, e);
                else OutputHeading.Text = LocalizationService.SwitchFailed;
            };
            OutputList.Children.Add(item);
        }
        if (OutputList.Children.Count == 0)
            OutputHeading.Text = Outputs.Enumerating ? LocalizationService.Output + "…" : LocalizationService.NoOutputs;
    }

    private void CloseOutputs()
    {
        if (OutputPanel.Visibility != Visibility.Visible || Outputs is null) return;
        Outputs.DevicesChanged -= RenderOutputs;
        Outputs.SetPickerOpen(false);
        OutputPanel.Visibility = Visibility.Collapsed;
        PlayerPanel.Visibility = Visibility.Visible;
        OutputList.Children.Clear();
    }

    private void OutputBack_Click(object sender, RoutedEventArgs e)
    {
        CloseOutputs();
        _displayPositionMs = ComputeInstantPositionMs(_state);
        Dispatcher.BeginInvoke(UpdateProgressVisuals, DispatcherPriority.Loaded);
        SyncTimerState();
        OutputButton.Focus();
    }

    private void SoundSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:sound")
                { UseShellExecute = true });
            CloseFlyout();
        }
        catch (Exception ex) { Log.Warn("Could not open sound settings", ex); }
    }

    private void FocusSourceApp_Click(object sender, MouseButtonEventArgs e)
    {
        if (!_state.HasSession) return;
        _mediaService.FocusSourceApp();
        CloseFlyout();
        e.Handled = true;
    }

    private async void PrevSessionButton_Click(object sender, RoutedEventArgs e)
    {
        await _mediaService.SelectPreviousSessionAsync();
    }

    private async void NextSessionButton_Click(object sender, RoutedEventArgs e)
    {
        await _mediaService.SelectNextSessionAsync();
    }

    private async void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_state.HasSession) return;
        await _mediaService.PlayPauseAsync();
    }

    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_state.HasSession) return;
        await _mediaService.NextAsync();
    }

    private async void ShuffleButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_state.HasSession) return;
        await _mediaService.ToggleShuffleAsync();
    }

    private async void RepeatButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_state.HasSession) return;
        await _mediaService.CycleRepeatAsync();
    }

    private async void PrevButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_state.HasSession) return;
        await _mediaService.PreviousAsync();
    }

    private double PositionFromMouse(System.Windows.Input.MouseEventArgs e)
    {
        double width = ProgressTrack.ActualWidth;
        if (width <= 0 || _state.DurationMs <= 0) return 0;

        var point = e.GetPosition(ProgressTrack);
        double ratio = Math.Clamp(point.X / width, 0.0, 1.0);
        return ratio * _state.DurationMs;
    }

    private void ProgressHitArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_state.HasSession || !_state.CanSeek || _state.DurationMs <= 0) return;

        _isScrubbing = true;
        ProgressHitArea.CaptureMouse();
        _scrubPositionMs = PositionFromMouse(e);
        UpdateProgressVisuals();
        e.Handled = true;
    }

    private void ProgressHitArea_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isScrubbing) return;
        _scrubPositionMs = PositionFromMouse(e);
        UpdateProgressVisuals();
    }

    private async void ProgressHitArea_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isScrubbing) return;

        _isScrubbing = false;
        ProgressHitArea.ReleaseMouseCapture();

        _displayPositionMs = _scrubPositionMs;
        UpdateProgressVisuals();
        SyncTimerState();
        await _mediaService.SeekAsync(_displayPositionMs);
        e.Handled = true;
    }
}
