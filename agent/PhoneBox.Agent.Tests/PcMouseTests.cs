using System.Text.Json;
using Microsoft.AspNetCore.Http;
using PhoneBox.Agent;
using Xunit;

public class PcMouseTests
{
    [Fact]
    public void MouseCannotCaptureWithoutAForegroundPanel()
    {
        var mouse = new PcMouse();
        Assert.False(mouse.Capture(PcMouseEdge.ShortcutOnly));
        Assert.False(mouse.Capture(PcMouseEdge.Right));
        Assert.False(mouse.Capture(PcMouseEdge.TopRight));
        Assert.False(mouse.Active);
    }

    [Fact]
    public async Task OffModeRefusesCaptureEvenWhenPanelIsConnected()
    {
        var mouse = new PcMouse();
        using var cancel = new CancellationTokenSource();
        var context = StreamContext(cancel.Token);
        var stream = mouse.Stream(context);
        try
        {
            Assert.True(mouse.Connected);
            Assert.False(mouse.Capture(PcMouseEdge.Off));
            Assert.False(mouse.Active);
        }
        finally
        {
            cancel.Cancel();
            await stream;
        }
    }

    [Fact]
    public async Task DisconnectReleasesCaptureAndAllowsANewPanel()
    {
        var mouse = new PcMouse();
        using var cancel = new CancellationTokenSource();
        var context = StreamContext(cancel.Token, query: "");
        var stream = mouse.Stream(context);
        Assert.True(mouse.Connected);
        Assert.True(mouse.Capture(PcMouseEdge.ShortcutOnly));
        Assert.False(mouse.EdgeReady);
        cancel.Cancel();
        await stream;
        Assert.False(mouse.Active);
        Assert.False(mouse.Connected);
    }

