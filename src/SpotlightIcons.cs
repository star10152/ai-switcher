using System.Drawing.Drawing2D;

namespace AISwitcher;

internal enum SpotlightGlyph { Globe, System, Folder }

internal static class SpotlightIcons
{
    public static void Draw(Graphics graphics, int x, int y, int size, SpotlightGlyph glyph)
    {
        var (tile, stroke) = glyph switch
        {
            SpotlightGlyph.Globe => (DockTheme.Tone(0xdceaff, 0x30476a), DockTheme.Blue),
            SpotlightGlyph.System => (DockTheme.Tone(0xede6fc, 0x473962), DockTheme.Tone(0x7052ad, 0xd6bfff)),
            _ => (DockTheme.Tone(0xffefd4, 0x51402e), DockTheme.Amber)
        };
        var transform = graphics.Save();
        graphics.TranslateTransform(x, y);
        graphics.ScaleTransform(size / 28f, size / 28f);
        DockTheme.Fill(graphics, new RectangleF(0, 0, 28, 28), 8, tile);
        using var pen = new Pen(stroke, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        switch (glyph)
        {
            case SpotlightGlyph.Globe:
                graphics.DrawEllipse(pen, 6, 6, 16, 16);
                graphics.DrawEllipse(pen, 10, 6, 8, 16);
                graphics.DrawLine(pen, 6, 14, 22, 14);
                break;
            case SpotlightGlyph.System:
                using (var frame = DockTheme.Rounded(new RectangleF(5.5f, 7, 17, 14), 3))
                    graphics.DrawPath(pen, frame);
                graphics.DrawLines(pen, [new PointF(9, 11), new(12, 14), new(9, 17)]);
                graphics.DrawLine(pen, 14.5f, 17, 19, 17);
                break;
            case SpotlightGlyph.Folder:
                using (var path = new GraphicsPath())
                {
                    path.AddLines([new PointF(5, 10), new(5, 8), new(11, 8), new(13.5f, 10.5f), new(21, 10.5f),
                        new(23, 12.5f), new(21.5f, 20), new(5, 20)]);
                    path.CloseFigure();
                    graphics.DrawPath(pen, path);
                }
                graphics.DrawLine(pen, 5.5f, 12.5f, 22, 12.5f);
                break;
        }
        graphics.Restore(transform);
    }
}
