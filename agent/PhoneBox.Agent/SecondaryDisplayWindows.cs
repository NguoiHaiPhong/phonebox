using System.Diagnostics;
using System.Runtime.InteropServices;
#if WINDOWS
using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.Win32;
#endif

namespace PhoneBox.Agent;

internal readonly record struct DisplayDeviceSnapshot(
    string DeviceName,
    string DeviceString,
    bool IsPrimary,
    SecondaryDisplayRect Bounds,
    int RefreshRate);

internal readonly record struct SecondaryDisplayCapabilities(
    bool Supported,
    bool VddAvailable,
    string? VddVersion,
    bool Custom1024x600Installed,
    bool FfmpegAvailable,
    string? FfmpegPath,
    string? PreferredEncoder);

internal interface ISecondaryDisplayHost
{
    SecondaryDisplayCapabilities ProbeCapabilities();
    IDisposable? AttachVirtualDisplay(out int index, out string? error);
    IReadOnlyList<DisplayDeviceSnapshot> EnumerateDisplays();
    DisplayDeviceSnapshot? ConfigureDisplay(string deviceName, int width, int height, int hz, SecondaryDisplayRect primary, SecondaryDisplayPosition position);
    SecondaryDisplayRect VirtualDesktopBounds();
    void InjectInput(SecondaryDisplayInputEvent input, SecondaryDisplayRect targetMonitor, SecondaryDisplayRect virtualDesktop);
    Task RunCaptureAsync(
        SecondaryDisplayRect monitorBounds,
        int outWidth,
        int outHeight,
        int fps,
        int bitrateKbps,
        SecondaryDisplayWireCodec codec,
        string? encoder,
        Func<SecondaryDisplayFrame, Task> onFrame,
        Action<string> onError,
        CancellationToken ct);
}

#if !WINDOWS
internal sealed class SecondaryDisplayHost : ISecondaryDisplayHost
{
    public SecondaryDisplayCapabilities ProbeCapabilities() =>
        new(false, false, null, false, false, null, null);
    public IDisposable? AttachVirtualDisplay(out int index, out string? error)
    {
        index = -1;
        error = "Secondary display is currently supported on Windows only.";
        return null;
    }
    public IReadOnlyList<DisplayDeviceSnapshot> EnumerateDisplays() => [];
    public DisplayDeviceSnapshot? ConfigureDisplay(string deviceName, int width, int height, int hz, SecondaryDisplayRect primary, SecondaryDisplayPosition position) => null;
    public SecondaryDisplayRect VirtualDesktopBounds() => default;
    public void InjectInput(SecondaryDisplayInputEvent input, SecondaryDisplayRect targetMonitor, SecondaryDisplayRect virtualDesktop) { }
    public Task RunCaptureAsync(SecondaryDisplayRect monitorBounds, int outWidth, int outHeight, int fps, int bitrateKbps,
        SecondaryDisplayWireCodec codec, string? encoder, Func<SecondaryDisplayFrame, Task> onFrame, Action<string> onError, CancellationToken ct) =>
        Task.CompletedTask;
}
#else

internal sealed class SecondaryDisplayHost : ISecondaryDisplayHost
{
    private readonly Lock _probeGate = new();
    private string? _cachedFfmpegPath;
    private bool _ffmpegLookedUp;
    private string? _cachedEncoder;
    private bool _encoderProbed;

    public SecondaryDisplayCapabilities ProbeCapabilities()
    {
        var vddVersion = ParsecVdd.QueryVersion();
        var vddAvailable = vddVersion is not null;
        var custom1024 = vddAvailable && ParsecVdd.HasCustomResolution(1024, 600);
        var ffmpegPath = FindFfmpeg();
        var encoder = ffmpegPath is not null ? ProbeBestEncoder(ffmpegPath) : null;
        return new SecondaryDisplayCapabilities(
            Supported: true,
            VddAvailable: vddAvailable,
            VddVersion: vddVersion,
            Custom1024x600Installed: custom1024,
            FfmpegAvailable: ffmpegPath is not null && encoder is not null,
            FfmpegPath: ffmpegPath,
            PreferredEncoder: encoder);
    }

