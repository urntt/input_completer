using InputCompleter.Core;

namespace InputCompleter.Providers.Credentials;

public interface IProviderApiKeyResolver
{
    ValueTask<string?> ResolveAsync(ProviderProfileV1 profile, CancellationToken cancellationToken = default);
}

public sealed class CredentialApiKeyResolver : IProviderApiKeyResolver
{
    private readonly ICredentialStore credentialStore;

    public CredentialApiKeyResolver(ICredentialStore credentialStore)
    {
        this.credentialStore = credentialStore ?? throw new ArgumentNullException(nameof(credentialStore));
    }

    public ValueTask<string?> ResolveAsync(ProviderProfileV1 profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return string.IsNullOrWhiteSpace(profile.CredentialName)
            ? ValueTask.FromResult<string?>(null)
            : credentialStore.GetAsync(profile.CredentialName, cancellationToken);
    }
}
