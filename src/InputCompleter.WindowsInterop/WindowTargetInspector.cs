using System.Diagnostics;
using System.Runtime.InteropServices;

namespace InputCompleter.WindowsInterop;

public sealed record WindowTargetInfo(
    nint WindowHandle,
    nint FocusedControlHandle,
    int ProcessId,
    string ProcessName,
    string WindowClass,
    bool IsPassword,
    bool IsSecureDesktop,
    bool IsCredentialUi,
    bool IsElevated,
    bool IsTerminal,
    bool IsGameOrAntiCheat,
    bool IsStandardEdit);

public static class WindowTargetClassifier
{
    private static readonly HashSet<string> CredentialProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "consent",
        "CredentialUIBroker",
        "LogonUI",
        "LockApp",
        "SecurityHealthSystray",
        "UserAccountControlSettings",
    };

    private static readonly HashSet<string> TerminalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd",
        "conhost",
        "OpenConsole",
        "powershell",
        "pwsh",
        "WindowsTerminal",
        "WindowsTerminalPreview",
    };

    private static readonly HashSet<string> GameOrAntiCheatProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "EasyAntiCheat",
        "EasyAntiCheat_EOS",
        "BEService",
        "vgc",
        "vgtray",
        "RiotClientServices",
    };

    public static bool IsCredentialUi(string processName, string windowClass)
    {
        return CredentialProcesses.Contains(processName)
            || windowClass.Contains("Credential", StringComparison.OrdinalIgnoreCase)
            || windowClass.Contains("Logon", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTerminal(string processName) => TerminalProcesses.Contains(processName);

    public static bool IsGameOrAntiCheat(string processName, string windowClass)
    {
        return GameOrAntiCheatProcesses.Contains(processName)
            || windowClass.Contains("UnrealWindow", StringComparison.OrdinalIgnoreCase)
            || windowClass.Contains("UnityWndClass", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsStandardEdit(string windowClass)
    {
        return windowClass.Equals("Edit", StringComparison.OrdinalIgnoreCase)
            || windowClass.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
            || windowClass.StartsWith("RICHEDIT", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class WindowTargetInspector
{
    public static WindowTargetInfo? InspectFocusedWindow()
    {
        nint foreground = NativeMethods.GetForegroundWindow();
        if (foreground == 0)
        {
            return null;
        }

        uint foregroundThread = NativeMethods.GetWindowThreadProcessId(foreground, out uint foregroundProcessId);
        NativeMethods.GuiThreadInfo gui = new()
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.GuiThreadInfo>(),
        };
        nint focused = NativeMethods.GetGUIThreadInfo(foregroundThread, ref gui) && gui.FocusWindow != 0
            ? gui.FocusWindow
            : foreground;

        _ = NativeMethods.GetWindowThreadProcessId(focused, out uint focusedProcessId);
        uint processId = focusedProcessId == 0 ? foregroundProcessId : focusedProcessId;
        string processName = GetProcessName(processId);
        string windowClass = GetWindowClass(focused);
        nint style = NativeMethods.GetWindowLongPtr(focused, NativeMethods.GwlStyle);
        bool isPassword = WindowTargetClassifier.IsStandardEdit(windowClass)
            && ((long)style & NativeMethods.EsPassword) != 0;

        nint rootWindow = NativeMethods.GetAncestor(focused, NativeMethods.GaRoot);
        if (rootWindow == 0)
        {
            rootWindow = foreground;
        }

        return new WindowTargetInfo(
            rootWindow,
            focused,
            checked((int)processId),
            processName,
            windowClass,
            isPassword,
            !IsDefaultInputDesktop(),
            WindowTargetClassifier.IsCredentialUi(processName, windowClass),
            IsProcessElevated(processId),
            WindowTargetClassifier.IsTerminal(processName),
            WindowTargetClassifier.IsGameOrAntiCheat(processName, windowClass),
            WindowTargetClassifier.IsStandardEdit(windowClass));
    }

    public static nint GetTopLevelWindow(nint window)
    {
        if (window == 0)
        {
            return 0;
        }

        nint root = NativeMethods.GetAncestor(window, NativeMethods.GaRoot);
        return root == 0 ? window : root;
    }

    public static unsafe bool IsDefaultInputDesktop()
    {
        nint desktop = NativeMethods.OpenInputDesktop(0, false, NativeMethods.DesktopReadObjects);
        if (desktop == 0)
        {
            return false;
        }

        try
        {
            Span<char> name = stackalloc char[256];
            fixed (char* namePointer = name)
            {
                bool succeeded = NativeMethods.GetUserObjectInformation(
                    desktop,
                    NativeMethods.UoiName,
                    namePointer,
                    checked((uint)(name.Length * sizeof(char))),
                    out _);
                int terminator = name.IndexOf('\0');
                ReadOnlySpan<char> actualName = terminator >= 0 ? name[..terminator] : name;
                return succeeded && actualName.Equals("Default", StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            NativeMethods.CloseDesktop(desktop);
        }
    }

    public static bool IsProcessElevated(uint processId)
    {
        using Microsoft.Win32.SafeHandles.SafeFileHandle process = NativeMethods.OpenProcess(
            NativeMethods.ProcessQueryLimitedInformation,
            false,
            processId);
        if (process.IsInvalid)
        {
            // An inaccessible target is treated as elevated so no context is captured.
            return true;
        }

        if (!NativeMethods.OpenProcessToken(process, NativeMethods.TokenQuery, out Microsoft.Win32.SafeHandles.SafeFileHandle token))
        {
            return true;
        }

        using (token)
        {
            bool succeeded = NativeMethods.GetTokenInformation(
                token,
                NativeMethods.TokenElevation,
                out NativeMethods.TokenElevationInfo elevation,
                (uint)Marshal.SizeOf<NativeMethods.TokenElevationInfo>(),
                out _);
            return !succeeded || elevation.TokenIsElevated != 0;
        }
    }

    public static unsafe string GetWindowClass(nint window)
    {
        Span<char> className = stackalloc char[256];
        fixed (char* classNamePointer = className)
        {
            int length = NativeMethods.GetClassName(window, classNamePointer, className.Length);
            return length > 0 ? className[..length].ToString() : string.Empty;
        }
    }

    public static string GetProcessName(uint processId)
    {
        try
        {
            using Process process = Process.GetProcessById(checked((int)processId));
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
        catch (InvalidOperationException)
        {
            return string.Empty;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return string.Empty;
        }
    }
}
