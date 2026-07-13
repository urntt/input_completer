using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using InputCompleter.Core;
using InputCompleter.WindowsInterop;

namespace InputCompleter.UiaBroker;

internal static class UiaCaptureService
{
    private const int MaximumRequestedContextCharacters = 64 * 1024;
    public static CaptureResponseV1 Handle(CaptureRequestV1 request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ProtocolVersion != LengthPrefixedJsonProtocol.CurrentProtocolVersion
            || string.IsNullOrWhiteSpace(request.RequestId)
            || request.MaxCharactersBeforeCaret is < 0 or > MaximumRequestedContextCharacters
            || request.MaxCharactersAfterCaret is < 0 or > MaximumRequestedContextCharacters)
        {
            return Failure(request, CaptureFailureV1.InvalidRequest, null, "invalid-request");
        }

        if (request.Kind == CaptureRequestKindV1.Ping)
        {
            return new CaptureResponseV1(request.RequestId, CaptureFailureV1.None, null, null);
        }

        FocusedTarget? focused;
        try
        {
            focused = GetFocusedTarget();
        }
        catch (ElementNotAvailableException)
        {
            return Failure(request, CaptureFailureV1.TargetChanged, null, "automation-element-unavailable");
        }
        catch (InvalidOperationException)
        {
            return Failure(request, CaptureFailureV1.CaptureFailed, null, "automation-operation-failed");
        }

        if (focused is null)
        {
            return Failure(request, CaptureFailureV1.NoFocusedTarget, null, "no-focused-target");
        }

        TargetDescriptorV1 target = focused.Descriptor;
        if (request.Kind == CaptureRequestKindV1.InspectFocusedTarget)
        {
            return new CaptureResponseV1(request.RequestId, CaptureFailureV1.None, target, null);
        }

        if (request.Kind != CaptureRequestKindV1.Capture || request.ExpectedTarget is null)
        {
            return Failure(request, CaptureFailureV1.InvalidRequest, target, "invalid-capture-request");
        }

        if (!target.Identity.Matches(request.ExpectedTarget))
        {
            return Failure(request, CaptureFailureV1.TargetChanged, target, "focused-target-changed");
        }

        if (target.IsPassword || target.IsSecureDesktop || target.IsCredentialUi || target.IsElevated)
        {
            return Failure(request, CaptureFailureV1.SensitiveTarget, target, "sensitive-target");
        }

        if (!target.SupportsTextCapture)
        {
            return Failure(request, CaptureFailureV1.UnsupportedTarget, target, "unsupported-target");
        }

