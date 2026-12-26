using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PowerTray.Core;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;

namespace PowerTray.App;

public enum InstrumentKind { Battery, Cpu, Memory, Gpu, Vram }

/// <summary>Flyout-only renderer. All series share the same timestamped history.</summary>
public sealed class InstrumentChart : FrameworkElement
{
    private const double WindowSeconds = 120;
    public InstrumentKind Kind { get; set; }
    private IReadOnlyList<TelemetryHistorySample> _samples = Array.Empty<TelemetryHistorySample>();
    private int _cursor = -1;
    private bool Signed => Kind == InstrumentKind.Battery;
    private static readonly Brush[] Colors = { Ink(62,193,108), Ink(82,206,125), Ink(28,201,221), Ink(245,155,48), Ink(180,112,241) };
    private static readonly Typeface PlotFace = new("Segoe UI");
    private static readonly Brush Negative = Ink(255,79,70);
    private static readonly Pen GridPen = new(Ink(60,64,65),.6) { DashStyle = new DashStyle(new double[]{2,2},0) };
    private static readonly Pen CenterPen = new(Ink(108,112,113),.7);

    static InstrumentChart()
    {
        if (GridPen.CanFreeze) GridPen.Freeze();
        if (CenterPen.CanFreeze) CenterPen.Freeze();
    }

