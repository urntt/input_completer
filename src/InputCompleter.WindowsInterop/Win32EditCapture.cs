using System.Runtime.InteropServices;
using InputCompleter.Core;

namespace InputCompleter.WindowsInterop;

public sealed record Win32EditCaptureResult(
    string TextBeforeCaret,
    string TextAfterCaret,
    int SelectionStart,
    int SelectionLength,
    CaretRectangleV1 Caret);

public static class Win32EditCapture
{
    private const int MaximumWindowTextCharacters = 1024 * 1024;

    public static unsafe bool TryCapture(
        WindowTargetInfo target,
        int maximumPrefixCharacters,
        int maximumSuffixCharacters,
        out Win32EditCaptureResult? capture)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumPrefixCharacters);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumSuffixCharacters);
        capture = null;

        if (!target.IsStandardEdit || target.IsPassword)
        {
            return false;
        }

        if (NativeMethods.SendMessageTimeout(
                target.FocusedControlHandle,
                NativeMethods.WmGetTextLength,
                0,
                0,
                NativeMethods.SmtoBlock | NativeMethods.SmtoAbortIfHung,
                100,
                out nuint lengthResult) == 0
            || lengthResult > MaximumWindowTextCharacters)
        {
            return false;
        }

        int textLength = checked((int)lengthResult);
        char[] textBuffer = new char[textLength + 1];
        nuint copiedResult;
        fixed (char* textPointer = textBuffer)
        {
            if (NativeMethods.SendMessageTimeout(
                    target.FocusedControlHandle,
                    NativeMethods.WmGetText,
                    (nuint)textBuffer.Length,
                    (nint)textPointer,
                    NativeMethods.SmtoBlock | NativeMethods.SmtoAbortIfHung,
                    100,
                    out copiedResult) == 0)
            {
                return false;
            }
        }

        int copied = checked((int)Math.Min(copiedResult, (nuint)textLength));
        string text = copied > 0 ? new string(textBuffer, 0, copied) : string.Empty;

        uint selectionStart = 0;
        uint selectionEnd = 0;
        if (NativeMethods.SendMessageTimeout(
                target.FocusedControlHandle,
                NativeMethods.EmGetSel,
                (nuint)(&selectionStart),
                (nint)(&selectionEnd),
                NativeMethods.SmtoBlock | NativeMethods.SmtoAbortIfHung,
                100,
                out _) == 0)
        {
            return false;
        }
        int start = (int)Math.Min(selectionStart, (uint)text.Length);
        int end = (int)Math.Min(selectionEnd, (uint)text.Length);
        if (end < start)
        {
            (start, end) = (end, start);
        }

        int prefixStart = Math.Max(0, start - maximumPrefixCharacters);
        int suffixEnd = Math.Min(text.Length, end + maximumSuffixCharacters);
        string before = text[prefixStart..start];
        string after = text[end..suffixEnd];

        capture = new Win32EditCaptureResult(
            before,
            after,
            start,
            end - start,
            GetCaret(target.FocusedControlHandle));
        return true;
    }

    private static CaretRectangleV1 GetCaret(nint fallbackWindow)
    {
        uint threadId = NativeMethods.GetWindowThreadProcessId(fallbackWindow, out _);
        NativeMethods.GuiThreadInfo info = new()
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.GuiThreadInfo>(),
        };
        if (!NativeMethods.GetGUIThreadInfo(threadId, ref info))
        {
            return CaretRectangleV1.Empty;
        }

        nint caretWindow = info.CaretWindow != 0 ? info.CaretWindow : fallbackWindow;
        NativeMethods.Point topLeft = new(info.CaretRectangle.Left, info.CaretRectangle.Top);
        NativeMethods.Point bottomRight = new(info.CaretRectangle.Right, info.CaretRectangle.Bottom);
        if (!NativeMethods.ClientToScreen(caretWindow, ref topLeft)
            || !NativeMethods.ClientToScreen(caretWindow, ref bottomRight))
        {
            return CaretRectangleV1.Empty;
        }

        return new CaretRectangleV1(
            topLeft.X,
            topLeft.Y,
            Math.Max(1, bottomRight.X - topLeft.X),
            Math.Max(1, bottomRight.Y - topLeft.Y));
    }
}
