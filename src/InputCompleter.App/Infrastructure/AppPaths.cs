namespace InputCompleter.App.Infrastructure;

internal static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "InputCompleter");

    public static string SettingsFile { get; } = Path.Combine(Root, "settings.json");

    public static string LogsDirectory { get; } = Path.Combine(Root, "logs");

    public static string ModelsDirectory { get; } = Path.Combine(Root, "models");

    public static string DownloadsDirectory { get; } = Path.Combine(Root, "downloads");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(ModelsDirectory);
        Directory.CreateDirectory(DownloadsDirectory);
    }
}
