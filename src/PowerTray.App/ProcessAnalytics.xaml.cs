using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PowerTray.Core;
using PowerTray.Windows;
using Binding = System.Windows.Data.Binding;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace PowerTray.App;

public partial class ProcessAnalytics : System.Windows.Controls.UserControl
{
    private const int CompactColumnCount = 9;

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _filterDebounce = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly List<ProcessActivity> _visible = new();
    private readonly ListCollectionView _view;
    private readonly Queue<(IReadOnlyList<ProcessActivity> Rows, ProcessFrameTotals AllTotals)> _history = new();
    private Window? _host;
    private ProcessActivityReader? _reader;
    private CancellationTokenSource? _session;
    private bool _busy;
    private bool _samplePending;
    private bool _paused;
    private bool _refreshing;
    private bool _showAllColumns;
    private DateTime _lastUpdate;
    private string _filter = "";
    private string _system = "";
    private IReadOnlyDictionary<int, GpuProcessVramRecord> _gpuVramRecordsByPid = new Dictionary<int, GpuProcessVramRecord>();
    private IReadOnlyDictionary<int, string> _gpuVramByPid = new Dictionary<int, string>();

    public ProcessAnalytics()
    {
        InitializeComponent();
        _view = new ListCollectionView(_visible);
        Table.ItemsSource = _view;
        AddColumns();
        ApplyColumnVisibility();
        _timer.Tick += (_, _) => Sample();
        _filterDebounce.Tick += (_, _) =>
        {
            _filterDebounce.Stop();
            ApplyFilterNow();
        };
        Loaded += (_, _) =>
        {
            _host = Window.GetWindow(this);
            if (_host != null) _host.StateChanged += Synchronize;
            Synchronize(this, EventArgs.Empty);
        };
        Unloaded += (_, _) =>
        {
            if (_host != null) _host.StateChanged -= Synchronize;
            _host = null;
            Stop(clear: true);
        };
        IsVisibleChanged += (_, _) => Synchronize(this, EventArgs.Empty);
    }

    internal void ApplyChartThemes()
    {
        void Colors(SparklineChart chart, string role)
        {
            chart.StrokeBrush = (System.Windows.Media.Brush)FindResource($"Pb{role}Brush");
            chart.FillBrush = (System.Windows.Media.Brush)FindResource($"Pb{role}FillBrush");
            chart.GridBrush = (System.Windows.Media.Brush)FindResource("PbChartGrid");
        }
        Colors(CpuChart, "Success");
        Colors(CommitChart, "Ram");
        Colors(ReadChart, "Fan");
        Colors(WriteChart, "Thermal");
    }

    internal void SetSystemContext(string battery, double? package, int? ram, GpuAdapterInfo? discreteGpu = null)
    {
        string watts = package.HasValue ? $"{package:F1} W" : "—";
        string memory = ram.HasValue ? $"{ram}%" : "—";
        string gpuPart = string.Empty;
        if (discreteGpu is null)
        {
            // Clear stale VRAM attribution whenever the discrete adapter disappears (F31).
            _gpuVramRecordsByPid = new Dictionary<int, GpuProcessVramRecord>();
            _gpuVramByPid = new Dictionary<int, string>();
        }
        else if (discreteGpu.PowerState == GpuPowerState.SleepingD3)
        {
            _gpuVramRecordsByPid = new Dictionary<int, GpuProcessVramRecord>();
            _gpuVramByPid = new Dictionary<int, string>();
            gpuPart = "    ·    dGPU Asleep (D3)";
        }
        else if (discreteGpu.PowerState == GpuPowerState.Unknown)
        {
            // Never label an unknown GPU power state as awake or reuse stale VRAM records (F31).
            _gpuVramRecordsByPid = new Dictionary<int, GpuProcessVramRecord>();
            _gpuVramByPid = new Dictionary<int, string>();
            gpuPart = "    ·    dGPU State Unknown";
        }
        else
        {
            _gpuVramRecordsByPid = ProcessActivity.BuildTypedVramMap(discreteGpu);
            (_gpuVramByPid, _) = ProcessActivity.ParseVramHolders(discreteGpu.ActiveVramProcesses);
            string holders = discreteGpu.ActiveVramProcesses is { Count: > 0 }
                ? $" ({string.Join(", ", discreteGpu.ActiveVramProcesses)})"
                : string.Empty;
            gpuPart = $"    ·    dGPU Awake{holders}";
        }
        _system = $"System    ·    Battery {battery}    ·    CPU package {watts}    ·    RAM {memory}{gpuPart}";
        if (!_paused) SystemLine.Text = _system;
    }

