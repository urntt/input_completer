using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace InputCompleter.TestHost;

public sealed partial class NativeEditHost : HwndHost
{
    public string InitialText { get; set; } = string.Empty;

    public int InitialSelectionStart { get; set; }

    public int InitialSelectionLength { get; set; }

    public bool IsMultiline { get; set; }

    public void Reset(string text, int selectionStart, int selectionLength = 0)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(selectionStart);
        ArgumentOutOfRangeException.ThrowIfNegative(selectionLength);
        if (Handle == 0)
        {
            throw new InvalidOperationException("The native edit control has not been created.");
        }

        if (!NativeMethods.SetWindowTextW(Handle, text))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        int selectionEnd = checked(selectionStart + selectionLength);
        _ = NativeMethods.SendMessageW(Handle, NativeMethods.EmSetSelection, (nuint)selectionStart, (nint)selectionEnd);
        _ = NativeMethods.SetFocus(Handle);
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        uint style = NativeMethods.WsChild
            | NativeMethods.WsVisible
            | NativeMethods.WsTabStop
            | NativeMethods.EsAutoHorizontalScroll;
        if (IsMultiline)
        {
            style &= ~NativeMethods.EsAutoHorizontalScroll;
            style |= NativeMethods.EsMultiline
                | NativeMethods.EsAutoVerticalScroll
                | NativeMethods.WsVerticalScroll
                | NativeMethods.EsWantReturn;
        }

        nint handle = NativeMethods.CreateWindowExW(
            NativeMethods.WsExClientEdge,
            "EDIT",
            InitialText,
            style,
            0,
            0,
            0,
            0,
            hwndParent.Handle,
            0,
            0,
            0);
        if (handle == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        nint font = NativeMethods.GetStockObject(NativeMethods.DefaultGuiFont);
        _ = NativeMethods.SendMessageW(handle, NativeMethods.WmSetFont, (nuint)font, (nint)1);
        int selectionEnd = checked(InitialSelectionStart + InitialSelectionLength);
        _ = NativeMethods.SendMessageW(
            handle,
            NativeMethods.EmSetSelection,
            (nuint)Math.Max(0, InitialSelectionStart),
            (nint)Math.Max(0, selectionEnd));
        return new HandleRef(this, handle);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _ = NativeMethods.DestroyWindow(hwnd.Handle);
    }

    private static partial class NativeMethods
    {
        internal const uint WsExClientEdge = 0x00000200;
        internal const uint WsChild = 0x40000000;
        internal const uint WsVisible = 0x10000000;
        internal const uint WsTabStop = 0x00010000;
        internal const uint WsVerticalScroll = 0x00200000;
        internal const uint EsMultiline = 0x00000004;
        internal const uint EsAutoVerticalScroll = 0x00000040;
        internal const uint EsAutoHorizontalScroll = 0x00000080;
        internal const uint EsWantReturn = 0x00001000;
        internal const uint WmSetFont = 0x0030;
        internal const uint EmSetSelection = 0x00B1;
        internal const int DefaultGuiFont = 17;

        [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        internal static partial nint CreateWindowExW(
            uint extendedStyle,
            string className,
            string windowName,
            uint style,
            int x,
            int y,
            int width,
            int height,
            nint parent,
            nint menu,
            nint instance,
            nint parameter);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool DestroyWindow(nint window);

        [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
        internal static partial nint SendMessageW(nint window, uint message, nuint wParam, nint lParam);

        [LibraryImport("user32.dll", EntryPoint = "SetWindowTextW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool SetWindowTextW(nint window, string text);

        [LibraryImport("user32.dll")]
        internal static partial nint SetFocus(nint window);

        [LibraryImport("gdi32.dll")]
        internal static partial nint GetStockObject(int objectIndex);
    }
}
