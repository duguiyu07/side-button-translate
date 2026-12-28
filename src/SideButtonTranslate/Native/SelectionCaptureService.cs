using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Media.Imaging;
using SideButtonTranslate.Models;

namespace SideButtonTranslate.Native;

internal sealed class SelectionCaptureService : IDisposable
{
    private const int UiaTimeoutMs = 45;
    private const long SlowHwndCooldownMs = 30_000;
    private const int MaxSlowHwndEntries = 32;

    private readonly System.Windows.Threading.Dispatcher _uiDispatcher;

    private readonly object _uiaLock = new();
    private readonly AutoResetEvent _uiaSignal = new(false);
    private readonly Dictionary<IntPtr, long> _slowUiaHwnds = new();
    private readonly Thread _uiaWorkerThread;
    private TaskCompletionSource<(bool HasText, string Text, Rect? Bounds)>? _pendingUiaTcs;
    private int _uiaBusy;
    private volatile bool _disposed;

    private readonly object _clipboardRestoreLock = new();
    private ClipboardSnapshot? _pendingRestoreSnapshot;
    private CancellationTokenSource? _pendingRestoreCts;

    public SelectionCaptureService(System.Windows.Threading.Dispatcher uiDispatcher)
    {
        _uiDispatcher = uiDispatcher;
        _uiaWorkerThread = new Thread(UiaWorkerLoop)
        {
            IsBackground = true,
            Name = "UiaCaptureWorker"
        };
        _uiaWorkerThread.SetApartmentState(ApartmentState.MTA);
        _uiaWorkerThread.Start();
    }

    public async Task<CapturedSelection> CaptureAsync(
        int triggerPhysX,
        int triggerPhysY,
        CancellationToken ct,
        bool releaseModifiersForClipboard = false)
    {
        var cursorPoint = new Point(triggerPhysX, triggerPhysY);
        IntPtr fgHwnd = Win32Methods.GetForegroundWindow();

        // Tier 1: Single-flight UI Automation on a dedicated worker thread (zero ThreadPool starvation)
        var uiaResult = await TryCaptureViaUiaAsync(fgHwnd, ct).ConfigureAwait(false);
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

    private async Task<(bool HasText, string Text, Rect? Bounds)> TryCaptureViaUiaAsync(IntPtr fgHwnd, CancellationToken ct)
    {
        if (_disposed)
            return (false, string.Empty, null);

        if (fgHwnd != IntPtr.Zero)
        {
            lock (_uiaLock)
            {
                if (_slowUiaHwnds.TryGetValue(fgHwnd, out long cooldownUntil))
                {
                    if (Environment.TickCount64 < cooldownUntil)
                        return (false, string.Empty, null);
                    _slowUiaHwnds.Remove(fgHwnd);
                }
            }
        }

        // Single-flight guard: if a previous COM call is still hung, skip UIA immediately
        if (Interlocked.CompareExchange(ref _uiaBusy, 1, 0) != 0)
            return (false, string.Empty, null);

        var tcs = new TaskCompletionSource<(bool HasText, string Text, Rect? Bounds)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_uiaLock)
        {
            if (_disposed)
            {
                Volatile.Write(ref _uiaBusy, 0);
                return (false, string.Empty, null);
            }
            _pendingUiaTcs = tcs;
        }

        try
        {
            _uiaSignal.Set();
        }
        catch (ObjectDisposedException)
        {
            Volatile.Write(ref _uiaBusy, 0);
            return (false, string.Empty, null);
        }

        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delayTask = Task.Delay(UiaTimeoutMs, delayCts.Token);
        var completed = await Task.WhenAny(tcs.Task, delayTask).ConfigureAwait(false);

        if (completed == tcs.Task && tcs.Task.IsCompletedSuccessfully)
        {
            delayCts.Cancel();
            return tcs.Task.Result;
        }

        ct.ThrowIfCancellationRequested();

        // Timed out — put this HWND on cooldown so we don't repeatedly hammer a slow UIA provider
        if (fgHwnd != IntPtr.Zero)
        {
            lock (_uiaLock)
            {
                if (_slowUiaHwnds.Count >= MaxSlowHwndEntries)
                    _slowUiaHwnds.Clear();
                _slowUiaHwnds[fgHwnd] = Environment.TickCount64 + SlowHwndCooldownMs;
            }
        }

        return (false, string.Empty, null);
    }

    private void UiaWorkerLoop()
    {
        while (!_disposed)
        {
            try
            {
                _uiaSignal.WaitOne();
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (_disposed)
                break;

            TaskCompletionSource<(bool HasText, string Text, Rect? Bounds)>? tcs;
            lock (_uiaLock)
            {
                tcs = _pendingUiaTcs;
                _pendingUiaTcs = null;
            }

            if (tcs is null)
                continue;

            try
            {
                var result = QueryFocusedSelectionViaUia();
                tcs.TrySetResult(result);
            }
            catch
            {
                tcs.TrySetResult((false, string.Empty, null));
            }
            finally
            {
                Volatile.Write(ref _uiaBusy, 0);
            }
        }
    }

    private static (bool HasText, string Text, Rect? Bounds) QueryFocusedSelectionViaUia()
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is null)
                return (false, string.Empty, null);

            if (focused.TryGetCurrentPattern(TextPattern.Pattern, out object? patternObj) &&
                patternObj is TextPattern textPattern)
            {
                TextPatternRange[]? ranges = textPattern.GetSelection();
                if (ranges is null || ranges.Length == 0)
                    return (false, string.Empty, null);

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

        return (false, string.Empty, null);
    }

