using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace MediaPill.Services;

public sealed record UpdateInfo(
    Version Version,
    string Tag,
    string Url,
    string? AssetName = null,
    string? AssetUrl = null,
    string? ChecksumsUrl = null)
{
    /// <summary>True when the release has the build we need and its checksums, so it can be installed in place.</summary>
    public bool CanInstall => AssetName is not null && AssetUrl is not null && ChecksumsUrl is not null;
}

/// <summary>Checks GitHub Releases for a newer MediaPill version. Sends no user data.</summary>
public static class UpdateService
{
    public const string ReleasesPage = "https://github.com/JorgeB12/MediaPill/releases";
    private const string LatestApi = "https://api.github.com/repos/JorgeB12/MediaPill/releases/latest";
    private const string ChecksumsFile = "SHA256SUMS.txt";
    private const string ExeName = "MediaPill.exe";

    /// <summary>Whether this build bundles the .NET runtime (standalone zip) or needs it installed (portable zip).</summary>
    public static bool IsSelfContained { get; } = string.Equals(
        typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "SelfContained")?.Value,
        "true",
        StringComparison.OrdinalIgnoreCase);

    public static string AssetNameFor(bool selfContained) =>
        selfContained ? "MediaPill-win-x64-standalone.zip" : "MediaPill-win-x64-portable.zip";

    public static Version CurrentVersion { get; } =
        typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0);

    /// <summary>Returns the latest release if it is newer than the running build, otherwise null.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = CreateClient(TimeSpan.FromSeconds(10));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var stream = await http.GetStreamAsync(LatestApi, ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
            string url = root.TryGetProperty("html_url", out var u) ? u.GetString() ?? ReleasesPage : ReleasesPage;

            var latest = ParseVersion(tag);
            if (latest is null) return null;
            if (!IsNewer(latest, CurrentVersion)) return null;

            string assetName = AssetNameFor(IsSelfContained);
            string? assetUrl = null, checksumsUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string? name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    string? download = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                    if (name == assetName) assetUrl = download;
                    else if (name == ChecksumsFile) checksumsUrl = download;
                }
            }

            return new UpdateInfo(latest, tag, url, assetName, assetUrl, checksumsUrl);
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

    /// <summary>Finds a file's hash in a "sha256  filename" list (as written by the release workflow).</summary>
    public static string? FindChecksum(string checksums, string fileName)
    {
        foreach (var raw in checksums.Split('\n'))
        {
            var parts = raw.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*') == fileName && parts[0].Length == 64)
            {
                return parts[0].ToLowerInvariant();
            }
        }
        return null;
    }

    /// <summary>
    /// Downloads the release zip for this flavor, checks it against the release's SHA256SUMS.txt and
    /// swaps the running executable for the new one (a running .exe can be renamed, not overwritten).
    /// Returns the path to start. Throws if anything doesn't check out; the old exe is put back.
    /// </summary>
    public static async Task<string> InstallAsync(UpdateInfo info, string? targetExe = null, CancellationToken ct = default)
    {
        if (!info.CanInstall) throw new InvalidOperationException("The release has no installable build for this flavor");

        string exe = targetExe ?? Environment.ProcessPath ?? throw new InvalidOperationException("Unknown executable path");
        string work = Path.Combine(Path.GetTempPath(), "MediaPill-update", info.Version.ToString(3));
        if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        Directory.CreateDirectory(work);

        using var http = CreateClient(TimeSpan.FromMinutes(5));

        string zipPath = Path.Combine(work, info.AssetName!);
        await using (var download = await http.GetStreamAsync(info.AssetUrl!, ct).ConfigureAwait(false))
        await using (var file = File.Create(zipPath))
        {
            await download.CopyToAsync(file, ct).ConfigureAwait(false);
        }

        string checksums = await http.GetStringAsync(info.ChecksumsUrl!, ct).ConfigureAwait(false);
        string expected = FindChecksum(checksums, info.AssetName!)
            ?? throw new InvalidDataException($"{info.AssetName} is not listed in {ChecksumsFile}");

        string actual;
        await using (var zip = File.OpenRead(zipPath))
        {
            actual = Convert.ToHexString(await SHA256.HashDataAsync(zip, ct).ConfigureAwait(false)).ToLowerInvariant();
        }
        if (actual != expected) throw new InvalidDataException($"Checksum mismatch for {info.AssetName}");

        // Take only the executable out of the archive
        string newExe = Path.Combine(work, ExeName);
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            var entry = archive.GetEntry(ExeName) ?? throw new InvalidDataException($"{ExeName} not found in the update");
            entry.ExtractToFile(newExe, overwrite: true);
        }

        string old = exe + ".old";
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);
        try
        {
            File.Copy(newExe, exe);
        }
        catch
        {
            File.Move(old, exe);
            throw;
        }

        return exe;
    }

    /// <summary>Deletes what an update left behind (the previous exe and the download folder).</summary>
    public static async Task CleanupAfterUpdateAsync()
    {
        string? exe = Environment.ProcessPath;
        if (exe is null) return;

        // The previous copy may still be exiting for a moment
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (File.Exists(exe + ".old")) File.Delete(exe + ".old");
                string work = Path.Combine(Path.GetTempPath(), "MediaPill-update");
                if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
                return;
            }
            catch (Exception) when (attempt < 9)
            {
                await Task.Delay(1000).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Warn("Could not clean up after the update", ex);
            }
        }
    }

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MediaPill", CurrentVersion.ToString(3)));
        return http;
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
