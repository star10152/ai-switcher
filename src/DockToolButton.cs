using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace AISwitcher;

internal sealed class DockToolButton(DockAction command) : DockControl
{
    private readonly Font _badgeFont = new("Segoe UI", 6.75f, FontStyle.Bold);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool Active { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public PendingActivity Pending { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (Width < 12 || Height < 12) return;
        float s = DeviceDpi / 96f;
        float w = Width / s, h = Height / s;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var saved = g.Save();
        g.ScaleTransform(s, s);
        var (_, pendingInk, pendingTint) = DockTheme.ActivityColors(Pending.Highest);
        int pendingCount = Pending.Count;
        var color = command == DockAction.Pending
            ? pendingCount == 0 ? DockTheme.Tone(0x8b98a9, 0x8290a6) : pendingInk
            : Active ? DockTheme.Blue : DockTheme.Tone(0x53657d, 0xa9b6ca);
        if (Active || Hovered || Pressed || pendingCount > 0)
            DockTheme.Fill(g, new RectangleF(0.75f, 2, w - 1.5f, h - 4), 9,
                Pressed ? DockTheme.Selection : Active ? DockTheme.Tone(0xe2ecff, 0x303e57)
                    : pendingCount > 0 ? pendingTint : DockTheme.Hover);
        g.TranslateTransform((w - 18) / 2, (h - 18) / 2);
        using var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        DrawGlyph(g, pen);
        g.Restore(saved);
        if (pendingCount > 0)
        {
            int d = (int)Math.Round(13 * s);
            var badge = new Rectangle(Width - d, 0, d, d);
            using var fill = new SolidBrush(color);
            g.FillEllipse(fill, badge);
            TextRenderer.DrawText(g, pendingCount.ToString(), _badgeFont, badge, Color.White,
                TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    private void DrawGlyph(Graphics g, Pen pen)
    {
        void Line(float x, float y, float toX, float toY) => g.DrawLine(pen, x, y, toX, toY);
        void Box(float x, float y, float w, float h, float radius)
        {
            using var path = DockTheme.Rounded(new RectangleF(x, y, w, h), radius);
            g.DrawPath(pen, path);
        }

        switch (command)
        {
            case DockAction.Pending:
                using (var bell = new GraphicsPath())
                {
                    bell.AddBezier(4, 7, 4, 1, 14, 1, 14, 7);
                    bell.AddBezier(14, 7, 14, 10, 14, 11, 16, 13);
                    bell.AddLine(16, 13, 2, 13);
                    bell.AddBezier(2, 13, 4, 11, 4, 10, 4, 7);
                    bell.CloseFigure();
                    g.DrawPath(pen, bell);
                }
                g.DrawArc(pen, 7, 13.5f, 4, 3, 0, 180);
                break;
            case DockAction.Broadcast:
                using (var bubble = new GraphicsPath())
                {
                    bubble.AddLines([new PointF(3, 2), new PointF(12.5f, 2), new PointF(14, 3.5f),
                        new PointF(14, 9.5f), new PointF(12.5f, 11), new PointF(6.5f, 11),
                        new PointF(2, 14.5f), new PointF(2, 3.5f)]);
                    bubble.CloseFigure();
                    g.DrawPath(pen, bubble);
                }
                g.DrawLines(pen, [new PointF(16.5f, 6.5f), new PointF(16.5f, 13.5f),
                    new PointF(14.5f, 15), new PointF(9, 15)]);
                Line(5, 6.5f, 11, 6.5f);
                break;
            case DockAction.SplitTopBottom:
            case DockAction.SplitLeftRight:
                Box(1.75f, 2.75f, 14.5f, 12.5f, 2.3f);
                if (command == DockAction.SplitTopBottom) Line(2, 9, 16, 9);
                else Line(9, 3, 9, 15);
                break;
            case DockAction.Expand:
                if (Active)
                {
                    Line(2, 2, 6.5f, 6.5f); Line(2, 6.5f, 6.5f, 6.5f); Line(6.5f, 2, 6.5f, 6.5f);
                    Line(16, 16, 11.5f, 11.5f); Line(16, 11.5f, 11.5f, 11.5f); Line(11.5f, 16, 11.5f, 11.5f);
                }
                else
                {
                    Line(2, 2, 7, 7); Line(2, 7, 2, 2); Line(2, 2, 7, 2);
                    Line(16, 16, 11, 11); Line(16, 11, 16, 16); Line(16, 16, 11, 16);
                }
                break;
            case DockAction.Return:
                g.DrawLines(pen, [new PointF(6, 4), new PointF(2, 8), new PointF(6, 12)]);
                g.DrawBezier(pen, 2, 8, 7, 8, 16, 5, 16, 14);
                break;
            case DockAction.ToggleAi:
                using (var eye = new GraphicsPath())
                {
                    eye.AddBezier(1, 9, 5, 2, 13, 2, 17, 9);
                    eye.AddBezier(17, 9, 13, 16, 5, 16, 1, 9);
                    g.DrawPath(pen, eye);
                }
                g.DrawEllipse(pen, 6.7f, 6.7f, 4.6f, 4.6f);
                if (Active)
                {
                    using var cut = new Pen(DockTheme.Tone(0xe2ecff, 0x303e57), 3.9f);
                    g.DrawLine(cut, 3, 2, 15, 16);
                    Line(3, 2, 15, 16);
                }
                break;
            case DockAction.Reset:
                Line(9, 2, 9, 11);
                g.DrawLines(pen, [new PointF(5.5f, 8), new PointF(9, 11.5f), new PointF(12.5f, 8)]);
                Line(3, 15, 15, 15);
                break;
            case DockAction.Settings:
                using (var brush = new SolidBrush(pen.Color))
                    for (int x = 3; x <= 13; x += 5) g.FillEllipse(brush, x - 0.5f, 7.9f, 2.2f, 2.2f);
                break;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _badgeFont.Dispose();
        base.Dispose(disposing);
    }
}
