using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LightsOut.App.MonitorTools;

internal sealed record MenuItem(string Package, string Label, int X, int Y, bool Selected);

internal static partial class DisplayMenu
{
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
}
