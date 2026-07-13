using System.Windows;

namespace InputCompleter.TestHost;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void WindowLoaded(object sender, RoutedEventArgs e) => ResetMiddleCaret();

    private void ResetMiddleCaretClick(object sender, RoutedEventArgs e) => ResetMiddleCaret();

    private void ResetSelectionClick(object sender, RoutedEventArgs e)
    {
        const int quickStart = 4;
        const int quickLength = 5;
        SelectionTextBox.Focus();
        SelectionTextBox.Select(quickStart, quickLength);
    }

    private void ResetNativeEndCaretClick(object sender, RoutedEventArgs e)
    {
        const string text = "Please complete this native sentence: the fastest way to learn is";
        NativeSingleLineEditHost.Reset(text, text.Length);
    }

    private void ResetMiddleCaret()
    {
        MiddleCaretTextBox.Focus();
        MiddleCaretTextBox.CaretIndex = "Alpha bravo ".Length;
    }
}
