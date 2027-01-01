using Jellyfin.Plugin.EmailHub.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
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
        serviceCollection.AddSingleton<SeerrAddresses>();
        serviceCollection.AddSingleton<EmailLookup>();
        serviceCollection.AddSingleton<StateStore>();
        serviceCollection.AddSingleton<LogStore>();
        serviceCollection.AddSingleton<IssueNotifier>();
        serviceCollection.AddSingleton<DeclineNotifier>();
        serviceCollection.AddSingleton<Notifier>();
        serviceCollection.AddTransient<IStartupFilter, SendAddressHook>();
        serviceCollection.AddHostedService(p => p.GetRequiredService<Notifier>());
    }
}
