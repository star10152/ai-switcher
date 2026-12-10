using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AISwitcher;

internal enum SpotlightAction { WebSearch, Lock, Sleep, Ip, EnvironmentVariables, Hosts, Settings }

internal sealed record SpotlightCommand(SpotlightAction Action, string Title, string Value = "")
{
    public bool IsWeb => Action == SpotlightAction.WebSearch;
    public bool CanCopyIp => Action == SpotlightAction.Ip && Value.Length > 0;
    public string Label => Action switch
    {
        SpotlightAction.WebSearch => "↵ 浏览器打开",
        SpotlightAction.Ip when Value.Length > 0 => "↵ 复制 IP",
        _ => "系统命令"
    };
}

internal static class SpotlightCommands
{
    private static readonly Dictionary<string, (string Title, string Url)> Web = new(StringComparer.OrdinalIgnoreCase)
    {
        ["g"] = ("Google 搜索", "https://www.google.com/search?q="),
        ["gh"] = ("GitHub 搜索", "https://github.com/search?q="),
        ["bd"] = ("百度搜索", "https://www.baidu.com/s?wd=")
    };

    private static readonly (SpotlightAction Action, string Title, string[] Aliases)[] SystemCommands =
    [
        (SpotlightAction.Lock, "锁屏", ["lock", "锁屏", "sp", "suoping"]),
        (SpotlightAction.Sleep, "睡眠", ["sleep", "睡眠", "休眠", "xm", "shuimian", "xiumian", "sm"]),
        (SpotlightAction.Ip, "本机 IP", ["ip", "本机ip", "ip地址", "benjiip", "bjip", "ipdizhi", "ipdz"]),
        (SpotlightAction.EnvironmentVariables, "环境变量", ["env", "环境变量", "hjbl", "huanjingbianliang"]),
        (SpotlightAction.Hosts, "定位 hosts 文件", ["hosts", "host"]),
        (SpotlightAction.Settings, "系统设置", ["settings", "set", "系统设置", "xtsz", "xitongshezhi"])
    ];

    private static readonly Dictionary<string, SpotlightCommand> CommandsByAlias = SystemCommands
        .SelectMany(command => command.Aliases.Select(alias => (alias, Command: new SpotlightCommand(command.Action, command.Title))))
        .ToDictionary(pair => pair.alias, pair => pair.Command, StringComparer.OrdinalIgnoreCase);

    private static readonly string[] VirtualAdapterMarkers = ["virtual", "hyper-v", "vmware", "vpn", "wireguard"];

    public static SpotlightCommand? Parse(string input, Func<string?>? readIp = null)
    {
        string text = input.Trim();
        int separator = text.IndexOf(' ');
        if (separator > 0 && Web.TryGetValue(text[..separator], out var engine))
        {
            string query = text[(separator + 1)..].Trim();
            return new(SpotlightAction.WebSearch, engine.Title + "：" + query, engine.Url + Uri.EscapeDataString(query));
        }
        if (!CommandsByAlias.TryGetValue(text, out var command)) return null;
        if (command.Action != SpotlightAction.Ip) return command;
        string ip = (readIp ?? LocalIp)() ?? "";
        return command with { Title = command.Title + "：" + (ip.Length > 0 ? ip : "暂无可用 IPv4"), Value = ip };
    }

    public static void Open(SpotlightCommand command)
    {
        switch (command.Action)
        {
            case SpotlightAction.Lock:
                if (!LockWorkStation()) throw new Win32Exception();
                return;
            case SpotlightAction.Sleep:
                Suspend();
                return;
        }

        var start = command.Action switch
        {
            SpotlightAction.WebSearch => new ProcessStartInfo(command.Value),
            SpotlightAction.EnvironmentVariables => new ProcessStartInfo("rundll32.exe", "sysdm.cpl,EditEnvironmentVariables"),
            SpotlightAction.Hosts => new ProcessStartInfo("explorer.exe",
                "/select,\"" + Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts") + "\""),
            SpotlightAction.Settings => new ProcessStartInfo("ms-settings:"),
            _ => throw new InvalidOperationException("此命令不启动外部程序。")
        };
        start.UseShellExecute = true;
        using var process = Process.Start(start);
    }

    private static string? LocalIp()
    {
        var candidates = new List<(IPAddress Address, bool Local, bool Virtual, bool Gateway)>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up
                || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var properties = adapter.GetIPProperties();
            bool gateway = properties.GatewayAddresses.Any(entry => entry.Address.AddressFamily == AddressFamily.InterNetwork
                && !entry.Address.Equals(IPAddress.Any));
            bool virtualAdapter = VirtualAdapterMarkers.Any(
                marker => adapter.Description.Contains(marker, StringComparison.OrdinalIgnoreCase)
                    || adapter.Name.Contains(marker, StringComparison.OrdinalIgnoreCase));
            foreach (var entry in properties.UnicastAddresses)
            {
                var address = entry.Address;
                if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)
                    || address.Equals(IPAddress.Any)) continue;
                byte[] bytes = address.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254) continue;
                bool local = bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31
                    || bytes[0] == 192 && bytes[1] == 168;
                candidates.Add((address, local, virtualAdapter, gateway));
            }
        }
        return candidates.OrderByDescending(entry => entry.Local).ThenBy(entry => entry.Virtual)
            .ThenByDescending(entry => entry.Gateway).FirstOrDefault().Address?.ToString();
    }

    private static void Suspend()
    {
        const uint TokenAdjustPrivileges = 0x20, TokenQuery = 0x8, PrivilegeEnabled = 0x2;
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
            throw new Win32Exception();
        using (token)
        {
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out long luid)) throw new Win32Exception();
            var enable = new TokenPrivileges { Count = 1, Luid = luid, Attributes = PrivilegeEnabled };
            int size = Marshal.SizeOf<TokenPrivileges>();
            if (!AdjustTokenPrivileges(token, false, in enable, size, out var previous, out _)
                || Marshal.GetLastPInvokeError() != 0) throw new Win32Exception();
            try
            {
                if (!SetSuspendState(false, false, false)) throw new Win32Exception();
            }
            finally { AdjustTokenPrivileges(token, false, in previous, size, out _, out _); }
        }
    }

    // TOKEN_PRIVILEGES with one LUID_AND_ATTRIBUTES. A LUID is two 32-bit fields.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges
    {
        public uint Count;
        public long Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll, in TokenPrivileges state,
        int length, out TokenPrivileges previous, out int requiredLength);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool forceCritical, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);
}
