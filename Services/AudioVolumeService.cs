using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MediaPill.Services;

/// <summary>
/// Per-application volume through the Windows Core Audio session API (the same sessions the
/// Volume Mixer shows). A GSMTC media session is matched to audio sessions by process name.
/// </summary>
public static class AudioVolumeService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// Changes the volume of every audio session owned by the app behind <paramref name="appId"/>
    /// by <paramref name="delta"/> (range 0..1). Returns the new volume, or null if no session matched.
    /// </summary>
    public static async Task<float?> AdjustAsync(string? appId, float delta)
    {
        var names = new HashSet<string>(KnownApps.GetAudioProcessNames(appId), StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return null;

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Core Audio objects are free-threaded; run off the UI thread so wheel spins never stutter.
            return await Task.Run(() => AdjustCore(names, delta)).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static float? AdjustCore(HashSet<string> processNames, float delta)
    {
        float? result = null;
        var pidNameCache = new Dictionary<uint, bool>();

        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(EDataFlow.Render, DeviceStateActive, out var devices));
            Marshal.ThrowExceptionForHR(devices.GetCount(out uint deviceCount));
            Log.Debug($"{deviceCount} active render devices");

            for (uint d = 0; d < deviceCount; d++)
            {
                int hr = devices.Item(d, out var device);
                if (hr < 0) { Log.Debug($"Item({d}) hr=0x{hr:X8}"); continue; }

                var iid = typeof(IAudioSessionManager2).GUID;
                hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out var managerObj);
                if (hr < 0) { Log.Debug($"Activate hr=0x{hr:X8}"); continue; }

                var manager = (IAudioSessionManager2)managerObj;
                hr = manager.GetSessionEnumerator(out var sessions);
                if (hr < 0) { Log.Debug($"GetSessionEnumerator hr=0x{hr:X8}"); continue; }
                hr = sessions.GetCount(out int sessionCount);
                if (hr < 0) { Log.Debug($"GetCount hr=0x{hr:X8}"); continue; }
                Log.Debug($"device {d}: {sessionCount} sessions");

                for (int s = 0; s < sessionCount; s++)
                {
                    hr = sessions.GetSession(s, out var control);
                    if (hr < 0) { Log.Debug($"GetSession hr=0x{hr:X8}"); continue; }
                    if (control is not IAudioSessionControl2 control2) { Log.Debug("not IAudioSessionControl2"); continue; }
                    hr = control2.GetProcessId(out uint pid);
                    if (hr < 0 || pid == 0) { Log.Debug($"GetProcessId hr=0x{hr:X8} pid={pid}"); continue; }
                    Log.Debug($"session pid={pid}");

                    if (!pidNameCache.TryGetValue(pid, out bool matches))
                    {
                        matches = ProcessMatches(pid, processNames);
                        pidNameCache[pid] = matches;
                    }
                    if (!matches) continue;

                    if (control is not ISimpleAudioVolume volume) continue;
                    if (volume.GetMasterVolume(out float current) < 0) continue;

                    float next = Math.Clamp(current + delta, 0f, 1f);
                    var ctx = Guid.Empty;
                    volume.SetMasterVolume(next, ref ctx);
                    if (next > 0f)
                    {
                        volume.SetMute(false, ref ctx);
                    }

                    result = next;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not change app volume", ex);
        }

        return result;
    }

    private static bool ProcessMatches(uint pid, HashSet<string> names)
    {
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return names.Contains(proc.ProcessName);
        }
        catch
        {
            return false; // process exited between enumeration and lookup
        }
    }

    // ---- Core Audio COM interop ----

    private const uint DeviceStateActive = 0x00000001;
    private const int ClsCtxAll = 0x17;

    private enum EDataFlow { Render = 0, Capture = 1, All = 2 }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IMMDeviceCollection devices);
        // Remaining methods unused; declaring only the prefix of the vtable is valid.
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        // IAudioSessionManager
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint flags, out IntPtr sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint flags, out IntPtr audioVolume);
        // IAudioSessionManager2
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr value, ref Guid eventContext);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr value, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingId);
        [PreserveSig] int SetGroupingParam(ref Guid groupingId, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
