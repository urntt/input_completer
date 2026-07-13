using InputCompleter.Core;

namespace InputCompleter.Core.Tests;

public sealed class SensitiveTargetPolicyTests
{
    [Fact]
    public void Evaluate_AllowsSupportedOrdinaryEditor()
    {
        var policy = new DefaultSensitiveTargetPolicy();

        var decision = policy.Evaluate(TestData.CreateTarget(), TestData.CreateSettings());

        Assert.True(decision.IsAllowed);
        Assert.Equal(SensitiveTargetReason.None, decision.Reason);
    }

    [Fact]
    public void Evaluate_DeniesEveryProtectedTargetCategory()
    {
        var ordinary = TestData.CreateTarget();
        var cases = new (TargetDescriptorV1 Target, SensitiveTargetReason Reason)[]
        {
            (ordinary with { IsPassword = true }, SensitiveTargetReason.Password),
            (ordinary with { IsSecureDesktop = true }, SensitiveTargetReason.SecureDesktop),
            (ordinary with { IsCredentialUi = true }, SensitiveTargetReason.CredentialUi),
            (ordinary with { IsElevated = true }, SensitiveTargetReason.Elevated),
            (ordinary with { IsTerminal = true }, SensitiveTargetReason.Terminal),
            (ordinary with { IsGameOrAntiCheat = true }, SensitiveTargetReason.GameOrAntiCheat),
            (ordinary with { SupportsTextCapture = false }, SensitiveTargetReason.TextCaptureUnsupported),
        };
        var policy = new DefaultSensitiveTargetPolicy();

        foreach (var testCase in cases)
        {
            var decision = policy.Evaluate(testCase.Target, TestData.CreateSettings());
            Assert.False(decision.IsAllowed);
            Assert.Equal(testCase.Reason, decision.Reason);
        }
    }

    [Fact]
    public void Evaluate_DeniesExcludedApplicationCaseInsensitively()
    {
        var settings = TestData.CreateSettings() with { ExcludedApplications = ["NOTEPAD"] };
        var policy = new DefaultSensitiveTargetPolicy();

        var decision = policy.Evaluate(TestData.CreateTarget("notepad.exe"), settings);

        Assert.False(decision.IsAllowed);
        Assert.Equal(SensitiveTargetReason.ExcludedApplication, decision.Reason);
    }
}
