namespace PowerTray.Core;

/// <summary>
/// Pure timing policy for coalescing USB-C PD / AC plug-in handshakes before Power Tray
/// queries Razer EC charger class (0x078c) or activates a Windows power scheme.
/// Unplug transitions (AC -> Battery), mandatory safety downgrades, and explicit manual
/// user actions are never delayed.
/// </summary>
public static class PlugInSettlePolicy
{
    public const int DefaultStatusDebounceMs = 750;
    public const int AcPlugInSettleMs = 5000;
    public const int TimerJitterMarginMs = 150;

    public static bool IsWithinAcPlugInSettleWindow(
        DateTimeOffset? lastAcPlugInUtc,
        DateTimeOffset nowUtc,
        bool isOnAcPower)
    {
        if (!isOnAcPower || !lastAcPlugInUtc.HasValue)
        {
            return false;
        }

        TimeSpan elapsed = nowUtc - lastAcPlugInUtc.Value;
        return elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromMilliseconds(AcPlugInSettleMs);
    }

    public static int RemainingAcPlugInSettleMs(
        DateTimeOffset? lastAcPlugInUtc,
        DateTimeOffset nowUtc,
        bool isOnAcPower)
    {
        if (!IsWithinAcPlugInSettleWindow(lastAcPlugInUtc, nowUtc, isOnAcPower))
        {
            return 0;
        }

        double remaining = AcPlugInSettleMs - (nowUtc - lastAcPlugInUtc!.Value).TotalMilliseconds;
        return Math.Clamp((int)Math.Ceiling(remaining), 0, AcPlugInSettleMs);
    }

    public static int ComputeStatusChangeDebounceMs(
        bool? previousAcOnline,
        bool? currentAcOnline,
        DateTimeOffset? activePlugInUtc,
        DateTimeOffset nowUtc)
    {
        if (currentAcOnline == false)
        {
            return DefaultStatusDebounceMs;
        }

        // Check an already-active plug-in settle window first so repeated USB-C PD StatusChange bursts
        // count down cleanly toward t+5s instead of drifting forward or firing early at 750 ms.
        if (currentAcOnline == true && IsWithinAcPlugInSettleWindow(activePlugInUtc, nowUtc, isOnAcPower: true))
        {
            int remaining = RemainingAcPlugInSettleMs(activePlugInUtc, nowUtc, isOnAcPower: true);
            return Math.Clamp(remaining + TimerJitterMarginMs, DefaultStatusDebounceMs, AcPlugInSettleMs + TimerJitterMarginMs);
        }

        if (currentAcOnline == true && previousAcOnline == false)
        {
            return AcPlugInSettleMs + TimerJitterMarginMs;
        }

        return DefaultStatusDebounceMs;
    }

    public static bool ShouldDeferAdaptiveApplyDuringPlugInSettle(
        bool inPlugInSettleWindow,
        ProfileId? currentVerifiedProfile,
        PowerSourceKind targetSource,
        bool isManualPin)
    {
        if (!inPlugInSettleWindow || isManualPin || targetSource == PowerSourceKind.Battery)
        {
            return false;
        }

        // Mandatory safety downgrades (e.g. Performance active while target AC is limited/unknown)
        // must never wait for USB-C PD negotiation to settle.
        if (currentVerifiedProfile.HasValue)
        {
            ProfilePolicy activePolicy = ProfileCatalog.Get(currentVerifiedProfile.Value);
            if (targetSource != PowerSourceKind.OemFullPower && !activePolicy.AllowOnLimitedExternal)
            {
                return false;
            }
        }

        return true;
    }
}
