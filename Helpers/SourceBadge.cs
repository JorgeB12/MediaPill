using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using MediaPill.Services;
using Windows.ApplicationModel;

namespace MediaPill.Helpers;

internal static class SourceBadge
{
    // Accessed on the dispatcher. Share in-flight work, including negative results, across monitors.
    private static readonly Dictionary<string, Task<BitmapSource?>> Icons = new(StringComparer.OrdinalIgnoreCase);

    private static readonly System.Windows.Media.Brush InitialBackground = CreateInitialBackground();

    private static System.Windows.Media.Brush CreateInitialBackground()
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(32, 32, 32));
        brush.Freeze();
        return brush;
    }

    public static async void Update(Border badge, string appId)
    {
        if (!SettingsService.Current.ShowSourceBadge || string.IsNullOrWhiteSpace(appId))
        {
            badge.Tag = null;
            badge.Child = null;
            badge.Visibility = Visibility.Collapsed;
            return;
        }
        if (Equals(badge.Tag, appId)) return;
        badge.Tag = appId;
        string name = KnownApps.GetDisplayName(appId);
        badge.Visibility = Visibility.Visible;
        badge.Background = InitialBackground;
        badge.Child = new TextBlock
        {
            Text = System.Globalization.StringInfo.GetNextTextElement(name),
            FontSize = badge.Width * .60,
            FontWeight = FontWeights.SemiBold,
            Foreground = System.Windows.Media.Brushes.White,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (!Icons.TryGetValue(appId, out var icon))
        {
            if (Icons.Count >= 24) Icons.Remove(Icons.Keys.First());
            Icons[appId] = icon = Task.Run(() => LoadAsync(appId));
        }
        if (await icon is { } source && Equals(badge.Tag, appId))
            ShowIcon(badge, source);
    }

    /// <summary>App icons have their own shape, so they fill the badge without the dark circle behind them.</summary>
    internal static void ShowIcon(Border badge, BitmapSource source)
    {
        var image = new System.Windows.Controls.Image { Source = source };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(image, System.Windows.Media.BitmapScalingMode.HighQuality);
        badge.Background = null;
        badge.Child = image;
    }

    /// <summary>
    /// Cuts the transparent margin around an icon. Windows returns some packaged logos (Apple Music)
    /// as a small glyph centered on a canvas three times its size.
    /// </summary>
    internal static BitmapSource TrimMargin(BitmapSource source)
    {
        var bgra = new FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);

        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (pixels[y * stride + x * 4 + 3] <= 16) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }
        if (right < 0) return source;

        // Copied so the full-size original isn't kept in memory
        var trimmed = new CachedBitmap(
            new CroppedBitmap(bgra, new Int32Rect(left, top, right - left + 1, bottom - top + 1)),
            BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        trimmed.Freeze();
        return trimmed;
    }

    private static async Task<BitmapSource?> LoadAsync(string appId)
    {
        if (appId.Contains('!'))
        {
            try
            {
                var info = AppInfo.GetFromAppUserModelId(appId);
                var logo = info.DisplayInfo.GetLogo(new Windows.Foundation.Size(32, 32));
                using var stream = await logo.OpenReadAsync();
                using var input = stream.AsStreamForRead();
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = input;
                bitmap.EndInit();
                bitmap.Freeze();
                return TrimMargin(bitmap);
            }
            catch (Exception ex) { Log.Debug("No packaged player logo", ex); }
        }

        try
        {
            foreach (var name in KnownApps.GetCandidateProcessNames(appId))
            {
                var processes = Process.GetProcessesByName(name);
                try
                {
                    foreach (var process in processes)
                    {
                        if (process.MainModule?.FileName is not { } path) continue;
                        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                        if (icon is null) continue;
                        var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                            BitmapSizeOptions.FromWidthAndHeight(32, 32));
                        image.Freeze();
                        return TrimMargin(image);
                    }
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
        }
        catch (Exception ex) { Log.Debug("No desktop player icon", ex); }
        return null;
    }
}