    public IDisposable? AttachVirtualDisplay(out int index, out string? error) =>
        ParsecVdd.Attach(out index, out error);

    public IReadOnlyList<DisplayDeviceSnapshot> EnumerateDisplays() =>
        WindowsDisplayLayout.Enumerate();

    public DisplayDeviceSnapshot? ConfigureDisplay(
        string deviceName, int width, int height, int hz, SecondaryDisplayRect primary, SecondaryDisplayPosition position) =>
        WindowsDisplayLayout.Configure(deviceName, width, height, hz, primary, position);

    public SecondaryDisplayRect VirtualDesktopBounds() =>
        WindowsDisplayLayout.VirtualDesktopBounds();

    public void InjectInput(SecondaryDisplayInputEvent input, SecondaryDisplayRect targetMonitor, SecondaryDisplayRect virtualDesktop) =>
        WindowsAbsoluteInput.Send(input, targetMonitor, virtualDesktop);

    public async Task RunCaptureAsync(
        SecondaryDisplayRect monitorBounds,
        int outWidth,
        int outHeight,
        int fps,
        int bitrateKbps,
        SecondaryDisplayWireCodec codec,
        string? encoder,
        Func<SecondaryDisplayFrame, Task> onFrame,
        Action<string> onError,
        CancellationToken ct)
    {
        if (codec == SecondaryDisplayWireCodec.H264)
        {
            var ffmpeg = FindFfmpeg();
            var resolvedEncoder = encoder ?? (ffmpeg is not null ? ProbeBestEncoder(ffmpeg) : null);
            if (ffmpeg is not null && resolvedEncoder is not null)
            {
                await RunFfmpegH264Async(ffmpeg, resolvedEncoder, monitorBounds, outWidth, outHeight, fps, bitrateKbps, onFrame, onError, ct);
                return;
            }
            onError("FFmpeg H.264 encoder is unavailable; falling back to MJPEG.");
        }

        await RunGdiMjpegAsync(monitorBounds, outWidth, outHeight, fps, onFrame, onError, ct);
    }

    private string? FindFfmpeg()
    {
        lock (_probeGate)
        {
            if (_ffmpegLookedUp) return _cachedFfmpegPath;
            _ffmpegLookedUp = true;
            _cachedFfmpegPath = LocateFfmpegBinary();
            return _cachedFfmpegPath;
        }
    }

