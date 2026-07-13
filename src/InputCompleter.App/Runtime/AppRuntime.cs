using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using InputCompleter.App.Infrastructure;
using InputCompleter.App.Windows;
using InputCompleter.Core;
using InputCompleter.Providers;
using InputCompleter.Providers.Credentials;
using InputCompleter.Providers.Models;
using InputCompleter.Providers.OpenAI;
using InputCompleter.Providers.Workers;
using InputCompleter.WindowsInterop;
using Microsoft.Win32;

namespace InputCompleter.App.Runtime;

internal sealed class AppRuntime : IAsyncDisposable
{
    private const string DefaultModelId = "qwen2.5-1.5b-instruct-q4_k_m";
    private static readonly TimeSpan StartupStageTimeout = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions DiagnosticJsonOptions = new() { WriteIndented = true };
    private readonly AppSettingsStore settingsStore;
    private readonly Dispatcher dispatcher;
    private readonly HttpClient providerHttpClient;
    private readonly HttpClient modelHttpClient;
    private readonly HttpClient healthHttpClient;
    private readonly WindowsCredentialStore credentialStore = new();
    private readonly ModelArtifactV1 modelArtifact;
    private readonly string modelDirectory;
    private readonly string modelPath;
    private readonly CancellationTokenSource lifetime = new();
    private readonly object statusGate = new();
    private readonly SemaphoreSlim modelOperationGate = new(1, 1);
    private readonly ConcurrentDictionary<long, CancellationTokenSource> acceptanceBarriers = new();
    private readonly ConcurrentDictionary<CompletionState, long> coordinatorStateCounts = new();
    private readonly ConcurrentDictionary<GlobalInputEventKind, long> inputEventKindCounts = new();
    private readonly TaskCompletionSource inputLoopStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private GlobalInputHook? inputHook;
    private UiaBrokerClient? contextSource;
    private WpfOverlayPresenter? overlayPresenter;
    private LlamaCppWorker? localWorker;
    private CompletionCoordinator? coordinator;
    private Task? inputTask;
    private bool modelVerified;
    private bool startupCompleted;
    private bool disposed;
    private long inputEventCount;
    private string? lastCoordinatorFailureCode;
    private string? lastKeyDiagnostic;
    private RuntimeStatus status;

