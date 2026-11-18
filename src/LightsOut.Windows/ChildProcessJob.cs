using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LightsOut.Windows;

/// <summary>Kills a window-operation worker if its controlling process exits.</summary>
public sealed class ChildProcessJob : IDisposable
{
    private readonly SafeFileHandle handle;

    public ChildProcessJob()
    {
        handle = NativeMethods.CreateJobObject(0, null);
        if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var limits = new NativeMethods.JobExtendedLimit
        {
            Basic = new NativeMethods.JobBasicLimit { LimitFlags = 0x2000 } // KILL_ON_JOB_CLOSE
        };
        if (!NativeMethods.SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf<NativeMethods.JobExtendedLimit>()))
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new System.ComponentModel.Win32Exception(error);
        }
    }

    public void Add(Process process) => DesktopCatalog.Check(NativeMethods.AssignProcessToJobObject(handle, process.Handle), "保护窗口操作子进程");
    public void Dispose() => handle.Dispose();
}
