using System.Diagnostics;
using System.Runtime.InteropServices;
using SideButtonTranslate.Models;

namespace SideButtonTranslate.Native;

internal enum GestureMoveKind
{
    None,
    DragStarted,
    DragMoved
}

internal readonly record struct GestureMoveResult(
    GestureMoveKind Kind,
    int StartX,
    int StartY,
    int CurrentX,
    int CurrentY);

internal enum GestureUpKind
{
    None,
    Clicked,
    DragCompleted,
    Cancelled
}

internal readonly record struct GestureUpResult(
    GestureUpKind Kind,
    int StartX,
    int StartY,
    int EndX,
    int EndY);

internal sealed class SideButtonGestureTracker
{
    public const int DefaultDragThresholdPx = 36;

    private volatile bool _isDown;
    private volatile bool _isDragging;
    private bool _isCancelled;
    private int _downX;
    private int _downY;

    public bool IsDown => _isDown;
    public bool IsDragging => _isDragging;

    public void OnDown(int x, int y)
    {
        _downX = x;
        _downY = y;
        _isDragging = false;
        _isCancelled = false;
        _isDown = true;
    }

    public GestureMoveResult OnMove(int x, int y, bool dragOcrEnabled, int dragThresholdPx = DefaultDragThresholdPx)
    {
        if (!_isDown || _isCancelled || !dragOcrEnabled)
            return default;

        if (_isDragging)
            return new GestureMoveResult(GestureMoveKind.DragMoved, _downX, _downY, x, y);

        int dx = x - _downX;
        int dy = y - _downY;
        long threshold = Math.Max(1, dragThresholdPx);
        if ((long)dx * dx + (long)dy * dy >= threshold * threshold)
        {
            _isDragging = true;
            return new GestureMoveResult(GestureMoveKind.DragStarted, _downX, _downY, x, y);
        }

        return default;
    }

    public bool OnCancel()
    {
        if (!_isDragging)
            return false;

        _isDragging = false;
        _isCancelled = true;
        return true;
    }

    public GestureUpResult OnUp(int x, int y)
    {
        if (!_isDown)
            return default;

        int sx = _downX;
        int sy = _downY;
        bool wasDragging = _isDragging;
        bool wasCancelled = _isCancelled;

        _isDown = false;
        _isDragging = false;
        _isCancelled = false;

        if (wasCancelled)
            return new GestureUpResult(GestureUpKind.Cancelled, sx, sy, x, y);

        if (wasDragging)
            return new GestureUpResult(GestureUpKind.DragCompleted, sx, sy, x, y);

        return new GestureUpResult(GestureUpKind.Clicked, sx, sy, x, y);
    }
}

internal sealed class GlobalMouseHook : IDisposable
{
    private readonly Win32Methods.HookProc _mouseProc;
    private readonly Win32Methods.HookProc _keyboardProc;
    private readonly SideButtonGestureTracker _gesture = new();
    private IntPtr _mouseHookId = IntPtr.Zero;
    private IntPtr _keyboardHookId = IntPtr.Zero;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private readonly ManualResetEventSlim _readyEvent = new(false);

    private volatile bool _isEnabled = true;
    private volatile bool _isPopupVisible;
    private volatile bool _enableDragOcr;
    private volatile int _dragOcrSensitivity = (int)DragOcrSensitivity.Medium;
    private volatile int _dragThresholdPx = DragOcrSensitivity.Medium.ToDragThresholdPx();
    private volatile bool _enableHotkey;
    private volatile bool _isSuspendedForRecording;
    private volatile int _triggerButton = (int)MouseSideButton.Back;
    private uint _hotkeyModifiers;
    private uint _hotkeyKey;
    private bool _hotkeyHeld;

    private int _latestDragX;
    private int _latestDragY;
    private int _dragMoveQueued;
    private bool _disposed;

    public MouseSideButton TriggerButton
    {
        get => (MouseSideButton)_triggerButton;
        set => _triggerButton = (int)value;
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => _isEnabled = value;
    }

