using Jellyfin.Plugin.MediaInsights.Generation;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.MediaInsights.ScheduledTasks;

/// <summary>Checks whether series are renewed, ending, cancelled or revived.</summary>
public class CheckRenewalTask : IScheduledTask
{
    private readonly RenewalChecker _checker;

    public CheckRenewalTask(RenewalChecker checker)
    {
        _checker = checker;
    }

    public string Name => "Check renewal status";

    public string Key => "MediaInsightsRenewal";

    public string Description =>
        "Checks whether running and recently ended series are renewed, ending or cancelled: TMDB first, "
        + "a web search only when TMDB doesn't tell. Optionally watches ended series for revivals.";

    public string Category => "Media Insights";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(5).Ticks,
        };
    }

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken) =>
        _checker.RunAsync(progress, cancellationToken);
}
