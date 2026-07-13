using System.ComponentModel;
using System.Runtime.InteropServices;

namespace InputCompleter.WindowsInterop;

public class UnicodeInputSender
{
    public virtual void Send(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return;
        }

        NativeMethods.Input[] inputs = new NativeMethods.Input[text.Length * 2];
        int index = 0;
        foreach (char codeUnit in text)
        {
            inputs[index++] = CreateKeyboardInput(codeUnit, keyUp: false);
            inputs[index++] = CreateKeyboardInput(codeUnit, keyUp: true);
        }

        uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.Input>());
        if (sent != inputs.Length)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                $"SendInput inserted {sent} of {inputs.Length} Unicode keyboard events.");
        }
    }

    private static NativeMethods.Input CreateKeyboardInput(char codeUnit, bool keyUp)
    {
        return new NativeMethods.Input
        {
            Type = NativeMethods.InputKeyboard,
            Data = new NativeMethods.InputUnion
            {
                Keyboard = new NativeMethods.KeyboardInput
                {
                    ScanCode = codeUnit,
                    Flags = NativeMethods.KeyeventfUnicode | (keyUp ? NativeMethods.KeyeventfKeyup : 0),
                    ExtraInfo = GlobalInputHook.InjectionMarker,
                },
            },
        };
    }
}
