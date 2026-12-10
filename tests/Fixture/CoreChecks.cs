using AISwitcher;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Interop;
using System.Windows.Threading;
using Rect = System.Windows.Rect;
using Wpf = System.Windows.Controls;

internal sealed class CoreChecks
{
    private readonly List<(bool Passed, string Description)> _results = [];

    public static int Run(string output, string directory, string? preview, string? spotlightPreview, string? darkPreview)
    {
        DockTheme.Apply("light");
        var test = new CoreChecks();
        test.CheckConfiguration(directory);
        test.CheckActivity();
        test.CheckUiActivity();
        test.CheckAntigravityActivity(directory);
        test.CheckFailureProbe();
        test.CheckGeometry();
        test.CheckSplitMonitors();
        test.CheckDelivery();
        test.CheckDialogs();
        test.CheckHoverTip();
        test.CheckPlacement();
        test.CheckRendering(directory, preview, darkPreview);
        test.CheckSpotlight(directory);
        test.CheckPinyinAndCalculator();
        test.CheckWindowSearch(directory);
        test.CheckSpotlightCommands();
        test.CheckProjects(directory);
        test.CheckSpotlightCommandRendering(spotlightPreview);
        test.CheckToast();
        test.CheckThemes(directory);
        File.WriteAllText(output, JsonSerializer.Serialize(test._results.Select(row => new { row.Passed, row.Description })));
        return test._results.All(row => row.Passed) ? 0 : 1;
    }

    private void Check(bool passed, string description) => _results.Add((passed, description));

    private static void Pump(int duration)
    {
        long until = Environment.TickCount64 + duration;
        do { Application.DoEvents(); Thread.Sleep(10); } while (Environment.TickCount64 < until);
    }

    private void CheckConfiguration(string directory)
    {
        var store = new SettingsStore(directory);
        var defaults = Settings.Defaults();
        store.Save(new Settings
        {
            Version = 1, Apps = new[] { "chatgpt", "claude", "workbuddy", "deepseek" }.Select(id => new AppProfile { Id = id }).ToList(), MonitorDevice = "test-monitor",
            AiHeightPercent = 60, EnableMacroKeys = true, UseShiftModifier = true
        });
        var migrated = store.Load();
        Check(new Settings().EnableSpotlight
            && JsonSerializer.Deserialize<Settings>("{\"Version\":2}", SettingsStore.JsonOptions)!.EnableSpotlight
            && migrated.EnableSpotlight, "New and older settings enable Spotlight by default");
        migrated.EnableSpotlight = false;
        store.Save(migrated);
        Check(!store.Load().EnableSpotlight && !migrated.WithSlots(defaults).EnableSpotlight,
            "The Spotlight hotkey preference survives saving and changing slots");
        Check(migrated.Version == 2 && migrated.Apps.Select(app => app.Id).SequenceEqual(defaults.Select(app => app.Id)),
            "Migrates exactly four v1 slots to the current five slots");
        Check(migrated.MonitorDevice == "test-monitor" && migrated.AiHeightPercent == 60 && migrated.EnableMacroKeys
            && migrated.UseShiftModifier && migrated.Apps[3].AppUserModelId == "electron.app.Claude",
            "Migration retains preferences and installs the current Claude launch target");

        var chatGpt = defaults.Single(app => app.Id == "codex");
        Check(chatGpt.Name == "ChatGPT" && chatGpt.ProcessName == "ChatGPT"
            && chatGpt.AppUserModelId == "OpenAI.Codex_2p2nqsd0c76g0!App" && migrated.Apps[1].Name == "ChatGPT",
            "The ChatGPT slot keeps its original identity and launch target");
        var oldCodex = chatGpt.Copy();
        oldCodex.Name = "Codex";
        var otherCodex = new AppProfile { Id = "other-codex", Name = "Codex" };
        store.Save(migrated.WithSlots([otherCodex, oldCodex, defaults[2]]));
        var renamed = store.Load();
        Check(renamed.Apps.Select(app => app.Name).SequenceEqual(["Codex", "ChatGPT", "Muse"])
            && renamed.Apps[1].Id == "codex" && renamed.Apps[1].AppUserModelId == oldCodex.AppUserModelId
            && renamed.Apps[1].ProcessName == oldCodex.ProcessName,
            "Loading settings renames only the old default display name in the codex slot");
        oldCodex.Name = "我的 Codex";
        store.Save(migrated.WithSlots([otherCodex, oldCodex]));
        Check(store.Load().Apps.Select(app => app.Name).SequenceEqual(["Codex", "我的 Codex"]),
            "Loading settings preserves custom names in the codex slot");

        var custom = new AppProfile { Id = "new-ai", Name = "自定义", ProcessName = "fixture", ThemeColor = "#365DB8" };
        store.Save(migrated.WithSlots([defaults[4], custom, defaults[1]]));
        var loaded = store.Load();
        Check(loaded.Apps.Select(app => app.Id).SequenceEqual(["deepseek", "new-ai", "codex"])
            && loaded.Apps[1].Name == custom.Name && loaded.Apps[1].ThemeColor == custom.ThemeColor,
            "Persists additions, removals, names, colors and slot ordering in UTF-8");
        Check(migrated.Apps.Count == 5 && AISwitcher.Program.CommandIndex("new-ai", loaded.Apps) == 1
            && AISwitcher.Program.CommandIndex("1", loaded.Apps) == 0, "Custom slot commands use the saved order");
        var customFour = new Settings { Version = 1, Apps = [custom, .. defaults.Skip(2)] };
        customFour.Validate();
        var customLegacy = new Settings { Version = 1, Apps = [custom] };
        customLegacy.Validate();
        Check(customFour.Version == 2 && customFour.Apps.Count == 4 && customFour.Apps[0].Id == custom.Id
            && customLegacy.Version == 2 && customLegacy.Apps.Single().Id == custom.Id,
            "Version one custom settings with one or four slots are upgraded in place");
        Check(loaded.WithSlots([]).Apps.Count == 1 && loaded.WithSlots(Enumerable.Range(1, 12)
            .Select(index => new AppProfile { Id = "slot" + index }).ToList()).Apps.Count == 9,
            "Slot settings enforce the one-to-nine range");
        Check(!Settings.ValidId(@"..\elsewhere") && !Settings.ValidId("CON"), "Slot IDs are safe icon filenames");
        var standard = DockShortcut.ForSlots(5).ToArray();
        Check(standard.Length == 10 && standard[5] == new DockShortcut(Keys.D6, (int)DockAction.Return, 5)
            && standard[8] == new DockShortcut(Keys.D9, (int)DockAction.Reset, 8),
            "Five slots preserve the legacy number and macro layout");
        var full = DockShortcut.ForSlots(9).ToArray();
        Check(full.Take(9).Last().Key == Keys.D9 && full[9].Key == Keys.W && full[12].Key == Keys.R
            && full.Skip(9).All(shortcut => shortcut.MacroIndex == null) && full.Last().Key == Keys.H,
            "Nine slots retain all actions without overlapping digits or adding macro keys");
    }

