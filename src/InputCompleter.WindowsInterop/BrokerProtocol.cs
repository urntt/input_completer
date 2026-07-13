using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using InputCompleter.Core;

namespace InputCompleter.WindowsInterop;

public enum CaptureRequestKindV1
{
    InspectFocusedTarget = 0,
    Capture = 1,
    Ping = 2,
}

public sealed record CaptureRequestV1(
    string RequestId,
    CaptureRequestKindV1 Kind,
    long Revision,
    TargetIdentityV1? ExpectedTarget,
    int MaxCharactersBeforeCaret = 2048,
    int MaxCharactersAfterCaret = 256,
    int ProtocolVersion = LengthPrefixedJsonProtocol.CurrentProtocolVersion);

public enum CaptureFailureV1
{
    None = 0,
    NoFocusedTarget = 1,
    TargetChanged = 2,
    SensitiveTarget = 3,
    UnsupportedTarget = 4,
    CaptureFailed = 5,
    InvalidRequest = 6,
}

public sealed record CaptureResponseV1(
    string RequestId,
    CaptureFailureV1 Failure,
    TargetDescriptorV1? Target,
    ContextSnapshotV1? Snapshot,
    string? DiagnosticCode = null,
    int ProtocolVersion = LengthPrefixedJsonProtocol.CurrentProtocolVersion)
{
    public bool IsSuccess => Failure == CaptureFailureV1.None;
}

public static class LengthPrefixedJsonProtocol
{
    public const int CurrentProtocolVersion = 1;
    public const int DefaultMaximumPayloadBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        Converters = { new NativeIntJsonConverter() },
    };

    public static async ValueTask WriteAsync<T>(
        Stream stream,
        T value,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value, SerializerOptions);
        if (payload.Length > DefaultMaximumPayloadBytes)
        {
            throw new InvalidDataException($"Protocol payload exceeds {DefaultMaximumPayloadBytes} bytes.");
        }

        byte[] header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async ValueTask<T> ReadAsync<T>(
        Stream stream,
        int maximumPayloadBytes = DefaultMaximumPayloadBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumPayloadBytes);

        byte[] header = new byte[sizeof(int)];
        await ReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > maximumPayloadBytes)
        {
            throw new InvalidDataException($"Invalid protocol payload length: {length}.");
        }

        byte[] payload = new byte[length];
        await ReadExactlyAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(payload, SerializerOptions)
            ?? throw new InvalidDataException("Protocol payload contained JSON null.");
    }

    private static async ValueTask ReadExactlyAsync(
        Stream stream,
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("The pipe closed while reading a protocol frame.");
            }

            offset += read;
        }
    }

    private sealed class NativeIntJsonConverter : JsonConverter<nint>
    {
        public override nint Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            long value = reader.GetInt64();
            return checked((nint)value);
        }

        public override void Write(Utf8JsonWriter writer, nint value, JsonSerializerOptions options)
        {
            writer.WriteNumberValue((long)value);
        }
    }
}
