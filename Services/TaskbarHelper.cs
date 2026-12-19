using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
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

    /// <summary>True when "Automatically hide the taskbar" is on.</summary>
    public static bool IsTaskbarAutoHide()
    {
        var data = new NativeMethods.AppBarData { CbSize = Marshal.SizeOf<NativeMethods.AppBarData>() };
        var state = NativeMethods.SHAppBarMessage(NativeMethods.AbmGetState, ref data);
        return ((long)state & NativeMethods.AbsAutoHide) != 0;
    }

    /// <summary>
    /// Free horizontal span (physical pixels) where the pill can sit without covering taskbar buttons:
    /// on a centered taskbar the gap left of the icons (after Widgets), on a left-aligned one the gap
    /// between the last icon and the tray. Reads the buttons through UI Automation; slow-ish (tens of ms,
    /// more the first time), so call it off the UI thread. Null when the layout can't be read.
    /// </summary>
    public static (int Left, int Right)? FindPillSlot(IntPtr taskbarHwnd, IntPtr selfHwnd, bool centered)
    {
        try
        {
            if (!NativeMethods.GetWindowRect(taskbarHwnd, out var tb)) return null;

            var root = AutomationElement.FromHandle(taskbarHwnd);
            var elements = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);

            var occupied = new List<(int L, int R)>();
            foreach (AutomationElement e in elements)
            {
                var info = e.Current;
                // Our own pill (owned by the taskbar) shows up in its tree: skip all of it
                if (info.ProcessId == Environment.ProcessId || info.NativeWindowHandle == selfHwnd.ToInt32()) continue;
                if (!IsTaskbarButton(info.ClassName, info.ControlType)) continue;

                var r = info.BoundingRectangle;
                if (r.IsEmpty || r.Width <= 0 || r.Width > (tb.Right - tb.Left) / 2.0) continue;
                occupied.Add(((int)r.Left, (int)r.Right));
            }

            if (occupied.Count == 0) return null;
            occupied.Sort((a, b) => a.L.CompareTo(b.L));

            // Gaps between buttons, plus the edges of the taskbar
            var gaps = new List<(int L, int R)>();
            int cursor = tb.Left;
            foreach (var (l, r) in occupied)
            {
                if (l > cursor) gaps.Add((cursor, l));
                cursor = Math.Max(cursor, r);
            }
            if (tb.Right > cursor) gaps.Add((cursor, tb.Right));
            if (gaps.Count == 0) return null;

            // Centered: the first gap (left of Start, after Widgets). Left-aligned: the widest gap,
            // which is the one between the app icons and the tray.
            if (!centered) return gaps.MaxBy(g => g.R - g.L);
            int minUseful = (tb.Bottom - tb.Top); // ignore slivers between buttons
            return gaps.FirstOrDefault(g => g.R - g.L >= minUseful, gaps[0]);
        }
        catch (Exception ex)
        {
            Log.Debug("Could not read the taskbar layout", ex);
            return null;
        }
    }

    private static bool IsTaskbarButton(string className, ControlType type) =>
        type == ControlType.Button ||
        className.Contains("Button", StringComparison.OrdinalIgnoreCase) ||
        className.EndsWith("AutomationPeer", StringComparison.Ordinal) && className != "Taskbar.TaskbarFrameAutomationPeer";
}
