namespace LightsOut.App.MonitorTools;

internal sealed record SoundOutput(int Device, int ForceUse, bool HdmiSystemAudio, bool Spdif);

/// <summary>
/// Switches the audio output. The stored setting alone does not move the audio path, so the
/// panel tool retargets AudioService and asks TvService to save the new device.
/// </summary>
internal static class MonitorSound
{
    internal static readonly (int Id, string Label)[] Outputs = [(0, "本机扬声器"), (8, "HDMI eARC"), (5, "耳机孔")];

    internal static string Label(int device) => Outputs.FirstOrDefault(o => o.Id == device || (device == 3 && o.Id == 8)).Label ?? $"档位 {device}";

    internal static async Task<SoundOutput?> ReadAsync(MonitorAdb adb, CancellationToken token)
    {
        var result = await MonitorTool.RunAsync(adb, "SoundTool", ["get"], token);
        if (result.ContainsKey("error")) return null;
        int device = MonitorTool.Value(result, "device", -1);
        if (device < 0) return null;
        return new(device, MonitorTool.Value(result, "forceUse"), MonitorTool.Value(result, "hdmi") == 1, MonitorTool.Value(result, "spdif") == 1);
    }

    internal static async Task SetAsync(MonitorAdb adb, int device, CancellationToken token)
    {
        var result = await MonitorTool.RunAsync(adb, "SoundTool", ["set", device.ToString(System.Globalization.CultureInfo.InvariantCulture)], token);
        if (result.TryGetValue("error", out var error)) throw new IOException("电视没有接受这个声音输出：" + error);
        if (MonitorTool.Value(result, "confirmed") != 1) throw new IOException("已请求切换声音输出，电视没有确认当前设备。");
    }
}
