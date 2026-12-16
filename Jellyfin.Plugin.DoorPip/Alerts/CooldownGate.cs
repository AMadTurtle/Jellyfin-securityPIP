using System;
using System.Collections.Generic;
using Jellyfin.Plugin.DoorPip.Protect;

namespace Jellyfin.Plugin.DoorPip.Alerts;

/// <summary>
/// Stops repeat popups. Rings are timed separately from detections, so a visitor who was already
/// shown walking up still raises a popup when they press the button.
/// </summary>
public sealed class CooldownGate
{
    private static readonly TimeSpan RingGap = TimeSpan.FromSeconds(5);
    private readonly Dictionary<(string Camera, bool Ring), DateTimeOffset> _last = new();
    private readonly object _lock = new();

    public bool TryPass(string cameraId, TriggerKind kind, TimeSpan cooldown, DateTimeOffset now)
    {
        var ring = kind == TriggerKind.Ring;
        lock (_lock)
        {
            if (_last.TryGetValue((cameraId, ring), out var last) && now - last < (ring ? RingGap : cooldown))
            {
                return false;
            }

            _last[(cameraId, ring)] = now;
            if (ring)
            {
                // Someone at the button is also a person in view; don't replace the ring popup with that.
                _last[(cameraId, false)] = now;
            }

            return true;
        }
    }
}
