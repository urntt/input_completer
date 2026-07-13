namespace InputCompleter.Providers.Credentials;

public sealed class CredentialStoreException : Exception
{
    public CredentialStoreException(string message, int nativeErrorCode)
        : base(message)
    {
        NativeErrorCode = nativeErrorCode;
    }

    public int NativeErrorCode { get; }
}
