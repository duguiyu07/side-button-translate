using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Media.Imaging;
using SideButtonTranslate.Models;

namespace SideButtonTranslate.Native;

internal sealed class SelectionCaptureService
{
    private readonly System.Windows.Threading.Dispatcher _uiDispatcher;

    public SelectionCaptureService(System.Windows.Threading.Dispatcher uiDispatcher)
    {
        _uiDispatcher = uiDispatcher;
    }

    public async Task<CapturedSelection> CaptureAsync(
        int triggerPhysX,
        int triggerPhysY,
        CancellationToken ct,
        bool releaseModifiersForClipboard = false)
    {
        var cursorPoint = new Point(triggerPhysX, triggerPhysY);

        // Tier 1: Fast UI Automation (zero clipboard touch, also provides exact bounding rect)
        var uiaResult = await TryCaptureViaUiaAsync(ct).ConfigureAwait(false);
        if (uiaResult.HasText)
        {
            return new CapturedSelection(uiaResult.Text, uiaResult.Bounds, cursorPoint, true);
        }

        // Tier 2: Non-destructive Ctrl+C fallback with sequence-number polling
        Rect? caretRect = TryGetForegroundCaretRect();
        string? clipText = await TryCaptureViaClipboardAsync(releaseModifiersForClipboard, ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(clipText))
        {
            return new CapturedSelection(clipText.Trim(), uiaResult.Bounds ?? caretRect, cursorPoint, true);
        }

        return new CapturedSelection(string.Empty, uiaResult.Bounds ?? caretRect, cursorPoint, false);
    }

    private static async Task<(bool HasText, string Text, Rect? Bounds)> TryCaptureViaUiaAsync(CancellationToken ct)
    {
        var task = Task.Run(() =>
        {
            try
            {
                var focused = AutomationElement.FocusedElement;
                if (focused is null)
                    return (false, string.Empty, (Rect?)null);

                if (focused.TryGetCurrentPattern(TextPattern.Pattern, out object? patternObj) &&
                    patternObj is TextPattern textPattern)
                {
                    TextPatternRange[]? ranges = textPattern.GetSelection();
                    if (ranges is null || ranges.Length == 0)
                        return (false, string.Empty, (Rect?)null);

                    var sb = new System.Text.StringBuilder();
                    Rect? unionRect = null;

                    foreach (var range in ranges)
                    {
                        string part = range.GetText(-1);
                        if (!string.IsNullOrWhiteSpace(part))
                            sb.Append(part);

                        try
                        {
                            Rect[] rects = range.GetBoundingRectangles();
                            if (rects is not null)
                            {
                                foreach (var r in rects)
                                {
                                    if (r.IsEmpty || r.Width <= 0 || r.Height <= 0)
                                        continue;
                                    unionRect = unionRect.HasValue ? Rect.Union(unionRect.Value, r) : r;
                                }
                            }
                        }
                        catch
                        {
                            // Some providers throw on GetBoundingRectangles; text is still valid.
                        }
                    }

                    string text = sb.ToString().Trim();
                    return (!string.IsNullOrWhiteSpace(text), text, unionRect);
                }
            }
            catch
            {
                // Ignore UIA COM exceptions across protected or non-UIA windows.
            }

            return (false, string.Empty, (Rect?)null);
        }, ct);

        var completed = await Task.WhenAny(task, Task.Delay(45, ct)).ConfigureAwait(false);
        if (completed == task && task.IsCompletedSuccessfully)
            return task.Result;

        return (false, string.Empty, null);
    }

