using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace MediaPill.Services;

/// <summary>
/// Minimal thread-safe file logger with size-based rotation.
/// Writes to %LocalAppData%\MediaPill\log.txt (rotated to log.old.txt at 512 KB).
/// Never throws: logging must not be able to crash the widget.
/// </summary>
public static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MediaPill");

    public static string FilePath { get; } = Path.Combine(Directory, "log.txt");

    private static string OldFilePath => Path.Combine(Directory, "log.old.txt");

    public static void Info(string message, [CallerMemberName] string caller = "") =>
        Write("INFO", caller, message, null);

    public static void Warn(string message, Exception? ex = null, [CallerMemberName] string caller = "") =>
        Write("WARN", caller, message, ex);

    public static void Error(string message, Exception? ex = null, [CallerMemberName] string caller = "") =>
        Write("ERROR", caller, message, ex);

    /// <summary>
    /// For "expected" failures (GSMTC sessions vanishing mid-read, etc.). Only written in Debug builds
    /// to avoid filling the log with noise in release.
    /// </summary>
    [Conditional("DEBUG")]
    public static void Debug(string message, Exception? ex = null, [CallerMemberName] string caller = "") =>
        Write("DEBUG", caller, message, ex);

    private static void Write(string level, string caller, string message, Exception? ex)
    {
        try
        {
            var sb = new StringBuilder()
                .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                .Append(" [").Append(level).Append("] ")
                .Append(caller).Append(": ")
                .Append(message);

            if (ex is not null)
            {
                sb.AppendLine().Append("    ").Append(ex.GetType().FullName).Append(": ").Append(ex.Message);
                if (level != "DEBUG" && ex.StackTrace is not null)
                {
                    sb.AppendLine().Append(ex.StackTrace);
                }
            }

            sb.AppendLine();

            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Copy(FilePath, OldFilePath, overwrite: true);
                    File.Delete(FilePath);
                }

                File.AppendAllText(FilePath, sb.ToString());
            }
        }
        catch
        {
            // Logging must never throw.
        }
    }

    public static void OpenLogFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = File.Exists(FilePath) ? $"/select,\"{FilePath}\"" : $"\"{Directory}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Error("Could not open log folder", ex);
        }
    }
}
