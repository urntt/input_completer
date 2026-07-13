using System.Diagnostics;
using System.IO.Pipes;
using InputCompleter.Core;

namespace InputCompleter.WindowsInterop;

public sealed record UiaBrokerClientOptions
{
    public string ExecutablePath { get; init; } = Path.Combine(
        AppContext.BaseDirectory,
        "InputCompleter.UiaBroker.exe");

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMilliseconds(750);

    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public int MaximumPrefixCharacters { get; init; } = 2048;

    public int MaximumSuffixCharacters { get; init; } = 256;
}

public sealed class UiaBrokerClient : IContextSource, IAsyncDisposable
{
    private readonly UiaBrokerClientOptions _options;
    private int _maximumPrefixCharacters;
    private int _maximumSuffixCharacters;
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private Process? _process;
    private ChildProcessJob? _job;
    private string? _lastDiagnosticCode;
    private bool _disposed;

    public UiaBrokerClient(UiaBrokerClientOptions? options = null)
    {
        _options = options ?? new UiaBrokerClientOptions();
        if (_options.RequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The broker timeout must be positive.");
        }

        if (_options.StartupTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The broker startup timeout must be positive.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(_options.MaximumPrefixCharacters);
        ArgumentOutOfRangeException.ThrowIfNegative(_options.MaximumSuffixCharacters);
        _maximumPrefixCharacters = _options.MaximumPrefixCharacters;
        _maximumSuffixCharacters = _options.MaximumSuffixCharacters;
    }

    public void UpdateContextLimits(int maximumPrefixCharacters, int maximumSuffixCharacters)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumPrefixCharacters);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumSuffixCharacters);
        ObjectDisposedException.ThrowIf(_disposed, this);
        Volatile.Write(ref _maximumPrefixCharacters, maximumPrefixCharacters);
        Volatile.Write(ref _maximumSuffixCharacters, maximumSuffixCharacters);
    }

    public string? LastDiagnosticCode => Volatile.Read(ref _lastDiagnosticCode);

    public async ValueTask<TargetDescriptorV1?> GetFocusedTargetAsync(CancellationToken cancellationToken)
    {
        CaptureRequestV1 request = new(
            Guid.NewGuid().ToString("N"),
            CaptureRequestKindV1.InspectFocusedTarget,
            0,
            null,
            Volatile.Read(ref _maximumPrefixCharacters),
            Volatile.Read(ref _maximumSuffixCharacters));
        CaptureResponseV1? response = await TrySendRequestAsync(request, cancellationToken).ConfigureAwait(false);
        return response?.Target;
    }

    public async ValueTask<ContextSnapshotV1?> CaptureAsync(
        TargetDescriptorV1 target,
        long revision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        CaptureRequestV1 request = new(
            Guid.NewGuid().ToString("N"),
            CaptureRequestKindV1.Capture,
            revision,
            target.Identity,
            Volatile.Read(ref _maximumPrefixCharacters),
            Volatile.Read(ref _maximumSuffixCharacters));
        CaptureResponseV1? response = await TrySendRequestAsync(request, cancellationToken).ConfigureAwait(false);
        return response is { IsSuccess: true } ? response.Snapshot : null;
    }

    public async ValueTask<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        CaptureRequestV1 request = new(
            Guid.NewGuid().ToString("N"),
            CaptureRequestKindV1.Ping,
            0,
            null,
            0,
            0);
        CaptureResponseV1? response = await TrySendRequestAsync(request, cancellationToken).ConfigureAwait(false);
        return response is { IsSuccess: true };
    }

    public async ValueTask DisposeAsync()
    {
        await _requestGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopBroker();
        }
        finally
        {
            _requestGate.Release();
        }
    }

    private async ValueTask<CaptureResponseV1?> TrySendRequestAsync(
        CaptureRequestV1 request,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            try
            {
                using (CancellationTokenSource startupTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    startupTimeout.CancelAfter(_options.StartupTimeout);
                    await EnsureConnectedAsync(startupTimeout.Token).ConfigureAwait(false);
                }

                using CancellationTokenSource requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                requestTimeout.CancelAfter(_options.RequestTimeout);
                await LengthPrefixedJsonProtocol.WriteAsync(_pipe!, request, requestTimeout.Token).ConfigureAwait(false);
                CaptureResponseV1 response = await LengthPrefixedJsonProtocol
                    .ReadAsync<CaptureResponseV1>(_pipe!, cancellationToken: requestTimeout.Token)
                    .ConfigureAwait(false);
                if (!string.Equals(response.RequestId, request.RequestId, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("The UIA broker returned a mismatched request identifier.");
                }

                if (response.ProtocolVersion != LengthPrefixedJsonProtocol.CurrentProtocolVersion)
                {
                    throw new InvalidDataException("The UIA broker returned an unsupported protocol version.");
                }

                Volatile.Write(
                    ref _lastDiagnosticCode,
                    response.IsSuccess
                        ? null
                        : response.DiagnosticCode ?? response.Failure.ToString().ToLowerInvariant());
                return response;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Volatile.Write(ref _lastDiagnosticCode, "broker-request-timeout");
                StopBroker();
                return null;
            }
            catch (IOException)
            {
                Volatile.Write(ref _lastDiagnosticCode, "broker-io-failure");
                StopBroker();
                return null;
            }
            catch (InvalidDataException)
            {
                Volatile.Write(ref _lastDiagnosticCode, "broker-protocol-failure");
                StopBroker();
                return null;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Volatile.Write(ref _lastDiagnosticCode, "broker-process-failure");
                StopBroker();
                return null;
            }
            catch (InvalidOperationException)
            {
                Volatile.Write(ref _lastDiagnosticCode, "broker-state-failure");
                StopBroker();
                return null;
            }
        }
        finally
        {
            _requestGate.Release();
        }
    }

    private async ValueTask EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_pipe is { IsConnected: true } && _process is { HasExited: false })
        {
            return;
        }

        StopBroker();
        if (!File.Exists(_options.ExecutablePath))
        {
            throw new FileNotFoundException("The UIA broker executable was not found.", _options.ExecutablePath);
        }

        string pipeName = $"InputCompleter.UiaBroker.{Environment.ProcessId}.{Guid.NewGuid():N}";
        NamedPipeClientStream pipe = new(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        ProcessStartInfo startInfo = new(_options.ExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        startInfo.ArgumentList.Add("--pipe");
        startInfo.ArgumentList.Add(pipeName);

        Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The UIA broker process could not be started.");
        ChildProcessJob? job = null;
        try
        {
            job = new ChildProcessJob();
            job.Assign(process);
            await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
            _pipe = pipe;
            _process = process;
            _job = job;
        }
        catch
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }

            pipe.Dispose();
            job?.Dispose();
            process.Dispose();
            throw;
        }
    }

    private void StopBroker()
    {
        _pipe?.Dispose();
        _pipe = null;

        if (_job is not null)
        {
            _job.Dispose();
            _job = null;
        }

        if (_process is not null)
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                _process.Dispose();
                _process = null;
            }
        }
    }
}