    private static string? LocateFfmpegBinary()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(beside)) return beside;

        var envPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }

        // WinGet installs Gyan.FFmpeg under %LOCALAPPDATA%\Microsoft\WinGet\Packages even if PATH has not refreshed.
        var wingetRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(wingetRoot))
        {
            try
            {
                foreach (var pkg in Directory.EnumerateDirectories(wingetRoot, "*FFmpeg*"))
                {
                    foreach (var exe in Directory.EnumerateFiles(pkg, "ffmpeg.exe", SearchOption.AllDirectories))
                        return exe;
                }
            }
            catch { }
        }

        return null;
    }

    private string? ProbeBestEncoder(string ffmpegPath)
    {
        lock (_probeGate)
        {
            if (_encoderProbed) return _cachedEncoder;
            _encoderProbed = true;
            // Prefer ultra-low-latency NVENC when compatible with the GPU driver; otherwise libx264 ultrafast zerolatency
            // (single-slice Baseline, ~1.5 ms/frame at 1024x600 and universally compatible with Android 5 MediaCodec),
            // then Windows Media Foundation H.264.
            var candidates = new (string Name, string ProbeArgs)[]
            {
                ("h264_nvenc", "-hide_banner -loglevel error -f lavfi -i testsrc=size=320x240:rate=30 -pix_fmt nv12 -c:v h264_nvenc -profile:v baseline -preset p1 -tune ull -bf 0 -frames:v 1 -f flv NUL"),
                ("libx264", "-hide_banner -loglevel error -f lavfi -i testsrc=size=320x240:rate=30 -pix_fmt yuv420p -c:v libx264 -profile:v baseline -level 3.1 -preset ultrafast -tune zerolatency -bf 0 -frames:v 1 -f flv NUL"),
                ("h264_mf", "-hide_banner -loglevel error -f lavfi -i testsrc=size=320x240:rate=30 -pix_fmt nv12 -c:v h264_mf -frames:v 1 -f flv NUL"),
            };

            foreach (var (name, args) in candidates)
            {
                if (ProbeCommandSucceeds(ffmpegPath, args, 4000))
                {
                    _cachedEncoder = name;
                    break;
                }
            }
            return _cachedEncoder;
        }
    }

    private static bool ProbeCommandSucceeds(string exe, string args, int timeoutMs)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p is null) return false;
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    internal static string BuildFfmpegArguments(
        string encoder, SecondaryDisplayRect bounds, int outWidth, int outHeight, int fps, int bitrateKbps)
    {
        var gop = Math.Max(fps, Math.Min(fps * 2, 60));
        var maxRate = (int)Math.Round(bitrateKbps * 1.5);
        var bufSize = Math.Max(500, bitrateKbps / 2);
        var scaleFilter = bounds.Width == outWidth && bounds.Height == outHeight
            ? ""
            : $"scale={outWidth}:{outHeight}:flags=bilinear,";

        var encArgs = encoder switch
        {
            "h264_nvenc" =>
                $"-vf \"{scaleFilter}format=nv12\" -c:v h264_nvenc -profile:v baseline -preset p1 -tune ull -zerolatency 1 -rc cbr -b:v {bitrateKbps}k -maxrate {maxRate}k -bufsize {bufSize}k -g {gop} -bf 0 -forced-idr 1",
            "h264_mf" =>
                $"-vf \"{scaleFilter}format=nv12\" -c:v h264_mf -rate_control cbr -b:v {bitrateKbps}k -g {gop}",
            _ =>
                $"-vf \"{scaleFilter}format=yuv420p\" -c:v libx264 -profile:v baseline -level 3.1 -preset ultrafast -tune zerolatency -b:v {bitrateKbps}k -maxrate {maxRate}k -bufsize {bufSize}k -g {gop} -keyint_min {fps} -bf 0 -x264-params slices=1:intra-refresh=0",
        };

        return $"-hide_banner -loglevel warning -fflags nobuffer -flags low_delay " +
               $"-f gdigrab -framerate {fps} -draw_mouse 1 -offset_x {bounds.Left} -offset_y {bounds.Top} " +
               $"-video_size {bounds.Width}x{bounds.Height} -i desktop " +
               $"{encArgs} -f flv -flvflags no_duration_filesize -flush_packets 1 pipe:1";
    }

    private static async Task RunFfmpegH264Async(
        string ffmpegPath,
        string encoder,
        SecondaryDisplayRect bounds,
        int outWidth,
        int outHeight,
        int fps,
        int bitrateKbps,
        Func<SecondaryDisplayFrame, Task> onFrame,
        Action<string> onError,
        CancellationToken ct)
    {
        var args = BuildFfmpegArguments(encoder, bounds, outWidth, outHeight, fps, bitrateKbps);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };

        if (!process.Start())
        {
            onError("Failed to start FFmpeg screen capture.");
            return;
        }

        var lastStderr = "";
        var stderrTask = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardError.ReadLineAsync() is { } line)
                {
                    if (!string.IsNullOrWhiteSpace(line)) lastStderr = line.Trim();
                }
            }
            catch { }
        });

        using var killReg = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        try
        {
            await FlvAvcDemuxer.ReadAsync(process.StandardOutput.BaseStream, onFrame, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
                onError(string.IsNullOrEmpty(lastStderr) ? ex.Message : lastStderr);
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            try { await stderrTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
            if (!ct.IsCancellationRequested && !string.IsNullOrEmpty(lastStderr))
                onError(lastStderr);
        }
    }

    private static async Task RunGdiMjpegAsync(
        SecondaryDisplayRect bounds,
        int outWidth,
        int outHeight,
        int fps,
        Func<SecondaryDisplayFrame, Task> onFrame,
        Action<string> onError,
        CancellationToken ct)
    {
        var jpegCodec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.MimeType == "image/jpeg");
        if (jpegCodec is null)
        {
            onError("Windows JPEG encoder is unavailable.");
            return;
        }

        using var encParams = new EncoderParameters(1);
        encParams.Param[0] = new EncoderParameter(Encoder.Quality, 72L);

        var intervalMs = Math.Max(16, 1000 / Math.Clamp(fps, 5, 30));
        var sw = Stopwatch.StartNew();

        using var srcBmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
        using var srcGfx = Graphics.FromImage(srcBmp);
        var needsScale = bounds.Width != outWidth || bounds.Height != outHeight;
        using var dstBmp = needsScale ? new Bitmap(outWidth, outHeight, PixelFormat.Format32bppRgb) : null;
        using var dstGfx = dstBmp is not null ? Graphics.FromImage(dstBmp) : null;
        if (dstGfx is not null)
        {
            dstGfx.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            dstGfx.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        }

        using var ms = new MemoryStream(65536);
        while (!ct.IsCancellationRequested)
        {
            var frameStart = sw.ElapsedMilliseconds;
            try
            {
                srcGfx.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, new Size(bounds.Width, bounds.Height), CopyPixelOperation.SourceCopy);
                DrawWindowsCursor(srcGfx, bounds);

                ms.SetLength(0);
                if (dstBmp is not null && dstGfx is not null)
                {
                    dstGfx.DrawImage(srcBmp, 0, 0, outWidth, outHeight);
                    dstBmp.Save(ms, jpegCodec, encParams);
                }
                else
                {
                    srcBmp.Save(ms, jpegCodec, encParams);
                }

                var tsUs = sw.ElapsedTicks * 1_000_000L / Stopwatch.Frequency;
                await onFrame(new SecondaryDisplayFrame(SecondaryDisplayPacketType.Frame, true, tsUs, ms.ToArray()));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                onError(ex.Message);
                await Task.Delay(250, ct);
            }

            var elapsed = (int)(sw.ElapsedMilliseconds - frameStart);
            var wait = intervalMs - elapsed;
            if (wait > 1) await Task.Delay(wait, ct);
        }
    }

    private static void DrawWindowsCursor(Graphics gfx, SecondaryDisplayRect bounds)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & 1) == 0 || ci.hCursor == IntPtr.Zero) return;
        if (ci.ptScreenPos.X < bounds.Left || ci.ptScreenPos.X >= bounds.Right ||
            ci.ptScreenPos.Y < bounds.Top || ci.ptScreenPos.Y >= bounds.Bottom) return;

        var hdc = gfx.GetHdc();
        try
        {
            DrawIconEx(hdc, ci.ptScreenPos.X - bounds.Left, ci.ptScreenPos.Y - bounds.Top, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3);
        }
        finally
        {
            gfx.ReleaseHdc(hdc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public POINT ptScreenPos; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);
}

