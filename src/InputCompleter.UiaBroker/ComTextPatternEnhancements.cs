using System.Runtime.InteropServices;
using InputCompleter.Core;

namespace InputCompleter.UiaBroker;

internal static class ComTextPatternEnhancements
{
    private const int TextPattern2Id = 10024;
    private const int TextEditPatternId = 10032;
    private static readonly Guid AutomationClassId = new("e22ad333-b25f-460c-83d0-0581107395c9");

    internal static bool TryReadFocused(out CaretRectangleV1? caret, out bool isImeComposing)
    {
        caret = null;
        isImeComposing = false;
        Type? automationType = Type.GetTypeFromCLSID(AutomationClassId, throwOnError: false);
        if (automationType is null
            || Activator.CreateInstance(automationType) is not IUIAutomation automation
            || automation.GetFocusedElement(out IUIAutomationElement? element) < 0
            || element is null)
        {
            return false;
        }

        bool found = false;
        if (element.GetCurrentPattern(TextPattern2Id, out object? textPattern2Object) >= 0
            && textPattern2Object is IUIAutomationTextPattern2 textPattern2
            && textPattern2.GetCaretRange(out int isActive, out IUIAutomationTextRange? caretRange) >= 0
            && isActive != 0
            && caretRange is not null)
        {
            caret = GetFirstRectangle(caretRange);
            found = true;
        }

        if (element.GetCurrentPattern(TextEditPatternId, out object? textEditObject) >= 0
            && textEditObject is IUIAutomationTextEditPattern textEdit
            && textEdit.GetActiveComposition(out IUIAutomationTextRange? composition) >= 0
            && composition is not null
            && composition.GetText(1, out string? compositionText) >= 0)
        {
            isImeComposing = !string.IsNullOrEmpty(compositionText);
            found = true;
        }

        return found;
    }

    private static CaretRectangleV1? GetFirstRectangle(IUIAutomationTextRange range)
    {
        if (range.GetBoundingRectangles(out double[]? rectangles) < 0 || rectangles is not { Length: >= 4 })
        {
            return null;
        }

        return new CaretRectangleV1(
            rectangles[0],
            rectangles[1],
            Math.Max(1, rectangles[2]),
            Math.Max(1, rectangles[3]));
    }

    [ComImport]
    [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        [PreserveSig]
        int CompareElements(nint first, nint second, out int areSame);

        [PreserveSig]
        int CompareRuntimeIds(nint first, nint second, out int areSame);

        [PreserveSig]
        int GetRootElement(out nint root);

        [PreserveSig]
        int ElementFromHandle(nint window, out nint element);

        [PreserveSig]
        int ElementFromPoint(long point, out nint element);

        [PreserveSig]
        int GetFocusedElement([MarshalAs(UnmanagedType.Interface)] out IUIAutomationElement? element);
    }

    [ComImport]
    [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        [PreserveSig]
        int SetFocus();

        [PreserveSig]
        int GetRuntimeId(out nint runtimeId);

        [PreserveSig]
        int FindFirst(int scope, nint condition, out nint found);

        [PreserveSig]
        int FindAll(int scope, nint condition, out nint found);

        [PreserveSig]
        int FindFirstBuildCache(int scope, nint condition, nint request, out nint found);

        [PreserveSig]
        int FindAllBuildCache(int scope, nint condition, nint request, out nint found);

        [PreserveSig]
        int BuildUpdatedCache(nint request, out nint updatedElement);

        [PreserveSig]
        int GetCurrentPropertyValue(int propertyId, out nint value);

        [PreserveSig]
        int GetCurrentPropertyValueEx(int propertyId, int ignoreDefault, out nint value);

        [PreserveSig]
        int GetCachedPropertyValue(int propertyId, out nint value);

        [PreserveSig]
        int GetCachedPropertyValueEx(int propertyId, int ignoreDefault, out nint value);

        [PreserveSig]
        int GetCurrentPatternAs(int patternId, in Guid interfaceId, out nint patternObject);

        [PreserveSig]
        int GetCachedPatternAs(int patternId, in Guid interfaceId, out nint patternObject);

        [PreserveSig]
        int GetCurrentPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? patternObject);
    }

    [ComImport]
    [Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextPattern
    {
        [PreserveSig]
        int RangeFromPoint(long point, out nint range);

        [PreserveSig]
        int RangeFromChild(nint child, out nint range);

        [PreserveSig]
        int GetSelection(out nint ranges);

        [PreserveSig]
        int GetVisibleRanges(out nint ranges);

        [PreserveSig]
        int GetDocumentRange(out nint range);

        [PreserveSig]
        int GetSupportedTextSelection(out int supportedSelection);
    }

    [ComImport]
    [Guid("506a921a-fcc9-409f-b23b-37eb74106872")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextPattern2 : IUIAutomationTextPattern
    {
        [PreserveSig]
        int RangeFromAnnotation(nint annotation, out nint range);

        [PreserveSig]
        int GetCaretRange(
            out int isActive,
            [MarshalAs(UnmanagedType.Interface)] out IUIAutomationTextRange? range);
    }

    [ComImport]
    [Guid("17e21576-996c-4870-99d9-bff323380c06")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextEditPattern : IUIAutomationTextPattern
    {
        [PreserveSig]
        int GetActiveComposition([MarshalAs(UnmanagedType.Interface)] out IUIAutomationTextRange? range);

        [PreserveSig]
        int GetConversionTarget([MarshalAs(UnmanagedType.Interface)] out IUIAutomationTextRange? range);
    }

    [ComImport]
    [Guid("a543cc6a-f4ae-494b-8239-c814481187a8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextRange
    {
        [PreserveSig]
        int Clone(out nint clonedRange);

        [PreserveSig]
        int Compare(nint range, out int areSame);

        [PreserveSig]
        int CompareEndpoints(int sourceEndpoint, nint range, int targetEndpoint, out int comparison);

        [PreserveSig]
        int ExpandToEnclosingUnit(int textUnit);

        [PreserveSig]
        int FindAttribute(int attributeId, nint value, int backward, out nint found);

        [PreserveSig]
        int FindText([MarshalAs(UnmanagedType.BStr)] string text, int backward, int ignoreCase, out nint found);

        [PreserveSig]
        int GetAttributeValue(int attributeId, out nint value);

        [PreserveSig]
        int GetBoundingRectangles(
            [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)] out double[]? rectangles);

        [PreserveSig]
        int GetEnclosingElement(out nint element);

        [PreserveSig]
        int GetText(int maximumLength, [MarshalAs(UnmanagedType.BStr)] out string? text);
    }
}
