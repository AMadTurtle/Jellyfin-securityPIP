using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DoorPip.Alerts;
using Jellyfin.Plugin.DoorPip.Protect;
using Jellyfin.Plugin.DoorPip.Web;
using Xunit;

namespace DoorPip.Tests;

public class LogicTests
{
    private static string Message(string type, string item) => "{\"type\":\"" + type + "\",\"item\":{" + item + "}}";

    [Fact]
    public void RingTriggersOnce()
    {
        var tracker = new ProtectEventTracker();
        var trigger = Assert.Single(tracker.Process(Message("add", "\"id\":\"e1\",\"type\":\"ring\",\"device\":\"cam\",\"start\":1")));
        Assert.Equal(new CameraTrigger("cam", TriggerKind.Ring), trigger);
        Assert.Empty(tracker.Process(Message("update", "\"id\":\"e1\",\"type\":\"ring\",\"device\":\"cam\",\"start\":1,\"end\":2")));
    }

    [Fact]
    public void PersonAddedInAPartialUpdateStillTriggers()
    {
        var tracker = new ProtectEventTracker();
        Assert.Empty(tracker.Process(Message("add", "\"id\":\"e1\",\"type\":\"smartDetectZone\",\"device\":\"cam\",\"smartDetectTypes\":[]")));
        var trigger = Assert.Single(tracker.Process(Message("update", "\"id\":\"e1\",\"end\":5,\"smartDetectTypes\":[\"face\",\"person\"]")));
        Assert.Equal(new CameraTrigger("cam", TriggerKind.Person), trigger);
    }

    [Theory]
    [InlineData("license_plate")]
    [InlineData("licensePlate")]
    public void LicensePlateCountsAsAVehicle(string type)
    {
        var trigger = Assert.Single(new ProtectEventTracker().Process(
            Message("add", "\"id\":\"e1\",\"type\":\"smartDetectZone\",\"device\":\"cam\",\"smartDetectTypes\":[\"" + type + "\"]")));
        Assert.Equal(TriggerKind.Vehicle, trigger.Kind);
    }

    [Fact]
    public void MotionTriggersOnce()
    {
        var tracker = new ProtectEventTracker();
        var trigger = Assert.Single(tracker.Process(Message("add", "\"id\":\"m1\",\"type\":\"motion\",\"device\":\"cam\",\"start\":1")));
        Assert.Equal(new CameraTrigger("cam", TriggerKind.Motion), trigger);
        Assert.Empty(tracker.Process(Message("update", "\"id\":\"m1\",\"type\":\"motion\",\"device\":\"cam\",\"start\":1,\"end\":7")));
        Assert.Empty(tracker.Process(Message("update", "\"id\":\"m1\",\"type\":\"motion\",\"device\":\"cam\",\"start\":1,\"end\":7")));
    }

    [Fact]
    public void EventThatEndedBeforeWeConnectedIsIgnored()
        => Assert.Empty(new ProtectEventTracker().Process(
            Message("update", "\"id\":\"old\",\"type\":\"ring\",\"device\":\"cam\",\"end\":5")));

    [Fact]
    public void RingPassesWhileDetectionsCoolDown()
    {
        var gate = new CooldownGate();
        var now = DateTimeOffset.UnixEpoch;
        var minute = TimeSpan.FromMinutes(1);
        Assert.True(gate.TryPass("cam", TriggerKind.Person, minute, now));
        Assert.False(gate.TryPass("cam", TriggerKind.Person, minute, now.AddSeconds(10)));
        Assert.True(gate.TryPass("cam", TriggerKind.Ring, minute, now.AddSeconds(11)));
        Assert.False(gate.TryPass("cam", TriggerKind.Ring, minute, now.AddSeconds(12)));
        Assert.True(gate.TryPass("cam", TriggerKind.Person, minute, now.AddSeconds(72)));
    }

    [Fact]
    public void ScriptIsInjectedOnce()
    {
        var once = ScriptInjectionFilter.Inject("<html><body>x</body></html>", "1");
        Assert.Contains("../DoorPip/client.js?v=1", once, StringComparison.Ordinal);
        Assert.Equal(once, ScriptInjectionFilter.Inject(once, "1"));
    }

    [Fact]
    public void ProtectStreamIsRewrittenForGo2Rtc()
        => Assert.Equal("rtspx://10.0.0.1:7441/abc", Go2RtcClient.ToGo2RtcSource("rtsps://10.0.0.1:7441/abc?enableSrtp"));

    [Theory]
    [InlineData("192.168.1.60", "http://192.168.1.60:7979/notify")]
    [InlineData(" 192.168.1.60:8000 ", "http://192.168.1.60:8000/notify")]
    [InlineData("tv.lan", "http://tv.lan:7979/notify")]
    [InlineData("http://tv.lan", "http://tv.lan:7979/notify")]
    [InlineData("http://tv.lan:7979/", "http://tv.lan:7979/notify")]
    [InlineData("https://tv.lan:8443", "https://tv.lan:8443/notify")]
    [InlineData("fe80::1", "http://[fe80::1]:7979/notify")]
    [InlineData("[fe80::1]:8000", "http://[fe80::1]:8000/notify")]
    public void TvAddressesAreUnderstood(string address, string expected)
        => Assert.Equal(expected, TvPopupSender.BuildNotifyUri(address)?.ToString());

    [Theory]
    [InlineData("")]
    [InlineData("http://")]
    [InlineData("ftp://tv.lan")]
    [InlineData("not a host")]
    public void BadTvAddressesAreRefused(string address) => Assert.Null(TvPopupSender.BuildNotifyUri(address));

    [Theory]
    [InlineData("192.168.1.1", "https://192.168.1.1/proxy/protect/integration/v1/cameras")]
    [InlineData("https://192.168.1.1:7443/", "https://192.168.1.1:7443/proxy/protect/integration/v1/cameras")]
    [InlineData("fe80::1", "https://[fe80::1]/proxy/protect/integration/v1/cameras")]
    [InlineData("[fe80::1]:7443", "https://[fe80::1]:7443/proxy/protect/integration/v1/cameras")]
    public void ConsoleAddressesAreUnderstood(string host, string expected)
        => Assert.Equal(expected, ProtectClient.BuildUri(host, "https", "/cameras").ToString());

    [Fact]
    public void EachCameraKeepsItsLatestEvent()
    {
        var status = new ProtectEventStatus();
        status.Record("door", "Doorbell ring on Door: shown");
        status.Record("street", "Vehicle on Street: not shown");
        status.Record("street", "Person on Street: not shown");
        Assert.Equal(new[] { "Person on Street: not shown", "Doorbell ring on Door: shown" }, status.RecentEvents);
        Assert.Equal("Person on Street: not shown", status.LastEvent);
    }

    [Fact]
    public async Task RetryWaitEndsWhenTheSettingsChange()
    {
        var current = "old";
        var clock = Stopwatch.StartNew();
        var wait = ConfigWait.UnlessChangedAsync(TimeSpan.FromSeconds(30), "old", () => current, CancellationToken.None);
        await Task.Delay(200);
        current = "new";
        Assert.True(await wait);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task RetryWaitRunsOutWhenNothingChanges()
        => Assert.False(await ConfigWait.UnlessChangedAsync(TimeSpan.FromMilliseconds(300), "a", () => "a", CancellationToken.None));
}
