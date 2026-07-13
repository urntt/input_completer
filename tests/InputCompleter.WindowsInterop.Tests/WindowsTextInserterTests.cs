using InputCompleter.Core;
using Xunit;

namespace InputCompleter.WindowsInterop.Tests;

public sealed class WindowsTextInserterTests
{
    [Fact]
    public async Task InsertsOnlyAfterExactTargetRevalidation()
    {
        TargetDescriptorV1 target = CreateTarget();
        RecordingSender sender = new();
        ContextSnapshotV1 snapshot = CreateSnapshot(target);
        WindowsTextInserter inserter = new(new FakeContextSource(target, snapshot), sender);

        TextInsertionResultV1 result = await inserter.InsertAsync(
            snapshot,
            "补全",
            TestContext.Current.CancellationToken);

        Assert.Equal(TextInsertionStatus.Inserted, result.Status);
        Assert.Equal("补全", sender.SentText);
    }

    [Fact]
    public async Task RejectsChangedControlWithoutSendingInput()
    {
        TargetDescriptorV1 original = CreateTarget();
        TargetDescriptorV1 changed = original with
        {
            Identity = original.Identity with { ControlRuntimeId = "different" },
        };
        RecordingSender sender = new();
        WindowsTextInserter inserter = new(new FakeContextSource(changed, CreateSnapshot(changed)), sender);

        TextInsertionResultV1 result = await inserter.InsertAsync(
            CreateSnapshot(original),
            "completion",
            TestContext.Current.CancellationToken);

        Assert.Equal(TextInsertionStatus.TargetChanged, result.Status);
        Assert.Null(sender.SentText);
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public async Task RejectsSensitiveTargetBeforeSendingInput(
        bool password,
        bool secureDesktop,
        bool credentialUi,
        bool elevated)
    {
        TargetDescriptorV1 target = CreateTarget() with
        {
            IsPassword = password,
            IsSecureDesktop = secureDesktop,
            IsCredentialUi = credentialUi,
            IsElevated = elevated,
        };
        RecordingSender sender = new();
        WindowsTextInserter inserter = new(new FakeContextSource(target, CreateSnapshot(target)), sender);

        TextInsertionResultV1 result = await inserter.InsertAsync(
            CreateSnapshot(target),
            "completion",
            TestContext.Current.CancellationToken);

        Assert.Equal(TextInsertionStatus.AccessDenied, result.Status);
        Assert.Null(sender.SentText);
    }

    [Fact]
    public async Task EmptyCompletionDoesNotInjectEvents()
    {
        TargetDescriptorV1 target = CreateTarget();
        RecordingSender sender = new();
        WindowsTextInserter inserter = new(new FakeContextSource(target, CreateSnapshot(target)), sender);

        TextInsertionResultV1 result = await inserter.InsertAsync(
            CreateSnapshot(target),
            string.Empty,
            TestContext.Current.CancellationToken);

        Assert.Equal(TextInsertionStatus.Inserted, result.Status);
        Assert.Null(sender.SentText);
    }

    [Fact]
    public async Task RejectsChangedTextSelectionOrCaretBeforeSendInput()
    {
        TargetDescriptorV1 target = CreateTarget();
        ContextSnapshotV1 original = CreateSnapshot(target);
        ContextSnapshotV1 changed = original with
        {
            TextBeforeCaret = "different",
            SelectionStart = original.SelectionStart + 1,
            Caret = original.Caret with { X = original.Caret.X + 10 },
        };
        RecordingSender sender = new();
        WindowsTextInserter inserter = new(new FakeContextSource(target, changed), sender);

        TextInsertionResultV1 result = await inserter.InsertAsync(
            original,
            "completion",
            TestContext.Current.CancellationToken);

        Assert.Equal(TextInsertionStatus.TargetChanged, result.Status);
        Assert.Equal("snapshot-changed", result.ErrorCode);
        Assert.Null(sender.SentText);
    }

    [Fact]
    public void SnapshotConsistencyAllowsOnlySmallRenderingJitter()
    {
        ContextSnapshotV1 original = CreateSnapshot(CreateTarget());
        ContextSnapshotV1 jittered = original with
        {
            Caret = original.Caret with { X = original.Caret.X + 1.5, Y = original.Caret.Y - 1.5 },
        };
        ContextSnapshotV1 moved = original with
        {
            Caret = original.Caret with { Y = original.Caret.Y + 3 },
        };

        Assert.True(SnapshotConsistency.Matches(original, jittered));
        Assert.False(SnapshotConsistency.Matches(original, moved));
    }

    private static TargetDescriptorV1 CreateTarget()
    {
        return new TargetDescriptorV1(
            new TargetIdentityV1((nint)123, 42, "editor", "runtime-id"),
            false,
            false,
            false,
            false,
            false,
            false,
            true);
    }

    private static ContextSnapshotV1 CreateSnapshot(TargetDescriptorV1 target)
    {
        return new ContextSnapshotV1(
            1,
            target,
            "before",
            "after",
            6,
            0,
            CaretRectangleV1.Empty,
            false,
            DateTimeOffset.UtcNow);
    }

    private sealed class FakeContextSource(
        TargetDescriptorV1? target,
        ContextSnapshotV1? snapshot) : IContextSource
    {
        public ValueTask<TargetDescriptorV1?> GetFocusedTargetAsync(CancellationToken cancellationToken)
        {
            return ValueTask.FromResult(target);
        }

        public ValueTask<ContextSnapshotV1?> CaptureAsync(
            TargetDescriptorV1 captureTarget,
            long revision,
            CancellationToken cancellationToken)
        {
            return ValueTask.FromResult(snapshot);
        }
    }

    private sealed class RecordingSender : UnicodeInputSender
    {
        public string? SentText { get; private set; }

        public override void Send(string text)
        {
            SentText = text;
        }
    }
}
