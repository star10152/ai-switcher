using Microsoft.Win32;
using System.Diagnostics;

namespace AISwitcher;

internal sealed class DockForm : Form
{
    private readonly SettingsStore _store;
    private Settings _settings;
    private readonly AppBar _appbar;
    private readonly WindowMover _mover = new();
    private ActivityMonitor _activity;
    private readonly DockSurface _surface = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<string, ActivityTracker> _trackers = new();
    private DockButton[] AppButtons => _surface.Cards;
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 40 };
    private readonly Stopwatch _animationClock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _lifetime = new();
    private long _animationTicks;
    private DockHooks? _hooks;
    private readonly HoverTipController _tips = new();
    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 850 }, _positionTimer = new() { Interval = 220 };
    private readonly Dictionary<string, WindowInfo> _bindings = new();
    private readonly Dictionary<int, int> _hotkeys = new();
    private readonly List<string> _hotkeyFailures = new();
    private List<WindowInfo> _windows = new();
    private MonitorInfo? _monitor;
    private WindowInfo? _returnWindow;
    private IntPtr _menuReturnFocus, _observedForeground;
    private string? _currentId, _previousId;
    private WindowInfo? _expandedWindow;
    private SplitMode _splitMode;
    private WindowInfo[] _splitWindows = [];
    private List<(WindowInfo Window, Native.WINDOWPLACEMENT Placement)>? _parked;
    private WindowInfo? _parkedForeground;
    private bool _menuOpen;
    private bool _busy, _dialogOpen, _closing, _hidden, _cleanedUp;
    private string _lastMessage = "就绪";
    private DateTime _messageUntil, _lastState, _themeCheckedAt;
    private int _completedCommands;

    public DockForm(SettingsStore store, string title)
    {
        _store = store;
        _settings = store.Load();
        _store.Save(_settings);
        DockTheme.Apply(DockTheme.Resolve(_settings.Theme));
        Text = title;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Microsoft YaHei UI", 9f);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = DockTheme.Fog;
        Size = new Size(1440, 54);
        _appbar = new AppBar(this);

        Controls.Add(_surface);
        _surface.SetSlots(_settings.Apps, _store.DirectoryPath);
        ConnectSlots();
        foreach (var pair in _surface.ToolButtons)
        {
            DockAction action = pair.Key;
            pair.Value.Click += async (_, _) => await RunAction(action);
        }

        _tray = new NotifyIcon { Text = "AI 切换台 · 右键设置", Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application, Visible = true };
        Icon = _tray.Icon;
        _tray.DoubleClick += async (_, _) => await RunAction(DockAction.Show);
        _tray.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) { PrepareMenu(); SettingsMenu().Show(Cursor.Position); } };
        _activity = new ActivityMonitor(_settings.Apps.Select(app => app.Id));
        _animation.Tick += (_, _) =>
        {
            float phase = (float)((1 - Math.Cos(2 * Math.PI * _animationClock.Elapsed.TotalSeconds / 1.9)) / 2);
            var now = DateTime.UtcNow;
            for (int index = 0; index < AppButtons.Length; index++)
            {
                var button = AppButtons[index];
                if (button.Activity is not (ActivityState.Working or ActivityState.Waiting)) continue;
                button.Pulse = phase;
                button.Caption = _trackers[_settings.Apps[index].Id].Caption(now);
                button.Invalidate();
            }
            _animationTicks++;
        };

        _monitor = SelectMonitor();
        // 首次启动把选中的屏幕写进配置：显示器重排后切换条不会漂到别的屏。
        if (string.IsNullOrEmpty(_settings.MonitorDevice))
        {
            _settings.MonitorDevice = _monitor.Device;
            _store.Save(_settings);
        }
        Location = new Point(_monitor.WorkArea.Left, _monitor.WorkArea.Bottom - BarHeight(_monitor));

        _poll.Tick += (_, _) => RefreshStatus();
        _positionTimer.Tick += (_, _) => { _positionTimer.Stop(); if (!_closing && !_hidden) { PositionBar(); RefreshStatus(); } };
        UpdateTooltips();
        ApplyTheme();
    }

    /// <summary>按当前主题刷新所有自绘控件，并重新套用底板色。</summary>
    private void ApplyTheme(bool? dark = null)
    {
        DockTheme.Apply(dark ?? DockTheme.Resolve(_settings.Theme));
        BackColor = DockTheme.Fog;
        _surface.BackColor = DockTheme.Fog;
        foreach (var card in AppButtons)
        {
            card.BackColor = DockTheme.Fog;
            card.Invalidate();
        }
        foreach (var button in _surface.ToolButtons.Values)
        {
            button.BackColor = DockTheme.Fog;
            button.Invalidate();
        }
        _surface.Invalidate();
        _tips.Hide();
    }

    /// <summary>跟随系统深浅色：定期读一次注册表，变化时立刻换配色。</summary>
    private void SyncTheme()
    {
        if (_closing) return;
        var now = DateTime.UtcNow;
        if ((now - _themeCheckedAt).TotalMilliseconds < 1800) return;
        _themeCheckedAt = now;
        if (DockTheme.Resolve(_settings.Theme) != DockTheme.Dark) ApplyTheme();
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE; return cp; }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        PositionBar();
        _hooks = new DockHooks(this, ScrollSlots, ObserveForeground);
        if (!_hooks.WheelInstalled) _store.Log("未能注册切换条滚轮监听。");
        RegisterHotkeys();
        RefreshStatus();
        _poll.Start();
        if (_hotkeyFailures.Count > 0) ReportError("部分快捷键被占用：" + string.Join("、", _hotkeyFailures) + "。可以在设置中更换组合键。");
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); QueuePosition(); }

    private int Px(float value) => (int)Math.Round(value * DeviceDpi / 96f);
    private int BarHeight(MonitorInfo monitor) =>
        (int)Math.Round(DockSurface.LogicalHeight(monitor.Bounds.Width * 96f / monitor.Dpi, AppButtons.Length) * monitor.Dpi / 96.0);

    private void ConnectSlots()
    {
        for (int i = 0; i < AppButtons.Length; i++)
        {
            int index = i;
            var app = _settings.Apps[index];
            _trackers.TryAdd(app.Id, new ActivityTracker());
            var button = AppButtons[index];
            button.Click += async (_, _) => await RunCommand(index);
            button.MouseUp += (_, e) =>
            {
                if (e.Button != MouseButtons.Right || _busy || _dialogOpen) return;
                PrepareMenu();
                AppMenu(index).Show(button, e.Location);
            };
            button.DragEnter += (_, e) =>
            {
                button.DropTarget = !_busy && !_dialogOpen && (e.AllowedEffect & DragDropEffects.Copy) != 0 && ContextPayload.Accepts(e.Data);
                e.Effect = button.DropTarget ? DragDropEffects.Copy : DragDropEffects.None;
                button.Invalidate();
            };
            button.DragLeave += (_, _) => { button.DropTarget = false; button.Invalidate(); };
            button.DragDrop += async (_, e) =>
            {
                bool accepted = button.DropTarget && !_busy && !_dialogOpen;
                button.DropTarget = false;
                button.Invalidate();
                if (!accepted) return;
                await Execute(async () =>
                {
                    if (ContextPayload.FromDrop(e.Data) is not ContextPayload payload) return;
                    var window = await SwitchApp(app.Id);
                    if (window != null && await ContextDelivery.Paste(window, payload, false, _lifetime.Token))
                        SetMessage($"已向 {app.Name} 粘贴");
                    else if (window != null)
                        ReportError($"{app.Name} 未收到粘贴，请确认输入框焦点。");
                });
            };
        }
    }

    private async void ScrollSlots(int direction)
    {
        if (_closing || _busy || _dialogOpen || _menuOpen || _hidden) return;
        int count = AppButtons.Length, index = _settings.Apps.FindIndex(app => app.Id == _currentId);
        if (index < 0) index = direction > 0 ? count - 1 : 0;
        await RunCommand((index + direction + count) % count);
    }

    private void QueuePosition()
    {
        if (_closing || _positionTimer == null) return;
        _positionTimer.Stop(); _positionTimer.Start();
    }

    private MonitorInfo SelectMonitor(SplitMode mode = SplitMode.None) =>
        SelectMonitor(Native.Monitors(), _settings.MonitorDevice, mode);

    internal static MonitorInfo SelectMonitor(IReadOnlyList<MonitorInfo> monitors, string monitorDevice, SplitMode mode)
    {
        // 竖屏优先，主屏也算：竖屏可能在左边，也可能被设成主屏。
        var dockMonitor = monitors.FirstOrDefault(m => m.Device == monitorDevice)
            ?? monitors.Where(m => m.Bounds.Height > m.Bounds.Width).OrderByDescending(m => m.Bounds.Right).FirstOrDefault()
            ?? monitors.Where(m => !m.Primary).OrderByDescending(m => m.Bounds.Right).FirstOrDefault()
            ?? monitors.First();

        if (mode == SplitMode.LeftRight)
            return monitors.Where(m => m.Device != dockMonitor.Device && m.Bounds.Width >= m.Bounds.Height)
                .OrderBy(m => m.Bounds.Left).ThenByDescending(m => m.Primary).FirstOrDefault() ?? dockMonitor;

        return dockMonitor;
    }

    private void PositionBar()
    {
        _monitor = SelectMonitor();
        _appbar.Register();
        _appbar.Position(_monitor, BarHeight(_monitor));
    }

    private Rectangle WorkArea(SplitMode mode = SplitMode.None) =>
        WorkArea(SelectMonitor(mode), _appbar.Registered ? _appbar.ReservedBounds : null);

    internal static Rectangle WorkArea(MonitorInfo monitor, Rectangle? appBarBounds)
    {
        var area = monitor.WorkArea;
        if (appBarBounds is Rectangle bar && bar.IntersectsWith(monitor.Bounds))
            area = Rectangle.FromLTRB(area.Left, area.Top, area.Right, Math.Min(area.Bottom, bar.Top));
        return area;
    }

    private Rectangle AiArea()
    {
        var work = WorkArea();
        int height = (int)Math.Round(work.Height * _settings.AiHeightPercent / 100.0);
        return new Rectangle(work.Left, work.Bottom - height, work.Width, height);
    }

    private void RegisterHotkeys()
    {
        foreach (var id in _hotkeys.Keys) Native.UnregisterHotKey(Handle, id);
        _hotkeys.Clear();
        _hotkeyFailures.Clear();
        uint mods = Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT | (_settings.UseShiftModifier ? Native.MOD_SHIFT : 0);
        foreach (var shortcut in DockShortcut.ForSlots(AppButtons.Length))
        {
            int id = (int)shortcut.Key;
            if (Native.RegisterHotKey(Handle, id, mods, (uint)shortcut.Key)) _hotkeys[id] = shortcut.Command;
            else _hotkeyFailures.Add(shortcut.Hint(_settings.UseShiftModifier));
            if (_settings.EnableMacroKeys && shortcut.MacroIndex is int position)
            {
                int macroId = 100 + position;
                if (Native.RegisterHotKey(Handle, macroId, Native.MOD_NOREPEAT, (uint)(Keys.F13 + position))) _hotkeys[macroId] = shortcut.Command;
                else _hotkeyFailures.Add("F" + (position + 13));
            }
        }
        UpdateTooltips();
    }

    private string ShortcutHint(int command)
    {
        var shortcut = DockShortcut.ForSlots(AppButtons.Length).FirstOrDefault(key => key.Command == command);
        return shortcut.Key == Keys.None ? "" : shortcut.Hint(_settings.UseShiftModifier)
            + (_settings.EnableMacroKeys && shortcut.MacroIndex is int macro ? $" / F{macro + 13}" : "");
    }

    private void UpdateTooltips()
    {
        foreach (var (command, label) in DockSurface.Tools)
        {
            string shortcut = ShortcutHint((int)command);
            _tips.SetText(_surface.ToolButtons[command], label + (shortcut.Length > 0 ? "\n" + shortcut : ""));
        }
    }

    private void RefreshStatus()
    {
        if (_closing) return;
        SyncTheme();
        _windows = WindowCatalog.Enumerate();
        var foreground = Native.GetForegroundWindow();
        var working = _windows.FirstOrDefault(w => w.Handle == foreground);
        var targets = _settings.Apps.Select(app => new ActivityTarget(app.Id, Resolve(app))).ToArray();
        if (working != null && !targets.Any(target => target.Window?.Handle == foreground) && !MatchesUnboundSlot(working))
            _returnWindow = working;
        _activity.UpdateTargets(targets);
        ObserveForeground(foreground);
        bool notify = false;
        int waiting = 0, failed = 0, completed = 0, workingCount = 0;
        var now = DateTime.UtcNow;
        for (int i = 0; i < AppButtons.Length; i++)
        {
            var app = _settings.Apps[i];
            var window = targets[i].Window;
            var button = AppButtons[i];
            bool activated = _parked == null && window?.Handle == foreground;
            bool current = _parked == null && window != null && app.Id == _currentId && (activated || !Native.IsIconic(window.Handle));
            var reading = _activity.Read(app.Id, window);
            var tracker = _trackers[app.Id];
            notify |= tracker.Update(reading, activated);
            switch (tracker.State)
            {
                case ActivityState.Waiting: waiting++; break;
                case ActivityState.Failed: failed++; break;
                case ActivityState.CompletedUnread: completed++; break;
                case ActivityState.Working: workingCount++; break;
            }
            string caption = tracker.Caption(now);
            if (button.IsCurrent != current || button.Activity != tracker.State || button.Caption != caption)
            {
                button.IsCurrent = current;
                button.Activity = tracker.State;
                button.Caption = caption;
                button.Invalidate();
            }
            SetTip(button, $"{app.Name} · {ShortcutHint(i)}\n{ActivityLabels.Label(tracker.State)}：{tracker.Detail}\n右键可绑定窗口或选择启动程序");
        }
        if (notify && _settings.ActivitySound) System.Media.SystemSounds.Asterisk.Play();
        if (!_hidden && (workingCount > 0 || waiting > 0)) _animation.Start();
        else _animation.Stop();
        var pendingButton = _surface.ToolButtons[DockAction.Pending];
        var pending = new PendingActivity(waiting, failed, completed);
        if (pendingButton.Pending != pending)
        {
            pendingButton.Pending = pending;
            pendingButton.Invalidate();
        }
        SetTip(pendingButton, $"跳到待处理 AI · {pending.Summary}");
        UpdateLayoutButtons();
        UpdateTray(now < _messageUntil ? _lastMessage : $"工作中 {workingCount} · {pending.Summary}");
        WriteState(false);
    }

    private void SetTip(Control control, string text) => _tips.SetText(control, text);

    private void ObserveForeground(IntPtr handle)
    {
        if (_closing || handle != Native.GetForegroundWindow()) return;
        bool changed = handle != _observedForeground;
        _observedForeground = handle;
        if (_parked != null || handle == IntPtr.Zero) return;
        string? id = _settings.Apps.FirstOrDefault(app => app.Id == _currentId && Resolve(app)?.Handle == handle)?.Id
            ?? _settings.Apps.FirstOrDefault(app => Resolve(app)?.Handle == handle)?.Id;
        if (id != null && (changed || id != _currentId)) Visit(id);
    }

    private void Visit(string id)
    {
        if (_currentId != id) { _previousId = _currentId; _currentId = id; }
        _trackers[id].Visit();
    }

    private void UpdateLayoutButtons()
    {
        SetActive(DockAction.Expand, _expandedWindow != null);
        SetActive(DockAction.SplitTopBottom, _splitMode == SplitMode.TopBottom);
        SetActive(DockAction.SplitLeftRight, _splitMode == SplitMode.LeftRight);
        SetActive(DockAction.ToggleAi, _parked != null);
        var eye = _parked == null ? "藏起全部 AI" : "恢复全部 AI";
        SetTip(_surface.ToolButtons[DockAction.ToggleAi], eye + "\n" + ShortcutHint((int)DockAction.ToggleAi));
        var expand = _expandedWindow == null ? "放大当前 AI" : "还原到下半区";
        SetTip(_surface.ToolButtons[DockAction.Expand], expand + "\n" + ShortcutHint((int)DockAction.Expand));
    }

    private void SetActive(DockAction action, bool active)
    {
        var button = _surface.ToolButtons[action];
        if (button.Active == active) return;
        button.Active = active;
        button.Invalidate();
    }

    private WindowInfo? Resolve(AppProfile app) => AppResolver.Resolve(app, _windows, _bindings.GetValueOrDefault(app.Id));
    private void RememberWorkingWindow()
    {
        var foreground = Native.GetForegroundWindow();
        _windows = WindowCatalog.Enumerate();
        var window = _windows.FirstOrDefault(w => w.Handle == foreground);
        if (window != null && !OpenSlots().Any(slot => slot.Window.Handle == foreground) && !MatchesUnboundSlot(window))
            _returnWindow = window;
    }

    private async Task<WindowInfo?> FindOrLaunch(AppProfile app)
    {
        _windows = WindowCatalog.Enumerate();
        var window = Resolve(app);
        if (window != null) return window;

        SetMessage("正在打开 " + app.Name);
        AppResolver.Launch(app);
        for (int attempt = 0; attempt < 48; attempt++)
        {
            await Task.Delay(250, _lifetime.Token);
            _windows = WindowCatalog.Enumerate();
            window = Resolve(app);
            if (window != null) return window;
        }
        ReportError($"{app.Name} 已尝试启动。若窗口已经出现，请右键按钮选择“绑定窗口”。");
        return null;
    }

    private async Task<WindowInfo?> SwitchApp(string id)
    {
        var app = _settings.Apps.First(a => a.Id == id);
        RememberWorkingWindow();
        if (_parked != null) await RestoreParked(false);
        var window = await FindOrLaunch(app);
        if (window == null) return null;
        await EndLayout(window.Handle);
        _bindings[id] = window;
        bool fits = await _mover.Place(window, AiArea(), true);
        bool focused = Native.GetForegroundWindow() == window.Handle;
        if (focused) Visit(id);
        SetMessage(!focused ? $"{app.Name} 已归位。请点击窗口激活。"
            : fits ? $"{app.Name} · 已切换" : $"{app.Name} 最小尺寸较大，可点放大");
        return window;
    }

    private Task RunAction(DockAction action) => RunCommand((int)action);

    public Task RunCommand(int command)
    {
        if (_closing) return Task.CompletedTask;
        if (command == (int)DockAction.Exit) { Close(); return Task.CompletedTask; }
        if (command == (int)DockAction.Show) { _hidden = false; Show(); PositionBar(); RefreshStatus(); return Task.CompletedTask; }
        if (command == (int)DockAction.Hide) { _hidden = true; _appbar.Unregister(); Hide(); WriteState(true); return Task.CompletedTask; }
        if (_busy || _dialogOpen) return Task.CompletedTask;
        if (command == (int)DockAction.Settings)
        {
            var button = _surface.ToolButtons[DockAction.Settings];
            OpenSettingsMenu(button, new Point(button.Width, 0));
            return Task.CompletedTask;
        }

        return Execute(async () =>
        {
            if (command >= 0 && command < AppButtons.Length)
            {
                await SwitchApp(_settings.Apps[command].Id);
                return;
            }

            switch ((DockAction)command)
            {
                case DockAction.Return:
                    if (_returnWindow is { StillExists: true } && await WindowMover.Activate(_returnWindow))
                        SetMessage("已返回工作窗口");
                    else SetMessage("先在工作窗口中操作，再切换 AI");
                    break;
                case DockAction.Previous:
                    if (_previousId != null) await SwitchApp(_previousId);
                    else SetMessage("切换两个 AI 后即可使用");
                    break;
                case DockAction.Pending: await JumpPending(); break;
                case DockAction.Broadcast: await Broadcast(); break;
                case DockAction.SplitTopBottom: await SplitWindows(SplitMode.TopBottom); break;
                case DockAction.SplitLeftRight: await SplitWindows(SplitMode.LeftRight); break;
                case DockAction.Expand: await ToggleExpand(); break;
                case DockAction.Reset: await ResetWindows(); break;
                case DockAction.ToggleAi: await ToggleParked(); break;
                case DockAction.Restore:
                    if (_parked != null) await RestoreParked(false);
                    int count = _mover.RestoreOriginals();
                    ClearLayout();
                    SetMessage($"已恢复 {count} 个窗口的原位置");
                    break;
            }
        });
    }

    private async Task Execute(Func<Task> action)
    {
        if (_closing || _busy || _dialogOpen) return;
        _busy = true;
        WriteState(true);
        try { await action(); }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex) { _store.Log("操作失败", ex); if (!_closing) ReportError(ex.Message); }
        finally
        {
            _busy = false;
            _completedCommands++;
            if (!_closing) { RefreshStatus(); WriteState(true); }
        }
    }

    private async Task JumpPending()
    {
        RefreshStatus();
        int current = _settings.Apps.FindIndex(app => app.Id == _currentId);
        var states = AppButtons.Select(button => button.Activity).ToArray();
        int index = ActivityTracker.NextPending(states, current);
        if (index >= 0) await SwitchApp(_settings.Apps[index].Id);
        else
        {
            SetMessage("当前没有待处理的 AI");
            var button = _surface.ToolButtons[DockAction.Pending];
            if (!_hidden) _tips.ShowTemporary(button, _lastMessage, 2200);
        }
    }

    private async Task Broadcast()
    {
        RememberWorkingWindow();
        _windows = WindowCatalog.Enumerate();
        var apps = _settings.Apps.Select(app => (app, Resolve(app) != null)).ToArray();
        var work = WorkArea();
        var button = _surface.ToolButtons[DockAction.Broadcast];
        var anchor = _hidden ? new Point(work.Right - Px(12), work.Bottom)
            : new Point(button.PointToScreen(new Point(button.ClientSize.Width, 0)).X, Top);
        using var dialog = new BroadcastForm(apps, _settings.BroadcastSlots, _settings.BroadcastAutoSend, anchor, work);
        _dialogOpen = true;
        DialogResult result;
        try { result = dialog.ShowDialog(); }
        finally { _dialogOpen = false; }
        if (result != DialogResult.OK) return;
        var chosen = dialog.SelectedSlots;
        _settings.BroadcastSlots = chosen;
        _settings.BroadcastAutoSend = dialog.AutoSend;
        _store.Save(_settings);
        if (_parked != null) await RestoreParked(false);
        var payload = new ContextPayload(dialog.Prompt, []);
        int delivered = 0;
        var failed = new List<string>();
        foreach (var app in _settings.Apps.Where(app => chosen.Contains(app.Id)))
        {
            _lifetime.Token.ThrowIfCancellationRequested();
            try
            {
                var window = await FindOrLaunch(app);
                if (window != null && await WindowMover.Activate(window))
                {
                    _bindings[app.Id] = window;
                    Visit(app.Id);
                    if (await ContextDelivery.Paste(window, payload, dialog.AutoSend, _lifetime.Token))
                    {
                        delivered++;
                        continue;
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                or System.Runtime.InteropServices.ExternalException)
            { _store.Log("群问投喂失败：" + app.Name, ex); }
            failed.Add(app.Name);
        }
        string summary = $"群问已向 {delivered}/{chosen.Count} 个 AI 执行{(dialog.AutoSend ? "粘贴并发送" : "粘贴")}";
        if (failed.Count > 0) ReportError(summary + "。未完成：" + string.Join("、", failed));
        else SetMessage(summary);
    }

    private (AppProfile App, WindowInfo Window)[] OpenSlots() => _settings.Apps
        .Select(app => (App: app, Window: Resolve(app))).Where(target => target.Window != null)
        .Select(target => (target.App, target.Window!)).ToArray();

    private async Task ToggleExpand()
    {
        RememberWorkingWindow();
        if (_parked != null) await RestoreParked(false);
        _windows = WindowCatalog.Enumerate();
        ObserveForeground(Native.GetForegroundWindow());
        var target = OpenSlots().FirstOrDefault(item => item.App.Id == _currentId);
        if (target.Window == null) { SetMessage("请先选择一个 AI"); return; }
        bool restore = _expandedWindow?.Handle == target.Window.Handle;
        await EndLayout(target.Window.Handle);
        bool fits = await _mover.Place(target.Window, restore ? AiArea() : WorkArea(), true);
        _expandedWindow = restore ? null : target.Window;
        if (Native.GetForegroundWindow() == target.Window.Handle) Visit(target.App.Id);
        SetMessage(!fits ? "窗口最小尺寸超过布局区域" : restore ? "已还原到下半区" : "已放大到竖屏全区");
    }

    private async Task SplitWindows(SplitMode mode)
    {
        RememberWorkingWindow();
        if (_parked != null) await RestoreParked(false);
        _windows = WindowCatalog.Enumerate();
        ObserveForeground(Native.GetForegroundWindow());
        var pair = OpenSlots().OrderBy(item => item.App.Id == _currentId ? 0 : item.App.Id == _previousId ? 1 : 2)
            .DistinctBy(item => item.Window.Handle).Take(2).ToArray();
        if (pair.Length < 2) { SetMessage("请先打开至少两个 AI 窗口"); return; }
        var first = pair[0];
        var second = pair[1];
        await EndLayout(first.Window.Handle, second.Window.Handle);
        var workArea = WorkArea(mode);
        var (firstArea, secondArea) = WindowMover.Split(workArea, mode);
        _splitWindows = [first.Window, second.Window];
        _splitMode = mode;
        bool secondFits = await _mover.Place(second.Window, secondArea, false, workArea);
        WindowMover.Raise(second.Window);
        bool firstFits = await _mover.Place(first.Window, firstArea, true, workArea);
        if (Native.GetForegroundWindow() == first.Window.Handle) Visit(first.App.Id);
        SetMessage(firstFits && secondFits ? mode == SplitMode.TopBottom ? "已上下分屏" : "已左右分屏"
            : "窗口最小尺寸超过分屏区域，部分窗口可能重叠");
    }

    private async Task EndLayout(params IntPtr[] keep)
    {
        var windows = _splitWindows.AsEnumerable();
        if (_expandedWindow != null) windows = windows.Append(_expandedWindow);
        foreach (var window in windows.DistinctBy(window => window.Handle))
            if (window.StillExists && !keep.Contains(window.Handle)) await _mover.Place(window, AiArea(), false);
        ClearLayout();
    }

    private void ClearLayout()
    {
        _expandedWindow = null;
        _splitMode = SplitMode.None;
        _splitWindows = [];
    }

    private async Task ResetWindows()
    {
        if (_parked != null) await RestoreParked(false);
        _windows = WindowCatalog.Enumerate();
        ClearLayout();
        var windows = AllAiWindows();
        foreach (var window in windows) await _mover.Place(window, AiArea(), false);
        SetMessage($"{windows.Length} 个 AI 窗口已归位");
    }

    private WindowInfo[] AllAiWindows()
    {
        var selected = OpenSlots().Select(slot => slot.Window.Handle).ToHashSet();
        return _windows.Where(window => selected.Contains(window.Handle) || MatchesUnboundSlot(window)).ToArray();
    }

    private bool MatchesUnboundSlot(WindowInfo window) =>
        _settings.Apps.Any(app => app.PreferredTitle.Length == 0 && AppResolver.Matches(app, window));

    private async Task ToggleParked()
    {
        if (_parked != null)
        {
            await RestoreParked(true);
            return;
        }
        RememberWorkingWindow();
        _windows = WindowCatalog.Enumerate();
        var windows = AllAiWindows();
        _parkedForeground = windows.FirstOrDefault(window => window.Handle == Native.GetForegroundWindow());
        var snapshots = new List<(WindowInfo Window, Native.WINDOWPLACEMENT Placement)>();
        _parked = snapshots;
        foreach (var window in windows)
        {
            if (!Native.IsIconic(window.Handle) && WindowMover.Capture(window) is Native.WINDOWPLACEMENT placement
                && Native.ShowWindowAsync(window.Handle, Native.SW_MINIMIZE)) snapshots.Add((window, placement));
        }
        if (snapshots.Count == 0)
        {
            _parked = null;
            _parkedForeground = null;
            SetMessage("当前没有可藏起的 AI 窗口");
            return;
        }
        await Task.Delay(120, _lifetime.Token);
        SetMessage($"已藏起 {snapshots.Count} 个 AI 窗口");
    }

    private async Task RestoreParked(bool report)
    {
        var parked = _parked!;
        var focus = _parkedForeground is { StillExists: true } foreground
            ? foreground.Handle : Native.GetForegroundWindow();
        int count = RestoreParkedPlacements(parked);
        await Task.Delay(110, _lifetime.Token);
        if (Native.IsWindow(focus)) Native.SetForegroundWindow(focus);
        if (report) SetMessage($"已恢复 {count} 个 AI 窗口");
    }

    private int RestoreParkedPlacements(List<(WindowInfo Window, Native.WINDOWPLACEMENT Placement)> parked)
    {
        int count = 0;
        foreach (var item in parked.AsEnumerable().Reverse())
        {
            if (!WindowMover.Restore(item.Window, item.Placement)) continue;
            WindowMover.Raise(item.Window);
            count++;
        }
        _parked = null;
        _parkedForeground = null;
        return count;
    }

    private ContextMenuStrip AppMenu(int index)
    {
        var app = _settings.Apps[index];
        var menu = Menu();
        menu.Items.Add(app.Name + " · " + ShortcutHint(index), null, async (_, _) => await RunCommand(index));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("绑定窗口…", null, (_, _) => BindWindow(app));
        menu.Items.Add("选择启动程序…", null, (_, _) => ChooseExecutable(app));
        menu.Items.Add("重新自动识别窗口", null, (_, _) => { _bindings.Remove(app.Id); app.PreferredTitle = ""; _store.Save(_settings); RefreshStatus(); SetMessage("已重新自动识别 " + app.Name); });
        return menu;
    }

    private ContextMenuStrip Menu()
    {
        var menu = new ContextMenuStrip { Font = new Font("Microsoft YaHei UI", 9.5f) };
        var returnFocus = _menuReturnFocus;
        menu.Opened += (_, _) => _menuOpen = true;
        // ToolStrip still uses the dropdown handle while processing Closed.
        // Dispose on the next message-loop turn, after that internal work completes.
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            if (!_closing && IsHandleCreated && !IsDisposed)
                BeginInvoke(new Action(() =>
                {
                    if (!menu.IsDisposed) menu.Dispose();
                    if (!_closing && !_dialogOpen && Native.GetForegroundWindow() == Handle && Native.IsWindow(returnFocus))
                        Native.SetForegroundWindow(returnFocus);
                }));
        };
        return menu;
    }

    private ContextMenuStrip SettingsMenu()
    {
        var menu = Menu();
        menu.Items.Add("AI 切换台  2.0").Enabled = false;
        menu.Items.Add("管理 AI 槽位…", null, (_, _) => ManageSlots());
        var sound = new ToolStripMenuItem("待确认 / 失败 / 完成提示音") { Checked = _settings.ActivitySound };
        sound.Click += (_, _) => { _settings.ActivitySound = !_settings.ActivitySound; _store.Save(_settings); };
        menu.Items.Add(sound);
        var screens = new ToolStripMenuItem("目标显示器");
        var selected = SelectMonitor();
        foreach (var monitor in Native.Monitors())
        {
            var item = new ToolStripMenuItem(monitor.Label) { Checked = monitor.Device == selected.Device };
            item.Click += (_, _) => { _settings.MonitorDevice = monitor.Device; _store.Save(_settings); if (!_hidden) PositionBar(); SetMessage("目标屏幕已切换"); WriteState(true); };
            screens.DropDownItems.Add(item);
        }
        menu.Items.Add(screens);
        var theme = new ToolStripMenuItem("配色");
        foreach (var (value, label) in new[] { ("auto", "跟随系统"), ("light", "浅色"), ("dark", "深色") })
        {
            var item = new ToolStripMenuItem(label) { Checked = _settings.Theme == value };
            item.Click += (_, _) => { _settings.Theme = value; _store.Save(_settings); ApplyTheme(); SetMessage("配色：" + label); WriteState(true); };
            theme.DropDownItems.Add(item);
        }
        menu.Items.Add(theme);
        var height = new ToolStripMenuItem("AI 区域高度");
        foreach (int percent in new[] { 40, 50, 60, 70 })
        {
            var item = new ToolStripMenuItem($"下方 {percent}%") { Checked = _settings.AiHeightPercent == percent };
            item.Click += async (_, _) => { _settings.AiHeightPercent = percent; _store.Save(_settings); await RunAction(DockAction.Reset); };
            height.DropDownItems.Add(item);
        }
        menu.Items.Add(height);
        var keys = new ToolStripMenuItem("快捷键");
        foreach (bool useShift in new[] { false, true })
        {
            var item = new ToolStripMenuItem(useShift ? "使用 Ctrl + Alt + Shift" : "使用 Ctrl + Alt") { Checked = _settings.UseShiftModifier == useShift };
            item.Click += (_, _) => { _settings.UseShiftModifier = useShift; _store.Save(_settings); RegisterHotkeys(); SetMessage(_hotkeyFailures.Count == 0 ? "快捷键已更新" : "有快捷键被占用，请换一组"); WriteState(true); };
            keys.DropDownItems.Add(item);
        }
        keys.DropDownItems.Add(new ToolStripSeparator());
        var macro = new ToolStripMenuItem("接收宏键盘 F13～F21") { Checked = _settings.EnableMacroKeys };
        macro.Click += (_, _) => { _settings.EnableMacroKeys = !_settings.EnableMacroKeys; _store.Save(_settings); RegisterHotkeys(); WriteState(true); };
        keys.DropDownItems.Add(macro);
        keys.DropDownItems.Add(new ToolStripSeparator());
        foreach (var command in new[] { DockAction.Return, DockAction.Previous, DockAction.Expand, DockAction.Reset, DockAction.ToggleAi })
        {
            string label = command == DockAction.Previous ? "上一个 AI" : DockSurface.Tools.First(tool => tool.Command == command).Label;
            keys.DropDownItems.Add(label + " · " + ShortcutHint((int)command), null, async (_, _) => await RunAction(command));
        }
        if (_hotkeyFailures.Count > 0) keys.DropDownItems.Add("被占用：" + string.Join(" / ", _hotkeyFailures)).Enabled = false;
        menu.Items.Add(keys);
        var startup = new ToolStripMenuItem("开机启动") { Checked = StartupEnabled() };
        startup.Click += (_, _) => SetStartup(!StartupEnabled());
        menu.Items.Add(startup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_parked == null ? "藏起全部 AI" : "恢复全部 AI", null, async (_, _) => await RunAction(DockAction.ToggleAi));
        menu.Items.Add("跳到待处理 AI", null, async (_, _) => await RunAction(DockAction.Pending));
        menu.Items.Add("一键群问…", null, async (_, _) => await RunAction(DockAction.Broadcast));
        menu.Items.Add(_hidden ? "显示切换条" : "隐藏切换条（快捷键继续可用）", null, async (_, _) => await RunAction(_hidden ? DockAction.Show : DockAction.Hide));
        menu.Items.Add("恢复本次移动前的窗口位置", null, async (_, _) => await RunAction(DockAction.Restore));
        menu.Items.Add("使用说明", null, (_, _) => OpenHelp());
        menu.Items.Add("打开配置文件夹", null, (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", _store.DirectoryPath) { UseShellExecute = true }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Close());
        return menu;
    }

    private void ManageSlots()
    {
        if (_dialogOpen || _busy) return;
        _dialogOpen = true;
        try
        {
            using var manager = new SlotManagerForm(_settings.Apps, SelectMonitor());
            if (manager.ShowDialog() != DialogResult.OK) return;
            var next = _settings.WithSlots(manager.Slots);
            _store.Save(next);

            foreach (var old in _settings.Apps)
            {
                var replacement = next.Apps.FirstOrDefault(app => app.Id == old.Id);
                if (replacement != null && old.ProcessName == replacement.ProcessName && old.Executable == replacement.Executable
                    && old.AppUserModelId == replacement.AppUserModelId && old.PreferredTitle == replacement.PreferredTitle) continue;
                _trackers.Remove(old.Id);
                _bindings.Remove(old.Id);
            }
            _settings = next;
            foreach (var item in manager.Icons)
            {
                try { ProductIcons.Save(_store.DirectoryPath, item.Key, item.Value); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
                { _store.Log("未能保存自定义图标：" + item.Key, ex); }
            }
            foreach (var item in manager.PickedWindows) _bindings[item.Key] = item.Value;
            if (!_settings.Apps.Any(app => app.Id == _currentId)) _currentId = null;
            if (!_settings.Apps.Any(app => app.Id == _previousId)) _previousId = null;
            _surface.SetSlots(_settings.Apps, _store.DirectoryPath);
            ConnectSlots();
            _activity.Dispose();
            _activity = new ActivityMonitor(_settings.Apps.Select(app => app.Id));
            RegisterHotkeys();
            if (!_hidden) PositionBar();
            SetMessage(_hotkeyFailures.Count == 0 ? "AI 槽位已更新" : "AI 槽位已更新，部分全局快捷键被占用");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _store.Log("保存槽位失败", ex);
            ReportError("未能保存 AI 槽位：" + ex.Message);
        }
        finally { _dialogOpen = false; RefreshStatus(); WriteState(true); }
    }

    private void PrepareMenu()
    {
        var foreground = Native.GetForegroundWindow();
        if (foreground != Handle) _menuReturnFocus = foreground;
        RememberWorkingWindow();
        Native.SetForegroundWindow(Handle); // Give the popup keyboard focus so Escape and outside clicks dismiss it.
    }
    private void OpenSettingsMenu(Control control, Point position)
    {
        PrepareMenu();
        SettingsMenu().Show(control, position, ToolStripDropDownDirection.AboveLeft);
    }
    private void BindWindow(AppProfile app)
    {
        if (_dialogOpen) return;
        RememberWorkingWindow(); _dialogOpen = true;
        try
        {
            using var picker = new WindowPicker(app.Name, SelectMonitor());
            if (picker.ShowDialog() != DialogResult.OK || picker.Selection == null) return;
            var window = picker.Selection;
            if (app.Id == "muse" && window.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase))
            {
                if (!AppResolver.IsMuseEdgeWindow(window)) { ReportError("请选择 Muse 应用窗口。"); return; }
                app.AppUserModelId = Settings.MuseAppId;
                app.ProcessName = window.ProcessName;
            }
            else
            {
                string appId = window.WindowAppId.Length > 0 ? window.WindowAppId : window.AppId;
                bool different = !app.ProcessName.Equals(window.ProcessName, StringComparison.OrdinalIgnoreCase);
                app.ProcessName = window.ProcessName;
                if (appId.Length > 0) app.AppUserModelId = appId;
                else if (different) app.AppUserModelId = "";
                if (window.Path.Length > 0 && !window.Path.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) app.Executable = window.Path;
                else if (appId.Length > 0) app.Executable = "";
            }
            app.PreferredTitle = window.Title;
            _bindings[app.Id] = window;
            _store.Save(_settings); SetMessage(app.Name + " 窗口已绑定");
        }
        finally { _dialogOpen = false; RefreshStatus(); }
    }

    private void ChooseExecutable(AppProfile app)
    {
        _dialogOpen = true;
        try
        {
            using var dialog = new System.Windows.Forms.OpenFileDialog { Title = "选择 " + app.Name + " 的启动程序", Filter = "程序或快捷方式|*.exe;*.lnk|所有文件|*.*", CheckFileExists = true, DereferenceLinks = false };
            if (dialog.ShowDialog() != DialogResult.OK) return;
            app.Executable = dialog.FileName;
            if (Path.GetExtension(dialog.FileName).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            { app.ProcessName = Path.GetFileNameWithoutExtension(dialog.FileName); app.AppUserModelId = ""; app.PreferredTitle = ""; _bindings.Remove(app.Id); }
            _store.Save(_settings); SetMessage(app.Name + " 启动程序已更新");
        }
        finally { _dialogOpen = false; RefreshStatus(); }
    }

    private static bool StartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return key?.GetValue("AISwitcher") is string value && value.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
    }
    private void SetStartup(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (enabled) key.SetValue("AISwitcher", "\"" + Environment.ProcessPath + "\""); else key.DeleteValue("AISwitcher", false);
            SetMessage(enabled ? "已启用开机启动" : "已关闭开机启动");
        }
        catch (Exception ex) { ReportError("设置开机启动失败：" + ex.Message); }
    }

    private void OpenHelp()
    {
        string help = Path.Combine(AppContext.BaseDirectory, "使用说明.txt");
        if (File.Exists(help)) Process.Start(new ProcessStartInfo(help) { UseShellExecute = true });
        else MessageBox.Show("使用 Ctrl + Alt + 槽位数字或滚轮切换 AI。右键按钮可绑定窗口。工具按钮悬停显示说明，设置菜单可管理槽位及查看快捷键。", Program.ProductTitle);
    }

    private void SetMessage(string message)
    {
        _lastMessage = message; _messageUntil = DateTime.UtcNow.AddSeconds(5);
        UpdateTray(message);
    }
    private void UpdateTray(string summary)
    {
        string text = "AI 切换台 2.0 · " + summary;
        _tray.Text = text.Length <= 63 ? text : text[..60] + "…";
    }

    public void ReportError(string message)
    {
        SetMessage(message);
        if (_tray != null) _tray.ShowBalloonTip(6000, "AI 切换台", message, ToolTipIcon.Warning);
    }

    private void WriteState(bool force)
    {
        if (!force && DateTime.UtcNow - _lastState < TimeSpan.FromSeconds(2)) return;
        _lastState = DateTime.UtcNow;
        try
        {
            var monitor = SelectMonitor();
            _store.WriteJson(_store.StatePath, new
            {
                ProcessId = Environment.ProcessId, Busy = _busy, Hidden = _hidden, CompletedCommands = _completedCommands,
                Monitor = monitor.Device, MonitorBounds = monitor.Bounds, SystemWorkArea = monitor.WorkArea,
                BarBounds = _appbar.ReservedBounds, WorkArea = WorkArea(), AiArea = AiArea(),
                ReservationVerified = _appbar.Registered && monitor.WorkArea.Bottom <= _appbar.ReservedBounds.Top,
                CurrentApp = _currentId, PreviousApp = _previousId, Expanded = _expandedWindow != null,
                Split = _splitMode.ToString(), Parked = _parked != null, WheelHook = _hooks?.WheelInstalled ?? false,
                PendingCount = _surface.ToolButtons[DockAction.Pending].Pending.Count,
                ReturnHandle = _returnWindow?.Handle.ToInt64() ?? 0,
                LastMessage = _lastMessage, HotkeyFailures = _hotkeyFailures,
                Theme = DockTheme.Dark ? "dark" : "light", AnimationTicks = _animationTicks,
                Windows = _settings.Apps.Select(app =>
                {
                    var window = Resolve(app);
                    var reading = _activity.Read(app.Id, window);
                    var tracker = _trackers[app.Id];
                    return new { app.Id, Handle = window?.Handle.ToInt64() ?? 0, Frame = window == null ? Rectangle.Empty : Native.Frame(window.Handle), Minimized = window != null && Native.IsIconic(window.Handle),
                        Activity = tracker.State.ToString(), ActivitySource = reading.Source, ActivityObservedUtc = reading.ObservedAtUtc,
                        tracker.WorkingSince, Caption = tracker.Caption(DateTime.UtcNow), HasProductIcon = AppButtons[_settings.Apps.IndexOf(app)].ProductIcon != null };
                })
            });
        }
        catch (Exception ex) { _store.Log("状态记录失败", ex); }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = new IntPtr(3); return; }
        if (m.Msg == Native.WM_HOTKEY && _hotkeys.TryGetValue(m.WParam.ToInt32(), out int command)) { _ = RunCommand(command); return; }
        if (m.Msg == Native.WM_COMMAND_APP) { _ = RunCommand(m.WParam.ToInt32()); return; }
        if (m.Msg == Native.WM_APPBAR)
        {
            if (m.WParam.ToInt32() == 1) QueuePosition();
            else if (m.WParam.ToInt32() == 2)
            {
                bool fullScreen = m.LParam != IntPtr.Zero && _monitor?.Handle == Native.MonitorFromWindow(Native.GetForegroundWindow(), 2);
                Native.SetWindowPos(Handle, fullScreen ? Native.HWND_NOTOPMOST : Native.HWND_TOPMOST, 0, 0, 0, 0, 0x0013);
            }
            return;
        }
        if (m.Msg == Native.TaskbarCreated && _appbar != null)
        { _appbar.ExplorerRestarted(); QueuePosition(); }
        if (m.Msg == Native.WM_DISPLAYCHANGE || m.Msg == Native.WM_SETTINGCHANGE) QueuePosition();
        if (m.Msg == 0x0006) _appbar?.Activate();
        base.WndProc(ref m);
        if (m.Msg == 0x0047) _appbar?.WindowPositionChanged();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        CleanupResources();
        base.OnFormClosing(e);
    }

    private void CleanupResources()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        _closing = true;
        _lifetime.Cancel();
        _hooks?.Dispose();
        if (_parked != null) RestoreParkedPlacements(_parked);
        _poll.Stop(); _positionTimer.Stop();
        _animation.Stop();
        if (IsHandleCreated) foreach (var id in _hotkeys.Keys) Native.UnregisterHotKey(Handle, id);
        _appbar.Unregister();
        _tray.Visible = false; _tray.Dispose();
        _activity?.Dispose();
        _animation.Dispose();
        _tips.Dispose(); _poll.Dispose(); _positionTimer.Dispose();
        _lifetime.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _appbar != null) CleanupResources();
        base.Dispose(disposing);
    }
}