/// <summary>
/// User-mode IOCTL controller for Parsec Virtual Display Adapter (IddCx v0.45+). Plugs in a real Windows extended
/// monitor without admin privileges at runtime and keeps it alive via periodic heartbeat until disposed.
/// </summary>
internal static class ParsecVdd
{
    private static readonly Guid AdapterGuid = new("00b41627-04c4-429e-a26e-0265cf50c8fa");
    private const uint DigcfPresent = 0x02;
    private const uint DigcfDeviceInterface = 0x10;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;

    private const uint IoctlAdd = 0x0022e004;
    private const uint IoctlRemove = 0x0022a008;
    private const uint IoctlUpdate = 0x0022a00c;
    private const uint IoctlVersion = 0x0022e010;

    public static string? QueryVersion()
    {
        var handle = OpenHandle(out _);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var outBuf = new byte[4];
            if (!SendIoctl(handle, IoctlVersion, new byte[32], outBuf, out _)) return null;
            var raw = BitConverter.ToInt32(outBuf, 0);
            var minor = raw & 0xFFFF;
            var major = (raw >> 16) & 0xFFFF;
            return $"{major}.{minor}";
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static bool HasCustomResolution(int width, int height)
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Parsec\vdd");
            if (root is null) return false;
            foreach (var name in root.GetSubKeyNames())
            {
                using var sub = root.OpenSubKey(name);
                if (sub is null) continue;
                var w = Convert.ToInt32(sub.GetValue("width") ?? 0);
                var h = Convert.ToInt32(sub.GetValue("height") ?? 0);
                if (w == width && h == height) return true;
            }
        }
        catch { }
        return false;
    }

    public static IDisposable? Attach(out int index, out string? error)
    {
        index = -1;
        var handle = OpenHandle(out error);
        if (handle == IntPtr.Zero) return null;

        var outBuf = new byte[4];
        if (!SendIoctl(handle, IoctlAdd, new byte[32], outBuf, out var err))
        {
            CloseHandle(handle);
            error = $"Parsec VDD could not add a virtual display (Win32 error {err}).";
            return null;
        }

        index = BitConverter.ToInt32(outBuf, 0);
        if (index < 0)
        {
            CloseHandle(handle);
            error = "Parsec VDD returned no free display slot.";
            return null;
        }

        return new VddSession(handle, index);
    }

    private sealed class VddSession : IDisposable
    {
        private IntPtr _handle;
        private readonly int _index;
        private readonly CancellationTokenSource _cts = new();
        private readonly Thread _heartbeat;
        private int _disposed;

        public VddSession(IntPtr handle, int index)
        {
            _handle = handle;
            _index = index;
            // Send an immediate update so Windows enumerates the display right away.
            SendIoctl(_handle, IoctlUpdate, new byte[32], null, out _);
            _heartbeat = new Thread(HeartbeatLoop) { IsBackground = true, Name = "parsec-vdd-heartbeat" };
            _heartbeat.Start();
        }

        private void HeartbeatLoop()
        {
            var buf = new byte[32];
            while (!_cts.IsCancellationRequested)
            {
                var h = _handle;
                if (h == IntPtr.Zero) break;
                SendIoctl(h, IoctlUpdate, buf, null, out _);
                if (_cts.Token.WaitHandle.WaitOne(100)) break;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _cts.Cancel();
            try { _heartbeat.Join(500); } catch { }
            var h = Interlocked.Exchange(ref _handle, IntPtr.Zero);
            if (h != IntPtr.Zero)
            {
                var inBuf = new byte[32];
                inBuf[0] = (byte)((_index >> 8) & 0xFF);
                inBuf[1] = (byte)(_index & 0xFF);
                SendIoctl(h, IoctlRemove, inBuf, null, out _);
                SendIoctl(h, IoctlUpdate, new byte[32], null, out _);
                CloseHandle(h);
            }
            _cts.Dispose();
        }
    }

    private static IntPtr OpenHandle(out string? error)
    {
        error = null;
        var guid = AdapterGuid;
        var devInfo = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfo == new IntPtr(-1))
        {
            error = "Parsec Virtual Display Adapter is not installed.";
            return IntPtr.Zero;
        }
        try
        {
            var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref guid, 0, ref iface))
            {
                error = "Parsec Virtual Display Adapter is not installed or is disabled.";
                return IntPtr.Zero;
            }
            SetupDiGetDeviceInterfaceDetail(devInfo, ref iface, IntPtr.Zero, 0, out var required, IntPtr.Zero);
            if (required < 8)
            {
                error = "Failed to query Parsec VDD device path.";
                return IntPtr.Zero;
            }
            var detail = Marshal.AllocHGlobal((int)required);
            try
            {
                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref iface, detail, required, out _, IntPtr.Zero))
                {
                    error = $"Failed to resolve Parsec VDD device path (error {Marshal.GetLastWin32Error()}).";
                    return IntPtr.Zero;
                }
                var path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                if (string.IsNullOrEmpty(path))
                {
                    error = "Empty Parsec VDD device path.";
                    return IntPtr.Zero;
                }
                var h = CreateFile(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite,
                    IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
                if (h == new IntPtr(-1))
                {
                    error = $"Could not open Parsec VDD driver (error {Marshal.GetLastWin32Error()}).";
                    return IntPtr.Zero;
                }
                return h;
            }
            finally
            {
                Marshal.FreeHGlobal(detail);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
    }

    private static bool SendIoctl(IntPtr handle, uint code, byte[] inBuf, byte[]? outBuf, out int win32Error)
    {
        win32Error = 0;
        var ev = CreateEvent(IntPtr.Zero, true, false, null);
        if (ev == IntPtr.Zero)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }
        try
        {
            var ov = new NativeOverlapped { EventHandle = ev };
            var ok = DeviceIoControl(handle, code, inBuf, inBuf.Length, outBuf, outBuf?.Length ?? 0, out _, ref ov);
            if (!ok)
            {
                win32Error = Marshal.GetLastWin32Error();
                if (win32Error == 997) // ERROR_IO_PENDING
                {
                    ok = GetOverlappedResult(handle, ref ov, out _, true);
                    win32Error = ok ? 0 : Marshal.GetLastWin32Error();
                }
            }
            return ok;
        }
        finally
        {
            CloseHandle(ev);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfo, IntPtr devData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA interfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devInfo, ref SP_DEVICE_INTERFACE_DATA interfaceData, IntPtr detailData, uint detailSize, out uint requiredSize, IntPtr devData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string fileName, uint access, uint share, IntPtr sec, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr hDevice, uint ioControlCode, byte[] inBuf, int inSize, byte[]? outBuf, int outSize, out uint bytesReturned, ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(IntPtr hFile, ref NativeOverlapped lpOverlapped, out uint lpNumberOfBytesTransferred, bool bWait);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateEvent(IntPtr sec, bool manualReset, bool initialState, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);
}

