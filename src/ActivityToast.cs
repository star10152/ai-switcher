using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace AISwitcher;

internal sealed class ActivityToast : Form
{
    private const int RestMs = 3000, FadeMs = 180;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private Notice? _current, _pending;
    private Bitmap? _frame;
    private long _lastTick;
    private double _remaining, _alpha;
    private bool _fadeOut, _hovered;

    private sealed record Notice(string Title, ActivityState State, MonitorInfo Monitor, Bitmap? Icon, Action Open);

    public ActivityToast()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Cursor = Cursors.Hand;
        _timer.Tick += (_, _) => Tick();
        DockTheme.Track(this, () => { if (_current != null) RenderCurrent(); });
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public static bool ShouldShow(bool enabled, bool foreground, ActivityState previous, ActivityState current) =>
        enabled && !foreground && previous != current && current is ActivityState.Waiting or ActivityState.Failed or ActivityState.CompletedUnread;

    public static MonitorInfo SelectMonitor(IReadOnlyList<MonitorInfo> monitors, MonitorInfo dock) =>
        monitors.Where(item => item.Device != dock.Device)
            .OrderByDescending(item => item.Bounds.Width >= item.Bounds.Height)
            .ThenBy(item => item.Bounds.Left).ThenByDescending(item => item.Primary).FirstOrDefault() ?? dock;

    private static int Px(float value, uint dpi) => (int)Math.Round(value * dpi / 96f);
    private static int Shadow(uint dpi) => Px(12, dpi);

    internal static Rectangle CardBounds(MonitorInfo monitor)
    {
        var work = monitor.WorkArea;
        int margin = Px(16, monitor.Dpi);
        int width = Math.Min(Px(304, monitor.Dpi), work.Width - margin * 2);
        int height = Px(68, monitor.Dpi);
        return new Rectangle(work.Right - margin - width, work.Bottom - margin - height, width, height);
    }

    public void Present(string appName, ActivityState state, MonitorInfo monitor, Bitmap? icon, Action open)
    {
        string status = state switch
        {
            ActivityState.Waiting => "待确认",
            ActivityState.Failed => "任务失败",
            _ => "已完成"
        };
        _pending?.Icon?.Dispose();
        _pending = new Notice(appName + " " + status, state, monitor, icon == null ? null : (Bitmap)icon.Clone(), open);
        if (_current == null) ShowPending();
        else _fadeOut = true;
    }

    private void ShowPending()
    {
        _current?.Icon?.Dispose();
        _current = _pending;
        _pending = null;
        _remaining = RestMs;
        _fadeOut = _hovered = false;
        _alpha = 0;
        _lastTick = Environment.TickCount64;
        RenderCurrent();
        if (!Visible) Show();
        _timer.Start();
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        long elapsed = now - _lastTick;
        _lastTick = now;
        if (_fadeOut)
        {
            _alpha = Math.Max(0, _alpha - (double)elapsed / FadeMs);
            if (_alpha == 0)
            {
                if (_pending == null) Dismiss();
                else ShowPending();
                return;
            }
        }
        else if (_alpha < 1) _alpha = Math.Min(1, _alpha + (double)elapsed / FadeMs);
        else
        {
            if (!_hovered && !CardBounds(_current!.Monitor).Contains(Cursor.Position)) _remaining -= elapsed;
            if (_remaining <= 0) _fadeOut = true;
            return;
        }
        UpdateLayer();
    }

    private void RenderCurrent()
    {
        var notice = _current!;
        _frame?.Dispose();
        _frame = RenderCard(notice.Title, notice.State, CardBounds(notice.Monitor).Size, notice.Monitor.Dpi, notice.Icon);
        UpdateLayer();
    }

    private void UpdateLayer()
    {
        var notice = _current!;
        var frame = _frame!;
        var card = CardBounds(notice.Monitor);
        int shadow = Shadow(notice.Monitor.Dpi);
        var location = new Point(card.X - shadow, card.Y - shadow);
        byte alpha = (byte)Math.Round(255 * _alpha * _alpha * (3 - 2 * _alpha));
        Native.UpdateLayeredBitmap(Handle, location, frame.Size, pixels =>
        {
            using var bitmap = new Bitmap(frame.Width, frame.Height, frame.Width * 4, PixelFormat.Format32bppPArgb, pixels);
            using var g = Graphics.FromImage(bitmap);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(frame, 0, 0);
        }, alpha);
    }

    internal static Bitmap RenderCard(string title, ActivityState state, Size size, uint dpi, Image? icon)
    {
        float scale = dpi / 96f;
        int shadow = Shadow(dpi);
        var image = new Bitmap(size.Width + 2 * shadow, size.Height + 2 * shadow, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(image);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.ScaleTransform(scale, scale);
        var body = new RectangleF(shadow / scale, shadow / scale, size.Width / scale, size.Height / scale);
        const int radius = 13;
        for (int spread = 9; spread > 0; spread--)
        {
            var edge = RectangleF.Inflate(body, spread, spread);
            edge.Offset(0, 2);
            DockTheme.Fill(g, edge, radius + spread, Color.FromArgb(12 - spread, DockTheme.Tone(0x243753, 0x070b14)));
        }
        DockTheme.Fill(g, body, radius, DockTheme.Panel);
        using var outline = DockTheme.Rounded(body, radius);
        using var border = new Pen(DockTheme.Border);
        g.DrawPath(border, outline);

        var (glow, _, tint) = DockTheme.ActivityColors(state);
        DockTheme.Fill(g, new RectangleF(body.X + 3, body.Y + 13, 8, 42), 4, Color.FromArgb(36, glow));
        DockTheme.Fill(g, new RectangleF(body.X + 5, body.Y + 17, 4, 34), 2, glow);
        DockTheme.Fill(g, new RectangleF(body.X + 19, body.Y + 14, 40, 40), 10, tint);
        if (icon != null) g.DrawImage(icon, new RectangleF(body.X + 24, body.Y + 19, 30, 30));
        using var titleFont = new Font(DockTheme.FontName, 15, FontStyle.Bold, GraphicsUnit.Pixel);
        using var captionFont = new Font(DockTheme.FontName, 12, FontStyle.Regular, GraphicsUnit.Pixel);
        using var titleBrush = new SolidBrush(DockTheme.Ink);
        using var captionBrush = new SolidBrush(DockTheme.Muted);
        using var format = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
        float textWidth = body.Width - 88;
        g.DrawString(title, titleFont, titleBrush, new RectangleF(body.X + 70, body.Y + 14, textWidth, 23), format);
        g.DrawString("点击立即切换查看", captionFont, captionBrush, new RectangleF(body.X + 70, body.Y + 39, textWidth, 18), format);
        return image;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        if (_pending == null && _fadeOut) { _fadeOut = false; _remaining = 350; }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button is not (MouseButtons.Left or MouseButtons.Right)) return;
        var open = _current?.Open;
        Dismiss();
        if (e.Button == MouseButtons.Left) open?.Invoke();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = new IntPtr(3); return; }
        base.WndProc(ref m);
    }

    public void Dismiss()
    {
        _timer.Stop();
        Hide();
        ReleaseImages();
    }

    private void ReleaseImages()
    {
        _current?.Icon?.Dispose();
        _pending?.Icon?.Dispose();
        _frame?.Dispose();
        _current = _pending = null;
        _frame = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); ReleaseImages(); }
        base.Dispose(disposing);
    }
}
