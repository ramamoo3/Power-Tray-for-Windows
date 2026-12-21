using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace PowerTray.App;

/// <summary>
/// Lightweight, zero-dependency Task-Manager-style live area/sparkline chart.
/// Renders directly via DrawingContext — ultra low CPU/RAM and 100% SoftwareOnly safe (zero GPU context).
/// Caches frozen Pens and batches signed power fills into at most 2 StreamGeometries per repaint.
/// </summary>
public sealed class SparklineChart : FrameworkElement
{
    private IReadOnlyList<double?> _values = Array.Empty<double?>();
    private IReadOnlyList<double?> _secondaryValues = Array.Empty<double?>();
    private double _minValue;
    private double _maxValue = 100.0;
    private bool _isSignedPower;
    private bool _showGrid = true;
    private Brush _strokeBrush = Brushes.DodgerBlue;
    private Brush _secondaryStrokeBrush = Brushes.Orange;
    private Brush _fillBrush = Brushes.Transparent;
    private Brush _positiveBrush = Brushes.LimeGreen;
    private Brush _positiveFillBrush = Brushes.Transparent;
    private Brush _negativeBrush = Brushes.IndianRed;
    private Brush _negativeFillBrush = Brushes.Transparent;
    private Brush _gridBrush = Brushes.Gray;
    private Brush _backgroundBrush = Brushes.Transparent;

    private Pen? _cachedGridPen;
    private Pen? _cachedZeroPen;
    private Pen? _cachedStrokePen;
    private Pen? _cachedSecondaryPen;
    private Pen? _cachedPosPen;
    private Pen? _cachedNegPen;

    public bool IsSignedPower
    {
        get => _isSignedPower;
        set { if (_isSignedPower != value) { _isSignedPower = value; InvalidateVisual(); } }
    }

    public bool ShowGrid
    {
        get => _showGrid;
        set { if (_showGrid != value) { _showGrid = value; InvalidateVisual(); } }
    }

    public double MinValue
    {
        get => _minValue;
        set { if (!_minValue.Equals(value)) { _minValue = value; InvalidateVisual(); } }
    }

    public double MaxValue
    {
        get => _maxValue;
        set { if (!_maxValue.Equals(value)) { _maxValue = value; InvalidateVisual(); } }
    }

    public Brush StrokeBrush
    {
        get => _strokeBrush;
        set { if (!ReferenceEquals(_strokeBrush, value)) { _strokeBrush = value; _cachedStrokePen = null; InvalidateVisual(); } }
    }

    public Brush SecondaryStrokeBrush
    {
        get => _secondaryStrokeBrush;
        set { if (!ReferenceEquals(_secondaryStrokeBrush, value)) { _secondaryStrokeBrush = value; _cachedSecondaryPen = null; InvalidateVisual(); } }
    }

    public Brush FillBrush
    {
        get => _fillBrush;
        set { if (!ReferenceEquals(_fillBrush, value)) { _fillBrush = value; InvalidateVisual(); } }
    }

    public Brush PositiveBrush
    {
        get => _positiveBrush;
        set { if (!ReferenceEquals(_positiveBrush, value)) { _positiveBrush = value; _cachedPosPen = null; InvalidateVisual(); } }
    }

    public Brush PositiveFillBrush
    {
        get => _positiveFillBrush;
        set { if (!ReferenceEquals(_positiveFillBrush, value)) { _positiveFillBrush = value; InvalidateVisual(); } }
    }

    public Brush NegativeBrush
    {
        get => _negativeBrush;
        set { if (!ReferenceEquals(_negativeBrush, value)) { _negativeBrush = value; _cachedNegPen = null; InvalidateVisual(); } }
    }

    public Brush NegativeFillBrush
    {
        get => _negativeFillBrush;
        set { if (!ReferenceEquals(_negativeFillBrush, value)) { _negativeFillBrush = value; InvalidateVisual(); } }
    }

