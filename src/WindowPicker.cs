namespace AISwitcher;

internal sealed class WindowPicker : Form
{
    private readonly ListView _list;
    private readonly Button _bind;
    private readonly Font _bodyFont = new(DockTheme.FontName, 10f);
    public WindowInfo? Selection { get; private set; }

    public WindowPicker(string? appName, MonitorInfo monitor)
    {
        Text = appName == null ? "从已打开窗口添加" : "绑定 " + appName + " 窗口";
        Font = _bodyFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(800, 470);
        MinimumSize = new Size(620, 360);
        StartPosition = FormStartPosition.Manual;
        Location = new Point(monitor.WorkArea.Left + Math.Max(0, (monitor.WorkArea.Width - Width) / 2), monitor.WorkArea.Top + Math.Max(0, (monitor.WorkArea.Height - Height) * 2 / 3));
        MinimizeBox = false;
        ShowInTaskbar = false;
        var hint = new Label { Text = "选中这个按钮要切换到的窗口。软件开了多个窗口时，也可以在这里更换。", Dock = DockStyle.Top, Height = 58, Padding = new Padding(18, 18, 18, 0) };
        _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None };
        _list.Columns.Add("软件", 170); _list.Columns.Add("窗口", 555);
        _list.SelectedIndexChanged += (_, _) => _bind!.Enabled = _list.SelectedItems.Count > 0;
        _list.DoubleClick += (_, _) => Bind();
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 62, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12) };
        _bind = new Button { Text = appName == null ? "添加窗口" : "绑定窗口", Width = 110, Height = 34, Enabled = false, FlatStyle = FlatStyle.Flat };
        _bind.FlatAppearance.BorderSize = 0;
        _bind.Click += (_, _) => Bind();
        var cancel = new Button { Text = "取消", Width = 85, Height = 34, DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat };
        var refresh = new Button { Text = "刷新列表", Width = 100, Height = 34, FlatStyle = FlatStyle.Flat };
        refresh.Click += (_, _) => LoadWindows();
        bottom.Controls.Add(_bind); bottom.Controls.Add(cancel); bottom.Controls.Add(refresh);
        Controls.Add(_list); Controls.Add(hint); Controls.Add(bottom);
        AcceptButton = _bind; CancelButton = cancel;
        LoadWindows();
        DockTheme.Track(this, () =>
        {
            BackColor = DockTheme.Fog;
            ForeColor = DockTheme.Ink;
            bottom.BackColor = DockTheme.Panel;
            DockTheme.StyleDialog(this);
            _bind.BackColor = DockTheme.PrimaryButton;
            _bind.ForeColor = Color.White;
            _bind.FlatAppearance.MouseOverBackColor = DockTheme.PrimaryButton;
            _bind.FlatAppearance.MouseDownBackColor = DockTheme.PrimaryButton;
            DockTheme.ApplyNative(this);
        });
    }
    private void LoadWindows()
    {
        _list.Items.Clear(); _bind.Enabled = false;
        foreach (var window in WindowCatalog.Enumerate().OrderBy(w => w.ProcessName).ThenBy(w => w.Title))
        {
            var item = new ListViewItem(window.ProcessName) { Tag = window };
            item.SubItems.Add(window.Title);
            _list.Items.Add(item);
        }
    }
    private void Bind()
    {
        if (_list.SelectedItems.Count == 0) return;
        Selection = (WindowInfo)_list.SelectedItems[0].Tag!;
        if (!Selection.StillExists) { LoadWindows(); return; }
        DialogResult = DialogResult.OK;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _bodyFont.Dispose();
    }
}
