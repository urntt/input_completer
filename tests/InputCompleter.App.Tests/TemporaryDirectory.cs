namespace InputCompleter.App.Tests;

internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "InputCompleter.App.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch (IOException)
        {
            // A failed cleanup should not hide the test assertion that already ran.
        }
        catch (UnauthorizedAccessException)
        {
            // Antivirus scanners can briefly retain files on Windows test agents.
        }
    }
}
