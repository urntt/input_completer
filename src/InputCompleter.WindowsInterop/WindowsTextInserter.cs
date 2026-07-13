using System.ComponentModel;
using InputCompleter.Core;

namespace InputCompleter.WindowsInterop;

public sealed class WindowsTextInserter : ITextInserter
{
    private readonly IContextSource _contextSource;
    private readonly UnicodeInputSender _sender;

    public WindowsTextInserter(IContextSource contextSource, UnicodeInputSender? sender = null)
    {
        _contextSource = contextSource ?? throw new ArgumentNullException(nameof(contextSource));
        _sender = sender ?? new UnicodeInputSender();
    }

    public async ValueTask<TextInsertionResultV1> InsertAsync(
        ContextSnapshotV1 snapshot,
        string text,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(text);
        cancellationToken.ThrowIfCancellationRequested();

        if (text.Length == 0)
        {
            return TextInsertionResultV1.Inserted;
        }

        ContextSnapshotV1? currentSnapshot = await _contextSource
            .CaptureAsync(snapshot.Target, snapshot.Revision, cancellationToken)
            .ConfigureAwait(false);
        if (currentSnapshot is null || !SnapshotConsistency.Matches(snapshot, currentSnapshot))
        {
            return new TextInsertionResultV1(TextInsertionStatus.TargetChanged, "snapshot-changed");
        }

        if (currentSnapshot.Target.IsPassword ||
            currentSnapshot.Target.IsSecureDesktop ||
            currentSnapshot.Target.IsCredentialUi ||
            currentSnapshot.Target.IsElevated)
        {
            return new TextInsertionResultV1(TextInsertionStatus.AccessDenied, "sensitive-target");
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            _sender.Send(text);
            return TextInsertionResultV1.Inserted;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 5)
        {
            return new TextInsertionResultV1(TextInsertionStatus.AccessDenied, "send-input-access-denied");
        }
        catch (Win32Exception)
        {
            return new TextInsertionResultV1(TextInsertionStatus.Failed, "send-input-failed");
        }
    }
}

public static class SnapshotConsistency
{
    public static bool Matches(
        ContextSnapshotV1 expected,
        ContextSnapshotV1 current,
        double caretTolerance = 2d)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentOutOfRangeException.ThrowIfNegative(caretTolerance);

        return expected.Target.Identity.Matches(current.Target.Identity)
            && string.Equals(expected.TextBeforeCaret, current.TextBeforeCaret, StringComparison.Ordinal)
            && string.Equals(expected.TextAfterCaret, current.TextAfterCaret, StringComparison.Ordinal)
            && expected.SelectionStart == current.SelectionStart
            && expected.SelectionLength == current.SelectionLength
            && expected.IsImeComposing == current.IsImeComposing
            && WithinTolerance(expected.Caret.X, current.Caret.X, caretTolerance)
            && WithinTolerance(expected.Caret.Y, current.Caret.Y, caretTolerance)
            && WithinTolerance(expected.Caret.Width, current.Caret.Width, caretTolerance)
            && WithinTolerance(expected.Caret.Height, current.Caret.Height, caretTolerance);
    }

    private static bool WithinTolerance(double expected, double current, double tolerance)
    {
        return double.IsFinite(expected)
            && double.IsFinite(current)
            && Math.Abs(expected - current) <= tolerance;
    }
}
