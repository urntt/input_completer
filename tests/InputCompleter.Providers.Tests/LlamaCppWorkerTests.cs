using System.Diagnostics;
using System.Net;
using System.Text;
using InputCompleter.Core;
using InputCompleter.Providers.OpenAI;
using InputCompleter.Providers.Workers;

namespace InputCompleter.Providers.Tests;

public sealed class LlamaCppWorkerTests
{
    [Fact]
    public async Task StartUsesLoopbackRandomApiKeyAndReusesHealthyProcess()
    {
        Uri? healthUri = null;
        string? healthAuthorization = null;
        var healthHandler = new StubHttpMessageHandler((request, _) =>
        {
            healthUri = request.RequestUri;
            healthAuthorization = request.Headers.Authorization?.Parameter;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var healthClient = new HttpClient(healthHandler);
        var launcher = new FakeProcessLauncher();
        var options = CreateOptions();
        await using var worker = new LlamaCppWorker(options, healthClient, launcher, new FixedPortAllocator(43123));

        var first = await worker.StartAsync(TestContext.Current.CancellationToken);
        var second = await worker.StartAsync(TestContext.Current.CancellationToken);

        Assert.Same(first, second);
        Assert.Equal(new Uri("http://127.0.0.1:43123/"), first.Endpoint);
        Assert.Equal(first.ApiKey, healthAuthorization);
        Assert.DoesNotContain(first.ApiKey, first.ToString(), StringComparison.Ordinal);
        Assert.Equal("b9966", LlamaCppWorker.SupportedLlamaCppBuild);
        Assert.Equal(new Uri("http://127.0.0.1:43123/health"), healthUri);
        Assert.Single(launcher.StartInfos);
        var arguments = launcher.StartInfos[0].ArgumentList.ToArray();
        AssertArgument(arguments, "--host", "127.0.0.1");
        AssertArgument(arguments, "--port", "43123");
        AssertArgument(arguments, "--api-key", first.ApiKey);
        AssertArgument(arguments, "--model", options.ModelPath);
        Assert.Contains("--no-webui", arguments);

        await worker.StopAsync(TestContext.Current.CancellationToken);
        Assert.True(launcher.Process.Killed);
        Assert.True(launcher.Process.Disposed);
    }

    [Fact]
    public async Task StartupCancellationAlwaysKillsAndDisposesProcess()
    {
        var healthHandler = new StubHttpMessageHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var healthClient = new HttpClient(healthHandler);
        var launcher = new FakeProcessLauncher();
        var options = CreateOptions() with { StartupTimeout = TimeSpan.FromSeconds(10) };
        await using var worker = new LlamaCppWorker(options, healthClient, launcher, new FixedPortAllocator(43124));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.StartAsync(cancellation.Token));

        Assert.True(launcher.Process.Killed);
        Assert.True(launcher.Process.Disposed);
        Assert.Null(worker.CurrentSession);
    }

    [Theory]
    [InlineData("--host")]
    [InlineData("--port=9000")]
    [InlineData("--api-key")]
    [InlineData("-m")]
    public void ConstructorRejectsAdditionalArgumentsThatOverrideSecurityBoundary(string argument)
    {
        var options = CreateOptions() with { AdditionalArguments = [argument] };
        using var healthClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));

