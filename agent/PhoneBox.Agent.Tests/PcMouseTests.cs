using Microsoft.AspNetCore.Http;
using PhoneBox.Agent;
using Xunit;

public class PcMouseTests
{
    [Fact]
    public void MouseCannotCaptureWithoutAForegroundPanel()
    {
        var mouse = new PcMouse();
        Assert.False(mouse.Toggle());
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
        Assert.True(mouse.Toggle());
        cancel.Cancel();
        await stream;
        Assert.False(mouse.Active);
        Assert.False(mouse.Connected);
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
