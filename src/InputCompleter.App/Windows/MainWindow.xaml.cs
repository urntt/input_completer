using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using InputCompleter.App.Infrastructure;
using InputCompleter.App.Runtime;
using InputCompleter.Core;

namespace InputCompleter.App.Windows;

internal enum ModelViewState
{
    Missing,
    Ready,
    Downloading,
    Importing,
    Verifying,
    Error,
}

internal sealed record ModelViewPresentation(bool ProgressVisible, bool DownloadVisible, bool DeleteVisible);

public partial class MainWindow : Window
{
    private readonly AppSettingsStore settingsStore;
    private SettingsV1 settings;
    private AppRuntime? runtime;
    private RuntimeStatus? lastStatus;
    private LocalizedMessage? modelStatusMessage;
    private LocalizedMessage? modelProgressMessage;
    private LocalizedMessage? endpointStatusMessage;
    private LocalizedMessage? saveStatusMessage;
    private bool allowClose;
    private bool isLoadingControls;
    private readonly DispatcherTimer saveMessageTimer;

    internal MainWindow(AppSettingsStore settingsStore, SettingsV1 settings)
    {
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        InitializeComponent();
        saveMessageTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, SaveMessageTimer_Tick, Dispatcher);
        saveMessageTimer.Stop();
        Closing += OnClosing;
        Closed += OnClosed;
        LocalizationService.LanguageChanged += OnLanguageChanged;
        LoadControls(settings);
    }

    public event EventHandler? HideRequested;

    internal void AttachRuntime(AppRuntime appRuntime)
    {
        runtime = appRuntime ?? throw new ArgumentNullException(nameof(appRuntime));
        RefreshFromRuntime();
    }

    internal void AllowClose() => allowClose = true;

    internal void RefreshFromRuntime()
    {
        if (runtime is null)
        {
            return;
        }

        settings = runtime.Settings;
        LoadControls(settings);
        UpdateStatus(runtime.Status);
        RefreshModelStatus();
        RefreshDiagnostics();
        RefreshQuickStart();
    }

    internal void UpdateStatus(RuntimeStatus status)
    {
        lastStatus = status ?? throw new ArgumentNullException(nameof(status));
        string key;
        string background;
        string dot;
        if (status.Health == RuntimeHealth.Error)
        {
            key = "StatusError";
            background = "#FFF1F0";
            dot = "#C33A2C";
        }
        else if (!status.Enabled)
        {
            key = "StatusPaused";
            background = "#F2F3F5";
            dot = "#7A8190";
        }
        else if (status.Health == RuntimeHealth.Degraded)
        {
            key = "StatusStarting";
            background = "#FFF7E6";
            dot = "#B7791F";
        }
        else
        {
            key = "StatusReady";
            background = "#E8F5EC";
            dot = "#2E8B57";
        }

        StatusText.SetResourceReference(TextBlock.TextProperty, key);
        if (status.Health == RuntimeHealth.Degraded && status.StartupPhase is { } phase)
        {
            StatusText.Text = status.ProgressPercent is { } percent
                ? LocalizationService.Format("StatusStartingProgress", phase, percent)
                : LocalizationService.Format("StatusStartingPhase", phase);
        }
        StatusBadge.Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(background)!;
        StatusDot.Fill = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(dot)!;
        RefreshQuickStart();
        if (runtime is not null)
        {
            RefreshDiagnostics();
        }
    }

    private void LoadControls(SettingsV1 value)
    {
        isLoadingControls = true;
        try
        {
            EnabledCheckBox.IsChecked = value.Enabled;
            StartWithWindowsCheckBox.IsChecked = value.StartWithWindows;
            DebounceSlider.Value = value.DebounceMilliseconds;
            PrefixLimitTextBox.Text = value.MaximumPrefixCharacters.ToString(CultureInfo.InvariantCulture);
            SuffixLimitTextBox.Text = value.MaximumSuffixCharacters.ToString(CultureInfo.InvariantCulture);
            GhostTextColorTextBox.Text = value.GhostTextColor;
            CloudEnabledCheckBox.IsChecked = value.CloudProvidersEnabled;
            ExcludedAppsListBox.ItemsSource = value.ExcludedApplications.OrderBy(static item => item).ToArray();

            ProviderProfileV1? custom = value.ProviderProfiles.FirstOrDefault(
                static item => item.Kind == CompletionProviderKind.OpenAiCompatible);
            EndpointTextBox.Text = custom?.Endpoint.ToString() ?? string.Empty;
            EndpointModelTextBox.Text = custom?.Model ?? string.Empty;
            LanguageComboBox.SelectedIndex = string.Equals(LocalizationService.CurrentCulture, "zh-CN", StringComparison.Ordinal) ? 0 : 1;
            UpdateDebounceText();
        }
        finally
        {
            isLoadingControls = false;
        }
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (runtime is null)
        {
            SetSaveMessage("RuntimeUnavailable");
            return;
        }

        if (!TryParseBoundedInteger(PrefixLimitTextBox.Text, 0, 8192, out int prefix))
        {
            SetSaveMessage("PrefixBoundedIntegerError", 0, 8192);
            PrefixLimitTextBox.Focus();
            PrefixLimitTextBox.SelectAll();
            return;
        }

        if (!TryParseBoundedInteger(SuffixLimitTextBox.Text, 0, 1024, out int suffix))
        {
            SetSaveMessage("SuffixBoundedIntegerError", 0, 1024);
            SuffixLimitTextBox.Focus();
            SuffixLimitTextBox.SelectAll();
            return;
        }

        try
        {
            if (!TryNormalizeGhostColor(GhostTextColorTextBox.Text, out string ghostTextColor))
            {
                SetSaveMessage("GhostTextColorInvalid");
                GhostTextColorTextBox.Focus();
                GhostTextColorTextBox.SelectAll();
                return;
            }

            if (CloudEnabledCheckBox.IsChecked == true && string.IsNullOrWhiteSpace(EndpointTextBox.Text))
            {
                SetSaveMessage("EndpointRequiredWhenEnabled");
                SettingsTabs.SelectedIndex = 2;
                EndpointTextBox.Focus();
                return;
            }

            var profiles = settings.ProviderProfiles
                .Where(static profile => profile.Kind != CompletionProviderKind.OpenAiCompatible)
                .ToList();

            string selectedProvider = "local";
            if (!string.IsNullOrWhiteSpace(EndpointTextBox.Text))
            {
                if (!TryGetEndpointUri(EndpointTextBox.Text, out Uri endpoint))
                {
                    SetSaveMessage("EndpointUrlInvalidSave");
                    SettingsTabs.SelectedIndex = 2;
                    EndpointTextBox.Focus();
                    EndpointTextBox.SelectAll();
                    return;
                }

                if (string.IsNullOrWhiteSpace(EndpointModelTextBox.Text))
                {
                    SetSaveMessage("EndpointModelRequired");
                    SettingsTabs.SelectedIndex = 2;
                    EndpointModelTextBox.Focus();
                    return;
                }

                ProviderProfileV1 custom = new(
                    "custom",
                    Text("CustomProviderName"),
                    CompletionProviderKind.OpenAiCompatible,
                    endpoint,
                    EndpointModelTextBox.Text.Trim(),
                    "provider/custom",
                    true,
                    1);
                profiles.Add(custom);
                if (CloudEnabledCheckBox.IsChecked == true)
                {
                    selectedProvider = custom.Id;
                }

                if (!string.IsNullOrEmpty(ApiKeyPasswordBox.Password))
                {
                    await runtime.SaveCredentialAsync(custom.CredentialName!, ApiKeyPasswordBox.Password);
                    ApiKeyPasswordBox.Clear();
                }
            }

            SettingsV1 updated = settings with
            {
                Enabled = EnabledCheckBox.IsChecked == true,
                StartWithWindows = StartWithWindowsCheckBox.IsChecked == true,
                GhostTextColor = ghostTextColor,
                DebounceMilliseconds = (int)DebounceSlider.Value,
                MaximumPrefixCharacters = prefix,
                MaximumSuffixCharacters = suffix,
                CloudProvidersEnabled = CloudEnabledCheckBox.IsChecked == true,
                SelectedProviderId = selectedProvider,
                ProviderProfiles = profiles,
                ExcludedApplications = ExcludedAppsListBox.Items.Cast<string>().OrderBy(static item => item).ToArray(),
            };

            settingsStore.Save(updated);
            StartupRegistrationService.SetEnabled(updated.StartWithWindows);
            await runtime.ApplySettingsAsync(updated);
            settings = updated;
            SetSaveMessage("SettingsSaved");
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            SetSaveMessage("SettingsSaveFailed");
            RedactingFileLogger.Shared.Error("settings_save_failed", exception);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => HideRequested?.Invoke(this, EventArgs.Empty);

    private void DebounceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateDebounceText();

    private void UpdateDebounceText()
    {
        if (DebounceValueText is not null)
        {
            DebounceValueText.Text = LocalizationService.Format("DebounceValueFormat", (int)DebounceSlider.Value);
        }
    }

    private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!isLoadingControls && LanguageComboBox.SelectedItem is ComboBoxItem { Tag: string culture })
        {
            LocalizationService.Apply(culture);
        }
    }

    private void QuickStartOpenModelButton_Click(object sender, RoutedEventArgs e) => SettingsTabs.SelectedIndex = 1;

    private void QuickStartOpenDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsTabs.SelectedIndex = 5;
        RefreshDiagnostics();
    }

    private void GhostColorPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string color })
        {
            GhostTextColorTextBox.Text = color;
        }
    }

    private void GhostColorResetButton_Click(object sender, RoutedEventArgs e) =>
        GhostTextColorTextBox.Text = SettingsV1.DefaultGhostTextColor;

    private void GhostTextColorTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (GhostTextColorPreview is not null
            && TryNormalizeGhostColor(GhostTextColorTextBox.Text, out string color))
        {
            GhostTextColorPreview.Foreground = new SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));
        }
    }

    internal static bool TryNormalizeGhostColor(string? value, out string normalized)
    {
        string candidate = value?.Trim() ?? string.Empty;
        if (candidate.Length == 7
            && candidate[0] == '#'
            && candidate.AsSpan(1).ToArray().All(Uri.IsHexDigit))
        {
            normalized = candidate.ToUpperInvariant();
            return true;
        }

        normalized = string.Empty;
        return false;
    }

    private async void DownloadModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (runtime is null)
        {
            SetModelStatusMessage("RuntimeUnavailable");
            return;
        }

        MessageBoxResult consent = System.Windows.MessageBox.Show(
            this,
            Text("ModelDownloadConsentMessage"),
            Text("ModelDownloadConsentTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Information,
            MessageBoxResult.No);
        if (consent != MessageBoxResult.Yes)
        {
            return;
        }

        DownloadModelButton.IsEnabled = false;
        ApplyModelViewState(ModelViewState.Downloading);
        SetModelStatusMessage("ModelStatusDownloading");
        try
        {
            var progress = new Progress<ModelOperationProgress>(UpdateModelProgress);
            await runtime.EnsureModelAsync(progress);
            RefreshModelStatus();
        }
        catch (Exception exception)
        {
            SetModelStatusMessage("ModelDownloadFailed");
            ClearModelProgressMessage();
            ApplyModelViewState(ModelViewState.Error);
            RedactingFileLogger.Shared.Error("model_download_failed", exception);
        }
        finally
        {
            DownloadModelButton.IsEnabled = true;
        }
    }

    private async void ImportModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (runtime is null)
        {
            SetModelStatusMessage("RuntimeUnavailable");
            return;
        }

        Microsoft.Win32.OpenFileDialog dialog = new()
        {
            Title = Text("ImportModelDialogTitle"),
            Filter = Text("GgufFileFilter"),
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        SetModelStatusMessage("ModelStatusImporting");
        ApplyModelViewState(ModelViewState.Importing);
        try
        {
            await runtime.ImportModelAsync(dialog.FileName, new Progress<ModelOperationProgress>(UpdateModelProgress));
            RefreshModelStatus();
        }
        catch (Exception exception)
        {
            SetModelStatusMessage("ModelImportFailed");
            ClearModelProgressMessage();
            ApplyModelViewState(ModelViewState.Error);
            RedactingFileLogger.Shared.Error("model_import_failed", exception);
        }
    }

    private async void DeleteModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (runtime is null)
        {
            SetModelStatusMessage("RuntimeUnavailable");
            return;
        }

        MessageBoxResult result = System.Windows.MessageBox.Show(
            this,
            Text("DeleteModelConfirm"),
            Text("DeleteModelTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (result == MessageBoxResult.Yes)
        {
            try
            {
                await runtime.DeleteModelAsync();
                RefreshModelStatus();
            }
            catch (Exception exception)
            {
                SetModelStatusMessage("ModelDeleteFailed");
                ApplyModelViewState(ModelViewState.Error);
                RedactingFileLogger.Shared.Error("model_delete_failed", exception);
            }
        }
    }

    private async void TestEndpointButton_Click(object sender, RoutedEventArgs e)
    {
        if (runtime is null)
        {
            SetEndpointMessage("RuntimeUnavailable");
            return;
        }

        if (!TryGetEndpointUri(EndpointTextBox.Text, out Uri endpoint))
        {
            SetEndpointMessage("EndpointInvalid");
            EndpointTextBox.Focus();
            EndpointTextBox.SelectAll();
            return;
        }

        SetEndpointMessage("EndpointTesting");
        try
        {
            await runtime.TestEndpointAsync(endpoint, EndpointModelTextBox.Text.Trim(), ApiKeyPasswordBox.Password);
            SetEndpointMessage("EndpointSuccess");
        }
        catch (Exception exception)
        {
            SetEndpointMessage("EndpointFailed");
            RedactingFileLogger.Shared.Error("endpoint_test_failed", exception);
        }
    }

    private async void DeleteCredentialButton_Click(object sender, RoutedEventArgs e)
    {
        if (runtime is null)
        {
            SetEndpointMessage("RuntimeUnavailable");
            return;
        }

        try
        {
            await runtime.DeleteCredentialAsync("provider/custom");
            ApiKeyPasswordBox.Clear();
            SetEndpointMessage("CredentialDeleted");
        }
        catch (Exception exception)
        {
            SetEndpointMessage("EndpointFailed");
            RedactingFileLogger.Shared.Error("credential_delete_failed", exception);
        }
    }

    private void AddExcludedAppButton_Click(object sender, RoutedEventArgs e)
    {
        Microsoft.Win32.OpenFileDialog dialog = new()
        {
            Title = Text("SelectExecutableDialogTitle"),
            Filter = Text("ExecutableFileFilter"),
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
        {
            string[] values = ExcludedAppsListBox.Items
                .Cast<string>()
                .Append(Path.GetFileName(dialog.FileName))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static item => item)
                .ToArray();
            ExcludedAppsListBox.ItemsSource = values;
        }
    }

    private void RemoveExcludedAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (ExcludedAppsListBox.SelectedItem is string selected)
        {
            ExcludedAppsListBox.ItemsSource = ExcludedAppsListBox.Items
                .Cast<string>()
                .Where(item => !string.Equals(item, selected, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
    }

    private void OpenPrivacyButton_Click(object sender, RoutedEventArgs e)
    {
        if (!OpenPath(Path.Combine(AppContext.BaseDirectory, "docs", "PRIVACY.md")))
        {
            SetSaveMessage("PrivacyDocumentMissing");
        }
    }

    private void RefreshDiagnosticsButton_Click(object sender, RoutedEventArgs e) => RefreshDiagnostics();

    private async void ExportDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        Microsoft.Win32.SaveFileDialog dialog = new()
        {
            Title = Text("ExportDiagnosticsDialogTitle"),
            Filter = Text("ZipFileFilter"),
            FileName = $"InputCompleter-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
        };
        if (dialog.ShowDialog(this) != true || runtime is null)
        {
            return;
        }

        try
        {
            await runtime.ExportDiagnosticsAsync(dialog.FileName);
            SetSaveMessage("DiagnosticsExported");
        }
        catch (Exception exception)
        {
            SetSaveMessage("DiagnosticsExportFailed");
            RedactingFileLogger.Shared.Error("diagnostics_export_failed", exception);
        }
    }

    private void OpenLogsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!OpenPath(AppPaths.LogsDirectory))
        {
            SetSaveMessage("OpenPathFailed");
        }
    }

    private void RefreshDiagnostics() => DiagnosticsTextBox.Text = GetLocalizedDiagnosticSummary();

    private string GetLocalizedDiagnosticSummary()
    {
        if (runtime is null)
        {
            return Text("DiagnosticsNotAttached");
        }

        string[] lines = runtime.GetDiagnosticSummary().Split(
            [Environment.NewLine],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(Environment.NewLine, lines.Select(LocalizeDiagnosticLine));
    }

    private void RefreshModelStatus()
    {
        if (runtime is null)
        {
            return;
        }

        SetModelStatusMessage(runtime.IsModelInstalled ? "ModelStatusReady" : "ModelStatusMissing");
        ModelProgressBar.Value = runtime.IsModelInstalled ? 100 : 0;
        ApplyModelViewState(runtime.IsModelInstalled ? ModelViewState.Ready : ModelViewState.Missing);
        if (runtime.IsModelInstalled)
        {
            SetModelProgressMessage("ModelProgressVerified");
        }
        else
        {
            ClearModelProgressMessage();
        }

        RefreshQuickStart();
    }

    private void RefreshQuickStart()
    {
        if (QuickStartEnabledCheck is null)
        {
            return;
        }

        bool enabled = runtime?.Settings.Enabled ?? settings.Enabled;
        bool modelReady = runtime?.IsModelInstalled == true;
        bool runtimeReady = runtime?.Status.Health == RuntimeHealth.Ready;
        QuickStartEnabledCheck.IsChecked = enabled;
        QuickStartModelCheck.IsChecked = modelReady;
        QuickStartRuntimeCheck.IsChecked = runtimeReady;
        if (runtime?.Status is { Health: RuntimeHealth.Error } failed)
        {
            QuickStartDetailText.Text = LocalizationService.Format(
                "QuickStartFailed",
                failed.StartupPhase ?? failed.DetailCode ?? "unknown");
        }
        else if (runtime?.Status is { Health: RuntimeHealth.Degraded } starting)
        {
            string phase = starting.StartupPhase ?? starting.State;
            string progress = starting.ProgressPercent is { } percent ? $" {percent:F1}%" : string.Empty;
            QuickStartDetailText.Text = LocalizationService.Format("QuickStartStarting", string.Concat(phase, progress));
        }
        else
        {
            QuickStartDetailText.SetResourceReference(TextBlock.TextProperty, "QuickStartHowTo");
        }

        QuickStartExpander.IsExpanded = !(enabled && modelReady && runtimeReady);
    }

    private void UpdateModelProgress(ModelOperationProgress progress)
    {
        ModelProgressBar.Value = progress.Percent;
        if (progress.Percent >= 100 || progress.Message.Contains("verified", StringComparison.OrdinalIgnoreCase))
        {
            ApplyModelViewState(ModelViewState.Verifying);
            SetModelProgressMessage("ModelProgressVerified");
        }
        else if (progress.Message.Contains("copy", StringComparison.OrdinalIgnoreCase))
        {
            ApplyModelViewState(ModelViewState.Importing);
            SetModelProgressMessage("ModelProgressImporting", progress.Percent);
        }
        else
        {
            ApplyModelViewState(ModelViewState.Downloading);
            SetModelProgressMessage("ModelProgressDownloading", progress.Percent);
        }
    }

    internal static ModelViewPresentation GetModelViewPresentation(ModelViewState state) => state switch
    {
        ModelViewState.Ready => new(false, false, true),
        ModelViewState.Downloading or ModelViewState.Importing or ModelViewState.Verifying => new(true, false, false),
        ModelViewState.Missing or ModelViewState.Error => new(false, true, false),
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    private void ApplyModelViewState(ModelViewState state)
    {
        ModelViewPresentation presentation = GetModelViewPresentation(state);
        ModelProgressBar.Visibility = presentation.ProgressVisible ? Visibility.Visible : Visibility.Collapsed;
        DownloadModelButton.Visibility = presentation.DownloadVisible ? Visibility.Visible : Visibility.Collapsed;
        DeleteModelButton.Visibility = presentation.DeleteVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        UpdateDebounceText();
        RenderModelStatusMessage();
        RenderMessage(ModelProgressText, modelProgressMessage);
        RenderMessage(EndpointStatusText, endpointStatusMessage);
        RenderMessage(SaveStatusText, saveStatusMessage);
        RefreshDiagnostics();
        RefreshQuickStart();
        if (lastStatus is not null)
        {
            UpdateStatus(lastStatus);
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!allowClose)
        {
            e.Cancel = true;
            HideRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        saveMessageTimer.Stop();
        LocalizationService.LanguageChanged -= OnLanguageChanged;
    }

    private void SetModelStatusMessage(string resourceKey, params object?[] arguments)
    {
        modelStatusMessage = new LocalizedMessage(resourceKey, arguments);
        RenderModelStatusMessage();
    }

    private void RenderModelStatusMessage()
    {
        RenderMessage(ModelStatusText, modelStatusMessage);
        System.Windows.Automation.AutomationProperties.SetName(ModelProgressBar, ModelStatusText.Text);
    }

    private void SetModelProgressMessage(string resourceKey, params object?[] arguments)
    {
        modelProgressMessage = new LocalizedMessage(resourceKey, arguments);
        RenderMessage(ModelProgressText, modelProgressMessage);
    }

    private void ClearModelProgressMessage()
    {
        modelProgressMessage = null;
        ModelProgressBar.Value = 0;
        ModelProgressBar.Visibility = Visibility.Collapsed;
        ModelProgressText.ClearValue(TextBlock.TextProperty);
    }

    private void SetEndpointMessage(string resourceKey, params object?[] arguments)
    {
        endpointStatusMessage = new LocalizedMessage(resourceKey, arguments);
        RenderMessage(EndpointStatusText, endpointStatusMessage);
    }

    private void SetSaveMessage(string resourceKey, params object?[] arguments)
    {
        saveMessageTimer.Stop();
        saveStatusMessage = new LocalizedMessage(resourceKey, arguments);
        RenderMessage(SaveStatusText, saveStatusMessage);
        if (string.Equals(resourceKey, "SettingsSaved", StringComparison.Ordinal))
        {
            saveMessageTimer.Start();
        }
    }

    private void SaveMessageTimer_Tick(object? sender, EventArgs e)
    {
        saveMessageTimer.Stop();
        if (saveStatusMessage?.ResourceKey == "SettingsSaved")
        {
            saveStatusMessage = null;
            RenderMessage(SaveStatusText, null);
        }
    }

    private static void RenderMessage(TextBlock target, LocalizedMessage? message) =>
        target.Text = message is null ? string.Empty : LocalizationService.Format(message.ResourceKey, message.Arguments);

    private static string LocalizeDiagnosticLine(string line)
    {
        int separator = line.IndexOf(':');
        if (separator < 0)
        {
            return line;
        }

        string label = line[..separator];
        string value = line[(separator + 1)..].Trim();
        string resourceKey = label switch
        {
            "Input Completer" => "DiagAppVersion",
            "OS" => "DiagOS",
            "Process" => "DiagProcess",
            "Enabled" => "DiagEnabled",
            "Runtime" => "DiagRuntime",
            "Startup phase" => "DiagStartupPhase",
            "Phase elapsed" => "DiagPhaseElapsed",
            "Startup progress" => "DiagStartupProgress",
            "Coordinator" => "DiagCoordinator",
            "Coordinator states" => "DiagCoordinatorStates",
            "Last coordinator failure" => "DiagLastCoordinatorFailure",
            "Input events" => "DiagInputEvents",
            "Input event kinds" => "DiagInputEventKinds",
            "Last key" => "DiagLastKey",
            "Context capture" => "DiagContextCapture",
            "Revision" => "DiagRevision",
            "Model installed" => "DiagModelInstalled",
            "Provider" => "DiagProvider",
            "Content logging" => "DiagContentLogging",
            _ => string.Empty,
        };
        if (string.IsNullOrEmpty(resourceKey))
        {
            return line;
        }

        string localizedValue = label switch
        {
            "Enabled" or "Model installed" => LocalizeBoolean(value),
            "Runtime" or "Coordinator" or "Content logging" or "Startup phase" => LocalizeDiagnosticState(value),
            "Startup progress" when string.Equals(value, "none", StringComparison.OrdinalIgnoreCase) => Text("DiagNone"),
            "Phase elapsed" when string.Equals(value, "none", StringComparison.OrdinalIgnoreCase) => Text("DiagNone"),
            "Last coordinator failure" when string.Equals(value, "none", StringComparison.OrdinalIgnoreCase) => Text("DiagNone"),
            "Last key" when string.Equals(value, "none", StringComparison.OrdinalIgnoreCase) => Text("DiagNone"),
            _ => value,
        };
        return $"{Text(resourceKey)}: {localizedValue}";
    }

    private static string LocalizeBoolean(string value) =>
        bool.TryParse(value, out bool result) ? Text(result ? "DiagYes" : "DiagNo") : value;

    private static string LocalizeDiagnosticState(string value)
    {
        int detailStart = value.IndexOf(" (", StringComparison.Ordinal);
        if (detailStart >= 0 && value.EndsWith(')'))
        {
            string state = value[..detailStart];
            string detail = value[(detailStart + 2)..^1];
            return $"{LocalizeDiagnosticCode(state)} ({LocalizeDiagnosticCode(detail)})";
        }

        return LocalizeDiagnosticCode(value);
    }

    private static string LocalizeDiagnosticCode(string value) => value.ToLowerInvariant() switch
    {
        "none" => Text("DiagNone"),
        "not-started" => Text("DiagNotStarted"),
        "disabled" => Text("DiagDisabled"),
        "idle" => Text("DiagIdle"),
        "starting" => Text("DiagStarting"),
        "error" => Text("DiagError"),
        "debouncing" => Text("DiagDebouncing"),
        "capturing" => Text("DiagCapturing"),
        "generating" => Text("DiagGenerating"),
        "visible" => Text("DiagVisible"),
        "accepting" => Text("DiagAccepting"),
        _ => value,
    };

    private static bool TryParseBoundedInteger(string text, int minimum, int maximum, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= minimum && value <= maximum;

    private static bool TryGetEndpointUri(string text, out Uri endpoint)
    {
        if (Uri.TryCreate(text.Trim(), UriKind.Absolute, out Uri? candidate) &&
            (string.Equals(candidate.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(candidate.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && candidate.IsLoopback))
        {
            endpoint = candidate;
            return true;
        }

        endpoint = null!;
        return false;
    }

    private static string Text(string resourceKey) => LocalizationService.GetString(resourceKey);

    private static bool OpenPath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private sealed record LocalizedMessage(string ResourceKey, object?[] Arguments);
}
