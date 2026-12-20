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
    private readonly AppController _controller;
    private readonly Action<int> _openDashboardTab;
    private readonly Action _onHidden;
    private readonly Action _promptRestoreChanges;

    private bool _updatingUi;
    private bool _whyExpanded;
    private bool _profilesExpanded;
    private bool _detailsExpanded;
    private bool _fanPreviewDirty;
    private bool _kbdPreviewDirty;
    private bool _chartThemeApplied;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private Rect? _anchoredWorkAreaDip;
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

        Loaded += (_, _) =>
        {
            if (!_chartThemeApplied)
            {
                ApplyChartTheme();
                _chartThemeApplied = true;
            }
        };

        SizeChanged += (_, _) =>
        {
            if (IsVisible && _anchoredWorkAreaDip.HasValue)
            {
                ClampToWorkArea(_anchoredWorkAreaDip.Value);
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
                // Close innermost open disclosure first.
                if (_whyExpanded)
                {
                    _whyExpanded = false;
                    WhyDrawer.Visibility = Visibility.Collapsed;
                    args.Handled = true;
                }
                else if (_profilesExpanded)
                {
                    _profilesExpanded = false;
                    ProfileSelectorPanel.Visibility = Visibility.Collapsed;
                    BtnChangeProfile.Content = "Change profile";
                    args.Handled = true;
                }
                else if (_detailsExpanded)
                {
                    _detailsExpanded = false;
                    DetailsScroll.Visibility = Visibility.Collapsed;
                    DetailsChevron.Text = "\uE76C";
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
    /// Anchors the flyout to the monitor containing the invocation point (handles mixed DPI,
    /// negative secondary-monitor coordinates, and any taskbar edge) and clamps without jumping.
    /// </summary>
    public void PositionNearInvocationPoint(DrawingPoint invocationScreenPx)
    {
        FormsScreen screen = FormsScreen.FromPoint(invocationScreenPx);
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

        _anchoredWorkAreaDip = waDip;
        // Clamp details scroll height so primary status/recovery/actions always remain reachable at 1366x768 @ 100%.
        DetailsScroll.MaxHeight = Math.Max(140, waDip.Height - 360);
        UpdateLayout();

        double w = ActualWidth > 1 ? ActualWidth : Width;
        double h = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;
        double anchorX = invocationScreenPx.X * scaleX;
        double targetLeft = Math.Clamp(anchorX - w / 2.0, waDip.Left + 8, Math.Max(waDip.Left + 8, waDip.Right - w - 10));
        double targetTop = waDip.Bottom - h - 10;
        if (targetTop < waDip.Top + 8) targetTop = waDip.Top + 8;

        Left = targetLeft;
        Top = targetTop;
    }

    private void ClampToWorkArea(Rect waDip)
    {
        double w = ActualWidth > 1 ? ActualWidth : Width;
        double h = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;
        Left = Math.Clamp(Left, waDip.Left + 8, Math.Max(waDip.Left + 8, waDip.Right - w - 10));
        Top = Math.Clamp(Top, waDip.Top + 8, Math.Max(waDip.Top + 8, waDip.Bottom - h - 10));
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

            // High-priority sticky recovery banner (wins over informational charging tips)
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

            // Fixed separate power source & battery rows
            SourceHeadlineText.Text = pp.SourceHeadline;
            BatteryPctText.Text = pp.BatteryPercent.HasValue ? $"{pp.BatteryPercent.Value}% battery" : "Battery --";
            BatteryLabelText.Text = pp.BatteryLabel;
            BatteryRateText.Text = pp.BatteryRateText;

            if (pp.IsStale || pp.FlowDirection == BatteryFlowDirection.Unavailable)
            {
                BatteryRateText.Foreground = muted;
                BatteryLabelText.Foreground = muted;
            }
            else if (pp.FlowDirection == BatteryFlowDirection.Uncertain)
            {
                BatteryRateText.Foreground = amber;
                BatteryLabelText.Foreground = amber;
            }
            else if (pp.FlowDirection == BatteryFlowDirection.Discharging)
            {
                BatteryRateText.Foreground = red;
                BatteryLabelText.Foreground = pp.IsOnAcPower == true ? red : secondary;
            }
            else if (pp.FlowDirection is BatteryFlowDirection.Charging or BatteryFlowDirection.AtChargeLimit)
            {
                BatteryRateText.Foreground = green;
                BatteryLabelText.Foreground = secondary;
            }
            else
            {
                BatteryRateText.Foreground = primary;
                BatteryLabelText.Foreground = secondary;
            }

            SourceDetailText.Text = pp.SourceDetail;
            SourceDetailText.Foreground = pp.IsMismatchInformational ? amber : muted;

            // "Why this reading?" evidence list
            if (_whyExpanded)
            {
                WhyDrawer.Visibility = Visibility.Visible;
                WhyEvidenceList.ItemsSource = pp.EvidenceRows;
                WhyNextStepText.Text = pp.RecommendedNextStep;
            }
            else
            {
                WhyDrawer.Visibility = Visibility.Collapsed;
            }

            // Effective profile & controls
            EffectiveProfileText.Text = level1
                ? $"{view.EffectiveProfileLabel} • {view.PolicyModeLabel}"
                : "Monitoring only";
            PolicyReasonText.Text = !level1
                ? $"Suggested: {view.EffectiveProfileLabel} (no changes applied)"
                : _controller.Decision.Headline;

            Level1Toggle.IsChecked = level1;
            AdaptiveToggle.IsChecked = view.IsAdaptiveEnabled;
            AdaptiveToggle.IsEnabled = level1;
            AutoHzToggle.IsChecked = cfg.AutoSwitchRefreshRate;
            AutoHzToggle.IsEnabled = level1;

            // Direct Return to Auto button whenever manual fan or recovery is active
            BtnDirectReturnToAuto.Visibility = view.ShowDirectReturnToAuto ? Visibility.Visible : Visibility.Collapsed;

            // Profile selector segmented RadioButtons (native UIA SelectionItem semantics)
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

            // Compact status strip
            CompactGpuText.Text = view.CompactGpuLabel;
            CompactDisplayText.Text = view.CompactDisplayLabel;
            CompactFanText.Text = view.CompactFanLabel;
            CompactFanText.Foreground = view.RecoveryBannerIsFanRetry ? red : secondary;

            // Clickable version & update badge
            UpdateCheckResult? latestUpdate = _controller.LatestUpdate;
            bool hasUpdate = latestUpdate is { Status: UpdateCheckStatus.UpdateAvailable, LatestVersion: not null };
            FlyoutVersionButton.Content = hasUpdate
                ? $"v{AppVersionInfo.Current} • Update v{latestUpdate!.LatestVersion}"
                : $"v{AppVersionInfo.Current}";
            StyleChip(FlyoutVersionButton, hasUpdate);
            FlyoutVersionButton.ToolTip = hasUpdate
                ? $"Update v{latestUpdate!.LatestVersion} is available — click to review release notes and install in Settings"
                : "Click to check for updates in Settings";

            // Collapsible Details content
            DetailsScroll.Visibility = _detailsExpanded ? Visibility.Visible : Visibility.Collapsed;
            if (_detailsExpanded)
            {
                var samples = _controller.History.GetSamples();
                FlyoutPowerChart.SetData(samples.Select(s => s.SignedBatteryWatts).ToList());
                FlyoutCpuChart.SetData(samples.Select(s => s.CpuPercent).ToList());
                FlyoutRamChart.SetData(samples.Select(s => s.RamPercent).ToList());

                double? cpuPct = snap.CpuUtilizationPercent.IsAvailable ? snap.CpuUtilizationPercent.Value : null;
                double? cpuGhz = snap.CpuFrequency.EffectiveGhz.IsAvailable ? snap.CpuFrequency.EffectiveGhz.Value : null;
                double? cpuW = snap.CpuPower.PackageWatts.IsAvailable ? snap.CpuPower.PackageWatts.Value : null;
                DetailCpuStatsText.Text = $"{(cpuPct.HasValue ? $"{cpuPct.Value:F0}%" : "--%")} • {(cpuGhz.HasValue ? $"{cpuGhz.Value:F2} GHz" : "-- GHz")}{(cpuW.HasValue ? $" • {cpuW.Value:F1} W" : "")}";
                DetailCpuLabel.Text = cpuPct.HasValue ? $"CPU ({cpuPct.Value:F0}%)" : "CPU";
                DetailRamLabel.Text = snap.Memory.UsedGb.IsAvailable && snap.Memory.TotalGb.IsAvailable
                    ? $"Memory ({snap.Memory.UsedGb.Value:F1}/{snap.Memory.TotalGb.Value:F0} GB)"
                    : "Memory";

                int currentHz = snap.PrimaryDisplay?.RefreshHz ?? 0;
                DisplayHzLabel.Text = currentHz > 0 ? $"Display refresh rate • {currentHz} Hz" : "Display refresh rate";
                RefreshHzChips(currentHz, level1);

                // Expected adapter combo
                string targetTag = cfg.DeclaredExternalAdapter.ToString();
                foreach (ComboBoxItem ci in AdapterCombo.Items)
                {
                    if (string.Equals(ci.Tag?.ToString(), targetTag, StringComparison.OrdinalIgnoreCase))
                    {
                        AdapterCombo.SelectedItem = ci;
                        break;
                    }
                }

                // Thermals & Fan preview-then-Apply
                string cpuT = th.CpuTempC.IsAvailable ? $"{th.CpuTempC.Value}°C" : "--";
                string gpuT = th.GpuTempC.IsAvailable ? $"{th.GpuTempC.Value}°C" : "--";
                DetailThermalText.Text = $"CPU {cpuT} • GPU {gpuT}";
                DetailFanTachText.Text = (th.Fan1Rpm.IsAvailable || th.Fan2Rpm.IsAvailable)
                    ? $"{(th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value.ToString("N0") : "--")} / {(th.Fan2Rpm.IsAvailable ? th.Fan2Rpm.Value.ToString("N0") : "--")} RPM"
                    : "Tachometer unavailable";

                bool verified029F = _controller.IsVerifiedBlade16Hid;
                bool oemOptIn = cfg.AllowAuditedOemHidControls;
                OemWriteControlsPanel.Visibility = verified029F && oemOptIn ? Visibility.Visible : Visibility.Collapsed;
                OemUnlockButton.Visibility = verified029F && !oemOptIn ? Visibility.Visible : Visibility.Collapsed;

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
                    FlyoutWatchdogBadgeText.Text = "Watchdog active (≥82°C CPU / ≥78°C GPU / ≥10s stale)";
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
                        ? "OEM Auto (watchdog standby until manual RPM)"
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
                    FlyoutBatCapLabel.Text = cap.HasValue ? (cap.Value == 100 ? "Battery cap • Off" : $"Battery cap • {cap.Value}%") : "Battery cap • Unavailable";
                    StyleChip(BtnBat60, cap == 60);
                    StyleChip(BtnBat80, cap == 80);
                    StyleChip(BtnBat100, cap == 100);
                    BtnBat60.IsEnabled = level1;
                    BtnBat80.IsEnabled = level1;
                    BtnBat100.IsEnabled = level1;

                    int? kbd = th.EcKeyboardBrightnessPercent is { IsAvailable: true } k ? k.Value : null;
                    if (!_kbdPreviewDirty && kbd.HasValue)
                    {
                        FlyoutKbdSlider.Value = kbd.Value;
                        FlyoutKbdLabel.Text = $"Backlight • {kbd.Value}%";
                    }
                    else if (!kbd.HasValue)
                    {
                        FlyoutKbdLabel.Text = "Backlight • Unavailable";
                    }
                    bool? logoOn = th.EcLidLogoOn is { IsAvailable: true } l ? l.Value : null;
                    BtnLidLogo.Content = logoOn == true ? "Logo On" : logoOn == false ? "Logo Off" : "Logo";
                    StyleChip(BtnLidLogo, logoOn == true);
                    BtnLidLogo.IsEnabled = level1;
                }

                // Non-critical notice banner
                if (!string.IsNullOrWhiteSpace(_controller.LastBannerMessage) && !view.ShowRecoveryBanner)
                {
                    NoticeBanner.Visibility = Visibility.Visible;
                    NoticeText.Text = _controller.LastBannerMessage;
                }
                else
                {
                    NoticeBanner.Visibility = Visibility.Collapsed;
                }
            }
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void RefreshHzChips(int currentHz, bool level1)
    {
        int[] rates = _controller.Inventory.AvailablePrimaryRefreshRates
            .Select(m => m.RefreshHz)
            .Distinct()
            .OrderBy(hz => hz)
            .ToArray();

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
                Margin = new Thickness(0, 0, 4, 4),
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

    private void OnToggleProfilesClick(object sender, RoutedEventArgs e)
    {
        _profilesExpanded = !_profilesExpanded;
        ProfileSelectorPanel.Visibility = _profilesExpanded ? Visibility.Visible : Visibility.Collapsed;
        BtnChangeProfile.Content = _profilesExpanded ? "Hide profiles" : "Change profile";
    }

    private void OnToggleDetailsClick(object sender, RoutedEventArgs e)
    {
        _detailsExpanded = !_detailsExpanded;
        DetailsChevron.Text = _detailsExpanded ? "\uE70D" : "\uE76C";
        RefreshView();
    }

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
            // Explicit preset button sends exactly one transaction.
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

    private void OnFlyoutKbdSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi || FlyoutKbdLabel is null) return;
        FlyoutKbdLabel.Text = $"Backlight • {(int)Math.Round(e.NewValue)}% (preview)";
        _kbdPreviewDirty = true;
    }

    private void OnApplyKbdClick(object sender, RoutedEventArgs e)
    {
        int pct = Math.Clamp((int)Math.Round(FlyoutKbdSlider.Value), 0, 100);
        _kbdPreviewDirty = false;
        _controller.SetOemKeyboardBrightness(pct);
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
