using System.Reflection;
using System.Windows.Threading;
using MediaPill;

namespace MediaPill.WindowsTests.Infrastructure;

internal static class FlyoutReflection
{
    private static readonly FieldInfo ProgressTimerField =
        typeof(FlyoutWindow).GetField("_progressTimer", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("FlyoutWindow._progressTimer not found.");

    public static DispatcherTimer ProgressTimer(FlyoutWindow flyout) =>
        (DispatcherTimer)ProgressTimerField.GetValue(flyout)!;

    public static bool IsProgressTimerEnabled(FlyoutWindow flyout) =>
        ProgressTimer(flyout).IsEnabled;
}