internal static class WindowsDisplayLayout
{
    private const int DisplayDeviceAttachedToDesktop = 0x00000001;
    private const int DisplayDevicePrimaryDevice = 0x00000004;
    private const int EnumCurrentSettings = -1;
    private const int DmPosition = 0x00000020;
    private const int DmPelsWidth = 0x00080000;
    private const int DmPelsHeight = 0x00100000;
    private const int DmDisplayFrequency = 0x00400000;
    private const uint CdsUpdateRegistry = 0x00000001;
    private const uint CdsNoReset = 0x10000000;
    private const int DispChangeSuccessful = 0;

    public static IReadOnlyList<DisplayDeviceSnapshot> Enumerate()
    {
        var list = new List<DisplayDeviceSnapshot>();
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
        {
            if ((dd.StateFlags & DisplayDeviceAttachedToDesktop) != 0)
            {
                var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                if (EnumDisplaySettingsEx(dd.DeviceName, EnumCurrentSettings, ref dm, 0) && dm.dmPelsWidth > 0 && dm.dmPelsHeight > 0)
                {
                    list.Add(new DisplayDeviceSnapshot(
                        dd.DeviceName,
                        dd.DeviceString ?? "",
                        (dd.StateFlags & DisplayDevicePrimaryDevice) != 0,
                        new SecondaryDisplayRect(dm.dmPositionX, dm.dmPositionY, dm.dmPelsWidth, dm.dmPelsHeight),
                        dm.dmDisplayFrequency));
                }
            }
            dd.cb = Marshal.SizeOf<DISPLAY_DEVICE>();
        }
        return list;
    }

