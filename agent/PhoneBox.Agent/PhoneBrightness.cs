namespace PhoneBox.Agent;

internal interface IPhoneBrightnessBridge
{
    bool Connected { get; }
    Task ApplySystemBrightnessAsync(int? percent, CancellationToken ct);
    Task<int?> ReadSystemBrightnessAsync(CancellationToken ct);
}

internal sealed class AdbPhoneBrightnessBridge(AdbReverse adb, ConfigStore cfg) : IPhoneBrightnessBridge
{
    public bool Connected => adb.Connected;

    public async Task ApplySystemBrightnessAsync(int? percent, CancellationToken ct)
    {
        if (percent is not { } p) return;
        var adbExe = AdbReverse.FindAdb(cfg.Get().AdbPath);
        if (adbExe is null) return;
        var raw = PhoneBrightness.PercentToAndroid255(p);
        foreach (var serial in adb.DeviceList)
        {
            try
            {
                await AdbReverse.Adb(adbExe,
                    ["-s", serial, "shell", $"settings put system screen_brightness_mode 0; settings put system screen_brightness {raw}"],
                    ct, anyExit: true);
            }
            catch { }
        }
    }

    public async Task<int?> ReadSystemBrightnessAsync(CancellationToken ct)
    {
        var adbExe = AdbReverse.FindAdb(cfg.Get().AdbPath);
        var serial = adb.DeviceList.FirstOrDefault();
        if (adbExe is null || serial is null) return null;
        try
        {
            var output = await AdbReverse.Adb(adbExe, ["-s", serial, "shell", "settings get system screen_brightness"], ct, anyExit: true);
            if (int.TryParse(output.Trim(), out var raw) && raw is >= 0 and <= 255)
                return PhoneBrightness.Android255ToPercent(raw);
        }
        catch { }
        return null;
    }
}

public sealed class PhoneBrightnessRequest
{
    public int? Level { get; set; }
    public bool Reset { get; set; }
    public string? Op { get; set; }
    public int? Step { get; set; }
}

/// <summary>
/// Controls the connected Android panel's screen brightness both immediately in the PhoneBox window (via SSE state)
/// and at Android system level over ADB (coalesced so dragging a slider stays smooth without spawning overlapping adb
/// calls). A null level hands brightness back to Android's system / auto-brightness setting.
/// </summary>
public sealed class PhoneBrightness : IDisposable
{
    private readonly ConfigStore _config;
    private readonly IPhoneBrightnessBridge _bridge;
    private readonly ILogger<PhoneBrightness> _log;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _cts = new();

    private int? _level;
    private int? _systemLevel;
    private bool _adbPending;
    private bool _adbWorkerRunning;
    private int? _pendingAdbLevel;
    private long _lastReadTick;
    private bool _disposed;

    public int? Level { get { lock (_gate) return _level; } }
    public int? SystemLevel { get { lock (_gate) return _systemLevel; } }
    public event Action? Changed;

    public PhoneBrightness(ConfigStore config, AdbReverse adb, ILogger<PhoneBrightness> log)
        : this(config, new AdbPhoneBrightnessBridge(adb, config), log)
    {
        adb.StateChanged += OnUsbStateChanged;
    }

    internal PhoneBrightness(ConfigStore config, IPhoneBrightnessBridge bridge, ILogger<PhoneBrightness> log)
    {
        _config = config;
        _bridge = bridge;
        _log = log;
        _level = ClampNullable(config.Get().Display.Brightness);
    }

    public static int PercentToAndroid255(int percent) =>
        Math.Clamp((int)Math.Round(Math.Clamp(percent, 1, 100) * 255.0 / 100.0), 1, 255);

    public static int Android255ToPercent(int raw255) =>
        Math.Clamp((int)Math.Round(Math.Clamp(raw255, 0, 255) * 100.0 / 255.0), 1, 100);

    public static int? ClampNullable(int? percent) =>
        percent is { } v ? Math.Clamp(v, 1, 100) : null;

    public static int ComputeStep(int? current, int? systemLevel, int delta) =>
        Math.Clamp((current ?? systemLevel ?? 50) + delta, 1, 100);

