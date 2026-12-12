using Jellyfin.Plugin.MediaInsights.Generation;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.MediaInsights.ScheduledTasks;

/// <summary>Reads the library for library connections (no Claude, no web).</summary>
public class BuildConnectionsTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly LibraryConnections _connections;

    public BuildConnectionsTask(LibraryConnections connections)
    {
        _connections = connections;
    }

    public string Name => "Find library connections";

    public string Key => "MediaInsightsConnections";

    public string Description =>
        "Reads who acts in and directs each film and show, and which collections hold them, for the "
        + "library connections on person pages. Uses only the library: no AI, no cost.";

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

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken) =>
        Plugin.Instance?.Configuration.EnableLibraryConnections == false
            ? Task.CompletedTask
            : _connections.BuildAsync(progress, cancellationToken);
}
