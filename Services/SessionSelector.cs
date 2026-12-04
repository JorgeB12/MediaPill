namespace MediaPill.Services;

/// <summary>Snapshot of one GSMTC session, decoupled from WinRT so selection logic can be unit-tested.</summary>
public readonly record struct SessionInfo(string AppId, bool IsPlaying);

public readonly record struct SessionSelection(int Index, string? PinnedAppId);

/// <summary>
/// Decides which media session the widget should show. Pure logic, no WinRT.
/// Priority:
///   1. Session the user pinned with the &lt; 1/2 &gt; switcher, while it still exists.
///   2. The priority app (Apple Music by default) while it is playing, so browser tabs don't hijack it.
///   3. Windows' current session if it is playing, otherwise any playing session.
///   4. Windows' current session, otherwise the first session.
/// </summary>
public static class SessionSelector
{
    public static SessionSelection Select(
        IReadOnlyList<SessionInfo> sessions,
        string? pinnedAppId,
        string? currentAppId,
        string? priorityAppKey)
    {
        if (sessions.Count == 0)
        {
            return new SessionSelection(-1, null);
        }

        if (!string.IsNullOrEmpty(pinnedAppId))
        {
            int pinnedIdx = IndexOf(sessions, pinnedAppId);
            if (pinnedIdx >= 0) return new SessionSelection(pinnedIdx, pinnedAppId);
            pinnedAppId = null;
        }

        if (!string.IsNullOrEmpty(priorityAppKey))
        {
            for (int i = 0; i < sessions.Count; i++)
            {
                if (sessions[i].IsPlaying && KnownApps.Is(sessions[i].AppId, priorityAppKey))
                {
                    return new SessionSelection(i, pinnedAppId);
                }
            }
        }

        int currentIdx = string.IsNullOrEmpty(currentAppId) ? -1 : IndexOf(sessions, currentAppId);
        if (currentIdx >= 0 && sessions[currentIdx].IsPlaying)
        {
            return new SessionSelection(currentIdx, pinnedAppId);
        }

        for (int i = 0; i < sessions.Count; i++)
        {
            if (sessions[i].IsPlaying) return new SessionSelection(i, pinnedAppId);
        }

        return new SessionSelection(currentIdx >= 0 ? currentIdx : 0, pinnedAppId);
    }

    /// <summary>Index reached by moving <paramref name="delta"/> steps from <paramref name="current"/>, wrapping around.</summary>
    public static int Cycle(int current, int delta, int count)
    {
        if (count <= 0) return -1;
        return (((current + delta) % count) + count) % count;
    }

    public static int IndexOf(IReadOnlyList<SessionInfo> sessions, string appId)
    {
        for (int i = 0; i < sessions.Count; i++)
        {
            if (string.Equals(sessions[i].AppId, appId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }
}