    public Brush GridBrush
    {
        get => _gridBrush;
        set { if (!ReferenceEquals(_gridBrush, value)) { _gridBrush = value; _cachedGridPen = null; _cachedZeroPen = null; InvalidateVisual(); } }
    }

    public Brush ChartBackground
    {
        get => _backgroundBrush;
        set { if (!ReferenceEquals(_backgroundBrush, value)) { _backgroundBrush = value; InvalidateVisual(); } }
    }

    public void SetData(IReadOnlyList<double?>? values)
    {
        _values = values ?? Array.Empty<double?>();
        InvalidateVisual();
    }

    public void SetSecondaryData(IReadOnlyList<double?>? values)
    {
        _secondaryValues = values ?? Array.Empty<double?>();
        InvalidateVisual();
    }

    private Pen GetGridPen()
    {
        if (_cachedGridPen is null)
        {
            _cachedGridPen = new Pen(_gridBrush, 1.0);
            if (_cachedGridPen.CanFreeze) _cachedGridPen.Freeze();
        }
        return _cachedGridPen;
    }

    private Pen GetZeroPen()
    {
        if (_cachedZeroPen is null)
        {
            _cachedZeroPen = new Pen(_gridBrush, 1.0) { DashStyle = DashStyles.Dash };
            if (_cachedZeroPen.CanFreeze) _cachedZeroPen.Freeze();
        }
        return _cachedZeroPen;
    }

    private Pen GetStrokePen()
    {
        if (_cachedStrokePen is null)
        {
            _cachedStrokePen = new Pen(_strokeBrush, 1.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (_cachedStrokePen.CanFreeze) _cachedStrokePen.Freeze();
        }
        return _cachedStrokePen;
    }

    private Pen GetSecondaryPen()
    {
        if (_cachedSecondaryPen is null)
        {
            _cachedSecondaryPen = new Pen(_secondaryStrokeBrush, 1.5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (_cachedSecondaryPen.CanFreeze) _cachedSecondaryPen.Freeze();
        }
        return _cachedSecondaryPen;
    }

    private Pen GetPosPen()
    {
        if (_cachedPosPen is null)
        {
            _cachedPosPen = new Pen(_positiveBrush, 1.85) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (_cachedPosPen.CanFreeze) _cachedPosPen.Freeze();
        }
        return _cachedPosPen;
    }

    private Pen GetNegPen()
    {
        if (_cachedNegPen is null)
        {
            _cachedNegPen = new Pen(_negativeBrush, 1.85) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (_cachedNegPen.CanFreeze) _cachedNegPen.Freeze();
        }
        return _cachedNegPen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 8 || h < 8)
        {
            return;
        }

        dc.DrawRoundedRectangle(_backgroundBrush, null, new Rect(0, 0, w, h), 8, 8);

        if (_showGrid)
        {
            Pen gridPen = GetGridPen();
            // Minimal macOS Activity Monitor horizontal guides (no noisy vertical grid cage).
            int hLines = _isSignedPower ? 2 : 2;
            for (int i = 1; i <= hLines; i++)
            {
                double y = Math.Round((h / (hLines + 1)) * i) + 0.5;
                dc.DrawLine(gridPen, new Point(0, y), new Point(w, y));
            }
        }

        if (_isSignedPower)
        {
            RenderSignedPower(dc, w, h);
        }
        else
        {
            RenderStandardArea(dc, w, h);
        }
    }

    private void RenderStandardArea(DrawingContext dc, double w, double h)
    {
        int count = _values.Count;
        if (count == 0) return;

        double range = Math.Max(0.001, _maxValue - _minValue);
        const int slots = 60;
        int visibleCount = Math.Min(count, slots);
        int startIndex = count - visibleCount;
        double stepX = w / Math.Max(1, slots - 1);

        var points = new List<Point>(visibleCount);
        for (int i = 0; i < visibleCount; i++)
        {
            double? raw = _values[startIndex + i];
            if (!raw.HasValue || double.IsNaN(raw.Value) || double.IsInfinity(raw.Value)) continue;
            double x = w - ((visibleCount - 1 - i) * stepX);
            double norm = Math.Clamp((raw.Value - _minValue) / range, 0.0, 1.0);
            double y = (h - 2.0) - (norm * (h - 4.0));
            points.Add(new Point(x, y));
        }

        if (points.Count == 0) return;
        if (points.Count == 1)
        {
            points.Insert(0, new Point(Math.Max(0, points[0].X - stepX), points[0].Y));
        }

        var fillGeom = new StreamGeometry();
        using (StreamGeometryContext ctx = fillGeom.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, h), isFilled: true, isClosed: true);
            ctx.LineTo(points[0], isStroked: false, isSmoothJoin: false);
            for (int i = 1; i < points.Count; i++)
            {
                ctx.LineTo(points[i], isStroked: false, isSmoothJoin: true);
            }
            ctx.LineTo(new Point(points[^1].X, h), isStroked: false, isSmoothJoin: false);
        }
        fillGeom.Freeze();
        dc.DrawGeometry(_fillBrush, null, fillGeom);

