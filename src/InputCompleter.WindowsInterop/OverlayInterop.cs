using System.ComponentModel;
using System.Runtime.InteropServices;

namespace InputCompleter.WindowsInterop;

public readonly record struct PixelPoint(int X, int Y);

public readonly record struct PixelSize(int Width, int Height);

public readonly record struct PixelRectangle(int X, int Y, int Width, int Height)
{
    public int Right => checked(X + Width);

    public int Bottom => checked(Y + Height);
}

public static class OverlayPlacement
{
    public static PixelRectangle ClampToWorkArea(
        PixelPoint caretBottomLeft,
        PixelSize overlay,
        PixelRectangle workArea,
        int gap = 2)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(overlay.Width);
        ArgumentOutOfRangeException.ThrowIfNegative(overlay.Height);

        int x = caretBottomLeft.X;
        int y = checked(caretBottomLeft.Y + gap);
        if (x + overlay.Width > workArea.Right)
        {
            x = workArea.Right - overlay.Width;
        }

        if (x < workArea.X)
        {
            x = workArea.X;
        }

        if (y + overlay.Height > workArea.Bottom)
        {
            y = caretBottomLeft.Y - gap - overlay.Height;
        }

        if (y < workArea.Y)
        {
            y = workArea.Y;
        }

        return new PixelRectangle(x, y, overlay.Width, overlay.Height);
    }

    public static PixelRectangle GetMonitorWorkArea(PixelPoint point)
    {
        nint monitor = NativeMethods.MonitorFromPoint(
            new NativeMethods.Point(point.X, point.Y),
            NativeMethods.MonitorDefaultToNearest);
        NativeMethods.MonitorInfo info = new()
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>(),
        };
        if (monitor == 0 || !NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not resolve the monitor work area.");
        }

        return new PixelRectangle(
            info.Work.Left,
            info.Work.Top,
            info.Work.Right - info.Work.Left,
            info.Work.Bottom - info.Work.Top);
    }
}

public static class OverlayWindowInterop
{
    public static void Configure(nint window)
    {
        if (window == 0)
        {
            throw new ArgumentException("The overlay window handle cannot be zero.", nameof(window));
        }

        nint styles = NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlExStyle);
        nint overlayStyles = NativeMethods.WsExNoActivate
            | NativeMethods.WsExToolWindow
            | NativeMethods.WsExTopmost
            | NativeMethods.WsExLayered
            | NativeMethods.WsExTransparent;
        Marshal.SetLastPInvokeError(0);
        NativeMethods.SetWindowLongPtr(window, NativeMethods.GwlExStyle, styles | overlayStyles);
        int error = Marshal.GetLastPInvokeError();
        if (error != 0)
        {
            throw new Win32Exception(error, "Could not configure overlay extended window styles.");
        }

        if (!NativeMethods.SetWindowPos(
                window,
                NativeMethods.HwndTopmost,
                0,
                0,
                0,
                0,
                NativeMethods.SwpNoMove
                    | NativeMethods.SwpNoSize
                    | NativeMethods.SwpNoActivate
                    | NativeMethods.SwpShowWindow))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not place the overlay above normal windows.");
        }
    }

    public static bool TryHandleWindowMessage(uint message, out nint result)
    {
        switch (message)
        {
            case NativeMethods.WmNcHitTest:
                result = NativeMethods.HtTransparent;
                return true;
            case NativeMethods.WmMouseActivate:
                result = NativeMethods.MaNoActivate;
                return true;
            default:
                result = 0;
                return false;
        }
    }

    public static double GetScaleForWindow(nint window)
    {
        uint dpi = NativeMethods.GetDpiForWindow(window);
        return dpi == 0 ? 1d : dpi / 96d;
    }
}
