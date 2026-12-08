using System.Diagnostics;
using System.Threading.Channels;

namespace PhoneBox.Agent;

public readonly record struct SecondaryDisplayStartResult(bool Ok, string? Error = null);

/// <summary>
/// Manages the Windows secondary display session (Parsec VDD extended display or primary mirror), streams encoded
/// video frames to the foreground Android PhoneBox app over the authenticated USB tunnel, and routes touch input back
/// to the captured display.
/// </summary>
public sealed class SecondaryDisplay : IDisposable
{
    private readonly ConfigStore _config;
    private readonly PcMouse _pcMouse;
    private readonly ISecondaryDisplayHost _host;
    private readonly ILogger<SecondaryDisplay> _log;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly Lock _stateGate = new();
    private readonly List<StreamSubscriber> _subscribers = [];

    private IDisposable? _vddSession;
    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _captureCts;
    private Task? _captureTask;
    private CancellationTokenSource? _idleStopCts;

    private bool _active;
    private bool _starting;
    private SecondaryDisplayMode _requestedMode = SecondaryDisplayMode.Extend;
    private SecondaryDisplayMode _actualMode = SecondaryDisplayMode.Extend;
    private SecondaryDisplayPosition _position = SecondaryDisplayPosition.Right;
    private SecondaryDisplayWireCodec _activeCodec = SecondaryDisplayWireCodec.H264;
    private string? _activeEncoder;
    private DisplayDeviceSnapshot? _targetDisplay;
    private int _videoWidth;
    private int _videoHeight;
    private int _vddIndex = -1;
    private byte[]? _lastCodecConfig;
    private string? _lastError;
    private bool _hotkeyAvailable;
    private long _framesSent;
    private long _bytesWindow;
    private long _bytesPerSec;
    private long _lastRateTick;
    private int _captureGeneration;
    private bool _disposed;

    internal TimeSpan InitialConnectGrace { get; set; } = TimeSpan.FromSeconds(25);
    internal TimeSpan ReconnectGrace { get; set; } = TimeSpan.FromSeconds(10);

    public bool Active { get { lock (_stateGate) return _active; } }
    public event Action? StateChanged;

    private sealed class StreamSubscriber(Channel<SecondaryDisplayFrame> channel, int maxWidth, int maxHeight, SecondaryDisplayWireCodec codec)
    {
        public Channel<SecondaryDisplayFrame> Channel { get; } = channel;
        public int MaxWidth { get; } = maxWidth;
        public int MaxHeight { get; } = maxHeight;
        public SecondaryDisplayWireCodec Codec { get; } = codec;
    }

    public SecondaryDisplay(ConfigStore config, PcMouse pcMouse, ILogger<SecondaryDisplay> log)
        : this(config, pcMouse, new SecondaryDisplayHost(), log) { }

    internal SecondaryDisplay(ConfigStore config, PcMouse pcMouse, ISecondaryDisplayHost host, ILogger<SecondaryDisplay> log)
    {
        _config = config;
        _pcMouse = pcMouse;
        _host = host;
        _log = log;
    }

    public void SetHotkeyAvailable(bool available)
    {
        lock (_stateGate) _hotkeyAvailable = available;
    }

    public object PhoneState()
    {
        var cfg = SecondaryDisplayLogic.NormalizeConfig(_config.Get().SecondaryDisplay);
        var caps = _host.ProbeCapabilities();
        lock (_stateGate)
        {
            var srcW = _targetDisplay?.Bounds.Width ?? 0;
            var srcH = _targetDisplay?.Bounds.Height ?? 0;
            return new
            {
                active = _active,
                available = caps.Supported,
                mode = _active ? (_actualMode == SecondaryDisplayMode.Mirror ? "mirror" : "extend") : cfg.Mode,
                width = _videoWidth > 0 ? _videoWidth : srcW,
                height = _videoHeight > 0 ? _videoHeight : srcH,
                srcWidth = srcW,
                srcHeight = srcH,
                touchInput = cfg.TouchInput,
                codec = _activeCodec == SecondaryDisplayWireCodec.Mjpeg ? "mjpeg" : "h264",
                error = _lastError,
            };
        }
    }

