using System.Threading.Channels;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>A single foreground panel receives mouse events over its authenticated USB stream.</summary>
public sealed class PcMouse
{
    private readonly object _gate = new();
    private Channel<string>? _events;
    private volatile bool _active;
    public bool Active { get => _active; private set => _active = value; }
    public bool Connected { get { lock (_gate) return _events != null; } }

    public void Release()
    {
        lock (_gate)
        {
            Active = false;
            _events?.Writer.TryWrite("{\"type\":\"release\"}");
        }
    }

    public bool Toggle()
    {
        lock (_gate)
        {
            if (_events == null) return false;
            Active = !Active;
            Send(new { type = Active ? "capture" : "release" });
            return Active;
        }
    }

    public void Send(object message)
    {
        lock (_gate)
        {
            if (_events == null || !_events.Writer.TryWrite(JsonSerializer.Serialize(message)))
            {
                Active = false;
                _events?.Writer.TryComplete();
            }
        }
    }

    public async Task Stream(HttpContext context)
    {
        if (!HttpMethods.IsGet(context.Request.Method)) { context.Response.StatusCode = 405; return; }
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.Wait });
        lock (_gate)
        {
            if (_events != null) { context.Response.StatusCode = 409; return; }
            _events = channel;
            Active = false;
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
                if (_events == channel) { Active = false; _events = null; }
                channel.Writer.TryComplete();
            }
        }
    }
}
