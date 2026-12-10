using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace AISwitcher;

internal sealed class AppProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string Executable { get; set; } = "";
    public string AppUserModelId { get; set; } = "";
    public string PreferredTitle { get; set; } = "";
    public string ThemeColor { get; set; } = "";

    public AppProfile Copy() => (AppProfile)MemberwiseClone();
}

internal sealed class Settings
{
    public const int CurrentVersion = 2;
    public const int MaxSlots = 9;
    public const string MuseEdgeAppId = "hichoggbhebpgpgcbcgfpkjmohpcflhh";
    public const string MuseAppId = "muse.ai-B8452CE7_e417885h3ma38!App";
    public int Version { get; set; } = CurrentVersion;
    public string MonitorDevice { get; set; } = "";
    public int AiHeightPercent { get; set; } = 50;
    public bool UseShiftModifier { get; set; }
    public bool EnableMacroKeys { get; set; }
    public bool EnableSpotlight { get; set; } = true;
    public bool EnableLeftScreenToast { get; set; } = true;
    public string ThemeMode { get; set; } = "system";
    public bool ActivitySound { get; set; }
    public bool BroadcastAutoSend { get; set; } = true;
    public List<string>? BroadcastSlots { get; set; }
    public List<AppProfile> Apps { get; set; } = Defaults();
    public List<string> ProjectRoots { get; set; } = DefaultProjectRoots();

    private static List<string> DefaultProjectRoots() => [];

    public static List<AppProfile> Defaults() =>
    [
        new() { Id = "antigravity", Name = "Antigravity", ProcessName = "Antigravity", Executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "antigravity", "Antigravity.exe"), AppUserModelId = "electron.app.Antigravity" },
        new() { Id = "codex", Name = "ChatGPT", ProcessName = "ChatGPT", AppUserModelId = "OpenAI.Codex_2p2nqsd0c76g0!App" },
        new() { Id = "muse", Name = "Muse", ProcessName = "msedge", Executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Muse.lnk"), AppUserModelId = MuseAppId },
        new() { Id = "claude", Name = "Claude", ProcessName = "claude", AppUserModelId = "electron.app.Claude" },
        new() { Id = "deepseek", Name = "DeepSeek", ProcessName = "DeepSeek Harness", AppUserModelId = "com.deepseek.dsh" }
    ];

    public void Validate()
    {
        AiHeightPercent = Math.Clamp(AiHeightPercent, 30, 80);
        ThemeMode = DockTheme.NormalizeMode(ThemeMode);
        ProjectRoots = (ProjectRoots ?? DefaultProjectRoots()).Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(root => Path.TrimEndingDirectorySeparator(root.Trim())).Where(Path.IsPathFullyQualified)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (Version < CurrentVersion && Apps is { Count: 4 }
            && new HashSet<string?>(Apps.Select(app => app?.Id), StringComparer.OrdinalIgnoreCase)
                .SetEquals(["chatgpt", "claude", "workbuddy", "deepseek"])) Apps = Defaults();
        Version = Math.Max(Version, CurrentVersion);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Apps = (Apps ?? Defaults()).Where(app => app != null && ValidId(app.Id) && ids.Add(app.Id)).Take(MaxSlots).ToList();
        if (Apps.Count == 0) Apps.Add(Defaults()[0]);
        foreach (var app in Apps)
        {
            app.Name = string.IsNullOrWhiteSpace(app.Name) ? app.Id : app.Name.Trim();
            app.ProcessName = app.ProcessName?.Trim() ?? "";
            app.Executable = app.Executable?.Trim() ?? "";
            app.AppUserModelId = app.AppUserModelId?.Trim() ?? "";
            app.PreferredTitle ??= "";
            app.ThemeColor ??= "";
        }
        BroadcastSlots?.RemoveAll(id => !Apps.Any(app => app.Id == id));
    }

    public Settings WithSlots(List<AppProfile> slots)
    {
        var copy = (Settings)MemberwiseClone();
        copy.Apps = slots;
        copy.BroadcastSlots = BroadcastSlots?.ToList();
        copy.Validate();
        return copy;
    }

