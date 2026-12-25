using Jellyfin.Plugin.MediaInsights.Generation;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.MediaInsights.ScheduledTasks;

/// <summary>
/// Reads the library for library connections (no Claude; no web unless films outside the library
/// are on, when it also fetches filmographies from TMDb).
/// </summary>
public class BuildConnectionsTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly LibraryConnections _connections;

    private readonly TmdbConnections _tmdb;

    public BuildConnectionsTask(LibraryConnections connections, TmdbConnections tmdb)
    {
        _tmdb = tmdb;
        _connections = connections;
    }

    public string Name => "Find library connections";

    public string Key => "MediaInsightsConnections";

    public string Description =>
        "Reads who acts in and directs each film and show, and which collections hold them, for the "
        + "library connections on person pages. No AI, no cost. With films outside the library turned on, "
        + "also fetches from TMDb the filmographies of everyone with two or more films.";

    public string Category => "Media Insights";

    /// <summary>Hidden from Dashboard &gt; Scheduled Tasks while library connections are turned off.</summary>
    public bool IsHidden => Plugin.Instance?.Configuration.EnableLibraryConnections == false;

    public bool IsEnabled => true;

    public bool IsLogged => true;

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(2).Ticks,
        };
    }

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        if (!cfg.EnableLibraryConnections)
        {
            return Task.CompletedTask;
        }

        // With films outside the library on, filmographies are fetched ahead from TMDb
        return cfg.ConnectionsOutsideLibrary && !string.IsNullOrWhiteSpace(cfg.TmdbApiKey)
            ? _connections.BuildAsync(progress, cancellationToken, (run, ct) => _tmdb.PrefetchAsync(cfg.TmdbApiKey, run, ct))
            : _connections.BuildAsync(progress, cancellationToken);
    }
}
