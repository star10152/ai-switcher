using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AISwitcher;

internal enum AppSource { Shell, StartMenu, Desktop, Slot, Window, Project }

internal sealed record AppEntry(string Name, AppSource Source, string TargetPath = "", string ShortcutPath = "",
    string AppId = "", string ShellPath = "", string Arguments = "", string SlotId = "", string SearchAliases = "", byte[]? ShellIdList = null,
    WindowInfo? Window = null)
{
    public string Key => Source == AppSource.Project ? "project:" + TargetPath : AppId.Length > 0 ? "id:" + AppId : TargetPath.Length > 0
        ? "exe:" + TargetPath + "|" + Arguments : "name:" + AppCatalog.Normalize(Name);
    public string Label => Source switch
    {
        AppSource.Slot => "AI 槽位",
        AppSource.Window => "窗口 · " + Window!.ProcessName,
        AppSource.Project => "工作目录",
        AppSource.Shell when TargetPath.Length == 0 || TargetPath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) => "系统应用",
        _ => "桌面应用"
    };
}

internal sealed record SpotlightUsage(int Count, DateTimeOffset LastUsed);

internal sealed partial class AppCatalog(SettingsStore store) : IDisposable
{
    private static readonly StringComparer Identity = StringComparer.OrdinalIgnoreCase;
    private readonly string _usageFile = Path.Combine(store.DirectoryPath, "spotlight-usage.json");
    private IReadOnlyList<AppEntry> _entries = [];
    private Dictionary<string, SpotlightUsage>? _usage;
    private CancellationTokenSource? _refresh;

    public async Task<bool> RefreshAsync(IEnumerable<AppProfile> profiles, IEnumerable<string> projectRoots)
    {
        var slots = profiles.Select(profile => profile.Copy()).ToArray();
        var roots = projectRoots.ToArray();
        _refresh?.Cancel();
        using var refresh = new CancellationTokenSource();
        _refresh = refresh;
        bool needsUsage = _usage == null;
        try
        {
            var result = await SpotlightShell.RunAsync(() =>
            {
                AppEntry[] entries = [.. Scan(slots, refresh.Token), .. ProjectCatalog.Scan(roots, refresh.Token, store.Log)];
                return (entries, usage: needsUsage ? ReadUsage() : null);
            });
            if (refresh.IsCancellationRequested) return false;
            _entries = result.entries;
            _usage ??= result.usage;
            return true;
        }
        catch (OperationCanceledException) when (refresh.IsCancellationRequested) { return false; }
        finally { if (_refresh == refresh) _refresh = null; }
    }

    public IReadOnlyList<AppEntry> Search(string query, bool recent, IReadOnlyList<AppEntry>? windows = null) =>
        Rank(windows == null || recent ? _entries : _entries.Concat(windows), query, _usage, DateTimeOffset.UtcNow, recent);

    public static AppEntry[] OpenWindows(IEnumerable<WindowInfo> windows) => windows.Select(window =>
        new AppEntry(window.Title, AppSource.Window, SearchAliases: window.ProcessName, Window: window)).ToArray();

