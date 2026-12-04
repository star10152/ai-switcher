using System.Security.Cryptography;
using System.Text;

namespace AISwitcher;

internal enum DockAction { Return = 100, Previous, Expand, Reset, Show, Hide, Exit, Restore, Settings, Pending, SplitTopBottom, SplitLeftRight, ToggleAi, Broadcast }

internal static class Program
{
    public const string ProductTitle = "AI 切换台";

    [STAThread]
    public static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        string? customData = Argument(args, "--data-dir");
        string dataPath = Path.GetFullPath(customData ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AISwitcher"));
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataPath.ToUpperInvariant())))[..12];
        string windowTitle = customData == null ? ProductTitle : ProductTitle + " · " + hash;

        var store = new SettingsStore(dataPath);
        // 让菜单和设置窗口跟随深/浅色（.NET 9 WinForms 配色模式）。
        try
        {
            Application.SetColorMode(store.Load().Theme switch
            {
                "light" => SystemColorMode.Classic,
                "dark" => SystemColorMode.Dark,
                _ => SystemColorMode.System
            });
        }
        catch (Exception ex)
        {
            store.Log("启用系统配色失败", ex);
        }
        Application.SetCompatibleTextRenderingDefault(false);
        string? command = Argument(args, "--command");
        if (command != null)
        {
            var target = Native.FindWindow(null, windowTitle);
            if (target == IntPtr.Zero) return 2;
            int index = CommandIndex(command, store.Load().Apps);
            if (index < 0) return 2;
            Native.GetWindowThreadProcessId(target, out uint pid);
            Native.AllowSetForegroundWindow(pid);
            return Native.PostMessage(target, Native.WM_COMMAND_APP, new IntPtr(index), IntPtr.Zero) ? 0 : 3;
        }

        if (Argument(args, "--diagnose") is string output)
        {
            store.WriteJson(Path.GetFullPath(output), new
            {
                Monitors = Native.Monitors().Select(m => new { m.Device, m.Bounds, m.WorkArea, m.Primary, m.Dpi }),
                Windows = WindowCatalog.Enumerate().Select(w => new { Handle = w.Handle.ToInt64(), w.ProcessId, w.ProcessName, w.Path, w.AppId, w.WindowAppId, w.Title, Frame = Native.Frame(w.Handle), Minimized = Native.IsIconic(w.Handle) })
            });
            return 0;
        }

        using var mutex = new Mutex(true, "Local\\AISwitcher-" + hash, out bool firstInstance);
        if (!firstInstance)
        {
            var target = Native.FindWindow(null, windowTitle);
            if (target != IntPtr.Zero) Native.PostMessage(target, Native.WM_COMMAND_APP, new IntPtr((int)DockAction.Show), IntPtr.Zero);
            return 0;
        }
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            using var form = new DockForm(store, windowTitle);
            Application.ThreadException += (_, e) => { store.Log("界面异常", e.Exception); form.ReportError(e.Exception.Message); };
            AppDomain.CurrentDomain.UnhandledException += (_, e) => store.Log("未处理异常", e.ExceptionObject as Exception);
            Application.Run(form);
            return 0;
        }
        catch (Exception ex)
        {
            store.Log("启动失败", ex);
            MessageBox.Show("启动失败：" + ex.Message + "\n\n日志位置：" + dataPath, ProductTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    internal static int CommandIndex(string command, List<AppProfile> apps)
    {
        if (int.TryParse(command, out int slot)) return slot >= 1 && slot <= apps.Count ? slot - 1 : -1;
        if (Enum.TryParse<DockAction>(command, true, out var action) && Enum.IsDefined(action)) return (int)action;
        return apps.FindIndex(app => app.Id.Equals(command, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Argument(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
