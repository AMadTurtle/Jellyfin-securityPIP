using Jellyfin.Plugin.DoorPip.Alerts;
using Jellyfin.Plugin.DoorPip.Protect;
using Jellyfin.Plugin.DoorPip.Web;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.DoorPip;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<ProtectClient>();
        serviceCollection.AddSingleton<Go2RtcClient>();
        serviceCollection.AddSingleton<TvPopupSender>();
        serviceCollection.AddSingleton<AlertService>();
        serviceCollection.AddSingleton<ProtectEventStatus>();
        serviceCollection.AddHostedService<ProtectEventService>();
        serviceCollection.AddSingleton<IStartupFilter, ScriptInjectionFilter>();
    }
}