    private void CheckActivity()
    {
        var tracker = new ActivityTracker();
        var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        ActivityReading Reading(ActivityState state, int second = 0, long window = 41) =>
            new(state, "fixture", "", time.AddSeconds(second), window, 5);
        tracker.Update(Reading(ActivityState.Working), false);
        tracker.Update(Reading(ActivityState.Working, 30), false);
        Check(tracker.WorkingSince == time && tracker.Caption(time.AddSeconds(42)) == "工作中 0:42"
            && tracker.Caption(time.AddSeconds(60)) == "工作中 1m00s" && tracker.Caption(time.AddSeconds(135)) == "工作中 2m15s",
            "Elapsed time starts once and formats both minute ranges");
        tracker.Update(Reading(ActivityState.Unknown, 50), false);
        tracker.Update(Reading(ActivityState.Working, 51), false);
        Check(tracker.WorkingSince == time, "A transient accessibility miss preserves the active run start");
        Check(tracker.Update(Reading(ActivityState.Idle, 135), false) && tracker.State == ActivityState.CompletedUnread
            && tracker.Caption(time) == "已完成" && !tracker.Update(Reading(ActivityState.Idle, 136), false),
            "Background completion becomes unread and triggers a single notification");
        tracker.Visit();
        Check(tracker.State == ActivityState.Idle && tracker.Caption(time).Length == 0, "Visiting clears the unread marker and caption");
        tracker.Update(Reading(ActivityState.Working, 140), true);
        Check(!tracker.Update(Reading(ActivityState.Idle, 145), true) && tracker.State == ActivityState.Idle,
            "Foreground completion stays idle");
        tracker.Update(Reading(ActivityState.Working, 150), false);
        Check(tracker.Update(Reading(ActivityState.Waiting, 151), false) && !tracker.Update(Reading(ActivityState.Waiting, 152), false)
            && tracker.Caption(time) == "待确认" && tracker.WorkingSince == null, "Waiting has its own caption and one notification");
        tracker.Update(Reading(ActivityState.Working, 153), false);
        Check(tracker.WorkingSince == time.AddSeconds(153) && !tracker.Update(Reading(ActivityState.Idle, 154, 42), false)
            && tracker.State == ActivityState.Idle, "New runs restart the clock and a successor window inherits no unread marker");
        tracker.Update(Reading(ActivityState.Working, 155, 42), false);
        Check(tracker.Update(Reading(ActivityState.Failed, 156, 42), false) && tracker.State == ActivityState.Failed
            && tracker.Caption(time) == "失败" && tracker.WorkingSince == null
            && !tracker.Update(Reading(ActivityState.Failed, 157, 42), false),
            "A failed run stops its clock and notifies exactly once");
        tracker.Update(Reading(ActivityState.Unknown, 158, 42), false);
        Check(tracker.State == ActivityState.Failed && !tracker.Update(Reading(ActivityState.Idle, 159, 42), false)
            && tracker.State == ActivityState.Failed, "A failure stays unread across transient and idle readings");
        tracker.Visit();
        Check(tracker.State == ActivityState.Idle && tracker.Caption(time) == "", "Visiting clears a failed card");
        Check(tracker.Update(Reading(ActivityState.Failed, 160, 42), true) && tracker.State == ActivityState.Failed
            && !tracker.Update(Reading(ActivityState.Failed, 161, 42), true) && tracker.State == ActivityState.Failed,
            "A direct failure in the current window stays visible and notifies once");
        tracker.Visit();
        Check(!tracker.Update(Reading(ActivityState.Failed, 162, 42), false) && tracker.State == ActivityState.Idle,
            "A visited error still on screen does not become unread again");
        tracker.Update(Reading(ActivityState.Working, 163, 42), false);
        tracker.Update(Reading(ActivityState.Failed, 164, 42), false);
        tracker.Update(Reading(ActivityState.Waiting, 165, 42), false);
        Check(tracker.State == ActivityState.Waiting && !tracker.Update(Reading(ActivityState.Failed, 166, 42), false)
            && tracker.State == ActivityState.Failed, "Waiting takes priority without dropping the unread failure");
        tracker.Update(Reading(ActivityState.Working, 167, 42), false);
        Check(tracker.State == ActivityState.Working && tracker.WorkingSince == time.AddSeconds(167)
            && tracker.Update(Reading(ActivityState.Idle, 168, 42), false) && tracker.State == ActivityState.CompletedUnread,
            "A restarted task clears the failure and can complete normally");
        tracker.Update(Reading(ActivityState.Failed, 169, 42), false);
        tracker.Update(Reading(ActivityState.Offline, 170, 0), false);
        Check(tracker.State == ActivityState.Offline && tracker.Caption(time) == "", "Closing a failed window clears unread activity");

        ActivityState[] states = [ActivityState.CompletedUnread, ActivityState.Failed, ActivityState.Waiting, ActivityState.Waiting];
        Check(ActivityTracker.NextPending(states, -1) == 2 && ActivityTracker.NextPending(states, 2) == 3
            && ActivityTracker.NextPending(states[..2], 1) == 1 && ActivityTracker.NextPending(states[..1], -1) == 0
            && ActivityTracker.NextPending([ActivityState.Idle], 0) == -1,
            "The bell cycles waiting cards first, then failures, then unread completions");
        var pending = new PendingActivity(2, 1, 3);
        Check(pending.Count == 6 && pending.Summary == "待确认 2 / 失败 1 / 已完成 3"
            && pending.Highest == ActivityState.Waiting && (pending with { Waiting = 0 }).Highest == ActivityState.Failed
            && new PendingActivity(Completed: 3).Highest == ActivityState.CompletedUnread,
            "The bell counts all three states and uses the highest-priority badge");
    }