    public static SecondaryDisplayRect VirtualDesktopBounds()
    {
        var displays = Enumerate();
        if (displays.Count == 0) return default;
        var left = displays.Min(d => d.Bounds.Left);
        var top = displays.Min(d => d.Bounds.Top);
        var right = displays.Max(d => d.Bounds.Right);
        var bottom = displays.Max(d => d.Bounds.Bottom);
        return new SecondaryDisplayRect(left, top, right - left, bottom - top);
    }

    public static DisplayDeviceSnapshot? Configure(
        string deviceName, int width, int height, int hz, SecondaryDisplayRect primary, SecondaryDisplayPosition position)
    {
        var modes = EnumerateModes(deviceName);
        var chosen = PickBestMode(modes, width, height, hz);
        var current = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        if (!EnumDisplaySettingsEx(deviceName, EnumCurrentSettings, ref current, 0))
            return null;

        var targetW = chosen?.dmPelsWidth ?? current.dmPelsWidth;
        var targetH = chosen?.dmPelsHeight ?? current.dmPelsHeight;
        var targetHz = chosen?.dmDisplayFrequency ?? current.dmDisplayFrequency;
        var (posX, posY) = SecondaryDisplayLogic.ComputePlacement(primary, targetW, targetH, position);

        var next = chosen ?? current;
        next.dmSize = (short)Marshal.SizeOf<DEVMODE>();
        next.dmPositionX = posX;
        next.dmPositionY = posY;
        next.dmPelsWidth = targetW;
        next.dmPelsHeight = targetH;
        next.dmDisplayFrequency = targetHz;
        next.dmFields = DmPosition | DmPelsWidth | DmPelsHeight | DmDisplayFrequency;

        var rc = ChangeDisplaySettingsEx(deviceName, ref next, IntPtr.Zero, CdsUpdateRegistry | CdsNoReset, IntPtr.Zero);
        if (rc == DispChangeSuccessful)
            ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);

