namespace InputCompleter.Core;

public enum CompletionState
{
    Idle,
    Debouncing,
    Capturing,
    Generating,
    Visible,
    Accepting,
}

public enum InputChangeKind
{
    TextInput,
    Focus,
    Selection,
    Caret,
    Mouse,
    Settings,
}

public enum CompletionKey
{
    Other,
    Tab,
    Escape,
}

[Flags]
public enum CompletionKeyModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    Windows = 8,
}

public readonly record struct KeyEventV1(
    CompletionKey Key,
    CompletionKeyModifiers Modifiers,
    bool IsKeyDown,
    bool IsSelfInjected = false);

public enum KeyHandlingDecisionV1
{
    PassThrough,
    SuppressAcceptedTab,
    SuppressDismissedEscape,
}

public sealed record VisibleCompletionV1(
    long Revision,
    TargetIdentityV1 Target,
    string Text,
    DateTimeOffset CreatedAt);

public sealed record CompletionCoordinatorStatusV1(
    CompletionState State,
    long Revision,
    SensitiveTargetReason? BlockedReason = null,
    string? FailureCode = null);

public sealed class CompletionCoordinatorStatusChangedEventArgs : EventArgs
{
    public CompletionCoordinatorStatusChangedEventArgs(CompletionCoordinatorStatusV1 status)
    {
        Status = status;
    }

    public CompletionCoordinatorStatusV1 Status { get; }
}
