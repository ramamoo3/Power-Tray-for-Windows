using System.Drawing;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace PowerTray.App;

/// <summary>
/// Renders the system tray ContextMenuStrip in macOS Sequoia popover menu styling
/// (clean translucent-inspired dark/light palette, rounded accent selection highlight).
/// </summary>
internal sealed class FluentTrayMenuRenderer : Forms.ToolStripProfessionalRenderer
{
    private readonly bool _isDark;
    private readonly Color _accent;

    public FluentTrayMenuRenderer(bool isDark, Color accent)
        : base(new MacColorTable(isDark, accent))
    {
        _isDark = isDark;
        _accent = accent;
        RoundedEdges = false;
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled)
        {
            return;
        }

        Graphics g = e.Graphics;
        SmoothingMode prev = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new Rectangle(5, 1, e.Item.Width - 10, e.Item.Height - 2);
        using GraphicsPath path = RoundedRect(rect, 5);
        using var fill = new SolidBrush(_accent);
        g.FillPath(fill, path);

        g.SmoothingMode = prev;
    }

    protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
    {
        Graphics g = e.Graphics;
        SmoothingMode prevMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        bool selected = e.Item.Selected && e.Item.Enabled;
        Color checkColor = selected ? Color.White : _accent;

        var box = new Rectangle(e.ImageRectangle.X + 2, e.ImageRectangle.Y + 2, 14, 14);
        using (var checkPen = new Pen(checkColor, 1.9f))
        {
            checkPen.StartCap = LineCap.Round;
            checkPen.EndCap = LineCap.Round;
            g.DrawLines(checkPen, new[]
            {
                new PointF(box.X + 2.8f, box.Y + 7.2f),
                new PointF(box.X + 5.8f, box.Y + 10.2f),
                new PointF(box.X + 11.2f, box.Y + 4.0f),
            });
        }

        g.SmoothingMode = prevMode;
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        if (!e.Item.Enabled)
        {
            e.TextColor = _isDark ? Color.FromArgb(124, 124, 130) : Color.FromArgb(134, 134, 139);
        }
        else if (e.Item.Selected)
        {
            e.TextColor = Color.White;
        }
        else
        {
            e.TextColor = _isDark ? Color.FromArgb(245, 245, 247) : Color.FromArgb(29, 29, 31);
        }
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(_isDark ? Color.FromArgb(56, 56, 60) : Color.FromArgb(224, 224, 228));
        e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class MacColorTable : Forms.ProfessionalColorTable
    {
        private readonly bool _dark;
        private readonly Color _accent;

        public MacColorTable(bool dark, Color accent)
        {
            _dark = dark;
            _accent = accent;
            UseSystemColors = false;
        }

        public override Color ToolStripDropDownBackground => _dark ? Color.FromArgb(0x2A, 0x2A, 0x2D) : Color.FromArgb(0xFB, 0xFB, 0xFD);
        public override Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Color ImageMarginGradientEnd => ToolStripDropDownBackground;
        public override Color MenuBorder => _dark ? Color.FromArgb(0x45, 0x45, 0x4A) : Color.FromArgb(0xD2, 0xD2, 0xD7);
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => _accent;
        public override Color CheckBackground => Color.Transparent;
        public override Color CheckSelectedBackground => Color.Transparent;
    }
}
