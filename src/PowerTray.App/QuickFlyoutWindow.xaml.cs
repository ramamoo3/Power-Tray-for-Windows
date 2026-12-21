using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PowerTray.Core;
using PowerTray.Safety;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using DrawingPoint = System.Drawing.Point;
using FormsScreen = System.Windows.Forms.Screen;

namespace PowerTray.App;

public partial class QuickFlyoutWindow : Window
{
    private enum TaskbarEdge
    {
        Bottom,
        Top,
        Left,
        Right,
    }

    private readonly AppController _controller;
    private readonly Action<int> _openDashboardTab;
    private readonly Action _onHidden;
    private readonly Action _promptRestoreChanges;

    private bool _updatingUi;
    private bool _whyExpanded;
    private bool _fanPreviewDirty;
    private bool _chartThemeApplied;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private Rect? _anchoredWorkAreaDip;
    private System.Windows.Point _anchorPointDip;
    private TaskbarEdge _anchorEdge = TaskbarEdge.Bottom;
    private bool _reanchoring;
    private (int[] Rates, int CurrentHz, bool Enabled)? _lastHzChipsState;

    internal QuickFlyoutWindow(
        AppController controller,
        Action<int> openDashboardTab,
        Action onHidden,
        Action promptRestoreChanges)
    {
        _controller = controller;
        _openDashboardTab = openDashboardTab;
        _onHidden = onHidden;
        _promptRestoreChanges = promptRestoreChanges;

        InitializeComponent();

        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this, isFlyout: true);

        Loaded += (_, _) =>
        {
            if (!_chartThemeApplied)
            {
                ApplyChartTheme();
                _chartThemeApplied = true;
            }
            ReanchorToTaskbar();
        };

        SizeChanged += (_, _) =>
        {
            if (IsVisible && _anchoredWorkAreaDip.HasValue && !_reanchoring)
            {
                ReanchorToTaskbar();
            }
        };

