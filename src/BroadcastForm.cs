namespace AISwitcher;

internal sealed class BroadcastForm : Form
{
    private readonly TextBox _prompt = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = Fill, AcceptsReturn = true };
    private readonly CheckBox _autoSend = new() { Text = "粘贴后自动发送（Enter）", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly List<(string Id, CheckBox Check)> _chips = new();
    private readonly Button _send = new() { Text = "执行  Ctrl+Enter", AutoSize = true };
    private readonly Font _bodyFont = new(DockTheme.FontName, 9f), _headingFont = new(DockTheme.FontName, 12f, FontStyle.Bold);
    private const System.Windows.Forms.DockStyle Fill = System.Windows.Forms.DockStyle.Fill;

    public string Prompt => _prompt.Text;
    public bool AutoSend => _autoSend.Checked;
    public List<string> SelectedSlots => _chips.Where(chip => chip.Check.Checked).Select(chip => chip.Id).ToList();

    public BroadcastForm(IReadOnlyList<(AppProfile App, bool Open)> apps, IReadOnlyList<string>? saved,
        bool autoSend, Point anchor, Rectangle workArea)
    {
        Text = "一键群问";
        Font = _bodyFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = DockTheme.Fog;
        ForeColor = DockTheme.Ink;
        ClientSize = new Size(535, 316);
        Location = new Point(Math.Max(workArea.Left, anchor.X - Width), Math.Max(workArea.Top, anchor.Y - Height));
        _autoSend.Checked = autoSend;
        var selected = ContextDelivery.SelectedSlots(saved, apps.Select(item => (item.App.Id, item.Open)));
        var grid = new TableLayoutPanel { Dock = Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(18, 12, 18, 12) };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 73));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));

        var header = new TableLayoutPanel { Dock = Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 35));
        header.Controls.Add(new Label { Text = Text, Font = _headingFont, AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        var close = new Button { Text = "×", FlatStyle = FlatStyle.Flat, Dock = Fill, AccessibleName = "关闭", DialogResult = DialogResult.Cancel };
        close.FlatAppearance.BorderSize = 0;
        header.Controls.Add(close, 1, 0);
        grid.Controls.Add(header, 0, 0);

        _prompt.AccessibleName = "群问内容";
        _prompt.PlaceholderText = "输入要投喂给所选 AI 的内容";
        _prompt.BorderStyle = BorderStyle.FixedSingle;
        _prompt.TextChanged += (_, _) => UpdateSend();
        grid.Controls.Add(_prompt, 0, 1);
        var chips = new FlowLayoutPanel { Dock = Fill, WrapContents = true, AutoScroll = true, Padding = new Padding(0, 4, 0, 1) };
        foreach (var (app, open) in apps)
        {
            var elements = new System.Globalization.StringInfo(app.Name);
            string label = elements.LengthInTextElements > 13 ? elements.SubstringByTextElements(0, 12) + "…" : app.Name;
            var chip = new CheckBox
            {
                Text = label.Replace("&", "&&"), AccessibleName = app.Name, AccessibleDescription = open ? "已打开" : "选择后将启动",
                Checked = selected.Contains(app.Id), Appearance = Appearance.Button, AutoSize = true, Height = 26,
                FlatStyle = FlatStyle.Flat, Margin = new Padding(2, 2, 5, 2), TextAlign = ContentAlignment.MiddleCenter
            };
            chip.CheckedChanged += (_, _) => UpdateSend();
            _chips.Add((app.Id, chip));
            chips.Controls.Add(chip);
        }
        grid.Controls.Add(chips, 0, 2);
        grid.Controls.Add(_autoSend, 0, 3);
        var actions = new FlowLayoutPanel { Dock = Fill, FlowDirection = FlowDirection.RightToLeft };
        _send.FlatStyle = FlatStyle.Flat;
        _send.FlatAppearance.BorderSize = 0;
        _send.Padding = new Padding(9, 0, 9, 0);
        _send.Click += (_, _) => DialogResult = DialogResult.OK;
        actions.Controls.Add(_send);
        grid.Controls.Add(actions, 0, 4);
        Controls.Add(grid);
        CancelButton = close;
        UpdateSend();
        DockTheme.Track(this, ApplyTheme);

        Load += (_, _) =>
        {
            int gap = (int)Math.Round(8 * DeviceDpi / 96f);
            int bottom = Math.Min(anchor.Y, workArea.Bottom) - gap;
            int width = Math.Min(Width, workArea.Width);
            int height = Math.Min(Height, Math.Max(1, bottom - workArea.Top));
            Bounds = new Rectangle(Math.Clamp(anchor.X - width, workArea.Left, workArea.Right - width),
                bottom - height, width, height);
        };
        Shown += (_, _) => _prompt.Focus();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // Give DWM a thin non-client border for the framed shadow and rounded corners.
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
        BackColor = DockTheme.Fog;
        ForeColor = DockTheme.Ink;
        DockTheme.StyleDialog(this);
        _send.BackColor = DockTheme.PrimaryButton;
        _send.ForeColor = Color.White;
        _send.FlatAppearance.MouseOverBackColor = DockTheme.PrimaryButton;
        _send.FlatAppearance.MouseDownBackColor = DockTheme.PrimaryButton;
        DockTheme.ApplyNative(this);
        if (IsHandleCreated) Native.ApplyRoundedFrame(Handle, DockTheme.Border);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { _bodyFont.Dispose(); _headingFont.Dispose(); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Enter))
        {
            if (_send.Enabled) DialogResult = DialogResult.OK;
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void UpdateSend() => _send.Enabled = !string.IsNullOrWhiteSpace(_prompt.Text) && _chips.Any(chip => chip.Check.Checked);
}
