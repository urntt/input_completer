using System.Drawing;
using System.Windows.Forms;
using InputCompleter.App.Runtime;

namespace InputCompleter.App.Infrastructure;

internal sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu;
    private readonly ToolStripMenuItem settingsItem;
    private readonly ToolStripMenuItem toggleItem;
    private readonly ToolStripMenuItem exitItem;
    private readonly Icon brandIcon;
    private RuntimeStatus lastStatus = RuntimeStatus.Starting(enabled: true);

    public TrayIconService(Action showSettings, Action toggleEnabled, Action exit)
    {
        ArgumentNullException.ThrowIfNull(showSettings);
        ArgumentNullException.ThrowIfNull(toggleEnabled);
        ArgumentNullException.ThrowIfNull(exit);

        settingsItem = new ToolStripMenuItem(string.Empty, null, (_, _) => showSettings());
        toggleItem = new ToolStripMenuItem(string.Empty, null, (_, _) => toggleEnabled());
        exitItem = new ToolStripMenuItem(string.Empty, null, (_, _) => exit());
        menu = new ContextMenuStrip();
        menu.Items.Add(settingsItem);
        menu.Items.Add(toggleItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        using Icon? associatedIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        brandIcon = associatedIcon is null ? (Icon)SystemIcons.Application.Clone() : (Icon)associatedIcon.Clone();
        icon = new NotifyIcon
        {
            Icon = brandIcon,
            Visible = true,
            ContextMenuStrip = menu,
        };
        icon.DoubleClick += (_, _) => showSettings();
        LocalizationService.LanguageChanged += OnLanguageChanged;
        ApplyLocalizedText();
    }

    public void Update(RuntimeStatus status)
    {
        lastStatus = status ?? throw new ArgumentNullException(nameof(status));
        ApplyLocalizedText();
    }

    public void Dispose()
    {
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        icon.Visible = false;
        icon.Dispose();
        brandIcon.Dispose();
        menu.Dispose();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => ApplyLocalizedText();

    private void ApplyLocalizedText()
    {
        settingsItem.Text = LocalizationService.GetString("TraySettings");
        toggleItem.Text = LocalizationService.GetString(lastStatus.Enabled ? "TrayPause" : "TrayEnable");
        exitItem.Text = LocalizationService.GetString("TrayExit");
        string statusResourceKey = lastStatus.Health == RuntimeHealth.Error
            ? "TrayError"
            : !lastStatus.Enabled
                ? "TrayPaused"
                : lastStatus.Health == RuntimeHealth.Degraded ? "TrayStarting" : "TrayReady";
        icon.Text = LocalizationService.GetString(statusResourceKey);
    }
}
