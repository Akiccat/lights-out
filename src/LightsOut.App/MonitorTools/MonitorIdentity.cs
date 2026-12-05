using System.Text.Json;
using LightsOut.Core;

namespace LightsOut.App.MonitorTools;

/// <summary>
/// 记住“这台显示器是谁”，而不只是“它上次在哪个地址”。
///
/// 这台 REDMI 智能显示器重启后 Wi-Fi MAC 会随机化，DHCP 也会换地址，两者都不能当身份。
/// 唯一稳定的是系统里的 <c>ro.serialno</c>：连过之后把它记下来，下次地址变了就靠它把设备认回来。
/// 序列号读不到时退化成只记地址，行为与旧版一致。
/// </summary>
internal sealed record MonitorIdentity(string Serial, string Address, string Model)
{
    public static MonitorIdentity? Load()
    {
        try
        {
            if (!File.Exists(MonitorAdb.IdentityFile))
                return Legacy();
            var identity = JsonFiles.Read<MonitorIdentity>(MonitorAdb.IdentityFile);
            return string.IsNullOrWhiteSpace(identity.Address) ? null : identity;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return Legacy();
        }
    }

    /// <summary>旧版本只写了 address.json（纯字符串），升级后按“没有序列号”的身份读回来。</summary>
    private static MonitorIdentity? Legacy()
    {
        try
        {
            if (!File.Exists(MonitorAdb.AddressFile)) return null;
            var address = JsonFiles.Read<string>(MonitorAdb.AddressFile);
            return string.IsNullOrWhiteSpace(address) ? null : new MonitorIdentity("", address, "");
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Save(MonitorIdentity identity)
    {
        try
        {
            JsonFiles.Write(MonitorAdb.IdentityFile, identity);
            JsonFiles.Write(MonitorAdb.AddressFile, identity.Address);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>序列号一致才算同一台；记录里没有序列号时只能按唯一候选接受。</summary>
    public bool Matches(MonitorAdb adb) =>
        Serial.Length > 0 && adb.Serial != null && string.Equals(Serial, adb.Serial, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 清掉很久没动过的其他设备目录。
    ///
    /// 有序列号的机器用哈希当目录名，永远只有一份；但序列号读不到的机器会退化成用「IP:端口」当键，
    /// DHCP 一换地址就多一个目录，旧预设留在那里没人认领。只删 90 天没写过的，正常换设备不受影响。
    /// </summary>
    internal static void PruneDeviceFolders(string keep)
    {
        var root = Path.Combine(ProductPaths.Root, "local", "monitor", "devices");
        if (!Directory.Exists(root)) return;
        var cutoff = DateTime.UtcNow - TimeSpan.FromDays(90);
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (string.Equals(Path.GetFileName(directory), keep, StringComparison.OrdinalIgnoreCase)) continue;
                if (Directory.GetLastWriteTimeUtc(directory) >= cutoff) continue;
                Directory.Delete(directory, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
