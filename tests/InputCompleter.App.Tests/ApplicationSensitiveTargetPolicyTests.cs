using InputCompleter.App.Runtime;
using InputCompleter.App.Infrastructure;
using InputCompleter.Core;

namespace InputCompleter.App.Tests;

public sealed class ApplicationSensitiveTargetPolicyTests
{
    [Fact]
    public void Evaluate_AlwaysRejectsTheSettingsApplicationProcess()
    {
        const int protectedProcessId = 42;
        TargetDescriptorV1 target = CreateTarget(protectedProcessId);
        SettingsV1 settings = SettingsV1.CreateDefault(AppSettingsStore.CreateDefaultLocalProvider());
        ApplicationSensitiveTargetPolicy policy = new(protectedProcessId);

        SensitiveTargetDecisionV1 decision = policy.Evaluate(target, settings);

        Assert.False(decision.IsAllowed);
        Assert.Equal(SensitiveTargetReason.ExcludedApplication, decision.Reason);
    }

    [Fact]
    public void Evaluate_DelegatesOtherProcessesToTheCorePolicy()
    {
        SettingsV1 settings = SettingsV1.CreateDefault(AppSettingsStore.CreateDefaultLocalProvider());
        ApplicationSensitiveTargetPolicy policy = new(applicationProcessId: 42);

        SensitiveTargetDecisionV1 decision = policy.Evaluate(CreateTarget(43), settings);

        Assert.True(decision.IsAllowed);
    }

    private static TargetDescriptorV1 CreateTarget(int processId) => new(
        new TargetIdentityV1((nint)100, processId, "InputCompleter.App", "settings-field"),
        false,
        false,
        false,
        false,
        false,
        false,
        true);
}