        return Enumerate().FirstOrDefault(d => d.DeviceName.Equals(deviceName, StringComparison.OrdinalIgnoreCase));
    }

    private static List<DEVMODE> EnumerateModes(string deviceName)
    {
        var modes = new List<DEVMODE>();
        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        for (var i = 0; EnumDisplaySettingsEx(deviceName, i, ref dm, 0); i++)
        {
            if (dm.dmBitsPerPel == 32 && dm.dmPelsWidth >= 640 && dm.dmPelsHeight >= 480)
                modes.Add(dm);
            dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        }
        return modes;
    }

    private static DEVMODE? PickBestMode(List<DEVMODE> modes, int width, int height, int hz)
    {
        if (modes.Count == 0) return null;
        var exact = modes
            .Where(m => m.dmPelsWidth == width && m.dmPelsHeight == height)
            .OrderBy(m => Math.Abs(m.dmDisplayFrequency - hz))
            .ThenByDescending(m => m.dmDisplayFrequency)
            .FirstOrDefault();
        if (exact.dmPelsWidth > 0) return exact;

        // Closest widescreen mode (preferring 1280x720 when 1024x600 is not yet in HKLM\SOFTWARE\Parsec\vdd)
        var fallback1280 = modes
            .Where(m => m.dmPelsWidth == 1280 && m.dmPelsHeight == 720)
            .OrderBy(m => Math.Abs(m.dmDisplayFrequency - hz))
            .FirstOrDefault();
        if (fallback1280.dmPelsWidth > 0) return fallback1280;

        var targetAspect = (double)width / Math.Max(1, height);
        return modes
            .OrderBy(m => Math.Abs((double)m.dmPelsWidth / m.dmPelsHeight - targetAspect))
            .ThenBy(m => Math.Abs(m.dmPelsWidth - width) + Math.Abs(m.dmPelsHeight - height))
            .ThenBy(m => Math.Abs(m.dmDisplayFrequency - hz))
            .First();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsEx(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, IntPtr lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);
}