        Assert.Throws<ArgumentException>(() =>
            new LlamaCppWorker(options, healthClient, new FakeProcessLauncher(), new FixedPortAllocator(43126)));
    }

    [Fact]
    public async Task LocalProviderUsesEphemeralWorkerCredentialAndStreamsCompletion()
    {
        using var healthClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var launcher = new FakeProcessLauncher();
        await using var worker = new LlamaCppWorker(CreateOptions(), healthClient, launcher, new FixedPortAllocator(43125));
        Uri? completionUri = null;
        string? completionApiKey = null;
        var completionHandler = new StubHttpMessageHandler((request, _) =>
        {
            completionUri = request.RequestUri;
            completionApiKey = request.Headers.Authorization?.Parameter;
            const string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"晴朗\"},\"finish_reason\":null}]}\n\n" +
                "data: [DONE]\n\n";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
            });
        });
        using var completionHttpClient = new HttpClient(completionHandler);
        var provider = new LlamaCppCompletionProvider(worker, new OpenAiCompatibleClient(completionHttpClient));
        var request = TestData.CreateRequest(
            new Uri("http://127.0.0.1:9999/"),
            CompletionProviderKind.LocalLlamaCpp,
            credentialName: null);

        var chunks = await TestData.CollectAsync(
            provider.CompleteAsync(request, TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);

        Assert.Equal(new Uri("http://127.0.0.1:43125/v1/chat/completions"), completionUri);
        Assert.Equal(worker.CurrentSession?.ApiKey, completionApiKey);
        Assert.Collection(
            chunks,
            chunk => Assert.Equal("晴朗", chunk.Delta),
            chunk => Assert.True(chunk.IsFinal));
    }

    [Fact]
    public async Task RestartReplacesProcessAndIsHealthyReportsCurrentState()
    {
        var healthy = true;
        using var healthClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(healthy ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable))));
        var launcher = new FakeProcessLauncher();
        await using var worker = new LlamaCppWorker(CreateOptions(), healthClient, launcher, new FixedPortAllocator(43127));

        var first = await worker.StartAsync(TestContext.Current.CancellationToken);
        Assert.True(await worker.IsHealthyAsync(TestContext.Current.CancellationToken));
        var second = await worker.RestartAsync(TestContext.Current.CancellationToken);

        Assert.NotSame(first, second);
        Assert.Equal(2, launcher.Processes.Count);
        Assert.True(launcher.Processes[0].Killed);
        healthy = false;
        Assert.False(await worker.IsHealthyAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReconfigureRestartsRunningWorkerWithUpdatedContextLimits()
    {
        using var healthClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var launcher = new FakeProcessLauncher();
        LlamaCppWorkerOptions initial = CreateOptions() with { ContextSize = 2048, MaximumTokens = 24 };
        await using var worker = new LlamaCppWorker(initial, healthClient, launcher, new FixedPortAllocator(43131));
        await worker.StartAsync(TestContext.Current.CancellationToken);

        await worker.ReconfigureAsync(
            initial with { ContextSize = 4096, MaximumTokens = 48 },
            TestContext.Current.CancellationToken);

        Assert.Equal(2, launcher.Processes.Count);
        Assert.True(launcher.Processes[0].Killed);
        string[] arguments = launcher.StartInfos[1].ArgumentList.ToArray();
        AssertArgument(arguments, "--ctx-size", "4096");
        AssertArgument(arguments, "--n-predict", "48");
    }

    [Fact]
    public async Task ReconfigureEquivalentOptionsDoesNotRestartWorker()
    {
        using var healthClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var launcher = new FakeProcessLauncher();
        LlamaCppWorkerOptions options = CreateOptions();
        await using var worker = new LlamaCppWorker(options, healthClient, launcher, new FixedPortAllocator(43132));
        await worker.StartAsync(TestContext.Current.CancellationToken);

        await worker.ReconfigureAsync(options with { }, TestContext.Current.CancellationToken);

        Assert.Single(launcher.Processes);
    }

    [Fact]
    public async Task StartupFailureForExitedProcessCleansUp()
    {
        using var healthClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));
        var launcher = new FakeProcessLauncher { ExitImmediately = true };
        await using var worker = new LlamaCppWorker(CreateOptions(), healthClient, launcher, new FixedPortAllocator(43128));

        var exception = await Assert.ThrowsAsync<InputCompleter.Providers.ProviderException>(
            () => worker.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains("exited", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(launcher.Process.Disposed);
    }

    [Fact]
    public async Task StartupTimeoutCleansUpProcess()
    {
        using var healthClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));
        var launcher = new FakeProcessLauncher();
        var options = CreateOptions() with
        {
            StartupTimeout = TimeSpan.FromMilliseconds(30),
            HealthPollInterval = TimeSpan.FromMilliseconds(5),
        };
        await using var worker = new LlamaCppWorker(options, healthClient, launcher, new FixedPortAllocator(43129));

        await Assert.ThrowsAsync<TimeoutException>(() => worker.StartAsync(TestContext.Current.CancellationToken));

        Assert.True(launcher.Process.Killed);
        Assert.True(launcher.Process.Disposed);
    }

    [Fact]
    public async Task DisabledLocalProviderDoesNotStartWorker()
    {
        using var healthClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var launcher = new FakeProcessLauncher();
        await using var worker = new LlamaCppWorker(CreateOptions(), healthClient, launcher, new FixedPortAllocator(43130));
        using var completionClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("Completion HTTP should not be called.")));
        var provider = new LlamaCppCompletionProvider(worker, new OpenAiCompatibleClient(completionClient));
        var request = TestData.CreateRequest(
            new Uri("http://127.0.0.1:9999/"),
            CompletionProviderKind.LocalLlamaCpp,
            credentialName: null,
            enabled: false);

        await Assert.ThrowsAsync<InputCompleter.Providers.ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(request, TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));
        Assert.Empty(launcher.Processes);
    }

    private static LlamaCppWorkerOptions CreateOptions()
    {
        return new LlamaCppWorkerOptions("C:\\InputCompleter\\llama-server.exe", "C:\\InputCompleter\\model.gguf")
        {
            StartupTimeout = TimeSpan.FromSeconds(2),
            ShutdownTimeout = TimeSpan.FromSeconds(1),
            HealthPollInterval = TimeSpan.FromMilliseconds(10),
        };
    }

    private static void AssertArgument(string[] arguments, string name, string expectedValue)
    {
        var index = Array.IndexOf(arguments, name);
        Assert.True(index >= 0, $"Argument {name} was not present.");
        Assert.True(index + 1 < arguments.Length, $"Argument {name} did not have a value.");
        Assert.Equal(expectedValue, arguments[index + 1]);
    }

    private sealed class FixedPortAllocator : ILoopbackPortAllocator
    {
        private readonly int port;

        public FixedPortAllocator(int port)
        {
            this.port = port;
        }

        public int Allocate() => port;
    }

    private sealed class FakeProcessLauncher : ILlamaCppProcessLauncher
    {
        public List<ProcessStartInfo> StartInfos { get; } = [];

        public List<FakeProcess> Processes { get; } = [];

        public bool ExitImmediately { get; init; }

        public FakeProcess Process => Processes[^1];

        public ILlamaCppProcess Start(ProcessStartInfo startInfo)
        {
            StartInfos.Add(startInfo);
            var process = new FakeProcess();
            if (ExitImmediately)
            {
                process.Exit();
            }

            Processes.Add(process);
            return process;
        }
    }

    private sealed class FakeProcess : ILlamaCppProcess
    {
        private readonly TaskCompletionSource exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Id => 12345;

        public bool HasExited { get; private set; }

        public int? ExitCode => HasExited ? 0 : null;

        public bool Killed { get; private set; }

        public bool Disposed { get; private set; }

        public void Kill()
        {
            Killed = true;
            HasExited = true;
            exit.TrySetResult();
        }

        public void Exit()
        {
            HasExited = true;
            exit.TrySetResult();
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            return exit.Task.WaitAsync(cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