    [Fact]
    public async Task HostShutdownCancelsStreamPromptlyAndReleasesCapture()
    {
        var mouse = new PcMouse();
        using var requestCancel = new CancellationTokenSource();
        using var stopping = new CancellationTokenSource();
        var context = StreamContext(requestCancel.Token);
        var stream = mouse.Stream(context, stopping.Token);
        Assert.True(mouse.Connected);
        Assert.True(mouse.Capture(PcMouseEdge.Right, .5));

        stopping.Cancel();
        var completed = await Task.WhenAny(stream, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.Same(stream, completed);
        await stream;
        Assert.False(mouse.Active);
        Assert.False(mouse.Connected);
    }

    [Theory]
    [InlineData(false, 6, -20)]
    [InlineData(true, 1017, 20)]
    public async Task EdgeTransferReturnsAtTheSharedEdgeButNotDuringADrag(bool left, int initialX, int towardWindows)
    {
        var mouse = new PcMouse();
        using var cancel = new CancellationTokenSource();
        using var body = new MemoryStream();
        var context = StreamContext(cancel.Token, body);
        var stream = mouse.Stream(context);
        try
        {
            Assert.True(mouse.EdgeReady);
            Assert.True(mouse.Capture(left ? PcMouseEdge.Left : PcMouseEdge.Right, .25));
            mouse.Move(towardWindows, 0, dragging: true);
            Assert.True(mouse.Active);
            mouse.Move(towardWindows, 75, dragging: false);
            Assert.False(mouse.Active);
            Assert.Equal(225.0 / 599, mouse.VerticalPosition);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (body.Length < 69) await Task.Delay(10, deadline.Token);
        }
        finally
        {
            cancel.Cancel();
            await stream;
        }
        var messages = System.Text.Encoding.UTF8.GetString(body.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("""{"type":"release"}""", messages[0]);
        Assert.Equal($$"""{"type":"capture","x":{{initialX}},"y":150}""", messages[1]);
        Assert.Contains("""{"type":"release"}""", messages.Skip(2));
    }

    [Theory]
    [InlineData("bottom", 256, 6, -20)]
    [InlineData("top", 256, 593, 20)]
    public async Task VerticalEdgesEnterAtHorizontalRatioAndExitOppositeEdge(string position, int expectedX, int expectedY, int dyTowardWindows)
    {
        var edge = PcMouseZones.ParseEdge(position);
        var mouse = new PcMouse();
        using var cancel = new CancellationTokenSource();
        using var body = new MemoryStream();
        var context = StreamContext(cancel.Token, body);
        var stream = mouse.Stream(context);
        try
        {
            Assert.True(mouse.Capture(edge, .25));
            mouse.Move(0, dyTowardWindows, dragging: true);
            Assert.True(mouse.Active);
            mouse.Move(100, dyTowardWindows, dragging: false);
            Assert.False(mouse.Active);
            Assert.Equal(356.0 / 1023, mouse.HorizontalPosition, precision: 6);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (body.Length < 69) await Task.Delay(10, deadline.Token);
        }
        finally
        {
            cancel.Cancel();
            await stream;
        }
        var messages = System.Text.Encoding.UTF8.GetString(body.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal($$"""{"type":"capture","x":{{expectedX}},"y":{{expectedY}}}""", messages[1]);
        Assert.Contains("""{"type":"release"}""", messages.Skip(2));
    }

    [Theory]
    [InlineData("top-right", 12, 12, -25)]
    [InlineData("bottom-right", 12, 587, -25)]
    [InlineData("top-left", 1011, 12, 25)]
    [InlineData("bottom-left", 1011, 587, 25)]
    public async Task CornerTransfersEnterNearMatchingCornerAndRespectDragLock(string position, int expectedX, int expectedY, int dxTowardWindows)
    {
        var edge = PcMouseZones.ParseEdge(position);
        var mouse = new PcMouse();
        using var cancel = new CancellationTokenSource();
        using var body = new MemoryStream();
        var context = StreamContext(cancel.Token, body);
        var stream = mouse.Stream(context);
        try
        {
            Assert.True(mouse.Capture(edge));
            mouse.Move(dxTowardWindows, 0, dragging: true);
            Assert.True(mouse.Active);
            mouse.Move(dxTowardWindows, 0, dragging: false);
            Assert.False(mouse.Active);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (body.Length < 69) await Task.Delay(10, deadline.Token);
        }
        finally
        {
            cancel.Cancel();
            await stream;
        }
        var messages = System.Text.Encoding.UTF8.GetString(body.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal($$"""{"type":"capture","x":{{expectedX}},"y":{{expectedY}}}""", messages[1]);
        Assert.Contains("""{"type":"release"}""", messages.Skip(2));
    }

    [Fact]
    public async Task AnotherPanelCannotStealAnExistingMouseStream()
    {
        var mouse = new PcMouse();
        using var cancel = new CancellationTokenSource();
        var first = StreamContext(cancel.Token, query: "");
        var stream = mouse.Stream(first);
        var second = new DefaultHttpContext();
        second.Request.Method = "GET";
        await mouse.Stream(second);
        Assert.Equal(409, second.Response.StatusCode);
        cancel.Cancel();
        await stream;
    }

    [Fact]
    public async Task PendingMoveFlushesBeforeClickEvents()
    {
        var mouse = new PcMouse();
        using var cancel = new CancellationTokenSource();
        using var body = new MemoryStream();
        var context = StreamContext(cancel.Token, body);
        var stream = mouse.Stream(context);
        try
        {
            Assert.True(mouse.Capture(PcMouseEdge.Right, .5));
            mouse.Move(50, 20, dragging: false);
            mouse.Send(new { type = "down" });
            mouse.Send(new { type = "up" });
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (!System.Text.Encoding.UTF8.GetString(body.ToArray()).Contains("""{"type":"up"}"""))
                await Task.Delay(10, deadline.Token);
        }
        finally
        {
            cancel.Cancel();
            await stream;
        }
        var messages = System.Text.Encoding.UTF8.GetString(body.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var posIndex = Array.FindIndex(messages, m => m.Contains(""""type":"position""""));
        var downIndex = Array.FindIndex(messages, m => m == """{"type":"down"}""");
        var upIndex = Array.FindIndex(messages, m => m == """{"type":"up"}""");
        Assert.True(posIndex > 0 && posIndex < downIndex && downIndex < upIndex);
    }

    [Fact]
    public async Task FullChannelReleasesCaptureInsteadOfDroppingInput()
    {
        var mouse = new PcMouse();
        using var cancel = new CancellationTokenSource();
        var context = StreamContext(cancel.Token);
        var stream = mouse.Stream(context);
        try
        {
            Assert.True(mouse.Capture(PcMouseEdge.Right, .5));
            for (var i = 0; i < 300 && mouse.Active; i++)
                mouse.Send(new { type = "scroll", dy = 120 });
            Assert.False(mouse.Active);
        }
        finally
        {
            cancel.Cancel();
            await stream;
        }
    }

    [Fact]
    public void EdgeSegmentsTriggerOnlyInsideConfiguredPercentageRange()
    {
        var screen = new PcMouseBounds(0, 0, 1920, 1080);
        var lowerRight = new PcMouseSettings(PcMouseEdge.Right, 60, 100, 96);
        Assert.False(PcMouseZones.AtTrigger(lowerRight, screen, screen, new PcMousePoint(1919, 400)));
        Assert.True(PcMouseZones.AtTrigger(lowerRight, screen, screen, new PcMousePoint(1919, 900)));
        Assert.False(PcMouseZones.AtTrigger(lowerRight, screen, screen, new PcMousePoint(1900, 900)));

        var bottomRightBand = new PcMouseSettings(PcMouseEdge.Bottom, 70, 100, 96);
        Assert.False(PcMouseZones.AtTrigger(bottomRightBand, screen, screen, new PcMousePoint(500, 1079)));
        Assert.True(PcMouseZones.AtTrigger(bottomRightBand, screen, screen, new PcMousePoint(1600, 1079)));

        // EntryRatio maps the segment linearly to 0..1 and ReturnPoint maps back into that segment.
        var midSegmentY = (int)Math.Round(0.8 * 1079);
        var ratio = PcMouseZones.EntryRatio(lowerRight, screen, new PcMousePoint(1919, midSegmentY));
        Assert.InRange(ratio, 0.49, 0.51);
        var returned = PcMouseZones.ReturnPoint(lowerRight, screen, 0.5, ratio, new PcMousePoint(10, 10));
        Assert.Equal(1919 - 12, returned.X);
        Assert.InRange(returned.Y, midSegmentY - 1, midSegmentY + 1);
    }

    [Fact]
    public void CornersTriggerAlongBothOuterLegsAndRejectInteriorSeams()
    {
        var screen = new PcMouseBounds(0, 0, 1920, 1080);
        var topRight = new PcMouseSettings(PcMouseEdge.TopRight, 0, 100, 80);
        Assert.True(PcMouseZones.AtTrigger(topRight, screen, screen, new PcMousePoint(1919, 0)));
        Assert.True(PcMouseZones.AtTrigger(topRight, screen, screen, new PcMousePoint(1919, 79)));
        Assert.True(PcMouseZones.AtTrigger(topRight, screen, screen, new PcMousePoint(1840, 0)));
        Assert.False(PcMouseZones.AtTrigger(topRight, screen, screen, new PcMousePoint(1919, 80)));
        Assert.False(PcMouseZones.AtTrigger(topRight, screen, screen, new PcMousePoint(1839, 0)));
        Assert.False(PcMouseZones.AtTrigger(topRight, screen, screen, new PcMousePoint(1900, 20)));
        // Interior seam between two side-by-side monitors (outerRight = false) must never trigger TopRight.
        Assert.False(PcMouseZones.AtTrigger(topRight, screen, screen, new PcMousePoint(1919, 0),
            outerLeft: true, outerRight: false, outerTop: true, outerBottom: true));

        var bottomLeft = new PcMouseSettings(PcMouseEdge.BottomLeft, 0, 100, 80);
        Assert.True(PcMouseZones.AtTrigger(bottomLeft, screen, screen, new PcMousePoint(0, 1079)));
        Assert.True(PcMouseZones.AtTrigger(bottomLeft, screen, screen, new PcMousePoint(0, 1000)));
        Assert.True(PcMouseZones.AtTrigger(bottomLeft, screen, screen, new PcMousePoint(79, 1079)));
        Assert.False(PcMouseZones.AtTrigger(bottomLeft, screen, screen, new PcMousePoint(0, 999)));

        // ReturnPoint places pointer inside the screen, safely off both outer edges so it does not re-trigger.
        foreach (var edge in new[] { PcMouseEdge.TopLeft, PcMouseEdge.TopRight, PcMouseEdge.BottomLeft, PcMouseEdge.BottomRight })
        {
            var settings = new PcMouseSettings(edge, 0, 100, 80);
            var back = PcMouseZones.ReturnPoint(settings, screen, .5, .5, new PcMousePoint(500, 500));
            Assert.False(PcMouseZones.AtTrigger(settings, screen, screen, back));
        }
    }

    [Fact]
    public void MovedTowardTriggerChecksDirectionForEdgesAndCorners()
    {
        var origin = new PcMousePoint(500, 500);
        Assert.False(PcMouseZones.MovedTowardTrigger(PcMouseEdge.Right, null, origin));
        Assert.False(PcMouseZones.MovedTowardTrigger(PcMouseEdge.Off, origin, new PcMousePoint(510, 500)));
        Assert.False(PcMouseZones.MovedTowardTrigger(PcMouseEdge.ShortcutOnly, origin, new PcMousePoint(510, 500)));

        Assert.True(PcMouseZones.MovedTowardTrigger(PcMouseEdge.Right, origin, new PcMousePoint(505, 500)));
        Assert.False(PcMouseZones.MovedTowardTrigger(PcMouseEdge.Right, origin, new PcMousePoint(495, 500)));
        Assert.True(PcMouseZones.MovedTowardTrigger(PcMouseEdge.Left, origin, new PcMousePoint(495, 500)));
        Assert.True(PcMouseZones.MovedTowardTrigger(PcMouseEdge.Top, origin, new PcMousePoint(500, 495)));
        Assert.True(PcMouseZones.MovedTowardTrigger(PcMouseEdge.Bottom, origin, new PcMousePoint(500, 505)));

        Assert.True(PcMouseZones.MovedTowardTrigger(PcMouseEdge.TopRight, origin, new PcMousePoint(501, 500)));
        Assert.True(PcMouseZones.MovedTowardTrigger(PcMouseEdge.TopRight, origin, new PcMousePoint(500, 499)));
        Assert.False(PcMouseZones.MovedTowardTrigger(PcMouseEdge.TopRight, origin, new PcMousePoint(499, 501)));
        Assert.True(PcMouseZones.MovedTowardTrigger(PcMouseEdge.BottomLeft, origin, new PcMousePoint(499, 500)));
        Assert.False(PcMouseZones.MovedTowardTrigger(PcMouseEdge.BottomLeft, origin, new PcMousePoint(501, 499)));
    }

    [Fact]
    public void ConfigNormalizationUpdateAndPublicRedactionWork()
    {
        var dir = Path.Combine(Path.GetTempPath(), "phonebox-pcmouse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """
            {
              "weather": { "city": "Haiphong" },
              "pcMouse": { "position": "Top_Right", "rangeStart": 90, "rangeEnd": 20, "cornerSize": 9999 }
            }
            """);
            var store = new ConfigStore(path);
            var loaded = store.Get();
            Assert.Equal("top-right", loaded.PcMouse.Position);
            Assert.Equal(20, loaded.PcMouse.RangeStart);
            Assert.Equal(90, loaded.PcMouse.RangeEnd);
            Assert.Equal(PcMouseConfig.MaxCornerSize, loaded.PcMouse.CornerSize);

            // Narrow range span below MinRangeSpan expands cleanly.
            var err = store.UpdatePcMouse(pm => { pm.Position = "bottom"; pm.RangeStart = 98; pm.RangeEnd = 99; });
            Assert.Null(err);
            var updated = store.Get();
            Assert.Equal("Haiphong", updated.Weather.City);
            Assert.Equal("bottom", updated.PcMouse.Position);
            Assert.Equal(95, updated.PcMouse.RangeStart);
            Assert.Equal(100, updated.PcMouse.RangeEnd);
            Assert.Equal(PcMouseConfig.MaxCornerSize, updated.PcMouse.CornerSize);

            // ToPublic never exposes pcMouse settings to the phone.
            var publicJson = JsonSerializer.Serialize(updated.ToPublic());
            Assert.DoesNotContain("pcMouse", publicJson, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void StatusIncludesHostStateAndNormalizedConfig()
    {
        var mouse = new PcMouse();
        mouse.SetHostState(available: true, hotkeyAvailable: false);
        var json = JsonSerializer.Serialize(mouse.Status(new PcMouseConfig
        {
            Position = "bottom-right",
            RangeStart = 60,
            RangeEnd = 100,
            CornerSize = 128,
        }));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.False(root.GetProperty("connected").GetBoolean());
        Assert.True(root.GetProperty("available").GetBoolean());
        Assert.False(root.GetProperty("hotkeyAvailable").GetBoolean());
        var cfg = root.GetProperty("config");
        Assert.Equal("bottom-right", cfg.GetProperty("position").GetString());
        Assert.Equal(60, cfg.GetProperty("rangeStart").GetInt32());
        Assert.Equal(100, cfg.GetProperty("rangeEnd").GetInt32());
        Assert.Equal(128, cfg.GetProperty("cornerSize").GetInt32());
    }

    private static DefaultHttpContext StreamContext(CancellationToken aborted, MemoryStream? body = null, string query = "?width=1024&height=600")
    {
        var context = new DefaultHttpContext();
        context.Response.Body = body ?? new MemoryStream();
        context.Request.Method = "GET";
        if (query.Length > 0) context.Request.QueryString = new QueryString(query);
        context.RequestAborted = aborted;
        return context;
    }
}
