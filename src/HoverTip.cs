using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace AISwitcher;

internal sealed class HoverTipController : IDisposable
{
    private readonly Dictionary<Control, string> _texts = new();
    private readonly HashSet<Control> _attached = new();
    private readonly System.Windows.Forms.Timer _delay = new() { Interval = 150 };
    private readonly System.Windows.Forms.Timer _autoHide = new() { Interval = 2200 };
    private readonly HoverTipPopup _popup = new();
    private Control? _pending;
    private Control? _shownFor;
    private string _shownText = "";
    private bool _disposed;

    public HoverTipController()
    {
        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            if (_disposed || _pending == null || _pending.IsDisposed || !_pending.Visible) return;
            if (_texts.TryGetValue(_pending, out var text) && text.Length > 0)
            {
                _autoHide.Stop();
                ShowFor(_pending, text);
            }
        };
        _autoHide.Tick += (_, _) => { _autoHide.Stop(); Hide(); };
    }

    public void Attach(Control control)
    {
        if (!_attached.Add(control)) return;
        control.MouseEnter += OnEnter;
        control.MouseLeave += OnLeave;
        control.MouseDown += OnDown;
        control.Disposed += OnControlDisposed;
    }

    public void SetText(Control control, string text)
    {
        Attach(control);
        if (_texts.TryGetValue(control, out var existing) && existing == text) return;
        _texts[control] = text;
        if (_shownFor == control && _popup.Visible && !control.IsDisposed)
            ShowFor(control, text);
    }

    public void ShowTemporary(Control anchor, string text, int durationMs = 2200)
    {
        if (_disposed || anchor.IsDisposed || !anchor.Visible || text.Length == 0) return;
        _delay.Stop();
        _pending = null;
        ShowFor(anchor, text);
        _autoHide.Interval = Math.Max(400, durationMs);
        _autoHide.Stop();
        _autoHide.Start();
    }

    public void ApplyTheme()
    {
        if (_popup.Visible && _shownFor is { IsDisposed: false } anchor) _popup.ShowFor(anchor, _shownText);
    }

    private void ShowFor(Control control, string text)
    {
        _shownFor = control;
        _shownText = text;
        _popup.ShowFor(control, text);
    }

    public void Hide()
    {
        _delay.Stop();
        _autoHide.Stop();
        _pending = null;
        _shownFor = null;
        if (!_popup.IsDisposed && _popup.Visible) _popup.Hide();
    }

    private void OnEnter(object? sender, EventArgs e)
    {
        if (_disposed || sender is not Control control) return;
        _autoHide.Stop();
        _pending = control;
        if (_popup.Visible)
        {
            if (_texts.TryGetValue(control, out var text) && text.Length > 0)
            {
                ShowFor(control, text);
            }
            return;
        }
        _delay.Stop();
        _delay.Start();
    }

    private void OnLeave(object? sender, EventArgs e)
    {
        if (_disposed || sender is not Control control) return;
        if (_pending == control) { _pending = null; _delay.Stop(); }
        if (_shownFor == control) Hide();
    }

    private void OnDown(object? sender, MouseEventArgs e) => Hide();

    private void OnControlDisposed(object? sender, EventArgs e)
    {
        if (sender is not Control control) return;
        _attached.Remove(control);
        _texts.Remove(control);
        if (_pending == control) _pending = null;
        if (_shownFor == control) Hide();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var control in _attached.ToArray())
        {
            control.MouseEnter -= OnEnter;
            control.MouseLeave -= OnLeave;
            control.MouseDown -= OnDown;
            control.Disposed -= OnControlDisposed;
        }
        _attached.Clear();
        _texts.Clear();
        _delay.Dispose();
        _autoHide.Dispose();
        _popup.Dispose();
    }
}

internal sealed class HoverTipPopup : Form
{
    private readonly Font _titleFont = new(DockTheme.FontName, 8.75f, FontStyle.Bold);
    private readonly Font _subFont = new(DockTheme.FontName, 7.75f);

