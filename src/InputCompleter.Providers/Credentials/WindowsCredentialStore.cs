using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace InputCompleter.Providers.Credentials;

public sealed class WindowsCredentialStore : ICredentialStore
{
    private const int ErrorNotFound = 1168;
    private const int MaxCredentialBlobSize = 2560;
    private const uint CredentialTypeGeneric = 1;
    private const uint CredentialPersistLocalMachine = 2;
    private readonly string targetPrefix;

    public WindowsCredentialStore(string targetPrefix = "InputCompleter/")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPrefix);
        if (targetPrefix.IndexOfAny(['*', '\0', '\r', '\n']) >= 0)
        {
            throw new ArgumentException("A credential target prefix may not contain wildcards or control characters.", nameof(targetPrefix));
        }

        this.targetPrefix = targetPrefix;
    }

    public ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var target = GetTarget(name);

        if (!CredRead(target, CredentialTypeGeneric, 0, out var credentialPointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                return ValueTask.FromResult<string?>(null);
            }

            throw CreateException("read", error);
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(credentialPointer);
            if (credential.CredentialBlobSize == 0)
            {
                return ValueTask.FromResult<string?>(string.Empty);
            }

            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize > MaxCredentialBlobSize)
            {
                throw new CredentialStoreException("Windows Credential Manager returned an invalid secret.", 0);
            }

            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            try
            {
                return ValueTask.FromResult<string?>(Encoding.Unicode.GetString(bytes));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            CredFree(credentialPointer);
        }
    }

    public ValueTask SetAsync(string name, string secret, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secret);
        cancellationToken.ThrowIfCancellationRequested();

        var bytes = Encoding.Unicode.GetBytes(secret);
        if (bytes.Length > MaxCredentialBlobSize)
        {
            throw new ArgumentOutOfRangeException(nameof(secret), $"A credential may not exceed {MaxCredentialBlobSize} bytes when encoded as UTF-16.");
        }

        var handle = default(GCHandle);
        try
        {
            if (bytes.Length > 0)
            {
                handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            }

            var credential = new NativeCredential
            {
                Type = CredentialTypeGeneric,
                TargetName = GetTarget(name),
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = bytes.Length == 0 ? IntPtr.Zero : handle.AddrOfPinnedObject(),
                Persist = CredentialPersistLocalMachine,
                UserName = Environment.UserName,
            };

            if (!CredWrite(ref credential, 0))
            {
                throw CreateException("write", Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            if (handle.IsAllocated)
            {
                handle.Free();
            }

            CryptographicOperations.ZeroMemory(bytes);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (CredDelete(GetTarget(name), CredentialTypeGeneric, 0))
        {
            return ValueTask.FromResult(true);
        }

        var error = Marshal.GetLastWin32Error();
        if (error == ErrorNotFound)
        {
            return ValueTask.FromResult(false);
        }

        throw CreateException("delete", error);
    }

    public ValueTask<int> DeleteAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var filter = string.Concat(targetPrefix, "*");
        if (!CredEnumerate(filter, 0, out var count, out var credentialsPointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                return ValueTask.FromResult(0);
            }

            throw CreateException("enumerate", error);
        }

        try
        {
            if (credentialsPointer == IntPtr.Zero || count > int.MaxValue / IntPtr.Size)
            {
                throw new CredentialStoreException("Windows Credential Manager returned an invalid credential list.", 0);
            }

            var deleted = 0;
            for (var index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var offset = checked((int)index * IntPtr.Size);
                var itemPointer = Marshal.ReadIntPtr(credentialsPointer, offset);
                if (itemPointer == IntPtr.Zero)
                {
                    continue;
                }

                var credential = Marshal.PtrToStructure<NativeCredential>(itemPointer);
                if (credential.Type != CredentialTypeGeneric ||
                    credential.TargetName is null ||
                    !credential.TargetName.StartsWith(targetPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                if (CredDelete(credential.TargetName, CredentialTypeGeneric, 0))
                {
                    deleted++;
                    continue;
                }

                var error = Marshal.GetLastWin32Error();
                if (error != ErrorNotFound)
                {
                    throw CreateException("delete", error);
                }
            }

            return ValueTask.FromResult(deleted);
        }
        finally
        {
            CredFree(credentialsPointer);
        }
    }

    private static CredentialStoreException CreateException(string operation, int error)
    {
        var detail = new Win32Exception(error).Message;
        return new CredentialStoreException($"Failed to {operation} a Windows credential: {detail}", error);
    }

    private string GetTarget(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            throw new ArgumentException("Credential names may not contain control characters.", nameof(name));
        }

        return string.Concat(targetPrefix, name);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string? TargetName;
        public string? Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref NativeCredential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredEnumerate(string filter, uint flags, out uint count, out IntPtr credentials);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern void CredFree(IntPtr credential);
}
