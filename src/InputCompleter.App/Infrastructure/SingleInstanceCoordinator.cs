using System.Security.Principal;

namespace InputCompleter.App.Infrastructure;

internal sealed class SingleInstanceCoordinator : IDisposable
{
    private readonly string nameSuffix = GetNameSuffix();
    private Mutex? mutex;
    private EventWaitHandle? showEvent;
    private EventWaitHandle? shutdownEvent;
    private CancellationTokenSource? listenerCancellation;

    public event EventHandler? ShowSettingsRequested;

    public event EventHandler? ShutdownRequested;

    public bool TryAcquire()
    {
        mutex = new Mutex(true, $"Local\\InputCompleter.Mutex.{nameSuffix}", out bool created);
        if (!created)
        {
            mutex.Dispose();
            mutex = null;
            return false;
        }

        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\InputCompleter.Show.{nameSuffix}");
        shutdownEvent = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\InputCompleter.Shutdown.{nameSuffix}");
        return true;
    }

    public void SignalShowSettings() => Signal($"Local\\InputCompleter.Show.{nameSuffix}");

    public void SignalShutdown() => Signal($"Local\\InputCompleter.Shutdown.{nameSuffix}");

    public void StartListening()
    {
        if (showEvent is null || shutdownEvent is null)
        {
            throw new InvalidOperationException("The single-instance coordinator does not own the application mutex.");
        }

        listenerCancellation = new CancellationTokenSource();
        _ = Task.Run(() => Listen(listenerCancellation.Token));
    }

    public void Dispose()
    {
        listenerCancellation?.Cancel();
        listenerCancellation?.Dispose();
        showEvent?.Dispose();
        shutdownEvent?.Dispose();
        mutex?.ReleaseMutex();
        mutex?.Dispose();
    }

    private static string GetNameSuffix()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value?.Replace('-', '_') ?? Environment.UserName;
    }

    private static void Signal(string name)
    {
        try
        {
            using EventWaitHandle handle = EventWaitHandle.OpenExisting(name);
            handle.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
        }
    }

    private void Listen(CancellationToken cancellationToken)
    {
        WaitHandle[] handles = [showEvent!, shutdownEvent!, cancellationToken.WaitHandle];
        while (!cancellationToken.IsCancellationRequested)
        {
            int result = WaitHandle.WaitAny(handles);
            if (result == 0)
            {
                ShowSettingsRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (result == 1)
            {
                ShutdownRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                break;
            }
        }
    }
}
