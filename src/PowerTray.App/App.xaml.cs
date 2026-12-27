using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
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
    private Forms.ToolStripMenuItem? _menuReturnToAuto;
    private Forms.ToolStripMenuItem? _menuAdaptive;
    private Forms.ToolStripMenuItem? _menuProfileSubmenu;
    private Forms.ToolStripMenuItem? _menuPowerControl;
    private readonly Dictionary<ProfileId, Forms.ToolStripMenuItem> _menuProfiles = new();

    private System.Drawing.Icon? _currentTrayIconHandle;
    private (bool IsTaskbarDark, bool Level1, bool Constrained, bool RecoveryWarning)? _lastTrayIconKey;
    private string? _lastTrayTooltip;
    private QuickFlyoutWindow? _flyout;
    private DashboardWindow? _dashboard;
    private System.Threading.Timer? _bgTrimTimer;
    private Task<AppController.ShutdownAttemptResult>? _activeShutdownTask;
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
        RegisterDampedScrolling();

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

        if (Mutex.TryOpenExisting($"Local\\PowerTray.Removing.{Environment.UserName}", out var removal))
        {
            removal.Dispose();
            Shutdown();
            return;
        }
        StartSingleInstanceListener(activateName, requestExitName);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        // Parse --minimized BEFORE creating AppController so silent logon never triggers FullUiVisible GPU/EC polling (F09).
        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        _controller = new AppController(startMinimized: startMinimized);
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
        if (!startMinimized)
        {
            ShowQuickFlyout();
        }
        else
        {
            UpdateUiVisibility();
        }
    }

    private static void RegisterDampedScrolling()
    {
        EventManager.RegisterClassHandler(
            typeof(System.Windows.Controls.ScrollViewer),
            UIElement.PreviewMouseWheelEvent,
            new System.Windows.Input.MouseWheelEventHandler(OnScrollViewerPreviewMouseWheel));
    }

    private static void OnScrollViewerPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not System.Windows.Controls.ScrollViewer sv)
        {
            return;
        }

        System.Windows.Controls.ScrollViewer? target = FindInnermostScrollable(e.OriginalSource as DependencyObject, e.Delta);
        if (target is null || !ReferenceEquals(target, sv))
        {
            return;
        }

        // Damp mouse wheel and Precision Touchpad deltas so scrolling feels calm and controlled
        // (1 notch = 120 -> ~26 px; small touchpad tick = 12 -> ~2.6 px; clamped max 36 px/event).
        double step = Math.Clamp(-(e.Delta * 0.22), -36.0, 36.0);
        double next = Math.Clamp(target.VerticalOffset + step, 0.0, target.ScrollableHeight);
        if (Math.Abs(next - target.VerticalOffset) > 0.01)
        {
            target.ScrollToVerticalOffset(next);
            e.Handled = true;
        }
    }

    private static System.Windows.Controls.ScrollViewer? FindInnermostScrollable(DependencyObject? source, int delta)
    {
        DependencyObject? cur = source;
        while (cur is not null)
        {
            if (cur is System.Windows.Controls.ScrollViewer sv && sv.ScrollableHeight > 0.5)
            {
                bool canScrollUp = delta > 0 && sv.VerticalOffset > 0.5;
                bool canScrollDown = delta < 0 && sv.VerticalOffset < sv.ScrollableHeight - 0.5;
                if (canScrollUp || canScrollDown)
                {
                    return sv;
                }
            }

            cur = cur is Visual or Visual3D
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }

        return null;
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

        _menuReturnToAuto = new Forms.ToolStripMenuItem("Return to Auto", null, (_, _) => _controller?.SetOemFanAuto())
        {
            Visible = false,
            Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold),
        };
        menu.Items.Add(_menuReturnToAuto);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var openQuick = new Forms.ToolStripMenuItem("Open panel", null, (_, _) => Dispatcher.Invoke(ShowQuickFlyout))
        {
            Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold),
        };
        menu.Items.Add(openQuick);
        menu.Items.Add(new Forms.ToolStripSeparator());

        _menuAdaptive = new Forms.ToolStripMenuItem("Adaptive", null, (_, _) =>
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

        _menuProfileSubmenu = new Forms.ToolStripMenuItem("Profile");
        AddProfileMenuItem(_menuProfileSubmenu, ProfileId.Eco, "Eco");
        AddProfileMenuItem(_menuProfileSubmenu, ProfileId.Portable, "Portable");
        AddProfileMenuItem(_menuProfileSubmenu, ProfileId.Balanced, "Balanced");
        AddProfileMenuItem(_menuProfileSubmenu, ProfileId.Performance, "Performance");
        menu.Items.Add(_menuProfileSubmenu);

        _menuPowerControl = new Forms.ToolStripMenuItem("Power control", null, (_, _) =>
        {
            if (_controller is null) return;
            bool isCurrentlyOn = _controller.Config.AccessLevel == AccessLevel.Level1WindowsSafe;
            _controller.SetAccessLevel(isCurrentlyOn ? AccessLevel.Level0Monitoring : AccessLevel.Level1WindowsSafe);
        });
        menu.Items.Add(_menuPowerControl);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Dashboard", null, (_, _) => Dispatcher.Invoke(ShowDashboard)));
        menu.Items.Add(new Forms.ToolStripMenuItem("Restore changes…", null, (_, _) => Dispatcher.Invoke(PromptRestoreChanges)));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Exit", null, (_, _) => Dispatcher.Invoke(ExitApplication)));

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

    private void AddProfileMenuItem(Forms.ToolStripMenuItem parent, ProfileId id, string label)
    {
        var item = new Forms.ToolStripMenuItem(label, null, (_, _) => _controller?.SelectProfile(id));
        _menuProfiles[id] = item;
        parent.DropDownItems.Add(item);
    }

    internal void PromptRestoreChanges()
    {
        if (_controller is null) return;
        IReadOnlyList<string> recorded = _controller.GetRecordedChangeDescriptions();
        var dlg = new RestorePreviewDialog(
            recorded,
            _controller.CachedJournalStatus,
            _controller.FanStatus.NeedsSupervision);
        dlg.ShowDialog();
        if (dlg.Confirmed)
        {
            _controller.RestoreOemSettings();
        }
    }

    private void RefreshTrayMenuState()
    {
        if (_controller is null) return;

        // Zero I/O in Opening callback: read immutable cached view state only!
        TrayViewState state = _controller.BuildTrayViewState();

        if (_menuStatusHeader is not null)
        {
            _menuStatusHeader.Text = state.TrayMenuHeader;
        }

        if (_menuReturnToAuto is not null)
        {
            _menuReturnToAuto.Visible = state.ShowDirectReturnToAuto || state.RecoveryBannerIsFanRetry;
            _menuReturnToAuto.Text = state.RecoveryBannerIsFanRetry ? "Retry Fan Auto" : "Return to Auto";
        }

        if (_menuAdaptive is not null)
        {
            _menuAdaptive.Checked = state.IsAdaptiveEnabled;
            _menuAdaptive.Text = state.IsLevel1Active ? "Adaptive" : "Adaptive (enables Power control)";
        }

        if (_menuPowerControl is not null)
        {
            _menuPowerControl.Checked = state.IsLevel1Active;
            _menuPowerControl.Text = state.IsLevel1Active ? "Power control (On)" : "Power control (Monitoring only)";
        }

        foreach (TrayProfileItemState p in state.ProfileItems)
        {
            if (_menuProfiles.TryGetValue(p.Id, out Forms.ToolStripMenuItem? item))
            {
                item.Text = p.Label;
                item.Checked = p.IsChecked;
                item.Enabled = p.IsEnabled;
                item.ToolTipText = p.DisabledReason ?? string.Empty;
            }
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
            _flyout = new QuickFlyoutWindow(_controller, ShowDashboard, UpdateUiVisibility, PromptRestoreChanges);
        }
        _flyout.RefreshView();
        _flyout.Opacity = 0;
        _flyout.Show();
        // Anchor to invocation monitor's working area using DPI-aware conversion (supports negative coords!)
        // before revealing opacity so mixed-DPI setups never flash at a stale position.
        _flyout.PositionNearInvocationPoint(Forms.Control.MousePosition);
        _flyout.Opacity = 1;
        _flyout.Activate();
        ThemeManager.ApplyWindowChrome(_flyout, isFlyout: true);
        UpdateUiVisibility();
        _controller.MaybeAutoCheckForUpdates();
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
        if (initialTabIndex == 6)
        {
            _controller.MaybeAutoCheckForUpdates();
        }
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

        TrayViewState view = _controller.BuildTrayViewState();
        var iconKey = (ThemeManager.Current.IsTaskbarDark, view.IsLevel1Active, view.ShowConstrainedBadgeOnIcon, view.ShowWarningBadgeOnIcon);

        // Memoize tray HICON so steady-state polling causes ZERO GDI+ allocations and zero Explorer IPC.
        if (_lastTrayIconKey != iconKey)
        {
            var oldIcon = _currentTrayIconHandle;
            _currentTrayIconHandle = TrayIconGenerator.CreateIcon(
                iconKey.IsTaskbarDark,
                iconKey.IsLevel1Active,
                iconKey.ShowConstrainedBadgeOnIcon,
                ThemeManager.AccentDrawingColor,
                iconKey.ShowWarningBadgeOnIcon);
            _trayIcon.Icon = _currentTrayIconHandle;
            oldIcon?.Dispose();
            _lastTrayIconKey = iconKey;
        }

        string tip = view.TrayTooltipText;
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
        bool useWinAccent = _controller?.Config.UseWindowsAccentColor ?? true;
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

    private static readonly object CrashLogLock = new();

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            PowerTrayPaths.EnsureDataDirectory();
            string logPath = System.IO.Path.Combine(PowerTrayPaths.LogsDirectory, "crash.log");
            string entry = $"[{DateTimeOffset.UtcNow:O}] Unhandled UI exception: {DiagnosticsRedactor.RedactText(e.Exception.ToString(), Environment.UserName, Environment.MachineName)}\n\n";
            DiagnosticLogger.AppendCappedLine(logPath, entry, maxBytes: 2 * 1024 * 1024, syncRoot: CrashLogLock);
        }
        catch
        {
            // Never throw inside crash logger.
        }

        _controller?.TryEmergencyReleaseFansBestEffort("Unhandled UI exception — returning fans to Auto.");

        e.Handled = true;
        System.Windows.MessageBox.Show(
            $"Power Tray encountered an unexpected UI error and logged redacted details to crash.log:\n{e.Exception.Message}\n\nCheck your active profile or click 'Restore changes…' if anything looks unexpected.",
            "Power Tray — Safety Notice",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            PowerTrayPaths.EnsureDataDirectory();
            string logPath = System.IO.Path.Combine(PowerTrayPaths.LogsDirectory, "crash.log");
            string detail = e.ExceptionObject is Exception ex ? ex.ToString() : e.ExceptionObject?.ToString() ?? "Unknown unhandled error";
            string entry = $"[{DateTimeOffset.UtcNow:O}] Unhandled domain exception (terminating={e.IsTerminating}): {DiagnosticsRedactor.RedactText(detail, Environment.UserName, Environment.MachineName)}\n\n";
            DiagnosticLogger.AppendCappedLine(logPath, entry, maxBytes: 2 * 1024 * 1024, syncRoot: CrashLogLock);
        }
        catch
        {
            // Never throw inside crash logger.
        }

        _controller?.TryEmergencyReleaseFansBestEffort("Unhandled application exception — returning fans to Auto.");
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // Windows restart/logoff is non-interactive — run bounded fan release attempt inside Windows' ~5s logoff window.
        AppController? ctrl = _controller;
        if (ctrl is not null)
        {
            try
            {
                Task<AppController.ShutdownAttemptResult> t = _activeShutdownTask
                    ?? Task.Run(() => ctrl.Shutdown(performRestoreIfConfigured: true, forceExitWithRecoveryPending: true, workLockTimeoutMs: 1250));
                _activeShutdownTask = t;
                _ = t.Wait(TimeSpan.FromSeconds(3.5));
            }
            catch
            {
                // Durable recovery journal remains for next startup.
            }
        }
        ExitApplicationCore(interactive: false, forceExitWithPending: true, skipControllerShutdown: true);
    }

    private void ExitApplication()
    {
        ExitApplicationCore(interactive: true, forceExitWithPending: false);
    }

    private async void ExitApplicationCore(bool interactive, bool forceExitWithPending, bool skipControllerShutdown = false)
    {
        if (_exiting) return;
        _exiting = true;

        AppController? ctrl = _controller;
        try
        {
            if (ctrl is not null && !skipControllerShutdown)
            {
                if (interactive)
                {
                    // Never spawn overlapping Shutdown() calls if a prior attempt is still blocked in synchronous HID I/O.
                    Task<AppController.ShutdownAttemptResult> shutdownTask;
                    if (_activeShutdownTask is { IsCompleted: false } existing)
                    {
                        if (forceExitWithPending)
                        {
                            // User explicitly asked to exit while the prior shutdown is stuck in driver I/O:
                            // skip second Shutdown() and let durable journal recover on next launch.
                            skipControllerShutdown = true;
                            shutdownTask = existing;
                        }
                        else
                        {
                            shutdownTask = existing;
                        }
                    }
                    else
                    {
                        shutdownTask = Task.Run(() => ctrl.Shutdown(performRestoreIfConfigured: true, forceExitWithRecoveryPending: forceExitWithPending));
                        _activeShutdownTask = shutdownTask;
                    }

                    if (!skipControllerShutdown)
                    {
                        var completed = await Task.WhenAny(shutdownTask, Task.Delay(TimeSpan.FromSeconds(8)));
                        AppController.ShutdownAttemptResult result;
                        bool timedOut = completed != shutdownTask;
                        if (!timedOut)
                        {
                            _activeShutdownTask = null;
                            result = await shutdownTask;
                        }
                        else
                        {
                            if (!ctrl.CancelShutdown())
                            {
                                // Teardown already committed. Finish the exit instead of offering a dead tray.
                                result = await shutdownTask;
                                _activeShutdownTask = null;
                            }
                            else
                            {
                                result = new AppController.ShutdownAttemptResult(false, false,
                                    "Recovery timed out. Fan Auto may still be unconfirmed. Check Razer Synapse before exiting.");
                            }
                        }

                        if (!result.CanExit && !forceExitWithPending)
                        {
                            _exiting = false;
                            MessageBoxResult choice = System.Windows.MessageBox.Show(
                                $"Power Tray could not finish closing.\n\n{result.ErrorMessage}\n\n" +
                                "Yes = Retry or wait for recovery\n" +
                                "No = Exit without confirmed recovery. Manual fans may remain active\n" +
                                "Cancel = Stay running in the tray",
                                "Power Tray — Recovery pending",
                                MessageBoxButton.YesNoCancel,
                                MessageBoxImage.Warning,
                                MessageBoxResult.Yes);

                            if (choice == MessageBoxResult.Yes)
                            {
                                ExitApplicationCore(interactive: true, forceExitWithPending: false);
                            }
                            else if (choice == MessageBoxResult.No)
                            {
                                ExitApplicationCore(interactive: true, forceExitWithPending: true, skipControllerShutdown: timedOut);
                            }
                            else
                            {
                                // Always cancel shutdown — even after 8s timeout — so a late-completing HID call
                                // never tears down workers or disposes _host while the user chose to stay running (F17).
                                ctrl.CancelShutdown();
                                UpdateTrayVisuals();
                                if (_flyout is { IsVisible: true }) _flyout.RefreshView();
                            }
                            return;
                        }
                    }
                }
                else if (!forceExitWithPending)
                {
                    if (_activeShutdownTask is { IsCompleted: false })
                    {
                        _exiting = false;
                        UpdateTrayVisuals();
                        return;
                    }

                    var shutdownTask = Task.Run(() => ctrl.Shutdown(performRestoreIfConfigured: true, forceExitWithRecoveryPending: false));
                    _activeShutdownTask = shutdownTask;
                    var completed = await Task.WhenAny(shutdownTask, Task.Delay(TimeSpan.FromSeconds(8)));
                    if (completed == shutdownTask)
                    {
                        _activeShutdownTask = null;
                        AppController.ShutdownAttemptResult res = await shutdownTask;
                        if (!res.CanExit)
                        {
                            _exiting = false;
                            UpdateTrayVisuals();
                            return;
                        }
                    }
                    else
                    {
                        if (ctrl.CancelShutdown() || !(await shutdownTask).CanExit)
                        {
                            _exiting = false;
                            UpdateTrayVisuals();
                            return;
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
            AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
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
        catch (Exception ex)
        {
            try
            {
                PowerTrayPaths.EnsureDataDirectory();
                string logPath = System.IO.Path.Combine(PowerTrayPaths.LogsDirectory, "crash.log");
                string entry = $"[{DateTimeOffset.UtcNow:O}] Shutdown exception: {DiagnosticsRedactor.RedactText(ex.ToString(), Environment.UserName, Environment.MachineName)}\n\n";
                DiagnosticLogger.AppendCappedLine(logPath, entry, maxBytes: 2 * 1024 * 1024, syncRoot: CrashLogLock);
            }
            catch { }

            try
            {
                DispatcherUnhandledException -= OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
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
                _shutdownSignal?.Set();
                if (_activateListenerThread is { IsAlive: true })
                {
                    _activateListenerThread.Join(TimeSpan.FromMilliseconds(250));
                }
                _activateEvent?.Dispose();
                _requestExitEvent?.Dispose();
                _shutdownSignal?.Dispose();
                _singleInstanceMutex?.Dispose();
            }
            catch { }
            Shutdown();
        }
    }
}
