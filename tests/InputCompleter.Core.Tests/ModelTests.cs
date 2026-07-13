using InputCompleter.Core;

namespace InputCompleter.Core.Tests;

public sealed class ModelTests
{
    [Fact]
    public void LimitContext_TakesNearestPrefixAndSuffix()
    {
        var snapshot = TestData.CreateSnapshot(
            7,
            prefix: "0123456789",
            suffix: "abcdefghij");

        var limited = snapshot.LimitContext(4, 3);

        Assert.Equal("6789", limited.TextBeforeCaret);
        Assert.Equal("abc", limited.TextAfterCaret);
        Assert.Equal(7, limited.Revision);
        Assert.Same(snapshot.Target, limited.Target);
    }

    [Fact]
    public void TargetIdentity_MatchesProcessNameCaseInsensitivelyButRequiresControlIdentity()
    {
        var identity = TestData.CreateTarget("Notepad.exe").Identity;
        var equivalent = identity with { ProcessName = "notepad.EXE" };
        var differentControl = identity with { ControlRuntimeId = "control-2" };

        Assert.True(identity.Matches(equivalent));
        Assert.False(identity.Matches(differentControl));
        Assert.False(identity.Matches(null));
    }
}
