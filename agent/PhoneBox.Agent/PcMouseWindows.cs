#if WINDOWS
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PhoneBox.Agent;

/// <summary>Lives on the tray message loop. Capture is explicitly toggled with Ctrl+Alt+F9.</summary>
internal sealed class PcMouseWindows : NativeWindow, IDisposable
{
    private readonly PcMouse _mouse;
    private readonly HookProc _callback;
    private readonly IntPtr _hook;
    private Point _anchor;
    private Point _lastInjected;
    private bool _captured;
    private bool _hotkey;
    private bool _disposed;
    public bool Available { get; }
    private const int Hotkey = 0x5042;
    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData { public Point Position; public uint Data, Flags, Time; public UIntPtr Extra; }

    public PcMouseWindows(PcMouse mouse)
    {
        _mouse = mouse;
        CreateHandle(new CreateParams());
        _hotkey = RegisterHotKey(Handle, Hotkey, 0x4003, 0x78);
        _callback = Hook;
        _hook = SetWindowsHookEx(14, _callback, GetModuleHandle(null), 0);
        if (!_hotkey || _hook == IntPtr.Zero)
        {
            Dispose();
            return;
        }
        Available = true;
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x312 && message.WParam.ToInt32() == Hotkey)
        {
            GetCursorPos(out _anchor);
            _lastInjected = _anchor;
            _captured = _mouse.Toggle();
        }
        base.WndProc(ref message);
    }

    private IntPtr Hook(int code, IntPtr message, IntPtr address)
    {
        if (code < 0 || !_captured || !_mouse.Active)
        {
            _captured = false;
            return CallNextHookEx(_hook, code, message, address);
        }
        var data = Marshal.PtrToStructure<MouseData>(address);
        switch (message.ToInt32())
        {
            case 0x200:
                // Injected absolute moves (accessibility tools) report their own path even when suppressed.
                var origin = (data.Flags & 1) != 0 ? _lastInjected : _anchor;
                var dx = data.Position.X - origin.X;
                var dy = data.Position.Y - origin.Y;
                _lastInjected = data.Position;
                if (dx != 0 || dy != 0) _mouse.Send(new { type = "move", dx, dy });
                break;
            case 0x201: _mouse.Send(new { type = "down" }); break;
            case 0x202: _mouse.Send(new { type = "up" }); break;
            case 0x20A: _mouse.Send(new { type = "scroll", dy = (short)(data.Data >> 16) }); break;
            case 0x204: _mouse.Send(new { type = "back" }); break;
        }
        return new IntPtr(1);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _mouse.Release();
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        if (_hotkey) { UnregisterHotKey(Handle, Hotkey); _hotkey = false; }
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int type, HookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
#endif