    public static bool ValidId(string? id) => id is { Length: > 0 and <= 64 }
        && id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
        && !System.Text.RegularExpressions.Regex.IsMatch(id, @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}

internal sealed class SettingsStore
{
    public string DirectoryPath { get; }
    public string SettingsPath => Path.Combine(DirectoryPath, "settings.json");
    public string StatePath => Path.Combine(DirectoryPath, "state.json");
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };
    public SettingsStore(string path) { DirectoryPath = path; Directory.CreateDirectory(path); }
    public Settings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath, Encoding.UTF8), JsonOptions) ?? new();
                if (settings.Apps?.FirstOrDefault(app => app?.Id == "codex") is { Name: "Codex" } codex)
                    codex.Name = "ChatGPT";
                settings.Validate();
                return settings;
            }
        }
        catch (Exception ex)
        {
            Log("读取配置失败，已使用默认配置。", ex);
            try { File.Copy(SettingsPath, SettingsPath + ".invalid-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), false); } catch { }
        }
        return new Settings();
    }
    public void Save(Settings settings) => WriteJson(SettingsPath, settings);
    public void WriteJson(string path, object value)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions), new UTF8Encoding(false));
        File.Move(temp, path, true);
    }
    public void Log(string message, Exception? exception = null)
    {
        try { File.AppendAllText(Path.Combine(DirectoryPath, "app.log"), $"{DateTimeOffset.Now:O} {message}{(exception == null ? "" : " " + exception)}\n", new UTF8Encoding(false)); }
        catch { }
    }
}

internal static class AppResolver
{
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;

    public static bool IsMuseEdgeWindow(WindowInfo window) =>
        window.WindowAppId.Equals(Settings.MuseAppId, IgnoreCase)
        || window.WindowAppId.Equals("MSEdge._crx_" + Settings.MuseEdgeAppId, IgnoreCase);

    public static bool Matches(AppProfile app, WindowInfo window)
    {
        if (!app.ProcessName.Equals(window.ProcessName, IgnoreCase)) return false;
        if (app.Id == "muse" && window.ProcessName.Equals("msedge", IgnoreCase))
            return IsMuseEdgeWindow(window);
        if (app.AppUserModelId.Length > 0 && (app.AppUserModelId.Equals(window.AppId, IgnoreCase)
            || app.AppUserModelId.Equals(window.WindowAppId, IgnoreCase))) return true;
        if (app.Id == "codex" && window.ProcessName.Equals("ChatGPT", IgnoreCase))
            return window.Path.Contains(@"\WindowsApps\OpenAI.Codex_", IgnoreCase);
        if (app.Executable.EndsWith(".exe", IgnoreCase) && window.Path.Length > 0)
            return app.Executable.Equals(window.Path, IgnoreCase);
        return app.AppUserModelId.Length == 0 || (window.AppId.Length == 0 && window.WindowAppId.Length == 0);
    }
    public static WindowInfo? Resolve(AppProfile app, List<WindowInfo> windows, WindowInfo? bound = null)
    {
        if (bound != null && bound.StillExists && Matches(app, bound)) return bound;
        var matches = windows.Where(window => Matches(app, window)).ToList();
        return matches.FirstOrDefault(window => app.PreferredTitle.Length > 0 && window.Title.Equals(app.PreferredTitle, StringComparison.OrdinalIgnoreCase))
            ?? matches.FirstOrDefault();
    }
    public static void Launch(AppProfile app)
    {
        bool preferAppId = app.AppUserModelId.Contains('!') && app.Executable.Contains(@"\WindowsApps\", IgnoreCase);
        if (!preferAppId && app.Executable.Length > 0 && File.Exists(app.Executable))
        {
            Process.Start(new ProcessStartInfo(app.Executable) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(app.Executable) });
            return;
        }
        if (app.AppUserModelId.Length > 0)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + app.AppUserModelId) { UseShellExecute = true });
            return;
        }
        throw new InvalidOperationException("请右键此按钮，选择启动程序或绑定窗口。");
    }
}
