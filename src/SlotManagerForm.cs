namespace AISwitcher;

internal sealed class SlotManagerForm : Form
{
    private readonly List<AppProfile> _apps;
    private readonly MonitorInfo _monitor;
    private readonly ListBox _list = new() { BorderStyle = BorderStyle.None, Dock = System.Windows.Forms.DockStyle.Fill, IntegralHeight = false };
    private readonly TextBox _name = new(), _process = new(), _path = new(), _appId = new(), _color = new();
    private readonly Button _up, _down, _delete, _add, _pick, _swatch;
    private readonly Font _bodyFont = new(DockTheme.FontName, 9f);
    private readonly Dictionary<string, Bitmap> _icons = new();
    private readonly Dictionary<string, WindowInfo> _windows = new();
    private bool _loading;

    public List<AppProfile> Slots => _apps;
    public IReadOnlyDictionary<string, Bitmap> Icons => _icons;
    public IReadOnlyDictionary<string, WindowInfo> PickedWindows => _windows;
    private AppProfile? Selected => _list.SelectedItem as AppProfile;
    private const System.Windows.Forms.DockStyle Fill = System.Windows.Forms.DockStyle.Fill;

    public SlotManagerForm(IReadOnlyList<AppProfile> apps, MonitorInfo monitor)
    {
        _apps = apps.Select(app => app.Copy()).ToList();
        _monitor = monitor;
        Text = "管理 AI 槽位";
        Font = _bodyFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(730, 375);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(monitor.WorkArea.Left + Math.Max(0, (monitor.WorkArea.Width - Width) / 2),
            monitor.WorkArea.Top + Math.Max(0, (monitor.WorkArea.Height - Height) / 2));
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = DockTheme.Fog;
        ForeColor = DockTheme.Ink;

        var layout = new TableLayoutPanel { Dock = Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(16) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 222));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
        _list.DisplayMember = nameof(AppProfile.Name);
        _list.AccessibleName = "AI 槽位顺序";
        _list.SelectedIndexChanged += (_, _) => LoadSelection();
        layout.Controls.Add(_list, 0, 0);

