using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using MediaPill.Helpers;
using MediaPill.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace MediaPill.Services;

public sealed class MediaService : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _activeSession;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private System.Threading.Timer? _pollTimer;

    private string? _pinnedAppId;
    private string? _attachedSessionAppId;
    private string _cachedTrackKey = string.Empty;
    private byte[]? _cachedThumbnail;
    private string _thumbnailRetryKey = string.Empty;
    private int _thumbnailRetryCount;
    private volatile bool _invalidateThumbnailCache;
    private volatile bool _refreshPending;
    private bool _disposed;

    public MediaState CurrentState { get; private set; } = MediaState.Empty;

    public event Action<MediaState>? MediaChanged;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnSessionsListChanged;
            _manager.SessionsChanged += OnSessionsListChanged;
            await RefreshAsync();

            _pollTimer = new System.Threading.Timer(
                _ => _ = RefreshAsync(),
                null,
                Timeout.Infinite,
                Timeout.Infinite);
        }
        catch
        {
            // Evitar cualquier fallo si GSMTC no está disponible momentáneamente
        }
    }

    /// <summary>
    /// Activa el sondeo ligero cada 1000 ms solo mientras la tarjeta desplegable está abierta;
    /// cuando se cierra se detiene por completo (0% CPU en reposo; eventos GSMTC mantienen título/estado al día).
    /// </summary>
    public void SetActivePolling(bool enabled)
    {
        if (_disposed) return;

        try
        {
            if (enabled)
            {
                _pollTimer?.Change(TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(1000));
                _ = RefreshAsync();
            }
            else
            {
                _pollTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
        catch { }
    }

    private void OnSessionsListChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args)
    {
        _ = RefreshAsync();
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        _invalidateThumbnailCache = true;
        _ = RefreshAsync();
    }

    private void OnActiveSessionEvent(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        _ = RefreshAsync();
    }

    private void AttachToSession(GlobalSystemMediaTransportControlsSession? target)
    {
        string? targetAppId = null;
        try
        {
            targetAppId = target?.SourceAppUserModelId;
        }
        catch { }

        if (_activeSession is not null &&
            target is not null &&
            string.Equals(_attachedSessionAppId, targetAppId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            if (_activeSession is not null)
            {
                _activeSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _activeSession.PlaybackInfoChanged -= OnActiveSessionEvent;
                _activeSession.TimelinePropertiesChanged -= OnActiveSessionEvent;
            }
        }
        catch { }

        _activeSession = target;
        _attachedSessionAppId = targetAppId;

        try
        {
            if (_activeSession is not null)
            {
                _activeSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _activeSession.PlaybackInfoChanged += OnActiveSessionEvent;
                _activeSession.TimelinePropertiesChanged += OnActiveSessionEvent;
            }
        }
        catch
        {
            _activeSession = null;
            _attachedSessionAppId = null;
        }
    }

    private IReadOnlyList<GlobalSystemMediaTransportControlsSession> GetSessionsSafe()
    {
        try
        {
            var list = _manager?.GetSessions();
            if (list is null || list.Count == 0)
            {
                return Array.Empty<GlobalSystemMediaTransportControlsSession>();
            }
            return list.ToList();
        }
        catch
        {
            return Array.Empty<GlobalSystemMediaTransportControlsSession>();
        }
    }

    private (GlobalSystemMediaTransportControlsSession? Session, int Index, int Count) ResolveTargetSession()
    {
        var sessions = GetSessionsSafe();
        if (sessions.Count == 0)
        {
            _pinnedAppId = null;
            return (null, 0, 0);
        }

        // 1. Si el usuario seleccionó manualmente una sesión y sigue activa, respetarla
        if (!string.IsNullOrEmpty(_pinnedAppId))
        {
            int pinnedIdx = FindIndexByAppId(sessions, _pinnedAppId);
            if (pinnedIdx >= 0)
            {
                return (sessions[pinnedIdx], pinnedIdx, sessions.Count);
            }
            _pinnedAppId = null;
        }

        // 2. Prioridad a Apple Music cuando está reproduciendo (evita secuestros por pestañas de navegador)
        for (int i = 0; i < sessions.Count; i++)
        {
            if (IsAppleMusic(sessions[i].SourceAppUserModelId) && IsSessionPlaying(sessions[i]))
            {
                return (sessions[i], i, sessions.Count);
            }
        }

        // 3. Si alguna otra sesión está reproduciendo actualmente, preferirla
        var current = SafeGetCurrentSession();
        if (current is not null && IsSessionPlaying(current))
        {
            int idx = FindIndexByAppId(sessions, current.SourceAppUserModelId);
            if (idx >= 0) return (sessions[idx], idx, sessions.Count);
        }

        for (int i = 0; i < sessions.Count; i++)
        {
            if (IsSessionPlaying(sessions[i]))
            {
                return (sessions[i], i, sessions.Count);
            }
        }

        // 4. Fallback a la sesión actual de Windows o la primera disponible
        if (current is not null)
        {
            int idx = FindIndexByAppId(sessions, current.SourceAppUserModelId);
            if (idx >= 0) return (sessions[idx], idx, sessions.Count);
        }

        return (sessions[0], 0, sessions.Count);
    }

    private GlobalSystemMediaTransportControlsSession? SafeGetCurrentSession()
    {
        try
        {
            return _manager?.GetCurrentSession();
        }
        catch
        {
            return null;
        }
    }

    private static int FindIndexByAppId(
        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions,
        string appId)
    {
        for (int i = 0; i < sessions.Count; i++)
        {
            try
            {
                if (string.Equals(sessions[i].SourceAppUserModelId, appId, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            catch { }
        }
        return -1;
    }

    private static bool IsSessionPlaying(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.GetPlaybackInfo()?.PlaybackStatus ==
                   GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsAppleMusic(string? appId) =>
        !string.IsNullOrEmpty(appId) &&
        (appId.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase) ||
         appId.Contains("AppleInc.AppleMusic", StringComparison.OrdinalIgnoreCase));

    public static string GetFriendlyAppName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return "System Audio";

        if (IsAppleMusic(appId)) return "Apple Music";
        if (appId.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (appId.Contains("msedge", StringComparison.OrdinalIgnoreCase)) return "Edge";
        if (appId.Contains("chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
        if (appId.Contains("firefox", StringComparison.OrdinalIgnoreCase)) return "Firefox";
        if (appId.Contains("brave", StringComparison.OrdinalIgnoreCase)) return "Brave";
        if (appId.Contains("opera", StringComparison.OrdinalIgnoreCase)) return "Opera";
        if (appId.Contains("vlc", StringComparison.OrdinalIgnoreCase)) return "VLC";
        if (appId.Contains("tidal", StringComparison.OrdinalIgnoreCase)) return "TIDAL";
        if (appId.Contains("YouTubeMusic", StringComparison.OrdinalIgnoreCase)) return "YouTube Music";
        if (appId.Contains("ZuneMusic", StringComparison.OrdinalIgnoreCase)) return "Media Player";

        string clean = appId;
        int bang = clean.IndexOf('!');
        if (bang > 0) clean = clean[..bang];
        int underscore = clean.IndexOf('_');
        if (underscore > 0) clean = clean[..underscore];
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean[..^4];
        }
        int lastDot = clean.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < clean.Length - 1)
        {
            clean = clean[(lastDot + 1)..];
        }

        return string.IsNullOrWhiteSpace(clean) ? "System Audio" : clean;
    }

    public async Task SelectNextSessionAsync() => await CycleSessionAsync(+1);

    public async Task SelectPreviousSessionAsync() => await CycleSessionAsync(-1);

    private async Task CycleSessionAsync(int delta)
    {
        var sessions = GetSessionsSafe();
        if (sessions.Count <= 1) return;

        int currentIdx = CurrentState.SessionIndex;
        int nextIdx = (currentIdx + delta + sessions.Count) % sessions.Count;
        try
        {
            _pinnedAppId = sessions[nextIdx].SourceAppUserModelId;
        }
        catch
        {
            return;
        }

        await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_disposed) return;

        // Nunca descartar eventos GSMTC que lleguen mientras otro refresco está en curso
        if (!await _refreshLock.WaitAsync(0))
        {
            _refreshPending = true;
            return;
        }

        try
        {
            do
            {
                _refreshPending = false;

                var (session, index, count) = ResolveTargetSession();
                if (session is null)
                {
                    AttachToSession(null);
                    _cachedTrackKey = string.Empty;
                    _cachedThumbnail = null;
                    PublishIfChanged(MediaState.Empty);
                }
                else
                {
                    bool isNewSession = !string.Equals(
                        _attachedSessionAppId,
                        SafeGetAppId(session),
                        StringComparison.OrdinalIgnoreCase);

                    AttachToSession(session);
                    var state = await ReadSessionStateAsync(session, index, count);
                    PublishIfChanged(state);

                    // Apple Music a veces publica título/artista unos ms antes de terminar de cargar la carátula
                    string currentKey = $"{state.SourceAppId}\x1f{state.Title}\x1f{state.Artist}\x1f{state.Album}";
                    if (state.ThumbnailBytes is not null)
                    {
                        _thumbnailRetryKey = currentKey;
                        _thumbnailRetryCount = 0;
                    }
                    else if (isNewSession && string.IsNullOrWhiteSpace(state.Title))
                    {
                        ScheduleOneShotRefresh(500);
                    }
                    else
                    {
                        if (_thumbnailRetryKey != currentKey)
                        {
                            _thumbnailRetryKey = currentKey;
                            _thumbnailRetryCount = 0;
                        }

                        if (_thumbnailRetryCount < 3)
                        {
                            _thumbnailRetryCount++;
                            ScheduleOneShotRefresh(_thumbnailRetryCount * 600, invalidateThumbCache: true);
                        }
                    }
                }
            } while (_refreshPending && !_disposed);
        }
        catch
        {
            // Las sesiones GSMTC pueden cerrarse a mitad de lectura
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private void ScheduleOneShotRefresh(int delayMs, bool invalidateThumbCache = false)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(delayMs);
            if (!_disposed)
            {
                if (invalidateThumbCache)
                {
                    _invalidateThumbnailCache = true;
                }
                await RefreshAsync();
            }
        });
    }

    private static string SafeGetAppId(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.SourceAppUserModelId ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private async Task<MediaState> ReadSessionStateAsync(
        GlobalSystemMediaTransportControlsSession session,
        int sessionIndex,
        int sessionCount)
    {
        var now = DateTimeOffset.UtcNow;

        string sourceAppId = string.Empty;
        try
        {
            sourceAppId = session.SourceAppUserModelId ?? string.Empty;
        }
        catch { }

        string sourceDisplayName = GetFriendlyAppName(sourceAppId);

        string title = string.Empty;
        string artist = string.Empty;
        string album = string.Empty;
        IRandomAccessStreamReference? thumbRef = null;

        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (props is not null)
            {
                title = props.Title ?? string.Empty;
                artist = props.Artist ?? string.Empty;
                album = props.AlbumTitle ?? string.Empty;
                thumbRef = props.Thumbnail;
            }
        }
        catch { }

        var trackKey = $"{sourceAppId}\x1f{title}\x1f{artist}\x1f{album}";
        bool trackKeyChanged = trackKey != _cachedTrackKey;
        bool mustReloadThumb = _invalidateThumbnailCache || trackKeyChanged || _cachedThumbnail is null;
        _invalidateThumbnailCache = false;

        byte[]? thumbBytes;
        if (!mustReloadThumb)
        {
            thumbBytes = _cachedThumbnail;
        }
        else
        {
            var previousThumb = _cachedThumbnail;
            var fetched = await ReadThumbnailBytesAsync(thumbRef);

            bool sameBytesAsPrevious =
                fetched is not null &&
                previousThumb is not null &&
                fetched.AsSpan().SequenceEqual(previousThumb);

            // Reutilizar referencia si los bytes son idénticos para evitar re-decodificar BitmapImage
            thumbBytes = sameBytesAsPrevious ? previousThumb : fetched;
            _cachedTrackKey = trackKey;
            _cachedThumbnail = thumbBytes;

            // Si cambió la canción pero Apple Music devolvió todavía la carátula de la canción anterior,
            // programar un único refresco diferido invalidando caché para recoger la carátula real
            if (trackKeyChanged && sameBytesAsPrevious)
            {
                ScheduleOneShotRefresh(700, invalidateThumbCache: true);
            }
        }

        bool isPlaying = false;
        bool canSeek = false;
        try
        {
            var playbackInfo = session.GetPlaybackInfo();
            if (playbackInfo is not null)
            {
                isPlaying = playbackInfo.PlaybackStatus ==
                            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                bool controlsAllowSeek = playbackInfo.Controls?.IsPlaybackPositionEnabled ?? false;
                canSeek = controlsAllowSeek && !IsAppleMusic(sourceAppId);
            }
        }
        catch { }

        double rawPositionMs = 0;
        double positionMs = 0;
        double durationMs = 0;
        DateTimeOffset timelineUpdated = DateTimeOffset.MinValue;

        try
        {
            var timeline = session.GetTimelineProperties();
            if (timeline is not null)
            {
                var start = timeline.StartTime;
                var end = timeline.EndTime;
                var pos = timeline.Position;
                timelineUpdated = timeline.LastUpdatedTime;

                if (end > start)
                {
                    durationMs = (end - start).TotalMilliseconds;
                }

                if (pos > start)
                {
                    rawPositionMs = (pos - start).TotalMilliseconds;
                    positionMs = rawPositionMs;
                }

                if (isPlaying && timelineUpdated > DateTimeOffset.UnixEpoch)
                {
                    var elapsedMs = (now - timelineUpdated).TotalMilliseconds;
                    if (elapsedMs > 0 && (durationMs <= 0 || elapsedMs <= durationMs))
                    {
                        positionMs += elapsedMs;
                    }
                }

                if (durationMs > 0 && positionMs > durationMs)
                {
                    positionMs = durationMs;
                }
            }
        }
        catch
        {
            rawPositionMs = 0;
            positionMs = 0;
            durationMs = 0;
            timelineUpdated = DateTimeOffset.MinValue;
        }

        return new MediaState(
            HasSession: true,
            SourceAppId: sourceAppId,
            SourceDisplayName: sourceDisplayName,
            Title: title,
            Artist: artist,
            Album: album,
            ThumbnailBytes: thumbBytes,
            IsPlaying: isPlaying,
            CanSeek: canSeek,
            RawPositionMs: Math.Max(0, rawPositionMs),
            PositionMs: Math.Max(0, positionMs),
            DurationMs: Math.Max(0, durationMs),
            TimelineLastUpdated: timelineUpdated,
            LastUpdated: now,
            SessionIndex: sessionIndex,
            SessionCount: sessionCount);
    }

    private static async Task<byte[]?> ReadThumbnailBytesAsync(IRandomAccessStreamReference? thumbRef)
    {
        if (thumbRef is null) return null;

        try
        {
            using var stream = await thumbRef.OpenReadAsync();
            var size = stream.Size;
            if (size == 0 || size > 10 * 1024 * 1024)
            {
                return null;
            }

            var buffer = new Windows.Storage.Streams.Buffer((uint)size);
            await stream.ReadAsync(buffer, (uint)size, InputStreamOptions.ReadAhead);
            return buffer.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private void PublishIfChanged(MediaState next)
    {
        var prev = CurrentState;
        bool changed =
            prev.HasSession != next.HasSession ||
            prev.SourceAppId != next.SourceAppId ||
            prev.Title != next.Title ||
            prev.Artist != next.Artist ||
            prev.Album != next.Album ||
            prev.IsPlaying != next.IsPlaying ||
            prev.CanSeek != next.CanSeek ||
            prev.SessionIndex != next.SessionIndex ||
            prev.SessionCount != next.SessionCount ||
            Math.Abs(prev.DurationMs - next.DurationMs) >= 100 ||
            Math.Abs(prev.PositionMs - next.PositionMs) >= 500 ||
            !ReferenceEquals(prev.ThumbnailBytes, next.ThumbnailBytes);

        CurrentState = next;
        if (changed)
        {
            MediaChanged?.Invoke(next);
        }
    }

    private GlobalSystemMediaTransportControlsSession? GetCommandSession()
    {
        var (resolved, _, _) = ResolveTargetSession();
        return resolved ?? _activeSession ?? SafeGetCurrentSession();
    }

    public async Task PlayPauseAsync()
    {
        try
        {
            var session = GetCommandSession();
            if (session is not null)
            {
                await session.TryTogglePlayPauseAsync();
                await Task.Delay(120);
                await RefreshAsync();
            }
        }
        catch { }
    }

    public async Task NextAsync()
    {
        try
        {
            var session = GetCommandSession();
            if (session is not null)
            {
                await session.TrySkipNextAsync();
                await Task.Delay(120);
                await RefreshAsync();
            }
        }
        catch { }
    }

    public async Task PreviousAsync()
    {
        try
        {
            var session = GetCommandSession();
            bool ok = false;
            if (session is not null)
            {
                ok = await session.TrySkipPreviousAsync();
            }

            if (!ok)
            {
                var fallback = SafeGetCurrentSession();
                if (fallback is not null && !ReferenceEquals(fallback, session))
                {
                    ok = await fallback.TrySkipPreviousAsync();
                }
            }

            // Respaldo con tecla multimedia nativa cuando Apple Music reporta IsPreviousEnabled = False
            if (!ok)
            {
                NativeMethods.SendMediaKey(NativeMethods.VkMediaPrevTrack);
            }

            await Task.Delay(120);
            await RefreshAsync();
        }
        catch { }
    }

    public async Task SeekAsync(double positionMs)
    {
        if (!CurrentState.CanSeek) return;

        try
        {
            var session = GetCommandSession();
            if (session is null) return;

            var startTicks = session.GetTimelineProperties()?.StartTime.Ticks ?? 0;
            var targetTicks = startTicks + TimeSpan.FromMilliseconds(Math.Max(0, positionMs)).Ticks;
            await session.TryChangePlaybackPositionAsync(targetTicks);
            await Task.Delay(100);
            await RefreshAsync();
        }
        catch { }
    }

    public void FocusSourceApp()
    {
        string appId = CurrentState.SourceAppId;
        if (string.IsNullOrWhiteSpace(appId)) return;

        try
        {
            var candidateNames = GetCandidateProcessNames(appId);
            foreach (var procName in candidateNames)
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

            // Fallback para apps MSIX / Store (p. ej. Apple Music minimizada en bandeja)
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
        catch { }
    }

    private static IEnumerable<string> GetCandidateProcessNames(string appId)
    {
        if (IsAppleMusic(appId))
        {
            yield return "AppleMusic";
            yield break;
        }

        if (appId.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
        {
            yield return "Spotify";
            yield break;
        }

        if (appId.Contains("msedge", StringComparison.OrdinalIgnoreCase))
        {
            yield return "msedge";
            yield break;
        }

        if (appId.Contains("chrome", StringComparison.OrdinalIgnoreCase))
        {
            yield return "chrome";
            yield break;
        }

        if (appId.Contains("firefox", StringComparison.OrdinalIgnoreCase))
        {
            yield return "firefox";
            yield break;
        }

        if (appId.Contains("brave", StringComparison.OrdinalIgnoreCase))
        {
            yield return "brave";
            yield break;
        }

        if (appId.Contains("opera", StringComparison.OrdinalIgnoreCase))
        {
            yield return "opera";
            yield break;
        }

        if (appId.Contains("vlc", StringComparison.OrdinalIgnoreCase))
        {
            yield return "vlc";
            yield break;
        }

        string stripped = appId;
        int bang = stripped.IndexOf('!');
        if (bang > 0) stripped = stripped[..bang];
        if (stripped.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            stripped = stripped[..^4];
        }
        if (!string.IsNullOrWhiteSpace(stripped))
        {
            yield return stripped;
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pollTimer?.Dispose();
        _pollTimer = null;

        AttachToSession(null);

        try
        {
            if (_manager is not null)
            {
                _manager.CurrentSessionChanged -= OnSessionsListChanged;
                _manager.SessionsChanged -= OnSessionsListChanged;
            }
        }
        catch { }

        _refreshLock.Dispose();
    }
}
