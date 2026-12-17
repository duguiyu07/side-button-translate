using System.Diagnostics;
using System.Runtime.InteropServices;
using SideButtonTranslate.Models;

namespace SideButtonTranslate.Native;

internal sealed class GlobalMouseHook : IDisposable
{
    private readonly Win32Methods.HookProc _mouseProc;
    private readonly Win32Methods.HookProc _keyboardProc;
    private IntPtr _mouseHookId = IntPtr.Zero;
    private IntPtr _keyboardHookId = IntPtr.Zero;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private readonly ManualResetEventSlim _readyEvent = new(false);
    private bool _suppressNextUp;
    private volatile bool _isEnabled = true;
    private volatile bool _isPopupVisible;
    private volatile int _triggerButton = (int)MouseSideButton.Back;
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

    public event Action<int, int>? SideButtonClicked;
    public event Action<int, int>? AnyMouseButtonDown;
    public event Action? EscapePressed;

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

            // Fast-path: ignore WM_MOUSEMOVE / WM_MOUSEWHEEL / unrelated events with zero marshaling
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
                        if (_isEnabled && xButton == _triggerButton)
                        {
                            _suppressNextUp = true;
                            return (IntPtr)1;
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
                        if (_suppressNextUp && xButton == _triggerButton)
                        {
                            _suppressNextUp = false;
                            int x = info.pt.X;
                            int y = info.pt.Y;
                            ThreadPool.QueueUserWorkItem(_ => SideButtonClicked?.Invoke(x, y));
                            return (IntPtr)1;
                        }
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

        return Win32Methods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _isPopupVisible)
        {
            int msg = wParam.ToInt32();
            if (msg == Win32Methods.WM_KEYDOWN || msg == Win32Methods.WM_SYSKEYDOWN)
            {
                var info = Marshal.PtrToStructure<Win32Methods.KBDLLHOOKSTRUCT>(lParam);
                if (info.vkCode == Win32Methods.VK_ESCAPE)
                {
                    ThreadPool.QueueUserWorkItem(_ => EscapePressed?.Invoke());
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