    public object Status()
    {
        var cfg = SecondaryDisplayLogic.NormalizeConfig(_config.Get().SecondaryDisplay);
        var caps = _host.ProbeCapabilities();
        lock (_stateGate)
        {
            return new
            {
                active = _active,
                starting = _starting,
                supported = caps.Supported,
                mode = cfg.Mode,
                actualMode = _actualMode == SecondaryDisplayMode.Mirror ? "mirror" : "extend",
                resolution = cfg.Resolution,
                position = cfg.Position,
                fps = cfg.Fps,
                bitrateKbps = cfg.BitrateKbps,
                touchInput = cfg.TouchInput,
                codec = cfg.Codec,
                activeCodec = _activeCodec == SecondaryDisplayWireCodec.Mjpeg ? "mjpeg" : "h264",
                encoder = _activeEncoder ?? caps.PreferredEncoder,
                width = _videoWidth,
                height = _videoHeight,
                srcWidth = _targetDisplay?.Bounds.Width ?? 0,
                srcHeight = _targetDisplay?.Bounds.Height ?? 0,
                monitorName = _targetDisplay?.DeviceName,
                vddAvailable = caps.VddAvailable,
                vddVersion = caps.VddVersion,
                vddActive = _vddSession is not null,
                custom1024x600Installed = caps.Custom1024x600Installed,
                ffmpegAvailable = caps.FfmpegAvailable,
                clients = _subscribers.Count,
                framesSent = Interlocked.Read(ref _framesSent),
                bytesPerSec = Interlocked.Read(ref _bytesPerSec),
                hotkeyAvailable = _hotkeyAvailable,
                lastError = _lastError,
            };
        }
    }

    public async Task<SecondaryDisplayStartResult> ToggleAsync(CancellationToken ct = default)
    {
        if (Active)
        {
            Stop("toggle");
            return new SecondaryDisplayStartResult(true);
        }
        return await StartAsync(null, ct);
    }