        Deactivated += (_, _) =>
        {
            if (IsVisible)
            {
                _lastDeactivatedUtc = DateTime.UtcNow;
                Hide();
                _onHidden();
            }
        };

        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                if (_whyExpanded)
                {
                    _whyExpanded = false;
                    WhyDrawer.Visibility = Visibility.Collapsed;
                    BtnWhyReading.Content = "Why?";
                    args.Handled = true;
                }
                else
                {
                    Hide();
                    _onHidden();
                    args.Handled = true;
                }
            }
        };
    }

    public void OnThemeChanged()
    {
        ApplyChartTheme();
        _chartThemeApplied = true;
        _lastHzChipsState = null;
    }

    public bool WasHiddenByDeactivateRecently(TimeSpan window) =>
        (DateTime.UtcNow - _lastDeactivatedUtc) <= window;

    /// <summary>
    /// Anchors the flyout flush against the active monitor's taskbar edge (handles mixed DPI,
    /// negative secondary-monitor coordinates, and top/bottom/left/right taskbars).
    /// Always re-anchors on shrink or expand so the panel never floats mid-screen.
    /// </summary>
    public void PositionNearInvocationPoint(DrawingPoint invocationScreenPx)
    {
        FormsScreen screen = FormsScreen.FromPoint(invocationScreenPx);
        System.Drawing.Rectangle bPx = screen.Bounds;
        System.Drawing.Rectangle waPx = screen.WorkingArea;

        double scaleX = 1.0;
        double scaleY = 1.0;
        PresentationSource? src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget is not null)
        {
            Matrix m = src.CompositionTarget.TransformFromDevice;
            scaleX = m.M11;
            scaleY = m.M22;
        }
        else
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            if (dpi.DpiScaleX > 0) scaleX = 1.0 / dpi.DpiScaleX;
            if (dpi.DpiScaleY > 0) scaleY = 1.0 / dpi.DpiScaleY;
        }

        Rect waDip = new(
            waPx.Left * scaleX,
            waPx.Top * scaleY,
            waPx.Width * scaleX,
            waPx.Height * scaleY);

        _anchorEdge = waPx.Bottom < bPx.Bottom
            ? TaskbarEdge.Bottom
            : waPx.Top > bPx.Top
                ? TaskbarEdge.Top
                : waPx.Left > bPx.Left
                    ? TaskbarEdge.Left
                    : waPx.Right < bPx.Right
                        ? TaskbarEdge.Right
                        : TaskbarEdge.Bottom;

        _anchoredWorkAreaDip = waDip;
        _anchorPointDip = new System.Windows.Point(invocationScreenPx.X * scaleX, invocationScreenPx.Y * scaleY);

        // Cap middle scroll area only when the screen is shorter than the full panel (e.g. 1366x768 @ 100%).
        double reservedChromeDip = RecoveryBanner.Visibility == Visibility.Visible ? 186 : 138;
        RootScroll.MaxHeight = Math.Max(220, waDip.Height - reservedChromeDip);
        UpdateLayout();

        ReanchorToTaskbar();
    }

    private void ReanchorToTaskbar()
    {
        if (!_anchoredWorkAreaDip.HasValue) return;
        _reanchoring = true;
        try
        {
            Rect waDip = _anchoredWorkAreaDip.Value;
            double margin = 10.0;
            double edgePad = 8.0;

            double reservedChromeDip = RecoveryBanner.Visibility == Visibility.Visible ? 186 : 138;
            RootScroll.MaxHeight = Math.Max(220, waDip.Height - reservedChromeDip);

            double w = ActualWidth > 1 ? ActualWidth : Width;
            double h = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;

            double maxLeft = Math.Max(waDip.Left + edgePad, waDip.Right - w - edgePad);
            double maxTop = Math.Max(waDip.Top + edgePad, waDip.Bottom - h - edgePad);

            double targetLeft;
            double targetTop;

            switch (_anchorEdge)
            {
                case TaskbarEdge.Top:
                    targetLeft = Math.Clamp(_anchorPointDip.X - w / 2.0, waDip.Left + edgePad, maxLeft);
                    targetTop = Math.Min(waDip.Top + margin, maxTop);
                    break;
                case TaskbarEdge.Left:
                    targetLeft = Math.Min(waDip.Left + margin, maxLeft);
                    targetTop = Math.Clamp(_anchorPointDip.Y - h / 2.0, waDip.Top + edgePad, maxTop);
                    break;
                case TaskbarEdge.Right:
                    targetLeft = Math.Max(waDip.Left + edgePad, waDip.Right - w - margin);
                    targetTop = Math.Clamp(_anchorPointDip.Y - h / 2.0, waDip.Top + edgePad, maxTop);
                    break;
                default: // Bottom taskbar: ALWAYS stick flush to waDip.Bottom - h - margin on both grow & shrink!
                    targetLeft = Math.Clamp(_anchorPointDip.X - w / 2.0, waDip.Left + edgePad, maxLeft);
                    targetTop = Math.Max(waDip.Top + edgePad, waDip.Bottom - h - margin);
                    break;
            }

            Left = targetLeft;
            Top = targetTop;
        }
        finally
        {
            _reanchoring = false;
        }
    }

    public void RefreshView()
    {
        _updatingUi = true;
        try
        {
            if (!_chartThemeApplied)
            {
                ApplyChartTheme();
                _chartThemeApplied = true;
            }

            TrayViewState view = _controller.BuildTrayViewState();
            PowerPresentation pp = view.Power;
            AppConfig cfg = _controller.Config;
            TelemetrySnapshot snap = _controller.Snapshot;
            ThermalFanSnapshot th = snap.Thermal;
            bool level1 = view.IsLevel1Active;

            Brush green = (Brush)FindResource("PbSuccessBrush");
            Brush red = (Brush)FindResource("PbErrorBrush");
            Brush amber = (Brush)FindResource("PbWarningBrush");
            Brush accent = (Brush)FindResource("PbAccentBrush");
            Brush muted = (Brush)FindResource("PbTextMuted");
            Brush secondary = (Brush)FindResource("PbTextSecondary");
            Brush primary = (Brush)FindResource("PbTextPrimary");

            // Status pill
            StatusBadgeText.Text = view.StatusPillText;
            StatusBadgeDot.Fill = view.ShowRecoveryBanner
                ? red
                : view.ShowConstrainedBadgeOnIcon
                    ? amber
                    : level1
                        ? green
                        : muted;

            // High-priority sticky recovery banner
            if (view.ShowRecoveryBanner)
            {
                RecoveryBanner.Visibility = Visibility.Visible;
                RecoveryBannerText.Text = view.RecoveryBannerText;
                BtnRecoveryAction.Content = view.RecoveryBannerActionText;
                BtnRecoveryAction.Tag = view.RecoveryBannerIsFanRetry ? "fan" : "restore";
            }
            else
            {
                RecoveryBanner.Visibility = Visibility.Collapsed;
            }

            // 1. Hero Power Flow + live sparkline
            SourceHeadlineText.Text = pp.SourceHeadline;
            BatteryPctText.Text = pp.BatteryPercent.HasValue ? $" • {pp.BatteryPercent.Value}%" : "";
            BatteryLabelText.Text = pp.BatteryLabel;
            BatteryRateText.Text = pp.BatteryRateText;

            if (pp.IsStale || pp.FlowDirection == BatteryFlowDirection.Unavailable)
            {
                BatteryFlowArrow.Text = "●";
                BatteryFlowArrow.Foreground = muted;
                BatteryRateText.Foreground = muted;
                BatteryLabelText.Foreground = muted;
            }
            else if (pp.FlowDirection == BatteryFlowDirection.Uncertain)
            {
                BatteryFlowArrow.Text = "●";
                BatteryFlowArrow.Foreground = amber;
                BatteryRateText.Foreground = amber;
                BatteryLabelText.Foreground = amber;
            }
            else if (pp.FlowDirection == BatteryFlowDirection.Discharging)
            {
                BatteryFlowArrow.Text = "▼";
                BatteryFlowArrow.Foreground = red;
                BatteryRateText.Foreground = red;
                BatteryLabelText.Foreground = pp.IsOnAcPower == true ? red : secondary;
            }
            else if (pp.FlowDirection is BatteryFlowDirection.Charging or BatteryFlowDirection.AtChargeLimit)
            {
                BatteryFlowArrow.Text = "▲";
                BatteryFlowArrow.Foreground = green;
                BatteryRateText.Foreground = green;
                BatteryLabelText.Foreground = secondary;
            }
            else
            {
                BatteryFlowArrow.Text = "●";
                BatteryFlowArrow.Foreground = green;
                BatteryRateText.Foreground = primary;
                BatteryLabelText.Foreground = secondary;
            }

            SourceDetailText.Text = pp.SourceDetail;
            SourceDetailText.Foreground = pp.IsMismatchInformational ? amber : muted;

            PowerFlowBreakdown flowBreakdown = PowerPresentationBuilder.BuildFlowBreakdown(pp, snap);
            FlyoutPowerUseText.Text = flowBreakdown.ConsumptionText;
            FlyoutPowerInText.Text = flowBreakdown.InputText;
            FlyoutPowerBreakdownPanel.ToolTip = flowBreakdown.Tooltip;
            FlyoutPowerInText.Foreground = flowBreakdown.InputText.StartsWith("In: <Use", StringComparison.Ordinal)
                ? amber
                : pp.IsOnAcPower == true && pp.FlowDirection == BatteryFlowDirection.Charging
                    ? green
                    : secondary;

            if (_whyExpanded)
            {
                WhyDrawer.Visibility = Visibility.Visible;
                BtnWhyReading.Content = "Hide";
                WhyEvidenceList.ItemsSource = pp.EvidenceRows;
                WhyNextStepText.Text = pp.RecommendedNextStep;
            }
            else
            {
                WhyDrawer.Visibility = Visibility.Collapsed;
                BtnWhyReading.Content = "Why?";
            }

            // 2. Always-visible live sparklines (Power Flow, CPU, Memory)
            var samples = _controller.History.GetSamples();
            FlyoutPowerChart.SetData(samples.Select(s => s.SignedBatteryWatts).ToList());
            FlyoutCpuChart.SetData(samples.Select(s => s.CpuPercent).ToList());
            FlyoutRamChart.SetData(samples.Select(s => s.RamPercent).ToList());

            double? cpuPct = snap.CpuUtilizationPercent.IsAvailable ? snap.CpuUtilizationPercent.Value : null;
            double? cpuGhz = snap.CpuFrequency.EffectiveGhz.IsAvailable ? snap.CpuFrequency.EffectiveGhz.Value : null;
            double? cpuW = snap.CpuPower.PackageWatts.IsAvailable ? snap.CpuPower.PackageWatts.Value : null;
            DetailCpuStatsText.Text = $"{(cpuPct.HasValue ? $"{cpuPct.Value:F0}%" : "--%")} • {(cpuGhz.HasValue ? $"{cpuGhz.Value:F2} GHz" : "--")}{(cpuW.HasValue ? $" • {cpuW.Value:F0}W" : "")}";
            DetailRamStatsText.Text = snap.Memory.UsedGb.IsAvailable && snap.Memory.TotalGb.IsAvailable
                ? $"{snap.Memory.UsedGb.Value:F1} / {snap.Memory.TotalGb.Value:F0} GB"
                : "-- / -- GB";

            // 2b. Live dGPU (Usage + Power % + Temp) & VRAM graphs (zero extra polling when sleeping D3)
            GpuAdapterInfo? dgpu = snap.Gpus.FirstOrDefault(g => g.IsDiscrete);
            if (dgpu is null)
            {
                FlyoutGpuRow.Visibility = Visibility.Collapsed;
            }
            else
            {
                FlyoutGpuRow.Visibility = Visibility.Visible;
                TileGpuName.Text = ShortenGpuName(dgpu.Name);
                FlyoutGpuUsageChart.SetData(samples.Select(s => s.GpuUtilizationPercent).ToList());
                FlyoutGpuUsageChart.SetSecondaryData(samples.Select(s => s.GpuPowerPercent).ToList());
                FlyoutVramChart.SetData(samples.Select(s => s.GpuVramPercent).ToList());

                int? gpuTempDisplay = dgpu.TemperatureC ?? (th.GpuTempC.IsAvailable ? th.GpuTempC.Value : (int?)null);
                string tempTag = gpuTempDisplay.HasValue ? $"{gpuTempDisplay.Value}°C" : "--°C";

                if (dgpu.PowerState == GpuPowerState.SleepingD3)
                {
                    TileGpuDot.Fill = green;
                    DetailGpuUsageTempText.Text = $"0% • {tempTag}";
                    DetailGpuPowerText.Text = "Asleep (D3) • 0 W";
                    DetailVramStatsText.Text = dgpu.DedicatedVramTotalMb is > 0
                        ? $"0 / {GpuActivityClassifier.FormatVramCompact(dgpu.DedicatedVramTotalMb.Value, null)}"
                        : "0 MB";
                    DetailVramSubText.Text = "Asleep (D3) • 0% used";
                }
                else
                {
                    TileGpuDot.Fill = dgpu.PowerState switch
                    {
                        GpuPowerState.DisplayRequired => accent,
                        GpuPowerState.AwakeD0Active or GpuPowerState.AwakeD0Idle => amber,
                        _ => muted,
                    };
                    string utilStr = dgpu.UtilizationPercent.HasValue ? $"{dgpu.UtilizationPercent.Value:F0}%" : "--%";
                    DetailGpuUsageTempText.Text = $"{utilStr} • {tempTag}";

                    if (dgpu.PowerWatts.HasValue)
                    {
                        DetailGpuPowerText.Text = dgpu.PowerPercent.HasValue
                            ? $"{dgpu.PowerWatts.Value:F1} W • {dgpu.PowerPercent.Value:F0}% pwr"
                            : $"{dgpu.PowerWatts.Value:F1} W";
                    }
                    else
                    {
                        DetailGpuPowerText.Text = dgpu.PowerState == GpuPowerState.DisplayRequired
                            ? "Ext. display • pwr --"
                            : "D0 awake • pwr --";
                    }

                    if (dgpu.DedicatedVramUsedMb.HasValue)
                    {
                        DetailVramStatsText.Text = GpuActivityClassifier.FormatVramCompact(dgpu.DedicatedVramUsedMb.Value, dgpu.DedicatedVramTotalMb);
                        if (dgpu.DedicatedVramTotalMb is double tot && tot > 0)
                        {
                            double pct = Math.Clamp(dgpu.DedicatedVramUsedMb.Value / tot * 100.0, 0.0, 100.0);
                            DetailVramSubText.Text = $"{pct:F0}% used";
                        }
                        else
                        {
                            DetailVramSubText.Text = "Dedicated VRAM";
                        }
                    }
                    else
                    {
                        DetailVramStatsText.Text = "-- / -- GB";
                        DetailVramSubText.Text = "VRAM unavailable";
                    }
                }
            }

            // 3. Single-row clickable glance tiles (Display | Thermals | Fans)
            TileDisplayValue.Text = snap.PrimaryDisplay is not null
                ? $"{snap.PrimaryDisplay.Width}×{snap.PrimaryDisplay.Height} • {snap.PrimaryDisplay.RefreshHz} Hz"
                : "-- Hz";

            string cpuT = th.CpuTempC.IsAvailable ? $"{th.CpuTempC.Value}°" : "--°";
            string gpuT = th.GpuTempC.IsAvailable ? $"{th.GpuTempC.Value}°C" : "--°C";
            TileThermalsLabel.Text = th.CpuTempC.IsAvailable ? "Thermals" : "Thermals (N/A)";
            TileThermalsValue.Text = $"{cpuT} / {gpuT}";

            string fanModeTag = th.EcFanMode.IsAvailable ? $" ({th.EcFanMode.Value})" : "";
            TileFansLabel.Text = $"Fans{fanModeTag}";
            TileFansValue.Text = (th.Fan1Rpm.IsAvailable || th.Fan2Rpm.IsAvailable)
                ? $"{(th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value.ToString("N0") : "--")} / {(th.Fan2Rpm.IsAvailable ? th.Fan2Rpm.Value.ToString("N0") : "--")}"
                : "Unavailable";

            // 4. Always-visible Mode Selector
            EffectiveProfileText.Text = level1
                ? $"{view.EffectiveProfileLabel} • {view.PolicyModeLabel}"
                : "Monitoring only";
            PolicyReasonText.Text = !level1
                ? $"Suggested: {view.EffectiveProfileLabel} (no changes applied)"
                : _controller.Decision.Headline;

            AdaptiveToggle.IsChecked = view.IsAdaptiveEnabled;
            AdaptiveToggle.IsEnabled = level1;
            ModeDisabledHintText.Visibility = level1 ? Visibility.Collapsed : Visibility.Visible;
            foreach (TrayProfileItemState item in view.ProfileItems)
            {
                System.Windows.Controls.RadioButton radio = item.Id switch
                {
                    ProfileId.Eco => BtnEco,
                    ProfileId.Portable => BtnPortable,
                    ProfileId.Balanced => BtnBalanced,
                    ProfileId.Compute => BtnCompute,
                    _ => BtnPerformance,
                };
                radio.IsEnabled = item.IsEnabled;
                radio.IsChecked = item.IsChecked;
                radio.ToolTip = item.DisabledReason ?? ProfileCatalog.Get(item.Id).Summary;
            }

            // 5. Always-visible Quick Controls
            Level1Toggle.IsChecked = level1;
            AutoHzToggle.IsChecked = cfg.AutoSwitchRefreshRate;
            AutoHzToggle.IsEnabled = level1;

            int currentHz = snap.PrimaryDisplay?.RefreshHz ?? 0;
            DisplayHzLabel.Text = "Refresh rate";
            RefreshHzChips(currentHz, level1);

            if (!AdapterCombo.IsDropDownOpen)
            {
                string targetTag = cfg.DeclaredExternalAdapter.ToString();
                foreach (ComboBoxItem ci in AdapterCombo.Items)
                {
                    if (string.Equals(ci.Tag?.ToString(), targetTag, StringComparison.OrdinalIgnoreCase))
                    {
                        AdapterCombo.SelectedItem = ci;
                        break;
                    }
                }
            }

            // 6. Always-visible Fans & Hardware Card
            BtnDirectReturnToAuto.Visibility = view.ShowDirectReturnToAuto ? Visibility.Visible : Visibility.Collapsed;

            bool verified029F = _controller.IsVerifiedBlade16Hid;
            bool oemOptIn = cfg.AllowAuditedOemHidControls;
            OemWriteControlsPanel.Visibility = verified029F && oemOptIn ? Visibility.Visible : Visibility.Collapsed;
            OemUnlockRow.Visibility = verified029F && !oemOptIn ? Visibility.Visible : Visibility.Collapsed;
            OemUnavailableText.Visibility = !verified029F ? Visibility.Visible : Visibility.Collapsed;

            bool ecIsManual = th.EcFanMode.IsAvailable &&
                string.Equals(th.EcFanMode.Value, "Manual", StringComparison.OrdinalIgnoreCase);
            FanControlStatus fsBadge = _controller.FanStatus;
            if (fsBadge.NeedsRecoveryAction)
            {
                FlyoutWatchdogBadgeText.Text = fsBadge.BadgeText;
                FlyoutWatchdogBadgeText.Foreground = red;
                FlyoutWatchdogBadgeBorder.Background = (Brush)FindResource("PbErrorFillBrush");
            }
            else if (fsBadge.State is FanControlState.ManualConfirmed or FanControlState.Applying)
            {
                FlyoutWatchdogBadgeText.Text = "Watchdog active (≥82°C CPU / ≥78°C GPU)";
                FlyoutWatchdogBadgeText.Foreground = green;
                FlyoutWatchdogBadgeBorder.Background = (Brush)FindResource("PbSuccessFillBrush");
            }
            else if (ecIsManual)
            {
                FlyoutWatchdogBadgeText.Text = "EC Manual (not supervised by Power Tray)";
                FlyoutWatchdogBadgeText.Foreground = amber;
                FlyoutWatchdogBadgeBorder.Background = (Brush)FindResource("PbWarningSubtleBg");
            }
            else
            {
                FlyoutWatchdogBadgeText.Text = verified029F && oemOptIn
                    ? "OEM Auto (watchdog standby)"
                    : "Monitoring only (watchdog inactive)";
                FlyoutWatchdogBadgeText.Foreground = secondary;
                FlyoutWatchdogBadgeBorder.Background = (Brush)FindResource("PbControlBg");
            }

            if (verified029F && oemOptIn)
            {
                FanControlStatus fs = _controller.FanStatus;
                bool manualAllowed = level1 && !fs.BlocksManualRequests;
                BtnFanAuto.IsEnabled = true;
                BtnFanQuiet.IsEnabled = manualAllowed;
                BtnFanMid.IsEnabled = manualAllowed;
                BtnFanCool.IsEnabled = manualAllowed;
                FlyoutFanSlider.IsEnabled = manualAllowed;
                BtnApplyFanRpm.IsEnabled = manualAllowed;

                StyleChip(BtnFanAuto, !fs.NeedsSupervision && !ecIsManual);
                StyleChip(BtnFanQuiet, fs.ConfirmedRpm == 2200);
                StyleChip(BtnFanMid, fs.ConfirmedRpm == 3000);
                StyleChip(BtnFanCool, fs.ConfirmedRpm == 4000);

                if (!_fanPreviewDirty)
                {
                    int showRpm = Math.Clamp(fs.ConfirmedRpm ?? th.EcFanSetpointRpm?.Value ?? 2400, 2000, 5000);
                    FlyoutFanSlider.Value = showRpm;
                    FlyoutFanPreviewText.Text = $"{showRpm:N0} RPM";
                }

                int? cap = th.EcBatteryChargeLimitPercent is { IsAvailable: true } c ? c.Value : null;
                FlyoutBatCapLabel.Text = cap.HasValue ? (cap.Value == 100 ? "Battery cap • Off" : $"Battery cap • {cap.Value}%") : "Battery cap";
                StyleChip(BtnBat60, cap == 60);
                StyleChip(BtnBat80, cap == 80);
                StyleChip(BtnBat100, cap == 100);
                BtnBat60.IsEnabled = level1;
                BtnBat80.IsEnabled = level1;
                BtnBat100.IsEnabled = level1;

                bool? logoOn = th.EcLidLogoOn is { IsAvailable: true } l ? l.Value : null;
                BtnLidLogo.Content = logoOn == true ? "Logo On" : logoOn == false ? "Logo Off" : "Logo";
                StyleChip(BtnLidLogo, logoOn == true);
                BtnLidLogo.IsEnabled = level1;
            }

            // Notice banner
            if (!string.IsNullOrWhiteSpace(_controller.LastBannerMessage) && !view.ShowRecoveryBanner)
            {
                NoticeBanner.Visibility = Visibility.Visible;
                NoticeText.Text = _controller.LastBannerMessage;
            }
            else
            {
                NoticeBanner.Visibility = Visibility.Collapsed;
            }

            // Clickable version & update badge
            UpdateCheckResult? latestUpdate = _controller.LatestUpdate;
            bool hasUpdate = latestUpdate is { Status: UpdateCheckStatus.UpdateAvailable, LatestVersion: not null };
            FlyoutVersionButton.Content = hasUpdate
                ? $"↑ v{latestUpdate!.LatestVersion}"
                : $"v{AppVersionInfo.Current}";
            StyleChip(FlyoutVersionButton, hasUpdate);
            FlyoutVersionButton.ToolTip = hasUpdate
                ? $"Update v{latestUpdate!.LatestVersion} is available — click to review release notes and install in Settings"
                : "Click to check for updates in Settings";
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void RefreshHzChips(int currentHz, bool level1)
    {
        int[] allRates = _controller.Inventory.AvailablePrimaryRefreshRates
            .Select(m => m.RefreshHz)
            .ToArray();
        int[] rates = DisplayRefreshSelector.SelectQuickRefreshRates(allRates, currentHz);

        if (_lastHzChipsState is { } prev &&
            prev.CurrentHz == currentHz &&
            prev.Enabled == level1 &&
            prev.Rates.SequenceEqual(rates))
        {
            return;
        }

        DisplayHzChipsPanel.Children.Clear();
        foreach (int hz in rates)
        {
            var btn = new Button
            {
                Content = $"{hz} Hz",
                Margin = new Thickness(3, 0, 0, 0),
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 11,
                IsEnabled = level1,
                Style = (Style)FindResource(hz == currentHz ? "PbChipButtonActive" : "PbChipButton"),
                Tag = hz,
            };
            System.Windows.Automation.AutomationProperties.SetName(btn, $"Set display refresh rate to {hz} Hz");
            btn.Click += OnHzChipClick;
            DisplayHzChipsPanel.Children.Add(btn);
        }
        _lastHzChipsState = (rates, currentHz, level1);
    }

    private void ApplyChartTheme()
    {
        Brush green = (Brush)FindResource("PbSuccessBrush");
        Brush red = (Brush)FindResource("PbErrorBrush");
        Brush amber = (Brush)FindResource("PbThermalBrush");
        Brush fanBrush = (Brush)FindResource("PbFanBrush");
        Brush ramBrush = (Brush)FindResource("PbRamBrush");
        Brush teal = (Brush)FindResource("PbTealBrush");
        Brush indigo = (Brush)FindResource("PbIndigoBrush");
        Brush grid = (Brush)FindResource("PbChartGrid");
        Brush chartBg = (Brush)FindResource("PbChartBg");

        static Brush MakeFill(Brush source, byte alpha)
        {
            if (source is SolidColorBrush scb)
            {
                var c = System.Windows.Media.Color.FromArgb(alpha, scb.Color.R, scb.Color.G, scb.Color.B);
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }
            return System.Windows.Media.Brushes.Transparent;
        }

        FlyoutPowerChart.PositiveBrush = green;
        FlyoutPowerChart.PositiveFillBrush = (Brush)FindResource("PbSuccessFillBrush");
        FlyoutPowerChart.NegativeBrush = red;
        FlyoutPowerChart.NegativeFillBrush = (Brush)FindResource("PbErrorFillBrush");
        FlyoutPowerChart.GridBrush = grid;
        FlyoutPowerChart.ChartBackground = chartBg;

        FlyoutCpuChart.StrokeBrush = teal;
        FlyoutCpuChart.FillBrush = MakeFill(teal, 0x30);
        FlyoutCpuChart.GridBrush = grid;
        FlyoutCpuChart.ChartBackground = chartBg;

        FlyoutRamChart.StrokeBrush = indigo;
        FlyoutRamChart.FillBrush = MakeFill(indigo, 0x30);
        FlyoutRamChart.GridBrush = grid;
        FlyoutRamChart.ChartBackground = chartBg;

        FlyoutGpuUsageChart.StrokeBrush = fanBrush;
        FlyoutGpuUsageChart.FillBrush = (Brush)FindResource("PbFanFillBrush");
        FlyoutGpuUsageChart.SecondaryStrokeBrush = amber;
        FlyoutGpuUsageChart.GridBrush = grid;
        FlyoutGpuUsageChart.ChartBackground = chartBg;

        FlyoutVramChart.StrokeBrush = ramBrush;
        FlyoutVramChart.FillBrush = (Brush)FindResource("PbRamFillBrush");
        FlyoutVramChart.GridBrush = grid;
        FlyoutVramChart.ChartBackground = chartBg;
    }

    internal static string ShortenGpuName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Discrete GPU";
        return name
            .Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Laptop GPU", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    private void StyleChip(Button btn, bool isActive) =>
        btn.Style = (Style)FindResource(isActive ? "PbChipButtonActive" : "PbChipButton");

    private void OnRecoveryActionClick(object sender, RoutedEventArgs e)
    {
        if (string.Equals((sender as Button)?.Tag?.ToString(), "fan", StringComparison.Ordinal))
        {
            _controller.SetOemFanAuto();
        }
        else
        {
            _promptRestoreChanges();
        }
    }

    private void OnReturnToAutoClick(object sender, RoutedEventArgs e) => _controller.SetOemFanAuto();

    private void OnToggleWhyClick(object sender, RoutedEventArgs e)
    {
        _whyExpanded = !_whyExpanded;
        RefreshView();
    }

    private void OnGpuTileClick(object sender, RoutedEventArgs e) => _openDashboardTab(3);
    private void OnDisplayTileClick(object sender, RoutedEventArgs e) => _openDashboardTab(2);
    private void OnThermalsTileClick(object sender, RoutedEventArgs e) => _openDashboardTab(1);

    private void OnLevel1ToggleClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetAccessLevel(Level1Toggle.IsChecked == true ? AccessLevel.Level1WindowsSafe : AccessLevel.Level0Monitoring);
    }

    private void OnAdaptiveToggleClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetAdaptiveEnabled(AdaptiveToggle.IsChecked == true);
    }

    private void OnAutoHzToggleClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetAutoRefreshRate(AutoHzToggle.IsChecked == true);
    }

    private void OnModeClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not FrameworkElement fe) return;
        if (Enum.TryParse(fe.Tag?.ToString(), out ProfileId id))
        {
            _controller.SelectProfile(id);
        }
    }

    private void OnHzChipClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not Button btn || btn.Tag is not int hz) return;
        _controller.SetRefreshRate(hz);
    }

    private void OnAdapterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || AdapterCombo.SelectedItem is not ComboBoxItem item) return;
        if (Enum.TryParse(item.Tag?.ToString(), out UserDeclaredAdapter adapter))
        {
            _controller.SetDeclaredAdapter(adapter);
        }
    }

    private void OnFanPresetClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not Button btn) return;
        string? tag = btn.Tag?.ToString();
        if (string.Equals(tag, "auto", StringComparison.OrdinalIgnoreCase))
        {
            _fanPreviewDirty = false;
            _controller.SetOemFanAuto();
        }
        else if (int.TryParse(tag, out int rpm))
        {
            _fanPreviewDirty = false;
            _controller.SetOemFanManualRpm(rpm);
        }
    }

    // Preview-only slider handler: ZERO HID writes on tick, drag, focus loss, or panel close!
    private void OnFlyoutFanSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi || FlyoutFanPreviewText is null) return;
        int rpm = (int)(Math.Round(e.NewValue / 100.0) * 100);
        FlyoutFanPreviewText.Text = $"{rpm:N0} RPM";
        _fanPreviewDirty = true;
    }

    private void OnApplyFanRpmClick(object sender, RoutedEventArgs e)
    {
        int rpm = Math.Clamp((int)(Math.Round(FlyoutFanSlider.Value / 100.0) * 100), RazerEcProtocol.Blade16MinManualRpm, RazerEcProtocol.Blade16MaxManualRpm);
        _fanPreviewDirty = false;
        _controller.SetOemFanManualRpm(rpm);
    }

    private void OnBatteryCapClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not Button btn) return;
        if (int.TryParse(btn.Tag?.ToString(), out int pct))
        {
            _controller.SetOemBatteryChargeLimit(pct);
        }
    }

    private void OnLidLogoToggleClick(object sender, RoutedEventArgs e)
    {
        bool currentOn = _controller.Snapshot.Thermal.EcLidLogoOn is { IsAvailable: true, Value: true };
        _controller.SetOemLidLogoPower(!currentOn);
    }

    private void OnOpenCableCompareClick(object sender, RoutedEventArgs e)
    {
        var win = new CableCompareWindow(_controller);
        win.Show();
        win.Activate();
    }

    private void OnOpenDashboardClick(object sender, RoutedEventArgs e) => _openDashboardTab(0);
    private void OnOpenSettingsButtonClick(object sender, RoutedEventArgs e) => _openDashboardTab(6);
    private void OnRestoreClick(object sender, RoutedEventArgs e) => _promptRestoreChanges();

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Hide();
        _onHidden();
    }
}
