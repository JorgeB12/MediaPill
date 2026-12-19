using System.Runtime.InteropServices;

namespace MediaPill.Services;

internal static class OutputSwitch
{
    // WinRT's device interface ID wraps the MMDevice endpoint ID between '#' delimiters.
    internal static string? EndpointId(string id)
    {
        const string prefix = "{0.0.0.00000000}.";
        var parts = id.Split('#');
        var endpoint = parts.Length == 4 ? parts[2] : id;
        return endpoint.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(endpoint[prefix.Length..], "B", out _)
            ? endpoint : null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static bool TrySelect(string deviceId)
    {
        if (EndpointId(deviceId) is not { } endpoint) return false;
        try
        {
            // Windows desktop policy API (undocumented). Leave the communications role alone.
            var policy = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                return policy.SetDefaultEndpoint(endpoint, 0) >= 0 &&
                       policy.SetDefaultEndpoint(endpoint, 1) >= 0;
            }
            finally { Marshal.ReleaseComObject(policy); }
        }
        catch (Exception ex)
        {
            Log.Warn("Windows audio policy unavailable", ex);
            return false;
        }
    }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClient { }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        // Unused vtable slots preceding SetDefaultEndpoint.
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}
