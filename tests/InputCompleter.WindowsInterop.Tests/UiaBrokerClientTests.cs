using Xunit;

namespace InputCompleter.WindowsInterop.Tests;

public sealed class UiaBrokerClientTests
{
    [Fact]
    public void DefaultRequestBudgetAllowsColdUiaCapture()
    {
        UiaBrokerClientOptions options = new();

        Assert.Equal(TimeSpan.FromMilliseconds(750), options.RequestTimeout);
        Assert.Equal(TimeSpan.FromSeconds(2), options.StartupTimeout);
    }

    [Fact]
    public async Task UpdateContextLimitsValidatesValues()
    {
        await using UiaBrokerClient client = new();

        client.UpdateContextLimits(4096, 512);
        Assert.Throws<ArgumentOutOfRangeException>(() => client.UpdateContextLimits(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => client.UpdateContextLimits(0, -1));
    }

    [Fact]
    public async Task StartsBrokerAndCompletesVersionedPipeRoundTrip()
    {
        DirectoryInfo outputDirectory = new(AppContext.BaseDirectory);
        string targetFramework = outputDirectory.Name;
        string configuration = outputDirectory.Parent!.Name;
        string repositoryRoot = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            ".."));
        string brokerPath = Path.Combine(
            repositoryRoot,
            "src",
            "InputCompleter.UiaBroker",
            "bin",
            configuration,
            targetFramework,
            "InputCompleter.UiaBroker.exe");
        Assert.True(File.Exists(brokerPath), $"Expected broker at {brokerPath}.");

        await using UiaBrokerClient client = new(new UiaBrokerClientOptions
        {
            ExecutablePath = brokerPath,
            StartupTimeout = TimeSpan.FromSeconds(5),
        });

        bool isHealthy = await client.PingAsync(TestContext.Current.CancellationToken);

        Assert.True(isHealthy);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RejectsNonPositiveTimeouts(int milliseconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UiaBrokerClient(new UiaBrokerClientOptions
        {
            RequestTimeout = TimeSpan.FromMilliseconds(milliseconds),
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UiaBrokerClient(new UiaBrokerClientOptions
        {
            StartupTimeout = TimeSpan.FromMilliseconds(milliseconds),
        }));
    }
}
