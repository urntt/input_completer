using System.ComponentModel;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace InputCompleter.WindowsInterop;

public sealed class GlobalInputHook : IAsyncDisposable
{
    public const int MaximumBufferedAcceptEvents = 64;
    public static readonly TimeSpan AcceptBarrierFailsafeTimeout = TimeSpan.FromMilliseconds(750);
    public static readonly nuint InjectionMarker = IntPtr.Size == 8
        ? unchecked((nuint)0x49434D504C455445UL)
        : 0x49434D50U;

    private readonly Channel<GlobalInputEvent> _events = InputEventChannel.Create();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly NativeMethods.HookProc _keyboardCallback;
    private readonly NativeMethods.HookProc _mouseCallback;
    private readonly NativeMethods.WinEventProc _winEventCallback;
    private readonly ConcurrentQueue<AcceptBarrierResolution> _barrierResolutions = new();
    private readonly Timer _acceptBarrierTimer;
    private Thread? _thread;
    private TabClaim? _claim;
    private nint _keyboardHook;
    private nint _mouseHook;
    private nint _foregroundHook;
    private nint _focusHook;
    private nint _desktopHook;
    private uint _threadId;
    private int _lifecycleState;
    private int _suppressedVirtualKey;
    private long _suppressKeyUpUntilTickCount64;
    private AcceptBarrierState? _acceptBarrier;
    private long _nextAcceptBarrierId;
    private long _activeAcceptBarrierId;

    public GlobalInputHook()
    {
        _keyboardCallback = KeyboardCallback;
        _mouseCallback = MouseCallback;
        _winEventCallback = WinEventCallback;
        _acceptBarrierTimer = new Timer(AcceptBarrierTimerElapsed);
    }

    public ChannelReader<GlobalInputEvent> Events => _events.Reader;

