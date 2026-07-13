using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using InputCompleter.Core;
using InputCompleter.WindowsInterop;

namespace InputCompleter.App.Windows;

public partial class OverlayWindow : Window
{
    private nint handle;
    private string textColor = SettingsV1.DefaultGhostTextColor;

    internal OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    internal void SetTextColor(string color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(color);
        textColor = color;
        ApplyTextColor();
    }

    internal System.Windows.Media.Brush CurrentTextBrush => SuggestionText.Foreground;

    internal string CurrentSuggestion => SuggestionText.Text;

    private void ApplyTextColor()
    {
        SuggestionText.Foreground = ResolveTextBrush(textColor, SystemParameters.HighContrast);
    }

    internal static System.Windows.Media.Brush ResolveTextBrush(string color, bool highContrast) => highContrast
        ? System.Windows.SystemColors.GrayTextBrush
        : new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));

    public void ShowSuggestion(ContextSnapshotV1 snapshot, string text)
    {
        ApplyTextColor();
        SuggestionText.Text = text;
        if (!IsVisible)
        {
            Show();
        }

        UpdateLayout();
        Position(snapshot);
    }

    public void HideSuggestion()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        handle = new WindowInteropHelper(this).Handle;
        OverlayWindowInterop.Configure(handle);
        HwndSource.FromHwnd(handle)?.AddHook(WindowMessageHook);
    }

    private nint WindowMessageHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (OverlayWindowInterop.TryHandleWindowMessage((uint)message, out nint result))
        {
            handled = true;
            return result;
        }

        return 0;
    }

    private void Position(ContextSnapshotV1 snapshot)
    {
        double scale = handle == 0 ? 1d : OverlayWindowInterop.GetScaleForWindow(handle);
        int width = Math.Max(1, (int)Math.Ceiling(ActualWidth * scale));
        int height = Math.Max(1, (int)Math.Ceiling(ActualHeight * scale));
        PixelPoint caret = new(
            (int)Math.Round(snapshot.Caret.X),
            (int)Math.Round(snapshot.Caret.Y + snapshot.Caret.Height));
        PixelRectangle workArea = OverlayPlacement.GetMonitorWorkArea(caret);
        PixelRectangle placement = OverlayPlacement.ClampToWorkArea(caret, new PixelSize(width, height), workArea);
        Left = placement.X / scale;
        Top = placement.Y / scale;
    }
}
