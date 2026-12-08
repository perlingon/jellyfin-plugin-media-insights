using Jellyfin.Plugin.MediaInsights.Generation;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.MediaInsights.ScheduledTasks;

/// <summary>Checks whether series are renewed, ending, cancelled or revived.</summary>
public class CheckRenewalTask : IScheduledTask
{
    private readonly RenewalChecker _checker;
    private readonly UsageLog _usage;

    public CheckRenewalTask(RenewalChecker checker, UsageLog usage)
    {
        _checker = checker;
        _usage = usage;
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

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        await _usage.Prices.RefreshAsync(cancellationToken).ConfigureAwait(false);
        using var run = _usage.BeginRun("renewal");
        try
        {
            await _checker.RunAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            run.Status = "cancelled";
            throw;
        }
        catch
        {
            run.Status = "failed";
            throw;
        }
    }
}
