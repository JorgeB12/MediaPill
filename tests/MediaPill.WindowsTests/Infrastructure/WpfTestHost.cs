using System.Windows.Threading;

namespace MediaPill.WindowsTests.Infrastructure;

internal static class WpfTestHost
{
  /// <summary>Pumps the dispatcher without wall-clock waits (avoids fragile timing tests).</summary>
    public static void Pump(Dispatcher dispatcher, int passes = 4)
    {
        for (var i = 0; i < passes; i++)
        {
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }
}