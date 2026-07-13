using InputCompleter.App.Runtime;
using InputCompleter.App.Windows;
using InputCompleter.App.Infrastructure;
using InputCompleter.Core;
using InputCompleter.Providers.Models;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Text.Json.Nodes;
using System.Windows.Media;

namespace InputCompleter.App.Tests;

public sealed class VisualRuntimeTests
{
    [Theory]
    [InlineData("#6c7383", true, "#6C7383")]
    [InlineData(" #ABCDEF ", true, "#ABCDEF")]
    [InlineData("#FFF", false, "")]
    [InlineData("#806C7383", false, "")]
    [InlineData("navy", false, "")]
    public void GhostColorNormalizationUsesRgbHex(string input, bool expected, string normalized)
    {
        bool result = MainWindow.TryNormalizeGhostColor(input, out string actual);

        Assert.Equal(expected, result);
        Assert.Equal(normalized, actual);
    }

    [Fact]
    public async Task OverlayXamlConstructsOnStaThread()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                OverlayWindow window = new();
                window.SetTextColor("#6C7383");
                window.Close();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                completion.SetResult();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        await completion.Task.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Null(failure);
    }

    [Fact]
    public void OverlayTextBrushUsesSavedColorUnlessHighContrastOverridesIt()
    {
        SolidColorBrush custom = Assert.IsType<SolidColorBrush>(OverlayWindow.ResolveTextBrush("#3B4A6B", false));

        Assert.Equal(Color.FromRgb(0x3B, 0x4A, 0x6B), custom.Color);
        Assert.Same(System.Windows.SystemColors.GrayTextBrush, OverlayWindow.ResolveTextBrush("#3B4A6B", true));
    }

    [Fact]
    public void FixedApplicationPaletteMeetsNormalTextContrastInEitherWindowsTheme()
    {
        XDocument theme = XDocument.Load(Path.Combine(FindAppProjectRoot(), "Resources", "Theme.xaml"));
        Dictionary<string, Color> colors = theme.Descendants()
            .Where(element => element.Name.LocalName == "Color")
            .ToDictionary(
                element => element.Attributes().Single(attribute => attribute.Name.LocalName == "Key").Value,
                element => (Color)ColorConverter.ConvertFromString(element.Value)!);

        Assert.True(ContrastRatio(colors["TextColor"], colors["SurfaceColor"]) >= 4.5);
        Assert.True(ContrastRatio(colors["TextColor"], colors["SubtleSurfaceColor"]) >= 4.5);
        Assert.True(ContrastRatio(colors["MutedTextColor"], colors["SurfaceColor"]) >= 4.5);
        Assert.True(ContrastRatio(colors["MutedTextColor"], colors["SubtleSurfaceColor"]) >= 4.5);
    }

    [Fact]
    public async Task VisibleOverlayColorUpdatePreservesCandidateAndPosition()
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                OverlayWindow window = new();
                TargetDescriptorV1 target = new(
                    new TargetIdentityV1((nint)123, 456, "test-host", "edit"),
                    false, false, false, false, false, false, true);
                ContextSnapshotV1 snapshot = new(
                    7,
                    target,
                    "hello",
                    string.Empty,
                    5,
                    0,
                    new CaretRectangleV1(100, 100, 2, 20),
                    false,
                    DateTimeOffset.UtcNow);
                window.SetTextColor("#6C7383");
                window.ShowSuggestion(snapshot, " world");
                double left = window.Left;
                double top = window.Top;

                window.SetTextColor("#3B4A6B");

                SolidColorBrush brush = Assert.IsType<SolidColorBrush>(window.CurrentTextBrush);
                Assert.Equal(Color.FromRgb(0x3B, 0x4A, 0x6B), brush.Color);
                Assert.Equal(" world", window.CurrentSuggestion);
                Assert.Equal(left, window.Left);
                Assert.Equal(top, window.Top);
                Assert.True(window.IsVisible);
                window.Close();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                completion.SetResult();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        await completion.Task.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Null(failure);
    }

    [Fact]
    public void ModelVerificationCacheInvalidatesWhenFileChanges()
    {
        using TemporaryDirectory directory = new();
        string modelPath = Path.Combine(directory.Path, "model.gguf");
        File.WriteAllBytes(modelPath, "GGUFdata"u8.ToArray());
        ModelArtifactV1 artifact = new(
            "model",
            "Model",
            "repo/model",
            new string('a', 40),
            "model.gguf",
            new Uri("https://example.com/model.gguf"),
            8,
            new string('b', 64),
            "MIT",
            1,
            "Q4");

        ModelVerificationCache.Write(modelPath, artifact);
        Assert.True(ModelVerificationCache.IsCurrent(modelPath, artifact));

        File.SetLastWriteTimeUtc(modelPath, File.GetLastWriteTimeUtc(modelPath).AddSeconds(2));
        Assert.False(ModelVerificationCache.IsCurrent(modelPath, artifact));
    }

    [Theory]
    [InlineData("corrupt-json")]
    [InlineData("future-schema")]
    [InlineData("wrong-length")]
    [InlineData("wrong-hash")]
    [InlineData("wrong-revision")]
    [InlineData("wrong-header")]
    public void ModelVerificationCacheRejectsStaleOrDamagedEvidence(string mutation)
    {
        using TemporaryDirectory directory = new();
        byte[] bytes = "GGUFdata"u8.ToArray();
        string modelPath = Path.Combine(directory.Path, "model.gguf");
        File.WriteAllBytes(modelPath, bytes);
        ModelArtifactV1 artifact = CreateArtifact(bytes);
        ModelVerificationCache.Write(modelPath, artifact);
        string recordPath = ModelVerificationCache.GetRecordPath(modelPath);

        if (mutation == "corrupt-json")
        {
            File.WriteAllText(recordPath, "{");
        }
        else if (mutation == "wrong-header")
        {
            File.WriteAllBytes(modelPath, "NOPEdata"u8.ToArray());
            File.SetLastWriteTimeUtc(modelPath, new DateTime(File.GetLastWriteTimeUtc(modelPath).Ticks, DateTimeKind.Utc));
            JsonNode record = JsonNode.Parse(File.ReadAllText(recordPath))!;
            record["LastWriteTimeUtcTicks"] = File.GetLastWriteTimeUtc(modelPath).Ticks;
            File.WriteAllText(recordPath, record.ToJsonString());
        }
        else
        {
            JsonNode record = JsonNode.Parse(File.ReadAllText(recordPath))!;
            string property = mutation switch
            {
                "future-schema" => "SchemaVersion",
                "wrong-length" => "Length",
                "wrong-hash" => "Sha256",
                _ => "Revision",
            };
            record[property] = mutation switch
            {
                "future-schema" => 999,
                "wrong-length" => artifact.Length + 1,
                "wrong-hash" => new string('0', 64),
                _ => "different",
            };
            File.WriteAllText(recordPath, record.ToJsonString());
        }

        Assert.False(ModelVerificationCache.IsCurrent(modelPath, artifact));
    }

    [Fact]
    public void ModelVerificationCacheWriteAtomicallyReplacesAndCleansTemporaryFile()
    {
        using TemporaryDirectory directory = new();
        byte[] bytes = "GGUFdata"u8.ToArray();
        string modelPath = Path.Combine(directory.Path, "model.gguf");
        File.WriteAllBytes(modelPath, bytes);
        ModelArtifactV1 artifact = CreateArtifact(bytes);

        ModelVerificationCache.Write(modelPath, artifact);
        ModelVerificationCache.Write(modelPath, artifact);

        Assert.True(ModelVerificationCache.IsCurrent(modelPath, artifact));
        Assert.False(File.Exists(string.Concat(ModelVerificationCache.GetRecordPath(modelPath), ".tmp")));
    }

    [Fact]
    public void RuntimeStartingPhaseCarriesStartTimeAndProgress()
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;
        RuntimeStatus status = RuntimeStatus.StartingPhase(true, "verifying-model", 42.5);

        Assert.Equal("verifying-model", status.StartupPhase);
        Assert.Equal(42.5, status.ProgressPercent);
        Assert.InRange(status.PhaseStartedAt!.Value, before, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task ApplyingSettingsBeforeStartupCannotPublishReady()
    {
        using TemporaryDirectory directory = new();
        SettingsV1 settings = SettingsV1.CreateDefault(AppSettingsStore.CreateDefaultLocalProvider());
        AppSettingsStore store = new(Path.Combine(directory.Path, "settings.json"), static (_, _) => { });
        await using AppRuntime runtime = new(store, settings, System.Windows.Threading.Dispatcher.CurrentDispatcher);

        await runtime.ApplySettingsAsync(settings, TestContext.Current.CancellationToken);

        Assert.Equal(RuntimeHealth.Degraded, runtime.Status.Health);
        Assert.Equal("starting", runtime.Status.State);
    }

    [Theory]
    [InlineData("initializing-overlay")]
    [InlineData("initializing-coordinator")]
    [InlineData("starting-input-hooks")]
    public async Task BoundedStartupStagePublishesAndCompletes(string phase)
    {
        string? published = null;

        await StartupStageRunner.RunAsync(
            phase,
            TimeSpan.FromSeconds(1),
            _ => Task.CompletedTask,
            value => published = value,
            TestContext.Current.CancellationToken);

        Assert.Equal(phase, published);
    }

    [Theory]
    [InlineData("initializing-overlay")]
    [InlineData("initializing-coordinator")]
    [InlineData("starting-input-hooks")]
    public async Task BoundedStartupStagePreservesFailure(string phase)
    {
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StartupStageRunner.RunAsync(
                phase,
                TimeSpan.FromSeconds(1),
                _ => Task.FromException(new InvalidOperationException(phase)),
                _ => { },
                TestContext.Current.CancellationToken));

        Assert.Equal(phase, failure.Message);
    }

    [Theory]
    [InlineData("initializing-overlay")]
    [InlineData("initializing-coordinator")]
    [InlineData("starting-input-hooks")]
    public async Task BoundedStartupStageReportsTimeout(string phase)
    {
        TimeoutException failure = await Assert.ThrowsAsync<TimeoutException>(() =>
            StartupStageRunner.RunAsync(
                phase,
                TimeSpan.FromMilliseconds(20),
                token => Task.Delay(Timeout.InfiniteTimeSpan, token),
                _ => { },
                TestContext.Current.CancellationToken));

        Assert.Contains(phase, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalizedResourceKeysMatch()
    {
        string appRoot = FindAppProjectRoot();
        HashSet<string> chinese = ReadResourceKeys(Path.Combine(appRoot, "Resources", "Strings.zh-CN.xaml"));
        HashSet<string> english = ReadResourceKeys(Path.Combine(appRoot, "Resources", "Strings.en-US.xaml"));

        Assert.Equal(chinese.Order(), english.Order());
        Assert.Equal(5, chinese.Count(key => key.StartsWith("PrivacyPoint", StringComparison.Ordinal)));
    }

    [Fact]
    public void MainWindowDeclarativeAcceptanceContractsRemainIntact()
    {
        string appRoot = FindAppProjectRoot();
        string xamlPath = Path.Combine(appRoot, "Windows", "MainWindow.xaml");
        XDocument document = XDocument.Load(xamlPath);
        XElement[] elements = document.Descendants().ToArray();
        string[] presetTags = elements
            .Where(element => element.Name.LocalName == "Button")
            .Select(element => element.Attribute("Tag")?.Value)
            .Where(static value => value?.StartsWith('#') == true)
            .Select(static value => value!)
            .ToArray();
        string[] expectedPresets = ["#6C7383", "#64748B", "#3B4A6B", "#78716C", "#716A8A"];
        XElement[] privacyPoints = elements
            .Where(element => element.Name.LocalName == "TextBlock"
                && element.Attribute("Text")?.Value.Contains("PrivacyPoint", StringComparison.Ordinal) == true)
            .ToArray();

        Assert.Equal("760", document.Root!.Attribute("MinWidth")?.Value);
        Assert.Equal("560", document.Root.Attribute("MinHeight")?.Value);
        Assert.Equal(expectedPresets, presetTags);
        Assert.Equal(5, privacyPoints.Length);
        Assert.All(privacyPoints, point => Assert.Equal("Wrap", point.Attribute("TextWrapping")?.Value));
        Assert.All(privacyPoints, point => Assert.Null(point.Attribute("Width")));
        Assert.All(
            elements.Where(element => element.Name.LocalName == "ScrollViewer"),
            element => Assert.NotEqual("Visible", element.Attribute("HorizontalScrollBarVisibility")?.Value));
        Assert.DoesNotContain("/Assets/InputCompleter.ico", File.ReadAllText(xamlPath), StringComparison.Ordinal);
        Assert.Contains(elements, element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "QuickStartExpander"));
        Assert.Contains(elements, element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "ModelProgressBar"));
    }

    [Fact]
    public void SavedMessageTimerContractIsOneShotAndErrorSafe()
    {
        string source = File.ReadAllText(Path.Combine(FindAppProjectRoot(), "Windows", "MainWindow.xaml.cs"));

        Assert.Contains("TimeSpan.FromSeconds(3)", source, StringComparison.Ordinal);
        Assert.Contains("saveMessageTimer.Stop();", source, StringComparison.Ordinal);
        Assert.Contains("if (string.Equals(resourceKey, \"SettingsSaved\"", source, StringComparison.Ordinal);
        Assert.Contains("if (saveStatusMessage?.ResourceKey == \"SettingsSaved\")", source, StringComparison.Ordinal);
        Assert.Contains("saveStatusMessage = null;", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData((int)ModelViewState.Missing, false, true, false)]
    [InlineData((int)ModelViewState.Ready, false, false, true)]
    [InlineData((int)ModelViewState.Downloading, true, false, false)]
    [InlineData((int)ModelViewState.Importing, true, false, false)]
    [InlineData((int)ModelViewState.Verifying, true, false, false)]
    [InlineData((int)ModelViewState.Error, false, true, false)]
    public void ModelViewStateControlsProgressAndActions(
        int stateValue,
        bool progressVisible,
        bool downloadVisible,
        bool deleteVisible)
    {
        ModelViewPresentation presentation = MainWindow.GetModelViewPresentation((ModelViewState)stateValue);

        Assert.Equal(progressVisible, presentation.ProgressVisible);
        Assert.Equal(downloadVisible, presentation.DownloadVisible);
        Assert.Equal(deleteVisible, presentation.DeleteVisible);
    }

    [Fact]
    public void XamlColorLiteralsUseSupportedLengths()
    {
        string appRoot = FindAppProjectRoot();
        Regex color = new(@"(?<!&)#[0-9A-Fa-f]+", RegexOptions.CultureInvariant);
        string[] invalid = Directory.GetFiles(appRoot, "*.xaml", SearchOption.AllDirectories)
            .SelectMany(path => color.Matches(File.ReadAllText(path))
                .Select(match => $"{path}: {match.Value}"))
            .Where(value => value[(value.LastIndexOf('#') + 1)..].Length is not (3 or 4 or 6 or 8))
            .ToArray();

        Assert.Empty(invalid);
    }

    [Fact]
    public void InstallerPurgeRunsOnlyFromCommittedUninstallCode()
    {
        string repositoryRoot = Directory.GetParent(FindAppProjectRoot())!.Parent!.FullName;
        string script = File.ReadAllText(Path.Combine(repositoryRoot, "packaging", "InputCompleter.iss"));

        Assert.DoesNotContain("[UninstallRun]", script, StringComparison.Ordinal);
        Assert.Contains("CurUninstallStep <> usUninstall", script, StringComparison.Ordinal);
        Assert.Contains("if PurgeUserData then", script, StringComparison.Ordinal);
        Assert.Contains("else if UninstallSilent then", script, StringComparison.Ordinal);
        Assert.Contains("PurgeUserData := False", script, StringComparison.Ordinal);
    }

    private static HashSet<string> ReadResourceKeys(string path) => XDocument.Load(path)
        .Descendants()
        .Select(element => element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Key")?.Value)
        .Where(static key => key is not null)
        .Select(static key => key!)
        .ToHashSet(StringComparer.Ordinal);

    private static double ContrastRatio(Color first, Color second)
    {
        double firstLuminance = RelativeLuminance(first);
        double secondLuminance = RelativeLuminance(second);
        return (Math.Max(firstLuminance, secondLuminance) + 0.05)
            / (Math.Min(firstLuminance, secondLuminance) + 0.05);
    }

    private static double RelativeLuminance(Color color) =>
        (0.2126 * Linearize(color.R / 255d))
        + (0.7152 * Linearize(color.G / 255d))
        + (0.0722 * Linearize(color.B / 255d));

    private static double Linearize(double component) => component <= 0.04045
        ? component / 12.92
        : Math.Pow((component + 0.055) / 1.055, 2.4);

    private static string FindAppProjectRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, "src", "InputCompleter.App");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("The InputCompleter.App project root was not found.");
    }

    private static ModelArtifactV1 CreateArtifact(byte[] bytes) => new(
        "model",
        "Model",
        "repo/model",
        new string('a', 40),
        "model.gguf",
        new Uri("https://example.com/model.gguf"),
        bytes.Length,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
        "MIT",
        1,
        "Q4");
}
