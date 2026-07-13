using System.Windows;
using System.Diagnostics.CodeAnalysis;
using InputCompleter.App.Infrastructure;
using InputCompleter.App.Runtime;
using InputCompleter.App.Windows;
using InputCompleter.Providers.Credentials;

namespace InputCompleter.App;

[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "WPF owns the application lifetime; OnExit deterministically disposes all owned services.")]
public partial class App : System.Windows.Application
{
    private SingleInstanceCoordinator? singleInstance;
    private TrayIconService? trayIcon;
    private AppRuntime? runtime;
    private MainWindow? settingsWindow;
    private bool isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool shutdownRequested = e.Args.Any(static arg => string.Equals(arg, "--shutdown", StringComparison.OrdinalIgnoreCase));
        bool purgeRequested = e.Args.Any(static arg => string.Equals(arg, "--purge-user-data", StringComparison.OrdinalIgnoreCase));
        if (purgeRequested)
        {
            Shutdown(PurgeUserData() ? 0 : 2);
            return;
        }

        AppPaths.EnsureCreated();
        singleInstance = new SingleInstanceCoordinator();
        if (!singleInstance.TryAcquire())
        {
            if (shutdownRequested)
            {
                singleInstance.SignalShutdown();
            }
            else
            {
                singleInstance.SignalShowSettings();
            }

            Shutdown();
            return;
        }

        if (shutdownRequested)
        {
            Shutdown();
            return;
        }

        LocalizationService.ApplySavedOrSystemLanguage();
        var settingsStore = new AppSettingsStore();
        SettingsLoadResult loadResult = settingsStore.Load();

        settingsWindow = new MainWindow(settingsStore, loadResult.Settings);
        settingsWindow.HideRequested += (_, _) => settingsWindow.Hide();

        runtime = new AppRuntime(settingsStore, loadResult.Settings, Dispatcher);
        settingsWindow.AttachRuntime(runtime);
        runtime.StatusChanged += (_, status) => Dispatcher.Invoke(() => UpdateStatus(status));

        trayIcon = new TrayIconService(
            showSettings: ShowSettings,
            toggleEnabled: ToggleEnabled,
            exit: ExitApplication);

        singleInstance.ShowSettingsRequested += (_, _) => Dispatcher.Invoke(ShowSettings);
        singleInstance.ShutdownRequested += (_, _) => Dispatcher.Invoke(ExitApplication);
        singleInstance.StartListening();

        _ = StartRuntimeAsync();
        if (loadResult.IsFirstRun || e.Args.Any(static arg => string.Equals(arg, "--settings", StringComparison.OrdinalIgnoreCase)))
        {
            ShowSettings();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        trayIcon?.Dispose();
        if (runtime is not null)
        {
            runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        singleInstance?.Dispose();
        base.OnExit(e);
    }

    private async Task StartRuntimeAsync()
    {
        try
        {
            await runtime!.StartAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _ = exception;
            await Dispatcher.InvokeAsync(() => UpdateStatus(runtime!.Status));
        }
    }

    private void ShowSettings()
    {
        settingsWindow?.RefreshFromRuntime();
        settingsWindow?.Show();
        settingsWindow?.Activate();
    }

    private void ToggleEnabled()
    {
        if (runtime is null)
        {
            return;
        }

        runtime.SetEnabled(!runtime.Settings.Enabled);
    }

    private void UpdateStatus(RuntimeStatus status)
    {
        settingsWindow?.UpdateStatus(status);
        trayIcon?.Update(status);
    }

    private void ExitApplication()
    {
        if (isExiting)
        {
            return;
        }

        isExiting = true;
        settingsWindow?.AllowClose();
        settingsWindow?.Close();
        Shutdown();
    }

    private static bool PurgeUserData()
    {
        try
        {
            using SingleInstanceCoordinator coordinator = new();
            bool acquired = coordinator.TryAcquire();
            if (!acquired)
            {
                coordinator.SignalShutdown();
                DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
                while (DateTimeOffset.UtcNow < deadline)
                {
                    acquired = coordinator.TryAcquire();
                    if (acquired)
                    {
                        break;
                    }

                    Thread.Sleep(100);
                }

                if (!acquired)
                {
                    return false;
                }
            }

            new WindowsCredentialStore().DeleteAllAsync().AsTask().GetAwaiter().GetResult();
            StartupRegistrationService.SetEnabled(false);

            string localAppData = string.Concat(
                Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
                    .TrimEnd(Path.DirectorySeparatorChar),
                Path.DirectorySeparatorChar);
            string applicationData = Path.GetFullPath(AppPaths.Root).TrimEnd(Path.DirectorySeparatorChar);
            if (!applicationData.StartsWith(localAppData, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(applicationData, localAppData.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (Directory.Exists(applicationData))
            {
                Directory.Delete(applicationData, true);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or CredentialStoreException)
        {
            return false;
        }
    }
}