        try
        {
            ContextSnapshotV1? snapshot = CaptureWithUia(focused.Element, target, request);
            snapshot ??= CaptureWithWin32(focused.WindowInfo, target, request);
            return snapshot is null
                ? Failure(request, CaptureFailureV1.CaptureFailed, target, "text-capture-failed")
                : new CaptureResponseV1(request.RequestId, CaptureFailureV1.None, target, snapshot);
        }
        catch (ElementNotAvailableException)
        {
            return Failure(request, CaptureFailureV1.TargetChanged, target, "automation-element-unavailable");
        }
        catch (InvalidOperationException)
        {
            return Failure(request, CaptureFailureV1.CaptureFailed, target, "automation-operation-failed");
        }
    }

    private static FocusedTarget? GetFocusedTarget()
    {
        WindowTargetInfo? native = WindowTargetInspector.InspectFocusedWindow();
        AutomationElement? element = null;
        try
        {
            element = AutomationElement.FocusedElement;
        }
        catch (ElementNotAvailableException)
        {
        }

        if (element is null && native is null)
        {
            return null;
        }

        element = FindTextCapableElement(element) ?? element;

        int processId = ReadIntProperty(element, AutomationElement.ProcessIdProperty);
        if (processId == 0 && native is not null)
        {
            processId = native.ProcessId;
        }

        nint focusedNativeWindow = FindNativeWindow(element);
        nint window = native?.WindowHandle
            ?? WindowTargetInspector.GetTopLevelWindow(focusedNativeWindow);
        if (focusedNativeWindow == 0 && native is not null)
        {
            focusedNativeWindow = native.FocusedControlHandle;
        }

        if (window == 0 || processId <= 0)
        {
            return null;
        }

        string processName = native?.ProcessId == processId
            ? native.ProcessName
            : WindowTargetInspector.GetProcessName((uint)processId);
        string windowClass = native?.WindowClass
            ?? WindowTargetInspector.GetWindowClass(focusedNativeWindow);
        string runtimeId = GetRuntimeId(element, focusedNativeWindow == 0 ? window : focusedNativeWindow);
        bool isPassword = ReadBoolProperty(element, AutomationElement.IsPasswordProperty)
            || (native?.IsPassword ?? false);
        bool isSecureDesktop = native?.IsSecureDesktop
            ?? !WindowTargetInspector.IsDefaultInputDesktop();
        bool isCredential = WindowTargetClassifier.IsCredentialUi(processName, windowClass)
            || (native?.IsCredentialUi ?? false);
        bool isElevated = native?.ProcessId == processId
            ? native.IsElevated
            : WindowTargetInspector.IsProcessElevated((uint)processId);
        bool isTerminal = WindowTargetClassifier.IsTerminal(processName);
        bool isGame = WindowTargetClassifier.IsGameOrAntiCheat(processName, windowClass);
        bool supportsUia = HasTextPattern(element) || HasValuePattern(element);
        bool isStandardEdit = WindowTargetClassifier.IsStandardEdit(windowClass)
            || (native?.IsStandardEdit ?? false);

        TargetDescriptorV1 descriptor = new(
            new TargetIdentityV1(window, processId, processName, runtimeId),
            isPassword,
            isSecureDesktop,
            isCredential,
            isElevated,
            isTerminal,
            isGame,
            supportsUia || isStandardEdit);
        WindowTargetInfo normalizedNative = native is { WindowHandle: var nativeWindow } && nativeWindow == window
            ? native
            : new WindowTargetInfo(
                window,
                focusedNativeWindow,
                processId,
                processName,
                windowClass,
                isPassword,
                isSecureDesktop,
                isCredential,
                isElevated,
                isTerminal,
                isGame,
                isStandardEdit);
        return new FocusedTarget(element, normalizedNative, descriptor);
    }

    private static ContextSnapshotV1? CaptureWithUia(
        AutomationElement? element,
        TargetDescriptorV1 target,
        CaptureRequestV1 request)
    {
        if (element is null)
        {
            return null;
        }

        if (!element.TryGetCurrentPattern(TextPattern.Pattern, out object? textPatternObject)
            || textPatternObject is not TextPattern textPattern)
        {
            return CaptureWithValuePattern(element, target, request);
        }

        TextPatternRange[] selection = textPattern.GetSelection();
        TextPatternRange? activeRange = selection.FirstOrDefault();

        if (activeRange is null)
        {
            return null;
        }

        _ = ComTextPatternEnhancements.TryReadFocused(
            out CaretRectangleV1? enhancedCaret,
            out bool isImeComposing);

        TextPatternRange beforeRange = activeRange.Clone();
        beforeRange.MoveEndpointByRange(
            TextPatternRangeEndpoint.End,
            activeRange,
            TextPatternRangeEndpoint.Start);
        beforeRange.MoveEndpointByUnit(
            TextPatternRangeEndpoint.Start,
            TextUnit.Character,
            -request.MaxCharactersBeforeCaret);
        string before = beforeRange.GetText(-1);

        TextPatternRange afterRange = activeRange.Clone();
        afterRange.MoveEndpointByRange(
            TextPatternRangeEndpoint.Start,
            activeRange,
            TextPatternRangeEndpoint.End);
        afterRange.MoveEndpointByUnit(
            TextPatternRangeEndpoint.End,
            TextUnit.Character,
            request.MaxCharactersAfterCaret);
        string after = afterRange.GetText(-1);

        int selectionLimit = Math.Max(
            1,
            Math.Min(MaximumRequestedContextCharacters, request.MaxCharactersBeforeCaret + request.MaxCharactersAfterCaret));
        string selectionText = activeRange.GetText(selectionLimit);
        CaretRectangleV1 caret = enhancedCaret ?? GetCaretRectangle(activeRange);
        return new ContextSnapshotV1(
            request.Revision,
            target,
            before,
            after,
            before.Length,
            selectionText.Length,
            caret,
            isImeComposing,
            DateTimeOffset.UtcNow);
    }

    private static ContextSnapshotV1? CaptureWithWin32(
        WindowTargetInfo native,
        TargetDescriptorV1 target,
        CaptureRequestV1 request)
    {
        if (!Win32EditCapture.TryCapture(
                native,
                request.MaxCharactersBeforeCaret,
                request.MaxCharactersAfterCaret,
                out Win32EditCaptureResult? capture)
            || capture is null)
        {
            return null;
        }

        return new ContextSnapshotV1(
            request.Revision,
            target,
            capture.TextBeforeCaret,
            capture.TextAfterCaret,
            capture.SelectionStart,
            capture.SelectionLength,
            capture.Caret,
            false,
            DateTimeOffset.UtcNow);
    }

    private static CaretRectangleV1 GetCaretRectangle(TextPatternRange range)
    {
        System.Windows.Rect[] rectangles = range.GetBoundingRectangles();
        if (rectangles.Length == 0)
        {
            return CaretRectangleV1.Empty;
        }

        return new CaretRectangleV1(
            rectangles[0].X,
            rectangles[0].Y,
            Math.Max(1, rectangles[0].Width),
            Math.Max(1, rectangles[0].Height));
    }

    private static bool HasTextPattern(AutomationElement? element)
    {
        return element is not null
            && element.TryGetCurrentPattern(TextPattern.Pattern, out _);
    }

    private static bool HasValuePattern(AutomationElement? element) =>
        element is not null && element.TryGetCurrentPattern(ValuePattern.Pattern, out _);

    private static AutomationElement? FindTextCapableElement(AutomationElement? element)
    {
        AutomationElement? current = element;
        for (int depth = 0; current is not null && depth < 12; depth++)
        {
            if (HasTextPattern(current) || HasValuePattern(current))
            {
                return current;
            }

            try
            {
                current = TreeWalker.ControlViewWalker.GetParent(current);
            }
            catch (ElementNotAvailableException)
            {
                return null;
            }
        }

        return null;
    }

    private static ContextSnapshotV1? CaptureWithValuePattern(
        AutomationElement element,
        TargetDescriptorV1 target,
        CaptureRequestV1 request)
    {
        if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out object? valuePatternObject)
            || valuePatternObject is not ValuePattern valuePattern)
        {
            return null;
        }

        string value = valuePattern.Current.Value ?? string.Empty;
        string before = value.Length <= request.MaxCharactersBeforeCaret
            ? value
            : value[^request.MaxCharactersBeforeCaret..];
        System.Windows.Rect bounds = element.Current.BoundingRectangle;
        CaretRectangleV1 caret = bounds.IsEmpty
            ? CaretRectangleV1.Empty
            : new CaretRectangleV1(
                bounds.Right,
                bounds.Top,
                1,
                Math.Max(1, bounds.Height));
        _ = ComTextPatternEnhancements.TryReadFocused(
            out CaretRectangleV1? enhancedCaret,
            out bool isImeComposing);

        return new ContextSnapshotV1(
            request.Revision,
            target,
            before,
            string.Empty,
            before.Length,
            0,
            enhancedCaret ?? caret,
            isImeComposing,
            DateTimeOffset.UtcNow);
    }

    private static nint FindNativeWindow(AutomationElement? element)
    {
        AutomationElement? current = element;
        for (int depth = 0; current is not null && depth < 32; depth++)
        {
            int handle = ReadIntProperty(current, AutomationElement.NativeWindowHandleProperty);
            if (handle != 0)
            {
                return handle;
            }

            current = TreeWalker.ControlViewWalker.GetParent(current);
        }

        return 0;
    }

    private static string GetRuntimeId(AutomationElement? element, nint window)
    {
        if (element is null)
        {
            return $"hwnd:{window}";
        }

        try
        {
            int[] runtimeId = element.GetRuntimeId();
            return runtimeId.Length == 0 ? $"hwnd:{window}" : string.Join('.', runtimeId);
        }
        catch (InvalidOperationException)
        {
            return $"hwnd:{window}";
        }
    }

    private static int ReadIntProperty(AutomationElement? element, AutomationProperty property)
    {
        if (element is null)
        {
            return 0;
        }

        object value = element.GetCurrentPropertyValue(property, true);
        return value is int result ? result : 0;
    }

    private static bool ReadBoolProperty(AutomationElement? element, AutomationProperty property)
    {
        if (element is null)
        {
            return false;
        }

        object value = element.GetCurrentPropertyValue(property, true);
        return value is bool result && result;
    }

    private static CaptureResponseV1 Failure(
        CaptureRequestV1 request,
        CaptureFailureV1 failure,
        TargetDescriptorV1? target,
        string diagnosticCode)
    {
        return new CaptureResponseV1(request.RequestId, failure, target, null, diagnosticCode);
    }

    private sealed record FocusedTarget(
        AutomationElement? Element,
        WindowTargetInfo WindowInfo,
        TargetDescriptorV1 Descriptor);
}
