using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace InputCompleter.WindowsInterop;

public sealed class ChildProcessJob : IDisposable
{
    private readonly SafeFileHandle _job;
    private bool _disposed;

    public ChildProcessJob()
    {
        _job = NativeMethods.CreateJobObject(0, null);
        if (_job.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create a child-process job object.");
        }

        NativeMethods.JobObjectExtendedLimitInformation limits = new();
        limits.BasicLimitInformation.LimitFlags = NativeMethods.JobObjectLimitKillOnJobClose;
        if (!NativeMethods.SetInformationJobObject(
                _job,
                NativeMethods.JobObjectExtendedLimitInformationClass,
                in limits,
                (uint)Marshal.SizeOf<NativeMethods.JobObjectExtendedLimitInformation>()))
        {
            int error = Marshal.GetLastWin32Error();
            _job.Dispose();
            throw new Win32Exception(error, "Could not configure the child-process job object.");
        }
    }

    public void Assign(Process process)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(process);
        if (!NativeMethods.AssignProcessToJobObject(_job, process.Handle))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not assign the process to its lifetime job.");
        }
    }

    public void Terminate(uint exitCode = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!NativeMethods.TerminateJobObject(_job, exitCode))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not terminate the child-process job.");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _job.Dispose();
    }
}
