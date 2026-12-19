using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using MediaPill.Helpers;
using MediaPill.Models;
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace MediaPill.Services;

public sealed class MediaService : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _activeSession;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private string? _pinnedAppId;
    private string? _attachedSessionAppId;
    private string _cachedTrackKey = string.Empty;
    private byte[]? _cachedThumbnail;
    private string _thumbnailRetryKey = string.Empty;
    private int _thumbnailRetryCount;
    private volatile bool _invalidateThumbnailCache;
    private volatile bool _refreshPending;
    private volatile bool _sessionsChanged;
    private bool _disposed;

    public MediaState CurrentState { get; private set; } = MediaState.Empty;
    internal GlobalSystemMediaTransportControlsSession? ActiveSession =>
        _activeSession is { } session && IsAllowed(session) ? session : null;

    /// <summary>
    /// KnownApps key of the app that wins over other playing sessions (Apple Music by default).
    /// Null or empty disables the priority rule.
    /// </summary>
    public string? PriorityAppKey { get; set; } = KnownApps.AppleMusicKey;

    public event Action<MediaState>? MediaChanged;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnSessionsListChanged;
            _manager.SessionsChanged += OnSessionsListChanged;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            // GSMTC can be momentarily unavailable (e.g. right after logon): try again shortly
            Log.Error("Could not initialize GSMTC session manager", ex);
            _ = RetryStartAsync();
        }
    }

    private async Task RetryStartAsync()
    {
        foreach (var delay in new[] { 5, 15, 45 })
        {
            await Task.Delay(TimeSpan.FromSeconds(delay));
            if (_disposed || _manager is not null) return;
            await ReconnectAsync();
        }
    }

    /// <summary>
    /// Gets a fresh session manager and re-reads everything. Used after sleep, unlock or a remote
    /// desktop reconnect, when the old manager's events can go quiet and the pill would show stale info.
    /// </summary>
    public async Task ReconnectAsync()
    {
        if (_disposed) return;

        await _refreshLock.WaitAsync();
        try
        {
            var fresh = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();

            if (_manager is not null)
            {
                _manager.CurrentSessionChanged -= OnSessionsListChanged;
                _manager.SessionsChanged -= OnSessionsListChanged;
            }

            // Drop the old session's handlers; the refresh below attaches to the current one again
            AttachToSession(null);

            _manager = fresh;
            _manager.CurrentSessionChanged += OnSessionsListChanged;
            _manager.SessionsChanged += OnSessionsListChanged;

            Log.Info("Media sessions reconnected");
        }
        catch (Exception ex)
        {
            Log.Warn("Could not reconnect to media sessions", ex);
        }
        finally
        {
            _refreshLock.Release();
        }

        await RefreshAsync();
    }

    private void OnSessionsListChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args)
    {
        // A replaced session can have the same application ID but different event subscriptions.
        _sessionsChanged = true;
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
            !_sessionsChanged && string.Equals(_attachedSessionAppId, targetAppId, StringComparison.OrdinalIgnoreCase))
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

        _sessionsChanged = false;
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

    public bool IsPinned => _pinnedAppId is not null;

    public Task UseAutomaticSelectionAsync()
    {
        _pinnedAppId = null;
        return RefreshAsync();
    }

    public IEnumerable<string> GetSourceKeys() =>
        GetSessionsSafe(includeIgnored: true).Select(s => KnownApps.FilterKey(SafeGetAppId(s)));

    private static bool IsAllowed(GlobalSystemMediaTransportControlsSession session)
    {
        var settings = SettingsService.Current;
        return KnownApps.IsAllowed(SafeGetAppId(session), settings.MusicOnly, settings.IgnoredApps);
    }

    private IReadOnlyList<GlobalSystemMediaTransportControlsSession> GetSessionsSafe(bool includeIgnored = false)
    {
        try
        {
            var list = _manager?.GetSessions();
            if (list is null || list.Count == 0)
            {
                return Array.Empty<GlobalSystemMediaTransportControlsSession>();
            }
            return includeIgnored ? list.ToList() : list.Where(IsAllowed).ToList();
        }
        catch
        {
            return Array.Empty<GlobalSystemMediaTransportControlsSession>();
        }
    }

    private (GlobalSystemMediaTransportControlsSession? Session, int Index, int Count) ResolveTargetSession()
    {
        var sessions = GetSessionsSafe();
        var infos = new SessionInfo[sessions.Count];
        for (int i = 0; i < sessions.Count; i++)
        {
            infos[i] = new SessionInfo(SafeGetAppId(sessions[i]), IsSessionPlaying(sessions[i]));
        }

        var current = SafeGetCurrentSession();
        var selection = SessionSelector.Select(
            infos,
            _pinnedAppId,
            current is null ? null : SafeGetAppId(current),
            PriorityAppKey);

        _pinnedAppId = selection.PinnedAppId;
        return selection.Index < 0
            ? (null, 0, 0)
            : (sessions[selection.Index], selection.Index, sessions.Count);
    }

    private GlobalSystemMediaTransportControlsSession? SafeGetCurrentSession()
    {
        try
        {
            var session = _manager?.GetCurrentSession();
            return session is not null && IsAllowed(session) ? session : null;
        }
        catch
        {
            return null;
        }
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


    public async Task SelectNextSessionAsync() => await CycleSessionAsync(+1);

    public async Task SelectPreviousSessionAsync() => await CycleSessionAsync(-1);

    private async Task CycleSessionAsync(int delta)
    {
        var sessions = GetSessionsSafe();
        if (sessions.Count <= 1) return;

        int nextIdx = SessionSelector.Cycle(CurrentState.SessionIndex, delta, sessions.Count);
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

        // Mark before taking the gate so an event racing the last iteration cannot be lost.
        _refreshPending = true;
        while (_refreshPending && !_disposed && await _refreshLock.WaitAsync(0))
        {
            try
            {
                if (_refreshPending) await RefreshCoreAsync();
            }
            finally
            {
                _refreshLock.Release();
            }
        }
    }

    private async Task RefreshCoreAsync()
    {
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
        catch (Exception ex)
        {
            // GSMTC sessions can close mid-read; expected, so debug-only
            Log.Debug("Refresh aborted", ex);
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

        string sourceDisplayName = KnownApps.GetDisplayName(sourceAppId);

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
                if (string.IsNullOrWhiteSpace(artist))
                {
                    // Some players (e.g. Spotify on certain tracks) only fill AlbumArtist
                    artist = props.AlbumArtist ?? string.Empty;
                }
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
        bool canShuffle = false;
        bool isShuffleActive = false;
        bool canRepeat = false;
        var repeat = RepeatMode.None;
        try
        {
            var playbackInfo = session.GetPlaybackInfo();
            if (playbackInfo is not null)
            {
                isPlaying = playbackInfo.PlaybackStatus ==
                            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                var controls = playbackInfo.Controls;
                bool controlsAllowSeek = controls?.IsPlaybackPositionEnabled ?? false;
                canSeek = controlsAllowSeek && !KnownApps.IsAppleMusic(sourceAppId);

                // Only offer shuffle/repeat when the app both allows changing them and reports their state
                canShuffle = (controls?.IsShuffleEnabled ?? false) && playbackInfo.IsShuffleActive.HasValue;
                isShuffleActive = playbackInfo.IsShuffleActive ?? false;
                canRepeat = (controls?.IsRepeatEnabled ?? false) && playbackInfo.AutoRepeatMode.HasValue;
                repeat = playbackInfo.AutoRepeatMode switch
                {
                    MediaPlaybackAutoRepeatMode.Track => RepeatMode.Track,
                    MediaPlaybackAutoRepeatMode.List => RepeatMode.List,
                    _ => RepeatMode.None
                };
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

                (rawPositionMs, positionMs, durationMs) =
                    TimelineMath.Compute(start, end, pos, timelineUpdated, isPlaying, now);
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
            SessionCount: sessionCount,
            CanShuffle: canShuffle,
            IsShuffleActive: isShuffleActive,
            CanRepeat: canRepeat,
            Repeat: repeat);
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
            prev.CanShuffle != next.CanShuffle ||
            prev.IsShuffleActive != next.IsShuffleActive ||
            prev.CanRepeat != next.CanRepeat ||
            prev.Repeat != next.Repeat ||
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
        return resolved;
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
        catch (Exception ex)
        {
            Log.Warn("PlayPause command failed", ex);
        }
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
        catch (Exception ex)
        {
            Log.Warn("Next command failed", ex);
        }
    }

    public async Task PreviousAsync()
    {
        try
        {
            var session = GetCommandSession();
            if (session is null) return;
            bool ok = await session.TrySkipPreviousAsync();

            if (!ok)
            {
                var fallback = SafeGetCurrentSession();
                if (fallback is not null && !ReferenceEquals(fallback, session))
                {
                    ok = await fallback.TrySkipPreviousAsync();
                }
            }

            // Respaldo con tecla multimedia nativa cuando Apple Music reporta IsPreviousEnabled = False
            var settings = SettingsService.Current;
            bool filtered = settings.MusicOnly || settings.IgnoredApps.Length > 0;
            if (!ok && (!filtered || (SafeGetCurrentSession() is { } current &&
                SafeGetAppId(current) == SafeGetAppId(session))))
            {
                NativeMethods.SendMediaKey(NativeMethods.VkMediaPrevTrack);
            }

            await Task.Delay(120);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("Previous command failed", ex);
        }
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
        catch (Exception ex)
        {
            Log.Warn("Seek command failed", ex);
        }
    }

    public async Task ToggleShuffleAsync()
    {
        if (!CurrentState.CanShuffle) return;

        try
        {
            var session = GetCommandSession();
            if (session is null) return;

            await session.TryChangeShuffleActiveAsync(!CurrentState.IsShuffleActive);
            await Task.Delay(120);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("Shuffle command failed", ex);
        }
    }

    /// <summary>Cycles repeat: off → all → one → off (same order as most players).</summary>
    public async Task CycleRepeatAsync()
    {
        if (!CurrentState.CanRepeat) return;

        var next = CurrentState.Repeat switch
        {
            RepeatMode.None => MediaPlaybackAutoRepeatMode.List,
            RepeatMode.List => MediaPlaybackAutoRepeatMode.Track,
            _ => MediaPlaybackAutoRepeatMode.None
        };

        try
        {
            var session = GetCommandSession();
            if (session is null) return;

            await session.TryChangeAutoRepeatModeAsync(next);
            await Task.Delay(120);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("Repeat command failed", ex);
        }
    }

    public void FocusSourceApp() => WindowFocusService.FocusApp(CurrentState.SourceAppId);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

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
