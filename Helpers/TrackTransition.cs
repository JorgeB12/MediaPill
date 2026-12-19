using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MediaPill.Services;
using Brush = System.Windows.Media.Brush;

namespace MediaPill.Helpers;

internal static class TrackTransition
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(190);

    private static bool Enabled(FrameworkElement target) =>
        target.IsVisible && SettingsService.Current.TrackTransitions &&
        !SettingsService.Current.UltraLowPower && SystemParameters.ClientAreaAnimation;

    public static void Title(FrameworkElement target)
    {
        if (!Enabled(target)) return;
        var slide = new TranslateTransform();
        target.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0, Duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
        target.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Duration)
            { FillBehavior = FillBehavior.Stop });
    }

    public static void Artwork(Border overlay, Brush? previous)
    {
        overlay.BeginAnimation(UIElement.OpacityProperty, null);
        overlay.Background = null;
        if (previous is not ImageBrush || !Enabled(overlay)) return;
        overlay.Background = previous;
        var fade = new DoubleAnimation(1, 0, Duration) { FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) =>
        {
            if (overlay.Background == previous) overlay.Background = null;
        };
        overlay.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public static SolidColorBrush Accent(FrameworkElement target, SolidColorBrush previous, SolidColorBrush next)
    {
        if (!Enabled(target) || previous.Color == next.Color) return next;
        var brush = next.Clone();
        brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(previous.Color, next.Color, Duration)
            { FillBehavior = FillBehavior.Stop });
        return brush;
    }
}
