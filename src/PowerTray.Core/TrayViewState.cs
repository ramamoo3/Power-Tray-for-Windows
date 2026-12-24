namespace PowerTray.Core;

public sealed record FanSummaryForView(
    bool NeedsSupervision,
    bool NeedsRecoveryAction,
    bool IsManualConfirmed,
    bool IsAutoConfirmed,
    bool BlocksManualRequests,
    int? RequestedRpm,
    int? ConfirmedRpm,
    int? MeasuredFan1Rpm,
    int? MeasuredFan2Rpm,
    string BadgeText,
    string? Reason,
    string? LastError,
    DateTimeOffset? LastAutoAttemptUtc,
    DateTimeOffset? NextRetryUtc);

public sealed record TrayProfileItemState(
    ProfileId Id,
    string Label,
    bool IsChecked,
    bool IsEnabled,
    string? DisabledReason);

/// <summary>
/// Single immutable, platform-neutral view state shared by NotifyIcon tooltip/icon,
/// ContextMenuStrip, QuickFlyoutWindow, and DashboardWindow. Zero I/O in UI callbacks.
/// </summary>
public sealed record TrayViewState(
    bool IsLevel1Active,
    bool IsAdaptiveEnabled,
    string StatusPillText,
    bool ShowRecoveryBanner,
    string RecoveryBannerText,
    string RecoveryBannerActionText,
    bool RecoveryBannerIsFanRetry,
    bool ShowDirectReturnToAuto,
    bool ShowWarningBadgeOnIcon,
    bool ShowConstrainedBadgeOnIcon,
    string EffectiveProfileLabel,
    string RequestedProfileLabel,
    string PolicyModeLabel,
    string CompactGpuLabel,
    string CompactDisplayLabel,
    string CompactFanLabel,
    string TrayMenuHeader,
    string TrayTooltipText,
    bool CanRestoreChanges,
    int RecordedChangeCount,
    PowerPresentation Power,
    IReadOnlyList<TrayProfileItemState> ProfileItems);

public static class TrayViewStateBuilder
{
    public const int NotifyIconTooltipMaxChars = 63;

