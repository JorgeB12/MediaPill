using System.Reflection;
using MediaPill.Services;

namespace MediaPill.WindowsTests.Infrastructure;

/// <summary>Mutates <see cref="SettingsService.Current"/> in memory only (no disk writes).</summary>
internal static class SettingsTestHelper
{
    private static readonly PropertyInfo CurrentProperty =
        typeof(SettingsService).GetProperty(nameof(SettingsService.Current), BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException("SettingsService.Current not found.");

    public static IDisposable Override(AppSettings settings)
    {
        var previous = SettingsService.Current;
        CurrentProperty.SetValue(null, settings);
        return new RestoreScope(previous);
    }

    public static void SetCurrent(AppSettings settings) =>
        CurrentProperty.SetValue(null, settings);

    public static void RaiseChanged(AppSettings previous, AppSettings next)
    {
        if (typeof(SettingsService).GetField("Changed", BindingFlags.Static | BindingFlags.NonPublic)
                ?.GetValue(null) is Action<AppSettings, AppSettings> handlers)
        {
            handlers(previous, next);
        }
    }

    private sealed class RestoreScope(AppSettings previous) : IDisposable
    {
        public void Dispose() => CurrentProperty.SetValue(null, previous);
    }
}