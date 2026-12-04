using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AISwitcher;

internal abstract class DockControl : Button
{
    protected bool Hovered { get; private set; }
    protected bool Pressed { get; private set; }
    protected DockControl()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        TabStop = false;
        Cursor = Cursors.Hand;
        BackColor = DockTheme.Fog;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override bool ShowFocusCues => false;
    protected override void OnMouseEnter(EventArgs e) { Hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hovered = Pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Pressed = e.Button == MouseButtons.Left; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { Pressed = false; Invalidate(); base.OnMouseUp(e); }
}

internal sealed class DockButton : DockControl
{
    private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter
        | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping;
    private readonly Font _nameFont = new(DockTheme.FontName, 9f, FontStyle.Bold);
    private readonly Font _compactFont = new(DockTheme.FontName, 8.25f, FontStyle.Bold);
    private readonly Font _stateFont = new(DockTheme.FontName, 7.25f);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public Bitmap? ProductIcon { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool IconIsDark { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Hint { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public Color Accent { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool IsCurrent { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public ActivityState Activity { get; set; } = ActivityState.Offline;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Caption { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public float Pulse { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool DropTarget { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (Width < 12 || Height < 12) return;
        float s = DeviceDpi / 96f;
        int Px(float value) => (int)Math.Round(s * value);
        float w = Width / s, h = Height / s;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var original = g.Save();
        g.ScaleTransform(s, s);
        const float inset = 5f, radius = 10.5f;
        var card = new RectangleF(inset, inset, w - inset * 2, h - inset * 2);
        var (glow, ink, tint) = DockTheme.ActivityColors(Activity);
        bool hasGlow = !glow.IsEmpty;
        float pulse = Activity is ActivityState.Working or ActivityState.Waiting ? Pulse : 0.5f;

        if (hasGlow)
            DockTheme.DrawGlow(g, card, radius, glow, pulse);
        else if (IsCurrent)
        {
            DockTheme.Fill(g, new RectangleF(card.X, card.Y + 2.75f, card.Width, card.Height), radius, DockTheme.ShadowFar);
            DockTheme.Fill(g, new RectangleF(card.X, card.Y + 1.25f, card.Width, card.Height), radius, DockTheme.ShadowNear);
        }

        Color fill = IsCurrent ? DockTheme.CardFillCurrent : DropTarget ? DockTheme.CardFillDrop
            : Pressed ? DockTheme.CardFillPressed : hasGlow ? tint
            : Hovered ? DockTheme.CardFillHover : Activity == ActivityState.Offline
            ? DockTheme.CardFillOffline : DockTheme.CardFill;
        Color stroke = hasGlow ? Color.FromArgb((int)(170 + pulse * 47), glow)
            : DropTarget ? Color.FromArgb(205, Accent) : IsCurrent ? Color.FromArgb(95, Accent)
            : Hovered ? DockTheme.CardStrokeHover : Activity == ActivityState.Offline
            ? DockTheme.CardStrokeOffline : DockTheme.CardStroke;
        DockTheme.Fill(g, card, radius, fill);
        using (var outline = DockTheme.Rounded(card, radius))
        using (var pen = new Pen(stroke, DropTarget ? 1.5f : hasGlow ? 1.25f : 1f))
            g.DrawPath(pen, outline);

        if (IsCurrent)
        {
            var bar = new RectangleF((w - 28) / 2, card.Bottom - 4.5f, 28, 3f);
            DockTheme.Fill(g, new RectangleF(bar.X - 2, bar.Y - 1, bar.Width + 4, bar.Height + 2), 2.5f, Color.FromArgb(46, Accent));
            DockTheme.Fill(g, bar, 1.5f, Accent);
        }
        g.Restore(original);

        bool showCaption = hasGlow && Caption.Length > 0;
        bool compact = w < 133, tight = w < 114;
        int iconSize = Px(tight ? 20 : compact ? 23 : 26);
        var nameFont = compact ? _compactFont : _nameFont;
        int gap = Px(tight ? 5 : compact ? 7 : 9);
        int pad = Px(tight ? 8 : 10);
        int nameWidth = Measure(g, Text, nameFont);
        int dotWidth = Activity is ActivityState.Working or ActivityState.Waiting ? Px(13) : 0;
        int reserved = showCaption ? Measure(g, Activity == ActivityState.Working ? "工作中 999m00s" : Caption, _stateFont) + dotWidth : 0;
        int column = Math.Max(1, Width - pad * 2 - iconSize - gap);
        int textWidth = Math.Min(column, Math.Max(nameWidth, reserved));
        int start = Math.Max(pad, (Width - iconSize - gap - textWidth) / 2);
        int textLeft = start + iconSize + gap;
        int center = (int)Math.Round((card.Top + card.Bottom - (IsCurrent ? 2f : 0f)) * s / 2f);
        var icon = new Rectangle(start, center - iconSize / 2, iconSize, iconSize);
        if (ProductIcon != null)
        {
            // 深色主题下，深色字标（ChatGPT、DeepSeek 等）会糊在深色卡片里，铺一块浅色底板保证可读。
            if (DockTheme.Dark && IconIsDark && Activity != ActivityState.Offline)
            {
                DockTheme.Fill(g, new RectangleF(icon.X - 2.5f, icon.Y - 2.5f, icon.Width + 5, icon.Height + 5),
                    iconSize * 0.32f, DockTheme.IconPlate);
            }
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (Activity == ActivityState.Offline)
            {
                using var iconOpacity = new ImageAttributes();
                iconOpacity.SetColorMatrix(new ColorMatrix { Matrix33 = 0.48f });
                g.DrawImage(ProductIcon, icon, 0, 0, ProductIcon.Width, ProductIcon.Height, GraphicsUnit.Pixel, iconOpacity);
            }
            else g.DrawImage(ProductIcon, icon);
        }

        var name = new Rectangle(textLeft, center - Px(showCaption ? 15 : 8), textWidth, Px(17));
        TextRenderer.DrawText(g, Text, nameFont, name,
            Activity == ActivityState.Offline ? DockTheme.OfflineInk : DockTheme.Ink, TextFlags);

        if (showCaption)
        {
            int captionLeft = textLeft + dotWidth;
            TextRenderer.DrawText(g, Caption, _stateFont,
                new Rectangle(captionLeft, center + Px(2), Math.Max(1, Width - captionLeft - Px(6)), Px(14)),
                ink, TextFlags);
        }
        if (dotWidth > 0)
        {
            float x = textLeft + Px(4), y = center + Px(9);
            Dot(g, x, y, (4.4f + pulse * 2.5f) * s, Color.FromArgb((int)(24 + pulse * 35), glow));
            Dot(g, x, y, (2.2f + pulse * 0.55f) * s, Color.FromArgb((int)(181 + pulse * 74), glow));
        }
        else if (Activity == ActivityState.CompletedUnread)
        {
            float x = icon.Right - s, y = icon.Top + s;
            Dot(g, x, y, 4.9f * s, fill);
            Dot(g, x, y, 3.45f * s, glow);
        }
    }

    private static int Measure(Graphics g, string text, Font font) =>
        TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, int.MaxValue), TextFlags).Width;

    private static void Dot(Graphics g, float x, float y, float radius, Color color)
    {
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, x - radius, y - radius, radius * 2, radius * 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ProductIcon?.Dispose();
            _nameFont.Dispose();
            _compactFont.Dispose();
            _stateFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
