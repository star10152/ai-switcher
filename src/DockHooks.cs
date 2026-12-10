using System.Runtime.InteropServices;

namespace AISwitcher;

internal sealed class DockHooks : IDisposable
{
    private readonly DockForm _dock;
    private readonly Native.LowLevelHook _wheel;
    private readonly Native.LowLevelHook _keyboard;
    private readonly Native.ForegroundHook _foreground;
    private readonly IntPtr _wheelHandle, _keyboardHandle, _foregroundHandle;
    private readonly SpotlightChord _spotlightChord = new();
    private const ushort MenuMaskKey = 0xE8; // Unassigned virtual key within SendInput's supported range.
    private static readonly Native.Input[] WinMask =
    [
        new() { Type = 1, Keyboard = new() { Key = MenuMaskKey } },
        new() { Type = 1, Keyboard = new() { Key = MenuMaskKey, Flags = 2 } }
    ];
    private static readonly int InputSize = Marshal.SizeOf<Native.Input>();
    private long _lastWheel;

    public DockHooks(DockForm dock, Action<int> wheel, Action<IntPtr> foreground, Func<bool> spotlightEnabled, Action toggleSpotlight)
    {
        _dock = dock;
        _wheel = (code, message, data) =>
        {
            if (code >= 0 && message.ToInt64() == Native.WM_MOUSEWHEEL && _dock.Visible)
            {
                var hit = Marshal.PtrToStructure<Native.MouseHookData>(data);
                if (_dock.Bounds.Contains(hit.Point) && Native.GetAncestor(Native.WindowFromPoint(hit.Point), 2) == _dock.Handle)
                {
                    long now = Environment.TickCount64;
                    int delta = (short)(hit.MouseData >> 16);
                    if (delta != 0 && now - _lastWheel >= 180)
                    {
                        _lastWheel = now;
                        _dock.BeginInvoke(() => wheel(delta > 0 ? -1 : 1));
                    }
                    return new IntPtr(1);
                }
            }
            return Native.CallNextHookEx(_wheelHandle, code, message, data);
        };
        _keyboard = (code, message, data) =>
        {
            if (code == 0)
            {
                var key = Marshal.PtrToStructure<Native.KeyboardHookData>(data);
                var result = _spotlightChord.Update((Keys)key.Key, (key.Flags & 0x80) == 0, spotlightEnabled());
                if (result == SpotlightChord.Result.Open)
                {
                    // Leave the Windows key balanced and mark this as a chord for the shell.
                    Native.SendInput((uint)WinMask.Length, WinMask, InputSize);
                    _dock.BeginInvoke(toggleSpotlight);
                }
                if (result != SpotlightChord.Result.Pass) return (IntPtr)1;
            }
            return Native.CallNextHookEx(_keyboardHandle, code, message, data);
        };
        _foreground = (_, _, window, _, _, _, _) => foreground(window);
        _wheelHandle = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _wheel, Native.GetModuleHandle(null), 0);
        foreach (var key in SpotlightChord.TrackedKeys)
            _spotlightChord.Update(key, (Native.GetAsyncKeyState((int)key) & 0x8000) != 0, false);
        _keyboardHandle = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyboard, Native.GetModuleHandle(null), 0);
        _foregroundHandle = Native.SetWinEventHook(3, 3, IntPtr.Zero, _foreground, 0, 0, 0);
    }

    public bool WheelInstalled => _wheelHandle != IntPtr.Zero;
    public bool KeyboardInstalled => _keyboardHandle != IntPtr.Zero;

    public void Dispose()
    {
        if (_wheelHandle != IntPtr.Zero) Native.UnhookWindowsHookEx(_wheelHandle);
        if (_keyboardHandle != IntPtr.Zero) Native.UnhookWindowsHookEx(_keyboardHandle);
        if (_foregroundHandle != IntPtr.Zero) Native.UnhookWinEvent(_foregroundHandle);
        GC.KeepAlive(_wheel);
        GC.KeepAlive(_keyboard);
        GC.KeepAlive(_foreground);
    }
}

internal sealed class SpotlightChord
{
    public enum Result { Pass, Consume, Open }

    public static readonly Keys[] TrackedKeys =
    [Keys.LWin, Keys.RWin, Keys.LControlKey, Keys.RControlKey, Keys.LMenu, Keys.RMenu, Keys.LShiftKey, Keys.RShiftKey, Keys.Space];
    private int _modifiers;
    private bool _spaceDown, _consumeSpace;

    public Result Update(Keys key, bool down, bool enabled)
    {
        int modifier = key is Keys.LWin or Keys.RWin ? (int)key - (int)Keys.LWin
            : key is >= Keys.LShiftKey and <= Keys.RMenu ? 2 + (int)key - (int)Keys.LShiftKey : -1;
        if (modifier >= 0)
        {
            int bit = 1 << modifier;
            _modifiers = down ? _modifiers | bit : _modifiers & ~bit;
        }
        if (key != Keys.Space) return Result.Pass;
        if (down && !_spaceDown)
        {
            _spaceDown = true;
            _consumeSpace = enabled && _modifiers is > 0 and <= 3;
            return _consumeSpace ? Result.Open : Result.Pass;
        }
        var result = _consumeSpace ? Result.Consume : Result.Pass;
        if (!down) _spaceDown = _consumeSpace = false;
        return result;
    }
}
