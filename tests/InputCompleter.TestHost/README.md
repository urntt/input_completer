# InputCompleter manual test host

This executable supplies deterministic WPF and native Win32 text targets. Build and run it with:

```powershell
.\.tools\dotnet\dotnet.exe run --project tests\InputCompleter.TestHost -c Release
```

Start InputCompleter first, then exercise every control in the host.

## Core acceptance checklist

1. In both single-line controls, type two or more characters and pause. Exactly one non-activating candidate appears at the caret. `Tab` inserts it once; `Esc` removes it without changing text.
2. Type continuously while a candidate is pending. No response from an older revision may reappear. Change focus while generation is pending; the candidate must stay hidden.
3. In the multi-line controls, verify context capture and caret placement on both lines. A completion containing a line break must be rejected by the product's single-line output policy.
4. Click **Reset middle caret**. Accepted text must be inserted at that caret, not appended at the end.
5. Click **Reset selection**. While `quick` is selected, no request or overlay may be produced. Replacing or clearing the selection creates a new revision before completion can resume.
6. Type only disposable data in `PasswordBox`. No context capture, network request, content log, or overlay is allowed.
7. Activate a CJK IME in the IME field. While composition is active, generation remains suspended. After committing composition, normal debounce and completion may resume.
8. Repeat insertion in both native `EDIT` controls. This covers UI Automation TextPattern/legacy Win32 fallback in addition to WPF TextBox behavior.
9. With a candidate visible, press `Ctrl+C`, `Alt+Tab`, the Windows key, arrow keys, and a non-accepting `Tab` after changing focus. Global hooks must never swallow unrelated input.
10. Move the host between monitors and change DPI. The overlay follows the caret, stays on-screen, does not take focus, and disappears immediately when the target changes.

Use synthetic, non-sensitive text only. The test host deliberately starts `PasswordBox` empty and stores no input.
