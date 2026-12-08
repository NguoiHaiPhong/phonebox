using System.Buffers.Binary;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace PhoneBox.Agent.Tests;

public class SecondaryDisplayTests
{
    [Fact]
    public void NormalizeConfigClampsValuesAndNormalizesAliases()
    {
        var cfg = SecondaryDisplayLogic.NormalizeConfig(new SecondaryDisplayConfig
        {
            Mode = "Duplicate",
            Position = "Above",
            Resolution = "1024X600",
            Fps = 120,
            BitrateKbps = 200,
            Codec = "AVC",
            TouchInput = false,
        });

        Assert.Equal("mirror", cfg.Mode);
        Assert.Equal("top", cfg.Position);
        Assert.Equal("1024x600", cfg.Resolution);
        Assert.Equal(SecondaryDisplayConfig.MaxFps, cfg.Fps);
        Assert.Equal(SecondaryDisplayConfig.MinBitrateKbps, cfg.BitrateKbps);
        Assert.Equal("h264", cfg.Codec);
        Assert.False(cfg.TouchInput);
    }

    [Theory]
    [InlineData(1024, 600, 1024, 600, 1024, 600)]
    [InlineData(1280, 720, 1024, 600, 1024, 576)]
    [InlineData(1920, 1080, 1024, 600, 1024, 576)]
    [InlineData(1280, 800, 1024, 600, 960, 600)]
    [InlineData(1366, 768, 1024, 600, 1024, 576)]
    public void FitOutputSizePreservesAspectAndEvenAlignment(int sw, int sh, int mw, int mh, int expectedW, int expectedH)
    {
        var (w, h) = SecondaryDisplayLogic.FitOutputSize(sw, sh, mw, mh);
        Assert.Equal(expectedW, w);
        Assert.Equal(expectedH, h);
        Assert.Equal(0, w % 2);
        Assert.Equal(0, h % 2);
    }

    [Fact]
    public void ComputePlacementPositionsMonitorFlushOnAllFourSides()
    {
        var primary = new SecondaryDisplayRect(0, 0, 1920, 1080);

        Assert.Equal((1920, 180), SecondaryDisplayLogic.ComputePlacement(primary, 1280, 720, SecondaryDisplayPosition.Right));
        Assert.Equal((-1280, 180), SecondaryDisplayLogic.ComputePlacement(primary, 1280, 720, SecondaryDisplayPosition.Left));
        Assert.Equal((320, -720), SecondaryDisplayLogic.ComputePlacement(primary, 1280, 720, SecondaryDisplayPosition.Top));
        Assert.Equal((320, 1080), SecondaryDisplayLogic.ComputePlacement(primary, 1280, 720, SecondaryDisplayPosition.Bottom));
    }

    [Fact]
    public void MapNormalizedToVirtualDesktopHandlesRightAndNegativeLeftMonitors()
    {
        // Primary 1920x1080 at (0,0), secondary 1280x720 at (1920,180) => virtual desktop 3200x1080 at (0,0)
        var desktop = new SecondaryDisplayRect(0, 0, 3200, 1080);
        var rightMonitor = new SecondaryDisplayRect(1920, 180, 1280, 720);

        var (rx0, ry0) = SecondaryDisplayLogic.MapNormalizedToVirtualDesktop(0.0, 0.0, rightMonitor, desktop);
        var (rx1, ry1) = SecondaryDisplayLogic.MapNormalizedToVirtualDesktop(1.0, 1.0, rightMonitor, desktop);
        Assert.InRange(rx0, 39300, 39360); // 1920 / 3199 * 65535 = 39333
        Assert.InRange(ry0, 10910, 10960); // 180 / 1079 * 65535 = 10933
        Assert.Equal(65535, rx1);
        Assert.InRange(ry1, 54550, 54650); // 899 / 1079 * 65535 = 54602

        // Secondary on the left at (-1280, 180) => virtual desktop starts at -1280
        var leftDesktop = new SecondaryDisplayRect(-1280, 0, 3200, 1080);
        var leftMonitor = new SecondaryDisplayRect(-1280, 180, 1280, 720);
        var (lx0, _) = SecondaryDisplayLogic.MapNormalizedToVirtualDesktop(0.0, 0.5, leftMonitor, leftDesktop);
        Assert.Equal(0, lx0);
    }

