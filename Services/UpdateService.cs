using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace MediaPill.Services;

public sealed record UpdateInfo(Version Version, string Tag, string Url);

/// <summary>Checks GitHub Releases for a newer MediaPill version. Sends no user data.</summary>
public static class UpdateService
{
    public const string ReleasesPage = "https://github.com/JorgeB12/MediaPill/releases";
    private const string LatestApi = "https://api.github.com/repos/JorgeB12/MediaPill/releases/latest";

    public static Version CurrentVersion { get; } =
        typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0);

    /// <summary>Returns the latest release if it is newer than the running build, otherwise null.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MediaPill", CurrentVersion.ToString(3)));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var stream = await http.GetStreamAsync(LatestApi, ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
            string url = root.TryGetProperty("html_url", out var u) ? u.GetString() ?? ReleasesPage : ReleasesPage;

            var latest = ParseVersion(tag);
            if (latest is null) return null;

            return IsNewer(latest, CurrentVersion) ? new UpdateInfo(latest, tag, url) : null;
        }
        catch (Exception ex)
        {
            Log.Warn("Update check failed", ex);
            return null;
        }
    }

    /// <summary>Parses tags like "v1.2.0" or "1.2"; returns null for anything else.</summary>
    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var clean = tag.Trim().TrimStart('v', 'V');
        int dash = clean.IndexOf('-');
        if (dash >= 0) clean = clean[..dash];
        return Version.TryParse(clean, out var v) ? v : null;
    }

    /// <summary>Compares major.minor.build only (the 4th component is not used by tags).</summary>
    public static bool IsNewer(Version candidate, Version current)
    {
        static Version Norm(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
        return Norm(candidate) > Norm(current);
    }

    public static void OpenInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Could not open browser", ex);
        }
    }
}
