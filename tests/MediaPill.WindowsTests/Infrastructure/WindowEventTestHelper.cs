using System.Reflection;
using System.Windows;

namespace MediaPill.WindowsTests.Infrastructure;

internal static class WindowEventTestHelper
{
    /// <summary>
    /// FlyoutWindow closes itself on <see cref="Window.Deactivated"/>; showing off-screen in tests can
    /// fire that immediately and hide the window before timer assertions run.
    /// </summary>
    public static void SuppressDeactivatedAutoClose(Window window)
    {
        var field = FindEventField(window.GetType(), nameof(Window.Deactivated))
                    ?? FindEventField(typeof(Window), nameof(Window.Deactivated));
        field?.SetValue(window, null);
    }

    /// <summary>Lets a test show the pill without registering shell hooks, hotkeys or the appbar.</summary>
    public static void SuppressSourceInitialized(Window window)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        var events = (System.ComponentModel.EventHandlerList)typeof(Window).GetProperty("Events", flags)!.GetValue(window)!;
        var key = typeof(Window).GetField("EVENT_SOURCEINITIALIZED", flags)!.GetValue(null)!;
        events.RemoveHandler(key, events[key]);
        if (events[key] is not null) throw new InvalidOperationException("SourceInitialized is still attached.");
    }

    private static FieldInfo? FindEventField(Type type, string eventName)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
                                       | BindingFlags.FlattenHierarchy;
            var field = t.GetField(eventName, flags);
            if (field is not null) return field;
        }

        return null;
    }
}