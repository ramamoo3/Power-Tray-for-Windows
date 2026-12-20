using System.Drawing;
using Forms = System.Windows.Forms;

namespace PowerTray.App;

/// <summary>
/// Renders the system tray ContextMenuStrip to match Windows 11 Light/Dark theme
/// and user accent color cleanly (avoids the legacy white WinForms menu in Dark Mode).
/// </summary>
internal sealed class FluentTrayMenuRenderer : Forms.ToolStripProfessionalRenderer
{
    private readonly bool _isDark;
    private readonly Color _accent;

    public FluentTrayMenuRenderer(bool isDark, Color accent)
        : base(new FluentColorTable(isDark, accent))
    {
        _isDark = isDark;
        _accent = accent;
        RoundedEdges = false;
    }

    protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
    {
        var g = e.Graphics;
        var prevMode = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        var box = new Rectangle(e.ImageRectangle.X + 2, e.ImageRectangle.Y + 2, 14, 14);
        using (var bgBrush = new SolidBrush(Color.FromArgb(_isDark ? 65 : 40, _accent)))
        using (var borderPen = new Pen(_accent, 1.2f))
        {
            g.FillRectangle(bgBrush, box);
            g.DrawRectangle(borderPen, box);
        }

        using (var checkPen = new Pen(_isDark ? Color.White : Color.FromArgb(20, 20, 20), 1.8f))
        {
            checkPen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
            checkPen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
            g.DrawLines(checkPen, new[]
            {
                new PointF(box.X + 3.2f, box.Y + 7.2f),
                new PointF(box.X + 6.0f, box.Y + 10.2f),
                new PointF(box.X + 10.8f, box.Y + 4.2f),
            });
        }

        g.SmoothingMode = prevMode;
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled
            ? (_isDark ? Color.FromArgb(120, 120, 120) : Color.FromArgb(150, 150, 150))
            : (_isDark ? Color.FromArgb(245, 245, 245) : Color.FromArgb(26, 26, 26));
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(_isDark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(224, 224, 224));
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    private sealed class FluentColorTable : Forms.ProfessionalColorTable
    {
        private readonly bool _dark;
        private readonly Color _accent;

        public FluentColorTable(bool dark, Color accent)
        {
            _dark = dark;
            _accent = accent;
            UseSystemColors = false;
        }

        public override Color ToolStripDropDownBackground => _dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(250, 250, 250);
        public override Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Color ImageMarginGradientEnd => ToolStripDropDownBackground;
        public override Color MenuBorder => _dark ? Color.FromArgb(68, 68, 68) : Color.FromArgb(215, 215, 215);
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => _dark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(234, 234, 234);
        public override Color CheckBackground => Color.FromArgb(50, _accent);
        public override Color CheckSelectedBackground => Color.FromArgb(75, _accent);
    }
}
