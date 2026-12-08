using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.MediaInsights.Generation;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.ScheduledTasks;

/// <summary>Writes insights for the newest titles that don't have any yet.</summary>
public class GenerateInsightsTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly InsightsGenerator _generator;
    private readonly InsightsStore _store;
    private readonly BatchRunner _batch;
    private readonly UsageLog _usage;
    private readonly ILogger<GenerateInsightsTask> _logger;
    private readonly ServerLanguages _languages;
    private readonly UiTextStore _uiText;

    public GenerateInsightsTask(ILibraryManager libraryManager, InsightsGenerator generator, InsightsStore store, BatchRunner batch, ServerLanguages languages, UiTextStore uiText, UsageLog usage, ILogger<GenerateInsightsTask> logger)
    {
        _languages = languages;
        _uiText = uiText;
        _usage = usage;
        _batch = batch;
        _store = store;
        _libraryManager = libraryManager;
        _generator = generator;
        _logger = logger;
    }

    public string Name => "Generate media insights";

    public string Key => "MediaInsightsGenerate";

    public string Description =>
        "Writes a critics' consensus, mood, heads-up, awards summary and trivia for new films and series. "
        + "Newest titles first, up to the number per run set on the plugin page.";

    public string Category => "Media Insights";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(4).Ticks,
        };
    }

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        await _usage.Prices.RefreshAsync(cancellationToken).ConfigureAwait(false);
        using var run = _usage.BeginRun("generate");
        try
        {
            await RunAsync(progress, cancellationToken).ConfigureAwait(false);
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

    private async Task RunAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        try
        {
            await UiTextStartup.EnsureAllAsync(_languages, _uiText, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "Media Insights: could not write the fixed wording for the server's languages");
        }

        var kinds = new List<BaseItemKind>();
        if (cfg.EnableMovies)
        {
            kinds.Add(BaseItemKind.Movie);
        }

        if (cfg.EnableSeries)
        {
            kinds.Add(BaseItemKind.Series);
        }

        if (kinds.Count == 0)
        {
            return;
        }

        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = kinds.ToArray(),
            Recursive = true,
            IsVirtualItem = false,
            OrderBy = new[] { (ItemSortBy.DateCreated, SortOrder.Descending) },
        });

        foreach (var item in items)
        {
            _store.AddTitleIfMissing(item);
            if (cfg.WriteToNfo)
            {
                _store.EnsureNfo(item);
            }
        }

        var perRun = Math.Max(1, cfg.TitlesPerRun);
        var todo = items.Where(_generator.NeedsWork).Take(perRun).ToList();
        var newCount = todo.Count;
        if (todo.Count < perRun && cfg.UpgradeOldTexts && !_batch.HasPending)
        {
            // Leftover slots first rewrite titles from an older format; the rewrite also
            // brings the plot, languages and titles, so they need no fill of their own.
            todo.AddRange(items.Where(i => !todo.Contains(i) && _generator.NeedsUpgrade(i)).Take(perRun - todo.Count));
        }

        var fill = new List<FillJob>();
        var lookupShare = 0.0;
        _logger.LogInformation(
            "Media Insights: run started, {Items} titles in the library, {New} new and {Old} older ones to write this run{Pending}",
            items.Count,
            newCount,
            todo.Count - newCount,
            _batch.HasPending ? "; a batch from an earlier run is finished first" : string.Empty);
        if (todo.Count < perRun && !_batch.HasPending)
        {
            var candidates = items.Where(i => !todo.Contains(i) && !_generator.NeedsUpgrade(i) && _generator.NeedsFill(i)).ToList();
            var needFill = candidates.Count;
            if (needFill > 0)
            {
                // The lookups get the first part of the progress bar, sized by how much
                // of the run they are likely to be (a few seconds each vs. a Claude call).
                lookupShare = Math.Clamp(100.0 * needFill / (needFill + (perRun * 5.0)), 10, 70);
                _logger.LogInformation("Media Insights: {Count} written titles lack a plot, a language, a localized title or tagline; looking them up (Wikidata, OMDb, TMDb)", needFill);
            }

            // Titles written earlier that lack something added since (a plot, a language,
            // a localized title or tagline). Lookups that need no Claude are done here and
            // don't count against the titles per run.
            var looked = 0;
            var stop = false;
            foreach (var chunk in candidates.Chunk(50))
            {
                // Titles and original languages for 50 titles in one Wikidata query.
                var wikidata = await _generator.PrefetchAsync(chunk, forWriting: false, cancellationToken).ConfigureAwait(false);
                foreach (var item in chunk)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress.Report(lookupShare * Math.Min(1.0, (double)looked++ / needFill));

                    try
                    {
                        if (await _generator.PrepareFillAsync(item, cancellationToken, wikidata.GetValueOrDefault(item.Id)).ConfigureAwait(false) is { } job)
                        {
                            fill.Add(job);
                        }
                    }
                    catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
                    {
                        _logger.LogWarning("Media Insights: filling in stopped at {Name}, continuing on the next run: {Error}", item.Name, e.Message);
                        stop = true;
                        break;
                    }

                    if (todo.Count + fill.Count >= perRun)
                    {
                        stop = true;
                        break;
                    }
                }

                if (stop)
                {
                    break;
                }
            }
        }

        progress.Report(lookupShare);
        var rest = new ScaledProgress(progress, lookupShare, 100 - lookupShare);

        if (cfg.UseBatchApi || _batch.HasPending)
        {
            // A batch left from an earlier run is always finished first, even if batches were turned off since.
            if (_batch.HasPending)
            {
                todo.Clear();
                fill.Clear();
            }

            _logger.LogInformation("Media Insights: {Count} titles to write and {Fill} to fill in this run, as a batch", todo.Count, fill.Count);
            try
            {
                await _batch.RunAsync(todo, fill, cfg, rest, cancellationToken).ConfigureAwait(false);
            }
            catch (Anthropic.Exceptions.AnthropicRateLimitException)
            {
                _logger.LogWarning("Media Insights: rate limited by the Claude API; trying again on the next run");
            }
        }
        else
        {
            await RunNowAsync(todo, fill, rest, cancellationToken).ConfigureAwait(false);
        }

        // Keep Jellyfin's overview in line with the OverviewMode setting (or put the original back).
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _generator.SyncOverviewAsync(item, _store.Read(item), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogWarning("Media Insights: updating the overview of {Name} failed: {Error}", item.Name, e.Message);
            }
        }
    }

    private async Task RunNowAsync(List<BaseItem> todo, List<FillJob> fill, IProgress<double> progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Media Insights: {Count} titles to write and {Fill} to fill in this run", todo.Count, fill.Count);
        var total = Math.Max(1, todo.Count + fill.Count);
        var wikidata = await _generator.PrefetchAsync(todo, forWriting: true, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < todo.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = todo[i];
            try
            {
                await _generator.GenerateAsync(item, cancellationToken, wikidata.GetValueOrDefault(item.Id)).ConfigureAwait(false);
            }
            catch (Anthropic.Exceptions.AnthropicRateLimitException)
            {
                _logger.LogWarning("Media Insights: rate limited by the Claude API; the rest waits for the next run");
                return;
            }
            catch (CostCapReachedException e)
            {
                _logger.LogWarning("Media Insights: run stopped: {Reason}", e.Message);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogError(e, "Media Insights: {Name} failed", item.Name);
            }

            progress.Report(100.0 * (i + 1) / total);
        }

        for (var i = 0; i < fill.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var job = fill[i];
            try
            {
                if (_libraryManager.GetItemById(job.ItemId) is { } item && _store.Read(item) is { } english)
                {
                    using var forItem = UsageLog.ForItem(item);
                    var result = await _generator.Writer.FillAsync(english, job, item.Overview, Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration(), cancellationToken).ConfigureAwait(false);
                    await _generator.ApplyFillAsync(item, job, result, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Anthropic.Exceptions.AnthropicRateLimitException)
            {
                _logger.LogWarning("Media Insights: rate limited by the Claude API; the rest waits for the next run");
                return;
            }
            catch (CostCapReachedException e)
            {
                _logger.LogWarning("Media Insights: run stopped: {Reason}", e.Message);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogError(e, "Media Insights: filling in {Name} failed", job.Name);
            }

            progress.Report(100.0 * (todo.Count + i + 1) / total);
        }
    }
}

/// <summary>Maps 0-100 of a later phase onto part of the task's progress bar.</summary>
internal sealed class ScaledProgress : IProgress<double>
{
    private readonly IProgress<double> _inner;
    private readonly double _from;
    private readonly double _span;

    public ScaledProgress(IProgress<double> inner, double from, double span)
    {
        _inner = inner;
        _from = from;
        _span = span;
    }

    public void Report(double value) => _inner.Report(_from + (_span * Math.Clamp(value, 0, 100) / 100));
}