    [Fact]
    public void StreamAndPacketHeadersEncodeExpectedWireBytes()
    {
        var sh = SecondaryDisplayLogic.BuildStreamHeader(SecondaryDisplayWireCodec.H264, 1024, 576, 1280, 720);
        Assert.Equal(16, sh.Length);
        Assert.Equal("PBSD"u8.ToArray(), sh[..4]);
        Assert.Equal(1, sh[4]);
        Assert.Equal((byte)SecondaryDisplayWireCodec.H264, sh[5]);
        Assert.Equal(1024, BinaryPrimitives.ReadUInt16LittleEndian(sh.AsSpan(8, 2)));
        Assert.Equal(576, BinaryPrimitives.ReadUInt16LittleEndian(sh.AsSpan(10, 2)));
        Assert.Equal(1280, BinaryPrimitives.ReadUInt16LittleEndian(sh.AsSpan(12, 2)));
        Assert.Equal(720, BinaryPrimitives.ReadUInt16LittleEndian(sh.AsSpan(14, 2)));

        Span<byte> ph = stackalloc byte[16];
        SecondaryDisplayLogic.WritePacketHeader(ph, SecondaryDisplayPacketType.Frame, keyframe: true, 1234567L, 4096);
        Assert.Equal((byte)SecondaryDisplayPacketType.Frame, ph[0]);
        Assert.Equal(1, ph[1]);
        Assert.Equal(1234567L, BinaryPrimitives.ReadInt64LittleEndian(ph.Slice(4, 8)));
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32LittleEndian(ph.Slice(12, 4)));
    }

    [Fact]
    public async Task FlvAvcDemuxerExtractsCodecConfigAndAnnexBFrames()
    {
        byte[] sps = [0x67, 0x42, 0xC0, 0x1F, 0xDA];
        byte[] pps = [0x68, 0xCE, 0x3C, 0x80];
        byte[] idr = [0x65, 0x88, 0x84, 0x00, 0x10];
        byte[] pFrame = [0x41, 0x9A, 0x22, 0x11];

        using var ms = new MemoryStream();
        // FLV header (9 bytes) + PreviousTagSize0 (4 bytes)
        ms.Write([(byte)'F', (byte)'L', (byte)'V', 1, 1, 0, 0, 0, 9, 0, 0, 0, 0]);

        // Tag 1: AVCDecoderConfigurationRecord
        var avcc = new List<byte> { 0x17, 0x00, 0x00, 0x00, 0x00, 0x01, 0x42, 0xC0, 0x1F, 0xFF, 0xE1, 0x00, (byte)sps.Length };
        avcc.AddRange(sps);
        avcc.Add(0x01);
        avcc.Add(0x00);
        avcc.Add((byte)pps.Length);
        avcc.AddRange(pps);
        WriteFlvTag(ms, tagType: 9, timestampMs: 0, [.. avcc]);

        // Tag 2: Keyframe (IDR)
        var idrTag = new List<byte> { 0x17, 0x01, 0x00, 0x00, 0x00, 0, 0, 0, (byte)idr.Length };
        idrTag.AddRange(idr);
        WriteFlvTag(ms, tagType: 9, timestampMs: 33, [.. idrTag]);

        // Tag 3: Inter-frame
        var pTag = new List<byte> { 0x27, 0x01, 0x00, 0x00, 0x00, 0, 0, 0, (byte)pFrame.Length };
        pTag.AddRange(pFrame);
        WriteFlvTag(ms, tagType: 9, timestampMs: 66, [.. pTag]);

        ms.Position = 0;
        var frames = new List<SecondaryDisplayFrame>();
        await FlvAvcDemuxer.ReadAsync(ms, f => { frames.Add(f); return Task.CompletedTask; }, CancellationToken.None);

        Assert.Equal(3, frames.Count);
        Assert.Equal(SecondaryDisplayPacketType.CodecConfig, frames[0].Type);
        Assert.Equal([0, 0, 0, 1, .. sps, 0, 0, 0, 1, .. pps], frames[0].Payload);

        Assert.Equal(SecondaryDisplayPacketType.Frame, frames[1].Type);
        Assert.True(frames[1].Keyframe);
        Assert.Equal(33_000L, frames[1].TimestampUs);
        Assert.Equal([0, 0, 0, 1, .. idr], frames[1].Payload);

        Assert.Equal(SecondaryDisplayPacketType.Frame, frames[2].Type);
        Assert.False(frames[2].Keyframe);
        Assert.Equal(66_000L, frames[2].TimestampUs);
        Assert.Equal([0, 0, 0, 1, .. pFrame], frames[2].Payload);
    }

    [Fact]
    public async Task SecondaryDisplayLifecycleAttachesVddSuspendsPcMouseRoutesInputAndCleansUp()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "pb-sd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var cfg = new ConfigStore(Path.Combine(tempDir, "config.json"));
            var pcMouse = new PcMouse();
            var host = new FakeSecondaryDisplayHost(vddAvailable: true);
            using var sd = new SecondaryDisplay(cfg, pcMouse, host, NullLogger<SecondaryDisplay>.Instance)
            {
                InitialConnectGrace = TimeSpan.Zero,
                ReconnectGrace = TimeSpan.Zero,
            };

            var started = await sd.StartAsync();
            Assert.True(started.Ok, started.Error);
            Assert.True(sd.Active);
            Assert.True(pcMouse.Suspended);
            Assert.Equal(1, host.AttachCount);
            Assert.Equal(@"\\.\DISPLAY2", host.ConfiguredDevice);
            Assert.Equal(1280, host.ConfiguredWidth);
            Assert.Equal(720, host.ConfiguredHeight);

            Assert.True(sd.HandleInput(new SecondaryDisplayInputEvent { Type = "click", Nx = 0.5, Ny = 0.5, Button = "left" }));
            Assert.Single(host.InjectedInputs);
            Assert.Equal("click", host.InjectedInputs[0].Input.Type);
            Assert.Equal(1920, host.InjectedInputs[0].Target.Left);

            sd.Stop("test");
            Assert.False(sd.Active);
            Assert.False(pcMouse.Suspended);
            Assert.Equal(1, host.DisposeCount);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task ExtendFallsBackToMirrorWhenNoVddAndNoSecondMonitor()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "pb-sd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var cfg = new ConfigStore(Path.Combine(tempDir, "config.json"));
            var pcMouse = new PcMouse();
            var host = new FakeSecondaryDisplayHost(vddAvailable: false);
            using var sd = new SecondaryDisplay(cfg, pcMouse, host, NullLogger<SecondaryDisplay>.Instance)
            {
                InitialConnectGrace = TimeSpan.Zero,
                ReconnectGrace = TimeSpan.Zero,
            };

            var started = await sd.StartAsync("extend");
            Assert.True(started.Ok);
            Assert.Equal(0, host.AttachCount);
            var json = System.Text.Json.JsonSerializer.Serialize(sd.PhoneState());
            Assert.Contains("\"mode\":\"mirror\"", json);
            sd.Stop("test");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Theory]
    [InlineData("GET", "/api/secondary-display/stream", true)]
    [InlineData("GET", "/api/secondary-display/status", true)]
    [InlineData("POST", "/api/secondary-display/start", true)]
    [InlineData("POST", "/api/secondary-display/stop", true)]
    [InlineData("POST", "/api/secondary-display/toggle", true)]
    [InlineData("POST", "/api/secondary-display/input", true)]
    [InlineData("POST", "/api/secondary-display/stream", false)]
    [InlineData("GET", "/api/secondary-display/input", false)]
    public void UsbLinkAllowlistMatchesSecondaryDisplayRoutes(string method, string path, bool expected)
    {
        Assert.Equal(expected, UsbLink.Allowed(method, path));
    }

    private static void WriteFlvTag(Stream s, byte tagType, uint timestampMs, byte[] payload)
    {
        var len = payload.Length;
        Span<byte> hdr = stackalloc byte[11];
        hdr[0] = tagType;
        hdr[1] = (byte)((len >> 16) & 0xFF);
        hdr[2] = (byte)((len >> 8) & 0xFF);
        hdr[3] = (byte)(len & 0xFF);
        hdr[4] = (byte)((timestampMs >> 16) & 0xFF);
        hdr[5] = (byte)((timestampMs >> 8) & 0xFF);
        hdr[6] = (byte)(timestampMs & 0xFF);
        hdr[7] = (byte)((timestampMs >> 24) & 0xFF);
        s.Write(hdr);
        s.Write(payload);
        Span<byte> prev = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(prev, (uint)(11 + len));
        s.Write(prev);
    }

    private sealed class FakeSecondaryDisplayHost(bool vddAvailable) : ISecondaryDisplayHost
    {
        private readonly DisplayDeviceSnapshot _primary = new(@"\\.\DISPLAY1", "Primary GPU", true, new(0, 0, 1920, 1080), 60);
        private DisplayDeviceSnapshot? _virtual;
        public int AttachCount { get; private set; }
        public int DisposeCount { get; private set; }
        public string? ConfiguredDevice { get; private set; }
        public int ConfiguredWidth { get; private set; }
        public int ConfiguredHeight { get; private set; }
        public List<(SecondaryDisplayInputEvent Input, SecondaryDisplayRect Target)> InjectedInputs { get; } = [];

        public SecondaryDisplayCapabilities ProbeCapabilities() =>
            new(true, vddAvailable, vddAvailable ? "0.45" : null, false, true, "ffmpeg.exe", "libx264");

        public IDisposable? AttachVirtualDisplay(out int index, out string? error)
        {
            error = null;
            index = 0;
            AttachCount++;
            _virtual = new(@"\\.\DISPLAY2", "Parsec Virtual Display Adapter", false, new(1920, 0, 1280, 720), 60);
            return new Token(() => { _virtual = null; DisposeCount++; });
        }

        public IReadOnlyList<DisplayDeviceSnapshot> EnumerateDisplays() =>
            _virtual is { } v ? [_primary, v] : [_primary];

        public DisplayDeviceSnapshot? ConfigureDisplay(string deviceName, int width, int height, int hz, SecondaryDisplayRect primary, SecondaryDisplayPosition position)
        {
            ConfiguredDevice = deviceName;
            ConfiguredWidth = width;
            ConfiguredHeight = height;
            var (x, y) = SecondaryDisplayLogic.ComputePlacement(primary, width, height, position);
            _virtual = new(deviceName, "Parsec Virtual Display Adapter", false, new(x, y, width, height), hz);
            return _virtual;
        }

        public SecondaryDisplayRect VirtualDesktopBounds() =>
            _virtual is { } v
                ? new(Math.Min(_primary.Bounds.Left, v.Bounds.Left), Math.Min(_primary.Bounds.Top, v.Bounds.Top),
                    Math.Max(_primary.Bounds.Right, v.Bounds.Right) - Math.Min(_primary.Bounds.Left, v.Bounds.Left),
                    Math.Max(_primary.Bounds.Bottom, v.Bounds.Bottom) - Math.Min(_primary.Bounds.Top, v.Bounds.Top))
                : _primary.Bounds;

        public void InjectInput(SecondaryDisplayInputEvent input, SecondaryDisplayRect targetMonitor, SecondaryDisplayRect virtualDesktop) =>
            InjectedInputs.Add((input, targetMonitor));

        public Task RunCaptureAsync(SecondaryDisplayRect monitorBounds, int outWidth, int outHeight, int fps, int bitrateKbps,
            SecondaryDisplayWireCodec codec, string? encoder, Func<SecondaryDisplayFrame, Task> onFrame, Action<string> onError, CancellationToken ct) =>
            Task.Delay(Timeout.Infinite, ct);

        private sealed class Token(Action onDispose) : IDisposable
        {
            private int _done;
            public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) onDispose(); }
        }
    }
}
