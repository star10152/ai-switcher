using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace AISwitcher;

internal sealed class SpotlightForm : Form
{
    private const int Header = 60, RowHeight = 48, Footer = 32, VisibleLimit = 8;
    private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix
        | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

    private readonly Func<string, bool, IReadOnlyList<AppEntry>> _search;
    private readonly Action<AppEntry, bool> _open;
    private readonly Action<string, Exception> _log;
    private readonly Action<string>? _copied;
    private readonly Action<SpotlightCommand> _openCommand;
    private readonly Func<string, SpotlightCommand?> _findCommand;
    private readonly TextBox _input = new() { AccessibleName = "Spotlight 搜索", BorderStyle = BorderStyle.None };
    private readonly System.Windows.Forms.Timer _resize = new() { Interval = 15 };
    private readonly Dictionary<AppEntry, Bitmap?> _icons = [];
    private Font? _inputFont, _itemFont, _captionFont, _resultFont;
    private IReadOnlyList<AppEntry> _results = [];
    private string? _calculation;
    private SpotlightCommand? _command;
    private Rectangle _work;
    private int _dpi, _selected, _offset, _rowLimit, _animationStart, _targetHeight, _iconVersion;
    private long _animationTime;
    private bool _recent, _loadingIcons, _showKeyHint;

    public SpotlightForm(Func<string, bool, IReadOnlyList<AppEntry>> search, Action<AppEntry, bool> open,
        Action<string, Exception> log, Action<string>? copied = null, Action<SpotlightCommand>? openCommand = null,
        Func<string, SpotlightCommand?>? findCommand = null)
    {
        _search = search;
        _open = open;
        _log = log;
        _copied = copied;
        _openCommand = openCommand ?? SpotlightCommands.Open;
        _findCommand = findCommand ?? (query => SpotlightCommands.Parse(query));
        Text = "AI 切换台 · Spotlight";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Controls.Add(_input);
        _input.HandleCreated += (_, _) => Native.SendMessageText(_input.Handle, 0x1501, (IntPtr)1,
            "搜索应用、窗口、工作目录或输入命令…");
        _input.TextChanged += (_, _) => { _recent = false; UpdateResults(); };
        DockTheme.Track(this, ApplyTheme);
        _resize.Tick += (_, _) =>
        {
            double progress = Math.Min(1, (Environment.TickCount64 - _animationTime) / 115.0);
            ClientSize = new Size(ClientSize.Width, _targetHeight + (int)Math.Round((_animationStart - _targetHeight)
                * Math.Pow(1 - progress, 3)));
            if (progress >= 1) _resize.Stop();
        };
    }

    public void ShowSearch(bool shortcutEnabled = true)
    {
        Point pointer = Cursor.Position;
        var monitor = Native.Monitors().FirstOrDefault(item => item.Bounds.Contains(pointer));
        _work = monitor?.WorkArea ?? Screen.FromPoint(pointer).WorkingArea;
        int dpi = (int)(monitor?.Dpi ?? (uint)DeviceDpi);
        _showKeyHint = shortcutEnabled;
        _recent = false;
        ClearIcons();
        UpdateResults();
        if (!IsHandleCreated) Location = _work.Location;
        _ = Handle;
        LayoutForMonitor(dpi);
        Show();
        Activate();
        if (!Native.SetForegroundWindow(Handle)) Native.BringWindowToTop(Handle);
        _input.Focus();
        _input.SelectAll();
        LoadVisibleIcons();
    }

