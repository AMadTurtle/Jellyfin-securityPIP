using System;
using System.Collections.Generic;
using Jellyfin.Plugin.DoorPip.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.DoorPip;

/// <summary>Shows UniFi Protect cameras in a corner popup when someone is at the door.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    /// <summary>Gets the live configuration, or defaults before the plugin is loaded.</summary>
    public static PluginConfiguration Config => Instance?.Configuration ?? new PluginConfiguration();

    public override string Name => "DoorPip";

    public override string Description => "UniFi Protect doorbell and camera popups while you watch.";

    public override Guid Id => Guid.Parse("7c0d3f5e-2b5a-4b0e-9a61-5d4e8f1c9b27");

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "DoorPip",
            EmbeddedResourcePath = "DoorPip.configPage.html"
        };
    }
}