    public bool IsPopupVisible
    {
        get => _isPopupVisible;
        set => _isPopupVisible = value;
    }

    public bool EnableDragOcr
    {
        get => _enableDragOcr;
        set => _enableDragOcr = value;
    }

    public DragOcrSensitivity DragOcrSensitivity
    {
        get => (DragOcrSensitivity)_dragOcrSensitivity;
        set
        {
            var normalized = Enum.IsDefined(value) ? value : DragOcrSensitivity.Medium;
            _dragOcrSensitivity = (int)normalized;
            _dragThresholdPx = normalized.ToDragThresholdPx();
        }
    }

    public bool EnableHotkey
    {
        get => _enableHotkey;
        set => _enableHotkey = value;
    }

    public uint HotkeyModifiers
    {
        get => Volatile.Read(ref _hotkeyModifiers);
        set => Volatile.Write(ref _hotkeyModifiers, value);
    }

    public uint HotkeyKey
    {
        get => Volatile.Read(ref _hotkeyKey);
        set => Volatile.Write(ref _hotkeyKey, value);
    }

    public bool IsSuspendedForRecording
    {
        get => _isSuspendedForRecording;
        set => _isSuspendedForRecording = value;
    }

    public Func<bool>? ShouldBypassForeground { get; set; }

    public event Action<int, int>? SideButtonClicked;
    public event Action<int, int, int, int>? SideButtonDragStarted;
    public event Action<int, int>? SideButtonDragMoved;
    public event Action<int, int, int, int>? SideButtonDragCompleted;
    public event Action? SideButtonDragCancelled;
    public event Action<int, int>? AnyMouseButtonDown;
    public event Action? EscapePressed;
    public event Action? HotkeyTriggered;

    public GlobalMouseHook()
    {
        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;
    }