    private void CheckUiActivity()
    {
        UiActivity.Action Classify(string name = "", string id = "", string help = "", string status = "", string css = "") =>
            UiActivity.ClassifyControl(name, id, help, status, css);

        Check(new[] { "Stop", "Stop generating (Esc)", "Cancel generation", "Abort request", "Interrupt task", "Terminate current run",
            "停止", "取消生成", "中断回复", "终止当前任务" }.All(value => Classify(help: value) == UiActivity.Action.Stop)
            && Classify(name: new string('x', 121), status: "Stop responding") == UiActivity.Action.Stop,
            "UIA recognizes English and Chinese stop variants in HelpText and ItemStatus");
        Check(new[] { "Cancel", "Abort", "Terminate", "取消", "中断", "终止" }
                .All(value => Classify(value) == UiActivity.Action.ComposerStop)
            && Classify("Cancel upload") == UiActivity.Action.None && Classify("Stop recording") == UiActivity.Action.None
            && Classify("Cancel", id: "chat-cancel-button") == UiActivity.Action.Stop
            && Classify(css: "icon composer__stop-button square") == UiActivity.Action.Stop,
            "Short cancellation labels require composer context or an explicit chat action ID");
        Check(new[] { "Send", "Send a message", "Submit prompt (Enter)", "发送", "发送提示词", "提交请求" }
                .All(value => Classify(status: value) == UiActivity.Action.Send)
            && Classify(id: "composer-submit-button") == UiActivity.Action.Send
            && Classify(help: "停止", id: "composer-submit-button") == UiActivity.Action.Stop
            && Classify("Send feedback") == UiActivity.Action.None,
            "UIA recognizes send variants and a stop tooltip overrides a reused send ID");

        using var host = new HwndSource(new HwndSourceParameters("AI Switcher UIA fixture")
        {
            Width = 320, Height = 180, WindowStyle = unchecked((int)0x90000000), ExtendedWindowStyle = 0x08000080
        });
        var panel = new Wpf.StackPanel();
        var cancel = new Wpf.Button { Content = "取消" };
        var send = new ProbeButton(AutomationControlType.SplitButton) { Height = 28, IsEnabled = false };
        AutomationProperties.SetHelpText(send, "发送 (Enter)");
        var composer = new Wpf.GroupBox { Content = send };
        AutomationProperties.SetAutomationId(composer, "chat-composer");
        panel.Children.Add(cancel);
        panel.Children.Add(composer);
        host.RootVisual = panel;
        var window = new WindowInfo(host.Handle, (uint)Environment.ProcessId, "fixture", "", "", "", "");

        ActivityState Probe()
        {
            panel.UpdateLayout();
            var frame = new DispatcherFrame();
            var task = Task.Run(() => UiActivity.Probe(window)).WaitAsync(TimeSpan.FromSeconds(5));
            _ = task.ContinueWith(_ => { host.Dispatcher.InvokeAsync(() => frame.Continue = false); }, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            return task.GetAwaiter().GetResult().State;
        }

        Check(Probe() == ActivityState.Idle, "UIA sees a disabled split-button send tooltip and ignores a standalone cancel");
        panel.Children.Remove(cancel);
        composer.Content = cancel;
        Check(Probe() == ActivityState.Working, "UIA treats short cancel as Working inside the chat composer");
        cancel.IsEnabled = false;
        Check(Probe() == ActivityState.Unknown, "UIA ignores disabled stop controls");
        var stop = new ProbeButton(AutomationControlType.Custom) { Height = 28 };
        AutomationProperties.SetHelpText(stop, "Stop generating");
        composer.Content = stop;
        Check(Probe() == ActivityState.Working, "UIA reads an unnamed custom stop control through HelpText");
        var approval = new ProbeButton(AutomationControlType.Hyperlink) { Height = 28 };
        AutomationProperties.SetItemStatus(approval, "允许一次");
        panel.Children.Add(approval);
        Check(Probe() == ActivityState.Waiting, "An Invoke-enabled control with approval ItemStatus takes priority over Working");
        approval.Visibility = System.Windows.Visibility.Collapsed;
        composer.Content = send;
        Check(Probe() == ActivityState.Idle, "UIA returns to Idle after the stop is removed and approval is hidden");
    }

    private sealed class ProbeButton(AutomationControlType kind) : Wpf.Button
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new ProbePeer(this, kind);

        private sealed class ProbePeer(ProbeButton owner, AutomationControlType kind) : ButtonAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => kind;
        }
    }

    private void CheckAntigravityActivity(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "antigravity-fixture.db");
        Check(AntigravityActivity.ReadSummary(path) == ActivityState.Unknown && !File.Exists(path),
            "Antigravity fallback leaves a missing database untouched");
        if (sqlite3_open_v2(path, out var database, 6, IntPtr.Zero) != 0) throw new InvalidOperationException("Fixture database could not open.");
        try
        {
            void Sql(string sql)
            {
                if (sqlite3_exec(database, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                    throw new InvalidOperationException("Fixture SQL failed.");
            }
            Sql("""
                PRAGMA journal_mode=WAL;
                CREATE TABLE conversation_summaries (status TEXT, not_fully_idle NUMERIC, killed NUMERIC, last_modified_time DATETIME);
                INSERT INTO conversation_summaries VALUES
                    ('CASCADE_RUN_STATUS_RUNNING', 1, 0, datetime('now', '-4 minutes')),
                    ('CASCADE_RUN_STATUS_RUNNING', 1, 1, datetime('now')),
                    ('CASCADE_RUN_STATUS_RUNNING', 0, 0, datetime('now')),
                    ('CASCADE_RUN_STATUS_RUNNING', 1, 0, datetime('now', '+1 hour'));
                """);
            Check(AntigravityActivity.ReadSummary(path) == ActivityState.Unknown,
                "Antigravity ignores stale, killed, inconsistent and future runs");
            Sql("""
                INSERT INTO conversation_summaries VALUES
                    ('CASCADE_RUN_STATUS_RUNNING', 1, 0, strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '-10 seconds')),
                    ('CASCADE_RUN_STATUS_IDLE', 0, 0, datetime('now'));
                """);
            Check(AntigravityActivity.ReadSummary(path) == ActivityState.Working,
                "Antigravity reads a live WAL and prioritizes recent running conversations");
            Sql("UPDATE conversation_summaries SET status = 'CASCADE_RUN_STATUS_IDLE', not_fully_idle = 0 WHERE last_modified_time LIKE '%+00:00';");
            Check(AntigravityActivity.ReadSummary(path) == ActivityState.Idle, "Antigravity returns to Idle when the recent run ends");
        }
        finally { sqlite3_close(database); }
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out IntPtr database, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr context, IntPtr error);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr database);

    private void CheckFailureProbe()
    {
        var retry = new Rect(18, 55, 130, 28);
        var message = new Rect(18, 26, 235, 24);
        var elsewhere = new Rect(260, 135, 235, 24);
        Check(UiActivity.IsRetryButton("Try again") && UiActivity.IsRetryButton("Retry")
            && UiActivity.IsRetryButton("重试") && UiActivity.IsRetryButton("重新尝试")
            && !UiActivity.IsRetryButton("Regenerate") && !UiActivity.IsRetryButton("重新生成"),
            "Only dedicated retry buttons supply failure evidence");
        Check(UiActivity.IsFailureMessage("Something went wrong", "text", false, message, [retry])
            && UiActivity.IsFailureMessage("请求失败", "text", false, message, [retry])
            && UiActivity.IsFailureMessage("Failed", "text", false, message, [retry]),
            "A visible and explicit error message near a retry button marks a failure");
        Check(!UiActivity.IsFailureMessage("Something went wrong", "text", false, message, [])
            && !UiActivity.IsFailureMessage("Something went wrong", "text", false, elsewhere, [retry])
            && !UiActivity.IsFailureMessage("Something went wrong", "text", true, message, [retry])
            && !UiActivity.IsFailureMessage("Error handling examples", "text", false, message, [retry]),
            "Retry detection excludes hidden, unrelated and non-error text");
        Check(UiActivity.IsFailureMessage("网络错误，请重试", "alert", false, message, [])
            && !UiActivity.IsFailureMessage("网络错误，请重试", "alert", true, message, [])
            && !UiActivity.IsFailureMessage("Error handling examples", "alert", false, message, []),
            "Alert roles require visible text with explicit error wording");
    }

    private void CheckGeometry()
    {
        var work = new Rectangle(2560, -401, 1441, 2459);
        var (top, bottom) = WindowMover.Split(work, SplitMode.TopBottom);
        var (left, right) = WindowMover.Split(work, SplitMode.LeftRight);
        Check(top == new Rectangle(2560, -401, 1441, 1229) && top.Bottom == bottom.Top
            && bottom.Bottom == work.Bottom && Rectangle.Union(top, bottom) == work, "Vertical split covers odd-sized usable work area exactly");
        Check(left == new Rectangle(2560, -401, 720, 2459) && left.Right == right.Left
            && right.Right == work.Right && Rectangle.Union(left, right) == work, "Horizontal split covers work area without crossing the AppBar edge");
    }

    private void CheckSplitMonitors()
    {
        var landscape = new MonitorInfo(new IntPtr(1), "left", new(-2560, 0, 2560, 1440),
            new(-2560, 0, 2560, 1400), true, 96);
        var portrait = new MonitorInfo(new IntPtr(2), "right", new(0, -200, 1440, 2560),
            new(0, -200, 1440, 2520), false, 96);
        MonitorInfo[] monitors = [portrait, landscape];
        var bar = new Rectangle(portrait.WorkArea.Left, portrait.WorkArea.Bottom - 54, portrait.WorkArea.Width, 54);

        var leftRight = DockForm.SelectMonitor(monitors, "", SplitMode.LeftRight);
        Check(leftRight == landscape && DockForm.WorkArea(leftRight, bar) == landscape.WorkArea,
            "Left/right uses the left landscape monitor's work area");

        var topBottom = DockForm.SelectMonitor(monitors, "", SplitMode.TopBottom);
        var portraitWork = DockForm.WorkArea(topBottom, bar);
        Check(topBottom == portrait && portraitWork.Bottom == bar.Top
            && DockForm.WorkArea(portrait with { WorkArea = portraitWork }, bar) == portraitWork,
            "Top/bottom uses the right portrait monitor and avoids the AppBar exactly once");

        Check(DockForm.SelectMonitor(monitors, landscape.Device, SplitMode.TopBottom) == landscape
            && DockForm.SelectMonitor(monitors, landscape.Device, SplitMode.LeftRight) == landscape,
            "A configured toolbar monitor is used when there is no other landscape monitor");

        var square = new MonitorInfo(new IntPtr(3), "square", new(-3660, 0, 1100, 1100),
            new(-3660, 0, 1100, 1060), false, 96);
        Check(DockForm.SelectMonitor([.. monitors, square], "", SplitMode.LeftRight) == square,
            "Left/right picks the leftmost landscape candidate and includes square displays");

        var sameLeft = square with { Bounds = new(landscape.Bounds.Left, -1100, 1100, 1100) };
        Check(DockForm.SelectMonitor([sameLeft, .. monitors], "", SplitMode.LeftRight) == landscape,
            "Left/right prefers the primary landscape display when left edges tie");

        var singleBar = new Rectangle(landscape.WorkArea.Left, landscape.WorkArea.Bottom - 54, landscape.WorkArea.Width, 54);
        var singleLeftRight = DockForm.SelectMonitor([landscape], "", SplitMode.LeftRight);
        Check(singleLeftRight == landscape
            && DockForm.SelectMonitor([landscape], "", SplitMode.TopBottom) == landscape
            && DockForm.WorkArea(singleLeftRight, singleBar).Bottom == singleBar.Top,
            "Both split modes fall back to the only display and respect its AppBar");
    }

    private void CheckDelivery()
    {
        var text = new DataObject(DataFormats.UnicodeText, "这是测试");
        string[] files = [@"D:\样例\图像.png", @"D:\样例\笔记.txt"];
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, false, files);
        data.SetData(DataFormats.UnicodeText, false, "ignored when files are present");
        Check(ContextPayload.Accepts(text) && ContextPayload.FromDrop(text)?.Text == "这是测试"
            && ContextPayload.FromDrop(text)?.Files.Length == 0, "Drag captures Unicode text as a paste-only payload");
        Check(ContextPayload.Accepts(data) && ContextPayload.FromDrop(data)?.Files.SequenceEqual(files) == true
            && ContextPayload.FromDrop(data)?.Text == null, "File drag keeps all filenames and takes precedence over text");
        Check(!ContextPayload.Accepts(new DataObject(DataFormats.Html, "<p>x</p>")) && ContextPayload.FromDrop(null) == null,
            "Unsupported drag formats do not produce payloads");
        (string Id, bool Open)[] slots = [("a", true), ("b", false), ("c", true)];
        Check(ContextDelivery.SelectedSlots(null, slots).SequenceEqual(["a", "c"])
            && ContextDelivery.SelectedSlots(["b", "old", "a"], slots).SequenceEqual(["a", "b"])
            && ContextDelivery.SelectedSlots([], slots).Count == 0, "Broadcast defaults to open slots and remembers explicit choices in slot order");
        var missing = new WindowInfo(IntPtr.Zero, 0, "", "", "", "", "");
        using var cancellation = new CancellationTokenSource();
        Check(!ContextDelivery.Paste(missing, new ContextPayload("Never pasted", []), true, cancellation.Token).GetAwaiter().GetResult(),
            "Delivery refuses to paste or send when the target cannot own foreground focus");
    }

    private void CheckPlacement()
    {
        var monitor = Native.Monitors().First();
        using var window = new Form { Text = "AI Switcher placement fixture", ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(monitor.WorkArea.X + 80,
                monitor.WorkArea.Y + 100, 490, 345) };
        window.Show();
        var info = new WindowInfo(window.Handle, (uint)Environment.ProcessId, "fixture", "", "", window.Text, "");
        var original = Native.Frame(window.Handle);
        var work = new Rectangle(monitor.WorkArea.X + 130, monitor.WorkArea.Y + 140, 600, 410);
        var (top, bottom) = WindowMover.Split(work, SplitMode.TopBottom);
        var mover = new WindowMover();
        Check(AwaitUi(mover.Place(info, top, false, work)) && FrameNear(Native.Frame(window.Handle), top),
            "Native placement fits a real WinForms window inside the upper pane");
        window.MinimumSize = new Size(300, 300);
        bool fits = AwaitUi(mover.Place(info, bottom, false, work));
        Check(!fits && Native.Frame(window.Handle).Bottom <= work.Bottom + 2,
            "A real minimum-size window is kept above the AppBar boundary");
        window.MinimumSize = Size.Empty;
        Check(mover.RestoreOriginals() == 1 && FrameNear(Native.Frame(window.Handle), original),
            "Native placement snapshot restores an actual window");
    }

    private static bool FrameNear(Rectangle actual, Rectangle expected) => Math.Abs(actual.Left - expected.Left) < 12
        && Math.Abs(actual.Top - expected.Top) < 12 && Math.Abs(actual.Width - expected.Width) < 12
        && Math.Abs(actual.Height - expected.Height) < 12;

    private static T AwaitUi<T>(Task<T> task)
    {
        while (!task.IsCompleted)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        return task.GetAwaiter().GetResult();
    }

    private void CheckHoverTip()
    {
        var work = Screen.PrimaryScreen!.WorkingArea;
        using var owner = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(work.Left, work.Top + work.Height / 2, 360, 120)
        };
        var anchor = new Button { Bounds = new Rectangle(150, 65, 36, 28) };
        owner.Controls.Add(anchor);
        owner.Show();

        using var tip = new HoverTipPopup();
        tip.ShowFor(anchor, "ChatGPT · Ctrl+Alt+2\n待确认：需要授权");
        Native.GetWindowRect(tip.Handle, out var frame);
        var style = Native.GetWindowLongPtr(tip.Handle, Native.GWL_EXSTYLE).ToInt64();
        const int tipStyle = Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW
            | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
        Check(tip.Visible && tip.Region == null && (style & tipStyle) == tipStyle && Native.GetForegroundWindow() != tip.Handle,
            "Hover tip uses a visible click-through layered window without taking focus");
        int Px(int value) => (int)Math.Round(value * anchor.DeviceDpi / 96f);
        int center = anchor.PointToScreen(new Point(anchor.Width / 2, 0)).X;
        Check(frame.Bottom - Px(12) == owner.Top - Px(5) && frame.Left + (frame.Right - frame.Left) / 2 == center,
            "Hover tip centers above the toolbar even when the anchor is on its second row");

        anchor.Left = 8;
        tip.ShowFor(anchor, new string('宽', work.Width));
        Native.GetWindowRect(tip.Handle, out frame);
        Check(tip.Visible && frame.Left == work.Left && frame.Right <= work.Right
            && frame.Bottom - Px(12) == owner.Top - Px(5),
            "A visible hover tip stays inside the horizontal work area after an oversized update");
    }

    private void CheckDialogs()
    {
        var apps = Settings.Defaults();
        using var manager = new SlotManagerForm(apps, Native.Monitors().First());
        manager.Show();
        var controls = Children(manager).ToArray();
        Button Button(string text) => controls.OfType<Button>().Single(button => button.Text == text);
        Button("新增空白槽位").PerformClick();
        var editor = controls.OfType<TextBox>().ToDictionary(field => field.AccessibleName!);
        editor["显示名称"].Text = "测试 AI";
        editor["进程名"].Text = "Fixture";
        editor["主题色"].Text = "#4268B8";
        Button("上移").PerformClick();
        Check(manager.Slots[4].Name == "测试 AI" && manager.Slots[4].ProcessName == "Fixture"
            && manager.Slots[4].ThemeColor == "#4268B8", "Slot manager adds, edits and reorders through its controls");
        Button("下移").PerformClick();
        Button("删除").PerformClick();
        Check(manager.Slots.Select(app => app.Id).SequenceEqual(apps.Select(app => app.Id))
            && apps.Count == 5, "Slot manager deletes the chosen slot and preserves the input settings until saved");
        Button("删除").PerformClick();
        Button("重置为默认 5 个").PerformClick();
        Check(manager.Slots.Select(app => app.Id).SequenceEqual(apps.Select(app => app.Id)), "Slot manager resets the original five slots");
        manager.Close();

        using var broadcast = new BroadcastForm(apps.Select((app, index) => (app, index < 2)).ToArray(),
            null, true, new Point(934, 800), new Rectangle(0, 0, 1000, 810));
        broadcast.Show();
        int gap = (int)Math.Round(8 * broadcast.DeviceDpi / 96f);
        Check(broadcast.Bottom == 800 - gap && broadcast.Right == 934 && broadcast.Region == null,
            "Broadcast keeps a DPI-scaled gap above the toolbar without clipping the window");
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            Check(Native.DwmGetWindowAttributeInt(broadcast.Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE,
                    out int corner, sizeof(int)) == 0 && corner == Native.DWMWCP_ROUND
                && Native.DwmGetWindowAttributeInt(broadcast.Handle, Native.DWMWA_NCRENDERING_ENABLED,
                    out int rendering, sizeof(int)) == 0 && rendering != 0,
                "Broadcast enables native Windows 11 frame rendering and round corners");

        var dialogControls = Children(broadcast).ToArray();
        var send = dialogControls.OfType<Button>().Single(button => button.Text.StartsWith("执行"));
        var prompt = dialogControls.OfType<TextBox>().Single();
        bool emptyDisabled = !send.Enabled;
        prompt.Text = "群问测试";
        Check(emptyDisabled && send.Enabled && broadcast.AutoSend && broadcast.SelectedSlots.SequenceEqual(["antigravity", "codex"]),
            "Broadcast controls validate the prompt and show selected open AI with auto-send enabled");
    }

    private static IEnumerable<Control> Children(Control control) =>
        control.Controls.Cast<Control>().SelectMany(child => Children(child).Prepend(child));

    private void CheckSpotlight(string directory)
    {
        var now = DateTimeOffset.UtcNow;
        AppEntry[] candidates = [
            new("VSCodium", AppSource.StartMenu), new("Visual Studio Code", AppSource.StartMenu),
            new("Tool VSC", AppSource.StartMenu), new("Version Scope", AppSource.StartMenu),
            new("DeepSeek Harness", AppSource.Slot), new("Antigravity", AppSource.Slot), new("Notepad", AppSource.Shell)
        ];
        var usage = new Dictionary<string, SpotlightUsage> { [candidates[3].Key] = new(500, now) };
        Check(AppCatalog.Rank(candidates, "vSc", usage, now).SequenceEqual(candidates.Take(4))
            && AppCatalog.MatchTier("DeepSeek Harness", "ds") == 3
            && AppCatalog.MatchTier("Antigravity", "ag") == 1 && AppCatalog.MatchTier("Notepad", "np") == 1,
            "Spotlight ranks prefix, initials, substring and subsequence matches in order");
        Check(AppCatalog.Rank(candidates, "vs", usage, now)[1] == candidates[3]
            && AppCatalog.Rank(candidates, "", usage, now).Length == 0
            && AppCatalog.Rank(candidates, "", usage, now, true).SequenceEqual([candidates[3]]),
            "Spotlight boosts frequent results within the same tier and expands recents only on request");

        AppEntry[] entries = AppCatalog.Deduplicate([
            new("ChatGPT", AppSource.Shell, AppId: "test.chat!App", ShellPath: "shell:AppsFolder\\test.chat!App"),
            new("AI Chat Shortcut", AppSource.StartMenu, @"C:\Apps\Chat.exe", @"C:\Links\Chat.lnk", "TEST.CHAT!App"),
            new("Chat Alternate", AppSource.Desktop, @"c:\apps\chat.exe"),
            new("Chat GPT", AppSource.Slot, SlotId: "chat"),
            new("Browser One", AppSource.Desktop, @"C:\Apps\Browser.exe", Arguments: "--app-id=one"),
            new("Browser Two", AppSource.Desktop, @"C:\Apps\Browser.exe", Arguments: "--app-id=two"),
            new("Uninstall Chat", AppSource.StartMenu), new("卸载 Browser", AppSource.Desktop),
            new("Chat Help", AppSource.StartMenu), new("Setup Cleanup", AppSource.StartMenu, @"C:\Apps\unins001.exe")
        ]);
        Check(entries.Length == 3 && entries.Single(app => app.Name == "ChatGPT") is
            { TargetPath: @"C:\Apps\Chat.exe", ShortcutPath: @"C:\Links\Chat.lnk", SlotId: "chat", Source: AppSource.Shell },
            "Spotlight merges app IDs, executable paths and normalized names, keeping independent browser apps");
        Check(entries.All(app => !AppCatalog.IsUtility(app.Name))
            && new[] { "Uninstall A", "卸载测试", "工具使用说明", "readme", "手册 Help" }.All(AppCatalog.IsUtility),
            "Spotlight excludes uninstall and documentation entries in both languages");

        var chord = new SpotlightChord();
        var open = SpotlightChord.Result.Open;
        var pass = SpotlightChord.Result.Pass;
        var consume = SpotlightChord.Result.Consume;
        Check(chord.Update(Keys.LWin, true, true) == pass && chord.Update(Keys.Space, true, true) == open
            && chord.Update(Keys.Space, true, true) == consume && chord.Update(Keys.LWin, false, false) == pass
            && chord.Update(Keys.Space, false, false) == consume && chord.Update(Keys.Space, true, true) == pass,
            "Spotlight consumes the initial chord, repeat and matching keyup even when Windows is released first");
        chord = new SpotlightChord();
        chord.Update(Keys.RWin, true, true);
        chord.Update(Keys.RControlKey, true, true);
        Check(chord.Update(Keys.Space, true, true) == pass && chord.Update(Keys.Space, false, true) == pass
            && chord.Update(Keys.RControlKey, false, true) == pass && chord.Update(Keys.Space, true, false) == pass
            && chord.Update(Keys.Space, false, true) == pass && chord.Update(Keys.Space, true, true) == open,
            "Spotlight respects right Windows, extra modifiers and the disabled preference");

        var shell = SpotlightShell.RunAsync(() => SpotlightShell.Apps(CancellationToken.None).ToArray()).GetAwaiter().GetResult();
        Check(shell.Length > 0 && shell.Any(app => app.AppId.Length > 0 && app.Name.Length > 0),
            "The real Windows AppsFolder returns display names and AppUserModel IDs through COM");
        string executable = Environment.ProcessPath!;
        var iconEntry = new AppEntry("Fixture", AppSource.Desktop, executable);
        Check(SpotlightShell.RunAsync(() => SpotlightShell.LoadIcon(iconEntry, 48)).GetAwaiter().GetResult() is { Length: > 0 },
            "Spotlight extracts a real executable icon on the Shell worker");
        var systemApps = shell.Where(app => app.AppId.StartsWith("Microsoft.WindowsCalculator_", StringComparison.OrdinalIgnoreCase)
            || app.AppId.StartsWith("Microsoft.WindowsNotepad_", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (systemApps.Length == 2)
        {
            var icons = SpotlightShell.RunAsync(() => systemApps.Select(app => SpotlightShell.LoadIcon(app, 48)).ToArray())
                .GetAwaiter().GetResult();
            Check(icons[0] is { Length: > 0 } first && icons[1] is { Length: > 0 } second && !first.SequenceEqual(second),
                "Spotlight retains AppsFolder identities and extracts distinct icons for packaged applications");
        }

        var store = new SettingsStore(directory);
        using (var catalog = new AppCatalog(store))
        {
            catalog.RecordLaunch(candidates[0]);
            catalog.RecordLaunch(candidates[0]);
            var persisted = JsonSerializer.Deserialize<Dictionary<string, SpotlightUsage>>(
                File.ReadAllText(Path.Combine(directory, "spotlight-usage.json")), SettingsStore.JsonOptions);
            Check(persisted?[candidates[0].Key].Count == 2, "Launching an app persists its UTF-8 use count");
        }

        var rows = Enumerable.Range(1, 11).Select(i => iconEntry with { Name = $"应用 {i:00} · A very long name for a result that must stay inside its row" }).ToArray();
        AppEntry? launched = null;
        using var spotlight = new SpotlightForm((query, recent) => recent || query.Length > 0 ? rows : [],
            (app, _) => launched = app, (_, ex) => throw ex);
        spotlight.ShowSearch();
        var input = Children(spotlight).OfType<TextBox>().Single();
        int Px(float n) => (int)Math.Round(n * spotlight.DeviceDpi / 96f);
        bool Key(Keys key)
        {
            var msg = Message.Create(input.Handle, 0x100, (IntPtr)key, IntPtr.Zero);
            return input.PreProcessMessage(ref msg);
        }
        void Pump()
        {
            var until = Environment.TickCount64 + 300;
            while (Environment.TickCount64 < until) { Application.DoEvents(); Thread.Sleep(10); }
        }
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        var expectedBar = new Size(Math.Min(Px(640), work.Width - Px(12)), Px(60));
        Check(spotlight.ClientSize == expectedBar && spotlight.Region == null
            && spotlight.ClientRectangle.Contains(input.Bounds) && input.AccessibleName == "Spotlight 搜索",
            $"Spotlight opens as a 640 by 60 DPI-scaled search bar with no Region clipping ({spotlight.ClientSize}; expected {expectedBar})");
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            Check(Native.DwmGetWindowAttributeInt(spotlight.Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE,
                out int corner, sizeof(int)) == 0 && corner == Native.DWMWCP_ROUND,
                "Spotlight requests native Windows 11 rounded corners");
        bool expanded = Key(Keys.Down);
        Pump();
        int expectedRows = Math.Clamp((work.Bottom - spotlight.Top - Px(60) - 1 - Px(32) - Px(4)) / Px(48), 1, 8);
        Check(expanded && spotlight.ClientSize.Height == Px(60) + 1 + expectedRows * Px(48) + Px(32)
            && work.Contains(spotlight.Bounds), "Down expands recents, capped at eight complete rows within the work area");
        using var image = Render(spotlight);
        Check(image.GetPixel(Px(12), Px(60) + Px(24)).ToArgb()
            != image.GetPixel(Px(12), Px(60) + Px(72)).ToArgb(),
            "Spotlight draws a selection capsule distinct from the adjacent result");
        for (int i = 0; i < 9; i++) Key(Keys.Down);
        Check(Key(Keys.Enter) && !spotlight.Visible && launched == rows[9],
            "The keyboard scrolls beyond the visible rows and opens the selected app");
        spotlight.ShowSearch();
        input.Text = "app";
        Pump();
        Check(Key(Keys.Escape) && !spotlight.Visible, "Escape hides Spotlight");

    }

    private void CheckPinyinAndCalculator()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(936);
        var levelOne = new StringBuilder();
        for (int row = 0xb0; row <= 0xd7; row++)
            for (int col = 0xa1; col <= (row == 0xd7 ? 0xf9 : 0xfe); col++)
                levelOne.Append(encoding.GetString([(byte)row, (byte)col]));
        var keys = PinyinIndex.Keys(levelOne.ToString());
        Check(keys.Initials.Length == 3755 && keys.Initials.All(char.IsAsciiLetter) && keys.Full.All(char.IsAsciiLetter),
            "Every one of the 3755 GB2312 Level-1 characters has a full pinyin reading and an initial");

        AppEntry[] apps = [new("微信", AppSource.Desktop), new("计算器", AppSource.Shell), new("网易云音乐", AppSource.Desktop),
            new("截图工具", AppSource.Shell), new("设置", AppSource.Shell), new("Visual Studio 计算器", AppSource.Desktop),
            new("微软拼音 DevTools", AppSource.Desktop), new("360 安全卫士", AppSource.Desktop)];
        foreach (var (query, title) in new[] { ("wx", "微信"), ("jsq", "计算器"), ("wyy", "网易云音乐"), ("jt", "截图工具"),
            ("sz", "设置"), ("weixin", "微信"), ("wangyiyunyinyue", "网易云音乐"), ("vsjsq", "Visual Studio 计算器"),
            ("微软pydev", "微软拼音 DevTools"), ("360", "360 安全卫士") })
            Check(AppCatalog.Rank(apps, query, null, DateTimeOffset.UtcNow).FirstOrDefault()?.Name == title,
                $"Spotlight ranks {title} first for {query}");

        foreach (var (input, expected) in new[] { ("1280*0.85", "1088"), ("365/12", "30.4166666666667"), ("2^10", "1024"),
            ("(100+25)*4", "500"), ("sqrt(144)", "12"), ("（１２＋６）×３÷２－２", "25"), ("7 % 4 + .5", "3.5"),
            ("2^3^2", "512"), ("-2^2+2^-2", "-3.75"), ("--2 + +3", "5"), ("abs(-5)+round(2.5)+floor(1.8)+ceil(1.1)", "11"),
            ("sin(pi/2)+cos(0)+tan(0)+log(100)+ln(e)", "5") })
            Check(SpotlightCalculator.TryEvaluate(input, out string value) && value == expected, $"Calculator evaluates {input} to {expected}");
        Check(new[] { "360", "-360", "+360", "(360)", "３６０", "3.60", "pi", "2**5", "2 +", "sqrt(-1)", "1/0", "0%0", "1e3",
            "log(0)", "2^1024", "sin(0)foo", "round(1, 2)", "1+\ud800", new string('(', 260) }.All(input =>
                !SpotlightCalculator.TryEvaluate(input, out string value) && value.Length == 0),
            "Calculator leaves bare numbers and invalid, nonfinite or oversized expressions in search without a result");
    }

    private void CheckWindowSearch(string directory)
    {
        string state = Path.Combine(directory, "catalog-windows.json");
        File.Delete(state);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(CoreChecks).Assembly.Location);
        start.ArgumentList.Add("catalog");
        start.ArgumentList.Add(state);
        using var process = Process.Start(start)!;
        long[] handles = [];
        try
        {
            long until = Environment.TickCount64 + 5000;
            while (!File.Exists(state) && !process.HasExited && Environment.TickCount64 < until) Pump(30);
            if (File.Exists(state)) handles = JsonSerializer.Deserialize<long[]>(File.ReadAllText(state)) ?? [];
            var windows = WindowCatalog.Enumerate();
            var matches = windows.Where(window => window.ProcessId == process.Id).ToArray();
            Check(handles.Length == 6 && matches.Select(window => window.Handle.ToInt64()).Order()
                .SequenceEqual(handles.Take(2).Order()) && windows.All(window => window.ProcessId != Environment.ProcessId),
                "The actual window catalog includes visible and minimized apps and excludes self, tools, owned, hidden and untitled windows");
            if (matches.Length != 2) return;

            var rows = AppCatalog.OpenWindows(matches);
            var now = DateTimeOffset.UtcNow;
            AppEntry[] apps = [.. rows, new("微信", AppSource.Desktop)];
            var wechat = rows.Single(app => app.Name.StartsWith("微信", StringComparison.Ordinal));
            var calculator = rows.Single(app => app.Name.StartsWith("计算器", StringComparison.Ordinal));
            Check(AppCatalog.Rank(apps, "wx", null, now).FirstOrDefault() == wechat
                && AppCatalog.Rank(apps, "jisuanqi", null, now).FirstOrDefault() == calculator
                && AppCatalog.Rank(rows, "aiswfixture", null, now).Length == 2 && wechat.Label.StartsWith("窗口 · "),
                "Open windows match pinyin and fuzzy process names and are preferred over launching an equally relevant app");
            var icon = SpotlightShell.RunAsync(() => SpotlightShell.LoadIcon(wechat, 48)).GetAwaiter().GetResult();
            Check(icon is { Length: > 0 }, "Window rows obtain a real icon through their HWND");

            WindowInfo? opened = null;
            string? copied = null;
            bool competingRow = false;
            using var spotlight = new SpotlightForm((query, _) => competingRow ? [wechat] : AppCatalog.Rank(apps, query, null, now),
                (app, _) => opened = app.Window, (_, ex) => throw ex, value => copied = value);
            DockTheme.Apply("dark");
            try
            {
                spotlight.ShowSearch();
                var input = Children(spotlight).OfType<TextBox>().Single();
                bool Enter()
                {
                    var msg = Message.Create(input.Handle, 0x100, (IntPtr)Keys.Enter, IntPtr.Zero);
                    return input.PreProcessMessage(ref msg);
                }
                input.Text = "wx";
                Pump(350);
                using var windowImage = Render(spotlight);
                Check(input.BackColor == DockTheme.Panel && windowImage.GetPixel(4, windowImage.Height / 2).ToArgb() == DockTheme.Panel.ToArgb(),
                    "Dark Spotlight paints the input and results canvas with its dark palette");
                Check(Enter() && opened == wechat.Window && !spotlight.Visible, "Selecting a window row dispatches its HWND and hides Spotlight");
                var minimized = calculator.Window!;
                bool wasMinimized = Native.IsIconic(minimized.Handle);
                _ = AwaitUi(WindowMover.Activate(minimized));
                Check(wasMinimized && !Native.IsIconic(minimized.Handle), "The native window activation path restores a minimized app");

                spotlight.ShowSearch();
                input.Text = "1280*0.85";
                Pump(220);
                competingRow = true;
                spotlight.RefreshCatalog();
                var originalClipboard = Clipboard.GetDataObject();
                try
                {
                    Check(Enter() && copied == "1088" && Clipboard.GetText() == "1088" && !spotlight.Visible,
                        "The first Spotlight row copies only the computed number and hides the form");
                }
                finally
                {
                    if (copied != null && Clipboard.GetText() == copied)
                    {
                        if (originalClipboard == null) Clipboard.Clear();
                        else Clipboard.SetDataObject(originalClipboard, true);
                    }
                }
            }
            finally { DockTheme.Apply("light"); }
        }
        finally
        {
            if (!process.HasExited && handles.Length > 0) Native.PostMessage(new IntPtr(handles[0]), 0x10, IntPtr.Zero, IntPtr.Zero);
            if (!process.WaitForExit(2000)) { process.Kill(); process.WaitForExit(); }
            File.Delete(state);
        }
    }

    private void CheckSpotlightCommands()
    {
        const string query = "潮汐 & C# +/?";
        const string encoded = "%E6%BD%AE%E6%B1%90%20%26%20C%23%20%2B%2F%3F";
        foreach (var (prefix, title, url) in new[]
        {
            ("G", "Google 搜索", "https://www.google.com/search?q="),
            ("gH", "GitHub 搜索", "https://github.com/search?q="),
            ("BD", "百度搜索", "https://www.baidu.com/s?wd=")
        })
        {
            Check(SpotlightCommands.Parse(prefix + "  " + query + "  ") is { IsWeb: true } result
                && result.Title == title + "：" + query && result.Value == url + encoded && result.Label == "↵ 浏览器打开",
                $"{title} encodes Unicode, whitespace and reserved characters in the search URL");
        }
        Check(new[] { "", "g", "G ", "gh", "GH  ", "bd", "bd \t", "github", "google chrome", "g\tcode",
            "git hub", "locksmith", "sleep timer", "ipconfig", "env editor", "hostess", "settings backup", "环境" }
            .All(input => SpotlightCommands.Parse(input) == null),
            "Only a web prefix followed by a space and a query, or a complete command alias, triggers a command");

        foreach (var (action, names) in new (SpotlightAction, string[])[]
        {
            (SpotlightAction.Lock, ["LOCK", "锁屏", "sp", "suoping"]),
            (SpotlightAction.Sleep, ["sleep", "睡眠", "休眠", "xm", "shuimian", "xiumian", "sm"]),
            (SpotlightAction.Ip, ["IP", "本机ip", "ip地址", "benjiip", "bjip", "ipdizhi", "ipdz"]),
            (SpotlightAction.EnvironmentVariables, ["env", "环境变量", "hjbl", "huanjingbianliang"]),
            (SpotlightAction.Hosts, ["hosts", "host"]),
            (SpotlightAction.Settings, ["settings", "set", "系统设置", "xtsz", "xitongshezhi"])
        })
        {
            Check(names.All(name => SpotlightCommands.Parse(" " + name + " ", () => "192.168.1.42")?.Action == action),
                $"{action} matches the command, aliases and supported pinyin");
        }
        int reads = 0;
        string? ReadIp() => ++reads == 1 ? "192.168.1.42" : null;
        Check(SpotlightCommands.Parse("ip", ReadIp) is { Title: "本机 IP：192.168.1.42", Label: "↵ 复制 IP", Value: "192.168.1.42" }
            && SpotlightCommands.Parse("本机ip", ReadIp) is { Title: "本机 IP：暂无可用 IPv4", CanCopyIp: false }
            && reads == 2, "The IP row reads the current address on each match and handles an offline machine");
        string live = SpotlightCommands.Parse("ip")!.Value;
        Check(live.Length == 0 || System.Net.IPAddress.TryParse(live, out var address)
            && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(address),
            "The native network lookup returns a usable IPv4 or an empty result");
    }

    private void CheckProjects(string directory)
    {
        string root = Path.Combine(directory, "工作空间");
        string otherRoot = Path.Combine(directory, "其他工作空间");
        var names = new[] { "潮汐反演", "Alpha Project", "Alpine Data" };
        foreach (string name in names.Concat([".git", "node_modules", "BIN", "obj", "$RECYCLE.BIN", "隐藏目录"]))
            Directory.CreateDirectory(Path.Combine(root, name));
        Directory.CreateDirectory(Path.Combine(root, names[0], "二级目录"));
        Directory.CreateDirectory(Path.Combine(otherRoot, names[0]));
        string hidden = Path.Combine(root, "隐藏目录");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);

        var store = new SettingsStore(Path.Combine(directory, "project-settings"));
        Check(store.Load().ProjectRoots.Count == 0
            && JsonSerializer.Deserialize<Settings>("{}", SettingsStore.JsonOptions)!.ProjectRoots.Count == 0,
            "New and older settings initialize with no preset work roots");
        store.Save(new Settings { ProjectRoots = [root + Path.DirectorySeparatorChar, otherRoot, root.ToUpperInvariant()] });
        var settings = store.Load();
        Check(settings.ProjectRoots.SequenceEqual([root, otherRoot]) && settings.WithSlots(Settings.Defaults()).ProjectRoots.SequenceEqual(settings.ProjectRoots)
            && File.ReadAllText(store.SettingsPath, Encoding.UTF8).Contains("工作空间"),
            "Project roots round-trip in UTF-8, deduplicate and survive slot changes");

        var projects = ProjectCatalog.Scan(settings.ProjectRoots, CancellationToken.None, (_, ex) => throw ex);
        Check(projects.Select(project => project.Name).Order().SequenceEqual(names.Append(names[0]).Order())
            && projects.Select(project => project.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() == projects.Length
            && projects.All(project => project.Source == AppSource.Project && project.Label == "工作目录"),
            "The project scan indexes only visible first-level folders and keeps same-named projects in different roots");
        var now = DateTimeOffset.UtcNow;
        Check(new[] { "chaoxifanyan", "cxfy", "潮汐" }.All(query => AppCatalog.Rank(projects, query, null, now)[0].Name == names[0])
            && new[] { "ap", "apj" }.All(query => AppCatalog.Rank(projects, query, null, now)[0].Name == names[1]),
            "Project names use the existing Chinese, pinyin, English initials and fuzzy ranking");
        var alpha = projects.Single(project => project.Name == names[1]);
        var app = new AppEntry(alpha.Name, AppSource.StartMenu);
        var usage = new Dictionary<string, SpotlightUsage> { [app.Key] = new(2, now.AddDays(-1)), [alpha.Key] = new(8, now) };
        Check(AppCatalog.Rank([app, .. projects], alpha.Name, usage, now)[0] == alpha
            && AppCatalog.Rank([app, .. projects], "", usage, now, recent: true).SequenceEqual([alpha, app]),
            "Projects and apps share usage ranking and recents while retaining separate identities");
        using var catalog = new AppCatalog(store);
        Check(AwaitUi(catalog.RefreshAsync([], settings.ProjectRoots)) && catalog.Search("chaoxifanyan", false)
            .Count(project => project.Source == AppSource.Project) == 2, "The background Spotlight refresh includes both configured roots");
        catalog.RecordLaunch(alpha);
        using var reloaded = new AppCatalog(store);
        Check(AwaitUi(reloaded.RefreshAsync([], settings.ProjectRoots)) && reloaded.Search("", true).SequenceEqual([alpha]),
            "A project launch is persisted and restored as a recent result");
        settings.ProjectRoots.Clear();
        store.Save(settings);
        Check(store.Load().ProjectRoots.Count == 0 && AwaitUi(reloaded.RefreshAsync([], settings.ProjectRoots))
            && reloaded.Search("", true).Count == 0, "An explicit empty root list survives reload and refresh removes stale projects");

        string path = Path.Combine(root, "O'Brien 的 ‘计划’ & 数据");
        var terminal = ProjectCatalog.TerminalStart(path, useWindowsTerminal: true);
        var powershell = ProjectCatalog.TerminalStart(path, useWindowsTerminal: false);
        Check(terminal.FileName == "wt.exe" && terminal.UseShellExecute && terminal.ArgumentList.SequenceEqual(["-d", path]),
            "Windows Terminal receives the project directory as a single argument");
        Check(powershell.FileName == "powershell.exe" && powershell.UseShellExecute && powershell.ArgumentList.SequenceEqual(
            ["-NoExit", "-Command", "Set-Location -LiteralPath '" + Path.Combine(root, "O''Brien 的 ‘‘计划’’ & 数据") + "'"]),
            "PowerShell opens the literal project path with spaces, metacharacters and apostrophes escaped");
    }

    private void CheckSpotlightCommandRendering(string? preview)
    {
        var project = new AppEntry("潮汐反演", AppSource.Project, @"D:\样例\潮汐反演");
        var browser = new AppEntry("Google Chrome", AppSource.StartMenu);
        var other = new AppEntry("Fixture App", AppSource.StartMenu);
        bool competing = false;
        SpotlightCommand? command = null;
        (AppEntry? App, bool Terminal) opened = default;
        string? copied = null;
        using var spotlight = new SpotlightForm((query, _) => competing ? [other]
            : AppCatalog.Rank([project, browser], query, null, DateTimeOffset.UtcNow), (app, terminal) => opened = (app, terminal),
            (_, ex) => throw ex, value => copied = value, value => command = value,
            query => SpotlightCommands.Parse(query, () => "192.168.1.42"));
        spotlight.ShowSearch();
        var input = Children(spotlight).OfType<TextBox>().Single();
        int Px(float n) => (int)Math.Round(n * spotlight.DeviceDpi / 96f);
        bool Key(Keys key)
        {
            var message = Message.Create(input.Handle, 0x100, (IntPtr)key, IntPtr.Zero);
            return input.PreProcessMessage(ref message);
        }
        void ClickFirstRow() => typeof(SpotlightForm).GetMethod("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(spotlight, [new MouseEventArgs(MouseButtons.Left, 1, Px(100), Px(84), 0)]);
        Bitmap Capture(string query, Color tile, string name, string theme)
        {
            input.Text = query;
            Pump(155);
            var image = Render(spotlight);
            int top = Px(60) + 1;
            int iconY = top + (Px(48) - Px(28)) / 2;
            int iconX = Px(21);
            bool hasStroke = Enumerable.Range(iconX + Px(6), Px(16)).Any(x =>
                Enumerable.Range(iconY + Px(6), Px(16)).Any(y => image.GetPixel(x, y).ToArgb() != tile.ToArgb()));
            Check(spotlight.ClientSize.Height == top + Px(48) + Px(32) && input.BackColor == DockTheme.Panel
                && image.GetPixel(iconX + Px(3), iconY + Px(14)).ToArgb() == tile.ToArgb() && hasStroke,
                $"{theme} Spotlight paints the {name} with its themed vector icon");
            return image;
        }
        (string Query, string Name, int Light, int Dark)[] scenes =
        [
            ("gh WinForms 示例", "web search row", 0xdceaff, 0x30476a),
            ("env", "system command row", 0xede6fc, 0x473962),
            ("ip", "copy IP row", 0xede6fc, 0x473962),
            ("cxfy", "project shortcut row", 0xffefd4, 0x51402e)
        ];
        int gap = Px(12);
        int width = spotlight.ClientSize.Width;
        int height = Px(60) + 1 + Px(48) + Px(32);
        using var composite = preview == null ? null : new Bitmap(2 * width + 3 * gap, scenes.Length * height + (scenes.Length + 1) * gap);
        using var canvas = composite == null ? null : Graphics.FromImage(composite);
        canvas?.Clear(Color.FromArgb(161, 174, 193));
        try
        {
            foreach (string theme in new[] { "light", "dark" })
            {
                DockTheme.Apply(theme);
                for (int row = 0; row < scenes.Length; row++)
                {
                    var scene = scenes[row];
                    using var image = Capture(scene.Query, DockTheme.Tone(scene.Light, scene.Dark), scene.Name, theme);
                    canvas?.DrawImageUnscaled(image, DockTheme.IsDark ? width + 2 * gap : gap, row * (height + gap) + gap);
                }
            }
            if (preview != null) composite!.Save(preview, ImageFormat.Png);

            input.Text = "g";
            Check(Key(Keys.Enter) && opened == (browser, false) && command == null && !spotlight.Visible,
                "A bare web prefix still selects a normal matching app");
            spotlight.ShowSearch();
            competing = true;
            input.Text = "G 中文";
            Check(Key(Keys.Enter) && command is { Action: SpotlightAction.WebSearch, Title: "Google 搜索：中文" }
                && !spotlight.Visible, "A valid web search appears first immediately and Enter dispatches it");
            spotlight.ShowSearch();
            input.Text = "sp";
            Pump(155);
            ClickFirstRow();
            Check(command?.Action == SpotlightAction.Lock && !spotlight.Visible, "Clicking a system command dispatches it and dismisses Spotlight");
            competing = false;
            spotlight.ShowSearch();
            input.Text = "本机ip";
            var previousClipboard = Clipboard.GetDataObject();
            try
            {
                Check(Key(Keys.Enter) && copied == "192.168.1.42" && Clipboard.GetText() == copied && !spotlight.Visible,
                    "The IP action copies only the address, reports it and dismisses Spotlight");
            }
            finally
            {
                if (Clipboard.GetText() == copied)
                {
                    if (previousClipboard == null) Clipboard.Clear();
                    else Clipboard.SetDataObject(previousClipboard, true);
                }
            }
            spotlight.ShowSearch();
            input.Text = "cxfy";
            Check(Key(Keys.Control | Keys.Enter) && opened == (project, true) && !spotlight.Visible,
                "Ctrl+Enter on a project requests a terminal for that folder");
            spotlight.ShowSearch();
            ClickFirstRow();
            Check(opened == (project, false) && !spotlight.Visible, "Clicking a project requests Explorer for that folder");
            spotlight.ShowSearch();
            Check(Key(Keys.Enter) && opened == (project, false) && !spotlight.Visible, "Enter opens the selected project folder");
        }
        finally { DockTheme.Apply("light"); }
    }

    private void CheckToast()
    {
        var tracker = new ActivityTracker();
        ActivityState Transition(ActivityState state, bool foreground)
        {
            tracker.Update(new(state, "fixture", "", DateTime.UtcNow, 1, 1), foreground);
            return tracker.State;
        }
        var working = Transition(ActivityState.Working, false);
        var completed = Transition(ActivityState.Idle, false);
        Check(ActivityToast.ShouldShow(true, false, working, completed)
            && ActivityToast.ShouldShow(true, false, working, Transition(ActivityState.Waiting, false))
            && ActivityToast.ShouldShow(true, false, ActivityState.Waiting, Transition(ActivityState.Failed, false))
            && !ActivityToast.ShouldShow(false, false, working, completed) && !ActivityToast.ShouldShow(true, true, working, completed)
            && !ActivityToast.ShouldShow(true, false, completed, completed),
            "Only new background waiting, failed or completed states with notifications enabled trigger a toast");
        var dock = new MonitorInfo(IntPtr.Zero, "dock", new Rectangle(0, 0, 1080, 1920), new Rectangle(0, 0, 1080, 1880), false, 96);
        var left = new MonitorInfo(IntPtr.Zero, "left", new Rectangle(-2560, -120, 2560, 1440), new Rectangle(-2560, -120, 2560, 1400), true, 144);
        var right = new MonitorInfo(IntPtr.Zero, "right", new Rectangle(1080, 0, 1920, 1080), new Rectangle(1080, 0, 1920, 1040), false, 96);
        var card = ActivityToast.CardBounds(left);
        Check(ActivityToast.SelectMonitor([right, dock, left], dock) == left && ActivityToast.SelectMonitor([dock], dock) == dock
            && card == new Rectangle(-480, 1154, 456, 102), "Toast chooses the leftmost landscape work area and keeps a 16 px logical bottom-right inset");
        using var icon = SystemIcons.Information.ToBitmap();
        using var cardImage = ActivityToast.RenderCard("Claude 已完成", ActivityState.CompletedUnread, card.Size, left.Dpi, icon);
        using var failed = ActivityToast.RenderCard("Claude 任务失败", ActivityState.Failed, card.Size, left.Dpi, icon);
        Check(cardImage.GetPixel(0, 0).A == 0 && cardImage.GetPixel(16, 62).A is > 0 and < 255
            && cardImage.GetPixel(60, 35).A == 255 && !Same(cardImage, failed),
            "Toast renders transparent corners, a translucent shadow, an opaque card and distinct state accents");
        using var toast = new ActivityToast();
        var actual = Native.Monitors().First();
        var foreground = Native.GetForegroundWindow();
        string? opened = null;
        toast.Present("Claude", ActivityState.Waiting, actual, icon, () => opened = "Claude");
        Pump(230);
        int required = Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        long style = Native.GetWindowLongPtr(toast.Handle, Native.GWL_EXSTYLE).ToInt64();
        Native.GetWindowRect(toast.Handle, out var rect);
        var actualCard = ActivityToast.CardBounds(actual);
        int halo = (int)Math.Round(12 * actual.Dpi / 96f);
        Check(toast.Visible && toast.Region == null && (style & (required | Native.WS_EX_TRANSPARENT)) == required
            && Native.GetForegroundWindow() == foreground && rect.ToRectangle() == Rectangle.Inflate(actualCard, halo, halo),
            "Native toast is positioned as a per-pixel layered popup and preserves the foreground window while interactive");
        toast.Present("ChatGPT", ActivityState.Failed, actual, icon, () => opened = "ChatGPT");
        Pump(450);
        void TriggerMouse(string name, EventArgs args) => typeof(ActivityToast).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(toast, [args]);
        TriggerMouse("OnMouseEnter", EventArgs.Empty);
        Pump(3100);
        Check(toast.Visible, "A hovered toast remains visible beyond its three-second timeout");
        TriggerMouse("OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 20, 20, 0));
        Check(opened == "ChatGPT" && !toast.Visible, "A newer toast replaces its predecessor and a left click dispatches the newer slot");
        toast.Present("Claude", ActivityState.Failed, actual, icon, () => opened = "Claude");
        TriggerMouse("OnMouseUp", new MouseEventArgs(MouseButtons.Right, 1, 20, 20, 0));
        Check(opened == "ChatGPT" && !toast.Visible, "A right click closes an activity toast without switching slots");
    }

    private void CheckThemes(string directory)
    {
        var store = new SettingsStore(Path.Combine(directory, "themes"));
        var settings = store.Load();
        var older = JsonSerializer.Deserialize<Settings>("{\"Version\":2}", SettingsStore.JsonOptions)!;
        Check(settings.ThemeMode == "system" && settings.EnableLeftScreenToast && older.ThemeMode == "system" && older.EnableLeftScreenToast,
            "New and older settings follow Windows and enable the left-screen toast by default");
        settings.ThemeMode = "dark";
        settings.EnableLeftScreenToast = false;
        store.Save(settings);
        var loaded = store.Load();
        Check(loaded.ThemeMode == "dark" && !loaded.EnableLeftScreenToast && loaded.WithSlots(Settings.Defaults()).ThemeMode == "dark",
            "Theme and toast preferences survive saving, loading and slot changes");
        settings.ThemeMode = "UNRECOGNIZED";
        store.Save(settings);
        Check(store.Load().ThemeMode == "system" && DockTheme.ResolveDark("system", true) && !DockTheme.ResolveDark("system", false)
            && DockTheme.ResolveDark("dark", false) && !DockTheme.ResolveDark("light", true),
            "System follows the registry preference, explicit modes override it and invalid modes fall back to system");
        using var manager = new SlotManagerForm(Settings.Defaults(), Native.Monitors().First());
        manager.Show();
        var input = Children(manager).OfType<TextBox>().First();
        DockTheme.Apply("dark");
        Check(DockTheme.IsDark && manager.BackColor == DockTheme.Fog && input.BackColor == DockTheme.Input,
            "An already-open slot dialog updates its controls when dark mode is applied");
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            Check(Native.DwmGetWindowAttributeInt(manager.Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, out int mode, sizeof(int)) == 0 && mode == 1,
                "Windows 11 slot dialogs receive immersive dark mode on the existing handle");
        DockTheme.Apply("light");
        Check(!DockTheme.IsDark && manager.BackColor == DockTheme.Fog && input.BackColor.ToArgb() == Color.White.ToArgb(),
            "An already-open slot dialog can return to the light palette");
        DockTheme.Apply("system");
        Check(DockTheme.IsDark == DockTheme.ReadSystemDark(), "System mode reads AppsUseLightTheme on the running desktop");
        DockTheme.Apply("light");
    }

    private void CheckRendering(string directory, string? preview, string? darkPreview)
    {
        var defaults = Settings.Defaults();
        using var surface = new DockSurface();
        surface.SetSlots(defaults, directory);
        surface.Size = new Size(1000, DockSurface.LogicalHeight(1000, defaults.Count));
        surface.PerformLayout();
        Check(surface.Height == 54 && surface.Cards.Last().Right < surface.ToolButtons[DockAction.Pending].Left
            && surface.ToolButtons.Count == 9 && surface.ToolButtons.Values.All(button => surface.ClientRectangle.Contains(button.Bounds)),
            "Five cards and nine vector tools fit one 54 px row at 1000 px");
        var first = surface.Cards[0];
        first.Activity = ActivityState.Idle;
        using var idle = Render(first);
        first.Activity = ActivityState.Unknown;
        using var unknown = Render(first);
        first.Activity = ActivityState.Offline;
        using var offline = Render(first);
        Check(Same(idle, unknown) && !Same(idle, offline), "Idle and Unknown omit status marks, while Offline dims its card");
        int Px(float value) => (int)Math.Round(value * first.DeviceDpi / 96f);
        foreach (var plain in new[] { idle, unknown, offline })
            Check(plain.GetPixel(plain.Width / 2, Px(2)).ToArgb() == DockTheme.Fog.ToArgb(),
                "An inactive card leaves room around its frame with no colored halo");

        foreach (var (state, caption) in new[]
        {
            (ActivityState.Working, "工作中 0:42"), (ActivityState.Waiting, "待确认"),
            (ActivityState.Failed, "失败"), (ActivityState.CompletedUnread, "已完成")
        })
        {
            first.Activity = state;
            first.Caption = caption;
            first.Pulse = 0;
            using var quiet = Render(first);
            first.Pulse = 1;
            using var bright = Render(first);
            var (glow, _, tint) = DockTheme.ActivityColors(state);
            float far = HaloStrength(bright.GetPixel(bright.Width / 2, Px(1)), glow);
            float near = HaloStrength(bright.GetPixel(bright.Width / 2, Px(3)), glow);
            float side = HaloStrength(bright.GetPixel(Px(2), bright.Height / 2), glow);
            float bottom = HaloStrength(bright.GetPixel(bright.Width / 2, bright.Height - Px(2)), glow);
            bool fading = far > 0.015f && near > far && side > 0.1f && bottom > 0.1f
                && bright.GetPixel(bright.Width / 2, 0).ToArgb() == DockTheme.Fog.ToArgb()
                && bright.GetPixel(0, 0).ToArgb() == DockTheme.Fog.ToArgb()
                && bright.GetPixel(Px(7), bright.Height / 2).ToArgb() == tint.ToArgb();
            Check(fading, $"{state} renders a fading halo on every edge, rounded corners and a tinted card"
                + (fading ? "" : $" (outer {far:F3}, inner {near:F3}, side {side:F3}, bottom {bottom:F3})"));
            Check(state is ActivityState.Working or ActivityState.Waiting
                ? near > HaloStrength(quiet.GetPixel(quiet.Width / 2, Px(3)), glow)
                : Same(quiet, bright), $"{state} uses the expected animated or steady halo");
            first.IsCurrent = true;
            using var current = Render(first);
            Check(current.GetPixel(Px(7), current.Height / 2).ToArgb() == Color.White.ToArgb()
                && current.GetPixel(current.Width / 2, current.Height - Px(7)).ToArgb() == first.Accent.ToArgb()
                && HaloStrength(current.GetPixel(Px(2), current.Height / 2), glow) > 0.05f,
                $"Current {state} keeps a white card, brand bar and state halo");
            first.IsCurrent = false;
        }

        var bell = surface.ToolButtons[DockAction.Pending];
        foreach (var pending in new[] { new PendingActivity(1, 1, 1), new PendingActivity(0, 1, 1), new PendingActivity(0, 0, 1) })
        {
            bell.Pending = pending;
            using var rendered = Render(bell);
            var (_, badge, _) = DockTheme.ActivityColors(pending.Highest);
            int diameter = (int)Math.Round(13 * bell.DeviceDpi / 96f);
            int badgePixels = 0;
            for (int y = 0; y < diameter; y++)
                for (int x = rendered.Width - diameter; x < rendered.Width; x++)
                    if (rendered.GetPixel(x, y).ToArgb() == badge.ToArgb()) badgePixels++;
            Check(badgePixels > 10, $"The bell paints its badge in the {pending.Highest} color");
        }

        var custom = new AppProfile { Id = "custom", Name = "星辰" };
        using var fallback = ProductIcons.Load(custom, directory);
        using var overrideImage = new Bitmap(13, 11);
        overrideImage.SetPixel(1, 1, Color.Red);
        ProductIcons.Save(directory, custom.Id, overrideImage);
        using var loaded = ProductIcons.Load(custom, directory);
        File.WriteAllText(Path.Combine(directory, "icons", custom.Id + ".png"), "invalid icon");
        using var corruptFallback = ProductIcons.Load(custom, directory);
        Check(fallback.Width == 96 && loaded.Size == overrideImage.Size && loaded.GetPixel(1, 1).R == 255
            && corruptFallback.Width == fallback.Width, "A custom PNG overrides generated icons and an invalid PNG falls back to a monogram");
        var chatGpt = defaults.Single(app => app.Id == "codex");
        using var iconStream = typeof(ProductIcons).Assembly.GetManifestResourceStream("AISwitcher.Icons.codex.png")!;
        using var embeddedIcon = new Bitmap(iconStream);
        using var chatGptIcon = ProductIcons.Load(chatGpt, directory);
        Check(chatGptIcon.Size == embeddedIcon.Size && Same(chatGptIcon, embeddedIcon)
            && DockTheme.Accent(chatGpt).ToArgb() == Color.FromArgb(49, 64, 89).ToArgb(),
            "ChatGPT loads its embedded product icon with the dark blue-gray accent");

        var nine = defaults.Concat(Enumerable.Range(1, 4).Select(index => new AppProfile { Id = "extra-" + index, Name = "自定义 " + index })).ToArray();
        surface.SetSlots(nine, directory);
        surface.Size = new Size(1000, DockSurface.LogicalHeight(1000, nine.Length));
        surface.PerformLayout();
        Check(surface.Height == 89 && surface.Cards.Length == 9 && surface.Cards.All(button => surface.ClientRectangle.Contains(button.Bounds))
            && surface.ToolButtons.Values.All(button => button.Top >= surface.Cards[0].Bottom - 1 && surface.ClientRectangle.Contains(button.Bounds)),
            "Nine slots at 1000 px move the tools to a complete second row");

        surface.SetSlots(defaults, directory);
        surface.Size = new Size(1440, 54);
        surface.PerformLayout();
        var cards = surface.Cards;
        cards[0].Activity = ActivityState.Working; cards[0].Caption = "工作中 0:42"; cards[0].Pulse = 0.86f;
        cards[1].Activity = ActivityState.Failed; cards[1].Caption = "失败";
        cards[1].IsCurrent = true;
        cards[2].Activity = ActivityState.Waiting; cards[2].Caption = "待确认"; cards[2].Pulse = 0.75f;
        cards[3].Activity = ActivityState.CompletedUnread; cards[3].Caption = "已完成"; cards[3].Pulse = 0;
        cards[4].Activity = ActivityState.Idle;
        bell.Pending = new PendingActivity(1, 1, 1);
        using var image = Render(surface);
        Check(cards[0].Left < 16 && surface.ToolButtons[DockAction.Settings].Right >= 1420
            && surface.Controls.Count == 14 && image.GetPixel(0, 10).ToArgb() == DockTheme.Fog.ToArgb(),
            "1440 px preview uses the actual light dock controls without a brand column");
        if (preview != null) image.Save(preview, ImageFormat.Png);
        DockTheme.Apply("dark");
        try
        {
            cards[1].IsCurrent = false;
            cards[4].IsCurrent = true;
            surface.ApplyTheme();
            using var dark = Render(surface);
            Check(dark.GetPixel(0, 10).ToArgb() == Color.FromArgb(24, 28, 36).ToArgb()
                && dark.GetPixel(cards[4].Left + 15, cards[4].Top + 23).ToArgb() == Color.FromArgb(43, 52, 71).ToArgb()
                && !Same(image, dark), "Dark toolbar paints the charcoal bar and the raised selection using the live controls");
            if (darkPreview != null) dark.Save(darkPreview, ImageFormat.Png);
        }
        finally { DockTheme.Apply("light"); }
    }

    private static Bitmap Render(Control control)
    {
        var image = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(image, control.ClientRectangle);
        return image;
    }

    private static float HaloStrength(Color pixel, Color glow)
    {
        var fog = DockTheme.Fog;
        int r = glow.R - fog.R, g = glow.G - fog.G, b = glow.B - fog.B;
        return ((pixel.R - fog.R) * r + (pixel.G - fog.G) * g + (pixel.B - fog.B) * b)
            / (float)(r * r + g * g + b * b);
    }

    private static bool Same(Bitmap first, Bitmap second)
    {
        for (int y = 0; y < first.Height; y++)
            for (int x = 0; x < first.Width; x++)
                if (first.GetPixel(x, y) != second.GetPixel(x, y)) return false;
        return true;
    }
}