        var lineGeom = new StreamGeometry();
        using (StreamGeometryContext ctx = lineGeom.Open())
        {
            ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (int i = 1; i < points.Count; i++)
            {
                ctx.LineTo(points[i], isStroked: true, isSmoothJoin: true);
            }
        }
        lineGeom.Freeze();
        dc.DrawGeometry(null, GetStrokePen(), lineGeom);

        dc.DrawEllipse(_fillBrush, null, points[^1], 5.0, 5.0);
        dc.DrawEllipse(_strokeBrush, null, points[^1], 2.7, 2.7);

        RenderSecondaryOverlay(dc, w, h, range, slots, stepX);
    }

    private void RenderSecondaryOverlay(DrawingContext dc, double w, double h, double range, int slots, double stepX)
    {
        int secCount = _secondaryValues.Count;
        if (secCount < 2) return;

        int visible = Math.Min(secCount, slots);
        int start = secCount - visible;

        var geom = new StreamGeometry();
        bool inSegment = false;
        Point? lastPt = null;
        using (StreamGeometryContext ctx = geom.Open())
        {
            for (int i = 0; i < visible; i++)
            {
                double? raw = _secondaryValues[start + i];
                if (!raw.HasValue || double.IsNaN(raw.Value) || double.IsInfinity(raw.Value))
                {
                    inSegment = false;
                    continue;
                }

                double x = w - ((visible - 1 - i) * stepX);
                double norm = Math.Clamp((raw.Value - _minValue) / range, 0.0, 1.0);
                double y = (h - 2.0) - (norm * (h - 4.0));
                var pt = new Point(x, y);
                if (!inSegment)
                {
                    ctx.BeginFigure(pt, isFilled: false, isClosed: false);
                    inSegment = true;
                }
                else
                {
                    ctx.LineTo(pt, isStroked: true, isSmoothJoin: true);
                }
                lastPt = pt;
            }
        }

        if (lastPt.HasValue)
        {
            geom.Freeze();
            dc.DrawGeometry(null, GetSecondaryPen(), geom);
            dc.DrawEllipse(_secondaryStrokeBrush, null, lastPt.Value, 2.2, 2.2);
        }
    }

    private void RenderSignedPower(DrawingContext dc, double w, double h)
    {
        double zeroY = Math.Round(h * 0.5) + 0.5;
        dc.DrawLine(GetZeroPen(), new Point(0, zeroY), new Point(w, zeroY));

        int count = _values.Count;
        if (count == 0) return;

        const int slots = 60;
        int visibleCount = Math.Min(count, slots);
        int startIndex = count - visibleCount;

        // Auto-scale symmetric range cleanly (minimum ±25W so tiny noise doesn't look huge).
        double maxAbs = 25.0;
        for (int i = startIndex; i < count; i++)
        {
            double? v = _values[i];
            if (v.HasValue && !double.IsNaN(v.Value) && !double.IsInfinity(v.Value))
            {
                maxAbs = Math.Max(maxAbs, Math.Abs(v.Value) * 1.15);
            }
        }

        double stepX = w / Math.Max(1, slots - 1);
        double halfH = (h * 0.5) - 3.0;

        var pts = new List<(Point Pt, double Val)>(visibleCount);
        for (int i = 0; i < visibleCount; i++)
        {
            double? raw = _values[startIndex + i];
            if (!raw.HasValue || double.IsNaN(raw.Value) || double.IsInfinity(raw.Value)) continue;
            double x = w - ((visibleCount - 1 - i) * stepX);
            double norm = Math.Clamp(raw.Value / maxAbs, -1.0, 1.0);
            double y = zeroY - (norm * halfH);
            pts.Add((new Point(x, y), raw.Value));
        }

        if (pts.Count == 0) return;
        if (pts.Count == 1)
        {
            pts.Insert(0, (new Point(Math.Max(0, pts[0].Pt.X - stepX), pts[0].Pt.Y), pts[0].Val));
        }

        // Batch all positive and negative polygons/lines into 4 total StreamGeometries instead of ~60 per frame.
        var posFill = new StreamGeometry();
        var negFill = new StreamGeometry();
        var posLine = new StreamGeometry();
        var negLine = new StreamGeometry();
        bool hasPos = false;
        bool hasNeg = false;

        using (StreamGeometryContext pf = posFill.Open())
        using (StreamGeometryContext nf = negFill.Open())
        using (StreamGeometryContext pl = posLine.Open())
        using (StreamGeometryContext nl = negLine.Open())
        {
            for (int i = 1; i < pts.Count; i++)
            {
                var a = pts[i - 1];
                var b = pts[i];
                bool aNeg = a.Val < -0.05;
                bool bNeg = b.Val < -0.05;

                if (aNeg != bNeg && Math.Abs(a.Val - b.Val) > 0.001)
                {
                    double t = Math.Clamp(a.Val / (a.Val - b.Val), 0.0, 1.0);
                    var cross = new Point(a.Pt.X + ((b.Pt.X - a.Pt.X) * t), zeroY);
                    AppendSegment(aNeg ? nf : pf, aNeg ? nl : pl, a.Pt, cross, zeroY);
                    AppendSegment(bNeg ? nf : pf, bNeg ? nl : pl, cross, b.Pt, zeroY);
                    hasPos = true;
                    hasNeg = true;
                }
                else if (aNeg && bNeg)
                {
                    AppendSegment(nf, nl, a.Pt, b.Pt, zeroY);
                    hasNeg = true;
                }
                else
                {
                    AppendSegment(pf, pl, a.Pt, b.Pt, zeroY);
                    hasPos = true;
                }
            }
        }

        if (hasPos)
        {
            posFill.Freeze();
            posLine.Freeze();
            dc.DrawGeometry(_positiveFillBrush, null, posFill);
            dc.DrawGeometry(null, GetPosPen(), posLine);
        }

        if (hasNeg)
        {
            negFill.Freeze();
            negLine.Freeze();
            dc.DrawGeometry(_negativeFillBrush, null, negFill);
            dc.DrawGeometry(null, GetNegPen(), negLine);
        }

        var last = pts[^1];
        bool lastNeg = last.Val < -0.05;
        dc.DrawEllipse(lastNeg ? _negativeFillBrush : _positiveFillBrush, null, last.Pt, 5.2, 5.2);
        dc.DrawEllipse(lastNeg ? _negativeBrush : _positiveBrush, null, last.Pt, 2.8, 2.8);
    }

    private static void AppendSegment(StreamGeometryContext fillCtx, StreamGeometryContext lineCtx, Point a, Point b, double zeroY)
    {
        fillCtx.BeginFigure(new Point(a.X, zeroY), isFilled: true, isClosed: true);
        fillCtx.LineTo(a, false, false);
        fillCtx.LineTo(b, false, false);
        fillCtx.LineTo(new Point(b.X, zeroY), false, false);

        lineCtx.BeginFigure(a, isFilled: false, isClosed: false);
        lineCtx.LineTo(b, isStroked: true, isSmoothJoin: true);
    }
}