    public static bool TryParseLevel(string? raw, out int? level)
    {
        level = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var text = raw.Trim().ToLowerInvariant();
        if (text is "auto" or "system" or "default" or "none" or "-1")
        {
            level = null;
            return true;
        }
        if (text.EndsWith('%')) text = text[..^1].Trim();
        if (int.TryParse(text, out var num))
        {
            if (num < 0) { level = null; return true; }
            level = Math.Clamp(num, 1, 100);
            return true;
        }
        return false;
    }

    public object PhoneState()
    {
        lock (_gate)
        {
            return new
            {
                level = _level,
                systemLevel = _systemLevel,
            };
        }
    }

    public object Status()
    {
        lock (_gate)
        {
            return new
            {
                level = _level,
                systemLevel = _systemLevel,
                effective = _level ?? _systemLevel,
                connected = _bridge.Connected,
                version = _config.VersionText,
            };
        }
    }

    public void Set(int? level, bool persist = true)
    {
        var normalized = ClampNullable(level);
        lock (_gate)
        {
            if (_disposed) return;
            _level = normalized;
            if (normalized is { } v) _systemLevel = v;
        }
        if (persist) _config.UpdateDisplayBrightness(normalized);
        if (normalized is { } target) QueueAdbWrite(target);
        Notify();
    }

    public void Step(int delta, bool persist = true)
    {
        int next;
        lock (_gate) next = ComputeStep(_level, _systemLevel, delta);
        Set(next, persist);
    }

    /// <summary>Applies a shortcut command argument: "up", "down", "+10", "-10", "auto", or "1..100".</summary>
    public void ApplyCommand(string? arg)
    {
        var text = (arg ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(text) || text == "up") { Step(10); return; }
        if (text == "down") { Step(-10); return; }
        if ((text.StartsWith('+') || text.StartsWith('-')) && int.TryParse(text.TrimEnd('%'), out var delta) && delta != 0)
        {
            Step(delta);
            return;
        }
        if (TryParseLevel(text, out var level))
        {
            Set(level);
            return;
        }
        throw new InvalidOperationException($"unknown brightness value \"{arg}\" (use 1–100, up, down, or auto)");
    }

    public void SyncFromConfig()
    {
        var next = ClampNullable(_config.Get().Display.Brightness);
        bool changed;
        lock (_gate)
        {
            changed = _level != next;
            _level = next;
            if (next is { } v) _systemLevel = v;
        }
        if (next is { } target) QueueAdbWrite(target);
        if (changed) Notify();
    }

    public async Task RefreshSystemAsync(bool force = false, CancellationToken ct = default)
    {
        if (!_bridge.Connected) return;
        var now = Environment.TickCount64;
        lock (_gate)
        {
            if (_disposed) return;
            if (!force && _lastReadTick != 0 && now - _lastReadTick < 30_000) return;
            _lastReadTick = now;
        }
        var current = await _bridge.ReadSystemBrightnessAsync(ct);
        if (current is { } pct)
        {
            lock (_gate) _systemLevel = pct;
            Notify();
        }
    }

    private void OnUsbStateChanged()
    {
        if (!_bridge.Connected) return;
        int? target;
        lock (_gate) target = _level;
        if (target is { } v) QueueAdbWrite(v);
        else _ = RefreshSystemAsync(force: true, _cts.Token);
    }

    private void QueueAdbWrite(int percent)
    {
        bool startWorker = false;
        lock (_gate)
        {
            if (_disposed || !_bridge.Connected) return;
            _pendingAdbLevel = percent;
            _adbPending = true;
            if (!_adbWorkerRunning)
            {
                _adbWorkerRunning = true;
                startWorker = true;
            }
        }
        if (startWorker) _ = RunAdbWorkerAsync();
    }

    private async Task RunAdbWorkerAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int? target;
                lock (_gate)
                {
                    if (!_adbPending)
                    {
                        _adbWorkerRunning = false;
                        return;
                    }
                    target = _pendingAdbLevel;
                    _adbPending = false;
                }
                if (target is { } p)
                {
                    try { await _bridge.ApplySystemBrightnessAsync(p, _cts.Token); }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { _log.LogDebug(ex, "ADB brightness sync failed"); }
                }
                // Brief coalesce pause so rapid slider drags issue only the latest ADB write.
                try { await Task.Delay(80, _cts.Token); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            lock (_gate) _adbWorkerRunning = false;
        }
    }

    private void Notify()
    {
        StateSignal.Poke();
        try { Changed?.Invoke(); } catch { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try { _cts.Cancel(); } catch { }
        _cts.Dispose();
    }
}