    public HoverTipPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
            return cp;
        }
    }

    public void ShowFor(Control anchor, string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) { Hide(); return; }

        int dpi = anchor.DeviceDpi;
        float scale = dpi / 96f;
        int Px(float value) => (int)Math.Round(value * scale);
        int shadowSide = Px(10), shadowBottom = Px(12), arrowHeight = Px(6);
        int padX = Px(11), padY = Px(7), lineGap = Px(3);
        var anchorBounds = anchor.RectangleToScreen(anchor.ClientRectangle);
        var work = Screen.FromControl(anchor).WorkingArea;
        int maxTextWidth = Math.Max(1, work.Width - 2 * (shadowSide + padX));
        using var format = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
        using var measureBitmap = new Bitmap(1, 1, PixelFormat.Format32bppPArgb);
        measureBitmap.SetResolution(dpi, dpi);
        using var measure = Graphics.FromImage(measureBitmap);
        measure.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        float textWidth = 0, textHeight = 0;
        var lineHeights = new float[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            var font = i == 0 ? _titleFont : _subFont;
            textWidth = Math.Max(textWidth, measure.MeasureString(lines[i], font, maxTextWidth, format).Width);
            lineHeights[i] = (float)Math.Ceiling(font.GetHeight(measure));
            textHeight += lineHeights[i];
        }

        int bodyWidth = Math.Min(maxTextWidth, Math.Max(Px(28), (int)Math.Ceiling(textWidth))) + 2 * padX;
        int bodyHeight = (int)textHeight + 2 * padY + (lines.Length - 1) * lineGap;
        var size = new Size(bodyWidth + 2 * shadowSide, shadowSide + bodyHeight + arrowHeight + shadowBottom);
        int centerX = anchorBounds.Left + anchorBounds.Width / 2;
        int x = Math.Clamp(centerX - size.Width / 2, work.Left, work.Right - size.Width);
        int dockTop = anchor.FindForm()?.Top ?? anchorBounds.Top;
        var location = new Point(x, dockTop - Px(5) - (size.Height - shadowBottom));
        float halfStroke = scale / 2;
        var body = new RectangleF(shadowSide + halfStroke, shadowSide + halfStroke,
            bodyWidth - scale, bodyHeight - scale);
        float radius = 9 * scale, halfArrow = 4 * scale;
        float arrowX = Math.Clamp(centerX - x, body.Left + radius + halfArrow, body.Right - radius - halfArrow);
        float tipY = size.Height - shadowBottom - halfStroke;

        bool updated = Native.UpdateLayeredBitmap(Handle, location, size, pixels =>
        {
            using var bitmap = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, pixels);
            bitmap.SetResolution(dpi, dpi);
            using var g = Graphics.FromImage(bitmap);
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            // Keep the soft shadow around the body, above the toolbar's top line.
            for (int spread = 8; spread > 0; spread--)
            {
                var shadow = RectangleF.Inflate(body, spread * scale, spread * scale);
                shadow.Offset(0, 2 * scale);
                DockTheme.Fill(g, shadow, radius + spread * scale, Color.FromArgb(10 - spread, DockTheme.Tone(0x19273d, 0x070b14)));
            }

            using var bubble = BubblePath(body, radius, arrowX, halfArrow, tipY);
            using var fill = new SolidBrush(Color.FromArgb(246, DockTheme.Panel));
            using var border = new Pen(Color.FromArgb(215, DockTheme.Border), scale) { LineJoin = LineJoin.Round };
            g.FillPath(fill, bubble);
            g.DrawPath(border, bubble);

            using var titleBrush = new SolidBrush(DockTheme.Ink);
            using var subBrush = new SolidBrush(DockTheme.Muted);
            float y = shadowSide + padY;
            for (int i = 0; i < lines.Length; i++)
            {
                var bounds = new RectangleF(shadowSide + padX, y, bodyWidth - 2 * padX, lineHeights[i]);
                g.DrawString(lines[i], i == 0 ? _titleFont : _subFont, i == 0 ? titleBrush : subBrush, bounds, format);
                y += lineHeights[i] + lineGap;
            }
        });

        if (!updated) Hide();
        else if (!Visible) Show();
    }

    private static GraphicsPath BubblePath(RectangleF body, float radius, float arrowX, float halfArrow, float tipY)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(body.Left, body.Top, d, d, 180, 90);
        path.AddArc(body.Right - d, body.Top, d, d, 270, 90);
        path.AddArc(body.Right - d, body.Bottom - d, d, d, 0, 90);
        path.AddLines([
            new PointF(arrowX + halfArrow, body.Bottom),
            new PointF(arrowX, tipY),
            new PointF(arrowX - halfArrow, body.Bottom)
        ]);
        path.AddArc(body.Left, body.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _titleFont.Dispose(); _subFont.Dispose(); }
        base.Dispose(disposing);
    }
}
