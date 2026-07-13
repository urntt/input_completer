using System.Threading.Channels;
using InputCompleter.Core;

namespace InputCompleter.WindowsInterop;

[Flags]
public enum InputModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    Windows = 8,
}

public enum GlobalInputEventKind
{
    KeyDown,
    KeyUp,
    Mouse,
    CandidateAccepted,
    CandidateDismissed,
    AcceptBarrierAborted,
    FocusChanged,
}

public readonly record struct GlobalInputEvent(
    GlobalInputEventKind Kind,
    int VirtualKey,
    InputModifiers Modifiers,
    long Timestamp,
    nint WindowHandle,
    long Revision,
    TargetIdentityV1? ClaimedTarget,
    string? ClaimedText,
    long AcceptBarrierId,
    bool IsInjected);

public sealed record TabClaim(
    long Revision,
    TargetIdentityV1 Target,
    string Text,
    long ExpiresAtTickCount64);

public enum HookDisposition
{
    PassThrough,
    SwallowAcceptedTab,
    SwallowDismissedEscape,
    IgnoreSelfInjected,
}

public static class KeyboardHookPolicy
{
    public const int VirtualKeyTab = 0x09;
    public const int VirtualKeyEscape = 0x1B;

    public static HookDisposition EvaluateKeyDown(
        int virtualKey,
        InputModifiers modifiers,
        bool isSelfInjected,
        nint foregroundWindow,
        TabClaim? claim,
        long nowTickCount64)
    {
        if (isSelfInjected)
        {
            return HookDisposition.IgnoreSelfInjected;
        }

        bool claimIsValid = claim is not null
            && claim.ExpiresAtTickCount64 >= nowTickCount64
            && claim.Target.WindowHandle == foregroundWindow;

        if (virtualKey == VirtualKeyTab && modifiers == InputModifiers.None && claimIsValid)
        {
            return HookDisposition.SwallowAcceptedTab;
        }

        if (virtualKey == VirtualKeyEscape && modifiers == InputModifiers.None && claimIsValid)
        {
            return HookDisposition.SwallowDismissedEscape;
        }

        return HookDisposition.PassThrough;
    }
}

public static class MouseHookPolicy
{
    public const uint LeftButtonUp = 0x0202;
    public const uint LeftButtonDown = 0x0201;
    public const uint RightButtonUp = 0x0205;
    public const uint RightButtonDown = 0x0204;
    public const uint MiddleButtonUp = 0x0208;
    public const uint MiddleButtonDown = 0x0207;
    public const uint MouseWheel = 0x020A;
    public const uint ExtraButtonUp = 0x020C;
    public const uint ExtraButtonDown = 0x020B;
    public const uint MouseHorizontalWheel = 0x020E;

    public static bool ShouldInvalidate(uint message)
    {
        return message is LeftButtonDown
            or RightButtonDown
            or MiddleButtonDown
            or ExtraButtonDown
            or MouseWheel
            or MouseHorizontalWheel;
    }
}

internal static class InputEventChannel
{
    public static Channel<GlobalInputEvent> Create()
    {
        return Channel.CreateUnbounded<GlobalInputEvent>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
    }
}
