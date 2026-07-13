using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace InputCompleter.Providers.Workers;

public interface ILlamaCppProcess : IAsyncDisposable
{
    int Id { get; }

    bool HasExited { get; }

    int? ExitCode { get; }

    void Kill();

    Task WaitForExitAsync(CancellationToken cancellationToken = default);
}

public interface ILlamaCppProcessLauncher
{
    ILlamaCppProcess Start(ProcessStartInfo startInfo);
}

public sealed class LlamaCppProcessLauncher : ILlamaCppProcessLauncher
{
    public ILlamaCppProcess Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("llama.cpp did not start.");
        try
        {
            var job = ProcessJob.CreateAndAssign(process);
            return new LlamaCppProcess(process, job);
        }
        catch
        {
            TryKill(process);
            process.Dispose();
            throw;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }

    private sealed class LlamaCppProcess : ILlamaCppProcess
    {
        private readonly Process process;
        private readonly ProcessJob job;
        private bool disposed;

        public LlamaCppProcess(Process process, ProcessJob job)
        {
            this.process = process;
            this.job = job;
        }

        public int Id => process.Id;

        public bool HasExited => process.HasExited;

        public int? ExitCode => process.HasExited ? process.ExitCode : null;

        public void Kill()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            TryKill(process);
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return process.WaitForExitAsync(cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            if (!disposed)
            {
                disposed = true;
                job.Dispose();
                process.Dispose();
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class ProcessJob : IDisposable
    {
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;
        private const int JobObjectExtendedLimitInformationClass = 9;
        private readonly SafeFileHandle handle;

        private ProcessJob(SafeFileHandle handle)
        {
            this.handle = handle;
        }

        public static ProcessJob CreateAndAssign(Process process)
        {
            var handle = CreateJobObject(IntPtr.Zero, null);
            if (handle.IsInvalid)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create a process Job Object.");
            }

            var job = new ProcessJob(handle);
            try
            {
                var information = new JobObjectExtendedLimitInformation
                {
                    BasicLimitInformation = new JobObjectBasicLimitInformation
                    {
                        LimitFlags = JobObjectLimitKillOnJobClose,
                    },
                };
                if (!SetInformationJobObject(
                        handle,
                        JobObjectExtendedLimitInformationClass,
                        ref information,
                        (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not configure the process Job Object.");
                }

                if (!AssignProcessToJobObject(handle, process.SafeHandle))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not assign llama.cpp to its Job Object.");
                }

                return job;
            }
            catch
            {
                job.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            handle.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectExtendedLimitInformation
        {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObject(IntPtr securityAttributes, string? name);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(
            SafeFileHandle job,
            int informationClass,
            ref JobObjectExtendedLimitInformation information,
            uint informationLength);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    }
}
