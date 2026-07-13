namespace InputCompleter.Providers.Credentials;

public interface ICredentialStore
{
    ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken = default);

    ValueTask SetAsync(string name, string secret, CancellationToken cancellationToken = default);

    ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken = default);
}