        var editor = new TableLayoutPanel { Dock = Fill, ColumnCount = 3, RowCount = 5, Padding = new Padding(14, 2, 0, 0) };
        editor.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        editor.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 66));
        _swatch = MakeButton("选色…", PickColor);
        AddField(editor, 0, "显示名称", _name);
        AddField(editor, 1, "进程名", _process);
        AddField(editor, 2, "启动路径", _path, MakeButton("浏览…", Browse));
        AddField(editor, 3, "AUMID", _appId);
        AddField(editor, 4, "主题色", _color, _swatch);
        _color.PlaceholderText = "#3366CC（留空使用默认颜色）";
        foreach (var field in new[] { _name, _process, _path, _appId, _color })
            field.TextChanged += (_, _) => UpdateProfile();
        layout.Controls.Add(editor, 1, 0);

        var ordering = new FlowLayoutPanel { Dock = Fill, WrapContents = false };
        _up = MakeButton("上移", () => MoveSlot(-1));
        _down = MakeButton("下移", () => MoveSlot(1));
        _delete = MakeButton("删除", DeleteSlot);
        ordering.Controls.AddRange([_up, _down, _delete]);
        layout.Controls.Add(ordering, 0, 1);
        var adding = new FlowLayoutPanel { Dock = Fill, WrapContents = false, Padding = new Padding(10, 0, 0, 0) };
        _pick = MakeButton("从已打开窗口添加…", PickWindow);
        _add = MakeButton("新增空白槽位", () => AddSlot(null));
        adding.Controls.AddRange([_pick, _add]);
        layout.Controls.Add(adding, 1, 1);

        var defaults = MakeButton("重置为默认 5 个", ResetSlots);
        defaults.Anchor = AnchorStyles.Left;
        layout.Controls.Add(defaults, 0, 2);
        var actions = new FlowLayoutPanel { Dock = Fill, FlowDirection = FlowDirection.RightToLeft };
        var save = MakeButton("保存", SaveSlots);
        var cancel = MakeButton("取消", () => DialogResult = DialogResult.Cancel);
        actions.Controls.AddRange([save, cancel]);
        layout.Controls.Add(actions, 1, 2);
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
        Reload(0);
        DockTheme.Track(this, () =>
        {
            BackColor = DockTheme.Fog;
            ForeColor = DockTheme.Ink;
            DockTheme.StyleDialog(this);
            save.BackColor = DockTheme.PrimaryButton;
            save.ForeColor = Color.White;
            save.FlatAppearance.MouseOverBackColor = DockTheme.PrimaryButton;
            save.FlatAppearance.MouseDownBackColor = DockTheme.PrimaryButton;
            if (Selected is { } app) _swatch.BackColor = SwatchColor(app);
            DockTheme.ApplyNative(this);
        });
    }

    private static Button MakeButton(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true, Height = 30, FlatStyle = FlatStyle.Flat,
            Margin = new Padding(3, 3, 4, 3), Padding = new Padding(5, 0, 5, 0) };
        button.Click += (_, _) => action();
        return button;
    }

    private static void AddField(TableLayoutPanel editor, int row, string label, TextBox field, Button? button = null)
    {
        editor.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        editor.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        field.AccessibleName = label;
        field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        editor.Controls.Add(field, 1, row);
        if (button == null) editor.SetColumnSpan(field, 2);
        else editor.Controls.Add(button, 2, row);
    }

    private void Reload(int index)
    {
        _loading = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Items.AddRange(_apps.ToArray());
        _list.SelectedIndex = index;
        _list.EndUpdate();
        _loading = false;
        LoadSelection();
    }

    private void LoadSelection()
    {
        if (_loading || Selected is not AppProfile app) return;
        _loading = true;
        _name.Text = app.Name;
        _process.Text = app.ProcessName;
        _path.Text = app.Executable;
        _appId.Text = app.AppUserModelId;
        _color.Text = app.ThemeColor;
        _swatch.BackColor = SwatchColor(app);
        _up.Enabled = _list.SelectedIndex > 0;
        _down.Enabled = _list.SelectedIndex < _apps.Count - 1;
        _delete.Enabled = _apps.Count > 1;
        _add.Enabled = _pick.Enabled = _apps.Count < Settings.MaxSlots;
        _loading = false;
    }

    private void UpdateProfile()
    {
        if (_loading || Selected is not AppProfile app) return;
        if (app.ProcessName != _process.Text || app.Executable != _path.Text || app.AppUserModelId != _appId.Text)
        {
            app.PreferredTitle = "";
            _windows.Remove(app.Id);
        }
        bool rename = app.Name != _name.Text;
        app.Name = _name.Text;
        app.ProcessName = _process.Text;
        app.Executable = _path.Text;
        app.AppUserModelId = _appId.Text;
        app.ThemeColor = _color.Text;
        _swatch.BackColor = SwatchColor(app);
        if (!rename) return;
        _loading = true;
        _list.Items[_list.SelectedIndex] = app;
        _loading = false;
    }

    private void MoveSlot(int distance)
    {
        int from = _list.SelectedIndex, to = from + distance;
        if (from < 0 || to < 0 || to >= _apps.Count) return;
        (_apps[from], _apps[to]) = (_apps[to], _apps[from]);
        Reload(to);
    }

    private void DeleteSlot()
    {
        int index = _list.SelectedIndex;
        if (_apps.Count <= 1 || index < 0) return;
        var app = _apps[index];
        _apps.RemoveAt(index);
        if (_icons.Remove(app.Id, out var image)) image.Dispose();
        _windows.Remove(app.Id);
        Reload(Math.Min(index, _apps.Count - 1));
    }

    private void ResetSlots()
    {
        _apps.Clear();
        _apps.AddRange(Settings.Defaults());
        foreach (var image in _icons.Values) image.Dispose();
        _icons.Clear();
        _windows.Clear();
        Reload(0);
    }

    private void PickWindow()
    {
        using var picker = new WindowPicker(null, _monitor);
        if (picker.ShowDialog(this) == DialogResult.OK && picker.Selection is WindowInfo window) AddSlot(window);
    }

    private void AddSlot(WindowInfo? window)
    {
        if (_apps.Count >= Settings.MaxSlots) return;
        var app = new AppProfile { Id = "slot-" + Guid.NewGuid().ToString("N"), Name = "新 AI" };
        if (window != null)
        {
            app.Name = window.ProcessName;
            app.ProcessName = window.ProcessName;
            app.Executable = window.Path;
            app.AppUserModelId = window.WindowAppId.Length > 0 ? window.WindowAppId : window.AppId;
            app.PreferredTitle = window.Title;
            _windows[app.Id] = window;
            if (ProductIcons.FromWindow(window) is Bitmap icon) _icons[app.Id] = icon;
        }
        _apps.Add(app);
        Reload(_apps.Count - 1);
        _name.Focus();
        _name.SelectAll();
    }

    private void Browse()
    {
        using var dialog = new OpenFileDialog { Filter = "程序或快捷方式|*.exe;*.lnk|所有文件|*.*", DereferenceLinks = false };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _path.Text = dialog.FileName;
        if (_process.TextLength == 0 && Path.GetExtension(dialog.FileName).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            _process.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
    }

    private static Color SwatchColor(AppProfile app)
    {
        var color = DockTheme.Accent(app);
        var panel = DockTheme.Panel;
        return Color.FromArgb((color.R + panel.R * 3) / 4, (color.G + panel.G * 3) / 4, (color.B + panel.B * 3) / 4);
    }

    private void PickColor()
    {
        if (Selected is not AppProfile app) return;
        using var dialog = new ColorDialog { Color = DockTheme.Accent(app), FullOpen = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) _color.Text = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
    }

    private void SaveSlots()
    {
        int invalid = _apps.FindIndex(app => string.IsNullOrWhiteSpace(app.Name) || string.IsNullOrWhiteSpace(app.ProcessName)
            || (!string.IsNullOrWhiteSpace(app.ThemeColor) && !DockTheme.TryColor(app.ThemeColor.Trim(), out _)));
        if (invalid >= 0)
        {
            _list.SelectedIndex = invalid;
            MessageBox.Show(this, "请填写显示名称和进程名。主题色可留空，或使用 #RRGGBB。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        foreach (var app in _apps) app.ThemeColor = app.ThemeColor.Trim();
        DialogResult = DialogResult.OK;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) foreach (var image in _icons.Values) image.Dispose();
        base.Dispose(disposing);
        if (disposing) _bodyFont.Dispose();
    }
}
