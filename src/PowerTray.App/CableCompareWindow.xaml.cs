using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using PowerTray.Core;

namespace PowerTray.App;

public partial class CableCompareWindow : Window
{
    private readonly AppController _controller;
    private readonly CableComparisonSession _session = new();
    private readonly DispatcherTimer _timer;

    internal CableCompareWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
        Closed += (_, _) =>
        {
            _timer.Stop();
            _session.Cancel();
        };
    }

    private void OnStartClick(object sender, RoutedEventArgs e)
    {
        string origin = (OriginCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Power Tray EC class";
        string expected = ExpectedRatingBox.Text.Trim();
        _session.Start(
            origin,
            expected,
            optionalChargerLabel: "",
            checklistConfirmed: ChecklistBox.IsChecked == true,
            _controller.Host.Clock.UtcNow,
            _controller.Snapshot.ConnectionGeneration);

        SetupCard.Visibility = Visibility.Collapsed;
        ReportCard.Visibility = Visibility.Collapsed;
        ProgressCard.Visibility = Visibility.Visible;
        BtnStart.Visibility = Visibility.Collapsed;
        _timer.Start();
        UpdateStageUi();
    }

    private void OnReconnectedClick(object sender, RoutedEventArgs e)
    {
        SaveCurrentMeterEntries();
        _session.ConfirmReconnected(_controller.Host.Clock.UtcNow, _controller.Snapshot.ConnectionGeneration);
        MeterContractBox.Text = "";
        MeterLiveBox.Text = "";
        UpdateStageUi();
    }

    private void OnCancelSessionClick(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        _session.Cancel();
        SetupCard.Visibility = Visibility.Visible;
        ProgressCard.Visibility = Visibility.Collapsed;
        ReportCard.Visibility = Visibility.Collapsed;
        BtnStart.Visibility = Visibility.Visible;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        TelemetrySnapshot snap = _controller.Snapshot;
        GpuAdapterInfo? dgpu = snap.Gpus.FirstOrDefault(g => g.IsDiscrete);
        bool? dgpuAwake = dgpu is null || dgpu.PowerState == GpuPowerState.Unknown
            ? null
            : dgpu.PowerState != GpuPowerState.SleepingD3;

        DateTimeOffset sampleTs = snap.Thermal.EcChargerWatts.IsAvailable
            ? snap.Thermal.EcChargerWatts.TimestampUtc
            : snap.Battery.SignedRateMw.IsAvailable
                ? snap.Battery.SignedRateMw.TimestampUtc
                : snap.CapturedAtUtc;

        var sample = new CableRunSample(
            TimestampUtc: sampleTs,
            ConnectionGeneration: snap.ConnectionGeneration,
            EcKind: snap.Thermal.EcChargerKind,
            EcClassWatts: snap.Thermal.EcChargerWatts.IsAvailable ? snap.Thermal.EcChargerWatts.Value : null,
            EcRawCode: snap.Thermal.EcChargerRawCode,
            SignedBatteryWatts: !snap.Battery.DirectionUncertain && snap.Battery.SignedRateMw.IsAvailable ? snap.Battery.SignedRateMw.Value / 1000.0 : null,
            HasCapacityTrend: snap.Battery.HasCapacityTrend,
            BatteryPercent: snap.Battery.ChargePercent.IsAvailable ? snap.Battery.ChargePercent.Value : null,
            ChargeLimitPercent: snap.Thermal.EcBatteryChargeLimitPercent is { IsAvailable: true } cap ? cap.Value : null,
            ProfileName: _controller.Decision.TargetVerified ? _controller.Decision.TargetProfile.ToString() : "Unverified",
            DiscreteGpuAwake: dgpuAwake,
            IsOnAcPower: snap.Battery.IsOnAcPower.IsAvailable ? snap.Battery.IsOnAcPower.Value : null);

        _session.RecordSample(sample, _controller.Host.Clock.UtcNow, snap.SystemSuspended);
        SaveCurrentMeterEntries();
        UpdateStageUi();
    }

    private void SaveCurrentMeterEntries()
    {
        string? runKey = _session.Stage switch
        {
            CableComparisonStage.RunA1Settling or CableComparisonStage.RunA1Capturing or CableComparisonStage.WaitForCableB => "A1",
            CableComparisonStage.RunBSettling or CableComparisonStage.RunBCapturing or CableComparisonStage.WaitForCableA2 => "B",
            CableComparisonStage.RunA2Settling or CableComparisonStage.RunA2Capturing or CableComparisonStage.Completed => "A2",
            _ => null,
        };
        if (runKey is null) return;

        double? contractW = double.TryParse(MeterContractBox.Text.Trim(), out double c) && c >= 0 ? c : null;
        double? liveW = double.TryParse(MeterLiveBox.Text.Trim(), out double l) && l >= 0 ? l : null;
        if (contractW.HasValue || liveW.HasValue)
        {
            _session.SetManualMeterReadings(runKey, contractW, liveW);
        }
    }

    private void UpdateStageUi()
    {
        CableComparisonStage st = _session.Stage;
        BtnReconnected.Visibility = st is CableComparisonStage.WaitForCableB or CableComparisonStage.WaitForCableA2
            ? Visibility.Visible
            : Visibility.Collapsed;

        switch (st)
        {
            case CableComparisonStage.RunA1Settling:
                StageHeadline.Text = "Run A1 (Original cable) — Settling (15s)";
                StageDetail.Text = "Leave the original cable plugged in while readings stabilize.";
                break;
            case CableComparisonStage.RunA1Capturing:
                StageHeadline.Text = "Run A1 (Original cable) — Capturing (60s)";
                StageDetail.Text = "Collecting distinct fresh telemetry samples. Keep workload steady.";
                break;
            case CableComparisonStage.WaitForCableB:
                StageHeadline.Text = "Swap to Cable B (Known 5 A / 100 W or 240 W)";
                StageDetail.Text = "Unplug the original cable, plug the known 5 A cable into the same charger output and laptop port, then click Reconnected.";
                break;
            case CableComparisonStage.RunBSettling:
                StageHeadline.Text = "Run B (Known 5 A cable) — Settling (15s)";
                StageDetail.Text = "Wait while readings stabilize on Cable B.";
                break;
            case CableComparisonStage.RunBCapturing:
                StageHeadline.Text = "Run B (Known 5 A cable) — Capturing (60s)";
                StageDetail.Text = "Collecting distinct fresh telemetry samples on Cable B.";
                break;
            case CableComparisonStage.WaitForCableA2:
                StageHeadline.Text = "Swap back to Cable A (Original cable)";
                StageDetail.Text = "Plug the original cable back into the exact same port, then click Reconnected.";
                break;
            case CableComparisonStage.RunA2Settling:
                StageHeadline.Text = "Run A2 (Original recheck) — Settling (15s)";
                StageDetail.Text = "Wait while readings stabilize on Cable A.";
                break;
            case CableComparisonStage.RunA2Capturing:
                StageHeadline.Text = "Run A2 (Original recheck) — Capturing (60s)";
                StageDetail.Text = "Collecting distinct fresh confirmation samples on Cable A.";
                break;
            case CableComparisonStage.Interrupted:
            case CableComparisonStage.Completed:
                _timer.Stop();
                ProgressCard.Visibility = Visibility.Collapsed;
                ReportCard.Visibility = Visibility.Visible;
                BtnStart.Content = "Restart";
                BtnStart.Visibility = Visibility.Visible;
                CableComparisonReport report = _session.BuildReport();
                ReportHeadline.Text = report.Headline;
                ReportNextStep.Text = report.NextStep;
                ReportPreviewBox.Text = _session.ExportRedactedSummary(AppVersionInfo.Current, Environment.UserName, Environment.MachineName);
                break;
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(ReportPreviewBox.Text))
        {
            System.Windows.Clipboard.SetText(ReportPreviewBox.Text);
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save Redacted Cable Comparison Summary",
            Filter = "Text files (*.txt)|*.txt",
            FileName = $"powertray-cable-compare-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
        };
        if (dlg.ShowDialog(this) == true)
        {
            File.WriteAllText(dlg.FileName, ReportPreviewBox.Text);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
