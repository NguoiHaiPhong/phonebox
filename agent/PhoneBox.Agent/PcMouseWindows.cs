#if WINDOWS
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PhoneBox.Agent;

/// <summary>Owns Windows input on the tray thread, including transfers at desktop edges and corners.</summary>
internal sealed class PcMouseWindows : NativeWindow, IDisposable
{
    private readonly PcMouse _mouse;
    private readonly ConfigStore _config;
    private readonly HookProc _callback;
    private readonly System.Windows.Forms.Timer _anchorTimeout = new() { Interval = 300 };
    private static readonly UIntPtr AnchorMarker = new(0x50424F58u);
    private static readonly UIntPtr ReturnMarker = new(0x50424F59u);
    private IntPtr _hook;
    private Point _anchor;
    private Point _returnPoint;
    private Point _entryPoint;
    private PcMousePoint? _desktopPosition;
    private PcMouseBounds _transferScreen;
    private PcMouseSettings _captureSettings;
    private bool _leftDown;
    private bool _anchorReady;
    private bool _captured;
    private bool _hotkey;
    private bool _disposed;
    private bool _edgeQueued;
    public bool Available => _hook != IntPtr.Zero;
    public bool HotkeyAvailable => _hotkey;
    public PcMouseSettings Settings { get; private set; } = PcMouseSettings.Default;
    public PcMouseEdge Edge => Settings.Edge;
    private const int Hotkey = 0x5042;
    private const int MouseReleased = 0x8001;
    private const int EdgeCapture = 0x8002;
    private const int SettingsUpdated = 0x8003;
    private const int Move = 0x200;
    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData { public Point Position; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint Size; public Rect Bounds, WorkArea; public uint Flags; }

    public PcMouseWindows(PcMouse mouse, ConfigStore config)
    {
        _mouse = mouse;
        _config = config;
        SetThreadDpiAwarenessContext(new IntPtr(-4)); // Per-monitor aware v2: the hook already reports physical pixels.
        CreateHandle(new CreateParams());
        _callback = Hook;
        _anchorTimeout.Tick += (_, _) => { _anchorTimeout.Stop(); if (!_anchorReady) _mouse.Release(); };
        _mouse.Released += OnReleased;
        _mouse.SettingsChanged += OnSettingsChanged;
        ApplySettings(PcMouseSettings.FromConfig(_config.Get().PcMouse));
    }

    public void ReloadSettings() => ApplySettings(PcMouseSettings.FromConfig(_config.Get().PcMouse));

    public void SetEdge(PcMouseEdge edge)
    {
        var current = Settings;
        var next = current with { Edge = edge };
        ApplySettings(next);
        _config.UpdatePcMouse(pm => pm.Position = PcMouseZones.ToConfigString(edge));
    }

    public void ToggleCapture()
    {
        if (_captured)
        {
            _mouse.Release();
            FinishCapture();
            return;
        }
        if (_mouse.Suspended || Settings.Edge == PcMouseEdge.Off || !Available || !MouseButtonsUp()) return;
        if (_desktopPosition is { } tracked)
            BeginCapture(Settings with { Edge = PcMouseEdge.ShortcutOnly }, new Point { X = tracked.X, Y = tracked.Y });
        else if (GetPhysicalCursorPos(out var point))
            BeginCapture(Settings with { Edge = PcMouseEdge.ShortcutOnly }, point);
    }

    private void ApplySettings(PcMouseSettings next)
    {
        if (_disposed) return;
        Settings = next;
        if (next.Edge == PcMouseEdge.Off)
        {
            _edgeQueued = false;
            _mouse.Release();
            FinishCapture();
            ReleaseInputHooks();
        }
        else
        {
            EnsureInputHooks();
        }
        _mouse.SetHostState(Available, HotkeyAvailable);
    }

    private void EnsureInputHooks()
    {
        if (!_hotkey) _hotkey = RegisterHotKey(Handle, Hotkey, 0x4003, 0x78);
        if (_hook == IntPtr.Zero) _hook = SetWindowsHookEx(14, _callback, GetModuleHandle(null), 0);
    }

