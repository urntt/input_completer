using InputCompleter.Core;

namespace InputCompleter.App.Runtime;

internal sealed class ApplicationSensitiveTargetPolicy : ISensitiveTargetPolicy
{
    private readonly ISensitiveTargetPolicy innerPolicy;
    private readonly int applicationProcessId;

    public ApplicationSensitiveTargetPolicy(
        int? applicationProcessId = null,
        ISensitiveTargetPolicy? innerPolicy = null)
    {
        this.applicationProcessId = applicationProcessId ?? Environment.ProcessId;
        this.innerPolicy = innerPolicy ?? new DefaultSensitiveTargetPolicy();
    }

    public SensitiveTargetDecisionV1 Evaluate(TargetDescriptorV1 target, SettingsV1 settings)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(settings);
        return target.Identity.ProcessId == applicationProcessId
            ? SensitiveTargetDecisionV1.Deny(SensitiveTargetReason.ExcludedApplication)
            : innerPolicy.Evaluate(target, settings);
    }
}
