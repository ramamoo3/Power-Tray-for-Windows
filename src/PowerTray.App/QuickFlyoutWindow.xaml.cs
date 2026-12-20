using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PowerTray.Core;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;

namespace PowerTray.App;

public partial class QuickFlyoutWindow : Window
{
    private readonly AppController _controller;
    private readonly Action<int> _openDashboardTab;
    private readonly Action _onHidden;
    private bool _updatingUi;
    private bool _fanDrawerExpanded = true;
    private bool _isDraggingFanSlider;
    private bool _isDraggingKbdSlider;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private (int[] Rates, int CurrentHz, bool Enabled)? _lastHzChipsState;
    private (bool Level1, ProfileId Active)? _lastModeButtonState;
    private bool _chartThemeApplied;

    internal QuickFlyoutWindow(AppController controller, Action<int> openDashboardTab, Action onHidden)
    {
        _controller = controller;
        _openDashboardTab = openDashboardTab;
        _onHidden = onHidden;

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
            if (IsVisible) PositionBottomRight();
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
                Hide();
                _onHidden();
            }
        };
    }

    public void OnThemeChanged()
    {
        ApplyChartTheme();
        _chartThemeApplied = true;
        _lastModeButtonState = null;
        _lastHzChipsState = null;
    }

    public bool WasHiddenByDeactivateRecently(TimeSpan window) =>
        (DateTime.UtcNow - _lastDeactivatedUtc) <= window;

    public void PositionBottomRight()
    {
        Rect area = SystemParameters.WorkArea;
        FlyoutScroll.MaxHeight = Math.Max(360, area.Height - 36);
        UpdateLayout();
        double h = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;
        double w = ActualWidth > 1 ? ActualWidth : Width;
        Left = Math.Max(area.Left + 8, area.Right - w - 12);
        Top = Math.Max(area.Top + 8, area.Bottom - h - 12);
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

            AppConfig cfg = _controller.Config;
            bool level1 = cfg.AccessLevel == AccessLevel.Level1WindowsSafe;
            Level1Toggle.IsChecked = level1;
            AdaptiveToggle.IsChecked = cfg.AdaptiveEnabled;
            AdaptiveToggle.IsEnabled = level1;
            AutoHzToggle.IsChecked = cfg.AutoSwitchRefreshRate;
            AutoHzToggle.IsEnabled = level1;

            Brush green = (Brush)FindResource("PbSuccessBrush");
            Brush red = (Brush)FindResource("PbErrorBrush");
            Brush amber = (Brush)FindResource("PbWarningBrush");
            Brush muted = (Brush)FindResource("PbTextSecondary");
            Brush accent = (Brush)FindResource("PbAccentBrush");
            Brush indigo = (Brush)FindResource("PbIndigoBrush");
            Brush primary = (Brush)FindResource("PbTextPrimary");

            switch (_controller.Decision.State)
            {
                case GovernorState.PowerConstrained:
                    StatusBadgeText.Text = "Constrained";
                    StatusBadgeDot.Fill = amber;
                    break;
                case GovernorState.ReadOnly:
                    StatusBadgeText.Text = "Monitoring";
                    StatusBadgeDot.Fill = muted;
                    break;
                default:
                    StatusBadgeText.Text = "Active";
                    StatusBadgeDot.Fill = green;
                    break;
            }

            TelemetrySnapshot snap = _controller.Snapshot;
            BatterySnapshot bat = snap.Battery;
            ThermalFanSnapshot th = snap.Thermal;

            string chargerTag = th.EcChargerWatts.IsAvailable
                ? (th.EcChargerKind == "usb-c" ? $"{th.EcChargerWatts.Value}W USB-C" : $"{th.EcChargerWatts.Value}W AC")
                : "AC";
            BatteryPctInline.Text = bat.ChargePercent.IsAvailable ? $" • {bat.ChargePercent.Value}%" : "";

            double? cpuPkgW = snap.CpuPower.PackageWatts.IsAvailable ? snap.CpuPower.PackageWatts.Value : null;
            double? signedBatW = bat.SignedRateMw.IsAvailable ? bat.SignedRateMw.Value / 1000.0 : null;
            double? minChargerW = CpuPowerSnapshot.ComputeVerifiedMinChargerDrawWatts(
                cpuPkgW,
                signedBatW,
                bat.IsOnAcPower.IsAvailable ? bat.IsOnAcPower.Value : null);

            // Prevent misleading initial green flash on Razer 60W USB-C before the 3s physical mWh trend verifies sign.
            bool pendingLimitedAcSignCheck =
                bat.IsOnAcPower is { IsAvailable: true, Value: true } &&
                !bat.HasCapacityTrend &&
                th.EcChargerWatts is { IsAvailable: true, Value: <= 65 } &&
                bat.SignedRateMw is { IsAvailable: true, Value: > 10_000 };

            if (pendingLimitedAcSignCheck)
            {
                PowerArrowText.Text = "●";
                PowerArrowText.Foreground = amber;
                PowerWattsText.Text = "Verifying...";
                PowerWattsText.Foreground = primary;
                PowerSubText.Text = $"{chargerTag} • Checking flow";
            }
            else if (bat.SignedRateMw.IsAvailable)
            {
                double w = bat.SignedRateMw.Value / 1000.0;
                if (w > 0.05)
                {
                    PowerArrowText.Text = "▲";
                    PowerArrowText.Foreground = green;
                    PowerWattsText.Text = $"+{w:F1} W";
                    PowerWattsText.Foreground = green;
                    PowerSubText.Text = minChargerW.HasValue
                        ? $"{chargerTag} • ≥{minChargerW.Value:F0}W in"
                        : $"{chargerTag} • Charging";
                }
                else if (w < -0.05)
                {
                    PowerArrowText.Text = "▼";
                    PowerArrowText.Foreground = red;
                    PowerWattsText.Text = $"{w:F1} W";
                    PowerWattsText.Foreground = red;
                    PowerSubText.Text = bat.IsOnAcPower.IsAvailable && bat.IsOnAcPower.Value
                        ? $"Draining on {chargerTag}!"
                        : "System draw (battery)";
                }
                else
                {
                    PowerArrowText.Text = "●";
                    PowerArrowText.Foreground = green;
                    PowerWattsText.Text = "0.0 W";
                    PowerWattsText.Foreground = primary;
                    PowerSubText.Text = bat.IsOnAcPower.IsAvailable && bat.IsOnAcPower.Value
                        ? (minChargerW.HasValue ? $"{chargerTag} • ≥{minChargerW.Value:F0}W in" : $"{chargerTag} • Held at limit")
                        : "Battery idle";
                }
            }
            else
            {
                PowerArrowText.Text = "●";
                PowerArrowText.Foreground = muted;
                PowerWattsText.Text = bat.IsOnAcPower.IsAvailable && bat.IsOnAcPower.Value ? chargerTag : "Battery";
                PowerWattsText.Foreground = primary;
                PowerSubText.Text = "Rate unavailable";
            }

            CpuWattsInline.Text = cpuPkgW.HasValue ? $" • {cpuPkgW.Value:F1}W" : "";
            CpuPctText.Text = snap.CpuUtilizationPercent.IsAvailable ? $"{snap.CpuUtilizationPercent.Value:F0}%" : "--%";
            CpuGhzText.Text = snap.CpuFrequency.EffectiveGhz.IsAvailable ? $" • {snap.CpuFrequency.EffectiveGhz.Value:F2} GHz" : "";
            RamText.Text = snap.Memory.UsedGb.IsAvailable && snap.Memory.TotalGb.IsAvailable
                ? $"{snap.Memory.UsedGb.Value:F1} / {snap.Memory.TotalGb.Value:F0} GB"
                : "-- / -- GB";

            var samples = _controller.History.GetSamples();
            FlyoutPowerChart.SetData(samples.Select(s => s.SignedBatteryWatts).ToList());
            FlyoutCpuChart.SetData(samples.Select(s => s.CpuPercent).ToList());
            FlyoutRamChart.SetData(samples.Select(s => s.RamPercent).ToList());

            // Discrete GPU Tile
            GpuAdapterInfo? dgpu = snap.Gpus.FirstOrDefault(g => g.IsDiscrete);
            if (dgpu is null)
            {
                GpuPillTitle.Text = "Graphics";
                GpuStateText.Text = "Integrated Only";
                GpuBadgeCircle.Background = green;
                GpuPillCard.ToolTip = "Integrated graphics only. Click to open GPU & Apps.";
            }
            else
            {
                GpuPillTitle.Text = ShortenGpuName(dgpu.Name);
                string? liveStat = FormatCompactGpuLiveStat(dgpu);
                switch (dgpu.PowerState)
                {
                    case GpuPowerState.SleepingD3:
                        GpuStateText.Text = "Sleeping (D3)";
                        GpuBadgeCircle.Background = green;
                        GpuPillCard.ToolTip = $"{dgpu.Name} is sleeping in D3 (zero polling). Click to open GPU & Apps.";
                        break;
                    case GpuPowerState.DisplayRequired:
                        GpuStateText.Text = liveStat is not null ? $"Ext • {liveStat}" : "External Display";
                        GpuBadgeCircle.Background = indigo;
                        GpuPillCard.ToolTip = BuildGpuTooltip(dgpu);
                        break;
                    case GpuPowerState.AwakeD0Active:
                        GpuStateText.Text = liveStat is not null ? $"Active • {liveStat}" : "Active (D0)";
                        GpuBadgeCircle.Background = amber;
                        GpuPillCard.ToolTip = BuildGpuTooltip(dgpu);
                        break;
                    case GpuPowerState.AwakeD0Idle:
                        GpuStateText.Text = liveStat is not null ? $"Awake • {liveStat}" : "Awake (D0)";
                        GpuBadgeCircle.Background = amber;
                        GpuPillCard.ToolTip = BuildGpuTooltip(dgpu);
                        break;
                    default:
                        GpuStateText.Text = "Unknown";
                        GpuBadgeCircle.Background = muted;
                        GpuPillCard.ToolTip = "Click to open GPU & Apps.";
                        break;
                }
            }

            // Display Tile with inline clickable Hz chips
            var rates = _controller.Inventory.AvailablePrimaryRefreshRates;
            int currentHz = snap.PrimaryDisplay?.RefreshHz ?? rates.FirstOrDefault(r => r.IsCurrent)?.RefreshHz ?? 0;
            DisplayHzText.Text = snap.PrimaryDisplay is not null
                ? $"{snap.PrimaryDisplay.Width}×{snap.PrimaryDisplay.Height} • {snap.PrimaryDisplay.RefreshHz} Hz"
                : "Display • -- Hz";

            int[] hzList = rates.Select(r => r.RefreshHz).OrderBy(x => x).ToArray();
            if (_lastHzChipsState is null ||
                !_lastHzChipsState.Value.Rates.SequenceEqual(hzList) ||
                _lastHzChipsState.Value.CurrentHz != currentHz ||
                _lastHzChipsState.Value.Enabled != level1)
            {
                RebuildHzChips(hzList, currentHz, level1);
                _lastHzChipsState = (hzList, currentHz, level1);
            }

            // Thermals Tile
            if (th.CpuTempC.IsAvailable && th.GpuTempC.IsAvailable)
            {
                ThermalPillText.Text = $"CPU {th.CpuTempC.Value}° • GPU {th.GpuTempC.Value}°C";
                int maxT = Math.Max(th.CpuTempC.Value, th.GpuTempC.Value);
                ThermalPillText.Foreground = maxT >= 90 ? red : maxT >= 78 ? amber : primary;
            }
            else if (th.CpuTempC.IsAvailable)
            {
                ThermalPillText.Text = $"CPU {th.CpuTempC.Value}°C";
                ThermalPillText.Foreground = th.CpuTempC.Value >= 90 ? red : th.CpuTempC.Value >= 78 ? amber : primary;
            }
            else
            {
                ThermalPillText.Text = "Unavailable";
                ThermalPillText.Foreground = muted;
            }

            // Cooling Fans Tile + Inline Razer 0x029F Drawer
            bool verified029F = _controller.IsVerifiedBlade16Hid;
            bool oemReady = verified029F && cfg.AllowAuditedOemHidControls && level1;
            FanPillLabel.Text = th.EcFanMode.IsAvailable ? $"Fans ({th.EcFanMode.Value})" : "Cooling Fans";
            if (th.Fan1Rpm.IsAvailable || th.Fan2Rpm.IsAvailable)
            {
                int f1 = th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value : 0;
                int f2 = th.Fan2Rpm.IsAvailable ? th.Fan2Rpm.Value : 0;
                bool manualHighWhileCool =
                    th.EcFanMode.IsAvailable &&
                    string.Equals(th.EcFanMode.Value, "Manual", StringComparison.OrdinalIgnoreCase) &&
                    Math.Max(f1, f2) >= 3000 &&
                    th.CpuTempC.IsAvailable && th.CpuTempC.Value <= 68;
                FanPillText.Text = (f1 == 0 && f2 == 0)
                    ? "0 RPM (Silent)"
                    : $"{(th.Fan1Rpm.IsAvailable ? f1.ToString("N0") : "--")} / {(th.Fan2Rpm.IsAvailable ? f2.ToString("N0") : "--")}";
                FanPillText.Foreground = (f1 == 0 && f2 == 0) ? green : manualHighWhileCool ? amber : primary;
            }
            else
            {
                FanPillText.Text = "Unavailable";
                FanPillText.Foreground = muted;
            }

            if (verified029F && cfg.AllowAuditedOemHidControls)
            {
                FanChevron.Visibility = Visibility.Visible;
                FanChevron.Text = _fanDrawerExpanded ? "\uE70E" : "\uE70D";
                OemControlsCard.Visibility = _fanDrawerExpanded ? Visibility.Visible : Visibility.Collapsed;
                OemUnlockCard.Visibility = Visibility.Collapsed;
                RefreshOemControls(th, oemReady);
            }
            else if (verified029F)
            {
                FanChevron.Visibility = Visibility.Collapsed;
                OemControlsCard.Visibility = Visibility.Collapsed;
                OemUnlockCard.Visibility = Visibility.Visible;
            }
            else
            {
                FanChevron.Visibility = Visibility.Collapsed;
                OemControlsCard.Visibility = Visibility.Collapsed;
                OemUnlockCard.Visibility = Visibility.Collapsed;
            }

            // Segmented Mode Bar
            ProfileId activeProfile = cfg.ManualPinnedProfile ?? _controller.Decision.TargetProfile;
            var modeState = (level1, activeProfile);
            if (_lastModeButtonState != modeState)
            {
                StyleSegmentButton(BtnEco, level1 && activeProfile == ProfileId.Eco);
                StyleSegmentButton(BtnPortable, level1 && activeProfile == ProfileId.Portable);
                StyleSegmentButton(BtnBalanced, level1 && activeProfile == ProfileId.Balanced);
                StyleSegmentButton(BtnCompute, level1 && activeProfile == ProfileId.Compute);
                StyleSegmentButton(BtnPerformance, level1 && activeProfile == ProfileId.Performance);
                _lastModeButtonState = modeState;
            }

            // Adapter combo
            if (!AdapterCombo.IsDropDownOpen)
            {
                string targetTag = cfg.DeclaredExternalAdapter.ToString();
                foreach (ComboBoxItem item in AdapterCombo.Items)
                {
                    if (string.Equals(item.Tag?.ToString(), targetTag, StringComparison.Ordinal))
                    {
                        AdapterCombo.SelectedItem = item;
                        break;
                    }
                }
            }

            // Notification / warning strip
            string? notice = !string.IsNullOrWhiteSpace(_controller.LastBannerMessage)
                ? _controller.LastBannerMessage
                : _controller.Decision.Warnings.FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(notice))
            {
                NoticeText.Text = notice;
                NoticeBanner.Background = _controller.LastBannerIsSuccess && !string.IsNullOrWhiteSpace(_controller.LastBannerMessage)
                    ? (Brush)FindResource("PbSuccessFillBrush")
                    : (Brush)FindResource("PbWarningSubtleBg");
                NoticeBanner.Visibility = Visibility.Visible;
            }
            else
            {
                NoticeBanner.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void RebuildHzChips(int[] hzList, int currentHz, bool enabled)
    {
        DisplayHzChipsPanel.Children.Clear();
        // Keep compact Control Center fit (show up to 3 Hz chips; e.g. 60, 120, 240 Hz).
        IEnumerable<int> displayRates = hzList.Length > 3
            ? new[] { hzList[0], hzList[^1] }
            : hzList;

        foreach (int hz in displayRates)
        {
            bool active = hz == currentHz;
            var chip = new Button
            {
                Content = $"{hz} Hz",
                Style = (Style)FindResource(active ? "PbChipButtonActive" : "PbChipButton"),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 4, 2),
                FontSize = 10.5,
                IsEnabled = enabled && hzList.Length > 1,
                ToolTip = active ? $"Current refresh rate ({hz} Hz)" : $"Switch display to {hz} Hz",
            };
            int capturedHz = hz;
            chip.Click += (_, _) => _controller.SetRefreshRate(capturedHz);
            DisplayHzChipsPanel.Children.Add(chip);
        }
    }

    private void RefreshOemControls(ThermalFanSnapshot th, bool oemReady)
    {
        bool isManual = th.EcFanMode.IsAvailable &&
            string.Equals(th.EcFanMode.Value, "Manual", StringComparison.OrdinalIgnoreCase);
        int? targetRpm = _controller.ActiveManualFanRpm
            ?? (th.EcFanSetpointRpm is { IsAvailable: true } ? th.EcFanSetpointRpm.Value : null);

        BtnFanAuto.IsEnabled = oemReady;
        BtnFanQuiet.IsEnabled = oemReady;
        BtnFanMid.IsEnabled = oemReady;
        BtnFanCool.IsEnabled = oemReady;
        FlyoutFanSlider.IsEnabled = oemReady;

        StyleChip(BtnFanAuto, !isManual);
        StyleChip(BtnFanQuiet, isManual && targetRpm == 2200);
        StyleChip(BtnFanMid, isManual && targetRpm == 3000);
        StyleChip(BtnFanCool, isManual && targetRpm == 4000);

        if (!_isDraggingFanSlider)
        {
            int sliderVal = Math.Clamp(targetRpm ?? 2400, 2000, 5000);
            FlyoutFanSlider.Value = sliderVal;
            FlyoutFanSliderLabel.Text = isManual && targetRpm.HasValue
                ? $" • {targetRpm.Value:N0} RPM"
                : " • Auto";
        }

        int? batCap = th.EcBatteryChargeLimitPercent is { IsAvailable: true }
            ? th.EcBatteryChargeLimitPercent.Value
            : null;
        FlyoutBatCapLabel.Text = batCap.HasValue
            ? (batCap.Value == 100 ? "Battery Cap • Off" : $"Battery Cap • {batCap.Value}%")
            : "Battery Cap";
        BtnBat60.IsEnabled = oemReady;
        BtnBat80.IsEnabled = oemReady;
        BtnBat100.IsEnabled = oemReady;
        StyleChip(BtnBat60, batCap == 60);
        StyleChip(BtnBat80, batCap == 80);
        StyleChip(BtnBat100, batCap == 100);

        int? kbdPct = th.EcKeyboardBrightnessPercent is { IsAvailable: true }
            ? th.EcKeyboardBrightnessPercent.Value
            : null;
        FlyoutKbdSlider.IsEnabled = oemReady;
        if (!_isDraggingKbdSlider && kbdPct.HasValue)
        {
            FlyoutKbdSlider.Value = kbdPct.Value;
            FlyoutKbdLabel.Text = $"Backlight • {kbdPct.Value}%";
        }
        else if (!_isDraggingKbdSlider)
        {
            FlyoutKbdLabel.Text = "Backlight";
        }

        bool? logoOn = th.EcLidLogoOn is { IsAvailable: true } ? th.EcLidLogoOn.Value : null;
        BtnLidLogo.IsEnabled = oemReady;
        BtnLidLogo.Content = logoOn.HasValue ? (logoOn.Value ? "Logo On" : "Logo Off") : "Logo";
        StyleChip(BtnLidLogo, logoOn == true);
    }

    private void ApplyChartTheme()
    {
        Brush grid = (Brush)FindResource("PbChartGrid");
        Brush bg = (Brush)FindResource("PbChartBg");

        FlyoutPowerChart.ChartBackground = bg;
        FlyoutPowerChart.GridBrush = grid;
        FlyoutPowerChart.PositiveBrush = (Brush)FindResource("PbSuccessBrush");
        FlyoutPowerChart.PositiveFillBrush = (Brush)FindResource("PbSuccessFillBrush");
        FlyoutPowerChart.NegativeBrush = (Brush)FindResource("PbErrorBrush");
        FlyoutPowerChart.NegativeFillBrush = (Brush)FindResource("PbErrorFillBrush");

        FlyoutCpuChart.ChartBackground = bg;
        FlyoutCpuChart.GridBrush = grid;
        FlyoutCpuChart.StrokeBrush = (Brush)FindResource("PbAccentBrush");
        FlyoutCpuChart.FillBrush = (Brush)FindResource("PbAccentFillBrush");

        FlyoutRamChart.ChartBackground = bg;
        FlyoutRamChart.GridBrush = grid;
        FlyoutRamChart.StrokeBrush = (Brush)FindResource("PbRamBrush");
        FlyoutRamChart.FillBrush = (Brush)FindResource("PbRamFillBrush");
    }

    internal static string ShortenGpuName(string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return "Discrete GPU";
        string s = fullName
            .Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Laptop GPU", "", StringComparison.OrdinalIgnoreCase)
            .Replace("AMD Radeon(TM) ", "Radeon ", StringComparison.OrdinalIgnoreCase)
            .Replace("AMD ", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
        return string.IsNullOrEmpty(s) ? "Discrete GPU" : s;
    }

    private static string? FormatCompactGpuLiveStat(GpuAdapterInfo gpu)
    {
        if (gpu.UtilizationPercent.HasValue && gpu.DedicatedVramUsedMb.HasValue)
        {
            string vram = gpu.DedicatedVramUsedMb.Value >= 1024.0
                ? $"{gpu.DedicatedVramUsedMb.Value / 1024.0:F1}G"
                : $"{Math.Round(gpu.DedicatedVramUsedMb.Value):F0}M";
            return $"{gpu.UtilizationPercent.Value:F0}% • {vram}";
        }
        if (gpu.UtilizationPercent.HasValue)
        {
            return $"{gpu.UtilizationPercent.Value:F0}%";
        }
        if (gpu.DedicatedVramUsedMb.HasValue)
        {
            return GpuActivityClassifier.FormatVramCompact(gpu.DedicatedVramUsedMb.Value, null);
        }
        return null;
    }

    private void StyleSegmentButton(Button btn, bool isActive)
    {
        btn.Style = (Style)FindResource(isActive ? "PbSegmentButtonActive" : "PbSegmentButton");
    }

    private void StyleChip(Button btn, bool isActive)
    {
        btn.Style = (Style)FindResource(isActive ? "PbChipButtonActive" : "PbChipButton");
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
        if (_updatingUi || sender is not Button btn) return;
        if (Enum.TryParse(btn.Tag?.ToString(), out ProfileId id))
        {
            _controller.SelectProfile(id);
        }
    }

    private void OnAdapterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || AdapterCombo.SelectedItem is not ComboBoxItem item) return;
        if (Enum.TryParse(item.Tag?.ToString(), out UserDeclaredAdapter adapter))
        {
            _controller.SetDeclaredAdapter(adapter);
        }
    }

    private void OnFanTileClick(object sender, MouseButtonEventArgs e)
    {
        if (_controller.IsVerifiedBlade16Hid && _controller.Config.AllowAuditedOemHidControls)
        {
            _fanDrawerExpanded = !_fanDrawerExpanded;
            RefreshView();
            PositionBottomRight();
        }
        else
        {
            _openDashboardTab(1);
        }
    }

    private void OnFanPresetClick(object sender, RoutedEventArgs e)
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

    private void OnFlyoutFanSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi || FlyoutFanSliderLabel is null) return;
        int rpm = (int)(Math.Round(e.NewValue / 100.0) * 100);
        FlyoutFanSliderLabel.Text = $" • {rpm:N0} RPM";
    }

    private void OnFlyoutFanDragStarted(object sender, DragStartedEventArgs e) => _isDraggingFanSlider = true;

    private void OnFlyoutFanDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isDraggingFanSlider = false;
        CommitFlyoutFanSlider();
    }

    private void OnFlyoutFanMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingFanSlider && !_updatingUi)
        {
            CommitFlyoutFanSlider();
        }
    }

    private void OnFlyoutFanKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            CommitFlyoutFanSlider();
        }
    }

    private void CommitFlyoutFanSlider()
    {
        int rpm = (int)(Math.Round(FlyoutFanSlider.Value / 100.0) * 100);
        rpm = Math.Clamp(rpm, RazerEcProtocol.Blade16MinManualRpm, RazerEcProtocol.Blade16MaxManualRpm);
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
        FlyoutKbdLabel.Text = $"Backlight • {(int)Math.Round(e.NewValue)}%";
    }

    private void OnFlyoutKbdDragStarted(object sender, DragStartedEventArgs e) => _isDraggingKbdSlider = true;

    private void OnFlyoutKbdDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isDraggingKbdSlider = false;
        CommitFlyoutKbdSlider();
    }

    private void OnFlyoutKbdMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingKbdSlider && !_updatingUi)
        {
            CommitFlyoutKbdSlider();
        }
    }

    private void OnFlyoutKbdKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            CommitFlyoutKbdSlider();
        }
    }

    private void CommitFlyoutKbdSlider()
    {
        int pct = Math.Clamp((int)Math.Round(FlyoutKbdSlider.Value), 0, 100);
        _controller.SetOemKeyboardBrightness(pct);
    }

    private void OnLidLogoToggleClick(object sender, RoutedEventArgs e)
    {
        bool currentOn = _controller.Snapshot.Thermal.EcLidLogoOn is { IsAvailable: true, Value: true };
        _controller.SetOemLidLogoPower(!currentOn);
    }

    private static string BuildGpuTooltip(GpuAdapterInfo gpu)
    {
        var lines = new List<string> { gpu.Name };
        if (gpu.UtilizationPercent.HasValue || gpu.DedicatedVramUsedMb.HasValue)
        {
            string util = gpu.UtilizationPercent.HasValue ? $"{gpu.UtilizationPercent.Value:F0}% util" : "";
            string vram = gpu.DedicatedVramUsedMb.HasValue
                ? $"VRAM {GpuActivityClassifier.FormatVramCompact(gpu.DedicatedVramUsedMb.Value, gpu.DedicatedVramTotalMb)}"
                : "";
            lines.Add(string.Join(" • ", new[] { util, vram }.Where(s => !string.IsNullOrEmpty(s))));
        }
        if (gpu.ActiveVramProcesses is { Count: > 0 })
        {
            lines.Add("Held by: " + string.Join(", ", gpu.ActiveVramProcesses));
        }
        lines.Add("Click to open GPU & Apps");
        return string.Join("\n", lines);
    }

    private void OnOpenDashboardClick(object sender, RoutedEventArgs e) => _openDashboardTab(0);
    private void OnOpenThermalsClick(object sender, MouseButtonEventArgs e) => _openDashboardTab(1);
    private void OnOpenGpuCardClick(object sender, MouseButtonEventArgs e) => _openDashboardTab(3);
    private void OnOpenGpuClick(object sender, RoutedEventArgs e) => _openDashboardTab(3);
    private void OnOpenSettingsClick(object sender, MouseButtonEventArgs e) => _openDashboardTab(6);
    private void OnRestoreClick(object sender, RoutedEventArgs e) => _controller.RestoreOemSettings();

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Hide();
        _onHidden();
    }
}
