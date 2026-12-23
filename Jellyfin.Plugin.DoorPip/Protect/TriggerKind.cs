namespace Jellyfin.Plugin.DoorPip.Protect;

public enum TriggerKind
{
    Ring,
    Person,
    Package,
    Vehicle,
    Animal,
    Motion
}

public sealed record CameraTrigger(string CameraId, TriggerKind Kind);

public sealed record CameraInfo(string Id, string Name);
