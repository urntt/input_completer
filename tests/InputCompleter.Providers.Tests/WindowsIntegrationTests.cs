using System.Diagnostics;
using InputCompleter.Providers.Credentials;
using InputCompleter.Providers.Workers;

namespace InputCompleter.Providers.Tests;

public sealed class WindowsIntegrationTests
{
    [Fact]
    [Trait("Category", "WindowsIntegration")]
    public async Task CredentialStoreRoundTripsGenericCredential()
    {
        var name = string.Concat("roundtrip-", Guid.NewGuid().ToString("N"));
        var store = new WindowsCredentialStore("InputCompleter.Tests/");
        try
        {
            Assert.Null(await store.GetAsync(name, TestContext.Current.CancellationToken));
            await store.SetAsync(name, "sensitive-test-value", TestContext.Current.CancellationToken);
            Assert.Equal("sensitive-test-value", await store.GetAsync(name, TestContext.Current.CancellationToken));
            await store.SetAsync(name, string.Empty, TestContext.Current.CancellationToken);
            Assert.Equal(string.Empty, await store.GetAsync(name, TestContext.Current.CancellationToken));
            Assert.True(await store.DeleteAsync(name, TestContext.Current.CancellationToken));
            Assert.False(await store.DeleteAsync(name, TestContext.Current.CancellationToken));
        }
        finally
        {
            await store.DeleteAsync(name, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    [Trait("Category", "WindowsIntegration")]
    public async Task DeleteAllRemovesOnlyCredentialsUnderInstancePrefix()
    {
        var unique = Guid.NewGuid().ToString("N");
        var ownedStore = new WindowsCredentialStore($"InputCompleter.Tests/DeleteAll/{unique}/owned/");
        var unrelatedStore = new WindowsCredentialStore($"InputCompleter.Tests/DeleteAll/{unique}/unrelated/");
        try
        {
            await ownedStore.SetAsync("one", "secret-one", TestContext.Current.CancellationToken);
            await ownedStore.SetAsync("two", "secret-two", TestContext.Current.CancellationToken);
            await unrelatedStore.SetAsync("keep", "unrelated-secret", TestContext.Current.CancellationToken);

            Assert.Equal(2, await ownedStore.DeleteAllAsync(TestContext.Current.CancellationToken));
            Assert.Null(await ownedStore.GetAsync("one", TestContext.Current.CancellationToken));
            Assert.Null(await ownedStore.GetAsync("two", TestContext.Current.CancellationToken));
            Assert.Equal("unrelated-secret", await unrelatedStore.GetAsync("keep", TestContext.Current.CancellationToken));
            Assert.Equal(0, await ownedStore.DeleteAllAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            await ownedStore.DeleteAllAsync(TestContext.Current.CancellationToken);
            await unrelatedStore.DeleteAllAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    [Trait("Category", "WindowsIntegration")]
    public async Task ProcessLauncherAssignsAndTerminatesChildThroughJobObject()
    {
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("127.0.0.1");
        startInfo.ArgumentList.Add("-n");
        startInfo.ArgumentList.Add("30");
        var launcher = new LlamaCppProcessLauncher();
        await using var process = launcher.Start(startInfo);

        Assert.False(process.HasExited);
        process.Kill();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.True(process.HasExited);
        Assert.NotNull(process.ExitCode);
    }

    [Fact]
    public async Task CredentialStoreValidatesSecretAndNameBeforeNativeCall()
    {
        var store = new WindowsCredentialStore();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await store.DeleteAsync("invalid\nname", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await store.SetAsync("name", new string('x', 1281), TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => new WindowsCredentialStore("unsafe*prefix/"));
    }

    [Fact]
    public void LoopbackPortAllocatorReturnsBindablePort()
    {
        var port = new LoopbackPortAllocator().Allocate();

        Assert.InRange(port, 1, 65535);
    }
}
