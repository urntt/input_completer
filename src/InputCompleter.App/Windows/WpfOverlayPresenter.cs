using System.Windows.Threading;
using InputCompleter.Core;

namespace InputCompleter.App.Windows;

internal sealed class WpfOverlayPresenter : IOverlayPresenter
{
    private readonly Dispatcher dispatcher;
    private readonly OverlayWindow window;
    private int isClosed;

    public WpfOverlayPresenter(Dispatcher dispatcher, string textColor)
    {
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        window = dispatcher.Invoke(() =>
        {
            OverlayWindow overlay = new();
            overlay.SetTextColor(textColor);
            return overlay;
        });
    }

    public void UpdateTextColor(string textColor)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref isClosed) != 0, this);
        dispatcher.Invoke(() => window.SetTextColor(textColor));
    }

    public async ValueTask ShowAsync(ContextSnapshotV1 snapshot, string completion, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref isClosed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        await dispatcher.InvokeAsync(() => window.ShowSuggestion(snapshot, completion), DispatcherPriority.Render, cancellationToken);
    }

    public async ValueTask HideAsync(CancellationToken cancellationToken)
    {
        if (dispatcher.HasShutdownStarted || Volatile.Read(ref isClosed) != 0)
        {
            return;
        }

        await dispatcher.InvokeAsync(window.HideSuggestion, DispatcherPriority.Send, cancellationToken);
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref isClosed, 1) != 0)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            window.Close();
        }
        else if (!dispatcher.HasShutdownStarted)
        {
            dispatcher.Invoke(window.Close);
        }
    }
}
