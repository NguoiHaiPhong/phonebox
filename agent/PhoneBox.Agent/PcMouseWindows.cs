#if WINDOWS
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PhoneBox.Agent;

/// <summary>Owns Windows input on the tray thread, including transfers at the desktop edge.</summary>
internal sealed class PcMouseWindows : NativeWindow, IDisposable
{
    private readonly PcMouse _mouse;
    private readonly HookProc _callback;
    private readonly IntPtr _hook;
    private readonly System.Windows.Forms.Timer _anchorTimeout = new() { Interval = 300 };
    private static readonly UIntPtr AnchorMarker = new(0x50424F58u);
    private static readonly UIntPtr ReturnMarker = new(0x50424F59u);
    private Point _anchor;
    private Point _returnPoint;
    private Point _entryPoint;
    private Point? _desktopPosition;
    private Rectangle _transferScreen;
    private PcMouseEdge _captureEdge;
    private bool _leftDown;
    private bool _anchorReady;
    private bool _captured;
    private bool _hotkey;
    private bool _disposed;
    public bool Available { get; }
    public PcMouseEdge Edge { get; private set; } = PcMouseEdge.Right;
    private const int Hotkey = 0x5042;
    private const int MouseReleased = 0x8001;
    private const int EdgeCapture = 0x8002;
    private const int Move = 0x200;
    private bool _edgeQueued;
    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData { public Point Position; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint Size; public Rect Bounds, WorkArea; public uint Flags; }

