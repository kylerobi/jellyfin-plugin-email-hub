using Jellyfin.Plugin.RequestAvailable.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.RequestAvailable;

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<SeerrClient>();
        serviceCollection.AddSingleton<Mailer>();
        serviceCollection.AddSingleton<EmailLookup>();
        serviceCollection.AddSingleton<StateStore>();
        serviceCollection.AddSingleton<Notifier>();
        serviceCollection.AddHostedService(p => p.GetRequiredService<Notifier>());
    }
}
