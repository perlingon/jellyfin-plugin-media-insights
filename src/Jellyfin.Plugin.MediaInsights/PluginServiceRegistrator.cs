using Jellyfin.Plugin.MediaInsights.Generation;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.MediaInsights;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<InsightsStore>();
        serviceCollection.AddSingleton<Sources>();
        serviceCollection.AddSingleton<PriceTable>();
        serviceCollection.AddSingleton<UsageLog>();
        serviceCollection.AddSingleton<ClaudeWriter>();
        serviceCollection.AddSingleton<InsightsGenerator>();
        serviceCollection.AddSingleton<BatchRunner>();
        serviceCollection.AddSingleton<TaskProgress>();
        serviceCollection.AddSingleton<RenewalStore>();
        serviceCollection.AddSingleton<SeriesTypes>();
        serviceCollection.AddSingleton<LibraryConnections>();
        serviceCollection.AddSingleton<TmdbConnections>();
        serviceCollection.AddSingleton<RenewalChecker>();
        serviceCollection.AddSingleton<ServerLanguages>();
        serviceCollection.AddSingleton<UiTextStore>();
        serviceCollection.AddSingleton<LabelTranslations>();
        serviceCollection.AddHostedService<UiTextStartup>();
        serviceCollection.AddHostedService<NewItemWatcher>();
        serviceCollection.AddHostedService<Web.WebUiInjector>();
        serviceCollection.AddTransient<Microsoft.AspNetCore.Hosting.IStartupFilter, Web.FreshIndexStartupFilter>();
    }
}