    private void ReleaseInputHooks()
    {
        if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
        if (_hotkey) { UnregisterHotKey(Handle, Hotkey); _hotkey = false; }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x312 && message.WParam.ToInt32() == Hotkey)
        {
            ToggleCapture();
        }
        else if (message.Msg == EdgeCapture)
        {
            _edgeQueued = false;
            if (!_captured && Settings.IsAutoTransfer && MouseButtonsUp() && AtTrigger(_entryPoint))
                BeginCapture(Settings, _entryPoint);
        }
        else if (message.Msg == MouseReleased && !_mouse.Active) FinishCapture();
        else if (message.Msg == SettingsUpdated) ReloadSettings();
        base.WndProc(ref message);
    }

    private void OnReleased() => PostMessage(Handle, MouseReleased, IntPtr.Zero, IntPtr.Zero);
    private void OnSettingsChanged() => PostMessage(Handle, SettingsUpdated, IntPtr.Zero, IntPtr.Zero);

    private static PcMouseBounds ScreenAt(Point point)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromPoint(point, 2), ref info)
            ? new PcMouseBounds(info.Bounds.Left, info.Bounds.Top, info.Bounds.Right, info.Bounds.Bottom)
            : default;
    }

    private static PcMouseBounds VirtualDesktop()
    {
        var left = GetSystemMetrics(76); // SM_XVIRTUALSCREEN
        var top = GetSystemMetrics(77); // SM_YVIRTUALSCREEN
        var width = GetSystemMetrics(78); // SM_CXVIRTUALSCREEN
        var height = GetSystemMetrics(79); // SM_CYVIRTUALSCREEN
        return new PcMouseBounds(left, top, left + width, top + height);
    }

    private bool AtTrigger(Point point)
    {
        var settings = Settings;
        if (_mouse.Suspended || !settings.IsAutoTransfer) return false;
        var screen = ScreenAt(point);
        if (screen.IsEmpty) return false;
        var desktop = VirtualDesktop();
        var px = Math.Clamp(point.X, screen.Left, screen.Right - 1);
        var py = Math.Clamp(point.Y, screen.Top, screen.Bottom - 1);
        var outerLeft = MonitorFromPoint(new Point { X = screen.Left - 1, Y = py }, 0) == IntPtr.Zero;
        var outerRight = MonitorFromPoint(new Point { X = screen.Right, Y = py }, 0) == IntPtr.Zero;
        var outerTop = MonitorFromPoint(new Point { X = px, Y = screen.Top - 1 }, 0) == IntPtr.Zero;
        var outerBottom = MonitorFromPoint(new Point { X = px, Y = screen.Bottom }, 0) == IntPtr.Zero;
        return PcMouseZones.AtTrigger(settings, desktop, screen, new PcMousePoint(point.X, point.Y),
            outerLeft, outerRight, outerTop, outerBottom);
    }

    private void BeginCapture(PcMouseSettings settings, Point point)
    {
        var screen = ScreenAt(point);
        if (screen.IsEmpty) return;
        var ratio = PcMouseZones.EntryRatio(settings, screen, new PcMousePoint(point.X, point.Y));
        if (!_mouse.Capture(settings.Edge, ratio)) return;
        _returnPoint = point;
        _transferScreen = screen;
        _captureSettings = settings;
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
        var target = PcMouseZones.ReturnPoint(_captureSettings, _transferScreen,
            _mouse.HorizontalPosition, _mouse.VerticalPosition, new PcMousePoint(_returnPoint.X, _returnPoint.Y));
        _desktopPosition = target;
        var winPoint = new Point { X = target.X, Y = target.Y };
        if (!WarpMouse(winPoint, ReturnMarker)) SetPhysicalCursorPos(winPoint.X, winPoint.Y);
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
                var current = new PcMousePoint(movement.Position.X, movement.Position.Y);
                var movedToward = PcMouseZones.MovedTowardTrigger(Settings.Edge, _desktopPosition, current);
                _desktopPosition = current;
                if (Settings.IsAutoTransfer && movedToward && !_edgeQueued
                    && AtTrigger(movement.Position) && _mouse.EdgeReady && MouseButtonsUp())
                {
                    _entryPoint = movement.Position;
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
        _mouse.SettingsChanged -= OnSettingsChanged;
        _mouse.Release();
        FinishCapture();
        _anchorTimeout.Dispose();
        ReleaseInputHooks();
        _mouse.SetHostState(false, false);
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