    public AppRuntime(AppSettingsStore settingsStore, SettingsV1 settings, Dispatcher dispatcher)
    {
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        status = RuntimeStatus.Starting(settings.Enabled);

        providerHttpClient = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            CheckCertificateRevocationList = true,
        })
        { Timeout = Timeout.InfiniteTimeSpan };
        modelHttpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        healthHttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        providerHttpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("InputCompleter", "0.1.0-beta.2"));
        modelHttpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("InputCompleter", "0.1.0-beta.2"));

        modelArtifact = ModelManifestCatalog.GetRequired(DefaultModelId);
        modelDirectory = Path.Combine(AppPaths.ModelsDirectory, modelArtifact.Id, modelArtifact.Revision);
        modelPath = Path.Combine(modelDirectory, modelArtifact.FileName);
    }

    public event EventHandler<RuntimeStatus>? StatusChanged;

    public SettingsV1 Settings { get; private set; }

    public RuntimeStatus Status
    {
        get
        {
            lock (statusGate)
            {
                return status;
            }
        }
    }

    public bool IsModelInstalled => modelVerified && File.Exists(modelPath);

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        Stopwatch stopwatch = Stopwatch.StartNew();
        using CancellationTokenSource slowStartup = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
        Task slowStartupLog = LogSlowStartupAsync(stopwatch, slowStartup.Token);
        try
        {
            await StartCoreAsync(linked.Token).ConfigureAwait(false);
            startupCompleted = true;
            SetStatus(RuntimeStatus.Ready(Settings.Enabled));
            RedactingFileLogger.Shared.Info("runtime_started", new Dictionary<string, object?>
            {
                ["elapsedMilliseconds"] = stopwatch.ElapsedMilliseconds,
            });
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            startupCompleted = false;
            RuntimeStatus failedStatus = Status;
            string phase = failedStatus.StartupPhase ?? "unknown";
            SetStatus(new RuntimeStatus(Settings.Enabled, RuntimeHealth.Error, "error", "runtime_start_failed", phase, failedStatus.ProgressPercent, failedStatus.PhaseStartedAt));
            RedactingFileLogger.Shared.Error("runtime_start_failed", exception, new Dictionary<string, object?>
            {
                ["startupPhase"] = phase,
                ["elapsedMilliseconds"] = stopwatch.ElapsedMilliseconds,
            });
            throw;
        }
        finally
        {
            slowStartup.Cancel();
            try
            {
                await slowStartupLog.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task LogSlowStartupAsync(Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        RuntimeStatus current = Status;
        RedactingFileLogger.Shared.Info("runtime_start_slow", new Dictionary<string, object?>
        {
            ["startupPhase"] = current.StartupPhase ?? "unknown",
            ["elapsedMilliseconds"] = stopwatch.ElapsedMilliseconds,
        });
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        SetStatus(RuntimeStatus.StartingPhase(Settings.Enabled, "checking-model-record"));
        modelVerified = await VerifyInstalledModelAsync(cancellationToken).ConfigureAwait(false);

        await StartupStageRunner.RunAsync(
            "initializing-overlay",
            StartupStageTimeout,
            async stageToken =>
            {
                string brokerPath = Path.Combine(AppContext.BaseDirectory, "UiaBroker", "InputCompleter.UiaBroker.exe");
                contextSource = new UiaBrokerClient(new UiaBrokerClientOptions
                {
                    ExecutablePath = brokerPath,
                    RequestTimeout = TimeSpan.FromMilliseconds(750),
                    MaximumPrefixCharacters = Settings.MaximumPrefixCharacters,
                    MaximumSuffixCharacters = Settings.MaximumSuffixCharacters,
                });
                overlayPresenter = await dispatcher
                    .InvokeAsync(() => new WpfOverlayPresenter(dispatcher, Settings.GhostTextColor))
                    .Task
                    .WaitAsync(stageToken)
                    .ConfigureAwait(false);
            },
            phase => SetStatus(RuntimeStatus.StartingPhase(Settings.Enabled, phase)),
            cancellationToken).ConfigureAwait(false);
        WindowsTextInserter inserter = new(contextSource!);

        await StartupStageRunner.RunAsync(
            "initializing-coordinator",
            StartupStageTimeout,
            _ =>
            {
                localWorker = new LlamaCppWorker(CreateWorkerOptions(Settings), healthHttpClient);
                OpenAiCompatibleClient rawClient = new(providerHttpClient);
                LlamaCppCompletionProvider localProvider = new(localWorker, rawClient);
                OpenAiCompatibleCompletionProvider remoteProvider = new(
                    rawClient,
                    new CredentialApiKeyResolver(credentialStore));
                RoutingCompletionProvider routingProvider = new(localProvider, remoteProvider);
                coordinator = new CompletionCoordinator(
                    contextSource!,
                    routingProvider,
                    overlayPresenter!,
                    inserter,
                    new ApplicationSensitiveTargetPolicy(),
                    GetEffectiveCoordinatorSettings(Settings));
                coordinator.StatusChanged += CoordinatorOnStatusChanged;
                return Task.CompletedTask;
            },
            phase => SetStatus(RuntimeStatus.StartingPhase(Settings.Enabled, phase)),
            cancellationToken).ConfigureAwait(false);

        await StartupStageRunner.RunAsync(
            "starting-input-hooks",
            StartupStageTimeout,
            async stageToken =>
            {
                inputHook = new GlobalInputHook();
                await inputHook.StartAsync(stageToken).ConfigureAwait(false);
                inputTask = Task.Run(() => ProcessInputEventsGuardedAsync(lifetime.Token), lifetime.Token);
                await inputLoopStarted.Task.WaitAsync(stageToken).ConfigureAwait(false);
            },
            phase => SetStatus(RuntimeStatus.StartingPhase(Settings.Enabled, phase)),
            cancellationToken).ConfigureAwait(false);
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public async Task ApplySettingsAsync(SettingsV1 settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Settings = settings;
        if (coordinator is not null)
        {
            await coordinator.ApplySettingsAsync(GetEffectiveCoordinatorSettings(settings), cancellationToken).ConfigureAwait(false);
        }

        contextSource?.UpdateContextLimits(
            settings.MaximumPrefixCharacters,
            settings.MaximumSuffixCharacters);
        overlayPresenter?.UpdateTextColor(settings.GhostTextColor);
        if (localWorker is not null)
        {
            await localWorker.ReconfigureAsync(CreateWorkerOptions(settings), cancellationToken).ConfigureAwait(false);
        }

        if (startupCompleted)
        {
            SetStatus(RuntimeStatus.Ready(settings.Enabled));
        }
    }

    public void SetEnabled(bool enabled)
    {
        SettingsV1 updated = Settings with { Enabled = enabled };
        settingsStore.Save(updated);
        _ = ApplySettingsAsync(updated);
    }

    public async Task EnsureModelAsync(IProgress<ModelOperationProgress>? progress, CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        await modelOperationGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (IsModelInstalled)
            {
                progress?.Report(new ModelOperationProgress(100, "SHA-256 verified"));
                return;
            }

            ModelInstaller installer = CreateModelInstaller();
            Progress<ModelDownloadProgress>? adapter = progress is null
                ? null
                : new Progress<ModelDownloadProgress>(value => progress.Report(new ModelOperationProgress(
                    Math.Clamp(value.Fraction * 100d, 0d, 100d),
                    $"{FormatBytes(value.BytesReceived)} / {FormatBytes(value.TotalBytes)}")));
            await installer.EnsureInstalledAsync(modelArtifact, modelDirectory, adapter, linked.Token).ConfigureAwait(false);
            modelVerified = true;
            ModelVerificationCache.Write(modelPath, modelArtifact);
            if (localWorker is not null)
            {
                await localWorker.RestartAsync(linked.Token).ConfigureAwait(false);
            }

            if (coordinator is not null)
            {
                await coordinator.ApplySettingsAsync(GetEffectiveCoordinatorSettings(Settings), linked.Token).ConfigureAwait(false);
            }

            progress?.Report(new ModelOperationProgress(100, "SHA-256 verified"));
        }
        finally
        {
            modelOperationGate.Release();
        }
    }

    public async Task ImportModelAsync(
        string sourcePath,
        IProgress<ModelOperationProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        await modelOperationGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            progress?.Report(new ModelOperationProgress(0, "Copying and verifying…"));
            if (localWorker is not null)
            {
                await localWorker.StopAsync(linked.Token).ConfigureAwait(false);
            }

            ModelInstaller installer = CreateModelInstaller();
            await installer.ImportAndActivateAsync(modelArtifact, sourcePath, modelDirectory, linked.Token).ConfigureAwait(false);
            modelVerified = true;
            ModelVerificationCache.Write(modelPath, modelArtifact);
            if (localWorker is not null)
            {
                await localWorker.StartAsync(linked.Token).ConfigureAwait(false);
            }

            if (coordinator is not null)
            {
                await coordinator.ApplySettingsAsync(GetEffectiveCoordinatorSettings(Settings), linked.Token).ConfigureAwait(false);
            }

            progress?.Report(new ModelOperationProgress(100, "SHA-256 verified"));
        }
        finally
        {
            modelOperationGate.Release();
        }
    }

    public async Task DeleteModelAsync(CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        await modelOperationGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (localWorker is not null)
            {
                await localWorker.StopAsync(linked.Token).ConfigureAwait(false);
            }

            string fullDirectory = Path.GetFullPath(modelDirectory);
            string root = string.Concat(Path.GetFullPath(AppPaths.ModelsDirectory).TrimEnd(Path.DirectorySeparatorChar), Path.DirectorySeparatorChar);
            if (!fullDirectory.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The model directory escaped the managed model root.");
            }

            if (Directory.Exists(fullDirectory))
            {
                Directory.Delete(fullDirectory, true);
            }

            modelVerified = false;
            if (coordinator is not null)
            {
                await coordinator.ApplySettingsAsync(GetEffectiveCoordinatorSettings(Settings), linked.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            modelOperationGate.Release();
        }
    }

    public ValueTask SaveCredentialAsync(string name, string secret, CancellationToken cancellationToken = default) =>
        credentialStore.SetAsync(name, secret, cancellationToken);

    public ValueTask<bool> DeleteCredentialAsync(string name, CancellationToken cancellationToken = default) =>
        credentialStore.DeleteAsync(name, cancellationToken);

    public async Task TestEndpointAsync(Uri endpoint, string model, string? apiKey, CancellationToken cancellationToken = default)
    {
        ProviderProfileV1 profile = new(
            "connection-test",
            "Connection test",
            CompletionProviderKind.OpenAiCompatible,
            endpoint,
            model,
            null,
            true,
            1);
        TargetDescriptorV1 target = new(
            new TargetIdentityV1(0, 0, "connection-test", "connection-test"),
            false, false, false, false, false, false, true);
        ContextSnapshotV1 snapshot = new(
            1,
            target,
            "Complete this short neutral test: The weather is",
            string.Empty,
            0,
            0,
            CaretRectangleV1.Empty,
            false,
            DateTimeOffset.UtcNow);
        CompletionRequestV1 request = new(
            Guid.NewGuid(), 1, snapshot, profile, 512, 4, 24, 1);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        OpenAiCompatibleClient client = new(providerHttpClient);
        await foreach (CompletionChunkV1 chunk in client.CompleteAsync(request, profile, string.IsNullOrEmpty(apiKey) ? null : apiKey, timeout.Token).ConfigureAwait(false))
        {
            if (chunk.IsFinal)
            {
                return;
            }
        }
    }

    public string GetDiagnosticSummary()
    {
        CompletionCoordinatorStatusV1? coordinatorStatus = coordinator?.Status;
        return string.Join(
            Environment.NewLine,
            $"Input Completer: {GetProductVersion()}",
            $"OS: {Environment.OSVersion.VersionString}",
            $"Process: {(Environment.Is64BitProcess ? "x64" : "x86")}",
            $"Enabled: {Settings.Enabled}",
            $"Runtime: {Status.State} ({Status.DetailCode ?? "none"})",
            $"Startup phase: {Status.StartupPhase ?? "none"}",
            $"Phase elapsed: {(Status.PhaseStartedAt is { } phaseStarted ? Math.Max(0, (DateTimeOffset.UtcNow - phaseStarted).TotalMilliseconds).ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " ms" : "none")}",
            $"Startup progress: {(Status.ProgressPercent is { } progress ? $"{progress:F1}%" : "none")}",
            $"Coordinator: {coordinatorStatus?.State.ToString() ?? "not-started"}",
            $"Coordinator states: {FormatCoordinatorStateCounts()}",
            $"Last coordinator failure: {lastCoordinatorFailureCode ?? "none"}",
            $"Input events: {Interlocked.Read(ref inputEventCount)}",
            $"Input event kinds: {FormatInputEventKindCounts()}",
            $"Last key: {lastKeyDiagnostic ?? "none"}",
            $"Context capture: {contextSource?.LastDiagnosticCode ?? "none"}",
            $"Revision: {coordinatorStatus?.Revision ?? 0}",
            $"Model installed: {IsModelInstalled}",
            $"Provider: {Settings.SelectedProviderId}",
            "Content logging: disabled");
    }

    private static string GetProductVersion()
    {
        string? informational = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        int metadataIndex = informational?.IndexOf('+') ?? -1;
        return metadataIndex > 0 ? informational![..metadataIndex] : informational ?? "unknown";
    }

    public async Task ExportDiagnosticsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        await using FileStream file = new(destinationPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);
        using ZipArchive archive = new(file, ZipArchiveMode.Create, leaveOpen: true);
        await WriteZipEntryAsync(archive, "summary.txt", GetDiagnosticSummary(), cancellationToken).ConfigureAwait(false);
        var redactedSettings = new
        {
            Settings.SchemaVersion,
            Settings.Enabled,
            Settings.DebounceMilliseconds,
            Settings.MaximumPrefixCharacters,
            Settings.MaximumSuffixCharacters,
            Settings.ModelContextTokens,
            Settings.MaximumCompletionTokens,
            Settings.MaximumCompletionCharacters,
            Settings.SelectedProviderId,
            Settings.CloudProvidersEnabled,
            excludedApplicationCount = Settings.ExcludedApplications.Count,
            providers = Settings.ProviderProfiles.Select(static profile => new
            {
                profile.Id,
                profile.Kind,
                endpoint = profile.Kind == CompletionProviderKind.OpenAiCompatible
                    ? $"{profile.Endpoint.Scheme}://{profile.Endpoint.Host}"
                    : "loopback",
                profile.Enabled,
            }),
        };
        await WriteZipEntryAsync(
            archive,
            "settings-redacted.json",
            JsonSerializer.Serialize(redactedSettings, DiagnosticJsonOptions),
            cancellationToken).ConfigureAwait(false);

        string logPath = RedactingFileLogger.GetLogPath();
        if (File.Exists(logPath))
        {
            ZipArchiveEntry logEntry = archive.CreateEntry("recent-log.jsonl", CompressionLevel.Fastest);
            await using Stream destination = logEntry.Open();
            await using FileStream source = new(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        // Close the dispatcher-owned overlay before the first asynchronous wait. WPF calls
        // application teardown on the UI thread, which must not be blocked by a later dispatch.
        overlayPresenter?.Close();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        lifetime.Cancel();
        foreach (CancellationTokenSource acceptance in acceptanceBarriers.Values)
        {
            acceptance.Cancel();
        }

        await modelOperationGate.WaitAsync().ConfigureAwait(false);
        modelOperationGate.Release();

        if (inputTask is not null)
        {
            try
            {
                await inputTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (inputHook is not null)
        {
            await inputHook.DisposeAsync().ConfigureAwait(false);
        }

        foreach (KeyValuePair<long, CancellationTokenSource> pair in acceptanceBarriers)
        {
            if (acceptanceBarriers.TryRemove(pair.Key, out CancellationTokenSource? acceptance))
            {
                acceptance.Dispose();
            }
        }

        if (coordinator is not null)
        {
            coordinator.StatusChanged -= CoordinatorOnStatusChanged;
            await coordinator.DisposeAsync().ConfigureAwait(false);
        }

        if (localWorker is not null)
        {
            await localWorker.DisposeAsync().ConfigureAwait(false);
        }

        if (contextSource is not null)
        {
            await contextSource.DisposeAsync().ConfigureAwait(false);
        }

        providerHttpClient.Dispose();
        modelHttpClient.Dispose();
        healthHttpClient.Dispose();
        modelOperationGate.Dispose();
        lifetime.Dispose();
    }

    private async Task ProcessInputEventsAsync(CancellationToken cancellationToken)
    {
        await foreach (GlobalInputEvent input in inputHook!.ReadEventsAsync(cancellationToken).ConfigureAwait(false))
        {
            Interlocked.Increment(ref inputEventCount);
            inputEventKindCounts.AddOrUpdate(input.Kind, 1, static (_, count) => count + 1);
            if (input.Kind is GlobalInputEventKind.KeyDown or GlobalInputEventKind.KeyUp)
            {
                lastKeyDiagnostic = $"vk=0x{input.VirtualKey:X2}, modifiers={input.Modifiers}, injected={input.IsInjected}";
            }

            CompletionCoordinator? activeCoordinator = coordinator;
            if (activeCoordinator is null)
            {
                continue;
            }

            switch (input.Kind)
            {
                case GlobalInputEventKind.CandidateAccepted:
                    BeginCandidateAcceptance(activeCoordinator, input, cancellationToken);
                    break;
                case GlobalInputEventKind.CandidateDismissed:
                    activeCoordinator.TryDismissClaimedCandidate(
                        input.Revision,
                        input.ClaimedTarget,
                        input.ClaimedText);
                    break;
                case GlobalInputEventKind.Mouse:
                    activeCoordinator.NotifyChange(InputChangeKind.Mouse);
                    break;
                case GlobalInputEventKind.AcceptBarrierAborted:
                    if (acceptanceBarriers.TryGetValue(input.AcceptBarrierId, out CancellationTokenSource? acceptance))
                    {
                        acceptance.Cancel();
                    }

                    activeCoordinator.NotifyChange(InputChangeKind.Caret);
                    break;
                case GlobalInputEventKind.FocusChanged:
                    activeCoordinator.NotifyChange(InputChangeKind.Focus);
                    break;
                // Self-injected events are filtered in the hook. Third-party injected input must
                // still invalidate the current revision because it may have changed the target text.
                case GlobalInputEventKind.KeyDown:
                    HandleOrdinaryKey(activeCoordinator, input.VirtualKey, input.Modifiers);
                    break;
            }
        }
    }

    private async Task ProcessInputEventsGuardedAsync(CancellationToken cancellationToken)
    {
        inputLoopStarted.TrySetResult();
        try
        {
            await ProcessInputEventsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            startupCompleted = false;
            SetStatus(new RuntimeStatus(Settings.Enabled, RuntimeHealth.Error, "error", "input_loop_failed", "input-loop"));
            RedactingFileLogger.Shared.Error("input_loop_failed", exception);
        }
    }

    private void BeginCandidateAcceptance(
        CompletionCoordinator activeCoordinator,
        GlobalInputEvent input,
        CancellationToken cancellationToken)
    {
        if (input.AcceptBarrierId <= 0)
        {
            return;
        }

        CancellationTokenSource acceptance = CancellationTokenSource.CreateLinkedTokenSource(
            lifetime.Token,
            cancellationToken);
        acceptance.CancelAfter(TimeSpan.FromMilliseconds(500));
        if (!acceptanceBarriers.TryAdd(input.AcceptBarrierId, acceptance))
        {
            acceptance.Dispose();
            inputHook?.CompleteAcceptBarrier(input.AcceptBarrierId, insertionSucceeded: false);
            return;
        }

        bool queued = activeCoordinator.TryBeginAcceptClaimedCandidate(
            input.Revision,
            input.ClaimedTarget,
            input.ClaimedText,
            out Task<TextInsertionResultV1> completion,
            acceptance.Token);
        if (!queued)
        {
            acceptanceBarriers.TryRemove(input.AcceptBarrierId, out _);
            acceptance.Dispose();
            inputHook?.CompleteAcceptBarrier(input.AcceptBarrierId, insertionSucceeded: false);
            return;
        }

        _ = CompleteCandidateAcceptanceAsync(input.AcceptBarrierId, completion, acceptance);
    }

    private async Task CompleteCandidateAcceptanceAsync(
        long barrierId,
        Task<TextInsertionResultV1> completion,
        CancellationTokenSource acceptance)
    {
        bool inserted = false;
        try
        {
            TextInsertionResultV1 result = await completion.ConfigureAwait(false);
            inserted = result.Status == TextInsertionStatus.Inserted;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            acceptanceBarriers.TryRemove(barrierId, out _);
            acceptance.Dispose();
            inputHook?.CompleteAcceptBarrier(barrierId, inserted);
        }
    }

    private void CoordinatorOnStatusChanged(object? sender, CompletionCoordinatorStatusChangedEventArgs e)
    {
        coordinatorStateCounts.AddOrUpdate(e.Status.State, 1, static (_, count) => count + 1);
        if (e.Status.FailureCode is not null)
        {
            lastCoordinatorFailureCode = e.Status.FailureCode;
        }

        if (e.Status.State == CompletionState.Visible && coordinator?.VisibleCompletion is { } candidate)
        {
            inputHook?.ArmTabClaim(new TabClaim(
                candidate.Revision,
                candidate.Target,
                candidate.Text,
                long.MaxValue));
        }
        else
        {
            inputHook?.InvalidateClaim();
        }

        RuntimeHealth health = e.Status.FailureCode is null ? RuntimeHealth.Ready : RuntimeHealth.Degraded;
        SetStatus(new RuntimeStatus(Settings.Enabled, health, e.Status.State.ToString().ToLowerInvariant(), e.Status.FailureCode));
    }

    private string FormatCoordinatorStateCounts()
    {
        string[] values = coordinatorStateCounts
            .OrderBy(static pair => pair.Key)
            .Select(static pair => $"{pair.Key.ToString().ToLowerInvariant()}={pair.Value}")
            .ToArray();
        return values.Length == 0 ? "none" : string.Join(',', values);
    }

    private string FormatInputEventKindCounts()
    {
        string[] values = inputEventKindCounts
            .OrderBy(static pair => pair.Key)
            .Select(static pair => $"{pair.Key.ToString().ToLowerInvariant()}={pair.Value}")
            .ToArray();
        return values.Length == 0 ? "none" : string.Join(',', values);
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff)
        {
            coordinator?.NotifyChange(InputChangeKind.Focus);
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Suspend)
        {
            coordinator?.NotifyChange(InputChangeKind.Focus);
        }
    }

    private void SetStatus(RuntimeStatus value)
    {
        lock (statusGate)
        {
            status = value;
        }

        StatusChanged?.Invoke(this, value);
    }

    private async Task<bool> VerifyInstalledModelAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(modelPath))
        {
            return false;
        }

        if (ModelVerificationCache.IsCurrent(modelPath, modelArtifact))
        {
            return true;
        }

        try
        {
            SetStatus(RuntimeStatus.StartingPhase(Settings.Enabled, "verifying-model", 0));
            double lastReportedPercent = -1;
            InlineProgress<ModelVerificationProgress> progress = new(value =>
            {
                if (value.Percent >= 100 || value.Percent - lastReportedPercent >= 0.5)
                {
                    lastReportedPercent = value.Percent;
                    SetStatus(RuntimeStatus.StartingPhase(Settings.Enabled, "verifying-model", value.Percent));
                }
            });
            await ModelArtifactVerifier
                .VerifyWithProgressAsync(modelPath, modelArtifact, progress, cancellationToken)
                .ConfigureAwait(false);
            ModelVerificationCache.Write(modelPath, modelArtifact);
            return true;
        }
        catch (ModelArtifactValidationException exception)
        {
            ModelVerificationCache.Delete(modelPath);
            RedactingFileLogger.Shared.Error("model_verification_failed", exception);
            return false;
        }
    }

    private LlamaCppWorkerOptions CreateWorkerOptions(SettingsV1 settings) =>
        new(Path.Combine(AppContext.BaseDirectory, "Runtime", "llama-server.exe"), modelPath)
        {
            ContextSize = settings.ModelContextTokens,
            MaximumTokens = settings.MaximumCompletionTokens,
            Threads = Math.Max(1, Environment.ProcessorCount - 2),
            StartupTimeout = TimeSpan.FromSeconds(30),
        };

    private SettingsV1 GetEffectiveCoordinatorSettings(SettingsV1 settings)
    {
        ProviderProfileV1? selected = settings.ProviderProfiles.FirstOrDefault(profile =>
            string.Equals(profile.Id, settings.SelectedProviderId, StringComparison.OrdinalIgnoreCase));
        return selected?.Kind == CompletionProviderKind.LocalLlamaCpp && !modelVerified
            ? settings with { Enabled = false }
            : settings;
    }

    private ModelInstaller CreateModelInstaller() => new(
        modelHttpClient,
        smokeTester: new DelegateModelSmokeTester(SmokeTestModelAsync));

    private async Task SmokeTestModelAsync(
        string candidatePath,
        ModelArtifactV1 artifact,
        CancellationToken cancellationToken)
    {
        string workerExecutable = Path.Combine(AppContext.BaseDirectory, "Runtime", "llama-server.exe");
        using HttpClient smokeHealthClient = new() { Timeout = TimeSpan.FromSeconds(2) };
        using HttpClient smokeCompletionClient = new() { Timeout = Timeout.InfiniteTimeSpan };
        await using LlamaCppWorker smokeWorker = new(
            new LlamaCppWorkerOptions(workerExecutable, candidatePath)
            {
                ContextSize = Math.Min(Settings.ModelContextTokens, 2048),
                MaximumTokens = 4,
                Threads = Math.Max(1, Environment.ProcessorCount - 2),
                StartupTimeout = TimeSpan.FromSeconds(45),
            },
            smokeHealthClient);
        LlamaCppCompletionProvider smokeProvider = new(
            smokeWorker,
            new OpenAiCompatibleClient(smokeCompletionClient));
        ProviderProfileV1 profile = new(
            "model-smoke-test",
            "Model smoke test",
            CompletionProviderKind.LocalLlamaCpp,
            new Uri("http://127.0.0.1/v1", UriKind.Absolute),
            artifact.DisplayName,
            null,
            true,
            artifact.PromptProfileVersion);
        TargetDescriptorV1 target = new(
            new TargetIdentityV1(0, 0, "model-smoke-test", "model-smoke-test"),
            false,
            false,
            false,
            false,
            false,
            false,
            true);
        ContextSnapshotV1 context = new(
            1,
            target,
            "The quick brown fox",
            string.Empty,
            0,
            0,
            CaretRectangleV1.Empty,
            false,
            DateTimeOffset.UtcNow);
        CompletionRequestV1 request = new(
            Guid.NewGuid(),
            1,
            context,
            profile,
            Math.Min(Settings.ModelContextTokens, 2048),
            4,
            16,
            artifact.PromptProfileVersion);

        bool completed = false;
        await foreach (CompletionChunkV1 chunk in smokeProvider.CompleteAsync(request, cancellationToken).ConfigureAwait(false))
        {
            if (chunk.IsFinal)
            {
                completed = true;
            }
        }

        if (!completed)
        {
            throw new ProviderException("The model smoke test did not complete.");
        }
    }

    private static void HandleOrdinaryKey(CompletionCoordinator activeCoordinator, int virtualKey, InputModifiers modifiers)
    {
        if (virtualKey is KeyboardHookPolicy.VirtualKeyTab or KeyboardHookPolicy.VirtualKeyEscape)
        {
            activeCoordinator.NotifyChange(InputChangeKind.Caret);
            return;
        }

        if (IsModifierKey(virtualKey))
        {
            return;
        }

        if (IsCaretNavigationKey(virtualKey) || modifiers.HasFlag(InputModifiers.Control) || modifiers.HasFlag(InputModifiers.Alt) || modifiers.HasFlag(InputModifiers.Windows))
        {
            activeCoordinator.NotifyChange(InputChangeKind.Caret);
        }
        else
        {
            activeCoordinator.NotifyChange(InputChangeKind.TextInput);
        }
    }

    private static bool IsModifierKey(int key) => key is 0x10 or 0x11 or 0x12 or 0x14 or 0x5B or 0x5C;

    private static bool IsCaretNavigationKey(int key) => key is >= 0x21 and <= 0x28 or 0x2D;

    private static string FormatBytes(long value) => value switch
    {
        >= 1024L * 1024 * 1024 => $"{value / (1024d * 1024 * 1024):F2} GB",
        >= 1024L * 1024 => $"{value / (1024d * 1024):F1} MB",
        _ => $"{value / 1024d:F0} KB",
    };

    private static async Task WriteZipEntryAsync(
        ZipArchive archive,
        string name,
        string content,
        CancellationToken cancellationToken)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        await using Stream stream = entry.Open();
        await using StreamWriter writer = new(stream, new UTF8Encoding(false), leaveOpen: false);
        await writer.WriteAsync(content.AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}
