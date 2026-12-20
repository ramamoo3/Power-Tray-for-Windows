using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using PowerTray.Core;
using Forms = System.Windows.Forms;

namespace PowerTray.App;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private EventWaitHandle? _requestExitEvent;
    private ManualResetEventSlim? _shutdownSignal;
    private Thread? _activateListenerThread;

    private AppController? _controller;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ContextMenuStrip? _trayMenu;
    private Forms.ToolStripMenuItem? _menuStatusHeader;
    private Forms.ToolStripMenuItem? _menuAdaptive;
    private Forms.ToolStripMenuItem? _menuPowerControl;
    private readonly Dictionary<ProfileId, Forms.ToolStripMenuItem> _menuProfiles = new();

    private System.Drawing.Icon? _currentTrayIconHandle;
    private (bool IsTaskbarDark, bool Level1, bool Constrained)? _lastTrayIconKey;
    private string? _lastTrayTooltip;
    private QuickFlyoutWindow? _flyout;
    private DashboardWindow? _dashboard;
    private System.Threading.Timer? _bgTrimTimer;
    private bool _exiting;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

    protected override void OnStartup(StartupEventArgs e)
    {
        // CRITICAL GPU SAFETY: Disable WPF Direct3D rendering BEFORE creating any window.
        // Guarantees Power Tray can NEVER create a GPU context or wake the RTX 4080.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        base.OnStartup(e);

        string mutexName = $"Local\\PowerTray.SingleInstance.{Environment.UserName}";
        string activateName = $"Local\\PowerTray.Activate.{Environment.UserName}";
        string requestExitName = $"Local\\PowerTray.RequestExit.{Environment.UserName}";
        _singleInstanceMutex = new Mutex(initiallyOwned: true, mutexName, out bool isNewInstance);
        if (!isNewInstance)
        {
            // Silently bring the already-running instance's Quick Panel to the front (no modal popup!).
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(activateName);
                existingEvent.Set();
            }
            catch
            {
                // Fallback only if existing instance isn't listening yet.
                System.Windows.MessageBox.Show(
                    "Power Tray is already running in your system tray.",
                    "Power Tray",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        StartSingleInstanceListener(activateName, requestExitName);

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _controller = new AppController();
        ThemeManager.ApplySystemTheme(this, _controller.Config.UseWindowsAccentColor);
        _controller.StateUpdated += OnStateUpdated;
        _controller.NotificationRequested += OnNotificationRequested;
        _controller.ThemePreferenceChanged += OnThemePreferenceChanged;

        _bgTrimTimer = new System.Threading.Timer(_ => TrimWorkingSetIfHidden(), null, Timeout.Infinite, Timeout.Infinite);

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SessionEnding += OnSessionEnding;

        InitializeTrayIcon();
        UpdateTrayVisuals();

        // Show the compact G-Helper-style flyout right away on interactive launch
        // unless started with --minimized.
        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
        {
            ShowQuickFlyout();
        }
        else
        {
            UpdateUiVisibility();
        }
    }

    private void StartSingleInstanceListener(string activateName, string requestExitName)
    {
        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, activateName);
            _requestExitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, requestExitName);
            _shutdownSignal = new ManualResetEventSlim(false);
            _activateListenerThread = new Thread(() =>
            {
                WaitHandle[] handles = { _activateEvent, _requestExitEvent, _shutdownSignal.WaitHandle };
                while (!_exiting)
                {
                    try
                    {
                        int signaled = WaitHandle.WaitAny(handles);
                        if (_exiting) break;
                        if (signaled == 0)
                        {
                            Dispatcher.BeginInvoke(ShowQuickFlyout);
                        }
                        else if (signaled == 1)
                        {
                            // Narrow same-user graceful shutdown request for installers/updaters.
                            // Never force-exits if fan Auto confirmation fails.
                            Dispatcher.BeginInvoke(() => ExitApplicationCore(interactive: false, forceExitWithPending: false));
                        }
                        else
                        {
                            break;
                        }
                    }
                    catch
                    {
                        break;
                    }
                }
            })
            {
                Name = "PowerTray.SingleInstanceListener",
                IsBackground = true,
            };
            _activateListenerThread.Start();
        }
        catch
        {
            // Non-fatal if named event cannot be created.
        }
    }

    private void InitializeTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip
        {
            Renderer = new FluentTrayMenuRenderer(ThemeManager.Current.IsDarkMode, ThemeManager.AccentDrawingColor),
            Font = new System.Drawing.Font("Segoe UI", 9.5f),
            ShowCheckMargin = true,
            ShowImageMargin = false,
        };

        _menuStatusHeader = new Forms.ToolStripMenuItem($"Power Tray v{AppVersionInfo.Current}") { Enabled = false };
        menu.Items.Add(_menuStatusHeader);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var openQuick = new Forms.ToolStripMenuItem("Open Quick Panel", null, (_, _) => Dispatcher.Invoke(ShowQuickFlyout))
        {
            Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold),
        };
        menu.Items.Add(openQuick);
        menu.Items.Add(new Forms.ToolStripMenuItem("Open Analytics & Settings", null, (_, _) => Dispatcher.Invoke(ShowDashboard)));
        menu.Items.Add(new Forms.ToolStripSeparator());

        _menuAdaptive = new Forms.ToolStripMenuItem("Adaptive Mode", null, (_, _) =>
        {
            if (_controller is null) return;
            bool turnOn = !_controller.Config.AdaptiveEnabled;
            if (turnOn && _controller.Config.AccessLevel != AccessLevel.Level1WindowsSafe)
            {
                _controller.SetAccessLevel(AccessLevel.Level1WindowsSafe);
            }
            _controller.SetAdaptiveEnabled(turnOn);
        });
        menu.Items.Add(_menuAdaptive);
        menu.Items.Add(new Forms.ToolStripSeparator());

        AddProfileMenuItem(menu, ProfileId.Eco, "Eco Mode");
        AddProfileMenuItem(menu, ProfileId.Portable, "Portable Mode (100W USB-C)");
        AddProfileMenuItem(menu, ProfileId.Balanced, "Balanced Mode");
        AddProfileMenuItem(menu, ProfileId.Compute, "Compute Mode (Local AI)");
        AddProfileMenuItem(menu, ProfileId.Performance, "Performance Mode");

        menu.Items.Add(new Forms.ToolStripSeparator());
        _menuPowerControl = new Forms.ToolStripMenuItem("Power Control Active", null, (_, _) =>
        {
            if (_controller is null) return;
            bool isCurrentlyOn = _controller.Config.AccessLevel == AccessLevel.Level1WindowsSafe;
            _controller.SetAccessLevel(isCurrentlyOn ? AccessLevel.Level0Monitoring : AccessLevel.Level1WindowsSafe);
        });
        menu.Items.Add(_menuPowerControl);
        menu.Items.Add(new Forms.ToolStripMenuItem("Restore OEM Settings", null, (_, _) => _controller?.RestoreOemSettings()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Exit Power Tray", null, (_, _) => Dispatcher.Invoke(ExitApplication)));

        menu.Opening += (_, _) => RefreshTrayMenuState();
        _trayMenu = menu;

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "Power Tray",
            Visible = true,
            ContextMenuStrip = menu,
        };

        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                Dispatcher.Invoke(ToggleQuickFlyout);
            }
        };
    }

    private void AddProfileMenuItem(Forms.ContextMenuStrip menu, ProfileId id, string label)
    {
        var item = new Forms.ToolStripMenuItem(label, null, (_, _) => _controller?.SelectProfile(id));
        _menuProfiles[id] = item;
        menu.Items.Add(item);
    }

    private void RefreshTrayMenuState()
    {
        if (_controller is null) return;

        AppConfig cfg = _controller.Config;
        TelemetrySnapshot snap = _controller.Snapshot;
        GovernorDecision dec = _controller.Decision;
        bool level1 = cfg.AccessLevel == AccessLevel.Level1WindowsSafe;

        if (_menuStatusHeader is not null)
        {
            var parts = new List<string>();
            if (snap.Thermal.EcChargerWatts.IsAvailable)
            {
                parts.Add(snap.Thermal.EcChargerKind == "usb-c"
                    ? $"{snap.Thermal.EcChargerWatts.Value}W USB-C"
                    : $"{snap.Thermal.EcChargerWatts.Value}W AC");
            }
            else if (snap.Battery.IsOnAcPower.IsAvailable)
            {
                parts.Add(snap.Battery.IsOnAcPower.Value ? "AC" : "Battery");
            }

            if (snap.Battery.ChargePercent.IsAvailable)
            {
                parts.Add($"{snap.Battery.ChargePercent.Value}%");
            }
            if (snap.Battery.SignedRateMw.IsAvailable)
            {
                double w = snap.Battery.SignedRateMw.Value / 1000.0;
                parts.Add(Math.Abs(w) < 0.05 ? "0.0W" : w > 0 ? $"+{w:F1}W" : $"{w:F1}W");
            }
            if (snap.CpuPower.PackageWatts.IsAvailable)
            {
                parts.Add($"CPU {snap.CpuPower.PackageWatts.Value:F0}W");
            }

            _menuStatusHeader.Text = parts.Count > 0
                ? string.Join(" • ", parts)
                : $"Power Tray v{AppVersionInfo.Current}";
        }

        if (_menuAdaptive is not null)
        {
            _menuAdaptive.Checked = level1 && cfg.AdaptiveEnabled;
        }

        if (_menuPowerControl is not null)
        {
            _menuPowerControl.Checked = level1;
            _menuPowerControl.Text = level1 ? "Power Control (Active)" : "Power Control (Paused — Monitoring)";
        }

        ProfileId active = cfg.ManualPinnedProfile ?? dec.TargetProfile;
        foreach (var kv in _menuProfiles)
        {
            kv.Value.Checked = level1 && kv.Key == active;
            kv.Value.Enabled = level1;
        }
    }

    private void UpdateUiVisibility()
    {
        bool anyVisible = (_flyout is { IsVisible: true }) || (_dashboard is { IsVisible: true });
        _controller?.SetUiVisible(anyVisible);

        if (anyVisible)
        {
            try { _bgTrimTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        }
        else
        {
            // Gently trim idle WPF SoftwareOnly backbuffer pages 2.5s after hiding to tray.
            try { _bgTrimTimer?.Change(2500, Timeout.Infinite); } catch { }
        }
    }

    private void TrimWorkingSetIfHidden()
    {
        if (_exiting) return;
        bool anyVisible = false;
        try
        {
            Dispatcher.Invoke(() =>
            {
                anyVisible = (_flyout is { IsVisible: true }) || (_dashboard is { IsVisible: true });
            });
        }
        catch
        {
            return;
        }

        if (anyVisible) return;

        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }
        catch
        {
            // Best-effort memory trim.
        }
    }

    private void ToggleQuickFlyout()
    {
        if (_flyout is { IsVisible: true })
        {
            _flyout.Hide();
            UpdateUiVisibility();
            return;
        }

        // Prevent classic Windows tray race: clicking the tray icon while the flyout is open
        // triggers Deactivated -> Hide() milliseconds before MouseClick arrives.
        if (_flyout is not null && _flyout.WasHiddenByDeactivateRecently(TimeSpan.FromMilliseconds(300)))
        {
            return;
        }

        ShowQuickFlyout();
    }

    internal void ShowQuickFlyout()
    {
        if (_controller is null) return;
        if (_flyout is null)
        {
            _flyout = new QuickFlyoutWindow(_controller, ShowDashboard, UpdateUiVisibility);
        }
        _flyout.RefreshView();
        _flyout.Show();
        // Position AFTER Show() so ActualHeight is measured on first launch (prevents off-screen rendering).
        _flyout.PositionBottomRight();
        _flyout.Activate();
        ThemeManager.ApplyWindowChrome(_flyout, isFlyout: true);
        UpdateUiVisibility();
    }

    internal void ShowDashboard(int initialTabIndex = 0)
    {
        if (_controller is null) return;
        _flyout?.Hide();

        if (_dashboard is null || !_dashboard.IsLoaded)
        {
            _dashboard = new DashboardWindow(_controller);
            _dashboard.Closed += (_, _) =>
            {
                _dashboard = null;
                UpdateUiVisibility();
            };
        }

        _dashboard.SelectTab(initialTabIndex);
        _dashboard.RefreshView();
        _dashboard.Show();
        if (_dashboard.WindowState == WindowState.Minimized)
        {
            _dashboard.WindowState = WindowState.Normal;
        }
        _dashboard.Activate();
        ThemeManager.ApplyWindowChrome(_dashboard, isFlyout: false);
        UpdateUiVisibility();
    }

    private void ShowDashboard() => ShowDashboard(0);

    private void OnNotificationRequested(string title, string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (_trayIcon is not null)
                {
                    _trayIcon.BalloonTipTitle = title;
                    _trayIcon.BalloonTipText = message;
                    _trayIcon.BalloonTipIcon = Forms.ToolTipIcon.Info;
                    _trayIcon.ShowBalloonTip(2500);
                }
            }
            catch
            {
                // Ignore balloon notification errors.
            }
        });
    }

    private void OnStateUpdated()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnStateUpdated);
            return;
        }
        UpdateTrayVisuals();
        if (_flyout is { IsVisible: true })
        {
            _flyout.RefreshView();
        }
        if (_dashboard is { IsVisible: true })
        {
            _dashboard.RefreshView();
        }
    }

    private void UpdateTrayVisuals()
    {
        if (_trayIcon is null || _controller is null) return;

        bool level1 = _controller.Config.AccessLevel == AccessLevel.Level1WindowsSafe;
        bool constrained = _controller.Decision.State == GovernorState.PowerConstrained;
        var iconKey = (ThemeManager.Current.IsTaskbarDark, level1, constrained);

        // Memoize tray HICON so steady-state polling causes ZERO GDI+ allocations and zero Explorer IPC.
        if (_lastTrayIconKey != iconKey)
        {
            var oldIcon = _currentTrayIconHandle;
            _currentTrayIconHandle = TrayIconGenerator.CreateIcon(
                iconKey.IsTaskbarDark,
                iconKey.level1,
                iconKey.constrained,
                ThemeManager.AccentDrawingColor);
            _trayIcon.Icon = _currentTrayIconHandle;
            oldIcon?.Dispose();
            _lastTrayIconKey = iconKey;
        }

        string bat = _controller.Snapshot.Battery.ChargePercent.IsAvailable
            ? $"{_controller.Snapshot.Battery.ChargePercent.Value}%"
            : "?";
        string mode = level1 ? _controller.Decision.TargetProfile.ToString() : "Read-only";
        string tip = $"Power Tray • {mode} • {bat}";
        // NotifyIcon tooltip hard limit is 63 chars on Windows.
        if (tip.Length > 63) tip = tip[..63];

        if (!string.Equals(tip, _lastTrayTooltip, StringComparison.Ordinal))
        {
            _trayIcon.Text = tip;
            _lastTrayTooltip = tip;
        }
    }

    private void OnThemePreferenceChanged()
    {
        Dispatcher.BeginInvoke(ReapplyThemeAllWindows);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(ReapplyThemeAllWindows);
    }

    private void ReapplyThemeAllWindows()
    {
        bool useWinAccent = _controller?.Config.UseWindowsAccentColor ?? false;
        ThemeManager.ApplySystemTheme(this, useWinAccent);
        if (_trayMenu is not null)
        {
            _trayMenu.Renderer = new FluentTrayMenuRenderer(ThemeManager.Current.IsDarkMode, ThemeManager.AccentDrawingColor);
        }
        if (_flyout is not null)
        {
            ThemeManager.ApplyWindowChrome(_flyout, isFlyout: true);
            _flyout.OnThemeChanged();
        }
        if (_dashboard is not null)
        {
            ThemeManager.ApplyWindowChrome(_dashboard, isFlyout: false);
            _dashboard.OnThemeChanged();
        }
        _lastTrayIconKey = null; // Force icon refresh if theme or accent changed.
        UpdateTrayVisuals();
        if (_flyout is { IsVisible: true }) _flyout.RefreshView();
        if (_dashboard is { IsVisible: true }) _dashboard.RefreshView();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        _controller?.HandlePowerModeChanged(e.Mode);
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        _controller?.HandleSessionSwitch(e.Reason);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _controller?.HandleDisplaySettingsChanged();
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            PowerTrayPaths.EnsureDataDirectory();
            string logPath = System.IO.Path.Combine(PowerTrayPaths.LogsDirectory, "crash.log");
            string entry = $"[{DateTimeOffset.UtcNow:O}] Unhandled UI exception: {DiagnosticsRedactor.RedactText(e.Exception.ToString(), Environment.UserName, Environment.MachineName)}\n\n";
            System.IO.File.AppendAllText(logPath, entry);
        }
        catch
        {
            // Never throw inside crash logger.
        }

        e.Handled = true;
        System.Windows.MessageBox.Show(
            $"Power Tray encountered an unexpected UI error and stayed safe:\n{e.Exception.Message}\n\nYour original Windows settings remain safe. Click 'Restore OEM Settings' if needed.",
            "Power Tray — Safety Notice",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // Windows restart/logoff is non-interactive — force bounded fan release attempt and keep journal if unconfirmed.
        ExitApplicationCore(interactive: false, forceExitWithPending: true);
    }

    private void ExitApplication()
    {
        ExitApplicationCore(interactive: true, forceExitWithPending: false);
    }

    private async void ExitApplicationCore(bool interactive, bool forceExitWithPending)
    {
        if (_exiting) return;
        _exiting = true;

        AppController? ctrl = _controller;
        if (ctrl is not null)
        {
            if (interactive)
            {
                // Run shutdown off the UI dispatcher with a bounded wait so callbacks cannot deadlock.
                var shutdownTask = Task.Run(() => ctrl.Shutdown(performRestoreIfConfigured: true, forceExitWithRecoveryPending: forceExitWithPending));
                var completed = await Task.WhenAny(shutdownTask, Task.Delay(TimeSpan.FromSeconds(8)));
                AppController.ShutdownAttemptResult result;
                if (completed == shutdownTask)
                {
                    result = await shutdownTask;
                }
                else
                {
                    result = new AppController.ShutdownAttemptResult(false, true, "Timed out confirming fans returned to OEM Auto.");
                }

                if (!result.CanExit && !forceExitWithPending)
                {
                    _exiting = false;
                    MessageBoxResult choice = System.Windows.MessageBox.Show(
                        $"Power Tray could not confirm that fans returned to OEM Auto.\n\nDetails: {result.ErrorMessage}\n\n" +
                        "Yes = Retry returning fans to Auto now (recommended)\n" +
                        "No = Exit anyway with recovery pending (fans may stay in manual mode until next start/reboot; Power Tray will retry at startup)\n" +
                        "Cancel = Stay running in the tray",
                        "Power Tray — Fan Auto Unconfirmed",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Warning,
                        MessageBoxResult.Yes);

                    if (choice == MessageBoxResult.Yes)
                    {
                        ExitApplicationCore(interactive: true, forceExitWithPending: false);
                    }
                    else if (choice == MessageBoxResult.No)
                    {
                        ExitApplicationCore(interactive: true, forceExitWithPending: true);
                    }
                    else
                    {
                        UpdateTrayVisuals();
                        if (_flyout is { IsVisible: true }) _flyout.RefreshView();
                    }
                    return;
                }
            }
            else
            {
                if (!forceExitWithPending)
                {
                    var shutdownTask = Task.Run(() => ctrl.Shutdown(performRestoreIfConfigured: true, forceExitWithRecoveryPending: false));
                    var completed = await Task.WhenAny(shutdownTask, Task.Delay(TimeSpan.FromSeconds(8)));
                    AppController.ShutdownAttemptResult res = completed == shutdownTask
                        ? await shutdownTask
                        : new AppController.ShutdownAttemptResult(false, true, "Timed out confirming fans returned to OEM Auto.");
                    if (!res.CanExit)
                    {
                        _exiting = false;
                        UpdateTrayVisuals();
                        return;
                    }
                }
                else
                {
                    try
                    {
                        _ = ctrl.Shutdown(performRestoreIfConfigured: true, forceExitWithRecoveryPending: true);
                    }
                    catch
                    {
                        // Best effort on forced session end; durable journal remains for next startup.
                    }
                }
            }
        }

        _shutdownSignal?.Set();
        if (_activateListenerThread is { IsAlive: true })
        {
            _activateListenerThread.Join(TimeSpan.FromMilliseconds(500));
        }

        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        SessionEnding -= OnSessionEnding;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        _bgTrimTimer?.Dispose();
        _bgTrimTimer = null;

        if (ctrl is not null)
        {
            ctrl.StateUpdated -= OnStateUpdated;
            ctrl.NotificationRequested -= OnNotificationRequested;
            ctrl.ThemePreferenceChanged -= OnThemePreferenceChanged;
        }

        _flyout?.Close();
        _dashboard?.Close();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _trayMenu?.Dispose();
        _trayMenu = null;
        _currentTrayIconHandle?.Dispose();
        _currentTrayIconHandle = null;

        _activateEvent?.Dispose();
        _requestExitEvent?.Dispose();
        _shutdownSignal?.Dispose();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }
}
