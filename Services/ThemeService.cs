using System.Windows.Media;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;

namespace MediaPill.Services;

public sealed record ThemePalette(
    bool IsLightTheme,
    SolidColorBrush TextPrimary,
    SolidColorBrush TextSecondary,
    SolidColorBrush Accent,
    SolidColorBrush TaskbarHoverBg,
    SolidColorBrush TaskbarHoverBorder,
    SolidColorBrush ButtonHoverBg,
    SolidColorBrush ButtonPressedBg,
    SolidColorBrush TrackBg,
    SolidColorBrush ArtFallbackBg,
    SolidColorBrush ArtFallbackIcon,
    SolidColorBrush FlyoutTintBg);

public sealed class ThemeService : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string DwmKey = @"Software\Microsoft\Windows\DWM";

    public ThemePalette Current { get; private set; }

    public event Action<ThemePalette>? ThemeChanged;

    public ThemeService()
    {
        Current = ReadPalette();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General
            or UserPreferenceCategory.Color
            or UserPreferenceCategory.VisualStyle)
        {
            var next = ReadPalette();
            Current = next;
            ThemeChanged?.Invoke(next);
        }
    }

    private static ThemePalette ReadPalette()
    {
        bool isLight = ReadSystemUsesLightTheme();
        MediaColor accent = ReadAccentColor(isLight);

        if (isLight)
        {
            return new ThemePalette(
                IsLightTheme: true,
                TextPrimary: Freeze(MediaColor.FromArgb(0xE4, 0x00, 0x00, 0x00)),
                TextSecondary: Freeze(MediaColor.FromArgb(0x9E, 0x00, 0x00, 0x00)),
                Accent: Freeze(accent),
                TaskbarHoverBg: Freeze(MediaColor.FromArgb(0x14, 0x00, 0x00, 0x00)),
                TaskbarHoverBorder: Freeze(MediaColor.FromArgb(0x1A, 0x00, 0x00, 0x00)),
                ButtonHoverBg: Freeze(MediaColor.FromArgb(0x12, 0x00, 0x00, 0x00)),
                ButtonPressedBg: Freeze(MediaColor.FromArgb(0x1C, 0x00, 0x00, 0x00)),
                TrackBg: Freeze(MediaColor.FromArgb(0x24, 0x00, 0x00, 0x00)),
                ArtFallbackBg: Freeze(MediaColor.FromArgb(0x14, 0x00, 0x00, 0x00)),
                ArtFallbackIcon: Freeze(MediaColor.FromArgb(0xB0, 0x00, 0x00, 0x00)),
                FlyoutTintBg: Freeze(MediaColor.FromArgb(0x99, 0xF3, 0xF3, 0xF3)));
        }

        return new ThemePalette(
            IsLightTheme: false,
            TextPrimary: Freeze(MediaColor.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)),
            TextSecondary: Freeze(MediaColor.FromArgb(0xA8, 0xFF, 0xFF, 0xFF)),
            Accent: Freeze(accent),
            TaskbarHoverBg: Freeze(MediaColor.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            TaskbarHoverBorder: Freeze(MediaColor.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
            ButtonHoverBg: Freeze(MediaColor.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            ButtonPressedBg: Freeze(MediaColor.FromArgb(0x0C, 0xFF, 0xFF, 0xFF)),
            TrackBg: Freeze(MediaColor.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
            ArtFallbackBg: Freeze(MediaColor.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
            ArtFallbackIcon: Freeze(MediaColor.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)),
            FlyoutTintBg: Freeze(MediaColor.FromArgb(0x88, 0x20, 0x20, 0x20)));
    }

    private static bool ReadSystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            if (key?.GetValue("SystemUsesLightTheme") is int val)
            {
                return val != 0;
            }
        }
        catch { }

        return false;
    }

    private static MediaColor ReadAccentColor(bool isLight)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DwmKey);
            if (key?.GetValue("AccentColor") is int abgr)
            {
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);

                // En tema oscuro, aclarar ligeramente acentos muy oscuros para mantener contraste en la barra de progreso
                if (!isLight)
                {
                    double luminance = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
                    if (luminance < 0.45)
                    {
                        r = (byte)Math.Min(255, r + (int)((255 - r) * 0.42));
                        g = (byte)Math.Min(255, g + (int)((255 - g) * 0.42));
                        b = (byte)Math.Min(255, b + (int)((255 - b) * 0.42));
                    }
                }

                return MediaColor.FromRgb(r, g, b);
            }
        }
        catch { }

        return isLight
            ? MediaColor.FromRgb(0x00, 0x67, 0xC0)
            : MediaColor.FromRgb(0x60, 0xCD, 0xFF);
    }

    private static SolidColorBrush Freeze(MediaColor color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
