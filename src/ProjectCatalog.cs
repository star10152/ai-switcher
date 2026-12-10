using System.ComponentModel;
using System.Diagnostics;

namespace AISwitcher;

internal static class ProjectCatalog
{
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "$RECYCLE.BIN", "System Volume Information"
    };

    public static AppEntry[] Scan(IEnumerable<string> roots, CancellationToken cancellation, Action<string, Exception> log)
    {
        var projects = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
        };
        foreach (string root in roots)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string directory in Directory.EnumerateDirectories(root, "*", options))
                {
                    cancellation.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(directory);
                    if (name.StartsWith('.') || Excluded.Contains(name)) continue;
                    string path = Path.GetFullPath(directory);
                    projects.TryAdd(path, new(name, AppSource.Project, path));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { log("扫描工作根目录失败：" + root, ex); }
        }
        return projects.Values.ToArray();
    }

    public static void Open(string path, bool terminal)
    {
        if (!terminal)
        {
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            start.ArgumentList.Add(path);
            using var explorer = Process.Start(start);
            return;
        }
        try { using var window = Process.Start(TerminalStart(path, useWindowsTerminal: true)); }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        { using var shell = Process.Start(TerminalStart(path, useWindowsTerminal: false)); }
    }

    internal static ProcessStartInfo TerminalStart(string path, bool useWindowsTerminal)
    {
        var start = new ProcessStartInfo(useWindowsTerminal ? "wt.exe" : "powershell.exe") { UseShellExecute = true };
        if (useWindowsTerminal)
        {
            start.ArgumentList.Add("-d");
            start.ArgumentList.Add(path);
        }
        else
        {
            // Windows PowerShell also accepts curly quotes as string delimiters.
            string literal = path.Replace("'", "''").Replace("‘", "‘‘").Replace("’", "’’")
                .Replace("‚", "‚‚").Replace("‛", "‛‛");
            start.ArgumentList.Add("-NoExit");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("Set-Location -LiteralPath '" + literal + "'");
        }
        return start;
    }
}
