using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MediaPill.Helpers;
using MediaPill.Services;
using MediaState = MediaPill.Models.MediaState;

namespace MediaPill;

/// <summary>
/// Transient "Dynamic Island" that grows out of the taskbar pill when the track changes,
/// shows large artwork + title for a moment, then shrinks back. Click-through and never activates.
/// </summary>
public partial class IslandWindow : Window
{
    private static readonly TimeSpan HoldDuration = TimeSpan.FromMilliseconds(2600);

    private readonly DispatcherTimer _holdTimer;
    private bool _isHiding;

    public IslandWindow()
    {
        InitializeComponent();

        _holdTimer = new DispatcherTimer { Interval = HoldDuration };
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            AnimateOut();
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GwlExStyle);
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GwlExStyle,
                exStyle | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate | NativeMethods.WsExTransparent);
        };

        Closed += (_, _) => _holdTimer.Stop();
    }

    /// <summary>Shows (or refreshes, if already visible) the island anchored above the pill.</summary>
    public void ShowTrack(MediaState state, double pillLeftDips, double pillWidthDips, double taskbarTopDips, Rect workArea)
    {
        SourceText.Text = state.SourceDisplayName;
        TitleText.Text = string.IsNullOrWhiteSpace(state.Title) ? LocalizationService.NowPlaying : state.Title;
        ArtistText.Text = !string.IsNullOrWhiteSpace(state.Artist) ? state.Artist : state.Album;
        ArtistText.Visibility = string.IsNullOrWhiteSpace(ArtistText.Text) ? Visibility.Collapsed : Visibility.Visible;
        SetArtwork(state.ThumbnailBytes);

        // Center over the pill, kept inside the monitor's work area
        double left = pillLeftDips + (pillWidthDips - Width) / 2;
        Left = Math.Clamp(left, workArea.Left + 4, Math.Max(workArea.Left + 4, workArea.Right - Width - 4));
        Top = taskbarTopDips - Height - 2;

        _holdTimer.Stop();
        if (!IsVisible || _isHiding)
        {
            _isHiding = false;
            Show();
            AnimateIn();
        }

        _holdTimer.Start();
    }

    /// <summary>Updates the artwork if it arrives late (Apple Music often publishes it after the title).</summary>
    public void RefreshArtwork(MediaState state)
    {
        if (IsVisible && !_isHiding) SetArtwork(state.ThumbnailBytes);
    }

    public void HideNow()
    {
        _holdTimer.Stop();
        _isHiding = false;
        Island.BeginAnimation(OpacityProperty, null);
        Island.Opacity = 0;
        Hide();
    }

    private void AnimateIn()
    {
        var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
        var duration = TimeSpan.FromMilliseconds(320);

        IslandScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.4, 1, duration) { EasingFunction = spring });
        IslandScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.5, 1, duration) { EasingFunction = spring });
        Island.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    private void AnimateOut()
    {
        _isHiding = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var duration = TimeSpan.FromMilliseconds(220);

        IslandScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.4, duration) { EasingFunction = ease });
        IslandScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.5, duration) { EasingFunction = ease });

        var fade = new DoubleAnimation(1, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_isHiding)
            {
                _isHiding = false;
                Hide();
            }
        };
        Island.BeginAnimation(OpacityProperty, fade);
    }

    private void SetArtwork(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            ArtworkBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            ArtworkFallback.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            using var ms = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 128;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();

            var brush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            brush.Freeze();

            ArtworkBorder.Background = brush;
            ArtworkFallback.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Log.Debug("Island artwork decode failed", ex);
            ArtworkFallback.Visibility = Visibility.Visible;
        }
    }
}
