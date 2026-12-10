using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace PhoneBox.Agent.Tests;

public class PhoneBrightnessTests
{
    [Theory]
    [InlineData(1, 3)]
    [InlineData(50, 128)]
    [InlineData(100, 255)]
    [InlineData(0, 3)]
    [InlineData(150, 255)]
    public void PercentToAndroid255MapsExpectedRange(int pct, int expected)
    {
        Assert.Equal(expected, PhoneBrightness.PercentToAndroid255(pct));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(128, 50)]
    [InlineData(255, 100)]
    public void Android255ToPercentMapsExpectedRange(int raw, int expected)
    {
        Assert.Equal(expected, PhoneBrightness.Android255ToPercent(raw));
    }

    [Theory]
    [InlineData("auto", true, null)]
    [InlineData("system", true, null)]
    [InlineData("-1", true, null)]
    [InlineData("75", true, 75)]
    [InlineData("75%", true, 75)]
    [InlineData("0", true, 1)]
    [InlineData("200", true, 100)]
    [InlineData("bogus", false, null)]
    public void TryParseLevelHandlesNumbersAndSystemAliases(string raw, bool expectedOk, int? expectedLevel)
    {
        var ok = PhoneBrightness.TryParseLevel(raw, out var level);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedLevel, level);
    }

    [Fact]
    public async Task SetStepResetPersistsConfigAndSyncsAdb()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "pb-bright-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var cfg = new ConfigStore(Path.Combine(tempDir, "config.json"));
            var bridge = new FakeBrightnessBridge(initialSystem: 80);
            using var svc = new PhoneBrightness(cfg, bridge, NullLogger<PhoneBrightness>.Instance);

            await svc.RefreshSystemAsync(force: true);
            Assert.Null(svc.Level);
            Assert.Equal(80, svc.SystemLevel);

            svc.Step(-20);
            Assert.Equal(60, svc.Level);
            Assert.Equal(60, cfg.Get().Display.Brightness);

            svc.ApplyCommand("up");
            Assert.Equal(70, svc.Level);

            svc.ApplyCommand("auto");
            Assert.Null(svc.Level);
            Assert.Null(cfg.Get().Display.Brightness);

            // Allow background coalesced ADB worker to finish
            await Task.Delay(150);
            Assert.Contains(70, bridge.Applied);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void PhoneBrightnessRouteIsAllowedOverLanAndUsb()
    {
        Assert.True(Lan.AllowedOverLan("/api/phone/brightness"));
        Assert.True(UsbLink.Allowed("GET", "/api/phone/brightness"));
        Assert.True(UsbLink.Allowed("POST", "/api/phone/brightness"));
    }

    private sealed class FakeBrightnessBridge(int initialSystem) : IPhoneBrightnessBridge
    {
        public bool Connected => true;
        public List<int> Applied { get; } = [];
        public Task ApplySystemBrightnessAsync(int? percent, CancellationToken ct)
        {
            if (percent is { } p) Applied.Add(p);
            return Task.CompletedTask;
        }
        public Task<int?> ReadSystemBrightnessAsync(CancellationToken ct) => Task.FromResult<int?>(initialSystem);
    }
}
