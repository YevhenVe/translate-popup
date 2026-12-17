using System;
using System.Diagnostics;
using static TranslatePopup.Native;

namespace TranslatePopup;

/// <summary>
/// Global keyboard hook: spots Ctrl+C pressed twice in a row, and Esc while the popup is open.
/// The callback runs on the UI thread and must return fast (Windows drops slow hooks), so it only
/// raises events; the handlers post their real work to the dispatcher.
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    private const int VK_C = 0x43, VK_ESCAPE = 0x1B, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const int VK_RETURN = 0x0D, VK_TAB = 0x09;
    private const int VK_SHIFT = 0x10,VK_LSHIFT = 0xA0, VK_RCONTROL = 0xA3, VK_RMENU = 0xA5;

    /// <summary>Longest gap between the two copies, in ms. DeepL uses about the same.</summary>
    public int DoubleCopyWindow { get; set; } = 500;

    public event Action? DoubleCopy;

    /// <summary>Asked on Esc; return true to swallow the key (the popup closed).</summary>
    public Func<bool>? Escape;

    /// <summary>Asked on a plain Enter (no modifiers); return true to swallow it (the result is being pasted).</summary>
    public Func<bool>? Enter;

    /// <summary>Asked on a plain Tab; return true to swallow it (the popup switched tabs).</summary>
    public Func<bool>? Tab;

    /// <summary>Any other key typed (not C, Esc, Enter, Tab or a modifier).</summary>
    public Action? OtherKey;
    private bool _enterSwallowed, _tabSwallowed;

    private readonly HookProc _proc; // kept alive: the hook holds only a native pointer to it
    private readonly IntPtr _hook;
    private long _lastCopy;
    private bool _cDown;

    public KeyboardHook()
    {
        _proc = Callback;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            throw new InvalidOperationException("Could not install the keyboard hook.");
    }

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var msg = (int)wParam;
            var vk = (int)System.Runtime.InteropServices.Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam).vkCode;
            var down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            var up = msg is WM_KEYUP or WM_SYSKEYUP;

            if (vk == VK_C && down)
            {
                if (!_cDown) // ignore auto-repeat while C is held
                {
                    _cDown = true;
                    OnC();
                }
            }
            else if (vk == VK_C && up)
            {
                _cDown = false;
            }
            else if (down && vk == VK_ESCAPE)
            {
                _lastCopy = 0;
                if (Escape?.Invoke() == true)
                    return new IntPtr(1);
            }
            else if (vk == VK_RETURN && (down || up))
            {
                _lastCopy = 0;
                if (down && !IsDown(VK_CONTROL) && !IsDown(VK_MENU) && !IsDown(VK_SHIFT) && !IsDown(VK_LWIN) && !IsDown(VK_RWIN)
                    && Enter?.Invoke() == true)
                {
                    _enterSwallowed = true;
                    return new IntPtr(1);
                }
                if (up && _enterSwallowed)
                {
                    _enterSwallowed = false; // its key-up too, so the app sees no half of it
                    return new IntPtr(1);
                }
            }
            else if (vk == VK_TAB && (down || up))
            {
                _lastCopy = 0;
                if (down && !IsDown(VK_CONTROL) && !IsDown(VK_MENU) && !IsDown(VK_SHIFT) && !IsDown(VK_LWIN) && !IsDown(VK_RWIN)
                    && Tab?.Invoke() == true)
                {
                    _tabSwallowed = true;
                    return new IntPtr(1);
                }
                if (up && _tabSwallowed)
                {
                    _tabSwallowed = false;
                    return new IntPtr(1);
                }
                if (down)
                    OtherKey?.Invoke(); // a Tab the popup didn't take moves on in the app: the selection may be gone
            }
            else if (down && !IsModifier(vk))
            {
                OtherKey?.Invoke();
                _lastCopy = 0; // something else was typed in between: not a double copy
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private void OnC()
    {
        // Plain Ctrl+C (Shift allowed for terminals). Alt is excluded: Ctrl+Alt is AltGr on many layouts.
        if (!IsDown(VK_CONTROL) || IsDown(VK_MENU) || IsDown(VK_LWIN) || IsDown(VK_RWIN))
        {
            _lastCopy = 0;
            return;
        }
        var now = Stopwatch.GetTimestamp();
        if (_lastCopy != 0 && Stopwatch.GetElapsedTime(_lastCopy, now).TotalMilliseconds <= DoubleCopyWindow)
        {
            _lastCopy = 0;
            DoubleCopy?.Invoke();
        }
        else
        {
            _lastCopy = now;
        }
    }

    private static bool IsModifier(int vk) =>
        vk is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LWIN or VK_RWIN || vk is >= VK_LSHIFT and <= VK_RMENU;

    public void Dispose() => UnhookWindowsHookEx(_hook);
}

/// <summary>Global mouse hook, installed only while the popup is open, to close it on a click elsewhere.</summary>
internal sealed class MouseDownHook : IDisposable
{
    private readonly HookProc _proc;
    private readonly IntPtr _hook;
    private readonly Action<POINT> _onDown;

    public MouseDownHook(Action<POINT> onDown)
    {
        _onDown = onDown;
        _proc = Callback;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
    }

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (int)wParam is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN)
            _onDown(System.Runtime.InteropServices.Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam).pt);
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
            UnhookWindowsHookEx(_hook);
    }
}
