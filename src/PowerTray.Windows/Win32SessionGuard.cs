using System.Runtime.InteropServices;

namespace PowerTray.Windows;

/// <summary>
/// Unprivileged Windows session boundary guard (F26).
/// Prevents inactive fast-user-switched or background remote sessions from issuing
/// discretionary shared-hardware writes while keeping read-only status and emergency Auto available.
/// </summary>
public static class Win32SessionGuard
{
    private const uint NoActiveConsoleSession = 0xFFFFFFFF;

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    public static bool IsActiveConsoleSession(out uint processSessionId, out uint activeConsoleSessionId)
    {
        processSessionId = 0;
        activeConsoleSessionId = NoActiveConsoleSession;
        try
        {
            if (!ProcessIdToSessionId(GetCurrentProcessId(), out processSessionId))
            {
                return true;
            }
            activeConsoleSessionId = WTSGetActiveConsoleSessionId();
            if (activeConsoleSessionId == NoActiveConsoleSession)
            {
                return false;
            }
            return processSessionId == activeConsoleSessionId;
        }
        catch
        {
            return true;
        }
    }

    public static bool TryEnsureActiveConsoleSession(out string reason)
    {
        if (IsActiveConsoleSession(out uint procSid, out uint consoleSid))
        {
            reason = string.Empty;
            return true;
        }

        reason = consoleSid == NoActiveConsoleSession
            ? "No active physical console session is attached; skipping shared-hardware writes."
            : $"Running in inactive/remote Windows session {procSid} (active console session is {consoleSid}); shared-hardware writes are restricted to the active console session.";
        return false;
    }
}
