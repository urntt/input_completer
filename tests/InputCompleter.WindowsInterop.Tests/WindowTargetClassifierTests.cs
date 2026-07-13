using Xunit;

namespace InputCompleter.WindowsInterop.Tests;

public sealed class WindowTargetClassifierTests
{
    [Theory]
    [InlineData("CredentialUIBroker", "Window")]
    [InlineData("ordinary", "Credential Dialog Xaml Host")]
    [InlineData("LogonUI", "anything")]
    public void RecognizesCredentialSurfaces(string process, string windowClass)
    {
        Assert.True(WindowTargetClassifier.IsCredentialUi(process, windowClass));
    }

    [Theory]
    [InlineData("Edit")]
    [InlineData("RichEdit20W")]
    [InlineData("RICHEDIT50W")]
    public void RecognizesStandardEditClasses(string windowClass)
    {
        Assert.True(WindowTargetClassifier.IsStandardEdit(windowClass));
    }

    [Theory]
    [InlineData("WindowsTerminal")]
    [InlineData("pwsh")]
    [InlineData("cmd")]
    public void RecognizesTerminals(string process)
    {
        Assert.True(WindowTargetClassifier.IsTerminal(process));
    }

    [Theory]
    [InlineData("EasyAntiCheat", "Window")]
    [InlineData("game", "UnrealWindow")]
    [InlineData("game", "UnityWndClass")]
    public void RecognizesKnownGameOrAntiCheatTargets(string process, string windowClass)
    {
        Assert.True(WindowTargetClassifier.IsGameOrAntiCheat(process, windowClass));
    }

    [Fact]
    public void OrdinaryEditorIsNotClassifiedAsSensitiveCategory()
    {
        Assert.False(WindowTargetClassifier.IsCredentialUi("notepad", "Edit"));
        Assert.False(WindowTargetClassifier.IsTerminal("notepad"));
        Assert.False(WindowTargetClassifier.IsGameOrAntiCheat("notepad", "Edit"));
    }
}
