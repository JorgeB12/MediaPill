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
            badge.Child = new System.Windows.Controls.Image { Source = source };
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
                bitmap.DecodePixelWidth = 32;
                bitmap.StreamSource = input;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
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
                        return image;
                    }
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
        }
        catch (Exception ex) { Log.Debug("No desktop player icon", ex); }
        return null;
    }
}
