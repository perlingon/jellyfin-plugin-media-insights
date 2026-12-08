using Jellyfin.Plugin.MediaInsights.Generation;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.MediaInsights.ScheduledTasks;

/// <summary>Checks whether series are renewed, ending, cancelled or revived.</summary>
public class CheckRenewalTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly RenewalChecker _checker;
    private readonly UsageLog _usage;
    private readonly TaskProgress _tracker;

    public CheckRenewalTask(RenewalChecker checker, UsageLog usage, TaskProgress tracker)
    {
        _tracker = tracker;
        _checker = checker;
        _usage = usage;
    }

    public string Name => "Check renewal status";

    public string Key => "MediaInsightsRenewal";

    public string Description =>
        "Checks whether running and recently ended series are renewed, ending or cancelled: TMDB first, "
        + "a web search only when TMDB doesn't tell. Optionally watches ended series for revivals.";

    public string Category => "Media Insights";

    /// <summary>Hidden from Dashboard &gt; Scheduled Tasks while the renewal check is turned off.</summary>
    public bool IsHidden => Plugin.Instance?.Configuration.EnableRenewalCheck == false;

    public bool IsEnabled => true;

    public bool IsLogged => true;

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(3).Ticks, // before "Generate media insights" (4:00), so the writer knows how series ended
        };
    }

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken) =>
        RunTrackedAsync(_checker, _usage, _tracker, progress, false, cancellationToken);

    /// <summary>
    /// One renewal run with its own usage record and status-box entry; also used by the generate
    /// task for its quick first pass and for "Run now".
    /// </summary>
    internal static async Task RunTrackedAsync(RenewalChecker checker, UsageLog usage, TaskProgress tracker, IProgress<double> progress, bool tmdbOnly, CancellationToken cancellationToken, IReadOnlyCollection<Guid>? only = null)
    {
        await usage.Prices.RefreshAsync(cancellationToken).ConfigureAwait(false);
        using var run = usage.BeginRun("renewal");
        var status = tracker.Begin("renewal", progress);
        try
        {
            await checker.RunAsync(status, cancellationToken, tmdbOnly, only).ConfigureAwait(false);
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
        finally
        {
            status.Finish(run.Status, run.Id, usage);
        }
    }
}
