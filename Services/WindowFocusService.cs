using System.Diagnostics;
using MediaPill.Helpers;

namespace MediaPill.Services;

/// <summary>Brings the window of a media source app to the foreground.</summary>
public static class WindowFocusService
{
    public static void FocusApp(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return;

        try
        {
            foreach (var procName in KnownApps.GetCandidateProcessNames(appId))
            {
                var processes = Process.GetProcessesByName(procName);
                try
                {
                    foreach (var proc in processes)
                    {
                        var hwnd = proc.MainWindowHandle;
                        if (hwnd == IntPtr.Zero)
                        {
                            hwnd = FindVisibleWindowForProcess((uint)proc.Id);
                        }

                        if (hwnd != IntPtr.Zero)
                        {
                            if (NativeMethods.IsIconic(hwnd))
                            {
                                NativeMethods.ShowWindow(hwnd, NativeMethods.SwRestore);
                            }
                            NativeMethods.SetForegroundWindow(hwnd);
                            return;
                        }
                    }
                }
                finally
                {
                    foreach (var proc in processes) proc.Dispose();
                }
            }

            // Fallback for MSIX / Store apps (e.g. Apple Music minimized to the tray)
            if (appId.Contains('!'))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"shell:AppsFolder\\{appId}",
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not focus source app '{appId}'", ex);
        }
    }

    private static IntPtr FindVisibleWindowForProcess(uint pid)
    {
        IntPtr found = IntPtr.Zero;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint winPid);
            if (winPid == pid && NativeMethods.IsWindowVisible(hwnd))
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return found;
    }
}