    public void Install()
    {
        if (_hookThread is not null)
            return;

        _hookThread = new Thread(HookThreadMain)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "SideButtonHookThread"
        };
        _hookThread.Start();
        _readyEvent.Wait(TimeSpan.FromSeconds(2));
    }

    private void HookThreadMain()
    {
        _hookThreadId = Win32Methods.GetCurrentThreadId();

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr hMod = Win32Methods.GetModuleHandle(curModule?.ModuleName);

        _mouseHookId = Win32Methods.SetWindowsHookEx(Win32Methods.WH_MOUSE_LL, _mouseProc, hMod, 0);
        _keyboardHookId = Win32Methods.SetWindowsHookEx(Win32Methods.WH_KEYBOARD_LL, _keyboardProc, hMod, 0);

        _readyEvent.Set();

        while (Win32Methods.GetMessage(out Win32Methods.MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            Win32Methods.TranslateMessage(ref msg);
            Win32Methods.DispatchMessage(ref msg);
        }

        if (_mouseHookId != IntPtr.Zero)
        {
            Win32Methods.UnhookWindowsHookEx(_mouseHookId);
            _mouseHookId = IntPtr.Zero;
        }

        if (_keyboardHookId != IntPtr.Zero)
        {
            Win32Methods.UnhookWindowsHookEx(_keyboardHookId);
            _keyboardHookId = IntPtr.Zero;
        }
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();

            // Zero-marshaling fast path for mouse movement when not holding the side button
            if (msg == Win32Methods.WM_MOUSEMOVE)
            {
                if (_gesture.IsDown && _enableDragOcr)
                {
                    var moveInfo = Marshal.PtrToStructure<Win32Methods.MSLLHOOKSTRUCT>(lParam);
                    if (moveInfo.dwExtraInfo != Win32Methods.InjectedEventTag)
                    {
                        var moveResult = _gesture.OnMove(moveInfo.pt.X, moveInfo.pt.Y, dragOcrEnabled: true, _dragThresholdPx);
                        if (moveResult.Kind == GestureMoveKind.DragStarted)
                        {
                            Interlocked.Exchange(ref _dragMoveQueued, 0);
                            ThreadPool.QueueUserWorkItem(_ =>
                                SideButtonDragStarted?.Invoke(
                                    moveResult.StartX,
                                    moveResult.StartY,
                                    moveResult.CurrentX,
                                    moveResult.CurrentY));
                        }
                        else if (moveResult.Kind == GestureMoveKind.DragMoved)
                        {
                            Volatile.Write(ref _latestDragX, moveResult.CurrentX);
                            Volatile.Write(ref _latestDragY, moveResult.CurrentY);
                            if (Interlocked.Exchange(ref _dragMoveQueued, 1) == 0)
                            {
                                ThreadPool.QueueUserWorkItem(_ =>
                                {
                                    Interlocked.Exchange(ref _dragMoveQueued, 0);
                                    if (_gesture.IsDragging)
                                    {
                                        SideButtonDragMoved?.Invoke(
                                            Volatile.Read(ref _latestDragX),
                                            Volatile.Read(ref _latestDragY));
                                    }
                                });
                            }
                        }
                    }
                }

                return Win32Methods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
            }

            if (msg is Win32Methods.WM_XBUTTONDOWN
                or Win32Methods.WM_XBUTTONUP
                or Win32Methods.WM_LBUTTONDOWN
                or Win32Methods.WM_RBUTTONDOWN
                or Win32Methods.WM_MBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<Win32Methods.MSLLHOOKSTRUCT>(lParam);

                if (info.dwExtraInfo != Win32Methods.InjectedEventTag)
                {
                    if (msg == Win32Methods.WM_XBUTTONDOWN)
                    {
                        int xButton = (int)((info.mouseData >> 16) & 0xFFFF);
                        if (_isEnabled && !_isSuspendedForRecording && xButton == _triggerButton)
                        {
                            bool bypass = false;
                            try
                            {
                                bypass = ShouldBypassForeground?.Invoke() ?? false;
                            }
                            catch
                            {
                                bypass = false;
                            }

                            if (!bypass)
                            {
                                _gesture.OnDown(info.pt.X, info.pt.Y);
                                return (IntPtr)1;
                            }
                        }

                        if (_isPopupVisible)
                        {
                            int x = info.pt.X;
                            int y = info.pt.Y;
                            ThreadPool.QueueUserWorkItem(_ => AnyMouseButtonDown?.Invoke(x, y));
                        }
                    }
                    else if (msg == Win32Methods.WM_XBUTTONUP)
                    {
                        int xButton = (int)((info.mouseData >> 16) & 0xFFFF);
                        if (_gesture.IsDown && xButton == _triggerButton)
                        {
                            var upResult = _gesture.OnUp(info.pt.X, info.pt.Y);
                            if (upResult.Kind == GestureUpKind.Clicked)
                            {
                                ThreadPool.QueueUserWorkItem(_ => SideButtonClicked?.Invoke(upResult.EndX, upResult.EndY));
                            }
                            else if (upResult.Kind == GestureUpKind.DragCompleted)
                            {
                                ThreadPool.QueueUserWorkItem(_ =>
                                    SideButtonDragCompleted?.Invoke(
                                        upResult.StartX,
                                        upResult.StartY,
                                        upResult.EndX,
                                        upResult.EndY));
                            }
                            return (IntPtr)1;
                        }
                    }
                    else if (msg == Win32Methods.WM_RBUTTONDOWN)
                    {
                        if (_gesture.IsDragging && _gesture.OnCancel())
                        {
                            ThreadPool.QueueUserWorkItem(_ => SideButtonDragCancelled?.Invoke());
                            return (IntPtr)1;
                        }

                        if (_isPopupVisible)
                        {
                            int x = info.pt.X;
                            int y = info.pt.Y;
                            ThreadPool.QueueUserWorkItem(_ => AnyMouseButtonDown?.Invoke(x, y));
                        }
                    }
                    else
                    {
                        if (_gesture.IsDragging && _gesture.OnCancel())
                        {
                            ThreadPool.QueueUserWorkItem(_ => SideButtonDragCancelled?.Invoke());
                        }
                        else if (_isPopupVisible)
                        {
                            int x = info.pt.X;
                            int y = info.pt.Y;
                            ThreadPool.QueueUserWorkItem(_ => AnyMouseButtonDown?.Invoke(x, y));
                        }
                    }
                }
            }
        }

        return Win32Methods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            bool isKeyDown = msg == Win32Methods.WM_KEYDOWN || msg == Win32Methods.WM_SYSKEYDOWN;
            bool isKeyUp = msg == Win32Methods.WM_KEYUP || msg == Win32Methods.WM_SYSKEYUP;

            if (isKeyDown && (_isPopupVisible || _gesture.IsDragging || (_isEnabled && _enableHotkey && !_isSuspendedForRecording)))
            {
                var info = Marshal.PtrToStructure<Win32Methods.KBDLLHOOKSTRUCT>(lParam);
                if (info.dwExtraInfo != Win32Methods.InjectedEventTag)
                {
                    if (info.vkCode == Win32Methods.VK_ESCAPE)
                    {
                        if (_gesture.IsDragging && _gesture.OnCancel())
                        {
                            ThreadPool.QueueUserWorkItem(_ => SideButtonDragCancelled?.Invoke());
                            return (IntPtr)1;
                        }

                        if (_isPopupVisible)
                        {
                            ThreadPool.QueueUserWorkItem(_ => EscapePressed?.Invoke());
                        }
                    }
                    else if (_isEnabled && _enableHotkey && !_isSuspendedForRecording && !_gesture.IsDown)
                    {
                        uint targetKey = Volatile.Read(ref _hotkeyKey);
                        uint targetMods = Volatile.Read(ref _hotkeyModifiers);
                        if (targetKey != 0 &&
                            info.vkCode == targetKey &&
                            Win32Methods.GetCurrentHotkeyModifiers() == targetMods)
                        {
                            if (!_hotkeyHeld)
                            {
                                bool bypass = false;
                                try
                                {
                                    bypass = ShouldBypassForeground?.Invoke() ?? false;
                                }
                                catch
                                {
                                    bypass = false;
                                }

                                if (!bypass)
                                {
                                    _hotkeyHeld = true;
                                    ThreadPool.QueueUserWorkItem(_ => HotkeyTriggered?.Invoke());
                                    return (IntPtr)1;
                                }
                            }
                            else
                            {
                                return (IntPtr)1;
                            }
                        }
                    }
                }
            }
            else if (isKeyUp && _hotkeyHeld)
            {
                var info = Marshal.PtrToStructure<Win32Methods.KBDLLHOOKSTRUCT>(lParam);
                if (info.vkCode == Volatile.Read(ref _hotkeyKey))
                {
                    _hotkeyHeld = false;
                }
            }
        }

        return Win32Methods.CallNextHookEx(_keyboardHookId, nCode, wParam, lParam);
    }

    public static void ReplaySideButtonClick(MouseSideButton button)
    {
        uint xButton = (uint)button;
        var inputs = new Win32Methods.INPUT[2];

        inputs[0] = new Win32Methods.INPUT
        {
            type = Win32Methods.INPUT_MOUSE,
            U = new Win32Methods.InputUnion
            {
                mi = new Win32Methods.MOUSEINPUT
                {
                    mouseData = xButton,
                    dwFlags = Win32Methods.MOUSEEVENTF_XDOWN,
                    dwExtraInfo = Win32Methods.InjectedEventTag
                }
            }
        };

        inputs[1] = new Win32Methods.INPUT
        {
            type = Win32Methods.INPUT_MOUSE,
            U = new Win32Methods.InputUnion
            {
                mi = new Win32Methods.MOUSEINPUT
                {
                    mouseData = xButton,
                    dwFlags = Win32Methods.MOUSEEVENTF_XUP,
                    dwExtraInfo = Win32Methods.InjectedEventTag
                }
            }
        };

        Win32Methods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Methods.INPUT>());
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_hookThreadId != 0)
        {
            Win32Methods.PostThreadMessage(_hookThreadId, Win32Methods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }

        _hookThread?.Join(TimeSpan.FromMilliseconds(500));
        _readyEvent.Dispose();
    }
}