    private static SolidColorBrush Ink(byte r, byte g, byte b, byte alpha = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha,r,g,b));
        brush.Freeze();
        return brush;
    }

    private static Brush Fade(Brush b, byte alpha)
    {
        if (b is not SolidColorBrush s) return b;
        return Ink(s.Color.R,s.Color.G,s.Color.B,alpha);
    }

    public void Update(IReadOnlyList<TelemetryHistorySample> samples)
    {
        if (samples.Count == _samples.Count && samples.Count > 0 && samples[^1] == _samples[^1]) return;
        var time = _cursor >= 0 ? _samples[_cursor].TimestampUtc : (DateTimeOffset?)null;
        _samples = samples;
        _cursor = -1;
        if (time.HasValue)
            for (int i = samples.Count-1; i >= 0 && Age(i) <= WindowSeconds; i--)
                if (samples[i].TimestampUtc == time.Value) { _cursor = i; break; }
        InvalidateVisual();
    }

    private double? Value(TelemetryHistorySample s) => Kind switch
    {
        InstrumentKind.Battery => s.SignedBatteryWatts,
        InstrumentKind.Cpu => s.CpuPercent,
        InstrumentKind.Memory => s.RamPercent,
        InstrumentKind.Gpu => s.GpuUtilizationPercent,
        _ => s.GpuVramPercent
    };

    private double Age(int i) => (_samples[^1].TimestampUtc - _samples[i].TimestampUtc).TotalSeconds;

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_samples.Count == 0) return;
        double target = WindowSeconds * (1 - e.GetPosition(this).X / Math.Max(1,ActualWidth));
        int closest = -1;
        double nearest = 16;
        for (int i = _samples.Count - 1; i >= 0 && Age(i) <= WindowSeconds; i--)
        {
            double distance = Math.Abs(target - Age(i));
            if (distance < nearest) { nearest = distance; closest = i; }
        }
        Inspect(closest);
    }

    private void Inspect(int i)
    {
        if (_cursor == i) return;
        _cursor = i;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Inspect(-1);
    }

    internal void Step(int direction)
    {
        if (_samples.Count == 0) return;
        int i = _cursor < 0 ? _samples.Count-1 : Math.Clamp(_cursor+direction,0,_samples.Count-1);
        if (Age(i) <= WindowSeconds) Inspect(i);
    }

    internal void ResetInspection() => Inspect(-1);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 8 || h < 8) return;
        bool contrast = SystemParameters.HighContrast;
        Brush text = contrast ? System.Windows.SystemColors.WindowTextBrush : Ink(186,190,193);
        Brush line = contrast ? text : Colors[(int)Kind];
        Brush minus = contrast ? text : Negative;
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,w,h));
        int cols = Signed ? 10 : 9, rows = Signed ? 6 : 4;
        for (int i=0; i<=cols; i++)
            dc.DrawLine(GridPen,new Point(w*i/cols,0),new Point(w*i/cols,h));
        for (int j=0; j<=rows; j++)
            dc.DrawLine(Signed && j==rows/2 ? CenterPen : GridPen,new Point(0,h*j/rows),new Point(w,h*j/rows));

        double peak = 0;
        if (Signed)
            for (int i=_samples.Count-1; i>=0 && Age(i)<=WindowSeconds; i--)
                if (Value(_samples[i]) is double reading && double.IsFinite(reading))
                    peak = Math.Max(peak,Math.Abs(reading));
        double scale = !Signed ? 100 : peak switch { <= 5 => 5, <= 10 => 10, <= 25 => 25, <= 50 => 50, <= 100 => 100, _ => Math.Ceiling(peak/50)*50 };
        double zero = Signed ? h/2 : h-1.3;
        double X(int i) => 1 + (w-3)*(1-Age(i)/WindowSeconds);
        double Y(double v) => zero - (zero-(Signed ? 16 : 1.5))*Math.Clamp(v/scale,Signed?-1:0,1);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string message,double x,double y,bool right=false,bool boxed=false)
        {
            var formatted = new FormattedText(message,CultureInfo.CurrentUICulture,
                System.Windows.FlowDirection.LeftToRight,PlotFace,9.5,text,dpi);
            if (right) x-=formatted.Width;
            if (boxed) dc.DrawRectangle(SystemColorsForPlot(),null,new Rect(x-2,y-1,formatted.Width+4,formatted.Height+2));
            dc.DrawText(formatted,new Point(x,y));
        }
        if (Signed)
        {
            Label($"+{scale} W",1,3);
            Label($"−{scale} W",1,h-14);
            Label("NET FLOW",w-1,3,true);
            Label("120 s",w-1,h-14,true);
            for(int i=0;i<9;i++) dc.DrawLine(CenterPen,new Point(0,zero+(i-4)*7),new Point(5,zero+(i-4)*7));
        }
        if (_samples.Count == 0) return;
        var positivePen = new Pen(line,Signed?1.55:1.15) { LineJoin=PenLineJoin.Round };
        var negativePen = new Pen(minus,1.55) { LineJoin=PenLineJoin.Round };
        Brush above=Fade(line,Signed?(byte)38:(byte)57), below=Fade(minus,59);
        var points = new List<Point>();
        void Trace(bool negative)
        {
            if (points.Count == 0) return;
            Brush brush = negative ? minus : line;
            if (points.Count == 1) dc.DrawEllipse(brush,null,points[0],1.4,1.4);
            else
            {
                var geometry = new StreamGeometry();
                using (var ctx=geometry.Open())
                {
                    ctx.BeginFigure(new Point(points[0].X,zero),true,false);
                    ctx.LineTo(points[0],false,false);
                    for(int k=1;k<points.Count;k++)
                    {
                        // Round a small section of a corner, bounded by adjacent samples.
                        var p=points[k];
                        if (k==points.Count-1 || Kind==InstrumentKind.Vram)
                            ctx.LineTo(p,true,true);
                        else
                        {
                            ctx.LineTo(p+(points[k-1]-p)*.19,true,true);
                            ctx.QuadraticBezierTo(p,p+(points[k+1]-p)*.19,true,true);
                        }
                    }
                    ctx.LineTo(new Point(points[^1].X,zero),false,false);
                }
                geometry.Freeze();
                dc.DrawGeometry(negative?below:above,negative?negativePen:positivePen,geometry);
            }
            points.Clear();
        }
        double previous = 0;
        for (int i=0;i<_samples.Count;i++)
        {
            if (Age(i)>WindowSeconds || Age(i)<0) continue;
            var sample = _samples[i];
            if (i>0 && (sample.Generation != _samples[i-1].Generation || sample.Source != _samples[i-1].Source ||
                Age(i-1)-Age(i)>32 || Age(i-1)<Age(i))) Trace(previous<0);
            if (Value(sample) is not double v || !double.IsFinite(v)) { Trace(previous<0); continue; }
            var current = new Point(X(i),Y(v));
            if (points.Count>0 && Signed && (v<0)!=(previous<0))
            {
                var last=points[^1];
                var cross=new Point(last.X+(current.X-last.X)*previous/(previous-v),zero);
                points.Add(cross);
                Trace(previous<0);
                points.Add(cross);
            }
            if (points.Count>0 && Kind==InstrumentKind.Vram) points.Add(new Point(current.X,points[^1].Y));
            points.Add(current);
            previous=v;
        }
        if (points.Count>0)
        {
            var end=points[^1];
            Trace(previous<0);
            Brush dot=previous<0 ? minus : line;
            if (Signed) dc.DrawEllipse(Fade(dot,54),null,end,6,6);
            double radius=Signed?3.25:2.15;
            dc.DrawEllipse(dot,null,end,radius,radius);
        }
        if (_cursor>=0 && _cursor<_samples.Count)
        {
            var s=_samples[_cursor];
            double pos=X(_cursor);
            dc.DrawLine(new Pen(text,.8),new Point(pos,0),new Point(pos,h));
            string readout=Value(s) is double val ? $"{val:0.0}{(Signed?" W":"%")}" : "—";
            if (Kind==InstrumentKind.Gpu && s.GpuPowerPercent is double p) readout+=$" · {p:F0}% PWR";
            Label($"{s.TimestampUtc.ToLocalTime():HH:mm:ss}  {readout}",w-4,h/2-6,true,true);
        }
    }

    private static Brush SystemColorsForPlot() => SystemParameters.HighContrast ? System.Windows.SystemColors.WindowBrush : Brushes.Black;
}
