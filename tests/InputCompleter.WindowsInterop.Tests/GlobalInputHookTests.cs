using Xunit;

namespace InputCompleter.WindowsInterop.Tests;

public sealed class GlobalInputHookTests
{
    [Fact]
    public async Task InstallsAndUninstallsHooksOnDedicatedMessageThread()
    {
        await using GlobalInputHook hook = new();

        await hook.StartAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CannotRestartDisposedHook()
    {
        GlobalInputHook hook = new();
        await hook.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => hook.StartAsync(TestContext.Current.CancellationToken));
    }
}
