using System.Globalization;

namespace LightsOut.App.MonitorTools;

internal static class MonitorCompanion
{
    private const string Uri = "content://lightsout.monitor.control";
    internal static string Package => Path.Combine(AppContext.BaseDirectory, "Assets", "LightsOut.Monitor.apk");
    internal const string PackageId = "lightsout.monitor";
    /// <summary>Settings.System key the firmware reads once at start to skip packages when it kills background apps.</summary>
    internal const string KillExemptKey = "str_killbackgroud_pkg_white_list";
    internal const string AccessibilityService = "lightsout.monitor/lightsout.monitor.AdbGuardianAccessibilityService";

    internal static async Task<bool> InstalledAsync(MonitorAdb adb, CancellationToken token)
    {
        var installed = await adb.ShellAsync(["pm", "list", "packages", "--user", "current", PackageId], token);
        if (installed.Length == 0) return false;
        var packages = installed.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (packages.Any(p => !p.StartsWith("package:", StringComparison.Ordinal))) throw new IOException("未能读取显示器应用列表。");
        return packages.Contains("package:" + PackageId);
    }

    /// <summary>
    /// 随包分发的组件版本。数字来自 <c>AndroidManifest.xml</c>，由构建时写进程序集元数据，
    /// 所以升级 APK 后不用再改这里。
    /// </summary>
    internal static readonly CompanionVersion Bundled = ReadBundled();
    private static CompanionVersion ReadBundled()
    {
        int code = 0;
        string name = "";
        foreach (var item in typeof(MonitorCompanion).Assembly
                     .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                     .Cast<System.Reflection.AssemblyMetadataAttribute>())
        {
            if (item.Key == "CompanionVersionCode" && int.TryParse(item.Value, out var parsed)) code = parsed;
            else if (item.Key == "CompanionVersionName") name = item.Value ?? "";
        }
        return new CompanionVersion(1, code, name);
    }

    /// <summary>装在这台显示器上的组件版本；旧组件不上报时 <c>Code</c> 为 0。</summary>
    internal static async Task<CompanionVersion> VersionAsync(MonitorAdb adb, CancellationToken token)
    {
        var version = await CallAsync(adb, "version", null, "已安装，组件未返回版本信息。", token);
        if (!version.TryGetValue("protocol", out var protocolText) || !int.TryParse(protocolText, out var protocol))
            throw new IOException("已安装，组件未返回协议版本。");
        int code = version.TryGetValue("versionCode", out var codeText) && int.TryParse(codeText, out var parsed) ? parsed : 0;
        return new CompanionVersion(protocol, code, version.GetValueOrDefault("versionName") ?? "");
    }

    internal sealed record CompanionVersion(int Protocol, int Code, string Name)
    {
        internal bool Outdated => Code < Bundled.Code;
        internal string Describe => Code == 0 ? "未知（组件较旧）" : Name.Length == 0 ? Code.ToString(CultureInfo.InvariantCulture) : Name;
    }

