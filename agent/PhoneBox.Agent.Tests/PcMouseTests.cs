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
        Assert.False(mouse.Active);
    }

    [Fact]
    public async Task DisconnectReleasesCaptureAndAllowsANewPanel()
    {
        var mouse = new PcMouse();
        using var cancel = new CancellationTokenSource();
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.Request.Method = "GET";
        context.RequestAborted = cancel.Token;
        var stream = mouse.Stream(context);
        Assert.True(mouse.Connected);
        Assert.True(mouse.Capture(PcMouseEdge.ShortcutOnly));
        Assert.False(mouse.EdgeReady);
        cancel.Cancel();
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
        var context = new DefaultHttpContext();
        using var body = new MemoryStream();
        context.Response.Body = body;
        context.Request.Method = "GET";
        context.Request.QueryString = new QueryString("?width=1024&height=600");
        context.RequestAborted = cancel.Token;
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

    [Fact]
    public async Task AnotherPanelCannotStealAnExistingMouseStream()
    {
        var mouse = new PcMouse();
        using var cancel = new CancellationTokenSource();
        var first = new DefaultHttpContext();
        first.Request.Method = "GET";
        first.RequestAborted = cancel.Token;
        first.Response.Body = new MemoryStream();
        var stream = mouse.Stream(first);
        var second = new DefaultHttpContext();
        second.Request.Method = "GET";
        await mouse.Stream(second);
        Assert.Equal(409, second.Response.StatusCode);
        cancel.Cancel();
        await stream;
    }
}
