using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Jellyfin.Plugin.DoorPip.Protect;

/// <summary>
/// Turns Protect's event messages into triggers. Protect sends one "add" and then partial "update"
/// messages, and may only add "person" in an update, so events are remembered by id.
/// </summary>
public sealed class ProtectEventTracker
{
    private const int MaxRemembered = 500;
    private readonly Dictionary<string, Remembered> _events = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    public IReadOnlyList<CameraTrigger> Process(string json)
    {
        var result = new List<CameraTrigger>();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("item", out var item)
            || item.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        var id = GetString(item, "id");
        if (id is null || GetString(root, "type") == "remove")
        {
            return result;
        }

        var ended = item.TryGetProperty("end", out var end) && end.ValueKind == JsonValueKind.Number;
        if (!_events.TryGetValue(id, out var known))
        {
            // An event first heard of when it ends started before we connected: too late to show.
            if (ended && GetString(root, "type") == "update")
            {
                return result;
            }

            known = new Remembered();
            _events[id] = known;
            _order.Enqueue(id);
            if (_order.Count > MaxRemembered)
            {
                _events.Remove(_order.Dequeue());
            }
        }

        known.Device = GetString(item, "device") ?? known.Device;
        known.Type = GetString(item, "type") ?? known.Type;

        if (string.Equals(known.Type, "ring", StringComparison.OrdinalIgnoreCase))
        {
            known.Pending.Add(TriggerKind.Ring);
        }

        // Plain motion is all that third-party (ONVIF) cameras report without an AI Port.
        if (string.Equals(known.Type, "motion", StringComparison.OrdinalIgnoreCase))
        {
            known.Pending.Add(TriggerKind.Motion);
        }

        if (item.TryGetProperty("smartDetectTypes", out var types) && types.ValueKind == JsonValueKind.Array)
        {
            foreach (var type in types.EnumerateArray())
            {
                if (type.ValueKind == JsonValueKind.String && MapSmartType(type.GetString()) is { } kind)
                {
                    known.Pending.Add(kind);
                }
            }
        }

        if (known.Device is null)
        {
            return result;
        }

        foreach (var kind in known.Pending)
        {
            if (known.Sent.Add(kind))
            {
                result.Add(new CameraTrigger(known.Device, kind));
            }
        }

        known.Pending.Clear();
        return result;
    }

    private static TriggerKind? MapSmartType(string? type) => type switch
    {
        "person" or "face" => TriggerKind.Person,
        "package" => TriggerKind.Package,
        "vehicle" or "licensePlate" or "license_plate" => TriggerKind.Vehicle,
        "animal" => TriggerKind.Animal,
        _ => null
    };

    private static string? GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed class Remembered
    {
        public string? Device { get; set; }

        public string? Type { get; set; }

        public HashSet<TriggerKind> Pending { get; } = new();

        public HashSet<TriggerKind> Sent { get; } = new();
    }
}
