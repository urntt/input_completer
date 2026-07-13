using System.Buffers.Binary;
using System.Globalization;
using InputCompleter.Core;
using Xunit;

namespace InputCompleter.WindowsInterop.Tests;

public sealed class BrokerProtocolTests
{
    [Fact]
    public async Task RoundTripPreservesNativeHandleAndSnapshot()
    {
        TargetDescriptorV1 target = CreateTarget();
        ContextSnapshotV1 snapshot = new(
            42,
            target,
            "before",
            "after",
            6,
            0,
            new CaretRectangleV1(-10, 20, 1, 18),
            false,
            DateTimeOffset.Parse("2026-07-12T00:00:00Z", CultureInfo.InvariantCulture));
        CaptureResponseV1 expected = new("request", CaptureFailureV1.None, target, snapshot);
        await using MemoryStream stream = new();

        await LengthPrefixedJsonProtocol.WriteAsync(
            stream,
            expected,
            TestContext.Current.CancellationToken);
        stream.Position = 0;
        CaptureResponseV1 actual = await LengthPrefixedJsonProtocol.ReadAsync<CaptureResponseV1>(
            stream,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, actual);
        Assert.Equal((nint)0x123456, actual.Target!.Identity.WindowHandle);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1_048_577)]
    public async Task ReadRejectsInvalidFrameLength(int length)
    {
        byte[] frame = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(frame, length);
        await using MemoryStream stream = new(frame);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await LengthPrefixedJsonProtocol.ReadAsync<CaptureRequestV1>(
                stream,
                cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadRejectsTruncatedPayload()
    {
        byte[] frame = new byte[sizeof(int) + 2];
        BinaryPrimitives.WriteInt32LittleEndian(frame, 10);
        await using MemoryStream stream = new(frame);

        await Assert.ThrowsAsync<EndOfStreamException>(async () =>
            await LengthPrefixedJsonProtocol.ReadAsync<CaptureRequestV1>(
                stream,
                cancellationToken: TestContext.Current.CancellationToken));
    }

    private static TargetDescriptorV1 CreateTarget()
    {
        return new TargetDescriptorV1(
            new TargetIdentityV1((nint)0x123456, 123, "notepad", "42.1"),
            false,
            false,
            false,
            false,
            false,
            false,
            true);
    }
}
