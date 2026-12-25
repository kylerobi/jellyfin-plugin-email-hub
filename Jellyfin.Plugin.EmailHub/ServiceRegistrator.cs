using Jellyfin.Plugin.EmailHub.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.EmailHub;

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddTransient<SameHostRedirects>();
        serviceCollection.AddHttpClient(SameHostRedirects.ClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<SameHostRedirects>();
        serviceCollection.AddSingleton<SeerrClient>();
        serviceCollection.AddSingleton<Mailer>();
        serviceCollection.AddSingleton<EmailLookup>();
        serviceCollection.AddSingleton<StateStore>();
        serviceCollection.AddSingleton<LogStore>();
        serviceCollection.AddSingleton<Notifier>();
        serviceCollection.AddHostedService(p => p.GetRequiredService<Notifier>());
    }
}
