using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PowerTray.Core;
using Brush = System.Windows.Media.Brush;

namespace PowerTray.App;

public partial class QuickFlyoutWindow : Window
{
    private readonly AppController _controller;
    private readonly Action<int> _openDashboardTab;
    private readonly Action _onHidden;
    private bool _updatingUi;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private int[] _lastRenderedRates = Array.Empty<int>();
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
    }

    public bool WasHiddenByDeactivateRecently(TimeSpan window) =>
        (DateTime.UtcNow - _lastDeactivatedUtc) <= window;

    public void PositionBottomRight()
    {
        UpdateLayout();
        double h = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;
        double w = ActualWidth > 1 ? ActualWidth : Width;
        Rect area = SystemParameters.WorkArea;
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

            bool level1 = _controller.Config.AccessLevel == AccessLevel.Level1WindowsSafe;
            Level1Toggle.IsChecked = level1;
            AdaptiveToggle.IsChecked = _controller.Config.AdaptiveEnabled;
            AdaptiveToggle.IsEnabled = level1;

            StatusBadgeText.Text = _controller.Decision.State switch
            {
                GovernorState.PowerConstrained => "Constrained",
                GovernorState.ReadOnly => "Monitoring",
                _ => "Active",
            };

            TelemetrySnapshot snap = _controller.Snapshot;
            BatterySnapshot bat = snap.Battery;
            ThermalFanSnapshot th = snap.Thermal;

            string chargerTag = th.EcChargerWatts.IsAvailable
                ? (th.EcChargerKind == "usb-c" ? $"{th.EcChargerWatts.Value}W USB-C" : $"{th.EcChargerWatts.Value}W AC")
                : "AC";
            BatteryPctInline.Text = bat.ChargePercent.IsAvailable ? $" • {bat.ChargePercent.Value}%" : "";
            Brush green = (Brush)FindResource("PbSuccessBrush");
            Brush red = (Brush)FindResource("PbErrorBrush");
            Brush amber = (Brush)FindResource("PbWarningBrush");
            Brush muted = (Brush)FindResource("PbTextSecondary");
            Brush accent = (Brush)FindResource("PbAccentBrush");
            Brush primary = (Brush)FindResource("PbTextPrimary");

            double? cpuPkgW = snap.CpuPower.PackageWatts.IsAvailable ? snap.CpuPower.PackageWatts.Value : null;
            double? signedBatW = bat.SignedRateMw.IsAvailable ? bat.SignedRateMw.Value / 1000.0 : null;
            double? minChargerW = CpuPowerSnapshot.ComputeVerifiedMinChargerDrawWatts(
                cpuPkgW,
                signedBatW,
                bat.IsOnAcPower.IsAvailable ? bat.IsOnAcPower.Value : null);

            // Prevent a misleading initial green flash on Razer 60W USB-C before the 3s physical mWh trend verifies sign.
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

            // CPU + RAM values
            CpuWattsInline.Text = cpuPkgW.HasValue ? $" • {cpuPkgW.Value:F1}W" : "";
            CpuPctText.Text = snap.CpuUtilizationPercent.IsAvailable ? $"{snap.CpuUtilizationPercent.Value:F0}%" : "--%";
            CpuGhzText.Text = snap.CpuFrequency.EffectiveGhz.IsAvailable ? $" • {snap.CpuFrequency.EffectiveGhz.Value:F2} GHz" : "";
            RamText.Text = snap.Memory.UsedGb.IsAvailable && snap.Memory.TotalGb.IsAvailable
                ? $"{snap.Memory.UsedGb.Value:F1} / {snap.Memory.TotalGb.Value:F0} GB"
                : "-- / -- GB";

            // Update mini live Task-Manager sparklines
            var samples = _controller.History.GetSamples();
            FlyoutPowerChart.SetData(samples.Select(s => s.SignedBatteryWatts).ToList());
            FlyoutCpuChart.SetData(samples.Select(s => s.CpuPercent).ToList());
            FlyoutRamChart.SetData(samples.Select(s => s.RamPercent).ToList());

            // Wake-safe dGPU pill with live % & VRAM ONLY when already awake (D0)
            GpuAdapterInfo? dgpu = snap.Gpus.FirstOrDefault(g => g.IsDiscrete);
            if (dgpu is null)
            {
                GpuPillTitle.Text = "Graphics";
                GpuStateText.Text = "Integrated Only";
                GpuStatusDot.Fill = green;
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
                        GpuStatusDot.Fill = green;
                        GpuPillCard.ToolTip = $"{dgpu.Name} is sleeping in D3 (zero polling). Click to open GPU & Apps.";
                        break;
                    case GpuPowerState.DisplayRequired:
                        GpuStateText.Text = liveStat is not null ? $"Ext. Display • {liveStat}" : "External Display";
                        GpuStatusDot.Fill = accent;
                        GpuPillCard.ToolTip = BuildGpuTooltip(dgpu);
                        break;
                    case GpuPowerState.AwakeD0Active:
                        GpuStateText.Text = liveStat is not null ? $"Active • {liveStat}" : "Active (D0)";
                        GpuStatusDot.Fill = amber;
                        GpuPillCard.ToolTip = BuildGpuTooltip(dgpu);
                        break;
                    case GpuPowerState.AwakeD0Idle:
                        GpuStateText.Text = liveStat is not null ? $"Awake • {liveStat}" : "Awake (D0)";
                        GpuStatusDot.Fill = amber;
                        GpuPillCard.ToolTip = BuildGpuTooltip(dgpu);
                        break;
                    default:
                        GpuStateText.Text = "Unknown";
                        GpuStatusDot.Fill = muted;
                        GpuPillCard.ToolTip = "Click to open GPU & Apps.";
                        break;
                }
            }

            // Verified live Display pill
            DisplayHzText.Text = snap.PrimaryDisplay is not null
                ? $"{snap.PrimaryDisplay.Width}×{snap.PrimaryDisplay.Height} • {snap.PrimaryDisplay.RefreshHz} Hz"
                : "-- Hz";

            // Read-only Thermals & Fans pills
            if (th.CpuTempC.IsAvailable && th.GpuTempC.IsAvailable)
            {
                ThermalPillText.Text = $"CPU {th.CpuTempC.Value}°C • GPU {th.GpuTempC.Value}°C";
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

            FanPillLabel.Text = th.EcFanMode.IsAvailable ? $"Fans ({th.EcFanMode.Value})" : "Fans (Read-Only)";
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
                    : $"{(th.Fan1Rpm.IsAvailable ? f1.ToString("N0") : "--")} / {(th.Fan2Rpm.IsAvailable ? f2.ToString("N0") : "--")} RPM";
                FanPillText.Foreground = (f1 == 0 && f2 == 0) ? green : manualHighWhileCool ? amber : primary;
            }
            else
            {
                FanPillText.Text = "Unavailable";
                FanPillText.Foreground = muted;
            }

            // Mode buttons highlight active choice in Windows accent color (only restyle on change)
            ProfileId activeProfile = _controller.Config.ManualPinnedProfile ?? _controller.Decision.TargetProfile;
            var modeState = (level1, activeProfile);
            if (_lastModeButtonState != modeState)
            {
                StyleModeButton(BtnEco, level1 && activeProfile == ProfileId.Eco);
                StyleModeButton(BtnPortable, level1 && activeProfile == ProfileId.Portable);
                StyleModeButton(BtnBalanced, level1 && activeProfile == ProfileId.Balanced);
                StyleModeButton(BtnCompute, level1 && activeProfile == ProfileId.Compute);
                StyleModeButton(BtnPerformance, level1 && activeProfile == ProfileId.Performance);
                _lastModeButtonState = modeState;
            }

            // Adapter combo (never disturb open dropdown)
            if (!AdapterCombo.IsDropDownOpen)
            {
                string targetTag = _controller.Config.DeclaredExternalAdapter.ToString();
                foreach (ComboBoxItem item in AdapterCombo.Items)
                {
                    if (string.Equals(item.Tag?.ToString(), targetTag, StringComparison.Ordinal))
                    {
                        AdapterCombo.SelectedItem = item;
                        break;
                    }
                }
            }

            // Refresh rate combo (never disturb open dropdown)
            var rates = _controller.Inventory.AvailablePrimaryRefreshRates;
            int[] hzList = rates.Select(r => r.RefreshHz).ToArray();
            if (!RefreshCombo.IsDropDownOpen)
            {
                if (!hzList.SequenceEqual(_lastRenderedRates))
                {
                    RefreshCombo.Items.Clear();
                    foreach (DisplayModeInfo m in rates)
                    {
                        RefreshCombo.Items.Add(new ComboBoxItem { Content = $"{m.RefreshHz} Hz", Tag = m.RefreshHz });
                    }
                    _lastRenderedRates = hzList;
                }

                int currentHz = snap.PrimaryDisplay?.RefreshHz
                    ?? rates.FirstOrDefault(r => r.IsCurrent)?.RefreshHz ?? 0;
                foreach (ComboBoxItem item in RefreshCombo.Items)
                {
                    if (item.Tag is int hz && hz == currentHz)
                    {
                        RefreshCombo.SelectedItem = item;
                        break;
                    }
                }
            }
            RefreshCombo.IsEnabled = level1 && rates.Count > 1;

            // Compact notification / warning strip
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

    private void StyleModeButton(System.Windows.Controls.Button btn, bool isActive)
    {
        btn.Style = (Style)FindResource(isActive ? "PbAccentButton" : "PbButton");
    }

    private void OnLevel1ToggleClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        bool enable = Level1Toggle.IsChecked == true;
        _controller.SetAccessLevel(enable ? AccessLevel.Level1WindowsSafe : AccessLevel.Level0Monitoring);
    }

    private void OnAdaptiveToggleClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _controller.SetAdaptiveEnabled(AdaptiveToggle.IsChecked == true);
    }

    private void OnModeClick(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not System.Windows.Controls.Button btn) return;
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

    private void OnRefreshChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || RefreshCombo.SelectedItem is not ComboBoxItem item) return;
        if (item.Tag is int hz)
        {
            _controller.SetRefreshRate(hz);
        }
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
    private void OnRestoreClick(object sender, RoutedEventArgs e) => _controller.RestoreOemSettings();

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Hide();
        _onHidden();
    }
}
