using System.Runtime.InteropServices;

namespace LightsOut.App.MonitorTools;

/// <summary>
/// 照上游 windows.py 的做法，用 DXGI 的 IDXGIOutput6.GetDesc1().ColorSpace 判断 HDR：
/// 只有 RGB_FULL_G2084_NONE_P2020 才算 Windows 正在输出 HDR。
///
/// 不用 DisplayConfig 的 advancedColorEnabled 位——这台机器上关掉 HDR 之后那一位仍然是 1
/// （10-bit 高级色还开着），会把 SDR 误判成 HDR，HDR 区块和 HDR 档位都会挂着不走。
/// </summary>
internal static class WindowsHdrState
{
    private const int RgbFullG2084NoneP2020 = 12;
    private const int AttachedToDesktopOffset = 80;
    private const int ColorSpaceOffset = 100;
    private const int OutputDescSize = 152;

    private static readonly Guid FactoryIid = new("7b7166ec-21c7-44ae-b21a-c9ae321ae369");
    private static readonly Guid Output6Iid = new("068346e8-aaec-4b84-add7-137f513f77a1");

    /// <summary>True/False when an attached output reports a colour space, null when DXGI is unavailable.</summary>
    internal static bool? TryRead()
    {
        try { return Read(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException
            or ArgumentException or OverflowException) { return null; }
    }

    private static bool? Read()
    {
        var factoryIid = FactoryIid;
        if (CreateDXGIFactory(ref factoryIid, out var factory) != 0 || factory == IntPtr.Zero) return null;
        try
        {
            var enumAdapters = Method<EnumIndexed>(factory, 7);
            bool found = false;
            for (uint index = 0; ; index++)
            {
                if (enumAdapters(factory, index, out var adapter) != 0 || adapter == IntPtr.Zero) break;
                try
                {
                    var enumOutputs = Method<EnumIndexed>(adapter, 7);
                    for (uint outputIndex = 0; ; outputIndex++)
                    {
                        if (enumOutputs(adapter, outputIndex, out var output) != 0 || output == IntPtr.Zero) break;
                        try
                        {
                            var query = Method<QueryInterface>(output, 0);
                            var output6Iid = Output6Iid;
                            if (query(output, ref output6Iid, out var output6) != 0 || output6 == IntPtr.Zero) continue;
                            try
                            {
                                var desc = Marshal.AllocHGlobal(OutputDescSize);
                                try
                                {
                                    var getDesc = Method<GetDesc1>(output6, 27);
                                    if (getDesc(output6, desc) == 0 && Marshal.ReadInt32(desc, AttachedToDesktopOffset) != 0)
                                    {
                                        found = true;
                                        if (Marshal.ReadInt32(desc, ColorSpaceOffset) == RgbFullG2084NoneP2020) return true;
                                    }
                                }
                                finally { Marshal.FreeHGlobal(desc); }
                            }
                            finally { Release(output6); }
                        }
                        finally { Release(output); }
                    }
                }
                finally { Release(adapter); }
            }
            return found ? false : null;
        }
        finally { Release(factory); }
    }

    private static T Method<T>(IntPtr instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    private static void Release(IntPtr instance) => Method<ReleaseDelegate>(instance, 2)(instance);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory(ref Guid riid, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumIndexed(IntPtr self, uint index, out IntPtr item);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterface(IntPtr self, ref Guid iid, out IntPtr item);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1(IntPtr self, IntPtr desc);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReleaseDelegate(IntPtr self);
}
