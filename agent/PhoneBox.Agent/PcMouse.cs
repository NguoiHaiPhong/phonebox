using System.Text.Json;
using System.Threading.Channels;

namespace PhoneBox.Agent;

internal enum PcMouseEdge
{
    Off,
    ShortcutOnly,
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

internal readonly record struct PcMousePoint(int X, int Y);

internal readonly record struct PcMouseBounds(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

internal readonly record struct PcMouseSettings(PcMouseEdge Edge, int RangeStart, int RangeEnd, int CornerSize)
{
    public static PcMouseSettings Default => new(PcMouseEdge.Right, 0, 100, 96);

    public bool IsEdge => Edge is PcMouseEdge.Left or PcMouseEdge.Right or PcMouseEdge.Top or PcMouseEdge.Bottom;
    public bool IsCorner => Edge is PcMouseEdge.TopLeft or PcMouseEdge.TopRight or PcMouseEdge.BottomLeft or PcMouseEdge.BottomRight;
    public bool IsAutoTransfer => IsEdge || IsCorner;

    public static PcMouseSettings FromConfig(PcMouseConfig? config)
    {
        var normalized = PcMouseZones.NormalizeConfig(config);
        return new(PcMouseZones.ParseEdge(normalized.Position), normalized.RangeStart, normalized.RangeEnd, normalized.CornerSize);
    }
}

internal static class PcMouseZones
{
    public static PcMouseConfig NormalizeConfig(PcMouseConfig? config)
    {
        var result = config ?? new PcMouseConfig();
        result.Position = NormalizePosition(result.Position);
        var start = Math.Clamp(result.RangeStart, 0, 100 - PcMouseConfig.MinRangeSpan);
        var end = Math.Clamp(result.RangeEnd, PcMouseConfig.MinRangeSpan, 100);
        if (end < start) (start, end) = (end, start);
        if (end - start < PcMouseConfig.MinRangeSpan)
        {
            end = Math.Min(100, start + PcMouseConfig.MinRangeSpan);
            start = Math.Max(0, end - PcMouseConfig.MinRangeSpan);
        }
        result.RangeStart = start;
        result.RangeEnd = end;
        result.CornerSize = Math.Clamp(result.CornerSize, PcMouseConfig.MinCornerSize, PcMouseConfig.MaxCornerSize);
        return result;
    }

    public static string NormalizePosition(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "off" or "disabled" or "none" => "off",
        "shortcut" or "shortcutonly" or "shortcut-only" => "shortcut",
        "left" => "left",
        "right" => "right",
        "top" => "top",
        "bottom" => "bottom",
        "top-left" or "topleft" or "top_left" => "top-left",
        "top-right" or "topright" or "top_right" => "top-right",
        "bottom-left" or "bottomleft" or "bottom_left" => "bottom-left",
        "bottom-right" or "bottomright" or "bottom_right" => "bottom-right",
        _ => "right",
    };

    public static PcMouseEdge ParseEdge(string? raw) => NormalizePosition(raw) switch
    {
        "off" => PcMouseEdge.Off,
        "shortcut" => PcMouseEdge.ShortcutOnly,
        "left" => PcMouseEdge.Left,
        "right" => PcMouseEdge.Right,
        "top" => PcMouseEdge.Top,
        "bottom" => PcMouseEdge.Bottom,
        "top-left" => PcMouseEdge.TopLeft,
        "top-right" => PcMouseEdge.TopRight,
        "bottom-left" => PcMouseEdge.BottomLeft,
        "bottom-right" => PcMouseEdge.BottomRight,
        _ => PcMouseEdge.Right,
    };

    public static string ToConfigString(PcMouseEdge edge) => edge switch
    {
        PcMouseEdge.Off => "off",
        PcMouseEdge.ShortcutOnly => "shortcut",
        PcMouseEdge.Left => "left",
        PcMouseEdge.Right => "right",
        PcMouseEdge.Top => "top",
        PcMouseEdge.Bottom => "bottom",
        PcMouseEdge.TopLeft => "top-left",
        PcMouseEdge.TopRight => "top-right",
        PcMouseEdge.BottomLeft => "bottom-left",
        PcMouseEdge.BottomRight => "bottom-right",
        _ => "right",
    };

    public static (int Start, int End) SegmentBounds(int origin, int length, int rangeStart, int rangeEnd)
    {
        var maxOffset = Math.Max(0, length - 1);
        var start = origin + (int)Math.Round(Math.Clamp(rangeStart, 0, 100 - PcMouseConfig.MinRangeSpan) / 100.0 * maxOffset);
        var end = origin + (int)Math.Round(Math.Clamp(rangeEnd, PcMouseConfig.MinRangeSpan, 100) / 100.0 * maxOffset);
        if (end < start) (start, end) = (end, start);
        return (start, end);
    }

    public static bool MovedTowardTrigger(PcMouseEdge edge, PcMousePoint? previous, PcMousePoint current)
    {
        if (previous is not { } prev) return false;
        var dx = current.X - prev.X;
        var dy = current.Y - prev.Y;
        return edge switch
        {
            PcMouseEdge.Left => dx < 0,
            PcMouseEdge.Right => dx > 0,
            PcMouseEdge.Top => dy < 0,
            PcMouseEdge.Bottom => dy > 0,
            PcMouseEdge.TopLeft => dx < 0 || dy < 0,
            PcMouseEdge.TopRight => dx > 0 || dy < 0,
            PcMouseEdge.BottomLeft => dx < 0 || dy > 0,
            PcMouseEdge.BottomRight => dx > 0 || dy > 0,
            _ => false,
        };
    }

    public static bool AtTrigger(PcMouseSettings settings, PcMouseBounds desktop, PcMouseBounds screen, PcMousePoint point) =>
        AtTrigger(settings, desktop, screen, point,
            outerLeft: screen.Left == desktop.Left,
            outerRight: screen.Right == desktop.Right,
            outerTop: screen.Top == desktop.Top,
            outerBottom: screen.Bottom == desktop.Bottom);

    public static bool AtTrigger(PcMouseSettings settings, PcMouseBounds desktop, PcMouseBounds screen, PcMousePoint point,
        bool outerLeft, bool outerRight, bool outerTop, bool outerBottom)
    {
        if (screen.IsEmpty || !settings.IsAutoTransfer) return false;
        var px = Math.Clamp(point.X, screen.Left, screen.Right - 1);
        var py = Math.Clamp(point.Y, screen.Top, screen.Bottom - 1);
        var maxCorner = Math.Max(PcMouseConfig.MinCornerSize, Math.Min(screen.Width, screen.Height) / 2);
        var corner = Math.Clamp(settings.CornerSize, PcMouseConfig.MinCornerSize, maxCorner);

        switch (settings.Edge)
        {
            case PcMouseEdge.Right:
            {
                if (!outerRight || point.X < screen.Right - 1) return false;
                var (segTop, segBottom) = SegmentBounds(screen.Top, screen.Height, settings.RangeStart, settings.RangeEnd);
                return py >= segTop && py <= segBottom;
            }
            case PcMouseEdge.Left:
            {
                if (!outerLeft || point.X > screen.Left) return false;
                var (segTop, segBottom) = SegmentBounds(screen.Top, screen.Height, settings.RangeStart, settings.RangeEnd);
                return py >= segTop && py <= segBottom;
            }
            case PcMouseEdge.Bottom:
            {
                if (!outerBottom || point.Y < screen.Bottom - 1) return false;
                var (segLeft, segRight) = SegmentBounds(screen.Left, screen.Width, settings.RangeStart, settings.RangeEnd);
                return px >= segLeft && px <= segRight;
            }
            case PcMouseEdge.Top:
            {
                if (!outerTop || point.Y > screen.Top) return false;
                var (segLeft, segRight) = SegmentBounds(screen.Left, screen.Width, settings.RangeStart, settings.RangeEnd);
                return px >= segLeft && px <= segRight;
            }
            case PcMouseEdge.TopLeft:
                return outerLeft && outerTop
                    && ((point.X <= screen.Left && py < screen.Top + corner)
                        || (point.Y <= screen.Top && px < screen.Left + corner));
            case PcMouseEdge.TopRight:
                return outerRight && outerTop
                    && ((point.X >= screen.Right - 1 && py < screen.Top + corner)
                        || (point.Y <= screen.Top && px >= screen.Right - corner));
            case PcMouseEdge.BottomLeft:
                return outerLeft && outerBottom
                    && ((point.X <= screen.Left && py >= screen.Bottom - corner)
                        || (point.Y >= screen.Bottom - 1 && px < screen.Left + corner));
            case PcMouseEdge.BottomRight:
                return outerRight && outerBottom
                    && ((point.X >= screen.Right - 1 && py >= screen.Bottom - corner)
                        || (point.Y >= screen.Bottom - 1 && px >= screen.Right - corner));
            default:
                return false;
        }
    }

    public static double EntryRatio(PcMouseSettings settings, PcMouseBounds screen, PcMousePoint point)
    {
        if (screen.IsEmpty) return .5;
        switch (settings.Edge)
        {
            case PcMouseEdge.Left:
            case PcMouseEdge.Right:
            {
                var (segTop, segBottom) = SegmentBounds(screen.Top, screen.Height, settings.RangeStart, settings.RangeEnd);
                return Math.Clamp((double)(point.Y - segTop) / Math.Max(1, segBottom - segTop), 0, 1);
            }
            case PcMouseEdge.Top:
            case PcMouseEdge.Bottom:
            {
                var (segLeft, segRight) = SegmentBounds(screen.Left, screen.Width, settings.RangeStart, settings.RangeEnd);
                return Math.Clamp((double)(point.X - segLeft) / Math.Max(1, segRight - segLeft), 0, 1);
            }
            default:
                return .5;
        }
    }

    public static PcMousePoint ReturnPoint(PcMouseSettings settings, PcMouseBounds screen,
        double horizontalPosition, double verticalPosition, PcMousePoint fallback)
    {
        if (screen.IsEmpty) return fallback;
        var h = Math.Clamp(horizontalPosition, 0, 1);
        var v = Math.Clamp(verticalPosition, 0, 1);
        const int edgeInset = 12;
        const int cornerInset = 16;

        switch (settings.Edge)
        {
            case PcMouseEdge.Left:
            {
                var (segTop, segBottom) = SegmentBounds(screen.Top, screen.Height, settings.RangeStart, settings.RangeEnd);
                return new(Math.Min(screen.Right - 1, screen.Left + edgeInset), segTop + (int)Math.Round((segBottom - segTop) * v));
            }
            case PcMouseEdge.Right:
            {
                var (segTop, segBottom) = SegmentBounds(screen.Top, screen.Height, settings.RangeStart, settings.RangeEnd);
                return new(Math.Max(screen.Left, screen.Right - 1 - edgeInset), segTop + (int)Math.Round((segBottom - segTop) * v));
            }
            case PcMouseEdge.Top:
            {
                var (segLeft, segRight) = SegmentBounds(screen.Left, screen.Width, settings.RangeStart, settings.RangeEnd);
                return new(segLeft + (int)Math.Round((segRight - segLeft) * h), Math.Min(screen.Bottom - 1, screen.Top + edgeInset));
            }
            case PcMouseEdge.Bottom:
            {
                var (segLeft, segRight) = SegmentBounds(screen.Left, screen.Width, settings.RangeStart, settings.RangeEnd);
                return new(segLeft + (int)Math.Round((segRight - segLeft) * h), Math.Max(screen.Top, screen.Bottom - 1 - edgeInset));
            }
            case PcMouseEdge.TopLeft:
                return new(Math.Min(screen.Right - 1, screen.Left + cornerInset), Math.Min(screen.Bottom - 1, screen.Top + cornerInset));
            case PcMouseEdge.TopRight:
                return new(Math.Max(screen.Left, screen.Right - 1 - cornerInset), Math.Min(screen.Bottom - 1, screen.Top + cornerInset));
            case PcMouseEdge.BottomLeft:
                return new(Math.Min(screen.Right - 1, screen.Left + cornerInset), Math.Max(screen.Top, screen.Bottom - 1 - cornerInset));
            case PcMouseEdge.BottomRight:
                return new(Math.Max(screen.Left, screen.Right - 1 - cornerInset), Math.Max(screen.Top, screen.Bottom - 1 - cornerInset));
            default:
                return fallback;
        }
    }
}

/// <summary>A single foreground panel receives mouse events over its authenticated USB stream.</summary>
public sealed class PcMouse
{
    private readonly object _gate = new();
    private Channel<string>? _events;
    private int _width, _height, _x, _y;
    private PcMouseEdge _edge;
    private bool _positionPending;
    private long _movementCount;
    private volatile bool _active;
    private volatile bool _suspended;
    private bool _hostAvailable;
    private bool _hotkeyAvailable;
    public bool Active { get => _active; private set => _active = value; }
    public bool Suspended => _suspended;
    public bool Connected { get { lock (_gate) return _events != null; } }
    internal bool EdgeReady { get { lock (_gate) return !_suspended && _events != null && _width > 0; } }
    internal double HorizontalPosition { get { lock (_gate) return _width > 1 ? (double)_x / (_width - 1) : .5; } }
    internal double VerticalPosition { get { lock (_gate) return _height > 1 ? (double)_y / (_height - 1) : .5; } }
    internal event Action? Released;
    internal event Action? SettingsChanged;

    internal void NotifySettingsChanged() => SettingsChanged?.Invoke();

    /// <summary>Temporarily pauses PC mouse capture while Secondary Display owns the extended monitor.</summary>
    public void SetSuspended(bool suspended)
    {
        if (_suspended == suspended) return;
        _suspended = suspended;
        if (suspended) Release();
        SettingsChanged?.Invoke();
    }

    internal void SetHostState(bool available, bool hotkeyAvailable)
    {
        lock (_gate)
        {
            _hostAvailable = available;
            _hotkeyAvailable = hotkeyAvailable;
        }
    }

    internal object Status(PcMouseConfig? config = null)
    {
        lock (_gate)
        {
            var settings = PcMouseZones.NormalizeConfig(config);
            return new
            {
                connected = _events != null,
                active = Active,
                capture = Active ? _edge.ToString() : null,
                position = Active && _width > 0 ? new { x = _x, y = _y } : null,
                movements = _movementCount,
                available = _hostAvailable,
                hotkeyAvailable = _hotkeyAvailable,
                config = new
                {
                    position = settings.Position,
                    rangeStart = settings.RangeStart,
                    rangeEnd = settings.RangeEnd,
                    cornerSize = settings.CornerSize,
                },
            };
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            if (!Active) return;
            _positionPending = false;
            Queue(new { type = "release" });
            EndCapture();
        }
    }

    internal bool Capture(PcMouseEdge edge, double ratio = .5)
    {
        lock (_gate)
        {
            if (_suspended || edge == PcMouseEdge.Off || _events == null || Active || (edge != PcMouseEdge.ShortcutOnly && _width == 0)) return false;
            _edge = edge;
            _movementCount = 0;
            var r = Math.Clamp(ratio, 0, 1);
            var maxX = Math.Max(0, _width - 1);
            var maxY = Math.Max(0, _height - 1);
            (_x, _y) = edge switch
            {
                PcMouseEdge.Right => (Math.Min(6, maxX), (int)Math.Round(r * maxY)),
                PcMouseEdge.Left => (Math.Max(0, maxX - 6), (int)Math.Round(r * maxY)),
                PcMouseEdge.Bottom => ((int)Math.Round(r * maxX), Math.Min(6, maxY)),
                PcMouseEdge.Top => ((int)Math.Round(r * maxX), Math.Max(0, maxY - 6)),
                PcMouseEdge.TopRight => (Math.Min(12, maxX), Math.Min(12, maxY)),
                PcMouseEdge.BottomRight => (Math.Min(12, maxX), Math.Max(0, maxY - 12)),
                PcMouseEdge.TopLeft => (Math.Max(0, maxX - 12), Math.Min(12, maxY)),
                PcMouseEdge.BottomLeft => (Math.Max(0, maxX - 12), Math.Max(0, maxY - 12)),
                _ => (_width / 2, _height / 2),
            };
            Active = true;
            if (_width > 0) Queue(new { type = "capture", x = _x, y = _y });
            else Queue(new { type = "capture" });
            return Active;
        }
    }

    internal void Move(int dx, int dy, bool dragging)
    {
        lock (_gate)
        {
            if (!Active) return;
            _movementCount++;
            if (_width == 0)
            {
                Queue(new { type = "move", dx, dy });
                return;
            }
            var x = _x + dx;
            var y = _y + dy;
            var exited = !dragging && _edge switch
            {
                PcMouseEdge.Right or PcMouseEdge.TopRight or PcMouseEdge.BottomRight => x < 0,
                PcMouseEdge.Left or PcMouseEdge.TopLeft or PcMouseEdge.BottomLeft => x >= _width,
                PcMouseEdge.Bottom => y < 0,
                PcMouseEdge.Top => y >= _height,
                _ => false,
            };
            _x = Math.Clamp(x, 0, _width - 1);
            _y = Math.Clamp(y, 0, _height - 1);
            if (exited)
            {
                Release();
                return;
            }
            _positionPending = true;
        }
    }

    internal void Send(object message)
    {
        lock (_gate)
        {
            FlushPosition();
            if (Active) Queue(message);
        }
    }

    private void FlushPosition()
    {
        if (!_positionPending) return;
        _positionPending = false;
        Queue(new { type = "position", x = _x, y = _y });
    }

    private void Queue(object message)
    {
        if (_events?.Writer.TryWrite(JsonSerializer.Serialize(message)) == true) return;
        _events?.Writer.TryComplete();
        EndCapture();
    }

    private void EndCapture()
    {
        if (!Active) return;
        _positionPending = false;
        Active = false;
        Released?.Invoke();
    }

    public async Task Stream(HttpContext context, CancellationToken stopping = default)
    {
        if (!HttpMethods.IsGet(context.Request.Method)) { context.Response.StatusCode = 405; return; }
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.Wait });
        lock (_gate)
        {
            if (_events != null) { context.Response.StatusCode = 409; return; }
            _events = channel;
            var query = context.Request.Query;
            var width = int.TryParse(query["width"], out var w) && w is >= 32 and <= 16384 ? w : 0;
            var height = int.TryParse(query["height"], out var h) && h is >= 32 and <= 16384 ? h : 0;
            (_width, _height) = width > 0 && height > 0 ? (width, height) : (0, 0);
        }
        using var linked = stopping.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping)
            : null;
        var ct = linked?.Token ?? context.RequestAborted;
        context.Response.ContentType = "application/x-ndjson";
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            await context.Response.WriteAsync("{\"type\":\"release\"}\n", ct);
            await context.Response.Body.FlushAsync(ct);
            using var heartbeat = new PeriodicTimer(TimeSpan.FromMilliseconds(16));
            var lastHeartbeat = Environment.TickCount64;
            while (await heartbeat.WaitForNextTickAsync(ct))
            {
                lock (_gate) FlushPosition();
                var wrote = false;
                while (channel.Reader.TryRead(out var line))
                {
                    await context.Response.WriteAsync(line + "\n", ct);
                    wrote = true;
                }
                // A heartbeat also detects a disconnected client when the mouse is idle.
                if (Environment.TickCount64 - lastHeartbeat >= 1000)
                {
                    await context.Response.WriteAsync("{\"type\":\"ping\"}\n", ct);
                    lastHeartbeat = Environment.TickCount64;
                    wrote = true;
                }
                if (wrote) await context.Response.Body.FlushAsync(ct);
                if (channel.Reader.Completion.IsCompleted) break;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
        finally
        {
            lock (_gate)
            {
                if (_events == channel) { EndCapture(); _events = null; }
                channel.Writer.TryComplete();
            }
        }
    }
}
