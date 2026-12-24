using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PowerTray.Core;
using PowerTray.Safety;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;

namespace PowerTray.App;

public partial class DashboardWindow : Window
{
    private readonly AppController _controller;
    private bool _updatingUi;
    private int _activeTabIndex;
    private bool _chartThemesApplied;
    private bool _isDraggingDashFanSlider;
    private bool _isDraggingBatCareSlider;
    private bool _isDraggingSetKbdSlider;

    private (bool Level1, ProfileId? Active)? _lastProfilesKey;
    private string? _lastGpuAdaptersKey;
    private (bool CanEdit, long InvVersion)? _lastGpuAppsKey;
    private (AccessLevel Level, long InvVersion)? _lastCapsKey;
    private long _lastConflictsVersion = -1;

    internal DashboardWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();
        BuildCurveEditor();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this, isFlyout: false);
        Loaded += (_, _) =>
        {
            if (!_chartThemesApplied)
            {
                ApplyChartThemes();
                _chartThemesApplied = true;
            }
            UpdateGpuResidencyBar();
        };
        GpuSleepBarHost.SizeChanged += (_, _) => UpdateGpuResidencyBar();
    }

    public void OnThemeChanged()
    {
        ApplyChartThemes();
        _chartThemesApplied = true;
        _lastProfilesKey = null;
        _lastGpuAdaptersKey = null;
        _lastGpuAppsKey = null;
        _lastCapsKey = null;
        _lastConflictsVersion = -1;
    }

    public void SelectTab(int index)
    {
        RadioButton nav = index switch
        {
            1 => NavThermals,
            2 => NavPower,
            3 => NavGpu,
            4 => NavBattery,
            5 => NavDiagnostics,
            6 => NavSettings,
            _ => NavOverview,
        };
        nav.IsChecked = true;
        ShowPage(index);
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && int.TryParse(rb.Tag?.ToString(), out int idx))
        {
            ShowPage(idx);
        }
    }

    private void ShowPage(int idx)
    {
        if (PageOverview is null) return;
        _activeTabIndex = idx;
        PageOverview.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageThermals.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        PagePower.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
        PageGpu.Visibility = idx == 3 ? Visibility.Visible : Visibility.Collapsed;
        PageBattery.Visibility = idx == 4 ? Visibility.Visible : Visibility.Collapsed;
        PageDiagnostics.Visibility = idx == 5 ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = idx == 6 ? Visibility.Visible : Visibility.Collapsed;

        if (IsLoaded)
        {
            RefreshView();
            if (idx == 6)
            {
                _controller.MaybeAutoCheckForUpdates();
            }
        }
    }

    public void RefreshView()
    {
        _updatingUi = true;
        try
        {
            if (!_chartThemesApplied)
            {
                ApplyChartThemes();
                _chartThemesApplied = true;
            }

            AppConfig cfg = _controller.Config;
            SystemInventory inv = _controller.Inventory;
            TelemetrySnapshot snap = _controller.Snapshot;
            GovernorDecision dec = _controller.Decision;
            bool level1 = cfg.AccessLevel == AccessLevel.Level1WindowsSafe;

            SidebarSubtitle.Text = level1 ? "Active • Windows Safe" : "Monitoring";

            UpdateCheckResult? latestUpdate = _controller.LatestUpdate;
            bool hasUpdate = latestUpdate is { Status: UpdateCheckStatus.UpdateAvailable, LatestVersion: not null };
            SidebarVersionButton.Content = hasUpdate
                ? $"v{AppVersionInfo.Current} • Update v{latestUpdate!.LatestVersion}"
                : $"v{AppVersionInfo.Current}";
            StyleChip(SidebarVersionButton, hasUpdate);
            SidebarVersionButton.ToolTip = hasUpdate
                ? $"Update v{latestUpdate!.LatestVersion} is available — click to review in Settings"
                : "Click to check for updates in Settings";

            if (!string.IsNullOrWhiteSpace(_controller.LastBannerMessage))
            {
                FeedbackText.Text = _controller.LastBannerMessage;
                FeedbackBanner.Background = _controller.LastBannerIsSuccess
                    ? (Brush)FindResource("PbSuccessFillBrush")
                    : (Brush)FindResource("PbAccentSubtleBg");
                FeedbackBanner.Visibility = Visibility.Visible;
            }
            else
            {
                FeedbackBanner.Visibility = Visibility.Collapsed;
            }

            switch (_activeTabIndex)
            {
                case 0:
                    RefreshOverviewPage(inv, snap, dec, level1);
                    break;
                case 1:
                    RefreshThermalsPage(cfg, snap, level1);
                    break;
                case 2:
                    RefreshPowerPage(cfg, snap, dec, level1);
                    break;
                case 3:
                    RefreshGpuPage(cfg, inv, snap, level1);
                    break;
                case 4:
                    RefreshBatteryPage(cfg, snap, level1);
                    break;
                case 5:
                    RefreshDiagnosticsPage(cfg, inv);
                    break;
                case 6:
                    RefreshSettingsPage(cfg, snap, level1);
                    break;
            }
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void RefreshOverviewPage(SystemInventory inv, TelemetrySnapshot snap, GovernorDecision dec, bool level1)
    {
        DeviceMeta.Text = $"{inv.Fingerprint.Manufacturer} {inv.Fingerprint.Model} • {inv.Fingerprint.CpuName} ({inv.CpuTopology.PerformanceCoreCount}P/{inv.CpuTopology.EfficiencyCoreCount}E) • BIOS {inv.Fingerprint.BiosVersion} • Windows {inv.WindowsDisplayVersion}";

        Brush green = (Brush)FindResource("PbSuccessBrush");
        Brush red = (Brush)FindResource("PbErrorBrush");
        Brush amber = (Brush)FindResource("PbWarningBrush");
        Brush primary = (Brush)FindResource("PbTextPrimary");
        Brush secondary = (Brush)FindResource("PbTextSecondary");

        PowerPresentation pp = _controller.GetPowerPresentation();
        BatterySnapshot bat = snap.Battery;
        CpuPowerSnapshot cpuPwr = snap.CpuPower;
        ThermalFanSnapshot th = snap.Thermal;
        double? cpuPkgW = cpuPwr.PackageWatts.IsAvailable ? cpuPwr.PackageWatts.Value : null;
        OvBatPctBadge.Text = pp.BatteryPercent.HasValue ? $" • {pp.BatteryPercent.Value}%" : "";

        OvPowerWatts.Text = pp.BatteryRateText == "—" ? pp.BatteryLabel : pp.BatteryRateText;
        OvPowerExplain.Text = $"{pp.SourceHeadline} • {pp.SourceDetail}" +
            (pp.IsMismatchInformational ? $" — {pp.RecommendedNextStep}" : "");

        if (pp.IsStale || pp.FlowDirection == BatteryFlowDirection.Unavailable)
        {
            OvPowerArrow.Text = "●";
            OvPowerArrow.Foreground = secondary;
            OvPowerWatts.Foreground = secondary;
        }
        else if (pp.FlowDirection == BatteryFlowDirection.Uncertain)
        {
            OvPowerArrow.Text = "●";
            OvPowerArrow.Foreground = amber;
            OvPowerWatts.Foreground = amber;
        }
        else if (pp.FlowDirection == BatteryFlowDirection.Discharging)
        {
            OvPowerArrow.Text = "▼";
            OvPowerArrow.Foreground = red;
            OvPowerWatts.Foreground = red;
        }
        else if (pp.FlowDirection is BatteryFlowDirection.Charging or BatteryFlowDirection.AtChargeLimit)
        {
            OvPowerArrow.Text = "▲";
            OvPowerArrow.Foreground = green;
            OvPowerWatts.Foreground = green;
        }
        else
        {
            OvPowerArrow.Text = "●";
            OvPowerArrow.Foreground = green;
            OvPowerWatts.Foreground = primary;
        }

        var (avgW, minW, maxW, _) = _controller.History.GetSummary();
        OvPowerRange.Text = avgW.HasValue && minW.HasValue && maxW.HasValue
            ? $"Avg {FormatSignedW(avgW.Value)} • Min {FormatSignedW(minW.Value)} • Max {FormatSignedW(maxW.Value)}"
            : "Collecting live samples...";

        PowerFlowBreakdown flowBreakdown = PowerPresentationBuilder.BuildFlowBreakdown(pp, snap);
        OvPowerUseText.Text = flowBreakdown.ConsumptionText;
        OvPowerInText.Text = flowBreakdown.InputText;
        OvPowerBreakdownPanel.ToolTip = flowBreakdown.Tooltip;
        OvPowerInText.Foreground = flowBreakdown.InputText.StartsWith("In: <Use", StringComparison.Ordinal)
            ? amber
            : pp.IsOnAcPower == true && pp.FlowDirection == BatteryFlowDirection.Charging
                ? green
                : secondary;

        OvCpuVal.Text = snap.CpuUtilizationPercent.IsAvailable ? $"{snap.CpuUtilizationPercent.Value:F0}%" : "--%";
        OvCpuGhz.Text = snap.CpuFrequency.EffectiveGhz.IsAvailable
            ? $"{snap.CpuFrequency.EffectiveGhz.Value:F2} GHz" + (cpuPkgW.HasValue ? $" • {cpuPkgW.Value:F1} W" : "")
            : (cpuPkgW.HasValue ? $"{cpuPkgW.Value:F1} W" : "-- GHz");
        if (cpuPkgW.HasValue)
        {
            string cores = cpuPwr.CoresWatts.IsAvailable ? $"Cores {cpuPwr.CoresWatts.Value:F1} W" : "";
            string igpu = cpuPwr.IntegratedGpuWatts.IsAvailable ? $" • iGPU {cpuPwr.IntegratedGpuWatts.Value:F1} W" : "";
            OvCpuSub.Text = !string.IsNullOrEmpty(cores)
                ? $"Pkg {cpuPkgW.Value:F1} W ({cores}{igpu})"
                : $"CPU Package {cpuPkgW.Value:F1} W • {inv.CpuTopology.PerformanceCoreCount}P/{inv.CpuTopology.EfficiencyCoreCount}E";
        }
        else
        {
            OvCpuSub.Text = snap.CpuFrequency.BaseMaxGhz.IsAvailable
                ? $"{inv.CpuTopology.PerformanceCoreCount}P / {inv.CpuTopology.EfficiencyCoreCount}E • Base {snap.CpuFrequency.BaseMaxGhz.Value:F2} GHz"
                : $"{inv.CpuTopology.LogicalProcessors} logical threads";
        }

        OvRamVal.Text = snap.Memory.LoadPercent.IsAvailable ? $"{snap.Memory.LoadPercent.Value}%" : "--%";
        OvRamGb.Text = snap.Memory.UsedGb.IsAvailable && snap.Memory.TotalGb.IsAvailable
            ? $"{snap.Memory.UsedGb.Value:F1} / {snap.Memory.TotalGb.Value:F1} GB"
            : "-- / -- GB";
        OvRamSub.Text = snap.Memory.AvailableGb.IsAvailable
            ? $"Available {snap.Memory.AvailableGb.Value:F1} GB"
            : "Physical RAM";

        var samples = _controller.History.GetSamples();
        DashPowerChart.SetData(samples.Select(s => s.SignedBatteryWatts).ToList());
        DashBatPctChart.SetData(samples.Select(s => s.BatteryPercent).ToList());
        DashCpuChart.SetData(samples.Select(s => s.CpuPercent).ToList());
        DashRamChart.SetData(samples.Select(s => s.RamPercent).ToList());

        var (batStart, batNow, batDelta) = _controller.History.GetBatteryPercentSummary();
        OvBatBigPct.Text = bat.ChargePercent.IsAvailable ? $"{bat.ChargePercent.Value}%" : "--%";
        if (bat.ChargePercent.IsAvailable)
        {
            OvBatBigPct.Foreground = bat.ChargePercent.Value <= 20 ? red : bat.ChargePercent.Value <= 35 ? amber : green;
        }
        if (batStart.HasValue && batNow.HasValue && batDelta.HasValue)
        {
            string sign = batDelta.Value > 0 ? "+" : "";
            OvBatDelta.Text = Math.Abs(batDelta.Value) < 0.1
                ? "Steady"
                : $"Session {sign}{batDelta.Value:F0}% ({batStart.Value:F0}% → {batNow.Value:F0}%)";
        }
        else
        {
            OvBatDelta.Text = "Collecting...";
        }
        OvBatTrendSub.Text = bat.EstimatedRuntimeMinutes.IsAvailable
            ? $"Est. {bat.EstimatedRuntimeMinutes.Value / 60}h {bat.EstimatedRuntimeMinutes.Value % 60}m remaining"
            : bat.IsOnAcPower.IsAvailable && bat.IsOnAcPower.Value
                ? "Session charge level (0–100%)"
                : "Battery percentage trend";

        if (th.CpuTempC.IsAvailable && th.GpuTempC.IsAvailable)
        {
            OvThermalVal.Text = $"{th.CpuTempC.Value}°C / {th.GpuTempC.Value}°C";
            OvThermalSub.Text = "CPU-side / GPU (Razer EC)";
        }
        else if (th.CpuTempC.IsAvailable)
        {
            OvThermalVal.Text = $"{th.CpuTempC.Value}°C";
            OvThermalSub.Text = th.CpuTempC.Source;
        }
        else
        {
            OvThermalVal.Text = "Unavailable";
            OvThermalSub.Text = "EC sensor unavailable or paused";
        }

        if (th.Fan1Rpm.IsAvailable || th.Fan2Rpm.IsAvailable)
        {
            string f1s = th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value.ToString("N0") : "--";
            string f2s = th.Fan2Rpm.IsAvailable ? th.Fan2Rpm.Value.ToString("N0") : "--";
            OvFanVal.Text = (th.Fan1Rpm.IsAvailable && th.Fan1Rpm.Value == 0 && th.Fan2Rpm.IsAvailable && th.Fan2Rpm.Value == 0)
                ? "0 RPM"
                : $"{f1s} / {f2s}";
            OvFanSub.Text = th.EcFanMode.IsAvailable ? $"OEM {th.EcFanMode.Value} • RPM (L / R)" : "RPM (Fan 1 / Fan 2)";
        }
        else
        {
            OvFanVal.Text = "Unavailable";
            OvFanSub.Text = "EC fan tachometer unavailable";
        }

        GpuAdapterInfo? dgpu = snap.Gpus.FirstOrDefault(g => g.IsDiscrete);
        if (dgpu is null)
        {
            OvGpuCardTitle.Text = "Graphics";
            OvGpuVal.Text = "Integrated Only";
            OvGpuVal.Foreground = green;
            OvGpuSub.Text = "No discrete GPU detected";
        }
        else
        {
            OvGpuCardTitle.Text = $"Discrete GPU ({QuickFlyoutWindow.ShortenGpuName(dgpu.Name)})";
            string utilTag = dgpu.UtilizationPercent.HasValue ? $" • {dgpu.UtilizationPercent.Value:F0}%" : "";
            OvGpuVal.Text = FormatGpuState(dgpu.PowerState) + utilTag;
            OvGpuVal.Foreground = dgpu.PowerState switch
            {
                GpuPowerState.SleepingD3 => green,
                GpuPowerState.DisplayRequired => (Brush)FindResource("PbAccentBrush"),
                GpuPowerState.AwakeD0Active or GpuPowerState.AwakeD0Idle => amber,
                _ => secondary,
            };

            if (dgpu.HasAttachedDisplay)
            {
                string pwrPart = dgpu.PowerWatts.HasValue
                    ? (dgpu.PowerPercent.HasValue ? $" • {dgpu.PowerWatts.Value:F1} W ({dgpu.PowerPercent.Value:F0}%)" : $" • {dgpu.PowerWatts.Value:F1} W")
                    : "";
                string vramPart = dgpu.DedicatedVramUsedMb.HasValue
                    ? $" • VRAM {GpuActivityClassifier.FormatVramCompact(dgpu.DedicatedVramUsedMb.Value, dgpu.DedicatedVramTotalMb)}"
                    : "";
                OvGpuSub.Text = $"External display attached to discrete GPU{pwrPart}{vramPart}";
            }
            else if (dgpu.PowerState == GpuPowerState.SleepingD3)
            {
                OvGpuSub.Text = "No external display attached • Wake-safe PnP state (zero GPU polling)";
            }
            else if (dgpu.DedicatedVramUsedMb.HasValue || dgpu.PowerWatts.HasValue || dgpu.ActiveVramProcesses is { Count: > 0 })
            {
                string pwrPart = dgpu.PowerWatts.HasValue
                    ? (dgpu.PowerPercent.HasValue ? $"{dgpu.PowerWatts.Value:F1} W ({dgpu.PowerPercent.Value:F0}%) • " : $"{dgpu.PowerWatts.Value:F1} W • ")
                    : "";
                string vramPart = dgpu.DedicatedVramUsedMb.HasValue
                    ? $"VRAM {GpuActivityClassifier.FormatVramCompact(dgpu.DedicatedVramUsedMb.Value, dgpu.DedicatedVramTotalMb)}"
                    : "Awake (D0)";
                string holderPart = dgpu.ActiveVramProcesses is { Count: > 0 }
                    ? $" • Held by: {string.Join(", ", dgpu.ActiveVramProcesses)}"
                    : " • Live D0 stats (PDH + NVML)";
                OvGpuSub.Text = pwrPart + vramPart + holderPart;
            }
            else
            {
                OvGpuSub.Text = "No external display attached • Wake-safe PnP state";
            }
        }
        UpdateGpuResidencyBar();

        OvDispVal.Text = snap.PrimaryDisplay is not null ? $"{snap.PrimaryDisplay.RefreshHz} Hz" : "-- Hz";
        OvDispSub.Text = snap.PrimaryDisplay is not null
            ? $"{snap.PrimaryDisplay.Width}×{snap.PrimaryDisplay.Height} • Verified live"
            : "Display info unavailable";
        string activePlanName = inv.ActivePowerSettings?.SchemeName ?? "Balanced";
        OvPerformance.IsEnabled = level1 && dec.ClassifiedSource == PowerSourceKind.OemFullPower
            && dec.State != GovernorState.ReadOnly && dec.State != GovernorState.Suspended;
        OvPerformance.ToolTip = OvPerformance.IsEnabled
            ? "Pin Performance with 100% Windows boost policy. This turns off Adaptive."
            : "Requires Power Control and available full OEM power.";
        OvPolicyTarget.Text = $"{(level1 ? "Target" : "Suggested")} • {dec.TargetProfile}  ·  Boost policy {dec.EffectivePolicy.BoostPolicyPercent}" +
            (dec.DrainConstraintStep > 0 ? $"  ·  Efficiency step {dec.DrainConstraintStep}/4" : "");
        OvRecentFlow.Text = RecentFlowText();
        OvPlanSub.Text = $"Windows Plan: {activePlanName} • Mode: {(level1 ? dec.TargetVerified ? dec.VerifiedProfile.ToString() : "Unverified" : "Monitoring")}";

        OvHeadline.Text = dec.Headline;
        OvReasons.Text = string.Join("\n", dec.Reasons.Select(r => "• " + r));
        OvWarnings.Text = string.Join("\n", dec.Warnings.Select(w => "⚠ " + w));
        OvWarnings.Visibility = dec.Warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshThermalsPage(AppConfig cfg, TelemetrySnapshot snap, bool level1)
    {
        Brush green = (Brush)FindResource("PbSuccessBrush");
        Brush red = (Brush)FindResource("PbErrorBrush");
        Brush amber = (Brush)FindResource("PbWarningBrush");
        Brush secondary = (Brush)FindResource("PbTextSecondary");

        ThermalFanSnapshot th = snap.Thermal;
        var (avgCpuC, peakCpuC, peakGpuC, peakFanRpm) = _controller.History.GetThermalSummary();

        var samples = _controller.History.GetSamples();
        DashCpuTempChart.SetData(samples.Select(s => s.CpuTempC).ToList());
        DashGpuTempChart.SetData(samples.Select(s => s.GpuTempC).ToList());
        DashFanChart.SetData(samples.Select(s => s.FanAvgRpm).ToList());

        ThStatusSub.Text = th.StatusNote;
        ThOemBadge.Text = th.EcFanMode.IsAvailable && th.EcPerfMode.IsAvailable
            ? $"OEM: {th.EcPerfMode.Value} • Fan {th.EcFanMode.Value}"
            : th.EcFanMode.IsAvailable ? $"OEM Fan: {th.EcFanMode.Value}" : "Read-Only";

        ThCpuVal.Text = th.CpuTempC.IsAvailable ? $"{th.CpuTempC.Value} °C" : "-- °C";
        ThCpuSource.Text = th.CpuTempC.IsAvailable ? $"Source: {th.CpuTempC.Source}" : "CPU temperature sensor unavailable";
        ThCpuPeak.Text = avgCpuC.HasValue && peakCpuC.HasValue
            ? $"Avg {avgCpuC.Value:F0}°C • Peak {peakCpuC.Value:F0}°C"
            : "Collecting samples...";

        ThGpuVal.Text = th.GpuTempC.IsAvailable ? $"{th.GpuTempC.Value} °C" : "-- °C";
        ThGpuSource.Text = th.GpuTempC.IsAvailable
            ? $"{th.GpuTempC.Source} • Zero GPU wake"
            : "EC GPU sensor unavailable (zero NVML polling)";
        ThGpuPeak.Text = peakGpuC.HasValue ? $"Session peak: {peakGpuC.Value:F0} °C" : "Collecting samples...";

        if (th.Fan1Rpm.IsAvailable || th.Fan2Rpm.IsAvailable)
        {
            int? avgNow = th.Fan1Rpm.IsAvailable && th.Fan2Rpm.IsAvailable
                ? (th.Fan1Rpm.Value + th.Fan2Rpm.Value) / 2
                : th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value : th.Fan2Rpm.Value;
            ThFanHeadline.Text = avgNow == 0 ? "0 RPM (Silent)" : $"{avgNow:N0} RPM";
            ThFanDetail.Text = $"Fan 1 (CPU): {(th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value.ToString("N0") + " RPM" : "--")}  •  Fan 2 (GPU): {(th.Fan2Rpm.IsAvailable ? th.Fan2Rpm.Value.ToString("N0") + " RPM" : "--")}";
        }
        else
        {
            ThFanHeadline.Text = "-- RPM";
            ThFanDetail.Text = "Fan tachometer sensors unavailable (enable EC Sensors in Settings on Blade 16).";
        }
        ThFanPeak.Text = peakFanRpm.HasValue ? $"Session peak: {peakFanRpm.Value:N0} RPM" : "Collecting samples...";

        // Fan Control Card Visibility
        bool verified029F = _controller.IsVerifiedBlade16Hid;
        bool oemReady = verified029F && cfg.AllowAuditedOemHidControls && level1;
        bool showControls = oemReady || _controller.HasPendingFanRecovery || _controller.FanStatus.NeedsSupervision;
        DashFanControlCard.Visibility = showControls ? Visibility.Visible : Visibility.Collapsed;
        DashFanOptInNote.Visibility = verified029F && !showControls ? Visibility.Visible : Visibility.Collapsed;
        DashFanNonRazerNote.Visibility = !verified029F ? Visibility.Visible : Visibility.Collapsed;

        if (DashFanControlCard.Visibility == Visibility.Visible)
        {
            FanControlStatus fanStatus = _controller.FanStatus;
            bool isManual = th.EcFanMode.IsAvailable &&
                string.Equals(th.EcFanMode.Value, "Manual", StringComparison.OrdinalIgnoreCase);
            int? targetRpm = _controller.ActiveManualFanRpm
                ?? (th.EcFanSetpointRpm is { IsAvailable: true } ? th.EcFanSetpointRpm.Value : null);

            if (fanStatus.NeedsRecoveryAction)
            {
                DashWatchdogBadge.Text = fanStatus.BadgeText;
                DashWatchdogBadge.Foreground = red;
                DashWatchdogBadgeBorder.Background = (Brush)FindResource("PbErrorFillBrush");
            }
            else if (fanStatus.State is FanControlState.ManualConfirmed or FanControlState.Applying)
            {
                DashWatchdogBadge.Text = fanStatus.CurveActive ? fanStatus.BadgeText : "Watchdog active (≥82°C CPU / ≥78°C GPU)";
                DashWatchdogBadge.Foreground = green;
                DashWatchdogBadgeBorder.Background = (Brush)FindResource("PbSuccessFillBrush");
            }
            else if (isManual)
            {
                DashWatchdogBadge.Text = "EC Manual (not supervised by Power Tray)";
                DashWatchdogBadge.Foreground = amber;
                DashWatchdogBadgeBorder.Background = (Brush)FindResource("PbWarningSubtleBg");
            }
            else
            {
                DashWatchdogBadge.Text = th.EcFanMode is { IsAvailable: true, Value: "Auto" }
                    ? "Razer Auto • watchdog standby" : "Fan mode unconfirmed";
                DashWatchdogBadge.Foreground = secondary;
                DashWatchdogBadgeBorder.Background = (Brush)FindResource("PbControlBg");
            }

            bool manualAllowed = oemReady && !fanStatus.BlocksManualRequests;
            DashBtnFanAuto.IsEnabled = true;
            CurveStopButton.IsEnabled = true;
            _curveAllowed = manualAllowed;
            StartCurveButton.IsEnabled = _curveAllowed && _curveDraft != null;
            StartCurveButton.Content = fanStatus.CurveActive ? "Save & update curves" : "Save & start curves";
            CurveStatus.Text = fanStatus.CurveActive
                ? $"Dynamic cooling active · {fanStatus.ConfirmedRpm:N0} RPM target. Edits take effect when saved."
                : "The higher CPU or GPU demand drives both fans. Speeds rise promptly and decrease after six seconds of lower demand.";
            foreach (Button b in new[] { DashBtnFanQuiet, DashBtnFanMid, DashBtnFanCool, DashBtnFanMax })
            {
                b.IsEnabled = manualAllowed;
            }
            DashFanSlider.IsEnabled = manualAllowed;
            BtnDashApplyFanRpm.IsEnabled = manualAllowed;

            StyleChip(DashBtnFanAuto, !fanStatus.NeedsSupervision && th.EcFanMode is { IsAvailable: true, Value: "Auto" });
            StyleChip(DashBtnFanQuiet, !fanStatus.CurveActive && isManual && targetRpm == 2200);
            StyleChip(DashBtnFanMid, !fanStatus.CurveActive && isManual && targetRpm == 3000);
            StyleChip(DashBtnFanCool, !fanStatus.CurveActive && isManual && targetRpm == 4000);
            StyleChip(DashBtnFanMax, !fanStatus.CurveActive && isManual && targetRpm == 5000);

            if (!_isDraggingDashFanSlider)
            {
                DashFanSlider.Value = Math.Clamp(targetRpm ?? 2400, 2000, 5000);
                DashFanSliderValueText.Text = isManual && targetRpm.HasValue
                    ? $"{targetRpm.Value:N0} RPM"
                    : $"Target {DashFanSlider.Value:N0} RPM";
            }

            string? perf = th.EcPerfMode.IsAvailable ? th.EcPerfMode.Value : null;
            bool onFullPower = snap.DetectedPowerSource == PowerSourceKind.OemFullPower;
            DashBtnPresetSilent.IsEnabled = manualAllowed;
            DashBtnPresetBalanced.IsEnabled = manualAllowed;
            DashBtnPresetPerformance.IsEnabled = manualAllowed && onFullPower;
            StyleChip(DashBtnPresetSilent, string.Equals(perf, "Silent", StringComparison.OrdinalIgnoreCase) && !isManual);
            StyleChip(DashBtnPresetBalanced, string.Equals(perf, "Balanced", StringComparison.OrdinalIgnoreCase) && !isManual);
            StyleChip(DashBtnPresetPerformance, string.Equals(perf, "Performance", StringComparison.OrdinalIgnoreCase) && !isManual);
            DashBtnPresetPerformance.ToolTip = onFullPower
                ? "Apply OEM Performance preset (with Auto fan curve)"
                : "Requires full-power OEM AC adapter";
        }

        bool manualHighWhileCool =
            th.EcFanMode.IsAvailable &&
            string.Equals(th.EcFanMode.Value, "Manual", StringComparison.OrdinalIgnoreCase) &&
            ((th.Fan1Rpm.IsAvailable && th.Fan1Rpm.Value >= 3000) || (th.Fan2Rpm.IsAvailable && th.Fan2Rpm.Value >= 3000)) &&
            th.CpuTempC.IsAvailable && th.CpuTempC.Value <= 68;

        if (manualHighWhileCool && !_controller.FanStatus.CurveActive)
        {
            ThReadOnlyNote.Text = cfg.AllowAuditedOemHidControls && level1
                ? $"Notice: EC Fan Mode is currently Manual ({(th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value.ToString("N0") : "--")} RPM) while CPU is cool ({th.CpuTempC.Value} °C). Click 'Auto (OEM)' above to let the fans drop quietly."
                : $"Notice: EC Fan Mode is locked to Manual ({(th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value.ToString("N0") : "--")} RPM) while temps are cool ({th.CpuTempC.Value} °C CPU). Enable opt-in Fan Controls in Settings or switch to Auto in Razer Synapse.";
            ThReadOnlyNote.Foreground = amber;
        }
        else if (th.EcChargerWatts.IsAvailable)
        {
            ThReadOnlyNote.Text = $"Monitoring {th.EcChargerKind} {th.EcChargerWatts.Value} W charger. Hardware thermal protection and emergency shutdown always remain under OEM firmware control.";
            ThReadOnlyNote.Foreground = secondary;
        }
        else
        {
            ThReadOnlyNote.Text = th.StatusNote;
            ThReadOnlyNote.Foreground = secondary;
        }
    }

    private void RefreshPowerPage(AppConfig cfg, TelemetrySnapshot snap, GovernorDecision dec, bool level1)
    {
        CpuPowerSnapshot cpuPwr = snap.CpuPower;
        double? cpuPkgW = cpuPwr.PackageWatts.IsAvailable ? cpuPwr.PackageWatts.Value : null;
        var (avgCpuW, peakCpuW) = _controller.History.GetCpuPowerSummary();

        PwCpuWattsVal.Text = cpuPkgW.HasValue ? $"{cpuPkgW.Value:F1} W" : "-- W";
        PwCpuRange.Text = avgCpuW.HasValue && peakCpuW.HasValue
            ? $"Avg {avgCpuW.Value:F1} W • Peak {peakCpuW.Value:F1} W"
            : "Collecting live RAPL samples...";
        PwCpuBreakdown.Text = cpuPkgW.HasValue && cpuPwr.CoresWatts.IsAvailable
            ? $"CPU Cores: {cpuPwr.CoresWatts.Value:F1} W • iGPU: {(cpuPwr.IntegratedGpuWatts.IsAvailable ? cpuPwr.IntegratedGpuWatts.Value.ToString("F1") + " W" : "--")} • Source: Windows Energy Meter"
            : "Windows RAPL Energy Meter (hardware-measured, zero kernel drivers)";

        DashCpuWattsChart.SetData(_controller.History.GetSamples().Select(s => s.CpuPackageWatts).ToList());

        PwLevel1Toggle.IsChecked = level1;
        PwAutoHzToggle.IsChecked = cfg.AutoSwitchRefreshRate;
        if (!PwStrategyCombo.IsDropDownOpen)
        {
            foreach (ComboBoxItem item in PwStrategyCombo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), cfg.PowerStrategy.ToString(), StringComparison.Ordinal))
                {
                    PwStrategyCombo.SelectedItem = item;
                    break;
                }
            }
        }

        ProfileId? active = dec.TargetVerified ? dec.VerifiedProfile : null;
        var profKey = (level1, active);
        if (_lastProfilesKey != profKey)
        {
            BuildProfilesPanel(level1, active);
            _lastProfilesKey = profKey;
        }
    }

    private void RefreshGpuPage(AppConfig cfg, SystemInventory inv, TelemetrySnapshot snap, bool level1)
    {
        GpuAllowRegToggle.IsChecked = cfg.AllowRegistryGpuPreferences;

        IReadOnlyList<GpuAdapterInfo> gpus = snap.Gpus.Count > 0 ? snap.Gpus : inv.Gpus;
        string adapterKey = string.Join("|", gpus.Select(g =>
            $"{g.Name}:{g.PowerState}:{g.HasAttachedDisplay}:{g.AttachedDisplays.Count}:{g.UtilizationPercent:F0}:{g.PowerWatts:F1}:{g.PowerPercent:F0}:{g.TemperatureC}:{g.DedicatedVramUsedMb:F0}:{string.Join(",", g.ActiveVramProcesses ?? Array.Empty<string>())}"));
        if (!string.Equals(adapterKey, _lastGpuAdaptersKey, StringComparison.Ordinal))
        {
            BuildGpuAdaptersPanel(gpus);
            _lastGpuAdaptersKey = adapterKey;
        }

        bool canEdit = level1 && cfg.AllowRegistryGpuPreferences;
        GpuOptimizeEverydayBtn.IsEnabled = canEdit;
        var appsKey = (canEdit, _controller.InventoryVersion);
        if (_lastGpuAppsKey != appsKey && !HasOpenComboBox(GpuAppsListPanel))
        {
            BuildGpuAppsPanel(inv.GpuPreferences, canEdit);
            _lastGpuAppsKey = appsKey;
        }
    }

    private void RefreshBatteryPage(AppConfig cfg, TelemetrySnapshot snap, bool level1)
    {
        Brush green = (Brush)FindResource("PbSuccessBrush");
        Brush red = (Brush)FindResource("PbErrorBrush");
        Brush amber = (Brush)FindResource("PbWarningBrush");

        BatterySnapshot bat = snap.Battery;
        BatPagePctHeader.Text = bat.ChargePercent.IsAvailable ? $"{bat.ChargePercent.Value}%" : "--%";
        BatPageFlowHeader.Text = bat.DirectionUncertain ? "Direction uncertain" : bat.SignedRateMw.IsAvailable ? FormatSignedW(bat.SignedRateMw.Value / 1000.0) : "-- W";
        if (bat.ChargePercent.IsAvailable)
        {
            BatPagePctHeader.Foreground = bat.ChargePercent.Value <= 20 ? red : bat.ChargePercent.Value <= 35 ? amber : green;
        }

        var samples = _controller.History.GetSamples();
        BatPctChart.SetData(samples.Select(s => s.BatteryPercent).ToList());
        BatRecentFlow.Text = RecentFlowText();
        BatPowerChart.SetData(samples.Select(s => s.SignedBatteryWatts).ToList());

        BatCareCard.Visibility = Visibility.Collapsed;

        BuildBatteryDetailsPanel(bat, snap.CpuPower, snap.Thermal);
    }

    private void RefreshDiagnosticsPage(AppConfig cfg, SystemInventory inv)
    {
        long invVer = _controller.InventoryVersion;
        var capsKey = (cfg.AccessLevel, invVer);
        if (_lastCapsKey != capsKey)
        {
            BuildCapabilitiesPanel(_controller.Capabilities);
            _lastCapsKey = capsKey;
        }

        if (_lastConflictsVersion != invVer)
        {
            BuildConflictsPanel(inv.Conflicts);
            _lastConflictsVersion = invVer;
        }

        var journal = _controller.CachedJournal;
        JournalSummaryText.Text =
            $"Journal read status: {_controller.CachedJournalStatus} • Original Windows power plan: {journal.OriginalActiveSchemeName ?? "None (untouched)"}\n" +
            $"Recorded changes: {journal.HasAnyRecordedChanges} • Pending: {journal.HasPendingTransaction} • Manual fan obligation: {journal.HasFanSafetyObligation} • Legacy ambiguous: {journal.HasLegacyAmbiguousPending}";
        AuditLogText.Text = string.Join("\n", _controller.Host.SafeCore.GetRecentAuditEntries(20));
    }

    private void RefreshSettingsPage(AppConfig cfg, TelemetrySnapshot snap, bool level1)
    {
        SetUseWinAccentToggle.IsChecked = cfg.UseWindowsAccentColor;
        SetEcSensorsToggle.IsChecked = cfg.EnableReadOnlyEcSensors;
        SetNotifyToggle.IsChecked = cfg.NotifyOnChange;
        SetRestoreOnExitToggle.IsChecked = cfg.RestoreOnFullExit;
        SetStartupToggle.IsChecked = cfg.StartWithWindows;
        SetPersistLogsToggle.IsChecked = cfg.PersistDiagnosticLogs;

        bool verified029F = _controller.IsVerifiedBlade16Hid;
        SetOemHidToggle.IsChecked = cfg.AllowAuditedOemHidControls;
        SetOemHidToggle.IsEnabled = verified029F || cfg.AllowAuditedOemHidControls;
        SetOemHardwareStatusText.Text = !verified029F ? "Requires Razer Blade 16 (2023, PID 0x029F)."
            : !cfg.AllowAuditedOemHidControls ? "Read-only until you opt in. Enabling cooling also enables EC sensors."
            : !level1 ? "Turn on Power Control to use manual RPM and presets."
            : "Open Thermals & Fans for manual RPM, Auto and presets.";
        if (_controller.HasRazerOemCoexistenceWarning)
            SetOemHardwareStatusText.Text += " Avoid changing fan settings in Synapse at the same time.";
        SetOemLightingPanel.Visibility = Visibility.Collapsed;

        var crash = _controller.CachedCrashGuard;
        FingerprintStatusText.Text =
            $"Hardware/BIOS fingerprint: {(_controller.FingerprintValid ? "Verified" : "Changed — writes paused")}\n" +
            $"Crash guard unclean exits: {crash.ConsecutiveUncleanExits} / {PowerTray.Safety.CrashGuard.MaxUncleanExitsBeforeSafeMode}";
        ApproveFpButton.Visibility = _controller.FingerprintValid ? Visibility.Collapsed : Visibility.Visible;

        SetVersionBadgeText.Text = $"Installed version: v{AppVersionInfo.Current}";
        SetAutoCheckUpdatesToggle.IsChecked = cfg.AutoCheckForUpdates;

        bool checking = _controller.IsCheckingForUpdates;
        bool applying = _controller.IsApplyingUpdate;
        UpdateCheckResult? upd = _controller.LatestUpdate;
        bool hasDownloadableUpdate = upd is { Status: UpdateCheckStatus.UpdateAvailable };
        bool canSelfApply = hasDownloadableUpdate &&
                            ReleaseUpdateService.IsCryptographicAuthenticityConfigured &&
                            upd!.SignatureAsset is not null &&
                            (upd.PortableZipAsset is not null || upd.SetupExeAsset is not null);
        bool safetyBlocked = _controller.FanStatus.NeedsSupervision ||
                             _controller.CachedJournal.HasFanSafetyObligation ||
                             _controller.CachedJournal.HasAnyPendingResource;

        BtnCheckUpdates.IsEnabled = !checking && !applying;
        BtnCheckUpdates.Content = checking ? "Checking…" : "Check for updates";

        if (canSelfApply)
        {
            BtnApplyUpdate.Visibility = Visibility.Visible;
            BtnApplyUpdate.IsEnabled = !applying && !checking && !safetyBlocked;
            BtnApplyUpdate.Content = applying ? "Updating…" : $"Download & Update to v{upd!.LatestVersion}";
            BtnApplyUpdate.ToolTip = safetyBlocked
                ? "Return fans to OEM Auto and resolve pending restore changes before updating."
                : "Verifies detached ECDSA signature + SHA-256 checksum, then installs and restarts.";
        }
        else if (hasDownloadableUpdate)
        {
            BtnApplyUpdate.Visibility = Visibility.Visible;
            BtnApplyUpdate.IsEnabled = !checking && !applying;
            BtnApplyUpdate.Content = $"Download v{upd!.LatestVersion} on GitHub…";
            BtnApplyUpdate.ToolTip = "Automatic in-app install is disabled until releases are cryptographically signed. Download from GitHub Releases and verify SHA256SUMS.txt.";
        }
        else
        {
            BtnApplyUpdate.Visibility = Visibility.Collapsed;
        }

        string? updMsg = _controller.UpdateStatusMessage;
        SetUpdateStatusText.Text = !string.IsNullOrWhiteSpace(updMsg)
            ? updMsg
            : cfg.AutoCheckForUpdates
                ? "Automatic check enabled (runs when opening panel or Settings, max once every 6 hours)."
                : "Manual mode: click 'Check for updates' to query GitHub Releases.";
        SetUpdateStatusText.Foreground = upd?.Status switch
        {
            UpdateCheckStatus.UpdateAvailable => (Brush)FindResource("PbSuccessBrush"),
            UpdateCheckStatus.Error => (Brush)FindResource("PbErrorBrush"),
            _ => (Brush)FindResource("PbTextSecondary"),
        };

        if (upd is { Status: UpdateCheckStatus.UpdateAvailable } && !string.IsNullOrWhiteSpace(upd.ReleaseNotes))
        {
            SetUpdateNotesBorder.Visibility = Visibility.Visible;
            SetUpdateNotesText.Text = upd.ReleaseNotes.Trim();
        }
        else
        {
            SetUpdateNotesBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPerformanceClick(object sender, RoutedEventArgs e) => _controller.SelectProfile(ProfileId.Performance);

    private string RecentFlowText()
    {
        var trend = _controller.History.RecentTrend();
        if (trend.NetWatts is not double watts || trend.FlowSeconds < 15)
            return "Collecting recent battery flow for this connection…";
        string direction = Math.Abs(watts) < 0.2 ? "near neutral" : watts > 0 ? "charging" : "discharging";
        return $"Battery flow  ·  {watts:+0.0;-0.0;0.0} W average over {trend.FlowSeconds:F0} s  ·  {direction}";
    }

    private void UpdateGpuResidencyBar()
    {
        var (_, _, sleepPct, seconds) = _controller.History.RecentTrend();
        if (sleepPct.HasValue)
        {
            OvGpuResidencyText.Text = $"GPU asleep (D3) for {sleepPct.Value:F0}% of {seconds:F0} s observed";
            double parentWidth = GpuSleepBarHost.ActualWidth;
            GpuSleepBarFill.Width = parentWidth > 0 ? Math.Clamp(parentWidth * (sleepPct.Value / 100.0), 0, parentWidth) : 0;
        }
        else
        {
            OvGpuResidencyText.Text = "Collecting recent GPU sleep time…";
            GpuSleepBarFill.Width = 0;
        }
    }

    private void ApplyChartThemes()
    {
        Brush grid = (Brush)FindResource("PbChartGrid");
        Brush bg = (Brush)FindResource("PbChartBg");
        Brush pos = (Brush)FindResource("PbSuccessBrush");
        Brush posFill = (Brush)FindResource("PbSuccessFillBrush");
        Brush neg = (Brush)FindResource("PbErrorBrush");
        Brush negFill = (Brush)FindResource("PbErrorFillBrush");

        foreach (SparklineChart chart in new[] { DashPowerChart, BatPowerChart })
        {
            chart.ChartBackground = bg;
            chart.GridBrush = grid;
            chart.PositiveBrush = pos;
            chart.PositiveFillBrush = posFill;
            chart.NegativeBrush = neg;
            chart.NegativeFillBrush = negFill;
        }

        foreach (SparklineChart chart in new[] { DashBatPctChart, BatPctChart })
        {
            chart.ChartBackground = bg;
            chart.GridBrush = grid;
            chart.StrokeBrush = pos;
            chart.FillBrush = posFill;
        }

        Brush accent = (Brush)FindResource("PbAccentBrush");
        Brush accentFill = (Brush)FindResource("PbAccentFillBrush");
        DashCpuChart.ChartBackground = bg;
        DashCpuChart.GridBrush = grid;
        DashCpuChart.StrokeBrush = accent;
        DashCpuChart.FillBrush = accentFill;

        DashCpuWattsChart.ChartBackground = bg;
        DashCpuWattsChart.GridBrush = grid;
        DashCpuWattsChart.StrokeBrush = accent;
        DashCpuWattsChart.FillBrush = accentFill;

        DashRamChart.ChartBackground = bg;
        DashRamChart.GridBrush = grid;
        DashRamChart.StrokeBrush = (Brush)FindResource("PbRamBrush");
        DashRamChart.FillBrush = (Brush)FindResource("PbRamFillBrush");

        DashCpuTempChart.ChartBackground = bg;
        DashCpuTempChart.GridBrush = grid;
        DashCpuTempChart.StrokeBrush = (Brush)FindResource("PbThermalBrush");
        DashCpuTempChart.FillBrush = (Brush)FindResource("PbThermalFillBrush");

        DashGpuTempChart.ChartBackground = bg;
        DashGpuTempChart.GridBrush = grid;
        DashGpuTempChart.StrokeBrush = pos;
        DashGpuTempChart.FillBrush = posFill;

        DashFanChart.ChartBackground = bg;
        DashFanChart.GridBrush = grid;
        DashFanChart.StrokeBrush = (Brush)FindResource("PbFanBrush");
        DashFanChart.FillBrush = (Brush)FindResource("PbFanFillBrush");
    }

    private void BuildProfilesPanel(bool level1, ProfileId? active)
    {
        ProfilesListPanel.Children.Clear();
        foreach (ProfilePolicy p in ProfileCatalog.DefaultPolicies.Values)
        {
            var card = new Border { Style = (Style)FindResource("PbCard"), Margin = new Thickness(0, 0, 0, 9), Padding = new Thickness(15, 11, 15, 11) };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            stack.Children.Add(new TextBlock { Text = p.DisplayName, FontSize = 13, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(new TextBlock { Text = p.Summary, FontSize = 11.5, Foreground = (Brush)FindResource("PbTextSecondary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 3) });
            stack.Children.Add(new TextBlock { Text = $"EPP {p.EppPercent} • Boost: {p.BoostMode} ({p.BoostPolicyPercent}) • PCIe ASPM: {p.PcieAspm}", FontSize = 10.5, Foreground = (Brush)FindResource("PbTextMuted") });

            bool isActive = level1 && p.Id == active;
            var btn = new Button
            {
                Content = isActive ? "Active" : "Apply",
                Style = (Style)FindResource(isActive ? "PbAccentButton" : "PbButton"),
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = level1,
                Tag = p.Id,
                MinWidth = 78,
            };
            btn.Click += (_, _) => _controller.SelectProfile(p.Id);
            Grid.SetColumn(btn, 1);

            grid.Children.Add(stack);
            grid.Children.Add(btn);
            card.Child = grid;
            ProfilesListPanel.Children.Add(card);
        }
    }

    private void BuildGpuAdaptersPanel(IReadOnlyList<GpuAdapterInfo> gpus)
    {
        GpuAdaptersPanel.Children.Clear();
        foreach (GpuAdapterInfo g in gpus)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            string liveHeadline = g.UtilizationPercent.HasValue
                ? $"{g.Name}  •  {FormatGpuState(g.PowerState)} ({g.UtilizationPercent.Value:F0}%)"
                : $"{g.Name}  •  {FormatGpuState(g.PowerState)}";
            sp.Children.Add(new TextBlock { Text = liveHeadline, FontSize = 12.5, FontWeight = FontWeights.SemiBold });

            string pwrSeg = g.PowerWatts.HasValue
                ? (g.PowerLimitWatts is > 0 && g.PowerPercent.HasValue
                    ? $" • {g.PowerWatts.Value:F1}/{g.PowerLimitWatts.Value:F0} W ({g.PowerPercent.Value:F0}%)"
                    : $" • {g.PowerWatts.Value:F1} W")
                : "";
            string tempSeg = g.TemperatureC.HasValue ? $" • {g.TemperatureC.Value}°C" : "";
            string vramSeg = g.DedicatedVramUsedMb.HasValue
                ? $" • VRAM {GpuActivityClassifier.FormatVramCompact(g.DedicatedVramUsedMb.Value, g.DedicatedVramTotalMb)}"
                : "";
            sp.Children.Add(new TextBlock
            {
                Text = $"Driver {g.DriverVersion}{pwrSeg}{tempSeg}{vramSeg} • {(g.HasAttachedDisplay ? "Attached display: " + string.Join(", ", g.AttachedDisplays) : "No attached display detected")}",
                FontSize = 11,
                Foreground = (Brush)FindResource("PbTextSecondary"),
                TextWrapping = TextWrapping.Wrap,
            });

            if (g.ActiveVramProcesses is { Count: > 0 })
            {
                sp.Children.Add(new TextBlock
                {
                    Text = $"Processes holding VRAM: {string.Join(", ", g.ActiveVramProcesses)}",
                    FontSize = 11,
                    Foreground = (Brush)FindResource("PbWarningBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                });
            }

            GpuAdaptersPanel.Children.Add(sp);
        }
    }

    private void BuildGpuAppsPanel(IReadOnlyList<GpuPreferenceEntry> apps, bool canEdit)
    {
        GpuAppsListPanel.Children.Clear();
        if (apps.Count == 0)
        {
            GpuAppsListPanel.Children.Add(new TextBlock { Text = "No known Win32 app preferences found yet.", FontSize = 11.5, Foreground = (Brush)FindResource("PbTextMuted") });
            return;
        }

        var nameCounts = apps
            .GroupBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        foreach (GpuPreferenceEntry entry in apps)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(188) });

            string title = entry.DisplayName;
            if (nameCounts.GetValueOrDefault(entry.DisplayName) > 1)
            {
                string? folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(entry.ExecutablePath));
                if (!string.IsNullOrWhiteSpace(folder))
                {
                    title += $" ({folder})";
                }
            }

            var sp = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
            sp.Children.Add(new TextBlock { Text = title + (entry.IsRecommendedIntegrated ? "  (iGPU recommended)" : ""), FontSize = 12, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = DiagnosticsRedactor.RedactPath(entry.ExecutablePath), FontSize = 10, Foreground = (Brush)FindResource("PbTextMuted"), TextTrimming = TextTrimming.CharacterEllipsis });

            var cb = new ComboBox { Style = (Style)FindResource("PbComboBox"), IsEnabled = canEdit, VerticalAlignment = VerticalAlignment.Center };
            cb.Items.Add(new ComboBoxItem { Content = "Let Windows decide", Tag = GpuPreferenceMode.LetWindowsDecide });
            cb.Items.Add(new ComboBoxItem { Content = "Power saving (iGPU)", Tag = GpuPreferenceMode.PowerSavingIntegrated });
            cb.Items.Add(new ComboBoxItem { Content = "High performance (dGPU)", Tag = GpuPreferenceMode.HighPerformanceDiscrete });
            cb.SelectedIndex = (int)entry.Mode;
            cb.SelectionChanged += (_, _) =>
            {
                if (_updatingUi || !canEdit || cb.SelectedItem is not ComboBoxItem sel || sel.Tag is not GpuPreferenceMode m) return;
                _controller.SetGpuPreference(entry.ExecutablePath, m);
            };
            Grid.SetColumn(cb, 1);

            grid.Children.Add(sp);
            grid.Children.Add(cb);
            GpuAppsListPanel.Children.Add(grid);
        }
    }

    private void BuildBatteryDetailsPanel(BatterySnapshot b, CpuPowerSnapshot cpuPwr, ThermalFanSnapshot th)
    {
        PowerPresentation pp = _controller.GetPowerPresentation();
        BatteryDetailsPanel.Children.Clear();
        AddKvRow(BatteryDetailsPanel, "Charge", pp.BatteryPercent.HasValue ? $"{pp.BatteryPercent.Value}%" : "Unknown");
        AddKvRow(BatteryDetailsPanel, "Power source", $"{pp.SourceHeadline} — {pp.SourceDetail}");
        AddKvRow(BatteryDetailsPanel, "Battery net flow", pp.BatteryRateText == "—" ? pp.BatteryLabel : $"{pp.BatteryRateText} ({pp.BatteryLabel})");
        AddKvRow(BatteryDetailsPanel, "Expected adapter (hint)", PowerPresentationBuilder.FormatExpectedAdapterLabel(pp.ExpectedAdapter));
        foreach (PowerEvidenceRow row in pp.EvidenceRows.Where(r => r.Label is "Active PD contract (V × A)" or "Measured wall input" or "EC charger class (0x078c)" or "Partial estimate from CPU and battery"))
        {
            AddKvRow(BatteryDetailsPanel, row.Label, $"{row.Value} — {row.Detail}");
        }
        AddKvRow(BatteryDetailsPanel, "Next step", pp.RecommendedNextStep);
        AddKvRow(BatteryDetailsPanel, "Voltage", b.VoltageMv.IsAvailable ? $"{b.VoltageMv.Value / 1000.0:F2} V ({b.VoltageMv.Value} mV)" : "Unknown");
        AddKvRow(BatteryDetailsPanel, "Current / Full / Design", $"{(b.CurrentCapacityMwh.IsAvailable ? b.CurrentCapacityMwh.Value.ToString() : "?")} / {(b.FullChargeCapacityMwh.IsAvailable ? b.FullChargeCapacityMwh.Value.ToString() : "?")} / {(b.DesignCapacityMwh.IsAvailable ? b.DesignCapacityMwh.Value.ToString() : "?")} mWh");
        AddKvRow(BatteryDetailsPanel, "Estimated battery health", b.HealthPercent.IsAvailable ? $"{b.HealthPercent.Value:F1}% (battery-reported estimate)" : "Unknown");
        if (b.EstimatedRuntimeMinutes.IsAvailable)
        {
            int mins = b.EstimatedRuntimeMinutes.Value;
            AddKvRow(BatteryDetailsPanel, "Estimated time remaining", $"{mins / 60}h {mins % 60}m");
        }
    }

    private void BuildCapabilitiesPanel(IReadOnlyList<CapabilityEntry> caps)
    {
        CapabilitiesPanel.Children.Clear();
        foreach (CapabilityEntry c in caps)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            sp.Children.Add(new TextBlock { Text = $"{c.Name}  —  {c.State}", FontSize = 12, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(new TextBlock { Text = c.Reason, FontSize = 11, Foreground = (Brush)FindResource("PbTextSecondary"), TextWrapping = TextWrapping.Wrap });
            CapabilitiesPanel.Children.Add(sp);
        }
    }

    private void BuildConflictsPanel(IReadOnlyList<ConflictEntry> conflicts)
    {
        ConflictsPanel.Children.Clear();
        if (conflicts.Count == 0)
        {
            ConflictsPanel.Children.Add(new TextBlock { Text = "No competing controllers or Razer services detected.", FontSize = 11.5, Foreground = (Brush)FindResource("PbTextSecondary") });
            return;
        }
        foreach (ConflictEntry c in conflicts)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            sp.Children.Add(new TextBlock { Text = $"{c.Name} ({c.Kind})", FontSize = 11.5, FontWeight = FontWeights.Medium });
            sp.Children.Add(new TextBlock { Text = c.Impact, FontSize = 10.5, Foreground = (Brush)FindResource("PbTextMuted"), TextWrapping = TextWrapping.Wrap });
            ConflictsPanel.Children.Add(sp);
        }
    }

    private void AddKvRow(StackPanel parent, string label, string value)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(206) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = (Brush)FindResource("PbTextMuted") });
        var v = new TextBlock { Text = value, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        parent.Children.Add(g);
    }

    private void StyleChip(Button btn, bool isActive)
    {
        btn.Style = (Style)FindResource(isActive ? "PbChipButtonActive" : "PbChipButton");
    }

    private static bool HasOpenComboBox(Panel panel)
    {
        foreach (UIElement child in panel.Children)
        {
            if (child is ComboBox cb && cb.IsDropDownOpen) return true;
            if (child is Panel p && HasOpenComboBox(p)) return true;
        }
        return false;
    }

    private static string FormatGpuState(GpuPowerState state) => state switch
    {
        GpuPowerState.SleepingD3 => "Sleeping (D3)",
        GpuPowerState.AwakeD0Idle => "Awake (D0)",
        GpuPowerState.AwakeD0Active => "Active (D0)",
        GpuPowerState.DisplayRequired => "External Display",
        _ => "Unknown",
    };

    private static string FormatSignedW(double w) =>
        Math.Abs(w) < 0.05 ? "0.0 W" : w > 0 ? $"+{w:F1} W" : $"{w:F1} W";

    private static string FormatRateShort(BatterySnapshot b)
    {
        if (b.DirectionUncertain) return "Direction uncertain";
        if (!b.SignedRateMw.IsAvailable)
        {
            return b.IsOnAcPower.IsAvailable && b.IsOnAcPower.Value ? "AC online (rate unknown)" : "Unknown";
        }
        double w = b.SignedRateMw.Value / 1000.0;
        if (Math.Abs(w) < 0.05) return "0.0 W (no net change)";
        return w > 0 ? $"▲ +{w:F1} W charging" : $"▼ {w:F1} W discharging";
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _controller.RefreshFullInventory();
    private void OnOpenSettingsFromBannerClick(object sender, RoutedEventArgs e) => SelectTab(6);

    private void OnLevel1ToggleClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetAccessLevel(PwLevel1Toggle.IsChecked == true ? AccessLevel.Level1WindowsSafe : AccessLevel.Level0Monitoring);
    }

    private void OnStrategyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || PwStrategyCombo.SelectedItem is not ComboBoxItem item) return;
        if (Enum.TryParse(item.Tag?.ToString(), out PowerControlStrategy s))
        {
            _controller.SetPowerStrategy(s);
        }
    }

    private void OnAutoHzClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetAutoRefreshRate(PwAutoHzToggle.IsChecked == true);
    }

    private void OnAllowRegGpuClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetAllowRegistryGpuPrefs(GpuAllowRegToggle.IsChecked == true);
    }

    private void OnUseWinAccentClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetUseWindowsAccentColor(SetUseWinAccentToggle.IsChecked == true);
    }

    private void OnEcSensorsToggleClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetEnableReadOnlyEcSensors(SetEcSensorsToggle.IsChecked == true);
    }

    private void OnOemHidToggleClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetAllowAuditedOemHidControls(SetOemHidToggle.IsChecked == true);
    }

    private void OnNotifyToggleClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetNotifyOnChange(SetNotifyToggle.IsChecked == true);
    }

    private void OnRestoreOnExitClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetRestoreOnExit(SetRestoreOnExitToggle.IsChecked == true);
    }

    private void OnStartupClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetStartWithWindows(SetStartupToggle.IsChecked == true);
    }

    private void OnPersistLogsClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetPersistDiagnosticLogs(SetPersistLogsToggle.IsChecked == true);
    }

    private readonly List<System.Windows.Controls.TextBox> _pointInputs = new();
    private FanCurves? _curveDraft;
    private bool _curveAllowed;
    private bool _loadingPoints;

    private void BuildCurveEditor()
    {
        for (int i = 0; i < FanCurves.PointCount; i++)
        {
            foreach (string column in new[] { "CPU Celsius", "CPU RPM", "GPU Celsius", "GPU RPM" })
            {
                var input = new System.Windows.Controls.TextBox();
                System.Windows.Automation.AutomationProperties.SetName(input, $"{column}, point {i + 1}");
                input.TextChanged += (_, _) => { if (!_loadingPoints) PreviewCurve(); };
                _pointInputs.Add(input);
                CurvePoints.Children.Add(input);
            }
        }
        CurvePlot.SizeChanged += (_, _) => DrawCurve();
        LoadPoints(_controller.Config.CoolingCurves);
    }

    private void LoadPoints(FanCurves curves)
    {
        _loadingPoints = true;
        for (int i = 0; i < FanCurves.PointCount; i++)
        {
            _pointInputs[4 * i].Text = curves.Cpu[i].Celsius.ToString();
            _pointInputs[4 * i + 1].Text = curves.Cpu[i].Rpm.ToString();
            _pointInputs[4 * i + 2].Text = curves.Gpu[i].Celsius.ToString();
            _pointInputs[4 * i + 3].Text = curves.Gpu[i].Rpm.ToString();
        }
        _loadingPoints = false;
        PreviewCurve();
    }

    private void PreviewCurve()
    {
        int Read(int index) => int.TryParse(_pointInputs[index].Text, out int n) ? n : 0;
        FanCurvePoint PointAt(int index) => new(Read(index), Read(index + 1));
        var indices = Enumerable.Range(0, FanCurves.PointCount);
        var candidate = new FanCurves([.. indices.Select(i => PointAt(4 * i))],
            [.. indices.Select(i => PointAt(4 * i + 2))]);
        string? error = candidate.ValidationError();
        _curveDraft = error == null ? candidate : null;
        CurveHint.Text = error ?? "Use steps of 100 RPM. Power Tray requests Auto at 82 °C CPU, 78 °C GPU or on missing readings. Restart curves manually after Auto or exit.";
        StartCurveButton.IsEnabled = _curveAllowed && error == null;
        DrawCurve();
    }

    private void DrawCurve()
    {
        System.Windows.Media.PointCollection Line(IEnumerable<FanCurvePoint> points, int limit)
        {
            var line = new System.Windows.Media.PointCollection();
            double width = Math.Max(0, CurvePlot.ActualWidth - 4);
            double height = Math.Max(0, CurvePlot.ActualHeight - 4);
            void Add(int c, int rpm) => line.Add(new System.Windows.Point(
                2 + width * c / FanCurves.CpuReleaseC, 2 + height * (5000 - rpm) / 3000));
            Add(0, points.First().Rpm);
            foreach (var point in points) Add(point.Celsius, point.Rpm);
            Add(limit, points.Last().Rpm);
            return line;
        }
        CpuCurveLine.Points = _curveDraft == null ? new() : Line(_curveDraft.Cpu, FanCurves.CpuReleaseC);
        GpuCurveLine.Points = _curveDraft == null ? new() : Line(_curveDraft.Gpu, FanCurves.GpuReleaseC);
    }

    private void OnResetCurve(object sender, RoutedEventArgs e) => LoadPoints(FanCurves.Default);

    private void OnStartCurve(object sender, RoutedEventArgs e)
    {
        if (_curveAllowed && _curveDraft != null) _controller.StartDynamicCooling(_curveDraft);
    }

    private void OnDashFanPresetClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not Button btn) return;
        string? tag = btn.Tag?.ToString();
        if (string.Equals(tag, "auto", StringComparison.OrdinalIgnoreCase))
        {
            _controller.SetOemFanAuto();
        }
        else if (int.TryParse(tag, out int rpm))
        {
            _controller.SetOemFanManualRpm(rpm);
        }
    }

    // Preview-only slider: ZERO HID writes until Apply is clicked!
    private void OnDashFanSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi || DashFanSliderValueText is null) return;
        int rpm = (int)(Math.Round(e.NewValue / 100.0) * 100);
        DashFanSliderValueText.Text = $"{rpm:N0} RPM (preview)";
        _isDraggingDashFanSlider = true;
    }

    private void OnDashApplyFanRpmClick(object sender, RoutedEventArgs e)
    {
        int rpm = Math.Clamp((int)(Math.Round(DashFanSlider.Value / 100.0) * 100), RazerEcProtocol.Blade16MinManualRpm, RazerEcProtocol.Blade16MaxManualRpm);
        _isDraggingDashFanSlider = false;
        _controller.SetOemFanManualRpm(rpm);
    }

    private void OnOpenCableCompareClick(object sender, RoutedEventArgs e)
    {
        var win = new CableCompareWindow(_controller) { Owner = this };
        win.Show();
    }

    private void OnDashOemPresetClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not Button btn) return;
        if (Enum.TryParse(btn.Tag?.ToString(), out RazerSafePerfPreset preset))
        {
            _controller.SetOemPerfPreset(preset);
        }
    }

    private void OnBatCarePresetClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not Button btn) return;
        if (int.TryParse(btn.Tag?.ToString(), out int pct))
        {
            _controller.SetOemBatteryChargeLimit(pct);
        }
    }

    private void OnBatCareSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi || BatCareSliderValText is null) return;
        int pct = (int)Math.Round(e.NewValue);
        BatCareSliderValText.Text = pct == 100 ? "100% (Off)" : $"{pct}%";
    }

    private void OnBatCareDragStarted(object sender, DragStartedEventArgs e) => _isDraggingBatCareSlider = true;
    private void OnBatCareDragCompleted(object sender, DragCompletedEventArgs e) { _isDraggingBatCareSlider = false; CommitBatCareSlider(); }
    private void OnBatCareMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingBatCareSlider && !_updatingUi)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (!_isDraggingBatCareSlider && !_updatingUi) CommitBatCareSlider();
            });
        }
    }
    private void OnBatCareKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            CommitBatCareSlider();
        }
    }
    private void CommitBatCareSlider()
    {
        int pct = Math.Clamp((int)Math.Round(BatCareSlider.Value), RazerEcProtocol.BatteryCareMinPercent, RazerEcProtocol.BatteryCareMaxPercent);
        _controller.SetOemBatteryChargeLimit(pct);
    }

    private void OnSetKbdSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi || SetKbdValText is null) return;
        SetKbdValText.Text = $"{(int)Math.Round(e.NewValue)}%";
    }

    private void OnSetKbdDragStarted(object sender, DragStartedEventArgs e) => _isDraggingSetKbdSlider = true;
    private void OnSetKbdDragCompleted(object sender, DragCompletedEventArgs e) { _isDraggingSetKbdSlider = false; CommitSetKbdSlider(); }
    private void OnSetKbdMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSetKbdSlider && !_updatingUi)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (!_isDraggingSetKbdSlider && !_updatingUi) CommitSetKbdSlider();
            });
        }
    }
    private void OnSetKbdKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            CommitSetKbdSlider();
        }
    }
    private void CommitSetKbdSlider()
    {
        int pct = Math.Clamp((int)Math.Round(SetKbdSlider.Value), 0, 100);
        _controller.SetOemKeyboardBrightness(pct);
    }

    private void OnSetLidLogoClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetOemLidLogoPower(SetLidLogoToggle.IsChecked == true);
    }

    private void OnOpenWinGraphicsClick(object sender, RoutedEventArgs e) => _controller.OpenWindowsGraphicsSettings();
    private void OnOptimizeEverydayGpuClick(object sender, RoutedEventArgs e) => _controller.OptimizeEverydayGpuApps();
    private void OnApproveFpClick(object sender, RoutedEventArgs e) => _controller.ApproveCurrentFingerprint();
    private void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        var dlg = new RestorePreviewDialog(
            _controller.GetRecordedChangeDescriptions(),
            _controller.CachedJournalStatus,
            _controller.FanStatus.NeedsSupervision)
        {
            Owner = this,
        };
        dlg.ShowDialog();
        if (dlg.Confirmed)
        {
            _controller.RestoreOemSettings();
        }
    }
    private void OnOpenLogsFolderClick(object sender, RoutedEventArgs e) => _controller.OpenLogsFolder();
    private void OnCheckReleasesClick(object sender, RoutedEventArgs e) => _controller.OpenReleasesPage();
    private void OnSidebarVersionClick(object sender, RoutedEventArgs e) => SelectTab(6);
    private void OnAutoCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetAutoCheckForUpdates(SetAutoCheckUpdatesToggle.IsChecked == true);
    }
    private void OnCheckUpdatesClick(object sender, RoutedEventArgs e) => _controller.CheckForUpdatesAsync(isAutomatic: false);
    private void OnApplyUpdateClick(object sender, RoutedEventArgs e) => _controller.ApplyAvailableUpdateAsync();
    private void OnExportDiagnosticsClick(object sender, RoutedEventArgs e) => _controller.ExportRedactedDiagnosticsToFile();
}
