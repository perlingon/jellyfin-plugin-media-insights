using Jellyfin.Plugin.MediaInsights.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.MediaInsights;

/// <summary>
/// Media Insights: writes a short critics' consensus, mood, heads-up, awards
/// summary and up to three trivia items for every film and series, and serves
/// them through the Jellyfin API so that third-party clients can show them.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Media Insights";

    public override Guid Id => Guid.Parse("6f0c3a1e-8d2b-4b7a-9c55-2e4f1d7a9b31");

    public override string Description =>
        "Generates a short critics' consensus, mood, heads-up, awards summary, trivia and plot "
        + "summaries for films and shows with Claude, with translations and localized titles and "
        + "taglines, stores them in the .nfo files and serves them through the Jellyfin API for "
        + "third-party clients. Also finds library connections for person pages (directors, co-stars, "
        + "recurring collections) from the library alone.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        // One page with Overview and Settings tabs: the dashboard menu and the Settings button
        // on the Plugins page both open it (the button lands on the Settings tab).
        yield return new PluginPageInfo
        {
            Name = Name,
            DisplayName = "Media Insights",
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html",
            EnableInMainMenu = true,
            MenuIcon = "insights",
        };
    }
}
