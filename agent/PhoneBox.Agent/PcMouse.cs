using System.Threading.Channels;
using System.Text.Json;

namespace PhoneBox.Agent;

internal enum PcMouseEdge { ShortcutOnly, Left, Right }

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
    public bool Active { get => _active; private set => _active = value; }
    public bool Connected { get { lock (_gate) return _events != null; } }
    internal bool EdgeReady { get { lock (_gate) return _events != null && _width > 0; } }
    internal double VerticalPosition { get { lock (_gate) return _height > 1 ? (double)_y / (_height - 1) : .5; } }
    internal event Action? Released;

    internal object Status()
    {
        lock (_gate)
            return new { connected = _events != null, active = Active, capture = Active ? _edge.ToString() : null,
                position = Active && _width > 0 ? new { x = _x, y = _y } : null, movements = _movementCount };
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

    internal bool Capture(PcMouseEdge edge, double vertical = .5)
    {
        lock (_gate)
        {
            if (_events == null || Active || (edge != PcMouseEdge.ShortcutOnly && _width == 0)) return false;
            _edge = edge;
            _movementCount = 0;
            _y = (int)Math.Round(Math.Clamp(vertical, 0, 1) * Math.Max(0, _height - 1));
            _x = edge switch { PcMouseEdge.Right => 6, PcMouseEdge.Left => _width - 7, _ => _width / 2 };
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
            _y = Math.Clamp(_y + dy, 0, _height - 1);
            var x = _x + dx;
            if (!dragging && ((_edge == PcMouseEdge.Right && x < 0) || (_edge == PcMouseEdge.Left && x >= _width)))
            {
                Release();
                return;
            }
            _x = Math.Clamp(x, 0, _width - 1);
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

    public async Task Stream(HttpContext context)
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
        context.Response.ContentType = "application/x-ndjson";
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            await context.Response.WriteAsync("{\"type\":\"release\"}\n", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            using var heartbeat = new PeriodicTimer(TimeSpan.FromMilliseconds(16));
            var lastHeartbeat = Environment.TickCount64;
            while (await heartbeat.WaitForNextTickAsync(context.RequestAborted))
            {
                lock (_gate) FlushPosition();
                var wrote = false;
                while (channel.Reader.TryRead(out var line))
                {
                    await context.Response.WriteAsync(line + "\n", context.RequestAborted);
                    wrote = true;
                }
                // A heartbeat also detects a disconnected client when the mouse is idle.
                if (Environment.TickCount64 - lastHeartbeat >= 1000)
                {
                    await context.Response.WriteAsync("{\"type\":\"ping\"}\n", context.RequestAborted);
                    lastHeartbeat = Environment.TickCount64;
                    wrote = true;
                }
                if (wrote) await context.Response.Body.FlushAsync(context.RequestAborted);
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
