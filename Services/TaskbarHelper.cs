using System.Runtime.InteropServices;
using System.Text;
using MediaPill.Helpers;
using Microsoft.Win32;

namespace MediaPill.Services;

internal static class TaskbarHelper
{
    private const string ExplorerAdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    private static readonly HashSet<string> IgnoredFullscreenClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "ApplicationFrameWindow"
    };

    public static IntPtr GetTaskbarHandle() =>
        NativeMethods.FindWindow("Shell_TrayWnd", null);

    /// <summary>Taskbars of secondary monitors (one Shell_SecondaryTrayWnd per extra display).</summary>
    public static List<IntPtr> GetSecondaryTaskbarHandles()
    {
        var result = new List<IntPtr>();
        IntPtr hwnd = IntPtr.Zero;
        while ((hwnd = NativeMethods.FindWindowEx(IntPtr.Zero, hwnd, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            if (NativeMethods.IsWindowVisible(hwnd)) result.Add(hwnd);
        }
        return result;
    }

    /// <summary>
    /// Retorna true si la barra de tareas de Windows 11 está centrada (TaskbarAl == 1 o ausente).
    /// </summary>
    public static bool IsTaskbarCentered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ExplorerAdvancedKey);
            if (key?.GetValue("TaskbarAl") is int val)
            {
                return val != 0;
            }
        }
        catch { }

        return true;
    }

    /// <summary>
    /// Retorna true si el botón de Widgets está habilitado en la barra de tareas (TaskbarDa == 1).
    /// </summary>
    public static bool IsWidgetsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ExplorerAdvancedKey);
            if (key?.GetValue("TaskbarDa") is int val)
            {
                return val != 0;
            }
        }
        catch { }

        return false;
    }

    /// <summary>
    /// Calcula una coordenada X segura (en DIPs) sobre la barra de tareas evitando colisiones
    /// con el botón de Widgets o los íconos cuando la barra está alineada a la izquierda.
    /// </summary>
    public static double CalculateSafeLeftDips(
        IntPtr taskbarHwnd,
        NativeMethods.Rect taskbarRect,
        double scaleX,
        double widgetWidthDips,
        bool isPrimary = true)
    {
        double tbLeft = taskbarRect.Left * scaleX;
        double tbRight = taskbarRect.Right * scaleX;

        if (!isPrimary)
        {
            // Secondary taskbars have no Widgets button or tray: left edge when centered,
            // otherwise just left of the clock area on the right.
            if (IsTaskbarCentered()) return tbLeft + 8.0;
            return Math.Max(tbLeft + 8.0, tbRight - widgetWidthDips - 150.0);
        }

        if (IsTaskbarCentered())
        {
            // En barra centrada: si Widgets está activo reservamos margen a la izquierda para no taparlo
            double leftMargin = IsWidgetsEnabled() ? 160.0 : 8.0;
            return Math.Min(tbLeft + leftMargin, Math.Max(tbLeft + 8.0, tbRight - widgetWidthDips - 8.0));
        }

        // En barra alineada a la izquierda: ubicar justo a la izquierda del área de notificación (TrayNotifyWnd)
        var trayNotifyHwnd = NativeMethods.FindWindowEx(taskbarHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        if (trayNotifyHwnd != IntPtr.Zero && NativeMethods.GetWindowRect(trayNotifyHwnd, out var trayRect))
        {
            double trayLeft = trayRect.Left * scaleX;
            double candidate = trayLeft - widgetWidthDips - 10.0;
            if (candidate > tbLeft + 8.0)
            {
                return candidate;
            }
        }

        return tbLeft + 8.0;
    }

    /// <summary>
    /// Detecta si existe una aplicación en pantalla completa (juegos, videos o presentaciones)
    /// combinando SHQueryUserNotificationState y la geometría de la ventana en primer plano.
    /// </summary>
    public static bool IsFullscreenAppActive(IntPtr selfHwnd, IntPtr taskbarHwnd)
    {
        try
        {
            if (NativeMethods.SHQueryUserNotificationState(out var state) == 0)
            {
                if (state == NativeMethods.QueryUserNotificationState.QunsRunningD3DFullScreen ||
                    state == NativeMethods.QueryUserNotificationState.QunsPresentationMode)
                {
                    return true;
                }
            }
        }
        catch { }

        try
        {
            var fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == selfHwnd || fg == taskbarHwnd || !NativeMethods.IsWindowVisible(fg))
            {
                return false;
            }

            var sb = new StringBuilder(256);
            NativeMethods.GetClassName(fg, sb, sb.Capacity);
            string className = sb.ToString();

            // Ignorar escritorio y barra de tareas
            if (className.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
                className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
                className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                className.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!NativeMethods.GetWindowRect(fg, out var winRect))
            {
                return false;
            }

            // Verificar que la ventana cubra el mismo monitor donde vive la barra de tareas
            IntPtr fgMonitor = NativeMethods.MonitorFromWindow(fg, NativeMethods.MonitorDefaultToNearest);
            IntPtr tbMonitor = taskbarHwnd != IntPtr.Zero
                ? NativeMethods.MonitorFromWindow(taskbarHwnd, NativeMethods.MonitorDefaultToNearest)
                : fgMonitor;

            if (fgMonitor != tbMonitor)
            {
                return false;
            }

            var monitorInfo = new NativeMethods.MonitorInfo
            {
                CbSize = Marshal.SizeOf<NativeMethods.MonitorInfo>()
            };

            if (!NativeMethods.GetMonitorInfo(fgMonitor, ref monitorInfo))
            {
                return false;
            }

            var mon = monitorInfo.RcMonitor;
            const int tolerancePx = 2;
            bool coversMonitor =
                winRect.Left <= mon.Left + tolerancePx &&
                winRect.Top <= mon.Top + tolerancePx &&
                winRect.Right >= mon.Right - tolerancePx &&
                winRect.Bottom >= mon.Bottom - tolerancePx;

            return coversMonitor;
        }
        catch
        {
            return false;
        }
    }
}
