using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaPill.Services;

public enum PillClickAction
{
    None,
    PlayPause,
    Next,
    Previous
}

/// <summary>User preferences. Records are immutable: change them with <c>with</c> + <see cref="SettingsService.Update"/>.</summary>
public sealed record AppSettings
{
    public bool UltraLowPower { get; init; }
    public bool TrackTransitions { get; init; } = true;
    public bool ArtworkBackground { get; init; }
    public bool ShowSourceBadge { get; init; } = true;
    public bool PauseOnDisconnect { get; init; }
    public bool ResumeOnReconnect { get; init; }
    public bool MusicOnly { get; init; }
    public string[] IgnoredApps { get; init; } = [];

    /// <summary>Tint the progress bar and toggles with the album artwork's color.</summary>
    public bool ArtworkAccent { get; init; } = true;

    /// <summary>Scroll long titles on the taskbar pill while hovered.</summary>
    public bool TitleMarquee { get; init; } = true;

    /// <summary>KnownApps key that wins over other playing sessions; empty disables the rule.</summary>
    public string PriorityApp { get; init; } = KnownApps.AppleMusicKey;

    /// <summary>Hide the pill when there is no media session at all (instead of showing the idle note icon).</summary>
    public bool HideWhenNoMedia { get; init; }

    /// <summary>Thin progress line along the bottom of the pill, in the accent color.</summary>
    public bool ShowPillProgress { get; init; }

    public PillClickAction MiddleClickAction { get; init; } = PillClickAction.PlayPause;
    public PillClickAction RightClickAction { get; init; } = PillClickAction.Next;

    /// <summary>Global hotkey (Win + Alt + M) that toggles the flyout.</summary>
    public bool HotkeyEnabled { get; init; } = true;

    /// <summary>Also show the pill on secondary monitors' taskbars.</summary>
    public bool ShowOnAllTaskbars { get; init; } = true;

    /// <summary>Check GitHub Releases for a newer version at startup (once a day at most).</summary>
    public bool CheckForUpdates { get; init; } = true;

    public DateTimeOffset LastUpdateCheck { get; init; } = DateTimeOffset.MinValue;
}

public static class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly object Gate = new();

    public static string FilePath { get; } = Path.Combine(Log.Directory, "settings.json");

    public static AppSettings Current { get; private set; } = Load();

    /// <summary>Raised (on the caller's thread) after settings change; argument is the previous value.</summary>
    public static event Action<AppSettings, AppSettings>? Changed;

    public static void Update(Func<AppSettings, AppSettings> change)
    {
        AppSettings previous, next;
        lock (Gate)
        {
            previous = Current;
            next = Normalize(change(previous));
            if (next == previous) return;
            Current = next;
            Save(next);
        }

        Changed?.Invoke(previous, next);
    }

    private static AppSettings Normalize(AppSettings s) => s with
    {
        PriorityApp = s.PriorityApp ?? string.Empty,
        IgnoredApps = s.IgnoredApps ?? []
    };

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (loaded is not null) return Normalize(loaded);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Settings file unreadable, using defaults", ex);
        }

        return new AppSettings();
    }

    private static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Log.Directory);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Could not save settings", ex);
        }
    }
}
