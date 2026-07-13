namespace InputCompleter.Core;

public enum SensitiveTargetReason
{
    None,
    Password,
    SecureDesktop,
    CredentialUi,
    Elevated,
    ExcludedApplication,
    Terminal,
    GameOrAntiCheat,
    TextCaptureUnsupported,
}

public sealed record SensitiveTargetDecisionV1(bool IsAllowed, SensitiveTargetReason Reason)
{
    public static SensitiveTargetDecisionV1 Allow { get; } = new(true, SensitiveTargetReason.None);

    public static SensitiveTargetDecisionV1 Deny(SensitiveTargetReason reason) => new(false, reason);
}

public sealed class DefaultSensitiveTargetPolicy : ISensitiveTargetPolicy
{
    public SensitiveTargetDecisionV1 Evaluate(TargetDescriptorV1 target, SettingsV1 settings)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(settings);

        if (target.IsSecureDesktop)
        {
            return SensitiveTargetDecisionV1.Deny(SensitiveTargetReason.SecureDesktop);
        }

        if (target.IsPassword)
        {
            return SensitiveTargetDecisionV1.Deny(SensitiveTargetReason.Password);
        }

        if (target.IsCredentialUi)
        {
            return SensitiveTargetDecisionV1.Deny(SensitiveTargetReason.CredentialUi);
        }

        if (target.IsElevated)
        {
            return SensitiveTargetDecisionV1.Deny(SensitiveTargetReason.Elevated);
        }

        if (target.IsTerminal)
        {
            return SensitiveTargetDecisionV1.Deny(SensitiveTargetReason.Terminal);
        }

        if (target.IsGameOrAntiCheat)
        {
            return SensitiveTargetDecisionV1.Deny(SensitiveTargetReason.GameOrAntiCheat);
        }

        if (!target.SupportsTextCapture)
        {
            return SensitiveTargetDecisionV1.Deny(SensitiveTargetReason.TextCaptureUnsupported);
        }

        var processName = NormalizeProcessName(target.Identity.ProcessName);
        if (settings.ExcludedApplications.Any(
                excluded => string.Equals(
                    NormalizeProcessName(excluded),
                    processName,
                    StringComparison.OrdinalIgnoreCase)))
        {
            return SensitiveTargetDecisionV1.Deny(SensitiveTargetReason.ExcludedApplication);
        }

        return SensitiveTargetDecisionV1.Allow;
    }

    private static string NormalizeProcessName(string processName) =>
        Path.GetFileNameWithoutExtension(processName.Trim());
}
