namespace MediaPill.Services;

/// <summary>
/// Single source of truth for media apps MediaPill knows about: how to match their
/// GSMTC AppUserModelId, how to show their name and which process owns their window.
/// </summary>
public static class KnownApps
{
    /// <param name="ExtraAudioProcesses">Helper processes that also render the app's audio (volume control).</param>
    public sealed record KnownApp(
        string Key,
        string DisplayName,
        string[] MatchTokens,
        string? ProcessName,
        string[]? ExtraAudioProcesses = null);

    public const string AppleMusicKey = "applemusic";

    // Order matters: first match wins (e.g. "YouTubeMusic" must not be swallowed by a generic browser token).
    public static IReadOnlyList<KnownApp> All { get; } = new KnownApp[]
    {
        new(AppleMusicKey, "Apple Music", new[] { "AppleInc.AppleMusic", "AppleMusic" }, "AppleMusic",
            ExtraAudioProcesses: new[] { "AMPLibraryAgent" }),
        new("spotify", "Spotify", new[] { "Spotify" }, "Spotify"),
        new("youtubemusic", "YouTube Music", new[] { "YouTubeMusic" }, null),
        new("tidal", "TIDAL", new[] { "tidal" }, "TIDAL"),
        new("edge", "Edge", new[] { "msedge" }, "msedge"),
        new("chrome", "Chrome", new[] { "chrome" }, "chrome"),
        new("firefox", "Firefox", new[] { "firefox" }, "firefox"),
        new("brave", "Brave", new[] { "brave" }, "brave"),
        new("opera", "Opera", new[] { "opera" }, "opera"),
        new("vlc", "VLC", new[] { "vlc" }, "vlc"),
        new("mediaplayer", "Media Player", new[] { "ZuneMusic" }, null),
    };

    public static KnownApp? Match(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return null;

        foreach (var app in All)
        {
            foreach (var token in app.MatchTokens)
            {
                if (appId.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    return app;
                }
            }
        }

        return null;
    }

    public static bool IsAppleMusic(string? appId) => Match(appId)?.Key == AppleMusicKey;

    public static string FilterKey(string appId) => Match(appId)?.Key ?? appId;

    public static bool IsAllowed(string appId, bool musicOnly, string[] ignoredApps)
    {
        if (!musicOnly && ignoredApps.Length == 0) return true;
        var known = Match(appId);
        if (musicOnly && known?.Key is not (AppleMusicKey or "spotify" or "youtubemusic" or "tidal"))
            return false;
        return !ignoredApps.Contains(known?.Key ?? appId, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>True if <paramref name="appId"/> belongs to the app identified by <paramref name="key"/>.</summary>
    public static bool Is(string? appId, string? key) =>
        !string.IsNullOrEmpty(key) &&
        string.Equals(Match(appId)?.Key, key, StringComparison.OrdinalIgnoreCase);

    public static string GetDisplayName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return "System Audio";

        var known = Match(appId);
        if (known is not null) return known.DisplayName;

        string clean = StripPackageSuffix(appId);
        int underscore = clean.IndexOf('_');
        if (underscore > 0) clean = clean[..underscore];

        int lastDot = clean.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < clean.Length - 1)
        {
            clean = clean[(lastDot + 1)..];
        }

        return string.IsNullOrWhiteSpace(clean) ? "System Audio" : clean;
    }

    public static IEnumerable<string> GetCandidateProcessNames(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) yield break;

        var known = Match(appId);
        if (known?.ProcessName is not null)
        {
            yield return known.ProcessName;
            yield break;
        }

        string stripped = StripPackageSuffix(appId);
        if (!string.IsNullOrWhiteSpace(stripped))
        {
            yield return stripped;
        }
    }

    /// <summary>Processes whose Core Audio sessions belong to the app (window process + audio helpers).</summary>
    public static IEnumerable<string> GetAudioProcessNames(string? appId)
    {
        foreach (var name in GetCandidateProcessNames(appId))
        {
            yield return name;
        }

        var extra = Match(appId)?.ExtraAudioProcesses;
        if (extra is null) yield break;
        foreach (var name in extra)
        {
            yield return name;
        }
    }

    /// <summary>Removes the "!App" entry point and a trailing ".exe" from an AppUserModelId.</summary>
    private static string StripPackageSuffix(string appId)
    {
        string clean = appId;
        int bang = clean.IndexOf('!');
        if (bang > 0) clean = clean[..bang];
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean[..^4];
        }
        return clean;
    }
}