    public async IAsyncEnumerable<GlobalInputEvent> ReadEventsAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (GlobalInputEvent inputEvent in _events.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return inputEvent;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        int previous = Interlocked.CompareExchange(ref _lifecycleState, 1, 0);
        ObjectDisposedException.ThrowIf(previous == 2, this);
        if (previous == 0)
        {
            _thread = new Thread(MessageLoop)
            {
                IsBackground = true,
                Name = "InputCompleter global input hook",
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        return _started.Task.WaitAsync(cancellationToken);
    }

    public void ArmTabClaim(TabClaim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        if (string.IsNullOrEmpty(claim.Text))
        {
            throw new ArgumentException("A Tab claim must contain insertion text.", nameof(claim));
        }

        Interlocked.Exchange(ref _claim, claim);
    }

    public void InvalidateClaim()
    {
        Interlocked.Exchange(ref _claim, null);
    }

    public bool CompleteAcceptBarrier(long barrierId, bool insertionSucceeded)
    {
        if (barrierId <= 0 || Volatile.Read(ref _activeAcceptBarrierId) != barrierId)
        {
            return false;
        }

        _barrierResolutions.Enqueue(new AcceptBarrierResolution(barrierId, insertionSucceeded, false));
        uint threadId = Volatile.Read(ref _threadId);
        return threadId != 0
            && NativeMethods.PostThreadMessage(threadId, NativeMethods.WmCompleteAcceptBarrier, 0, 0);
    }

    public async ValueTask DisposeAsync()
    {
        int previous = Interlocked.Exchange(ref _lifecycleState, 2);
        InvalidateClaim();

        if (previous == 1)
        {
            try
            {
                await _started.Task.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Startup failures are already observable through StartAsync.
            }

            uint threadId = Volatile.Read(ref _threadId);
            if (threadId != 0)
            {
                NativeMethods.PostThreadMessage(threadId, NativeMethods.WmQuit, 0, 0);
            }
        }

        Thread? thread = _thread;
        if (thread is not null)
        {
            await Task.Run(thread.Join).ConfigureAwait(false);
        }

        _events.Writer.TryComplete();
        await _acceptBarrierTimer.DisposeAsync().ConfigureAwait(false);
    }

    private void MessageLoop()
    {
        try
        {
            _ = NativeMethods.PeekMessage(out _, 0, 0, 0, NativeMethods.PmNoRemove);
            Volatile.Write(ref _threadId, NativeMethods.GetCurrentThreadId());
            _keyboardHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WhKeyboardLl,
                _keyboardCallback,
                0,
                0);
            ThrowIfHookFailed(_keyboardHook, "keyboard");
            _mouseHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WhMouseLl,
                _mouseCallback,
                0,
                0);
            ThrowIfHookFailed(_mouseHook, "mouse");
            _foregroundHook = NativeMethods.SetWinEventHook(
                NativeMethods.EventSystemForeground,
                NativeMethods.EventSystemForeground,
                0,
                _winEventCallback,
                0,
                0,
                NativeMethods.WineventOutOfContext | NativeMethods.WineventSkipOwnProcess);
            ThrowIfHookFailed(_foregroundHook, "foreground");
            _focusHook = NativeMethods.SetWinEventHook(
                NativeMethods.EventObjectFocus,
                NativeMethods.EventObjectFocus,
                0,
                _winEventCallback,
                0,
                0,
                NativeMethods.WineventOutOfContext | NativeMethods.WineventSkipOwnProcess);
            ThrowIfHookFailed(_focusHook, "focus");
            _desktopHook = NativeMethods.SetWinEventHook(
                NativeMethods.EventSystemDesktopSwitch,
                NativeMethods.EventSystemDesktopSwitch,
                0,
                _winEventCallback,
                0,
                0,
                NativeMethods.WineventOutOfContext | NativeMethods.WineventSkipOwnProcess);
            ThrowIfHookFailed(_desktopHook, "desktop-switch");

            _started.TrySetResult();
            while (true)
            {
                int result = NativeMethods.GetMessage(out NativeMethods.Msg message, 0, 0, 0);
                if (result == 0)
                {
                    break;
                }

                if (result < 0)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "The input-hook message loop failed.");
                }

                if (message.Message == NativeMethods.WmCompleteAcceptBarrier)
                {
                    ProcessAcceptBarrierResolutions();
                    continue;
                }

                NativeMethods.TranslateMessage(in message);
                NativeMethods.DispatchMessage(in message);
            }
        }
        catch (Exception exception)
        {
            _started.TrySetException(exception);
            _events.Writer.TryComplete(exception);
        }
        finally
        {
            ResolveAcceptBarrier(insertionSucceeded: false, notifyAborted: false);
            UninstallHooks();
            Volatile.Write(ref _threadId, 0);
        }
    }

    private nint KeyboardCallback(int code, nuint wParam, nint lParam)
    {
        if (code < 0)
        {
            return NativeMethods.CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        NativeMethods.KeyboardLowLevelHook data = Marshal.PtrToStructure<NativeMethods.KeyboardLowLevelHook>(lParam);
        bool isKeyDown = wParam is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown;
        bool isKeyUp = wParam is NativeMethods.WmKeyUp or NativeMethods.WmSysKeyUp;
        if (!isKeyDown && !isKeyUp)
        {
            return NativeMethods.CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        bool isSelfInjected = data.ExtraInfo == InjectionMarker;
        bool isInjected = (data.Flags & NativeMethods.LlkhfInjected) != 0;
        if (isSelfInjected)
        {
            return NativeMethods.CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }

        if (_acceptBarrier is not null)
        {
            BufferedPhysicalInput buffered = CreateBufferedKeyboardInput(
                data,
                isKeyDown,
                modifiers: ReadModifiers(),
                foregroundWindow: NativeMethods.GetForegroundWindow(),
                belongsToAcceptedTabGesture: _acceptBarrier.IsAcceptedTabGesture((int)data.VirtualKey, isKeyUp));
            if (_acceptBarrier.TryAdd(buffered))
            {
                return 1;
            }

            ResolveAcceptBarrier(insertionSucceeded: false, notifyAborted: true);
        }

        int suppressedKey = Volatile.Read(ref _suppressedVirtualKey);
        if (suppressedKey == (int)data.VirtualKey)
        {
            if (Environment.TickCount64 <= Volatile.Read(ref _suppressKeyUpUntilTickCount64))
            {
                if (isKeyUp)
                {
                    Interlocked.CompareExchange(ref _suppressedVirtualKey, 0, suppressedKey);
                }

                return 1;
            }

            Interlocked.CompareExchange(ref _suppressedVirtualKey, 0, suppressedKey);
        }

        InputModifiers modifiers = ReadModifiers();
        nint foreground = NativeMethods.GetForegroundWindow();

        if (isKeyDown)
        {
            TabClaim? claim = Volatile.Read(ref _claim);
            HookDisposition disposition = KeyboardHookPolicy.EvaluateKeyDown(
                (int)data.VirtualKey,
                modifiers,
                isSelfInjected,
                foreground,
                claim,
                Environment.TickCount64);

            if (disposition == HookDisposition.IgnoreSelfInjected)
            {
                return NativeMethods.CallNextHookEx(_keyboardHook, code, wParam, lParam);
            }

            if (disposition is HookDisposition.SwallowAcceptedTab or HookDisposition.SwallowDismissedEscape)
            {
                if (claim is not null && ReferenceEquals(Interlocked.CompareExchange(ref _claim, null, claim), claim))
                {
                    _events.Writer.TryWrite(new GlobalInputEvent(
                        disposition == HookDisposition.SwallowAcceptedTab
                            ? GlobalInputEventKind.CandidateAccepted
                            : GlobalInputEventKind.CandidateDismissed,
                        (int)data.VirtualKey,
                        modifiers,
                        data.Time,
                        foreground,
                        claim.Revision,
                        claim.Target,
                        claim.Text,
                        disposition == HookDisposition.SwallowAcceptedTab
                            ? BeginAcceptBarrier(data, foreground, modifiers, claim)
                            : 0,
                        isInjected));
                    if (disposition == HookDisposition.SwallowDismissedEscape)
                    {
                        SuppressGestureUntilKeyUp((int)data.VirtualKey);
                    }

                    return 1;
                }
            }
            else
            {
                InvalidateClaim();
            }
        }

        _events.Writer.TryWrite(new GlobalInputEvent(
            isKeyDown ? GlobalInputEventKind.KeyDown : GlobalInputEventKind.KeyUp,
            (int)data.VirtualKey,
            modifiers,
            data.Time,
            foreground,
            0,
            null,
            null,
            0,
            isInjected));
        return NativeMethods.CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }

    private nint MouseCallback(int code, nuint wParam, nint lParam)
    {
        if (code >= 0)
        {
            NativeMethods.MouseLowLevelHook data = Marshal.PtrToStructure<NativeMethods.MouseLowLevelHook>(lParam);
            if (data.ExtraInfo == InjectionMarker)
            {
                return NativeMethods.CallNextHookEx(_mouseHook, code, wParam, lParam);
            }

            if (_acceptBarrier is not null && TryCreateBufferedMouseInput((uint)wParam, data, out BufferedPhysicalInput buffered))
            {
                if (_acceptBarrier.TryAdd(buffered))
                {
                    return 1;
                }

                ResolveAcceptBarrier(insertionSucceeded: false, notifyAborted: true);
            }

            if (!MouseHookPolicy.ShouldInvalidate((uint)wParam))
            {
                return NativeMethods.CallNextHookEx(_mouseHook, code, wParam, lParam);
            }

            InvalidateClaim();
            _events.Writer.TryWrite(new GlobalInputEvent(
                GlobalInputEventKind.Mouse,
                0,
                ReadModifiers(),
                data.Time,
                NativeMethods.GetForegroundWindow(),
                0,
                null,
                null,
                0,
                (data.Flags & NativeMethods.LlmhfInjected) != 0));
        }

        return NativeMethods.CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    private void WinEventCallback(
        nint hook,
        uint eventType,
        nint window,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime)
    {
        InvalidateClaim();
        _events.Writer.TryWrite(new GlobalInputEvent(
            GlobalInputEventKind.FocusChanged,
            0,
            InputModifiers.None,
            eventTime,
            window,
            0,
            null,
            null,
            0,
            false));
    }

    private static InputModifiers ReadModifiers()
    {
        const int vkShift = 0x10;
        const int vkControl = 0x11;
        const int vkMenu = 0x12;
        const int vkLeftWindows = 0x5B;
        const int vkRightWindows = 0x5C;

        InputModifiers modifiers = InputModifiers.None;
        if (IsDown(vkShift))
        {
            modifiers |= InputModifiers.Shift;
        }

        if (IsDown(vkControl))
        {
            modifiers |= InputModifiers.Control;
        }

        if (IsDown(vkMenu))
        {
            modifiers |= InputModifiers.Alt;
        }

        if (IsDown(vkLeftWindows) || IsDown(vkRightWindows))
        {
            modifiers |= InputModifiers.Windows;
        }

        return modifiers;

        static bool IsDown(int key) => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0;
    }

    private long BeginAcceptBarrier(
        NativeMethods.KeyboardLowLevelHook tabKeyDown,
        nint foregroundWindow,
        InputModifiers modifiers,
        TabClaim claim)
    {
        long id = Interlocked.Increment(ref _nextAcceptBarrierId);
        _acceptBarrier = new AcceptBarrierState(
            id,
            CreateBufferedKeyboardInput(
                tabKeyDown,
                isKeyDown: true,
                modifiers,
                foregroundWindow,
                belongsToAcceptedTabGesture: true),
            claim);
        Volatile.Write(ref _activeAcceptBarrierId, id);
        _acceptBarrierTimer.Change(AcceptBarrierFailsafeTimeout, Timeout.InfiniteTimeSpan);
        return id;
    }

    private void AcceptBarrierTimerElapsed(object? state)
    {
        long id = Volatile.Read(ref _activeAcceptBarrierId);
        if (id == 0)
        {
            return;
        }

        _barrierResolutions.Enqueue(new AcceptBarrierResolution(id, false, true));
        uint threadId = Volatile.Read(ref _threadId);
        if (threadId != 0)
        {
            NativeMethods.PostThreadMessage(threadId, NativeMethods.WmCompleteAcceptBarrier, 0, 0);
        }
    }

    private void ProcessAcceptBarrierResolutions()
    {
        while (_barrierResolutions.TryDequeue(out AcceptBarrierResolution resolution))
        {
            if (_acceptBarrier?.Id == resolution.BarrierId)
            {
                ResolveAcceptBarrier(resolution.InsertionSucceeded, resolution.NotifyAborted);
            }
        }
    }

    private void ResolveAcceptBarrier(bool insertionSucceeded, bool notifyAborted)
    {
        AcceptBarrierState? barrier = _acceptBarrier;
        if (barrier is null)
        {
            return;
        }

        _acceptBarrier = null;
        Volatile.Write(ref _activeAcceptBarrierId, 0);
        _acceptBarrierTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        if (notifyAborted)
        {
            _events.Writer.TryWrite(new GlobalInputEvent(
                GlobalInputEventKind.AcceptBarrierAborted,
                0,
                InputModifiers.None,
                Environment.TickCount64,
                barrier.Claim.Target.WindowHandle,
                barrier.Claim.Revision,
                barrier.Claim.Target,
                barrier.Claim.Text,
                barrier.Id,
                false));
        }

        ReadOnlySpan<BufferedPhysicalInput> replay = barrier.GetReplayInputs(insertionSucceeded);
        if (replay.Length != 0)
        {
            NativeMethods.Input[] nativeInputs = new NativeMethods.Input[replay.Length];
            for (int index = 0; index < replay.Length; index++)
            {
                nativeInputs[index] = replay[index].NativeInput;
            }

            uint sent = NativeMethods.SendInput(
                (uint)nativeInputs.Length,
                nativeInputs,
                Marshal.SizeOf<NativeMethods.Input>());
            int delivered = checked((int)Math.Min(sent, (uint)replay.Length));
            for (int index = 0; index < delivered; index++)
            {
                if (replay[index].Notification is { } notification)
                {
                    _events.Writer.TryWrite(notification);
                }
            }
        }

        if (insertionSucceeded && !barrier.AcceptedTabWasReleased)
        {
            SuppressGestureUntilKeyUp(KeyboardHookPolicy.VirtualKeyTab);
        }
    }

    private void SuppressGestureUntilKeyUp(int virtualKey)
    {
        Volatile.Write(ref _suppressedVirtualKey, virtualKey);
        Volatile.Write(ref _suppressKeyUpUntilTickCount64, Environment.TickCount64 + 2_000);
    }

    private static BufferedPhysicalInput CreateBufferedKeyboardInput(
        NativeMethods.KeyboardLowLevelHook data,
        bool isKeyDown,
        InputModifiers modifiers,
        nint foregroundWindow,
        bool belongsToAcceptedTabGesture)
    {
        uint replayFlags = 0;
        ushort virtualKey = checked((ushort)data.VirtualKey);
        ushort scanCode = checked((ushort)data.ScanCode);
        if (scanCode != 0)
        {
            replayFlags |= NativeMethods.KeyeventfScancode;
            virtualKey = 0;
        }

        if ((data.Flags & 0x01) != 0)
        {
            replayFlags |= NativeMethods.KeyeventfExtendedkey;
        }

        if (!isKeyDown)
        {
            replayFlags |= NativeMethods.KeyeventfKeyup;
        }

        NativeMethods.Input nativeInput = new()
        {
            Type = NativeMethods.InputKeyboard,
            Data = new NativeMethods.InputUnion
            {
                Keyboard = new NativeMethods.KeyboardInput
                {
                    VirtualKey = virtualKey,
                    ScanCode = scanCode,
                    Flags = replayFlags,
                    ExtraInfo = InjectionMarker,
                },
            },
        };
        GlobalInputEvent notification = new(
            isKeyDown ? GlobalInputEventKind.KeyDown : GlobalInputEventKind.KeyUp,
            checked((int)data.VirtualKey),
            modifiers,
            data.Time,
            foregroundWindow,
            0,
            null,
            null,
            0,
            true);
        return new BufferedPhysicalInput(nativeInput, notification, belongsToAcceptedTabGesture);
    }

    private static bool TryCreateBufferedMouseInput(
        uint message,
        NativeMethods.MouseLowLevelHook data,
        out BufferedPhysicalInput buffered)
    {
        uint replayFlags = message switch
        {
            MouseHookPolicy.LeftButtonDown => NativeMethods.MouseeventfLeftdown,
            MouseHookPolicy.LeftButtonUp => NativeMethods.MouseeventfLeftup,
            MouseHookPolicy.RightButtonDown => NativeMethods.MouseeventfRightdown,
            MouseHookPolicy.RightButtonUp => NativeMethods.MouseeventfRightup,
            MouseHookPolicy.MiddleButtonDown => NativeMethods.MouseeventfMiddledown,
            MouseHookPolicy.MiddleButtonUp => NativeMethods.MouseeventfMiddleup,
            MouseHookPolicy.ExtraButtonDown => NativeMethods.MouseeventfXdown,
            MouseHookPolicy.ExtraButtonUp => NativeMethods.MouseeventfXup,
            MouseHookPolicy.MouseWheel => NativeMethods.MouseeventfWheel,
            MouseHookPolicy.MouseHorizontalWheel => NativeMethods.MouseeventfHwheel,
            _ => 0,
        };
        if (replayFlags == 0)
        {
            buffered = default;
            return false;
        }

        NativeMethods.Input nativeInput = new()
        {
            Type = NativeMethods.InputMouse,
            Data = new NativeMethods.InputUnion
            {
                Mouse = new NativeMethods.MouseInput
                {
                    MouseData = data.MouseData,
                    Flags = replayFlags,
                    ExtraInfo = InjectionMarker,
                },
            },
        };
        GlobalInputEvent? notification = MouseHookPolicy.ShouldInvalidate(message)
            ? new GlobalInputEvent(
                GlobalInputEventKind.Mouse,
                0,
                InputModifiers.None,
                data.Time,
                NativeMethods.GetForegroundWindow(),
                0,
                null,
                null,
                0,
                true)
            : null;
        buffered = new BufferedPhysicalInput(nativeInput, notification, false);
        return true;
    }

    private readonly record struct AcceptBarrierResolution(
        long BarrierId,
        bool InsertionSucceeded,
        bool NotifyAborted);

    private readonly record struct BufferedPhysicalInput(
        NativeMethods.Input NativeInput,
        GlobalInputEvent? Notification,
        bool BelongsToAcceptedTabGesture);

    private sealed class AcceptBarrierState(
        long id,
        BufferedPhysicalInput originalTabKeyDown,
        TabClaim claim)
    {
        private readonly BufferedPhysicalInput[] _buffer = new BufferedPhysicalInput[MaximumBufferedAcceptEvents];
        private int _count;
        private bool _waitingForAcceptedTabKeyUp = true;

        internal long Id { get; } = id;

        internal TabClaim Claim { get; } = claim;

        internal bool AcceptedTabWasReleased => !_waitingForAcceptedTabKeyUp;

        internal bool IsAcceptedTabGesture(int virtualKey, bool isKeyUp)
        {
            if (!_waitingForAcceptedTabKeyUp || virtualKey != KeyboardHookPolicy.VirtualKeyTab)
            {
                return false;
            }

            if (isKeyUp)
            {
                _waitingForAcceptedTabKeyUp = false;
            }

            return true;
        }

        internal bool TryAdd(BufferedPhysicalInput input)
        {
            if (_count == _buffer.Length)
            {
                return false;
            }

            _buffer[_count++] = input;
            return true;
        }

        internal ReadOnlySpan<BufferedPhysicalInput> GetReplayInputs(bool insertionSucceeded)
        {
            if (!insertionSucceeded)
            {
                BufferedPhysicalInput[] failedReplay = new BufferedPhysicalInput[_count + 1];
                failedReplay[0] = originalTabKeyDown;
                _buffer.AsSpan(0, _count).CopyTo(failedReplay.AsSpan(1));
                return failedReplay;
            }

            BufferedPhysicalInput[] successfulReplay = new BufferedPhysicalInput[_count];
            int replayCount = 0;
            for (int index = 0; index < _count; index++)
            {
                if (!_buffer[index].BelongsToAcceptedTabGesture)
                {
                    successfulReplay[replayCount++] = _buffer[index];
                }
            }

            return successfulReplay.AsSpan(0, replayCount);
        }
    }

    private static void ThrowIfHookFailed(nint hook, string hookName)
    {
        if (hook == 0)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                $"Failed to install the {hookName} input-completion hook.");
        }
    }

    private void UninstallHooks()
    {
        if (_keyboardHook != 0)
        {
            NativeMethods.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = 0;
        }

        if (_mouseHook != 0)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }

        if (_foregroundHook != 0)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = 0;
        }

        if (_focusHook != 0)
        {
            NativeMethods.UnhookWinEvent(_focusHook);
            _focusHook = 0;
        }

        if (_desktopHook != 0)
        {
            NativeMethods.UnhookWinEvent(_desktopHook);
            _desktopHook = 0;
        }
    }
}
