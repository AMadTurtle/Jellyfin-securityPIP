using System;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.DoorPip.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the console address, e.g. 192.168.1.1.</summary>
    public string ProtectHost { get; set; } = string.Empty;

    public string ProtectApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the console's self-signed certificate is accepted. Applies to the console only.</summary>
    public bool AllowSelfSigned { get; set; } = true;

    /// <summary>Gets or sets the go2rtc address. Empty means snapshots only.</summary>
    public string Go2RtcUrl { get; set; } = string.Empty;

    /// <summary>Gets or sets the Protect stream quality: high, medium or low.</summary>
    public string StreamQuality { get; set; } = "medium";

    /// <summary>Gets or sets the cameras that may raise popups. Empty means none.</summary>
    public string[] CameraIds { get; set; } = Array.Empty<string>();

    public bool TriggerRing { get; set; } = true;

    public bool TriggerPerson { get; set; } = true;

    public bool TriggerPackage { get; set; }

    public bool TriggerVehicle { get; set; }

    public bool TriggerAnimal { get; set; }

    /// <summary>Gets or sets a value indicating whether any motion raises a popup, for cameras without smart detection.</summary>
    public bool TriggerMotion { get; set; }

    /// <summary>Gets or sets the corner, numbered as PiPup does: 0 top right, 1 top left, 2 bottom right, 3 bottom left.</summary>
    public int Corner { get; set; }

    /// <summary>Gets or sets the popup width as a percentage of the screen.</summary>
    public int WidthPercent { get; set; } = 28;

    public int DurationSeconds { get; set; } = 20;

    public int CooldownSeconds { get; set; } = 60;

    /// <summary>Gets or sets a value indicating whether popups show in Jellyfin's web interface.</summary>
    public bool EnableWeb { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether a doorbell ring pauses what is playing in Jellyfin's web interface.</summary>
    public bool PauseOnRing { get; set; } = true;

    /// <summary>Gets or sets the non-admin users who may see cameras. Administrators always can.</summary>
    public string[] AllowedUserIds { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the Android TV devices running PiPup, as host or host:port.</summary>
    public string[] TvAddresses { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the secret in webhook URLs. Generated on first start.</summary>
    public string WebhookSecret { get; set; } = string.Empty;

    public bool DebugLogging { get; set; }
}
