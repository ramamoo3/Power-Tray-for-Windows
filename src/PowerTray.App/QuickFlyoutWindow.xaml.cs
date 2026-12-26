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

        _updatingUi = true;
        InitializeComponent();
        _updatingUi = false;
        ApplyContrast();
        foreach (var chart in new[] { FlyoutPowerChart, FlyoutCpuChart, FlyoutRamChart, FlyoutGpuUsageChart, FlyoutVramChart })
        {
            DependencyObject parent = chart;
            while (parent is not Button && LogicalTreeHelper.GetParent(parent) is { } next) parent = next;
            if (parent is not Button owner) continue;
            owner.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Left or Key.Right)) return;
                chart.Step(e.Key == Key.Left ? -1 : 1);
                e.Handled = true;
            };
            owner.LostKeyboardFocus += (_, _) => chart.ResetInspection();
        }

        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this, isFlyout: true);

        Loaded += (_, _) =>
        {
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
                if (AdapterCombo.IsDropDownOpen)
                {
                    AdapterCombo.IsDropDownOpen = false;
                    args.Handled = true;
                    return;
                }
                if (_whyExpanded)
                {
                    _whyExpanded = false;
                    WhyDrawer.Visibility = Visibility.Collapsed;
                    BtnWhyReading.Content = "WHY?";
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
        ApplyContrast();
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

        FitWorkArea(waDip.Width, waDip.Height);
        _anchoredWorkAreaDip = waDip;
        _anchorPointDip = new System.Windows.Point(invocationScreenPx.X * scaleX, invocationScreenPx.Y * scaleY);

        UpdateLayout();

        ReanchorToTaskbar();
    }

    internal void FitWorkArea(double width, double height)
    {
        Width = Math.Min(505, Math.Max(1, width-16));
        MaxHeight = Math.Max(240, height-20);
        // Scale whitespace continuously between a short work area and the full instrument panel.
        double room = Math.Clamp((MaxHeight - 732) / 168, 0, 1);
        double Space(double compact, double normal) => compact + (normal - compact) * room;
        bool narrow = Width < 460;
        bool split = Width < 414;
        double gutter = Math.Clamp((Width - 449) / 2, 12, 28);
        double edge = Math.Max(10, gutter - 5);
        TitleBar.Margin = new Thickness(edge-2,0,edge-2,0);
        BusCaption.Visibility = Width < 490 ? Visibility.Collapsed : Visibility.Visible;
        Wordmark.FontSize = Width < 355 ? 12 : 15;
        StackBody.Margin = new Thickness(gutter,0,gutter,0);
        ConsoleRoot.RowDefinitions[0].Height = new GridLength(Space(40,57));
        PowerBand.MinHeight = Space(146,175);
        PowerBand.Padding = new Thickness(0,Space(2,19),0,Space(2,13));
        UpdateSourceLabels();
        Orb.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        Wattage.Margin = new Thickness(0,-3,narrow ? 0 : 76,2);
        FlowColumn.Width = new GridLength(narrow ? 62 : 47, GridUnitType.Star);
        CpuBand.MinHeight = FlyoutGpuRow.MinHeight = Space(79,99);
        foreach (var art in new FrameworkElement[] { CpuArt,RamArt,GpuArt,VramArt,DisplayArt,ThermalsArt,FansArt })
            art.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        GlanceBand.Height = Space(51,67);
        DisplayCell.Padding = new Thickness(0,0,narrow ? 3 : 10,0);
        ThermalsCell.Padding = new Thickness(narrow ? 5 : 12,0,narrow ? 3 : 10,0);
        FansCell.Padding = new Thickness(narrow ? 5 : 12,0,0,0);
        ProfileBand.MinHeight = Space(79,108);
        ProfileBand.Padding = new Thickness(0,Space(3,12),0,Space(2,9));
        ProfileButtons.Margin = new Thickness(0,Space(3,8),0,Space(4,12));
        ProfileButtons.Height = split ? 58 : 26;
        var columns = ProfileButtons.ColumnDefinitions;
        double[] weights = split ? new double[] { 1,1,0,0 } : new double[] { 76,104,106,126 };
        for(int i=0;i<4;i++)
        {
            columns[i*2].Width = new GridLength(weights[i],GridUnitType.Star);
            if(i!=0) columns[i*2-1].Width = new GridLength(split ? (i==1 ? 8 : 0) : 11);
        }
        Grid.SetRow(BtnBalanced,split ? 1 : 0);
        Grid.SetRow(BtnPerformance,split ? 1 : 0);
        Grid.SetColumn(BtnBalanced,split ? 0 : 4);
        Grid.SetColumn(BtnPerformance,split ? 2 : 6);
        BtnBalanced.Margin = BtnPerformance.Margin = new Thickness(0,split ? 6 : 0,0,0);
        BtnBalanced.Height = BtnPerformance.Height = 26;
        RefreshBand.MinHeight = Space(58,72);
        RefreshBand.Padding = new Thickness(0,Space(2,9),0,Space(2,9));
        Grid.SetRow(DisplayHzChipsPanel,split ? 1 : 0);
        DisplayHzChipsPanel.Margin = new Thickness(split ? 0 : 98,split ? 4 : 0,0,0);
        PresetColumn.Width = TargetColumn.Width = Width < 345 ? 46 : split ? 52 : 98;
        var gap = new Thickness(0,0,Width < 345 ? 5 : 8,0);
        BtnDirectReturnToAuto.Margin = BtnFanAuto.Margin = BtnFanQuiet.Margin = BtnFanMid.Margin = gap;
        CustomLabel.Text = _fanPreviewDirty ? "PREVIEW" : split ? "TARGET" : "CUSTOM TARGET";
        FanBand.Margin = new Thickness(0,Space(5,13),0,Space(6,13));
        NavBar.Margin = new Thickness(-5,Space(5,10),-5,0);
        Footer.Margin = new Thickness(edge,0,edge,Space(6,21));
    }

    private void UpdateSourceLabels()
    {
        if (SourceHeadlineText.ToolTip is string source)
            SourceHeadlineText.Text = Width < 390 ? source.Replace("AC ADAPTER", "AC") : source;
        if (SourceDetailText.ToolTip is string detail)
            SourceDetailText.Text = detail.ToUpperInvariant().Replace("0X", "0x")
                .Replace("FIRMWARE REPORTS ", Width < 460 ? "" : "FIRMWARE · ");
    }

    private void OnBodyScroll(object sender, ScrollChangedEventArgs e)
    {
        if (ScrollHint == null || e.OriginalSource != RootScroll) return;
        ScrollHint.Visibility = RootScroll.ScrollableHeight - RootScroll.VerticalOffset > .5
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnShowMoreClick(object sender, RoutedEventArgs e)
    {
        RootScroll.ScrollToBottom();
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

    public void RefreshView() => RenderFrame(_controller.BuildTrayViewState(), _controller.Config, _controller.Snapshot,
        _controller.History.GetSamples(), _controller.Decision, _controller.FanStatus,
        _controller.IsVerifiedBlade16Hid, _controller.HasPendingFanRecovery, _controller.LatestUpdate,
        _controller.LastBannerMessage, _controller.LastBannerIsSuccess,
        _controller.Inventory.AvailablePrimaryRefreshRates.Select(m => m.RefreshHz).ToArray());

    // Input-only rendering. The screenshot harness supplies fixtures here without a controller.
    internal void RenderFrame(TrayViewState view, AppConfig cfg, TelemetrySnapshot snap,
        IReadOnlyList<TelemetryHistorySample> samples, GovernorDecision decision, FanControlStatus fsBadge,
        bool verified029F, bool pendingRecovery, UpdateCheckResult? latestUpdate, string? notice,
        bool success, int[] allRates)
    {
        _updatingUi = true;
        try
        {
            PowerPresentation pp = view.Power;
            ThermalFanSnapshot th = snap.Thermal;
            bool level1 = view.IsLevel1Active;

            Brush green = Tone("Signal"), red = Tone("Alarm"), amber = Tone("Amber");
            Brush accent = Tone("Gold"), muted = Tone("Dim"), secondary = muted;

            StatusBadgeText.Text = view.StatusPillText.ToUpperInvariant();
            StatusBadge.Background = view.ShowRecoveryBanner ? red :
                view.ShowConstrainedBadgeOnIcon ? amber : level1 ? green : muted;

            // High-priority sticky recovery banner
            if (view.ShowRecoveryBanner)
            {
                RecoveryBanner.Visibility = Visibility.Visible;
                RecoveryBannerText.Text = view.RecoveryBannerText.ToUpperInvariant();
                BtnRecoveryAction.Content = view.RecoveryBannerActionText.ToUpperInvariant();
                BtnRecoveryAction.Tag = view.RecoveryBannerIsFanRetry ? "fan" : "restore";
            }
            else
            {
                RecoveryBanner.Visibility = Visibility.Collapsed;
            }

            // 1. Hero Power Flow + live sparkline
            SourceHeadlineText.ToolTip = pp.SourceHeadline.ToUpperInvariant();
            BatteryPctText.Text = pp.BatteryPercent.HasValue ? $" • {pp.BatteryPercent.Value}%" : "";
            bool loss = pp.FlowDirection == BatteryFlowDirection.Discharging;
            bool unknown = pp.IsStale || pp.FlowDirection is BatteryFlowDirection.Unavailable or BatteryFlowDirection.Uncertain;
            bool stable = pp.FlowDirection is BatteryFlowDirection.AtChargeLimit or BatteryFlowDirection.NoNetChange;
            Brush tone = unknown ? amber : loss ? red : green;
            FlowState.Text = unknown ? "CHECKING FLOW" : loss ? "DISCHARGING" : stable ? "STEADY" : "CHARGING";
            BatteryFlowArrow.Text = unknown ? "◌" : loss ? "▼" : stable ? "●" : "▲";
            BatteryFlowArrow.Foreground = FlowState.Foreground = BatteryRateText.Foreground = WattUnit.Foreground = tone;
            BatteryLabelText.Text = stable || unknown || loss && pp.IsOnAcPower == true
                ? pp.BatteryLabel.ToUpperInvariant() : loss ? "BATTERY OUTPUT" : "BATTERY INPUT";
            BatteryLabelText.Foreground = secondary;
            BatteryRateText.Text = unknown || pp.SignedBatteryWatts is not double watts ? "—"
                : stable ? "0.0" : $"{Math.Abs(watts):F1}";
            Direction.Visibility = unknown ? Visibility.Hidden : Visibility.Visible;
            Direction.RenderTransform = loss ? Reverse : Transform.Identity;
            SourceDetailText.ToolTip = pp.SourceDetail;
            UpdateSourceLabels();
            SourceDetailText.Foreground = pp.IsMismatchInformational ? amber : muted;

            PowerFlowBreakdown flowBreakdown = PowerPresentationBuilder.BuildFlowBreakdown(pp, snap);
            FlyoutPowerUseText.Text = flowBreakdown.ConsumptionText.Replace("Use:", "USE:");
            FlyoutPowerInText.Text = flowBreakdown.InputText.Replace("In:", "IN:");
            FlyoutPowerBreakdownPanel.ToolTip = flowBreakdown.Tooltip;
            FlyoutPowerInText.Foreground = flowBreakdown.InputText.StartsWith("In: <Use", StringComparison.Ordinal)
                ? amber
                : pp.IsOnAcPower == true && pp.FlowDirection == BatteryFlowDirection.Charging
                    ? green
                    : secondary;

            if (_whyExpanded)
            {
                WhyDrawer.Visibility = Visibility.Visible;
                BtnWhyReading.Content = "HIDE";
                WhyEvidenceList.ItemsSource = pp.EvidenceRows;
                WhyNextStepText.Text = pp.RecommendedNextStep;
            }
            else
            {
                WhyDrawer.Visibility = Visibility.Collapsed;
                BtnWhyReading.Content = "WHY?";
            }

            // 2. Always-visible live sparklines (Power Flow, CPU, Memory)
            FlyoutPowerChart.Update(samples);
            FlyoutCpuChart.Update(samples);
            FlyoutRamChart.Update(samples);

            double? cpuPct = snap.CpuUtilizationPercent.IsAvailable ? snap.CpuUtilizationPercent.Value : null;
            double? cpuGhz = snap.CpuFrequency.EffectiveGhz.IsAvailable ? snap.CpuFrequency.EffectiveGhz.Value : null;
            double? cpuW = snap.CpuPower.PackageWatts.IsAvailable ? snap.CpuPower.PackageWatts.Value : null;
            DetailCpuStatsText.Text = $"{(cpuPct.HasValue ? $"{cpuPct.Value:F0}%" : "--%")} • {(cpuGhz.HasValue ? $"{cpuGhz.Value:F2} GHz" : "--")}{(cpuW.HasValue ? $" • {cpuW.Value:F0}W" : "")}";
            string memory = snap.Memory.UsedGb.IsAvailable && snap.Memory.TotalGb.IsAvailable
                ? $"{snap.Memory.UsedGb.Value:F1} / {snap.Memory.TotalGb.Value:F0} GB"
                : "-- / -- GB";
            DetailRamStatsText.Text = snap.Memory.LoadPercent.IsAvailable
                ? $"{memory} • {snap.Memory.LoadPercent.Value}% USED" : memory;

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
                TileGpuName.ToolTip = dgpu.Name;
                FlyoutGpuUsageChart.Update(samples);
                FlyoutVramChart.Update(samples);
                VramCapacity.Text = dgpu.DedicatedVramTotalMb is double mb && mb > 0 ? $"{mb/1024:F1}G MAX" : "";
                int? gpuTempDisplay = dgpu.TemperatureC ?? (th.GpuTempC.IsAvailable ? th.GpuTempC.Value : (int?)null);
                string tempTag = gpuTempDisplay.HasValue ? $"{gpuTempDisplay.Value}°C" : "--°C";

                if (dgpu.PowerState == GpuPowerState.SleepingD3)
                {
                    TileGpuDot.Fill = green;
                    DetailGpuUsageTempText.Text = "ASLEEP";
                    DetailGpuPowerText.Text = "D3";
                    DetailVramStatsText.Text = "ASLEEP";
                    DetailVramSubText.Text = "D3";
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
                            ? $"{dgpu.PowerWatts.Value:F1} W • {dgpu.PowerPercent.Value:F0}% PWR"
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
                            DetailVramSubText.Text = $"{pct:F0}% USED";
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

            if (dgpu != null)
            {
                DetailGpuPowerText.Text = " • " + DetailGpuPowerText.Text;
                DetailVramSubText.Text = " • " + DetailVramSubText.Text;
            }
            // 3. Single-row clickable glance tiles (Display | Thermals | Fans)
            TileDisplayValue.Text = snap.PrimaryDisplay is not null
                ? $"{snap.PrimaryDisplay.Width}×{snap.PrimaryDisplay.Height} • {snap.PrimaryDisplay.RefreshHz} Hz"
                : "-- Hz";

            string cpuT = th.CpuTempC.IsAvailable ? $"{th.CpuTempC.Value}°" : "--°";
            string gpuT = th.GpuTempC.IsAvailable ? $"{th.GpuTempC.Value}°C" : "--°C";
            TileThermalsLabel.Text = th.CpuTempC.IsAvailable ? "THERMALS" : "THERMALS (N/A)";
            TileThermalsValue.Text = $"{cpuT} / {gpuT}";

            string fanMode = fsBadge.NeedsRecoveryAction || pendingRecovery ? "CHECK"
                : fsBadge.State == FanControlState.ReturningToAuto ? "→ AUTO"
                : fsBadge.CurveActive && fsBadge.NeedsSupervision ? "CURVE"
                : fsBadge.State == FanControlState.ManualConfirmed ? "MANUAL"
                : th.EcFanMode.IsAvailable ? (th.EcFanMode.Value ?? "—").ToUpperInvariant() : "—";
            TileFansLabel.Text = $"FANS · {fanMode}";
            TileFansValue.ToolTip = "Measured fan 1 / fan 2 speed in RPM";
            TileFansValue.Text = (th.Fan1Rpm.IsAvailable || th.Fan2Rpm.IsAvailable)
                ? $"{(th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value.ToString("N0") : "--")} / {(th.Fan2Rpm.IsAvailable ? th.Fan2Rpm.Value.ToString("N0") : "--")} RPM"
                : "Unavailable";

            // 4. Always-visible Mode Selector
            EffectiveProfileText.Text = level1
                ? $"{view.EffectiveProfileLabel} • {view.PolicyModeLabel}".ToUpperInvariant()
                : "MONITORING ONLY";
            PolicyReasonText.Text = !level1
                ? $"SUGGESTED: {view.EffectiveProfileLabel.ToUpperInvariant()} (NO CHANGES APPLIED)"
                : decision.TargetVerified && cfg.PowerStrategy == PowerControlStrategy.DuplicatedScheme
                    && decision.DrainConstraintStep == 0 && decision.SupplyWarning == null
                    ? decision.TargetProfile switch
                    {
                        ProfileId.Eco => "ECO ACTIVE — BOOST DISABLED FOR LONGER BATTERY LIFE.",
                        ProfileId.Portable => "PORTABLE ACTIVE — USB-C PRODUCTIVITY WITH ADAPTIVE BATTERY PROTECTION.",
                        ProfileId.Balanced => "BALANCED ACTIVE — EVERYDAY PERFORMANCE WITH SYSTEM MANAGED COOLING.",
                        _ => "PERFORMANCE ACTIVE — FULL BOOST POLICY FOR DEMANDING WORKLOADS."
                    }
                    : decision.Headline.ToUpperInvariant();
            PolicyReasonText.ToolTip = decision.Headline;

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
            DisplayHzLabel.Text = "REFRESH RATE";
            RefreshHzChips(currentHz, level1, allRates);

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

            // Keep a single Auto action available even when ordinary fan controls are locked.
            bool showReturn = view.ShowDirectReturnToAuto || pendingRecovery;
            bool canShowPresets = verified029F && cfg.AllowAuditedOemHidControls;
            PresetRow.Visibility = canShowPresets || showReturn ? Visibility.Visible : Visibility.Collapsed;
            PresetChoices.Visibility = canShowPresets ? Visibility.Visible : Visibility.Collapsed;
            BtnDirectReturnToAuto.Visibility = showReturn ? Visibility.Visible : Visibility.Collapsed;
            BtnFanAuto.Visibility = showReturn ? Visibility.Collapsed : Visibility.Visible;
            bool oemOptIn = cfg.AllowAuditedOemHidControls;
            OemWriteControlsPanel.Visibility = verified029F && oemOptIn ? Visibility.Visible : Visibility.Collapsed;
            OemUnlockRow.Visibility = verified029F && !oemOptIn ? Visibility.Visible : Visibility.Collapsed;
            OemUnavailableText.Visibility = !verified029F ? Visibility.Visible : Visibility.Collapsed;

            bool ecIsManual = th.EcFanMode.IsAvailable &&
                string.Equals(th.EcFanMode.Value, "Manual", StringComparison.OrdinalIgnoreCase);

            if (fsBadge.NeedsRecoveryAction)
            {
                FlyoutWatchdogBadgeText.Text = fsBadge.BadgeText.ToUpperInvariant();
                FlyoutWatchdogBadgeText.Foreground = red;

            }
            else if (fsBadge.State is FanControlState.ManualConfirmed or FanControlState.Applying)
            {
                FlyoutWatchdogBadgeText.Text = fsBadge.CurveActive ? fsBadge.BadgeText.ToUpperInvariant() : "WATCHDOG ACTIVE (≥82°C CPU / ≥78°C GPU)";
                FlyoutWatchdogBadgeText.Foreground = green;

            }
            else if (ecIsManual)
            {
                FlyoutWatchdogBadgeText.Text = "EC Manual (not supervised by Power Tray)";
                FlyoutWatchdogBadgeText.Foreground = amber;

            }
            else
            {
                FlyoutWatchdogBadgeText.Text = th.EcFanMode is { IsAvailable: true, Value: "Auto" }
                ? "RAZER AUTO • WATCHDOG STANDBY" : "FAN MODE UNCONFIRMED";
                FlyoutWatchdogBadgeText.Foreground = secondary;

            }

            if (verified029F && oemOptIn)
            {
                FanControlStatus fs = fsBadge;
                bool manualAllowed = level1 && !fs.BlocksManualRequests;
                BtnFanAuto.IsEnabled = true;
                BtnFanQuiet.IsEnabled = manualAllowed;
                BtnFanMid.IsEnabled = manualAllowed;
                BtnFanCool.IsEnabled = manualAllowed;
                FlyoutFanSlider.IsEnabled = manualAllowed;
                BtnApplyFanRpm.IsEnabled = manualAllowed;

                StyleChip(BtnFanAuto, !fs.NeedsSupervision && th.EcFanMode is { IsAvailable: true, Value: "Auto" });
                StyleChip(BtnFanQuiet, !fs.CurveActive && fs.ConfirmedRpm == 2200);
                StyleChip(BtnFanMid, !fs.CurveActive && fs.ConfirmedRpm == 3000);
                StyleChip(BtnFanCool, !fs.CurveActive && fs.ConfirmedRpm == 4000);

                if (!_fanPreviewDirty)
                {
                    int showRpm = Math.Clamp(fs.ConfirmedRpm ?? th.EcFanSetpointRpm?.Value ?? 2400, 2000, 5000);
                    CustomLabel.Text = Width < 414 ? "TARGET" : "CUSTOM TARGET";
                    FlyoutFanSlider.Value = showRpm;
                    FlyoutFanPreviewText.Text = $"{showRpm:N0} RPM";
                }

            }


            bool deficit = !string.IsNullOrWhiteSpace(decision.SupplyWarning);
            bool error = deficit || !success && !string.IsNullOrWhiteSpace(notice);
            string message = decision.SupplyWarning ?? notice ?? "";
            if (string.IsNullOrWhiteSpace(message))
                message = decision.TargetVerified ? $"{view.EffectiveProfileLabel} • SETTINGS VERIFIED" : decision.Headline;
            bool displayEvent = message.Contains("Hz", StringComparison.OrdinalIgnoreCase);
            bool confirmed = !string.IsNullOrWhiteSpace(notice) ? success : decision.TargetVerified;
            Brush status = error ? red : !confirmed ? muted : displayEvent ? amber : green;
            NoticeText.Text = message.ToUpperInvariant();
            NoticeGlyph.Data = error ? Caution : confirmed ? Check : Info;
            NoticeGlyph.Stroke = NoticeText.Foreground = NoticeBanner.BorderBrush = status;
            NoticeBanner.Background = SystemParameters.HighContrast ? System.Windows.SystemColors.WindowBrush :
                error ? RedTint : !confirmed ? Tone("Panel") : displayEvent ? AmberTint : GreenTint;
            NoticeBanner.Visibility = view.ShowRecoveryBanner ? Visibility.Collapsed : Visibility.Visible;

            bool hasUpdate = latestUpdate is { Status: UpdateCheckStatus.UpdateAvailable, LatestVersion: not null };
            FlyoutVersionButton.Content = hasUpdate
                ? $"↑ v{latestUpdate!.LatestVersion}"
                : $"v{AppVersionInfo.Current}";
            FlyoutVersionButton.Foreground = hasUpdate ? green : Tone("Ink");
            FlyoutVersionButton.ToolTip = hasUpdate
                ? $"Update v{latestUpdate!.LatestVersion} is available — click to review release notes and install in Settings"
                : "Click to check for updates in Settings";
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void RefreshHzChips(int currentHz, bool level1, int[] allRates)
    {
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
                Margin = new Thickness(0, 0, 8, 0),
                Width = 54,
                Height = 24,
                Padding = new Thickness(3, 0, 3, 0),
                FontSize = 11,
                IsEnabled = level1,
                Style = (Style)FindResource(hz == currentHz ? "Chosen" : "Command"),
                Tag = hz,
            };
            System.Windows.Automation.AutomationProperties.SetName(btn, $"Set display refresh rate to {hz} Hz");
            btn.Click += OnHzChipClick;
            DisplayHzChipsPanel.Children.Add(btn);
        }
        _lastHzChipsState = (rates, currentHz, level1);
    }

    private static readonly Geometry Check = Geometry.Parse("M0 5L3 8L10 0");
    private static readonly Geometry Caution = Geometry.Parse("M5 0L10 9H0Z M5 3V6 M5 7V8");
    private static readonly Geometry Info = Geometry.Parse("M4 0V2 M4 4V10");
    private static readonly Transform Reverse = new ScaleTransform(-1,1);
    private static readonly Brush RedTint = new SolidColorBrush(System.Windows.Media.Color.FromRgb(40,10,9));
    private static readonly Brush GreenTint = new SolidColorBrush(System.Windows.Media.Color.FromRgb(5,30,16));
    private static readonly Brush AmberTint = new SolidColorBrush(System.Windows.Media.Color.FromRgb(38,22,11));

    static QuickFlyoutWindow()
    {
        if (Check.CanFreeze) Check.Freeze();
        if (Caution.CanFreeze) Caution.Freeze();
        if (Info.CanFreeze) Info.Freeze();
        if (Reverse.CanFreeze) Reverse.Freeze();
        if (RedTint.CanFreeze) RedTint.Freeze();
        if (GreenTint.CanFreeze) GreenTint.Freeze();
        if (AmberTint.CanFreeze) AmberTint.Freeze();
    }

    private Brush Tone(string key) => (Brush)FindResource(key);

    private void ApplyContrast()
    {
        foreach (string key in new[] { "Panel","Ink","Dim","Line","Edge","Signal","Gold","Amber","Alarm","Hot","HotInk","Hover" })
        {
            Resources.Remove(key);
            if (SystemParameters.HighContrast)
                Resources[key] = key switch
                {
                    "Panel" or "Hover" or "HotInk" => System.Windows.SystemColors.WindowBrush,
                    _ => System.Windows.SystemColors.WindowTextBrush
                };
        }
    }

    private void OnBatteryTileClick(object sender, RoutedEventArgs e) => _openDashboardTab(4);

    internal static string ShortenGpuName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Discrete GPU";
        return name
            .Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Laptop GPU", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    private void StyleChip(Button btn, bool isActive) =>
        btn.Style = (Style)FindResource(isActive ? "Chosen" : "Command");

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

    private void OnReturnToAutoClick(object sender, RoutedEventArgs e)
    {
        _fanPreviewDirty = false;
        _controller.SetOemFanAuto();
    }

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
            // The native radio template toggles before Click. Keep the previous
            // verified selection visible until the controller publishes its result.
            var prior = _controller.BuildTrayViewState().ProfileItems;
            foreach (var radio in new[] { BtnEco, BtnPortable, BtnBalanced, BtnPerformance })
                radio.IsChecked = prior.Any(p => p.IsChecked && p.Id.ToString() == radio.Tag?.ToString());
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
        CustomLabel.Text = "PREVIEW";
        _fanPreviewDirty = true;
    }

    private void OnApplyFanRpmClick(object sender, RoutedEventArgs e)
    {
        int rpm = Math.Clamp((int)(Math.Round(FlyoutFanSlider.Value / 100.0) * 100), RazerEcProtocol.Blade16MinManualRpm, RazerEcProtocol.Blade16MaxManualRpm);
        _fanPreviewDirty = false;
        _controller.SetOemFanManualRpm(rpm);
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