    private string FormatGpuVram(ProcessActivity row)
    {
        // Attribute strictly by PID + CreationTime — NEVER by executable name alone (F31).
        if (_gpuVramRecordsByPid.Count > 0)
            return ProcessActivity.FormatTypedVramForProcess(row.Sample, _gpuVramRecordsByPid);
        if (_gpuVramByPid.TryGetValue(row.Sample.Pid, out string? byPid))
            return byPid;
        return "—";
    }

    private void Synchronize(object? sender, EventArgs args)
    {
        bool visible = IsVisible && _host != null && _host.WindowState != WindowState.Minimized;
        if (!visible || _paused)
        {
            Stop(clear: !IsVisible || _host == null);
            return;
        }
        if (_session != null) return;
        _session = new CancellationTokenSource();
        _timer.Start();
        Sample();
    }

    private void Stop(bool clear)
    {
        _timer.Stop();
        _filterDebounce.Stop();
        _samplePending = false;
        _session?.Cancel();
        _session?.Dispose();
        _session = null;
        _reader = null;
        if (!clear) return;
        _history.Clear();
        _paused = false;
        PauseButton.Content = "Pause";
        Query.Clear();
        _filter = "";
        RefreshTable();
    }

    private async void Sample()
    {
        if (_session == null) return;
        if (_busy)
        {
            _samplePending = true;
            return;
        }
        _busy = true;
        _samplePending = false;
        var session = _session;
        var token = session.Token;
        try
        {
            var reader = _reader ??= new ProcessActivityReader();
            var rows = await Task.Run(() => reader.Read(token), token);
            if (token.IsCancellationRequested) return;
            if (_history.Count > 0 && (DateTime.UtcNow - _lastUpdate).TotalSeconds > 10)
                _history.Clear();
            Accept(rows);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            if (token.IsCancellationRequested) return;
            _reader = null;
            _history.Clear();
            RefreshTable();
            Status.Text = "Unavailable · retrying";
            Empty.Text = "Waiting for Windows counters";
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ProcessAnalytics.Sample unexpected error: {ex}");
            if (token.IsCancellationRequested) return;
            _reader = null;
            Status.Text = "Unavailable · retrying";
        }
        finally
        {
            _busy = false;
            if (_samplePending && _session != null && !_paused)
            {
                _samplePending = false;
                Sample();
            }
        }
    }

    private void Accept(IReadOnlyList<ProcessActivity> rows)
    {
        _lastUpdate = DateTime.UtcNow;
        var allTotals = ProcessActivity.SummarizeAll(rows);
        _history.Enqueue((rows, allTotals));
        if (_history.Count > 60) _history.Dequeue();
        RefreshTable();
    }