    private async Task<string?> TryCaptureViaClipboardAsync(bool releaseModifiers, CancellationToken ct)
    {
        ClipboardSnapshot? snapshot = await _uiDispatcher.InvokeAsync(CaptureClipboardSnapshot).Task.ConfigureAwait(false);

        if (releaseModifiers)
        {
            await WaitAndReleaseBlockingModifiersAsync(ct).ConfigureAwait(false);
        }

        uint seqBefore = Win32Methods.GetClipboardSequenceNumber();

        SendCtrlC();

        uint seqAfter = seqBefore;
        for (int elapsed = 0; elapsed < 180; elapsed += 5)
        {
            await Task.Delay(5, ct).ConfigureAwait(false);
            seqAfter = Win32Methods.GetClipboardSequenceNumber();
            if (seqAfter != seqBefore)
                break;
        }

        if (seqAfter == seqBefore)
            return null;

        // Tiny settle delay so target app finishes writing text format
        await Task.Delay(8, ct).ConfigureAwait(false);
        string? captured = await _uiDispatcher.InvokeAsync(ReadClipboardUnicodeText).Task.ConfigureAwait(false);

        if (snapshot is not null)
        {
            uint capturedSeq = Win32Methods.GetClipboardSequenceNumber();
            _ = RestoreClipboardLaterAsync(snapshot, capturedSeq);
        }

        return captured;
    }

    private async Task RestoreClipboardLaterAsync(ClipboardSnapshot snapshot, uint expectedSeq)
    {
        try
        {
            await Task.Delay(160).ConfigureAwait(false);
            if (Win32Methods.GetClipboardSequenceNumber() != expectedSeq)
                return; // User or app already modified clipboard (e.g. Copy button)

            await _uiDispatcher.InvokeAsync(() => RestoreClipboardSnapshot(snapshot)).Task.ConfigureAwait(false);
        }
        catch
        {
            // Ignore clipboard contention on restore.
        }
    }

    private static async Task WaitAndReleaseBlockingModifiersAsync(CancellationToken ct)
    {
        for (int elapsed = 0; elapsed < 140; elapsed += 10)
        {
            if (!IsBlockingModifierDown())
                return;
            await Task.Delay(10, ct).ConfigureAwait(false);
        }

        if (!IsBlockingModifierDown())
            return;

        var inputs = new List<Win32Methods.INPUT>(6);
        TryAddModifierKeyUp(inputs, Win32Methods.VK_LMENU);
        TryAddModifierKeyUp(inputs, Win32Methods.VK_RMENU);
        TryAddModifierKeyUp(inputs, Win32Methods.VK_LSHIFT);
        TryAddModifierKeyUp(inputs, Win32Methods.VK_RSHIFT);
        TryAddModifierKeyUp(inputs, Win32Methods.VK_LWIN);
        TryAddModifierKeyUp(inputs, Win32Methods.VK_RWIN);

        if (inputs.Count > 0)
        {
            var arr = inputs.ToArray();
            Win32Methods.SendInput((uint)arr.Length, arr, Marshal.SizeOf<Win32Methods.INPUT>());
        }
    }

    private static bool IsBlockingModifierDown() =>
        (Win32Methods.GetAsyncKeyState(Win32Methods.VK_MENU) & 0x8000) != 0 ||
        (Win32Methods.GetAsyncKeyState(Win32Methods.VK_SHIFT) & 0x8000) != 0 ||
        (Win32Methods.GetAsyncKeyState(Win32Methods.VK_LWIN) & 0x8000) != 0 ||
        (Win32Methods.GetAsyncKeyState(Win32Methods.VK_RWIN) & 0x8000) != 0;

    private static void TryAddModifierKeyUp(List<Win32Methods.INPUT> inputs, ushort vk)
    {
        if ((Win32Methods.GetAsyncKeyState(vk) & 0x8000) != 0)
            inputs.Add(MakeKeyInput(vk, true));
    }