    public void RecordLaunch(AppEntry app)
    {
        var usage = _usage ??= new(Identity);
        usage[app.Key] = new((int)Math.Min((long)(usage.GetValueOrDefault(app.Key)?.Count ?? 0) + 1, int.MaxValue),
            DateTimeOffset.UtcNow);
        try { store.WriteJson(_usageFile, usage); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { store.Log("保存应用搜索使用记录失败。", ex); }
    }

    public void Dispose() => _refresh?.Cancel();

    private Dictionary<string, SpotlightUsage> ReadUsage()
    {
        try
        {
            if (File.Exists(_usageFile))
            {
                var saved = JsonSerializer.Deserialize<Dictionary<string, SpotlightUsage>>(File.ReadAllText(_usageFile, Encoding.UTF8),
                    SettingsStore.JsonOptions);
                if (saved != null) return new(saved, Identity);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { store.Log("读取应用搜索使用记录失败。", ex); }
        return new(Identity);
    }

    private AppEntry[] Scan(AppProfile[] slots, CancellationToken cancellation)
    {
        var entries = new List<AppEntry>();
        try { entries.AddRange(SpotlightShell.Apps(cancellation)); }
        catch (COMException ex) { store.Log("枚举 Windows 应用文件夹失败。", ex); }

        foreach (var (folder, source) in new[]
        {
            (Environment.SpecialFolder.CommonPrograms, AppSource.StartMenu),
            (Environment.SpecialFolder.Programs, AppSource.StartMenu),
            (Environment.SpecialFolder.DesktopDirectory, AppSource.Desktop),
            (Environment.SpecialFolder.CommonDesktopDirectory, AppSource.Desktop)
        })
        {
            string root = Environment.GetFolderPath(folder);
            if (!Directory.Exists(root)) continue;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = source == AppSource.StartMenu,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
            };
            try
            {
                foreach (var path in Directory.EnumerateFiles(root, "*.lnk", options))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!IsUtility(Path.GetFileNameWithoutExtension(path)) && SpotlightShell.Shortcut(path, source) is { } entry)
                        entries.Add(entry);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { store.Log("扫描应用快捷方式失败：" + root, ex); }
        }

        foreach (var slot in slots)
        {
            cancellation.ThrowIfCancellationRequested();
            string path = Environment.ExpandEnvironmentVariables(slot.Executable);
            var link = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(path)
                ? SpotlightShell.Shortcut(path, AppSource.Slot) : null;
            string appId = link?.AppId is { Length: > 0 } linkId ? linkId : slot.AppUserModelId;
            string shellPath = appId.Contains('!') ? @"shell:AppsFolder\" + appId : "";
            entries.Add(new(slot.Name, AppSource.Slot, link?.TargetPath ?? ExecutablePath(path),
                link?.ShortcutPath ?? "", appId, shellPath, link?.Arguments ?? "", slot.Id, slot.ProcessName));
        }
        return Deduplicate(entries);
    }

    public static string ExecutablePath(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path);
        return Path.IsPathFullyQualified(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path)
            ? Path.GetFullPath(path) : "";
    }

    public static AppEntry[] Deduplicate(IEnumerable<AppEntry> candidates)
    {
        var entries = new List<AppEntry>();
        foreach (var candidate in candidates.Where(app => Normalize(app.Name).Length > 0 && !IsUtility(app.Name)
                && !IsUtility(Path.GetFileNameWithoutExtension(app.TargetPath)))
            .OrderByDescending(app => app.AppId.Length > 0 && app.TargetPath.Length > 0)
            .ThenBy(app => app.Source)
            .ThenBy(app => app.Name, Identity))
        {
            int index = entries.FindIndex(app => SameApp(app, candidate));
            if (index < 0) { entries.Add(candidate); continue; }
            var current = entries[index];
            var canonical = current.Source <= candidate.Source ? current : candidate;
            var launch = LaunchPriority(candidate) > LaunchPriority(current) ? candidate : current;
            entries[index] = launch with
            {
                Name = canonical.Name,
                Source = canonical.Source,
                AppId = First(canonical.AppId, First(current.AppId, candidate.AppId)),
                SlotId = First(current.SlotId, candidate.SlotId),
                ShellPath = First(current.ShellPath, candidate.ShellPath),
                ShellIdList = canonical.ShellIdList ?? current.ShellIdList ?? candidate.ShellIdList,
                SearchAliases = string.Join('\n', new[] { current.Name, candidate.Name, current.SearchAliases, candidate.SearchAliases }
                    .SelectMany(value => value.Split('\n', StringSplitOptions.RemoveEmptyEntries)).Distinct(Identity))
            };
        }
        return entries.ToArray();
    }

    private static string First(string first, string other) => first.Length > 0 ? first : other;

    private static int LaunchPriority(AppEntry app) =>
        (app.TargetPath.Length > 0 ? 4 : 0) + (app.ShortcutPath.Length > 0 ? 2 : 0) + (app.ShellPath.Length > 0 ? 1 : 0);

    private static bool SameApp(AppEntry left, AppEntry right)
    {
        bool sameSlot = left.SlotId.Length > 0 && Identity.Equals(left.SlotId, right.SlotId);
        if (sameSlot) return true;
        if (left.AppId.Length > 0 && Identity.Equals(left.AppId, right.AppId)) return true;
        if (left.TargetPath.Length > 0 && Identity.Equals(left.TargetPath, right.TargetPath))
            return Identity.Equals(left.Arguments, right.Arguments);
        return (left.AppId.Length == 0 || right.AppId.Length == 0) && Normalize(left.Name) == Normalize(right.Name);
    }

    public static bool IsUtility(string name) => name.Contains("卸载", StringComparison.Ordinal)
        || UtilityName().IsMatch(name);

    [GeneratedRegex(@"(?:\buninstall|^unins\d*$|\b(?:readme|documentation|user guide)\b|^help$|\shelp$|帮助文档|使用说明|用户手册)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UtilityName();

    internal static string Normalize(string value) =>
        Compact(value.Normalize(NormalizationForm.FormKC));

    private static string Compact(string value) => string.Concat(value.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    public static int MatchTier(string name, string query)
    {
        string term = Normalize(query);
        return MatchScore(name, term, PinyinIndex.Keys(term)) / 100;
    }

    private static int MatchNormalized(string name, string compact, string term)
    {
        if (term.Length == 0) return 0;
        if (compact.StartsWith(term, StringComparison.Ordinal)) return 4;
        var initials = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            char ch = name[i];
            if (!char.IsLetterOrDigit(ch)) continue;
            if (i == 0 || !char.IsLetterOrDigit(name[i - 1]) || char.IsUpper(ch)
                && (char.IsLower(name[i - 1]) || i + 1 < name.Length && char.IsLower(name[i + 1])))
                initials.Append(char.ToUpperInvariant(ch));
        }
        if (initials.ToString().StartsWith(term, StringComparison.Ordinal)) return 3;
        if (compact.Contains(term, StringComparison.Ordinal)) return 2;
        int matched = 0;
        foreach (char ch in compact)
            if (ch == term[matched] && ++matched == term.Length) return 1;
        return 0;
    }

    private static int MatchScore(string name, string term, (string Full, string Initials) pinyin)
    {
        name = name.Normalize(NormalizationForm.FormKC);
        string compact = Compact(name);
        int score = MatchNormalized(name, compact, term) * 100;
        return score == 400 ? score : Math.Max(score, PinyinIndex.Score(name, compact, term, pinyin));
    }

    public static AppEntry[] Rank(IEnumerable<AppEntry> entries, string query, IReadOnlyDictionary<string, SpotlightUsage>? usage,
        DateTimeOffset now, bool recent = false)
    {
        string term = Normalize(query);
        if (term.Length == 0)
        {
            if (!recent || usage == null) return [];
            return entries.Where(app => usage.ContainsKey(app.Key))
                .OrderByDescending(app => usage[app.Key].LastUsed).ThenByDescending(app => usage[app.Key].Count)
                .ThenBy(app => app.Name, Identity).ToArray();
        }
        var pinyin = PinyinIndex.Keys(term);
        return entries.Select(app =>
            {
                int score = MatchScore(app.Name, term, pinyin);
                foreach (var alias in app.SearchAliases.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    score = Math.Max(score, MatchScore(alias, term, pinyin));
                var used = app.Window == null ? usage?.GetValueOrDefault(app.Key) : null;
                int weight = used == null ? 0 : Math.Min(used.Count, 20)
                    + Math.Clamp(14 - (int)(now - used.LastUsed).TotalDays, 0, 14);
                return (app, score: score == 0 ? 0 : score + weight + (app.Window != null ? 35 : 0)
                    + (Normalize(app.Name) == term ? 40 : 0));
            })
            .Where(match => match.score > 0).OrderByDescending(match => match.score)
            .ThenBy(match => match.app.Name, Identity).Select(match => match.app).ToArray();
    }
}
