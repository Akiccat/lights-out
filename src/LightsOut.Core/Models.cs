namespace LightsOut.Core;

public sealed record DisplayInfo(string DeviceName, string DeviceId, string FriendlyName,
    PixelRect Bounds, PixelRect WorkArea, bool IsPrimary);

public sealed record WindowIdentity(long Handle, int ProcessId, long ProcessStartUtcTicks,
    uint ThreadId, string ClassName, string ProcessName);

public sealed record WindowInfo(WindowIdentity Identity, string Title, PixelRect ClientArea,
    uint Dpi, bool IsMinimized, bool IsMaximized, bool IsTopmost, bool IsFullscreen = false);

public sealed record PlacementSnapshot(uint Flags, uint ShowCommand, PixelPoint MinPosition,
    PixelPoint MaxPosition, PixelRect NormalPosition);

public sealed record WindowSnapshot(WindowIdentity Identity, uint Style, uint ExtendedStyle,
    PixelRect WindowArea, PixelRect ClientArea, PlacementSnapshot Placement,
    bool IsTopmost);

public enum WindowScaling { Auto, PositionOnly, DirectUnlock, ThumbnailOnly }

public sealed record SessionRecord(int SchemaVersion, Guid Id, int HostProcessId,
    long HostStartUtcTicks, DateTimeOffset CreatedAt, WindowSnapshot Original,
    DisplayInfo Display, LayoutPlan Layout, bool UseThumbnail = false, bool PositionOnly = false)
{
    public string WindowTag => $"LightsOut.Session.{Id:N}";
}

public sealed record OperationResult(bool Success, string Message, PixelRect? ActualClientArea = null,
    bool TargetGone = false);

public sealed record ActiveSession(Guid Id, int HostProcessId, long HostStartUtcTicks,
    string ControlPipeName, PixelRect RequestedClientArea, bool Shrink = false);