    private void RefreshTable()
    {
        var previous = Table.SelectedItem as ProcessActivity;
        var scrollViewer = FindDescendant<ScrollViewer>(Table);
        double verticalOffset = scrollViewer?.VerticalOffset ?? 0;
        double horizontalOffset = scrollViewer?.HorizontalOffset ?? 0;
        bool hadTableFocus = Table.IsKeyboardFocusWithin;

        _refreshing = true;
        try
        {
            _visible.Clear();
            if (_history.Count > 0)
            {
                var latestRows = _history.Last().Rows;
                if (_filter.Length == 0)
                    _visible.AddRange(latestRows);
                else
                    _visible.AddRange(latestRows.Where(row => row.Matches(_filter)));
            }
            _view.Refresh();
            var match = previous == null ? null : _visible.FirstOrDefault(row => row.IsSameProcess(previous));
            Table.SelectedItem = match;
            if (scrollViewer != null)
            {
                scrollViewer.ScrollToVerticalOffset(verticalOffset);
                scrollViewer.ScrollToHorizontalOffset(horizontalOffset);
            }
            if (hadTableFocus && !Table.IsKeyboardFocusWithin && match != null)
            {
                if (Table.ItemContainerGenerator.ContainerFromItem(match) is DataGridRow rowContainer)
                    rowContainer.Focus();
                else
                    Table.Focus();
            }
        }
        finally { _refreshing = false; }
        UpdateScope();
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private void OnFilter(object sender, TextChangedEventArgs e)
    {
        bool empty = Query.Text.Length == 0;
        Hint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearQueryButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        _filterDebounce.Stop();
        if (empty)
        {
            ApplyFilterNow();
        }
        else
        {
            _filterDebounce.Start();
        }
    }

    private void ApplyFilterNow()
    {
        string next = Query.Text.Trim();
        if (string.Equals(_filter, next, StringComparison.Ordinal)) return;
        _filter = next;
        Table.SelectedItem = null;
        RefreshTable();
    }

    private void OnClearQuery(object sender, RoutedEventArgs e)
    {
        Query.Clear();
        Query.Focus();
    }

    private void OnToggleColumns(object sender, RoutedEventArgs e)
    {
        _showAllColumns = !_showAllColumns;
        ColumnsButton.Content = _showAllColumns ? "Compact columns" : "All columns";
        ApplyColumnVisibility();
    }

    private void ApplyColumnVisibility()
    {
        for (int i = 0; i < Table.Columns.Count; i++)
        {
            Table.Columns[i].Visibility = _showAllColumns || i < CompactColumnCount
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Query.Focus();
            Query.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && (Table.SelectedItem != null || Query.Text.Length > 0))
        {
            if (Table.SelectedItem != null) Table.SelectedItem = null;
            else Query.Clear();
            e.Handled = true;
        }
    }

    private void OnPause(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        PauseButton.Content = _paused ? "Resume" : "Pause";
        if (!_paused)
        {
            _history.Clear();
            RefreshTable();
            SystemLine.Text = _system;
        }
        Synchronize(this, EventArgs.Empty);
        UpdateScope();
    }

    private void OnClearSelection(object sender, RoutedEventArgs e) => Table.SelectedItem = null;

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing) UpdateScope();
    }

    private void UpdateScope()
    {
        var selected = Table.SelectedItem as ProcessActivity;
        ClearSelectionButton.IsEnabled = selected != null;
        Empty.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = _history.Count == 0 ? "Waiting for samples" : "No matching processes";
        int count = _history.Count > 0 ? _history.Last().Rows.Count : 0;
        Scope.Text = selected != null ? $"{selected.Sample.Name}   ·   PID {selected.Sample.Pid}"
            : _filter.Length == 0 ? $"{count:N0} processes" : $"{_visible.Count:N0} of {count:N0} processes";
        Status.Text = (_paused ? "Paused" : "Live · 2 s") +
            (_history.Count > 0 ? $"    {_lastUpdate.ToLocalTime():HH:mm:ss}" : "");

        bool usePrecomputed = selected == null && _filter.Length == 0;
        var series = new ProcessFrameTotals[_history.Count];
        int idx = 0;
        foreach (var entry in _history)
        {
            series[idx++] = usePrecomputed
                ? entry.AllTotals
                : ProcessActivity.SummarizeFiltered(entry.Rows, _filter, selected);
        }

        ProcessFrameTotals? latest = series.Length > 0 ? series[^1] : null;
        CpuValue.Text = Percent(latest?.Cpu);
        CommitValue.Text = Bytes(latest?.Commit);
        ReadValue.Text = Bytes(latest?.Read, true);
        WriteValue.Text = Bytes(latest?.Write, true);
        Plot(CpuChart, series.Select(t => t.Cpu).ToArray());
        Plot(CommitChart, series.Select(t => t.Commit).ToArray());
        Plot(ReadChart, series.Select(t => t.Read).ToArray());
        Plot(WriteChart, series.Select(t => t.Write).ToArray());

        if (selected != null)
        {
            string gpuLabel = FormatGpuVram(selected);
            string gpuNote = gpuLabel != "—" ? $"   ·   dGPU VRAM {gpuLabel}" : string.Empty;
            Details.Text = $"CPU avg {Percent(series.Average(t => t.Cpu))}   ·   Peak {Percent(series.Max(t => t.Cpu))}" +
                $"   ·   {selected.Sample.Threads:N0} threads   ·   {selected.Sample.Handles:N0} handles   ·   Age {Duration(selected.Age)}{gpuNote}";
            Coverage.Text = !selected.Sample.CreationTime.HasValue
                ? "Protected or elevated process — CPU/I/O rates require elevation; memory, thread, and handle counts remain live."
                : $"CPU time {Duration(selected.CpuTime)}   ·   Peak resident {Bytes(selected.Sample.PeakBytes)}" +
                  $"   ·   Lifetime I/O   ↓ {Bytes(selected.Sample.ReadBytes)}   ↑ {Bytes(selected.Sample.WriteBytes)}";
        }
        else
        {
            Details.Text = $"{_visible.Sum(a => a.Sample.Threads):N0} threads   ·   {_visible.Sum(a => (long)a.Sample.Handles):N0} handles" +
                $"   ·   CPU avg {Percent(series.Average(t => t.Cpu))}   ·   Peak {Percent(series.Max(t => t.Cpu))}";
            int cpu = _visible.Count(a => a.Cpu.HasValue);
            int io = _visible.Count(a => a.ReadRate.HasValue && a.WriteRate.HasValue);
            Coverage.Text = $"Rates available    CPU {cpu}/{_visible.Count}   ·   I/O {io}/{_visible.Count}   ·   {series.Length}/60 samples   ·   Select a row for history";
        }
    }

    private static void Plot(SparklineChart chart, double?[] values)
    {
        chart.MaxValue = Math.Max(1, (values.Max() ?? 0) * 1.1);
        chart.SetData(values);
    }

    private static string Duration(TimeSpan? duration) => duration is TimeSpan d
        ? (d.Days > 0 ? $"{d.Days}d " : "") + d.ToString(@"hh\:mm\:ss") : "—";

    private static string Percent(double? value) => value == null ? "—" :
        value is > 0 and < 0.05 ? "<0.1%" : $"{value:F1}%";

    private static readonly string[] Units = { "B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB" };

    private static string Bytes(double? value, bool rate = false)
    {
        if (value is not double amount) return "—";
        int index = 0;
        while (Math.Abs(amount) >= 1024 && index < Units.Length - 1)
        {
            index++;
            amount /= 1024;
        }
        return $"{amount:0.#} {Units[index]}" + (rate ? "/s" : "");
    }

    private sealed class ColumnFormatter(Func<ProcessActivity, string> format) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is ProcessActivity row ? format(row) : "—";
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private void AddColumns()
    {
        void Add(string title, int width, string? sortBy, Func<ProcessActivity, string> format)
        {
            Table.Columns.Add(new DataGridTextColumn
            {
                Header = title, Width = width,
                CanUserSort = sortBy is not null,
                SortMemberPath = sortBy ?? string.Empty,
                ElementStyle = (Style)FindResource(Table.Columns.Count == 0 ? "CellText" : "NumberText"),
                Binding = new Binding(".") { Mode = BindingMode.OneWay, Converter = new ColumnFormatter(format) }
            });
        }
        // Compact view (first 9 columns, 720 px total — fits default 1020 px dashboard without horizontal scroll).
        Add("Process", 152, "Sample.Name", a => a.Sample.Name);
        Add("PID", 56, "Sample.Pid", a => a.Sample.Pid.ToString());
        Add("CPU", 60, "Cpu", a => Percent(a.Cpu));
        Add("dGPU", 68, null, FormatGpuVram);
        Add("Private", 74, "Sample.PrivateBytes", a => Bytes(a.Sample.PrivateBytes));
        Add("Resident", 76, "Sample.WorkingBytes", a => Bytes(a.Sample.WorkingBytes));
        Add("Read", 86, "ReadRate", a => Bytes(a.ReadRate, true));
        Add("Write", 86, "WriteRate", a => Bytes(a.WriteRate, true));
        Add("Threads", 62, "Sample.Threads", a => $"{a.Sample.Threads:N0}");
        // Extended columns (visible when "All columns" is toggled on).
        Add("Handles", 84, "Sample.Handles", a => $"{a.Sample.Handles:N0}");
        Add("CPU time", 110, "CpuTime", a => Duration(a.CpuTime));
        Add("Age", 110, "Age", a => Duration(a.Age));
        Add("Peak resident", 112, "Sample.PeakBytes", a => Bytes(a.Sample.PeakBytes));
        Add("Private Δ/s", 112, "PrivateChange", a => Bytes(a.PrivateChange, true));
        Add("Reads/s", 88, "ReadsPerSecond", a => a.ReadsPerSecond?.ToString("N1") ?? "—");
        Add("Writes/s", 88, "WritesPerSecond", a => a.WritesPerSecond?.ToString("N1") ?? "—");
        Add("Total read", 108, "Sample.ReadBytes", a => Bytes(a.Sample.ReadBytes));
        Add("Total write", 108, "Sample.WriteBytes", a => Bytes(a.Sample.WriteBytes));
        Add("User CPU", 110, "Sample.UserTicks", a => Duration(a.Sample.UserTicks is long t ? TimeSpan.FromTicks(t) : null));
        Add("Kernel CPU", 110, "Sample.KernelTicks", a => Duration(a.Sample.KernelTicks is long t ? TimeSpan.FromTicks(t) : null));
        Add("Base priority", 110, "Sample.BasePriority", a => a.Sample.BasePriority.ToString());
        Add("Session", 80, "Sample.Session", a => a.Sample.Session.ToString());
        Table.Columns[2].SortDirection = ListSortDirection.Descending;
        _view.SortDescriptions.Add(new SortDescription("Cpu", ListSortDirection.Descending));
        _view.SortDescriptions.Add(new SortDescription("Sample.Pid", ListSortDirection.Ascending));
    }
}
