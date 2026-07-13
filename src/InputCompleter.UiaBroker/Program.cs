using System.IO;
using System.IO.Pipes;
using InputCompleter.WindowsInterop;

namespace InputCompleter.UiaBroker;

internal static class Program
{
    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        string? pipeName = ReadPipeName(args);
        if (pipeName is null)
        {
            return 2;
        }

        try
        {
            while (true)
            {
                await using NamedPipeServerStream pipe = new(
                    pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync().ConfigureAwait(false);

                try
                {
                    while (pipe.IsConnected)
                    {
                        CaptureRequestV1 request = await LengthPrefixedJsonProtocol
                            .ReadAsync<CaptureRequestV1>(pipe)
                            .ConfigureAwait(false);
                        CaptureResponseV1 response = UiaCaptureService.Handle(request);
                        await LengthPrefixedJsonProtocol.WriteAsync(pipe, response).ConfigureAwait(false);
                    }
                }
                catch (EndOfStreamException)
                {
                }
                catch (IOException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception)
        {
            // The parent intentionally restarts the broker after any fatal automation failure.
            return 1;
        }
    }

    private static string? ReadPipeName(string[] args)
    {
        for (int index = 0; index + 1 < args.Length; index++)
        {
            if (args[index].Equals("--pipe", StringComparison.Ordinal))
            {
                string value = args[index + 1];
                return value.Length is > 0 and <= 200 ? value : null;
            }
        }

        return null;
    }
}