    private async Task<string?> TryCaptureViaClipboardAsync(bool releaseModifiers, CancellationToken ct)
    {
        ClipboardSnapshot? snapshot = StealPendingRestoreSnapshot();
        if (snapshot is null)
        {
            snapshot = await CaptureClipboardSnapshotAsync(ct).ConfigureAwait(false);
        }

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
        {
            // No new text copied; release any stolen snapshot if nothing changed
            if (snapshot is not null)
            {
                ScheduleClipboardRestore(snapshot, seqAfter);
            }
            return null;
        }

        // Tiny settle delay so target app finishes writing text format
        await Task.Delay(8, ct).ConfigureAwait(false);
        string? captured = await ReadClipboardUnicodeTextAsync(ct).ConfigureAwait(false);

        if (snapshot is not null)
        {
            uint capturedSeq = Win32Methods.GetClipboardSequenceNumber();
            ScheduleClipboardRestore(snapshot, capturedSeq);
        }

        return captured;
    }

    private ClipboardSnapshot? StealPendingRestoreSnapshot()
    {
        ClipboardSnapshot? stolen;
        CancellationTokenSource? oldCts;

        lock (_clipboardRestoreLock)
        {
            stolen = _pendingRestoreSnapshot;
            oldCts = _pendingRestoreCts;
            _pendingRestoreSnapshot = null;
            _pendingRestoreCts = null;
        }

        if (oldCts is not null)
        {
            try { oldCts.Cancel(); } catch { }
            oldCts.Dispose();
        }

        return stolen;
    }

    private void ScheduleClipboardRestore(ClipboardSnapshot snapshot, uint expectedSeq)
    {
        var restoreCts = new CancellationTokenSource();
        CancellationTokenSource? oldCts;

        lock (_clipboardRestoreLock)
        {
            oldCts = _pendingRestoreCts;
            _pendingRestoreSnapshot = snapshot;
            _pendingRestoreCts = restoreCts;
        }

        if (oldCts is not null)
        {
            try { oldCts.Cancel(); } catch { }
            oldCts.Dispose();
        }

        _ = RestoreClipboardLaterAsync(snapshot, expectedSeq, restoreCts);
    }

    private async Task RestoreClipboardLaterAsync(
        ClipboardSnapshot snapshot,
        uint expectedSeq,
        CancellationTokenSource restoreCts)
    {
        try
        {
            await Task.Delay(160, restoreCts.Token).ConfigureAwait(false);

            bool isOwner;
            lock (_clipboardRestoreLock)
            {
                isOwner = ReferenceEquals(_pendingRestoreSnapshot, snapshot);
                if (isOwner)
                {
                    _pendingRestoreSnapshot = null;
                    _pendingRestoreCts = null;
                }
            }

            if (!isOwner)
                return;

            if (Win32Methods.GetClipboardSequenceNumber() != expectedSeq)
                return; // User or app already modified clipboard (e.g. Copy button)

            await RestoreClipboardSnapshotAsync(snapshot, restoreCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a rapid follow-up translation that reused the snapshot.
        }
        catch
        {
            // Ignore clipboard contention on restore.
        }
        finally
        {
            lock (_clipboardRestoreLock)
            {
                if (ReferenceEquals(_pendingRestoreCts, restoreCts))
                {
                    _pendingRestoreSnapshot = null;
                    _pendingRestoreCts = null;
                }
            }
            restoreCts.Dispose();
        }
    }

    private async Task<string?> ReadClipboardUnicodeTextAsync(CancellationToken ct)
    {
        for (int i = 0; i < 5; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (ok, text) = await _uiDispatcher.InvokeAsync(TryReadClipboardUnicodeTextOnce).Task.ConfigureAwait(false);
            if (ok)
                return text;
            await Task.Delay(8, ct).ConfigureAwait(false);
        }
        return null;
    }

    private static (bool Ok, string? Text) TryReadClipboardUnicodeTextOnce()
    {
        try
        {
            if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                return (true, Clipboard.GetText(TextDataFormat.UnicodeText));
            if (Clipboard.ContainsText())
                return (true, Clipboard.GetText());
            return (true, null);
        }
        catch
        {
            return (false, null);
        }
    }

    private async Task<ClipboardSnapshot?> CaptureClipboardSnapshotAsync(CancellationToken ct)
    {
        for (int i = 0; i < 4; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (ok, snap) = await _uiDispatcher.InvokeAsync(TryCaptureClipboardSnapshotOnce).Task.ConfigureAwait(false);
            if (ok)
                return snap;
            await Task.Delay(8, ct).ConfigureAwait(false);
        }
        return null;
    }

    private static (bool Ok, ClipboardSnapshot? Snapshot) TryCaptureClipboardSnapshotOnce()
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
            return (true, snap);
        }
        catch
        {
            return (false, null);
        }
    }

    private async Task RestoreClipboardSnapshotAsync(ClipboardSnapshot snap, CancellationToken ct)
    {
        for (int i = 0; i < 4; i++)
        {
            ct.ThrowIfCancellationRequested();
            bool ok = await _uiDispatcher.InvokeAsync(() => TryRestoreClipboardSnapshotOnce(snap)).Task.ConfigureAwait(false);
            if (ok)
                return;
            await Task.Delay(8, ct).ConfigureAwait(false);
        }
    }

    private static bool TryRestoreClipboardSnapshotOnce(ClipboardSnapshot snap)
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

            return true;
        }
        catch
        {
            return false;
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

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StealPendingRestoreSnapshot();

        lock (_uiaLock)
        {
            _pendingUiaTcs?.TrySetResult((false, string.Empty, null));
            _pendingUiaTcs = null;
        }

        try { _uiaSignal.Set(); } catch { }
        _uiaWorkerThread.Join(TimeSpan.FromMilliseconds(250));
        _uiaSignal.Dispose();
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