    /// <summary>Calls one provider method and splits the returned bundle into key/value strings.</summary>
    private static async Task<Dictionary<string, string>> CallAsync(MonitorAdb adb, string method, string? argument,
        string failure, CancellationToken token)
    {
        string[] args = ["content", "call", "--uri", Uri, "--method", method];
        if (argument != null) args = [.. args, "--arg", argument];
        var raw = await adb.ShellAsync(args, token);
        const string prefix = "Result: Bundle[{";
        if (raw == "Result: Bundle[{}]") return [];
        if (!raw.StartsWith(prefix, StringComparison.Ordinal) || !raw.EndsWith("}]", StringComparison.Ordinal))
            throw new IOException(failure);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in raw[prefix.Length..^2].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = entry.Split('=', 2);
            if (pair.Length == 2) values[pair[0]] = pair[1];
        }
        return values;
    }

    /// <summary>Reads or applies the ADB guardian and returns its status line plus recent passes.</summary>
    internal static async Task<GuardianReport> GuardianAsync(MonitorAdb adb, bool apply, CancellationToken token)
    {
        if (!await InstalledAsync(adb, token)) throw new FileNotFoundException("电视端组件尚未安装。");
        var fields = await CallAsync(adb, apply ? "guardianNow" : "guardian", null, "显示器控制组件没有返回保活状态。", token);
        if (fields.TryGetValue("error", out var error)) throw new IOException("电视端组件版本较旧（" + error + "），请重新安装组件。");
        return new GuardianReport(
            fields.GetValueOrDefault("status") ?? "unknown",
            fields.GetValueOrDefault("history") ?? "",
            GuardianConfig.Parse(fields.GetValueOrDefault("config") ?? ""));
    }

    /// <summary>Changes one guardian setting and returns the configuration the display accepted.</summary>
    internal static async Task<GuardianConfig> SetGuardianAsync(MonitorAdb adb, string setting, CancellationToken token)
    {
        if (!await InstalledAsync(adb, token)) throw new FileNotFoundException("电视端组件尚未安装。");
        var fields = await CallAsync(adb, "guardianSet", setting, "显示器控制组件没有返回保活状态。", token);
        if (fields.TryGetValue("error", out var error)) throw new IOException("电视端组件版本较旧（" + error + "），请重新安装组件。");
        return GuardianConfig.Parse(fields.GetValueOrDefault("status") ?? "");
    }

    /// <summary>
    /// Applies what the guardian needs before it can survive a power cycle: the secure-settings
    /// grant, the doze whitelist and the accessibility binding. Installing the package alone
    /// leaves all three unset, which is why the old build could never restore ADB.
    /// </summary>
    internal static async Task<CompanionHealth> ConfigureAsync(MonitorAdb adb, CancellationToken token)
    {
        if (!await InstalledAsync(adb, token)) throw new FileNotFoundException("电视端组件尚未安装。");
        await adb.ShellAsync(["pm", "grant", PackageId, "android.permission.WRITE_SECURE_SETTINGS"], token);
        await adb.ShellAsync(["cmd", "deviceidle", "whitelist", "+" + PackageId], token);
        var current = (await adb.ShellAsync(["settings", "get", "secure", "enabled_accessibility_services"], token)).Trim();
        var services = current is "" or "null" ? AccessibilityService
            : current.Split(':').Contains(AccessibilityService, StringComparer.Ordinal) ? current
            : current + ":" + AccessibilityService;
        await adb.ShellAsync(["settings", "put", "secure", "enabled_accessibility_services", services], token);
        await adb.ShellAsync(["settings", "put", "secure", "accessibility_enabled", "1"], token);
        await EnsureKillExemptAsync(adb, token);
        // First contact starts the service and arms the job queue.
        await CallAsync(adb, "guardian", null, "显示器控制组件没有返回保活状态。", token);
        return await HealthAsync(adb, token);
    }

    /// <summary>
    /// Adds this package to the firmware's standby kill list.
    ///
    /// MitvActivityManagerService.killAllThirdAppSkipFgPkg keeps anything listed in Settings.System
    /// "str_killbackgroud_pkg_white_list" (comma separated), and reads that key once at system
    /// start, so an entry only takes effect after the display restarts. This is the one exemption
    /// a normal install can reach; the other path is a build-wide property mask.
    /// </summary>
    internal static async Task<bool> EnsureKillExemptAsync(MonitorAdb adb, CancellationToken token)
    {
        var current = (await adb.ShellAsync(["settings", "get", "system", KillExemptKey], token)).Trim();
        var packages = current is "" or "null"
            ? []
            : current.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (packages.Contains(PackageId, StringComparer.Ordinal)) return true;
        packages.Add(PackageId);
        await adb.ShellAsync(["settings", "put", "system", KillExemptKey, string.Join(",", packages)], token);
        var stored = (await adb.ShellAsync(["settings", "get", "system", KillExemptKey], token)).Trim();
        return stored.Split(',', StringSplitOptions.TrimEntries).Contains(PackageId, StringComparer.Ordinal);
    }

    /// <summary>
    /// Reads the states that decide whether the guardian can come back on its own.
    /// </summary>
    internal static async Task<CompanionHealth> HealthAsync(MonitorAdb adb, CancellationToken token)
    {
        const string script =
            "printf '__A__=%s\\n' \"$(settings get secure enabled_accessibility_services)\"; " +
            "printf '__W__=%s\\n' \"$(dumpsys deviceidle whitelist | grep -c lightsout.monitor)\"; " +
            "printf '__S__=%s\\n' \"$(dumpsys activity services lightsout.monitor | grep -c GuardianService)\"; " +
            "printf '__K__=%s\\n' \"$(settings get system str_killbackgroud_pkg_white_list)\"; " +
            "printf '__U__=%s\\n' \"$(dumpsys package lightsout.monitor | grep 'User 0:' | head -n 1)\"";
        var raw = await adb.ShellAsync([script], token);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in raw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = line.Split('=', 2);
            if (pair.Length == 2 && pair[0].StartsWith("__", StringComparison.Ordinal)) values[pair[0]] = pair[1];
        }
        bool accessibility = (values.GetValueOrDefault("__A__") ?? "").Split(':').Contains(AccessibilityService, StringComparer.Ordinal);
        bool whitelisted = int.TryParse(values.GetValueOrDefault("__W__"), out var white) && white > 0;
        bool service = int.TryParse(values.GetValueOrDefault("__S__"), out var running) && running > 0;
        bool killExempt = (values.GetValueOrDefault("__K__") ?? "")
            .Split(',', StringSplitOptions.TrimEntries).Contains(PackageId, StringComparer.Ordinal);
        bool stopped = (values.GetValueOrDefault("__U__") ?? "").Contains("stopped=true", StringComparison.Ordinal);
        return new CompanionHealth(accessibility, whitelisted, service, killExempt, stopped);
    }

    /// <summary>Status line and the most recent passes, newest last.</summary>
    internal sealed record GuardianReport(string Status, string History, GuardianConfig Config)
    {
        internal string[] Passes => History.Length == 0
            ? []
            : History.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>The display's guardian settings, as it reports them back.</summary>
    internal sealed record GuardianConfig(bool Enabled, int Interval)
    {
        internal static GuardianConfig Parse(string text)
        {
            bool enabled = true;
            int interval = 120;
            foreach (var part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = part.Split('=', 2);
                if (pair.Length != 2) continue;
                if (pair[0] == "enabled") enabled = pair[1] != "0";
                else if (pair[0] == "interval" && int.TryParse(pair[1], out var seconds)) interval = seconds;
            }
            return new GuardianConfig(enabled, interval);
        }
    }

    /// <summary>The states that let the guardian come back without help.</summary>
    internal sealed record CompanionHealth(bool Accessibility, bool Whitelisted, bool Service, bool KillExempt, bool Stopped)
    {
        internal bool Ok => Accessibility && Whitelisted && Service && KillExempt && !Stopped;

        internal string Describe()
        {
            if (Ok) return "齐全，待机时不会被系统清掉";
            List<string> missing = [];
            if (!KillExempt) missing.Add("不在待机豁免名单，待机仍会被系统停止（改完要重启电视一次）");
            if (Stopped) missing.Add("被系统停止，打开一次电视端界面即可恢复");
            if (!Service) missing.Add("常驻服务未运行");
            if (!Accessibility) missing.Add("无障碍未启用（打开电视端界面会写回）");
            if (!Whitelisted) missing.Add("不在待机白名单");
            return string.Join("；", missing);
        }
    }
}
