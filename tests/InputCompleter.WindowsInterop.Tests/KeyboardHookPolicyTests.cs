using InputCompleter.Core;
using Xunit;

namespace InputCompleter.WindowsInterop.Tests;

public sealed class KeyboardHookPolicyTests
{
    private static readonly TargetIdentityV1 Target = new((nint)123, 7, "editor", "control");

    [Fact]
    public void PlainTabClaimsMatchingCandidate()
    {
        TabClaim claim = CreateClaim();

        HookDisposition result = KeyboardHookPolicy.EvaluateKeyDown(
            KeyboardHookPolicy.VirtualKeyTab,
            InputModifiers.None,
            false,
            Target.WindowHandle,
            claim,
            1_000);

        Assert.Equal(HookDisposition.SwallowAcceptedTab, result);
    }

    [Theory]
    [InlineData(InputModifiers.Shift)]
    [InlineData(InputModifiers.Control)]
    [InlineData(InputModifiers.Alt)]
    [InlineData(InputModifiers.Windows)]
    [InlineData(InputModifiers.Shift | InputModifiers.Control)]
    public void ModifiedTabAlwaysPassesThrough(InputModifiers modifiers)
    {
        HookDisposition result = KeyboardHookPolicy.EvaluateKeyDown(
            KeyboardHookPolicy.VirtualKeyTab,
            modifiers,
            false,
            Target.WindowHandle,
            CreateClaim(),
            1_000);

        Assert.Equal(HookDisposition.PassThrough, result);
    }

    [Fact]
    public void TabPassesThroughAfterClaimExpires()
    {
        TabClaim claim = CreateClaim() with { ExpiresAtTickCount64 = 999 };

        HookDisposition result = KeyboardHookPolicy.EvaluateKeyDown(
            KeyboardHookPolicy.VirtualKeyTab,
            InputModifiers.None,
            false,
            Target.WindowHandle,
            claim,
            1_000);

        Assert.Equal(HookDisposition.PassThrough, result);
    }

    [Fact]
    public void TabPassesThroughForDifferentForegroundWindow()
    {
        HookDisposition result = KeyboardHookPolicy.EvaluateKeyDown(
            KeyboardHookPolicy.VirtualKeyTab,
            InputModifiers.None,
            false,
            (nint)999,
            CreateClaim(),
            1_000);

        Assert.Equal(HookDisposition.PassThrough, result);
    }

    [Fact]
    public void PlainEscapeDismissesOnlyVisibleMatchingCandidate()
    {
        HookDisposition visible = KeyboardHookPolicy.EvaluateKeyDown(
            KeyboardHookPolicy.VirtualKeyEscape,
            InputModifiers.None,
            false,
            Target.WindowHandle,
            CreateClaim(),
            1_000);
        HookDisposition hidden = KeyboardHookPolicy.EvaluateKeyDown(
            KeyboardHookPolicy.VirtualKeyEscape,
            InputModifiers.None,
            false,
            Target.WindowHandle,
            null,
            1_000);

        Assert.Equal(HookDisposition.SwallowDismissedEscape, visible);
        Assert.Equal(HookDisposition.PassThrough, hidden);
    }

    [Theory]
    [InlineData(InputModifiers.Shift)]
    [InlineData(InputModifiers.Control)]
    [InlineData(InputModifiers.Alt)]
    [InlineData(InputModifiers.Windows)]
    [InlineData(InputModifiers.Control | InputModifiers.Shift)]
    public void ModifiedEscapeAlwaysPassesThrough(InputModifiers modifiers)
    {
        HookDisposition result = KeyboardHookPolicy.EvaluateKeyDown(
            KeyboardHookPolicy.VirtualKeyEscape,
            modifiers,
            false,
            Target.WindowHandle,
            CreateClaim(),
            1_000);

        Assert.Equal(HookDisposition.PassThrough, result);
    }

    [Fact]
    public void SelfInjectedEventIsIgnoredBeforeClaimEvaluation()
    {
        HookDisposition result = KeyboardHookPolicy.EvaluateKeyDown(
            KeyboardHookPolicy.VirtualKeyTab,
            InputModifiers.None,
            true,
            Target.WindowHandle,
            CreateClaim(),
            1_000);

        Assert.Equal(HookDisposition.IgnoreSelfInjected, result);
    }

    [Fact]
    public void OrdinaryKeyPassesThrough()
    {
        HookDisposition result = KeyboardHookPolicy.EvaluateKeyDown(
            0x41,
            InputModifiers.None,
            false,
            Target.WindowHandle,
            CreateClaim(),
            1_000);

        Assert.Equal(HookDisposition.PassThrough, result);
    }

    [Fact]
    public void OneHundredThousandUnclaimedEventsAreNeverSwallowed()
    {
        for (int index = 0; index < 100_000; index++)
        {
            HookDisposition result = KeyboardHookPolicy.EvaluateKeyDown(
                index % 255,
                InputModifiers.None,
                false,
                Target.WindowHandle,
                null,
                index);
            Assert.Equal(HookDisposition.PassThrough, result);
        }
    }

    private static TabClaim CreateClaim() => new(8, Target, "completion", 2_000);
}

public sealed class MouseHookPolicyTests
{
    [Theory]
    [InlineData(MouseHookPolicy.LeftButtonDown)]
    [InlineData(MouseHookPolicy.RightButtonDown)]
    [InlineData(MouseHookPolicy.MiddleButtonDown)]
    [InlineData(MouseHookPolicy.ExtraButtonDown)]
    [InlineData(MouseHookPolicy.MouseWheel)]
    [InlineData(MouseHookPolicy.MouseHorizontalWheel)]
    public void ClickAndScrollMessagesInvalidate(uint message)
    {
        Assert.True(MouseHookPolicy.ShouldInvalidate(message));
    }

    [Theory]
    [InlineData(0x0200)]
    [InlineData(0x0202)]
    [InlineData(0x0205)]
    [InlineData(0x0208)]
    public void MovementAndButtonUpMessagesDoNotDuplicateInvalidation(uint message)
    {
        Assert.False(MouseHookPolicy.ShouldInvalidate(message));
    }
}
