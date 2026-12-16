using System;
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
}