    public async Task<SecondaryDisplayStartResult> StartAsync(string? modeOverride = null, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            if (_disposed) return new SecondaryDisplayStartResult(false, "Agent is shutting down.");

            var cfg = SecondaryDisplayLogic.NormalizeConfig(_config.Get().SecondaryDisplay);
            var reqMode = SecondaryDisplayLogic.ParseMode(modeOverride ?? cfg.Mode);
            var position = SecondaryDisplayLogic.ParsePosition(cfg.Position);

            if (_active)
            {
                if (reqMode == _requestedMode && position == _position)
                    return new SecondaryDisplayStartResult(true);
                StopCore("reconfigure");
            }

            var caps = _host.ProbeCapabilities();
            if (!caps.Supported)
                return SetError("Secondary display is currently supported on Windows only.");

            lock (_stateGate)
            {
                _starting = true;
                _lastError = null;
            }

            var before = _host.EnumerateDisplays();
            var primary = before.FirstOrDefault(d => d.IsPrimary);
            if (primary.Bounds.IsEmpty)
                primary = before.FirstOrDefault();
            if (primary.Bounds.IsEmpty)
                return SetError("No active Windows display was found.");

            IDisposable? vdd = null;
            var vddIndex = -1;
            var actualMode = reqMode;
            DisplayDeviceSnapshot target = primary;

            if (reqMode == SecondaryDisplayMode.Extend)
            {
                if (caps.VddAvailable)
                {
                    vdd = _host.AttachVirtualDisplay(out vddIndex, out var vddErr);
                    if (vdd is null)
                    {
                        _log.LogWarning("Parsec VDD attach failed: {Error}", vddErr);
                        return SetError(vddErr ?? "Could not attach Parsec Virtual Display.");
                    }

                    var attached = await WaitForNewDisplayAsync(before, ct);
                    if (attached is null)
                    {
                        vdd.Dispose();
                        return SetError("Windows did not enumerate the virtual display in time.");
                    }

                    var (reqW, reqH) = SecondaryDisplayLogic.RequestedSize(cfg.Resolution, 1024, 600);
                    var configured = _host.ConfigureDisplay(attached.Value.DeviceName, reqW, reqH, 60, primary.Bounds, position);
                    target = configured ?? attached.Value;
                    _log.LogInformation("Secondary display attached via Parsec VDD (index {Index}): {Name} {W}x{H} at ({X},{Y})",
                        vddIndex, target.DeviceName, target.Bounds.Width, target.Bounds.Height, target.Bounds.Left, target.Bounds.Top);
                }
                else
                {
                    var existingSecondary = before.FirstOrDefault(d => !d.IsPrimary && !d.Bounds.IsEmpty);
                    if (!existingSecondary.Bounds.IsEmpty)
                    {
                        target = existingSecondary;
                        _log.LogInformation("Secondary display using existing monitor {Name} {W}x{H}",
                            target.DeviceName, target.Bounds.Width, target.Bounds.Height);
                    }
                    else
                    {
                        actualMode = SecondaryDisplayMode.Mirror;
                        target = primary;
                        _log.LogWarning("Parsec VDD is not installed and no second monitor exists; falling back to Mirror mode.");
                    }
                }
            }
            else
            {
                actualMode = SecondaryDisplayMode.Mirror;
                target = primary;
                _log.LogInformation("Secondary display started in Mirror mode on {Name} {W}x{H}",
                    target.DeviceName, target.Bounds.Width, target.Bounds.Height);
            }

            var sessionCts = new CancellationTokenSource();
            var preferredCodec = ResolveWireCodec(cfg.Codec, null, caps.FfmpegAvailable);
            var (outW, outH) = SecondaryDisplayLogic.FitOutputSize(target.Bounds.Width, target.Bounds.Height, 1024, 600);

            lock (_stateGate)
            {
                _vddSession = vdd;
                _vddIndex = vddIndex;
                _sessionCts = sessionCts;
                _requestedMode = reqMode;
                _actualMode = actualMode;
                _position = position;
                _targetDisplay = target;
                _videoWidth = outW;
                _videoHeight = outH;
                _activeCodec = preferredCodec;
                _activeEncoder = caps.PreferredEncoder;
                _lastCodecConfig = null;
                _lastError = null;
                _starting = false;
                _active = true;
                Interlocked.Exchange(ref _framesSent, 0);
                Interlocked.Exchange(ref _bytesWindow, 0);
                Interlocked.Exchange(ref _bytesPerSec, 0);
                _lastRateTick = Stopwatch.GetTimestamp();
            }

            _pcMouse.SetSuspended(true);
            ScheduleIdleStop(InitialConnectGrace);
            NotifyChanged();
            return new SecondaryDisplayStartResult(true);
        }
        catch (OperationCanceledException)
        {
            lock (_stateGate) _starting = false;
            return new SecondaryDisplayStartResult(false, "Cancelled.");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Secondary display failed to start");
            return SetError(ex.Message);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public void Stop(string reason = "user")
    {
        _lifecycleGate.Wait();
        try { StopCore(reason); }
        finally { _lifecycleGate.Release(); }
    }

    /// <summary>Re-applies settings saved while a session is already running.</summary>
    public async Task ApplySettingsAsync(CancellationToken ct = default)
    {
        if (!Active) return;
        await StartAsync(null, ct);
    }

    public bool HandleInput(SecondaryDisplayInputEvent input)
    {
        var cfg = SecondaryDisplayLogic.NormalizeConfig(_config.Get().SecondaryDisplay);
        if (!cfg.TouchInput) return false;

        DisplayDeviceSnapshot? target;
        lock (_stateGate)
        {
            if (!_active || _targetDisplay is null) return false;
            target = _targetDisplay;
        }

        // Refresh monitor bounds in case Windows repositioned monitors.
        var current = _host.EnumerateDisplays()
            .FirstOrDefault(d => d.DeviceName.Equals(target.Value.DeviceName, StringComparison.OrdinalIgnoreCase));
        var bounds = current.Bounds.IsEmpty ? target.Value.Bounds : current.Bounds;
        var desktop = _host.VirtualDesktopBounds();
        if (desktop.IsEmpty) desktop = bounds;
        _host.InjectInput(input, bounds, desktop);
        return true;
    }

    public async Task StreamAsync(HttpContext context, CancellationToken appStopping)
    {
        if (!Active)
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            return;
        }

        var maxW = int.TryParse(context.Request.Query["width"], out var qw) && qw is >= 160 and <= 3840 ? qw : 1024;
        var maxH = int.TryParse(context.Request.Query["height"], out var qh) && qh is >= 120 and <= 2160 ? qh : 600;
        var reqCodec = context.Request.Query["codec"].ToString();

        var cfg = SecondaryDisplayLogic.NormalizeConfig(_config.Get().SecondaryDisplay);
        var caps = _host.ProbeCapabilities();
        var wireCodec = ResolveWireCodec(cfg.Codec, reqCodec, caps.FfmpegAvailable);

        DisplayDeviceSnapshot target;
        CancellationToken sessionToken;
        lock (_stateGate)
        {
            if (!_active || _targetDisplay is null || _sessionCts is null)
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                return;
            }
            target = _targetDisplay.Value;
            sessionToken = _sessionCts.Token;
        }

