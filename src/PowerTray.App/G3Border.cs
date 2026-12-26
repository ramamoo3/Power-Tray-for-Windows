using System.Windows.Media.Animation;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using CheckBox = System.Windows.Controls.CheckBox;
using RadioButton = System.Windows.Controls.RadioButton;
using Pen = System.Windows.Media.Pen;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace PowerTray.App;

/// <summary>Uniform button border with curvature-continuous corners. Layout, padding
/// and input remain standard WPF Border behavior.</summary>
public sealed class G3Border : Border
{
    private StreamGeometry? _shape;
    private (Size Size, double Radius, double Stroke) _key;
    private Pen? _pen;

    private SolidColorBrush? _fill, _edge;

    private static bool Motion => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    // Animate a private brush, never a shared resource. The target color is the
    // base value, so completed animations need no timer or completion callback.
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != BackgroundProperty && e.Property != BorderBrushProperty) return;
        ref var brush = ref (e.Property == BackgroundProperty ? ref _fill : ref _edge);
        if (!IsVisible || !IsLoaded || !Motion || e.NewValue is not SolidColorBrush target ||
            e.OldValue is not SolidColorBrush previous)
        {
            brush = null;
            return;
        }
        var from = brush?.Color ?? previous.Color;
        var to = target.Color;
        if (from.A == 0) from = System.Windows.Media.Color.FromArgb(0, to.R, to.G, to.B);
        if (to.A == 0) to = System.Windows.Media.Color.FromArgb(0, from.R, from.G, from.B);
        int ms = TemplatedParent is ButtonBase { IsPressed: true } ? 60 :
            TemplatedParent is RadioButton ? 130 : 90;
        brush = new SolidColorBrush(to);
        brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    public static readonly DependencyProperty TravelProperty = DependencyProperty.RegisterAttached(
        "Travel", typeof(double), typeof(G3Border), new PropertyMetadata(0d, OnTravel));
    public static void SetTravel(DependencyObject target, double value) => target.SetValue(TravelProperty, value);
    public static double GetTravel(DependencyObject target) => (double)target.GetValue(TravelProperty);

    private static void OnTravel(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        var knob = (FrameworkElement)target;
        var start = (knob.RenderTransform as TranslateTransform)?.X ?? 0;
        var shift = new TranslateTransform((double)e.NewValue, 0);
        knob.RenderTransform = shift;
        if (knob.IsLoaded && knob.IsVisible && Motion)
            shift.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(start, shift.X, TimeSpan.FromMilliseconds(150))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
    }

    protected override void OnRender(DrawingContext dc)
    {
        var r = CornerRadius.TopLeft;
        var stroke = BorderThickness.Left;
        // Common corner run for rectangular control faces. Circular icon buttons and switches retain full ends.
        bool isCircularOrCapsule = r >= Math.Min(ActualWidth, ActualHeight) / 2.0 - 0.5;
        if (r > 0 && !isCircularOrCapsule && TemplatedParent is (ButtonBase or ComboBoxItem) &&
            TemplatedParent is not CheckBox && CornerRadius == new CornerRadius(r))
            r = Math.Min(10, ActualHeight * 0.20);
        if (r <= 0 || CornerRadius != new CornerRadius(CornerRadius.TopLeft) ||
            BorderThickness != new Thickness(stroke) ||
            Math.Min(ActualWidth, ActualHeight) <= stroke)
        {
            base.OnRender(dc);
            return;
        }

        var key = (RenderSize, r, stroke);
        if (_shape == null || key != _key)
        {
            _shape = Outline(RenderSize, r, stroke);
            _key = key;
        }
        var edge = _edge ?? BorderBrush;
        if (stroke == 0 || edge == null)
            _pen = null;
        else if (_pen?.Brush != edge || _pen.Thickness != stroke)
        {
            _pen = new Pen(edge, stroke);
            if (_pen.CanFreeze) _pen.Freeze();
        }

        dc.DrawGeometry(_fill ?? Background, _pen, _shape);
    }

    // Symmetric degree-seven Bezier. The first four control points lie on
    // the incoming edge, the last four on the outgoing edge. The normal
    // displacement starts at t^4, so curvature and its arc-length derivative
    // both vanish at each straight join (G3). The tangent stays nonzero.
    private static double F(double t) =>
        t * t * t * t * (12.25 + t * (-24.15 + t * (17.15 - 4.25 * t)));

    private static double D(double t) =>
        t * t * t * (49 + t * (-120.75 + t * (102.9 - 29.75 * t)));

    private static StreamGeometry Outline(Size size, double radius, double stroke)
    {
        double a = stroke / 2, right = size.Width - a, bottom = size.Height - a;
        // A continuous corner starts earlier than a circular arc of similar weight.
        double run = Math.Min(1.5 * radius, Math.Min(size.Width, size.Height) / 2) - a;
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(a + run, a), true, true);
            Corner(right, a, -run, run);
            Corner(right, bottom, -run, -run, true);
            Corner(a, bottom, run, -run);
            Corner(a, a, run, run, true);

            void Corner(double x, double y, double dx, double dy, bool swap = false)
            {
                // WPF supports cubics. Approximate the analytic profile using
                // short Hermite spans, sharing endpoints and tangents.
                const int spans = 8;
                Point Sample(double t, double offset = 0)
                {
                    double u = F(1 - t) - offset * D(1 - t);
                    double v = F(t) + offset * D(t);
                    return new Point(x + dx * (swap ? v : u), y + dy * (swap ? u : v));
                }
                path.LineTo(Sample(0), true, true);
                for (int i = 0; i < spans; i++)
                {
                    double t = (double)i / spans, end = (double)(i + 1) / spans;
                    const double step = 1.0 / (3 * spans);
                    path.BezierTo(Sample(t, step), Sample(end, -step), Sample(end), true, true);
                }
            }
        }
        shape.Freeze();
        return shape;
    }
}
