using System.Windows.Threading;
using MediaPill.Models;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace MediaPill.Services;

/// <summary>One Windows event subscription for all monitors. All state belongs to the UI thread.</summary>
internal sealed class AudioOutputs(MediaService media) : IDisposable
{
    private const string FormFactor = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e} 0";
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly Dictionary<string, DeviceInformation> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly HeadphonePolicy _policy = new();
    private DeviceWatcher? _watcher;
    private sealed record Pause(string Device, Session Session, MediaState Track, long At);
    private Pause? _pending;
    private bool _pauseInFlight;
    private bool _pickerOpen;
    private string _defaultId = "";
    public bool IsWatching => _watcher is not null;
    public bool Enumerating { get; private set; }
    public event Action? DevicesChanged;

    public IEnumerable<(string Id, string Name, bool Selected)> Devices =>
        _devices.Values.Where(d => d.IsEnabled).OrderBy(d => d.Name)
            .Select(d => (d.Id, d.Name, string.Equals(d.Id, _defaultId, StringComparison.OrdinalIgnoreCase)));

    public void SetPickerOpen(bool open)
    {
        _pickerOpen = open;
        if (open && _watcher is null) Configure();
        if (!open && !SettingsService.Current.PauseOnDisconnect) Stop();
    }

    public bool Select(string id) => _devices.TryGetValue(id, out var device) && device.IsEnabled &&
        OutputSwitch.TrySelect(id);

    public void Configure()
    {
        Stop();
        if (!SettingsService.Current.PauseOnDisconnect && !_pickerOpen) return;
        try
        {
            _watcher = DeviceInformation.CreateWatcher(MediaDevice.GetAudioRenderSelector(), [FormFactor]);
            _watcher.Added += Added;
            _watcher.Updated += Updated;
            _watcher.Removed += Removed;
            _watcher.EnumerationCompleted += Enumerated;
            MediaDevice.DefaultAudioRenderDeviceChanged += DefaultChanged;
            media.MediaChanged += MediaChanged;
            ReadDefault();
            Enumerating = true;
            _watcher.Start();
        }
        catch (Exception ex)
        {
            Stop();
            Log.Warn("Audio notifications unavailable", ex);
        }
    }

    private void Enumerated(DeviceWatcher sender, object args) => _ui.BeginInvoke(() =>
    {
        if (sender != _watcher) return;
        Enumerating = false;
        if (_pickerOpen) DevicesChanged?.Invoke();
    });

    private void Added(DeviceWatcher sender, DeviceInformation device) => _ui.BeginInvoke(() =>
    {
        if (sender != _watcher) return;
        _devices[device.Id] = device;
        if (_pickerOpen && !Enumerating) DevicesChanged?.Invoke();
        TryResume();
    });

    private void Updated(DeviceWatcher sender, DeviceInformationUpdate update) => _ui.BeginInvoke(() =>
    {
        if (sender != _watcher || !_devices.TryGetValue(update.Id, out var device)) return;
        bool enabled = device.IsEnabled;
        device.Update(update);
        if (_pickerOpen) DevicesChanged?.Invoke();
        if (enabled && !device.IsEnabled) Disconnected(device);
        else if (!enabled && device.IsEnabled) TryResume();
    });

    private void Removed(DeviceWatcher sender, DeviceInformationUpdate update) => _ui.BeginInvoke(() =>
    {
        if (sender != _watcher || !_devices.Remove(update.Id, out var device)) return;
        if (device.IsEnabled) Disconnected(device);
        if (_pickerOpen) DevicesChanged?.Invoke();
    });

    private void DefaultChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args) =>
        _ui.BeginInvoke(() =>
        {
            if (_watcher is null) return;
            ReadDefault();
            if (_pickerOpen) DevicesChanged?.Invoke();
            TryResume();
        });

    private void ReadDefault()
    {
        try
        {
            _defaultId = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default) ?? "";
            _policy.SetDefault(_defaultId, Environment.TickCount64);
        }
        catch (Exception ex)
        {
            _defaultId = "";
            _policy.SetDefault("", Environment.TickCount64);
            Log.Debug("No default audio output", ex);
        }
    }

    private async void Disconnected(DeviceInformation device)
    {
        var track = media.CurrentState;
        var session = media.ActiveSession;
        if (_pauseInFlight || session is null || !SettingsService.Current.PauseOnDisconnect) return;
        try
        {
            int? factor = device.Properties.TryGetValue(FormFactor, out var value) && value is not null
                ? Convert.ToInt32(value) : null;
            if (session.SourceAppUserModelId != track.SourceAppId ||
                !_policy.ShouldPause(device.Id, HeadphonePolicy.IsHeadphones(factor, device.Name),
                    track.IsPlaying, Environment.TickCount64) || session.GetPlaybackInfo()?.PlaybackStatus != Status.Playing)
                return;

            _pauseInFlight = true;
            var watcher = _watcher;
            var pause = new Pause(device.Id, session, track, Environment.TickCount64);
            if (await session.TryPauseAsync() && watcher == _watcher)
            {
                if (SettingsService.Current.ResumeOnReconnect) _pending = pause;
                await media.RefreshAsync();
                TryResume();
            }
        }
        catch (Exception ex) { Log.Warn("Could not pause on disconnect", ex); }
        finally { _pauseInFlight = false; }
    }

    private static bool SameTrack(MediaState a, MediaState b) =>
        a.HasSession && a.SourceAppId == b.SourceAppId && a.Title == b.Title &&
        a.Artist == b.Artist && a.Album == b.Album;

    private void MediaChanged(MediaState state) => _ui.BeginInvoke(() =>
    {
        if (_pending is not { } pause) return;
        if (state.IsPlaying || !SameTrack(state, pause.Track)) _pending = null;
        else TryResume();
    });

    private async void TryResume()
    {
        if (_pending is not { } pause || !SettingsService.Current.ResumeOnReconnect) return;
        try
        {
            var state = media.CurrentState;
            long elapsed = Environment.TickCount64 - pause.At;
            if (elapsed > 300_000 || !SameTrack(state, pause.Track) || media.ActiveSession != pause.Session)
            {
                _pending = null;
                return;
            }
            if (!_policy.CanResume(pause.Device, _devices.TryGetValue(pause.Device, out var device) && device.IsEnabled,
                !state.IsPlaying, elapsed)) return;
            _pending = null;
            if (pause.Session.GetPlaybackInfo()?.PlaybackStatus == Status.Paused)
            {
                await pause.Session.TryPlayAsync();
                await media.RefreshAsync();
            }
        }
        catch (Exception ex) { Log.Warn("Could not resume on reconnect", ex); }
    }

    private void Stop()
    {
        _pending = null;
        Enumerating = false;
        _devices.Clear();
        if (_watcher is not { } watcher) return;
        _watcher = null;
        media.MediaChanged -= MediaChanged;
        MediaDevice.DefaultAudioRenderDeviceChanged -= DefaultChanged;
        watcher.Added -= Added;
        watcher.Updated -= Updated;
        watcher.Removed -= Removed;
        watcher.EnumerationCompleted -= Enumerated;
        if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
            watcher.Stop();
    }

    public void Dispose() => Stop();
}