    private static void SendCtrlC()
    {
        var inputs = new Win32Methods.INPUT[4];

        inputs[0] = MakeKeyInput(Win32Methods.VK_CONTROL, false);
        inputs[1] = MakeKeyInput(Win32Methods.VK_C, false);
        inputs[2] = MakeKeyInput(Win32Methods.VK_C, true);
        inputs[3] = MakeKeyInput(Win32Methods.VK_CONTROL, true);

        Win32Methods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Methods.INPUT>());
    }

    private static Win32Methods.INPUT MakeKeyInput(ushort vk, bool keyUp) => new()
    {
        type = Win32Methods.INPUT_KEYBOARD,
        U = new Win32Methods.InputUnion
        {
            ki = new Win32Methods.KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? Win32Methods.KEYEVENTF_KEYUP : 0,
                dwExtraInfo = Win32Methods.InjectedEventTag
            }
        }
    };

    private static string? ReadClipboardUnicodeText()
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                    return Clipboard.GetText(TextDataFormat.UnicodeText);
                if (Clipboard.ContainsText())
                    return Clipboard.GetText();
                return null;
            }
            catch
            {
                Thread.Sleep(8);
            }
        }
        return null;
    }

    private static ClipboardSnapshot? CaptureClipboardSnapshot()
    {
        for (int i = 0; i < 4; i++)
        {
            try
            {
                var snap = new ClipboardSnapshot();
                if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                    snap.UnicodeText = Clipboard.GetText(TextDataFormat.UnicodeText);
                if (Clipboard.ContainsText(TextDataFormat.Html))
                    snap.HtmlText = Clipboard.GetText(TextDataFormat.Html);
                if (Clipboard.ContainsText(TextDataFormat.Rtf))
                    snap.RtfText = Clipboard.GetText(TextDataFormat.Rtf);
                if (Clipboard.ContainsFileDropList())
                    snap.FileDropList = Clipboard.GetFileDropList();
                if (Clipboard.ContainsImage())
                    snap.Image = Clipboard.GetImage();
                return snap;
            }
            catch
            {
                Thread.Sleep(8);
            }
        }
        return null;
    }

    private static void RestoreClipboardSnapshot(ClipboardSnapshot snap)
    {
        for (int i = 0; i < 4; i++)
        {
            try
            {
                var data = new DataObject();
                bool hasAny = false;

                if (!string.IsNullOrEmpty(snap.UnicodeText))
                {
                    data.SetText(snap.UnicodeText, TextDataFormat.UnicodeText);
                    hasAny = true;
                }
                if (!string.IsNullOrEmpty(snap.HtmlText))
                {
                    data.SetText(snap.HtmlText, TextDataFormat.Html);
                    hasAny = true;
                }
                if (!string.IsNullOrEmpty(snap.RtfText))
                {
                    data.SetText(snap.RtfText, TextDataFormat.Rtf);
                    hasAny = true;
                }
                if (snap.FileDropList is not null && snap.FileDropList.Count > 0)
                {
                    data.SetFileDropList(snap.FileDropList);
                    hasAny = true;
                }
                if (snap.Image is not null)
                {
                    data.SetImage(snap.Image);
                    hasAny = true;
                }

                if (hasAny)
                    Clipboard.SetDataObject(data, true);
                else
                    Clipboard.Clear();

                return;
            }
            catch
            {
                Thread.Sleep(8);
            }
        }
    }

    private static Rect? TryGetForegroundCaretRect()
    {
        try
        {
            IntPtr fg = Win32Methods.GetForegroundWindow();
            if (fg == IntPtr.Zero)
                return null;

            uint threadId = Win32Methods.GetWindowThreadProcessId(fg, out _);
            var info = new Win32Methods.GUITHREADINFO { cbSize = Marshal.SizeOf<Win32Methods.GUITHREADINFO>() };
            if (!Win32Methods.GetGUIThreadInfo(threadId, ref info))
                return null;

            if (info.hwndCaret == IntPtr.Zero)
                return null;

            int width = Math.Max(2, info.rcCaret.Right - info.rcCaret.Left);
            int height = Math.Max(12, info.rcCaret.Bottom - info.rcCaret.Top);
            var pt = new Win32Methods.POINT { X = info.rcCaret.Left, Y = info.rcCaret.Top };
            if (!Win32Methods.ClientToScreen(info.hwndCaret, ref pt))
                return null;

            return new Rect(pt.X, pt.Y, width, height);
        }
        catch
        {
            return null;
        }
    }

    private sealed class ClipboardSnapshot
    {
        public string? UnicodeText { get; set; }
        public string? HtmlText { get; set; }
        public string? RtfText { get; set; }
        public System.Collections.Specialized.StringCollection? FileDropList { get; set; }
        public BitmapSource? Image { get; set; }
    }
}
