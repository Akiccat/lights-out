using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LightsOut.App.MonitorTools;

internal sealed record MenuItem(string Package, string Label, int X, int Y, bool Selected);
internal sealed record MenuShortcut(string Label, string[] Names);

internal static partial class DisplayMenu
{
    public static readonly MenuShortcut[] Picture =
    [
        new("画面模式", ["画面模式", "图像模式"]), new("背光", ["背光", "背光调节"]),
        new("自动亮度", ["自动调整亮度", "光感", "环境光感应"]), new("黑色级别", ["黑色级别", "黑电平"]),
        new("对比度", ["对比度"]), new("饱和度", ["饱和度"]), new("色调", ["色调"]), new("锐度", ["锐度"]),
        new("色温与 RGB", ["色温", "色温调节"]), new("分区控光", ["精密控光", "分区控光", "局部调光"]),
        new("HDR 色调映射", ["HDR色调映射", "HDR色调", "色调映射"]), new("动态清晰度", ["动态清晰度"]),
        new("运动补偿", ["运动补偿", "MEMC"]), new("响应时间", ["响应时间"]), new("色域", ["色域", "色彩空间"]),
        new("恢复画面默认值", ["恢复默认", "恢复默认值", "恢复默认设置"])
    ];
    public static readonly MenuShortcut[] Games =
    [
        new("320 Hz", ["320Hz", "双模", "疾速模式"]), new("FreeSync", ["FreeSync", "FreeSync Premium", "自适应同步"]),
        new("准星", ["准星", "游戏准星"]), new("动态准星", ["动态准星"]), new("狙击镜", ["狙击镜"]),
        new("夜视", ["夜视", "狙击镜夜视"]), new("帧率计数器", ["帧率计数器", "FPS计数器", "刷新率显示"]),
        new("秒表", ["秒表"]), new("定时器", ["定时器", "计时器"])
    ];
    public static readonly MenuShortcut[] Lights =
    [
        new("灯光模式", ["灯光模式", "炫彩灯", "屏幕灯", "氛围灯"]), new("灯光亮度", ["灯光亮度", "亮度"]),
        new("照明色温", ["照明色温", "色温"]), new("纯色颜色", ["纯色颜色", "灯光颜色", "颜色"])
    ];

    [GeneratedRegex(@"^\[(\d+),(\d+)\]\[(\d+),(\d+)\]$")]
    private static partial Regex Bounds();

    internal static async Task<List<MenuItem>> ReadAsync(MonitorAdb adb, CancellationToken token)
    {
        // The kernel and the device's own settings app perform all changes. Read the current
        // on-screen controls so options that differ across firmware remain usable.
        var path = "/data/local/tmp/lightsout-menu-" + Guid.NewGuid().ToString("N") + ".xml";
        var xml = await adb.ShellAsync(["uiautomator", "dump", "--compressed", path, ">/dev/null", "&&",
            "cat", path, ";", "rm", "-f", path], token);
        var start = xml.IndexOf('<');
        if (start < 0 || xml.Length > 2_000_000) throw new IOException("无法读取屏上菜单，可使用方向键操作显示器。");
        using var reader = XmlReader.Create(new StringReader(xml[start..]),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 2_000_000 });
        var doc = XDocument.Load(reader);
        var items = new List<MenuItem>();
        foreach (var node in doc.Descendants("node"))
        {
            var package = (string?)node.Attribute("package") ?? "";
            if (!(package.StartsWith("com.xiaomi.") || package.StartsWith("com.mitv.") ||
                package is "com.android.tv.settings" or "com.android.settings" or "com.android.systemui")) continue;
            var label = ((string?)node.Attribute("text"))?.Trim();
            if (string.IsNullOrEmpty(label)) label = ((string?)node.Attribute("content-desc"))?.Trim();
            if (string.IsNullOrEmpty(label) || label.Length > 96 ||
                node.AncestorsAndSelf().Any(n => (string?)n.Attribute("enabled") == "false")) continue;
            var bounds = Bounds().Match((string?)node.Attribute("bounds") ?? "");
            if (!bounds.Success) continue;
            var coordinates = bounds.Groups.Values.Skip(1).Select(g => int.Parse(g.Value)).ToArray();
            if (coordinates[2] <= coordinates[0] || coordinates[3] <= coordinates[1]) continue;
            items.Add(new MenuItem(package, label, (coordinates[0] + coordinates[2]) / 2, (coordinates[1] + coordinates[3]) / 2,
                (string?)node.Attribute("selected") == "true" || (string?)node.Attribute("checked") == "true"));
        }
        return items.Distinct().Take(100).ToList();
    }

    internal static async Task SelectAsync(MonitorAdb adb, MenuItem item, CancellationToken token)
    {
        // Menus can time out while the pointer is on the PC; re-check the target before tapping.
        var current = await ReadAsync(adb, token);
        if (!current.Any(n => n.Package == item.Package && n.Label == item.Label && n.X == item.X && n.Y == item.Y))
            throw new IOException("屏上菜单已变化，请刷新后再选。");
        await adb.ShellAsync(["input", "tap", item.X.ToString(), item.Y.ToString()], token);
    }

    private static MenuItem? Find(IEnumerable<MenuItem> items, IEnumerable<string> names)
    {
        static string Normalize(string s) => s.Replace(" ", "").ToUpperInvariant();
        foreach (var name in names)
        {
            var matches = items.Where(i => Normalize(i.Label) == Normalize(name)).ToArray();
            if (matches.Length == 1) return matches[0];
        }
        return null;
    }

    public static async Task<bool> NavigateAsync(MonitorAdb adb, string[] group, string[] names, CancellationToken token)
    {
        List<MenuItem> current;
        try { current = await ReadAsync(adb, token); }
        catch (IOException) { current = []; }
        var target = Find(current, names);
        if (target == null && Find(current, group) == null)
        {
            await adb.ShellAsync(["input", "keyevent", "KEYCODE_MENU"], token);
            await Task.Delay(350, token);
            current = await ReadAsync(adb, token);
            target = Find(current, names);
        }
        if (target == null && Find(current, group) is { } parent)
        {
            await SelectAsync(adb, parent, token);
            await Task.Delay(300, token);
            target = Find(await ReadAsync(adb, token), names);
        }
        if (target == null) return false;
        await SelectAsync(adb, target, token);
        return true;
    }
}