    public static TrayViewState Build(
        TelemetrySnapshot snapshot,
        AppConfig config,
        GovernorDecision decision,
        PowerPresentation power,
        FanSummaryForView fan,
        JournalReadStatus journalStatus,
        int recordedChangeCount,
        bool hasPendingRecovery,
        bool hasActiveConflict,
        bool isVerifiedBlade16Hid)
    {
        bool level1 = config.AccessLevel == AccessLevel.Level1WindowsSafe;
        bool journalBad = journalStatus is JournalReadStatus.Corrupt or JournalReadStatus.UnsupportedSchema or JournalReadStatus.IoError;

        // Priority #1: unconfirmed fan recovery / unreadable journal / pending rollback always wins!
        bool showRecoveryBanner = fan.NeedsRecoveryAction || journalBad || hasPendingRecovery;
        string recoveryText = "";
        string recoveryAction = "Restore…";
        bool isFanRetry = false;

        if (fan.NeedsRecoveryAction)
        {
            recoveryText = "Fan Auto unconfirmed · Retry";
            recoveryAction = "Retry Auto";
            isFanRetry = true;
        }
        else if (journalBad)
        {
            recoveryText = $"Recovery journal unreadable ({journalStatus})";
            recoveryAction = "Restore…";
        }
        else if (hasPendingRecovery)
        {
            recoveryText = $"Recovery pending ({Math.Max(1, recordedChangeCount)} item(s))";
            recoveryAction = "Restore…";
        }

        bool showDirectAuto = isVerifiedBlade16Hid && (fan.NeedsSupervision || fan.NeedsRecoveryAction);

        string statusPill = showRecoveryBanner
            ? "Recovery"
            : !level1
                ? "Monitoring"
                : !decision.TargetVerified ? "Unverified"
                : decision.State == GovernorState.PowerConstrained
                    ? "Constrained"
                    : "Active";

        ProfileId requested = config.ManualPinnedProfile ?? decision.TargetProfile;
        ProfileId? effective = decision.TargetVerified ? decision.VerifiedProfile : null;
        string effectiveLabel = !level1 ? ProfileCatalog.Get(decision.TargetProfile).DisplayName
            : effective.HasValue ? ProfileCatalog.Get(effective.Value).DisplayName
            : $"{decision.TargetProfile} (unverified)";
        string requestedLabel = ProfileCatalog.Get(requested).DisplayName;

        string policyModeLabel = !level1
            ? "Monitoring only"
            : config.AdaptiveEnabled
                ? "Adaptive"
                : config.ManualPinnedProfile.HasValue
                    ? "Pinned"
                    : "Manual";

        // Compact wake-safe GPU label (never wakes RTX 4080, never guesses asleep!)
        GpuAdapterInfo? dgpu = snapshot.Gpus.FirstOrDefault(g => g.IsDiscrete);
        string compactGpu = dgpu is null
            ? "iGPU only"
            : dgpu.PowerState switch
            {
                GpuPowerState.SleepingD3 => "GPU asleep",
                GpuPowerState.AwakeD0Active => "GPU active",
                GpuPowerState.AwakeD0Idle => "GPU awake (idle)",
                GpuPowerState.DisplayRequired => "GPU (display)",
                _ => "GPU unknown",
            };

        string compactDisplay = snapshot.PrimaryDisplay is not null
            ? $"{snapshot.PrimaryDisplay.RefreshHz} Hz"
            : "Display --";

        string compactFan = fan.NeedsRecoveryAction
            ? "Fan Auto unconfirmed"
            : fan.IsManualConfirmed && fan.ConfirmedRpm.HasValue
                ? $"Manual {fan.ConfirmedRpm.Value:N0} RPM"
                : fan.IsAutoConfirmed
                    ? "Fans Auto confirmed"
                    : fan.NeedsSupervision
                        ? fan.BadgeText
                        : snapshot.Thermal.EcFanMode.IsAvailable
                            ? $"Fans {snapshot.Thermal.EcFanMode.Value}"
                            : "Fans --";

        // Menu header: concise, honest source + battery + flow
        var headerParts = new List<string> { power.ConciseSourceBadge };
        if (power.BatteryPercent.HasValue)
        {
            headerParts.Add($"{power.BatteryPercent.Value}%");
        }
        if (power.BatteryRateText != "—")
        {
            headerParts.Add(power.BatteryRateText);
        }
        string menuHeader = string.Join(" • ", headerParts);

        // Tooltip (NotifyIcon max 63 chars; recovery warning always takes precedence!)
        string tooltip;
        if (fan.NeedsRecoveryAction)
        {
            tooltip = "Power Tray • Fan Auto unconfirmed — Retry";
        }
        else if (journalBad)
        {
            tooltip = $"Power Tray • Journal {journalStatus} — Check Restore";
        }
        else if (hasPendingRecovery)
        {
            tooltip = $"Power Tray • Recovery pending ({Math.Max(1, recordedChangeCount)})";
        }
        else
        {
            string srcShort = power.IsOnAcPower == false
                ? "Battery"
                : string.Equals(power.EcKind, "usb-c", StringComparison.OrdinalIgnoreCase)
                    ? "USB-C"
                    : power.IsOnAcPower == true
                        ? "AC"
                        : "Source ?";
            string batPart = power.BatteryRateText != "—"
                ? $"Battery {power.BatteryRateText.Replace(" ", "")}"
                : (power.BatteryPercent.HasValue ? $"{power.BatteryPercent.Value}%" : "Rate n/a");
            string profPart = level1 ? effectiveLabel : "Monitoring";
            tooltip = $"{srcShort} • {batPart} • {profPart}";
        }

        if (tooltip.Length > NotifyIconTooltipMaxChars)
        {
            tooltip = tooltip[..NotifyIconTooltipMaxChars];
        }

        // Profile submenu items (clean labels — NO misleading "100W USB-C" suffix!)
        var items = new List<TrayProfileItemState>();
        foreach (ProfileId id in new[] { ProfileId.Eco, ProfileId.Portable, ProfileId.Balanced, ProfileId.Performance })
        {
            ProfilePolicy p = ProfileCatalog.Get(id);
            string? disabledReason = null;
            bool enabled = true;
            if (!level1)
            {
                enabled = false;
                disabledReason = "Turn on Power Control first.";
            }
            else if (hasActiveConflict)
            {
                enabled = false;
                disabledReason = "Close conflicting power software first.";
            }
            else if (journalBad)
            {
                enabled = false;
                disabledReason = "Recovery journal unreadable; restore first.";
            }
            else if (decision.ClassifiedSource == PowerSourceKind.Battery && !p.AllowOnBattery)
            {
                enabled = false;
                disabledReason = "Unavailable on battery power.";
            }
            else if (decision.ClassifiedSource != PowerSourceKind.OemFullPower &&
                     decision.ClassifiedSource != PowerSourceKind.Battery &&
                     !p.AllowOnLimitedExternal)
            {
                enabled = false;
                disabledReason = "Requires confirmed full-power OEM AC adapter.";
            }

            items.Add(new TrayProfileItemState(
                id,
                p.DisplayName,
                IsChecked: level1 && effective == id,
                IsEnabled: enabled,
                DisabledReason: disabledReason));
        }

        return new TrayViewState(
            IsLevel1Active: level1,
            IsAdaptiveEnabled: level1 && config.AdaptiveEnabled,
            StatusPillText: statusPill,
            ShowRecoveryBanner: showRecoveryBanner,
            RecoveryBannerText: recoveryText,
            RecoveryBannerActionText: recoveryAction,
            RecoveryBannerIsFanRetry: isFanRetry,
            ShowDirectReturnToAuto: showDirectAuto,
            ShowWarningBadgeOnIcon: showRecoveryBanner,
            ShowConstrainedBadgeOnIcon: decision.TargetVerified && decision.State == GovernorState.PowerConstrained && !showRecoveryBanner,
            EffectiveProfileLabel: effectiveLabel,
            RequestedProfileLabel: requestedLabel,
            PolicyModeLabel: policyModeLabel,
            CompactGpuLabel: compactGpu,
            CompactDisplayLabel: compactDisplay,
            CompactFanLabel: compactFan,
            TrayMenuHeader: menuHeader,
            TrayTooltipText: tooltip,
            CanRestoreChanges: recordedChangeCount > 0 || showRecoveryBanner,
            RecordedChangeCount: recordedChangeCount,
            Power: power,
            ProfileItems: items);
    }
}