    public void RefreshCatalog()
    {
        ClearIcons();
        if (Visible) UpdateResults();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) cp.Style |= Native.WS_BORDER;
            else cp.ClassStyle |= Native.CS_DROPSHADOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.ApplyRoundedFrame(Handle, DockTheme.Border);
    }

    private void ApplyTheme()
    {
        BackColor = _input.BackColor = DockTheme.Panel;
        _input.ForeColor = DockTheme.Ink;
        DockTheme.ApplyNative(this);
        if (IsHandleCreated) Native.ApplyRoundedFrame(Handle, DockTheme.Border);
        Invalidate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Hide();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) _resize.Stop();
    }

    private int Px(float value) => (int)Math.Round(value * _dpi / 96f);
    private int SpecialRows => _command != null || _calculation != null ? 1 : 0;
    private int ResultCount => _results.Count + SpecialRows;
    private int ShownRows => Math.Min(_rowLimit, ResultCount);
    private AppEntry? AppAt(int index) => index < SpecialRows ? null : _results[index - SpecialRows];
    private int RowsTop => Px(Header) + 1;
    private int DesiredHeight => ShownRows == 0 ? Px(Header) : RowsTop + ShownRows * Px(RowHeight) + Px(Footer);

    private void LayoutForMonitor(int dpi)
    {
        if (_dpi != dpi)
        {
            _dpi = dpi;
            var oldInput = _inputFont;
            _input.Font = _inputFont = new Font("Microsoft YaHei UI", Px(14.5f * 96 / 72), FontStyle.Regular, GraphicsUnit.Pixel);
            oldInput?.Dispose();
            _itemFont?.Dispose();
            _captionFont?.Dispose();
            _resultFont?.Dispose();
            _itemFont = new Font("Microsoft YaHei UI", Px(14), FontStyle.Bold, GraphicsUnit.Pixel);
            _captionFont = new Font("Microsoft YaHei UI", Px(11), FontStyle.Regular, GraphicsUnit.Pixel);
            _resultFont = new Font("Microsoft YaHei UI", Px(20), FontStyle.Bold, GraphicsUnit.Pixel);
            ClearIcons();
        }
        int y = _work.Top + Math.Max(0, Math.Min((int)Math.Round(_work.Height * .24), _work.Height - Px(Header + Footer + RowHeight) - Px(4)));
        int width = Math.Max(1, Math.Min(Px(640), _work.Width - Px(12)));
        _rowLimit = Math.Clamp((_work.Bottom - y - RowsTop - Px(Footer) - Px(4)) / Px(RowHeight), 0, VisibleLimit);
        Location = new Point(_work.Left + (_work.Width - width) / 2, y);
        ClientSize = new Size(width, DesiredHeight);
        _input.SetBounds(Px(56), (Px(Header) - _input.PreferredHeight) / 2,
            Math.Max(1, ClientSize.Width - Px(154)), _input.PreferredHeight);
    }

    private void UpdateResults()
    {
        _results = _search(_input.Text, _recent);
        _command = _findCommand(_input.Text);
        _calculation = _command == null && SpotlightCalculator.TryEvaluate(_input.Text, out string result) ? result : null;
        _selected = _offset = 0;
        if (Visible)
        {
            if (ClientSize.Height != DesiredHeight)
            {
                _animationStart = ClientSize.Height;
                _targetHeight = DesiredHeight;
                _animationTime = Environment.TickCount64;
                _resize.Start();
            }
            else _resize.Stop();
            LoadVisibleIcons();
        }
        Invalidate();
    }

    private async void LoadVisibleIcons()
    {
        if (_loadingIcons || IsDisposed || !Visible) return;
        _loadingIcons = true;
        try
        {
            while (Visible && !IsDisposed)
            {
                int version = _iconVersion;
                int size = Px(48);
                var pending = Enumerable.Range(_offset, ShownRows).Select(AppAt).OfType<AppEntry>()
                    .Where(app => app.Source != AppSource.Project && !_icons.ContainsKey(app)).Distinct().ToArray();
                if (pending.Length == 0) break;
                var loaded = await SpotlightShell.RunAsync(() => pending.Select(app =>
                {
                    try { return SpotlightShell.LoadIcon(app, size); }
                    catch (Exception ex) when (ex is ArgumentException or ExternalException or IOException or UnauthorizedAccessException)
                    {
                        _log("提取应用图标失败：" + app.Name, ex);
                        return null;
                    }
                }).ToArray());
                if (IsDisposed) break;
                if (version != _iconVersion) continue;
                for (int i = 0; i < loaded.Length; i++)
                {
                    Bitmap? bitmap = null;
                    if (loaded[i] is { } png)
                    {
                        using var stream = new MemoryStream(png);
                        using var image = Image.FromStream(stream);
                        bitmap = new Bitmap(image);
                    }
                    _icons.Add(pending[i], bitmap);
                }
                Invalidate();
            }
        }
        finally { _loadingIcons = false; }
    }

    private void ClearIcons()
    {
        _iconVersion++;
        foreach (var icon in _icons.Values) icon?.Dispose();
        _icons.Clear();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                Hide();
                return true;
            case Keys.Down:
                if (!_recent && string.IsNullOrWhiteSpace(_input.Text))
                {
                    _recent = true;
                    UpdateResults();
                    return true;
                }
                MoveSelection(1);
                return true;
            case Keys.Up:
            case Keys.Shift | Keys.Tab:
                MoveSelection(-1);
                return true;
            case Keys.Tab:
                MoveSelection(1);
                return true;
            case Keys.Enter:
            case Keys.Control | Keys.Enter:
                OpenSelection(keyData != Keys.Enter);
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void MoveSelection(int delta)
    {
        if (ShownRows == 0) return;
        _selected = (_selected + delta + ResultCount) % ResultCount;
        _offset = Math.Clamp(_offset, Math.Max(0, _selected - ShownRows + 1), _selected);
        LoadVisibleIcons();
        Invalidate();
    }

    private void OpenSelection(bool location)
    {
        if (ShownRows == 0) return;
        var app = AppAt(_selected);
        if (location && (app == null || app.TargetPath.Length == 0)) return;
        if (app != null)
        {
            Hide();
            _open(app, location);
            return;
        }
        if (_command is { Action: not SpotlightAction.Ip } command)
        {
            Hide();
            _openCommand(command);
            return;
        }
        string? result = _command?.Value ?? _calculation;
        if (string.IsNullOrEmpty(result)) return;
        try { Clipboard.SetDataObject(result, true, 5, 30); }
        catch (ExternalException ex) { _log("无法复制 Spotlight 结果", ex); return; }
        Hide();
        _copied?.Invoke(result);
    }

    private int HitRow(Point point) => point.X >= Px(8) && point.X < ClientSize.Width - Px(8)
        && point.Y >= RowsTop && point.Y < RowsTop + ShownRows * Px(RowHeight)
        ? _offset + (point.Y - RowsTop) / Px(RowHeight) : -1;

    private Rectangle HeaderEnd => new(ClientSize.Width - Px(94), 0, Px(78), Px(Header));
    private bool ShowClear => ShownRows == 0 && _input.TextLength > 0;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int row = HitRow(e.Location);
        Cursor = row >= 0 || ShowClear && HeaderEnd.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
        if (row < 0 || row == _selected) return;
        _selected = row;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        int row = HitRow(e.Location);
        if (row >= 0)
        {
            _selected = row;
            OpenSelection(false);
        }
        else if (ShowClear && HeaderEnd.Contains(e.Location))
        {
            _input.Clear();
            _input.Focus();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (ResultCount <= ShownRows || ShownRows == 0 || e.Delta == 0) return;
        _offset = Math.Clamp(_offset - Math.Sign(e.Delta) * Math.Max(1, Math.Abs(e.Delta) / 120), 0, ResultCount - ShownRows);
        _selected = Math.Clamp(_selected, _offset, _offset + ShownRows - 1);
        LoadVisibleIcons();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_itemFont == null || _captionFont == null) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using (var pen = new Pen(DockTheme.Muted, Px(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawEllipse(pen, new Rectangle(Px(23), Px(20), Px(15), Px(15)));
            g.DrawLine(pen, Px(36), Px(33), Px(43), Px(40));
        }
        if (ShownRows == 0)
        {
            if (ShowClear || _showKeyHint)
                TextRenderer.DrawText(g, ShowClear ? "×" : "Win + Space", _captionFont, HeaderEnd, DockTheme.Muted,
                    TextFlags | TextFormatFlags.HorizontalCenter);
            return;
        }

        var selected = AppAt(_selected);
        DrawIcon(g, selected, ClientSize.Width - Px(51), Px(14), Px(32));
        using var line = new SolidBrush(DockTheme.Divider);
        g.FillRectangle(line, 0, RowsTop - 1, ClientSize.Width, 1);
        for (int i = 0; i < ShownRows; i++)
        {
            int y = RowsTop + i * Px(RowHeight);
            if (y >= ClientSize.Height) break;
            DrawRow(g, i + _offset, y);
        }
        int footerTop = RowsTop + ShownRows * Px(RowHeight);
        if (footerTop >= ClientSize.Height) return;
        g.FillRectangle(line, Px(18), footerTop, Math.Max(0, ClientSize.Width - Px(36)), 1);
        string hint = selected switch
        {
            null when _command is { IsWeb: true } or { CanCopyIp: true } => _command.Label + "   ·   Esc 关闭",
            null when _command is { Action: not SpotlightAction.Ip } => "↵ 执行   ·   Esc 关闭",
            null => "Esc 关闭",
            { Source: AppSource.Project } => "↵ 打开文件夹 · Ctrl+↵ 终端打开 · Esc 关闭",
            { Window: not null } => "↵ 切换窗口   ·   Esc 关闭",
            { TargetPath.Length: > 0 } => "↵ 打开   ·   Ctrl+↵ 打开位置   ·   Esc 关闭",
            _ => "↵ 打开   ·   Esc 关闭"
        };
        TextRenderer.DrawText(g, hint, _captionFont,
            new Rectangle(Px(19), footerTop, Math.Max(1, ClientSize.Width - Px(38)), Px(Footer)), DockTheme.Muted, TextFlags);
    }

    private void DrawRow(Graphics g, int index, int y)
    {
        int width = ClientSize.Width;
        int height = Px(RowHeight);
        if (_selected == index && width > Px(16))
            DockTheme.Fill(g, new RectangleF(Px(8), y + Px(3), width - Px(16), height - Px(6)), Px(9), DockTheme.Selection);
        var app = AppAt(index);
        DrawIcon(g, app, Px(21), y + (height - Px(28)) / 2, Px(28));
        int right = width - Px(26);
        if (app == null)
        {
            string label = _command?.Label ?? "↵ 复制结果";
            TextRenderer.DrawText(g, label, _captionFont!, new Rectangle(right - Px(105), y, Px(105), height),
                _command is { IsWeb: false, CanCopyIp: false } ? DockTheme.Muted : DockTheme.Blue,
                TextFlags | TextFormatFlags.Right);
            TextRenderer.DrawText(g, _command?.Title ?? "= " + _calculation, _command == null ? _resultFont! : _itemFont!,
                new Rectangle(Px(63), y, Math.Max(1, right - Px(176)), height),
                DockTheme.Ink, TextFlags);
            return;
        }
        if (_selected == index)
            TextRenderer.DrawText(g, "↵", _itemFont!, new Rectangle(right - Px(15), y, Px(15), height), DockTheme.Muted, TextFlags);
        bool badge = app.Window != null || app.Source == AppSource.Project;
        int labelRight = right - Px(27);
        int labelWidth = badge ? Math.Clamp(TextRenderer.MeasureText(g, app.Label, _captionFont!,
            new Size(int.MaxValue, int.MaxValue), TextFlags).Width + Px(14), Px(70), Px(165)) : Px(64);
        int labelLeft = labelRight - labelWidth;
        if (badge) DockTheme.Fill(g, new RectangleF(labelLeft, y + (height - Px(20)) / 2, labelWidth, Px(20)), Px(6), DockTheme.IconTile);
        var labelBounds = new Rectangle(labelLeft + (badge ? Px(5) : 0), y, labelWidth - (badge ? Px(10) : 0), height);
        TextRenderer.DrawText(g, app.Label, _captionFont!, labelBounds, badge ? DockTheme.Blue : DockTheme.Muted,
            TextFlags | (badge ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Right));
        TextRenderer.DrawText(g, app.Name, _itemFont!, new Rectangle(Px(63), y, Math.Max(1, labelLeft - Px(73)), height), DockTheme.Ink, TextFlags);
    }

    private void DrawIcon(Graphics g, AppEntry? app, int x, int y, int size)
    {
        if (app == null && _command != null)
        {
            SpotlightIcons.Draw(g, x, y, size, _command.IsWeb ? SpotlightGlyph.Globe : SpotlightGlyph.System);
            return;
        }
        if (app == null)
        {
            DrawCalculator(g, x, y, size);
            return;
        }
        if (app.Source == AppSource.Project)
        {
            SpotlightIcons.Draw(g, x, y, size, SpotlightGlyph.Folder);
            return;
        }
        var bitmap = _icons.GetValueOrDefault(app);
        if (bitmap != null)
        {
            float scale = (float)size / Math.Max(bitmap.Width, bitmap.Height);
            float width = bitmap.Width * scale, height = bitmap.Height * scale;
            g.DrawImage(bitmap, x + (size - width) / 2, y + (size - height) / 2, width, height);
            return;
        }
        DockTheme.Fill(g, new RectangleF(x + Px(2), y + Px(2), size - Px(4), size - Px(4)), Px(6), DockTheme.IconTile);
        TextRenderer.DrawText(g, StringInfoFirst(app.Name), _captionFont!,
            new Rectangle(x, y, size, size), DockTheme.Muted, TextFlags | TextFormatFlags.HorizontalCenter);
    }

    private static void DrawCalculator(Graphics g, int x, int y, int size)
    {
        float unit = size / 28f;
        var transform = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(unit, unit);
        DockTheme.Fill(g, new RectangleF(0, 0, 28, 28), 8, DockTheme.Tone(0xd5e6ff, 0x354f74));
        using var outline = DockTheme.Rounded(new RectangleF(7, 4.5f, 14, 19), 3);
        using var pen = new Pen(DockTheme.Blue, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawPath(pen, outline);
        g.DrawLine(pen, 10, 10, 18, 10);
        using var brush = new SolidBrush(DockTheme.Blue);
        for (int row = 0; row < 2; row++)
            for (int column = 0; column < 3; column++) g.FillEllipse(brush, 9.5f + column * 3.5f, 13 + row * 4, 2, 2);
        g.Restore(transform);
    }

    private static string StringInfoFirst(string name) => System.Globalization.StringInfo.GetNextTextElement(name).ToUpperInvariant();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _resize.Dispose();
            ClearIcons();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            _inputFont?.Dispose();
            _itemFont?.Dispose();
            _captionFont?.Dispose();
            _resultFont?.Dispose();
        }
    }
}