        var (outW, outH) = SecondaryDisplayLogic.FitOutputSize(target.Bounds.Width, target.Bounds.Height, maxW, maxH);
        var channel = Channel.CreateBounded<SecondaryDisplayFrame>(new BoundedChannelOptions(6)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        var subscriber = new StreamSubscriber(channel, maxW, maxH, wireCodec);

        byte[]? cachedConfig;
        bool needCaptureStart;
        lock (_stateGate)
        {
            if (!_active || _sessionCts is null || _sessionCts.IsCancellationRequested)
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                return;
            }
            CancelIdleStopLocked();
            _subscribers.Add(subscriber);
            needCaptureStart = _captureTask is null || _captureTask.IsCompleted ||
                _videoWidth != outW || _videoHeight != outH || _activeCodec != wireCodec;
            if (needCaptureStart)
            {
                _videoWidth = outW;
                _videoHeight = outH;
                _activeCodec = wireCodec;
                _lastCodecConfig = null;
            }
            cachedConfig = _lastCodecConfig;
        }

        if (needCaptureStart)
            StartCaptureLoop(target, outW, outH, cfg.Fps, cfg.BitrateKbps, wireCodec, caps.PreferredEncoder);

        context.Response.ContentType = "application/octet-stream";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, appStopping, sessionToken);
        var ct = linked.Token;
        var headerBuf = new byte[SecondaryDisplayLogic.PacketHeaderBytes];

        try
        {
            var streamHeader = SecondaryDisplayLogic.BuildStreamHeader(wireCodec, outW, outH, target.Bounds.Width, target.Bounds.Height);
            await context.Response.Body.WriteAsync(streamHeader, ct);
            await context.Response.Body.FlushAsync(ct);

            if (cachedConfig is { Length: > 0 })
            {
                SecondaryDisplayLogic.WritePacketHeader(headerBuf, SecondaryDisplayPacketType.CodecConfig, true, 0, cachedConfig.Length);
                await context.Response.Body.WriteAsync(headerBuf, ct);
                await context.Response.Body.WriteAsync(cachedConfig, ct);
                await context.Response.Body.FlushAsync(ct);
            }

            while (!ct.IsCancellationRequested)
            {
                using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                pingCts.CancelAfter(TimeSpan.FromSeconds(2));
                bool hasItem;
                try
                {
                    hasItem = await channel.Reader.WaitToReadAsync(pingCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    SecondaryDisplayLogic.WritePacketHeader(headerBuf, SecondaryDisplayPacketType.Ping, false, 0, 0);
                    await context.Response.Body.WriteAsync(headerBuf, ct);
                    await context.Response.Body.FlushAsync(ct);
                    continue;
                }
                if (!hasItem) break;

                while (channel.Reader.TryRead(out var frame))
                {
                    SecondaryDisplayLogic.WritePacketHeader(headerBuf, frame.Type, frame.Keyframe, frame.TimestampUs, frame.Payload.Length);
                    await context.Response.Body.WriteAsync(headerBuf, ct);
                    if (frame.Payload.Length > 0)
                        await context.Response.Body.WriteAsync(frame.Payload, ct);
                    await context.Response.Body.FlushAsync(ct);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        finally
        {
            bool noClientsLeft;
            lock (_stateGate)
            {
                _subscribers.Remove(subscriber);
                noClientsLeft = _active && _subscribers.Count == 0;
                if (noClientsLeft)
                    StopCaptureLocked();
            }
            if (noClientsLeft)
                ScheduleIdleStop(ReconnectGrace);
        }
    }

    private void StartCaptureLoop(
        DisplayDeviceSnapshot target, int outW, int outH, int fps, int bitrateKbps,
        SecondaryDisplayWireCodec codec, string? encoder)
    {
        CancellationTokenSource cts;
        int gen;
        lock (_stateGate)
        {
            StopCaptureLocked();
            if (!_active || _sessionCts is null || _sessionCts.IsCancellationRequested) return;
            cts = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token);
            _captureCts = cts;
            gen = ++_captureGeneration;
            _activeEncoder = codec == SecondaryDisplayWireCodec.H264 ? encoder : "gdi-jpeg";
        }

        _captureTask = Task.Run(async () =>
        {
            try
            {
                await _host.RunCaptureAsync(
                    target.Bounds,
                    outW,
                    outH,
                    fps,
                    bitrateKbps,
                    codec,
                    encoder,
                    frame =>
                    {
                        BroadcastFrame(gen, frame);
                        return Task.CompletedTask;
                    },
                    err =>
                    {
                        lock (_stateGate)
                        {
                            if (gen == _captureGeneration) _lastError = err;
                        }
                        _log.LogWarning("Secondary display capture warning: {Error}", err);
                    },
                    cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                lock (_stateGate)
                {
                    if (gen == _captureGeneration) _lastError = ex.Message;
                }
                _log.LogWarning(ex, "Secondary display capture stopped unexpectedly");
            }
        });
    }

    private void BroadcastFrame(int gen, SecondaryDisplayFrame frame)
    {
        StreamSubscriber[] targets;
        lock (_stateGate)
        {
            if (!_active || gen != _captureGeneration) return;
            if (frame.Type == SecondaryDisplayPacketType.CodecConfig)
                _lastCodecConfig = frame.Payload;
            if (_subscribers.Count == 0) return;
            targets = [.. _subscribers];
        }

        if (frame.Type == SecondaryDisplayPacketType.Frame)
        {
            Interlocked.Increment(ref _framesSent);
            var bytes = Interlocked.Add(ref _bytesWindow, frame.Payload.Length);
            var now = Stopwatch.GetTimestamp();
            var elapsed = Stopwatch.GetElapsedTime(_lastRateTick, now).TotalSeconds;
            if (elapsed >= 1.0)
            {
                Interlocked.Exchange(ref _bytesPerSec, (long)(bytes / elapsed));
                Interlocked.Exchange(ref _bytesWindow, 0);
                _lastRateTick = now;
            }
        }

        foreach (var sub in targets)
            sub.Channel.Writer.TryWrite(frame);
    }

    private void StopCore(string reason)
    {
        IDisposable? vdd;
        CancellationTokenSource? sessionCts;
        StreamSubscriber[] subs;
        bool wasActive;

        lock (_stateGate)
        {
            wasActive = _active || _vddSession is not null;
            _active = false;
            _starting = false;
            CancelIdleStopLocked();
            StopCaptureLocked();
            sessionCts = _sessionCts;
            _sessionCts = null;
            vdd = _vddSession;
            _vddSession = null;
            _vddIndex = -1;
            _targetDisplay = null;
            _lastCodecConfig = null;
            subs = [.. _subscribers];
            _subscribers.Clear();
        }

        foreach (var s in subs) s.Channel.Writer.TryComplete();
        try { sessionCts?.Cancel(); } catch { }
        try { sessionCts?.Dispose(); } catch { }
        try { vdd?.Dispose(); } catch (Exception ex) { _log.LogWarning(ex, "Failed to remove Parsec virtual display"); }

        _pcMouse.SetSuspended(false);

        if (wasActive)
        {
            _log.LogInformation("Secondary display stopped ({Reason})", reason);
            NotifyChanged();
        }
    }

    private void StopCaptureLocked()
    {
        _captureGeneration++;
        var cts = _captureCts;
        _captureCts = null;
        _captureTask = null;
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    private void ScheduleIdleStop(TimeSpan grace)
    {
        if (grace <= TimeSpan.Zero) return;
        CancellationTokenSource cts;
        lock (_stateGate)
        {
            CancelIdleStopLocked();
            if (!_active || _subscribers.Count > 0) return;
            cts = new CancellationTokenSource();
            _idleStopCts = cts;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(grace, cts.Token);
                bool shouldStop;
                lock (_stateGate) shouldStop = _active && _subscribers.Count == 0 && ReferenceEquals(_idleStopCts, cts);
                if (shouldStop) Stop("client-disconnected");
            }
            catch (OperationCanceledException) { }
        });
    }

    private void CancelIdleStopLocked()
    {
        var cts = _idleStopCts;
        _idleStopCts = null;
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    private async Task<DisplayDeviceSnapshot?> WaitForNewDisplayAsync(IReadOnlyList<DisplayDeviceSnapshot> before, CancellationToken ct)
    {
        var existing = new HashSet<string>(before.Select(d => d.DeviceName), StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < 35; i++)
        {
            var current = _host.EnumerateDisplays();
            var added = current.FirstOrDefault(d => !existing.Contains(d.DeviceName) && !d.Bounds.IsEmpty);
            if (!added.Bounds.IsEmpty) return added;
            await Task.Delay(100, ct);
        }
        return null;
    }

    private static SecondaryDisplayWireCodec ResolveWireCodec(string configured, string? requested, bool ffmpegAvailable)
    {
        var pref = string.IsNullOrWhiteSpace(requested) || requested.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? SecondaryDisplayLogic.ParseCodec(configured)
            : SecondaryDisplayLogic.ParseCodec(requested);
        if (pref == SecondaryDisplayCodec.Mjpeg) return SecondaryDisplayWireCodec.Mjpeg;
        return ffmpegAvailable ? SecondaryDisplayWireCodec.H264 : SecondaryDisplayWireCodec.Mjpeg;
    }

    private SecondaryDisplayStartResult SetError(string message)
    {
        lock (_stateGate)
        {
            _starting = false;
            _lastError = message;
        }
        NotifyChanged();
        return new SecondaryDisplayStartResult(false, message);
    }

    private void NotifyChanged()
    {
        StateSignal.Poke();
        try { StateChanged?.Invoke(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop("dispose");
        _lifecycleGate.Dispose();
    }
}