    public PcMouseWindows(PcMouse mouse)
    {
        _mouse = mouse;
        SetThreadDpiAwarenessContext(new IntPtr(-4)); // Per-monitor aware v2: the hook already reports physical pixels.
        CreateHandle(new CreateParams());
        _anchorTimeout.Tick += (_, _) => { _anchorTimeout.Stop(); if (!_anchorReady) _mouse.Release(); };
        try
        {
            Edge = Registry.GetValue(@"HKEY_CURRENT_USER\Software\PhoneBox", "PcMouseEdge", null) switch
            {
                nameof(PcMouseEdge.Left) => PcMouseEdge.Left,
                nameof(PcMouseEdge.ShortcutOnly) => PcMouseEdge.ShortcutOnly,
                _ => PcMouseEdge.Right,
            };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { }
        _hotkey = RegisterHotKey(Handle, Hotkey, 0x4003, 0x78);
        _callback = Hook;
        _hook = SetWindowsHookEx(14, _callback, GetModuleHandle(null), 0);
        if (!_hotkey || _hook == IntPtr.Zero)
        {
            Dispose();
            return;
        }
        _mouse.Released += OnReleased;
        Available = true;
    }

    public void SetEdge(PcMouseEdge edge)
    {
        Edge = edge;
        try { Registry.SetValue(@"HKEY_CURRENT_USER\Software\PhoneBox", "PcMouseEdge", edge.ToString()); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x312 && message.WParam.ToInt32() == Hotkey)
        {
            if (_captured) { _mouse.Release(); FinishCapture(); }
            else if (MouseButtonsUp())
            {
                if (_desktopPosition is { } point || GetPhysicalCursorPos(out point))
                    BeginCapture(PcMouseEdge.ShortcutOnly, point);
            }
        }
        else if (message.Msg == EdgeCapture)
        {
            _edgeQueued = false;
            if (!_captured && Edge != PcMouseEdge.ShortcutOnly && MouseButtonsUp() && AtEdge(_entryPoint))
                BeginCapture(Edge, _entryPoint);
        }
        else if (message.Msg == MouseReleased && !_mouse.Active) FinishCapture();
        base.WndProc(ref message);
    }

    private void OnReleased() => PostMessage(Handle, MouseReleased, IntPtr.Zero, IntPtr.Zero);

    private static Rectangle ScreenAt(Point point)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromPoint(point, 2), ref info)
            ? Rectangle.FromLTRB(info.Bounds.Left, info.Bounds.Top, info.Bounds.Right, info.Bounds.Bottom)
            : Rectangle.Empty;
    }

    private bool AtEdge(Point point)
    {
        // Do not take the cursor while it is crossing onto another Windows display.
        var left = GetSystemMetrics(76); // SM_XVIRTUALSCREEN
        var right = left + GetSystemMetrics(78); // SM_CXVIRTUALSCREEN
        return Edge == PcMouseEdge.Right
            ? point.X >= right - 1 && ScreenAt(point).Right == right
            : point.X <= left && ScreenAt(point).Left == left;
    }

    private void BeginCapture(PcMouseEdge edge, Point point)
    {
        var screen = ScreenAt(point);
        if (screen.IsEmpty) return;
        var vertical = edge == PcMouseEdge.ShortcutOnly ? .5 : (double)(point.Y - screen.Top) / Math.Max(1, screen.Height - 1);
        if (!_mouse.Capture(edge, vertical)) return;
        _returnPoint = point;
        _transferScreen = screen;
        _captureEdge = edge;
        _leftDown = false;
        _anchorReady = false;
        _captured = true;
        // Use the tagged event's actual position as the anchor. Cursor queries and hook events can use different
        // coordinate spaces on a scaled desktop, and the Windows edge move may still be queued at this point.
        var x = screen.Left + screen.Width / 2;
        var y = screen.Top + screen.Height / 2;
        _anchorTimeout.Start();
        if (!WarpMouse(new Point { X = x, Y = y }, AnchorMarker))
        {
            _mouse.Release();
            FinishCapture();
        }
    }

    private static int NormalizedMouseCoordinate(int value, int start, int length) =>
        Math.Clamp((int)((value - start + .5) * 65536 / Math.Max(1, length)), 0, 65535);

    private static bool WarpMouse(Point point, UIntPtr marker)
    {
        var x = NormalizedMouseCoordinate(point.X, GetSystemMetrics(76), GetSystemMetrics(78));
        var y = NormalizedMouseCoordinate(point.Y, GetSystemMetrics(77), GetSystemMetrics(79));
        return KeySender.MoveMouseAbsolute(x, y, (nint)marker.ToUInt32());
    }

    private void FinishCapture()
    {
        if (!_captured) return;
        _captured = false;
        _anchorTimeout.Stop();
        var screen = _transferScreen;
        var y = screen.Top + (int)Math.Round((screen.Height - 1) * _mouse.VerticalPosition);
        var target = _captureEdge switch
        {
            PcMouseEdge.Left => new Point { X = screen.Left + 12, Y = y },
            PcMouseEdge.Right => new Point { X = screen.Right - 13, Y = y },
            _ => _returnPoint,
        };
        _desktopPosition = target;
        if (!WarpMouse(target, ReturnMarker)) SetPhysicalCursorPos(target.X, target.Y);
    }

    private IntPtr Hook(int code, IntPtr message, IntPtr address)
    {
        if (code < 0) return CallNextHookEx(_hook, code, message, address);
        var kind = message.ToInt32();
        var movement = kind == Move ? Marshal.PtrToStructure<MouseData>(address) : default;
        if (kind == Move && movement.Extra == ReturnMarker)
            return CallNextHookEx(_hook, code, message, address);
        if (kind == Move && movement.Extra == AnchorMarker)
        {
            if (!_captured || !_mouse.Active || _anchorReady) return new IntPtr(1);
            _anchor = movement.Position;
            _anchorReady = true;
            _anchorTimeout.Stop();
            return CallNextHookEx(_hook, code, message, address);
        }
        if (_captured && !_mouse.Active)
        {
            // Let the posted release restore the pointer outside the hook before accepting movement again.
            return new IntPtr(1);
        }
        if (!_captured)
        {
            if (kind == Move)
            {
                var position = movement.Position;
                var horizontalMotion = position.X != _desktopPosition?.X;
                _desktopPosition = position;
                if (Edge != PcMouseEdge.ShortcutOnly && horizontalMotion && !_edgeQueued
                    && AtEdge(position) && _mouse.EdgeReady && MouseButtonsUp())
                {
                    _entryPoint = position;
                    _edgeQueued = PostMessage(Handle, EdgeCapture, IntPtr.Zero, IntPtr.Zero);
                }
            }
            return CallNextHookEx(_hook, code, message, address);
        }
        if (!_anchorReady) return new IntPtr(1);
        switch (kind)
        {
            case Move:
                var position = movement.Position;
                // Another input hook can move or confine the Windows cursor after the initial warp.
                var origin = GetPhysicalCursorPos(out var cursor) ? cursor : _anchor;
                var dx = position.X - origin.X;
                var dy = position.Y - origin.Y;
                if (dx != 0 || dy != 0) _mouse.Move(dx, dy, _leftDown);
                break;
            case 0x201:
                _leftDown = true;
                _mouse.Send(new { type = "down" });
                break;
            case 0x202:
                _leftDown = false;
                _mouse.Send(new { type = "up" });
                break;
            case 0x20A:
                var data = Marshal.PtrToStructure<MouseData>(address);
                _mouse.Send(new { type = "scroll", dy = (short)(data.Data >> 16) });
                break;
            case 0x204: _mouse.Send(new { type = "back" }); break;
        }
        return new IntPtr(1);
    }

    private static bool MouseButtonsUp() =>
        GetAsyncKeyState(1) >= 0 && GetAsyncKeyState(2) >= 0 && GetAsyncKeyState(4) >= 0;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _mouse.Released -= OnReleased;
        _mouse.Release();
        FinishCapture();
        _anchorTimeout.Dispose();
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        if (_hotkey) { UnregisterHotKey(Handle, Hotkey); _hotkey = false; }
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int type, HookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern bool GetPhysicalCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetPhysicalCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
#endif