internal static class WindowsAbsoluteInput
{
    private const uint MouseEventMove = 0x0001;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventRightDown = 0x0008;
    private const uint MouseEventRightUp = 0x0010;
    private const uint MouseEventWheel = 0x0800;
    private const uint MouseEventHWheel = 0x1000;
    private const uint MouseEventVirtualDesk = 0x4000;
    private const uint MouseEventAbsolute = 0x8000;

    public static void Send(SecondaryDisplayInputEvent input, SecondaryDisplayRect targetMonitor, SecondaryDisplayRect virtualDesktop)
    {
        var type = (input.Type ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(type)) return;

        var (absX, absY) = SecondaryDisplayLogic.MapNormalizedToVirtualDesktop(input.Nx, input.Ny, targetMonitor, virtualDesktop);
        var right = string.Equals(input.Button, "right", StringComparison.OrdinalIgnoreCase);
        var downFlag = right ? MouseEventRightDown : MouseEventLeftDown;
        var upFlag = right ? MouseEventRightUp : MouseEventLeftUp;
        var moveFlags = MouseEventMove | MouseEventAbsolute | MouseEventVirtualDesk;

        switch (type)
        {
            case "move":
                Dispatch(MakeMouse(absX, absY, 0, moveFlags));
                break;
            case "down":
                Dispatch(MakeMouse(absX, absY, 0, moveFlags), MakeMouse(absX, absY, 0, downFlag | MouseEventAbsolute | MouseEventVirtualDesk));
                break;
            case "up":
                Dispatch(MakeMouse(absX, absY, 0, moveFlags), MakeMouse(absX, absY, 0, upFlag | MouseEventAbsolute | MouseEventVirtualDesk));
                break;
            case "click":
                Dispatch(
                    MakeMouse(absX, absY, 0, moveFlags),
                    MakeMouse(absX, absY, 0, downFlag | MouseEventAbsolute | MouseEventVirtualDesk),
                    MakeMouse(absX, absY, 0, upFlag | MouseEventAbsolute | MouseEventVirtualDesk));
                break;
            case "dblclick":
                Dispatch(
                    MakeMouse(absX, absY, 0, moveFlags),
                    MakeMouse(absX, absY, 0, MouseEventLeftDown | MouseEventAbsolute | MouseEventVirtualDesk),
                    MakeMouse(absX, absY, 0, MouseEventLeftUp | MouseEventAbsolute | MouseEventVirtualDesk),
                    MakeMouse(absX, absY, 0, MouseEventLeftDown | MouseEventAbsolute | MouseEventVirtualDesk),
                    MakeMouse(absX, absY, 0, MouseEventLeftUp | MouseEventAbsolute | MouseEventVirtualDesk));
                break;
            case "scroll":
            {
                var list = new List<INPUT>(3) { MakeMouse(absX, absY, 0, moveFlags) };
                var dy = double.IsFinite(input.Dy) ? Math.Clamp((int)Math.Round(input.Dy), -960, 960) : 0;
                var dx = double.IsFinite(input.Dx) ? Math.Clamp((int)Math.Round(input.Dx), -960, 960) : 0;
                if (dy != 0) list.Add(MakeMouse(0, 0, unchecked((uint)dy), MouseEventWheel));
                if (dx != 0) list.Add(MakeMouse(0, 0, unchecked((uint)dx), MouseEventHWheel));
                Dispatch(list.ToArray());
                break;
            }
        }
    }

    private static INPUT MakeMouse(int dx, int dy, uint mouseData, uint flags) => new()
    {
        type = 0,
        u = new InputUnion
        {
            mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = mouseData, dwFlags = flags },
        },
    };

    private static void Dispatch(params INPUT[] inputs)
    {
        if (inputs.Length > 0)
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
#endif
