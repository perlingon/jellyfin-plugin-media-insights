using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.MediaInsights.Configuration;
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
    private readonly TaskProgress _tracker;
    private readonly RenewalChecker _renewal;
    private readonly RenewalStore _renewalStore;
    private readonly LabelTranslations _labels;

    public GenerateInsightsTask(ILibraryManager libraryManager, InsightsGenerator generator, InsightsStore store, BatchRunner batch, ServerLanguages languages, UiTextStore uiText, UsageLog usage, TaskProgress tracker, RenewalChecker renewal, RenewalStore renewalStore, LabelTranslations labels, ILogger<GenerateInsightsTask> logger)
    {
        _labels = labels;
        _renewal = renewal;
        _renewalStore = renewalStore;
        _tracker = tracker;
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
        "Writes a critics' consensus, mood, heads-up, awards summary and trivia for new films and shows. "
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
        await RenewalFirstAsync(cancellationToken).ConfigureAwait(false);
        await _usage.Prices.RefreshAsync(cancellationToken).ConfigureAwait(false);
        using var run = _usage.BeginRun("generate");
        var status = _tracker.Begin("generate", progress);
        try
        {
            await RunAsync(status, cancellationToken).ConfigureAwait(false);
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
            status.Finish(run.Status, run.Id, _usage);
        }
    }

    /// <summary>
    /// Before writing: the full renewal check when "Run now" asked for it, else a quick TMDB-only
    /// pass when the renewal check has never run (a fresh install), so the writer knows which
    /// series were cancelled. A failure here never stops the generate run.
    /// </summary>
    private async Task RenewalFirstAsync(CancellationToken cancellationToken)
    {
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        var full = RunNow.Take();
        if (!cfg.RenewalCheckOn() || !cfg.EnableSeries
            || !(full || (_renewalStore.ReadState().LastRun is null && !string.IsNullOrWhiteSpace(cfg.TmdbApiKey))))
        {
            return;
        }

        _logger.LogInformation("Media Insights: running the renewal check first ({Kind})", full ? "Run now" : "quick TMDB pass, no renewal run yet");
        try
        {
            await CheckRenewalTask.RunTrackedAsync(_renewal, _usage, _tracker, new Progress<double>(), !full, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "Media Insights: the renewal check before writing failed; writing anyway");
        }
    }

    // The progress bar: 0-5 % picking titles, 5-40 % gathering sources (and lookups for
    // written titles), 40 % while a batch is out, 40-90 % saving or writing titles,
    // 90-100 % translations and fills. A phase with nothing to do hands its share on.
    private async Task RunAsync(RunProgress status, CancellationToken cancellationToken)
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

        try
        {
            await _labels.UpdateAsync(cfg, cancellationToken, status).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException and not CostCapReachedException)
        {
            _logger.LogWarning(e, "Media Insights: could not translate the library's genres and tags; trying again on the next run");
        }

        // Also when the translation stopped early: the rest of the run uses the rest of the bar
        status.EndLead();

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

        status.Phase("selecting", 0, 5);

        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = kinds.ToArray(),
            Recursive = true,
            IsVirtualItem = false,
            OrderBy = new[] { (ItemSortBy.DateCreated, SortOrder.Descending) },
        });

        foreach (var (item, n) in items.Select((item, n) => (item, n)))
        {
            if (n % 200 == 0)
            {
                status.At((double)n / Math.Max(1, items.Count));
            }

            _store.AddTitleIfMissing(item);
            if (cfg.WriteToNfo)
            {
                _store.EnsureNfo(item);
            }
        }

        // A batch left from an earlier run (stopped by a restart or the cost cap) is finished
        // first, even if batches were turned off since. Titles added meanwhile are then picked
        // in this same run instead of waiting for the next one.
        if (_batch.HasPending)
        {
            _logger.LogInformation("Media Insights: finishing a batch from an earlier run first");
            try
            {
                await _batch.RunAsync(Array.Empty<BaseItem>(), Array.Empty<FillJob>(), cfg, status, cancellationToken).ConfigureAwait(false);
            }
            catch (Anthropic.Exceptions.AnthropicRateLimitException)
            {
                MarkRateLimited();
                _logger.LogWarning("Media Insights: rate limited by the Claude API; trying again on the next run");
            }

            if (_batch.HasPending)
            {
                await SyncOverviewsAsync(items, status, cancellationToken).ConfigureAwait(false);
                return;
            }

            status.Phase("selecting", 5, 5);
        }

        // New titles always come first. Rewrites (older formats, outdated parts, fills) only take
        // the slots new titles leave, and stop at their share of the monthly cost cap so they
        // never use up what new titles need.
        var perRun = Math.Max(1, cfg.TitlesPerRun);
        var todo = items.Where(_generator.NeedsWork).Take(perRun).ToList();
        var newCount = todo.Count;
        var rewrites = !_usage.RewriteShareReached(cfg);
        if (!rewrites)
        {
            _logger.LogInformation(
                "Media Insights: this month's cost has reached {Share:P0} of the cap; rewrites wait for next month, the rest is kept for new titles",
                FixedSettings.RewriteCapShare);
        }

        if (todo.Count < perRun && rewrites)
        {
            // Leftover slots first rewrite titles from an older format; the rewrite also
            // brings the plot, languages and titles, so they need no fill of their own.
            todo.AddRange(items.Where(i => !todo.Contains(i) && _generator.NeedsUpgrade(i)).Take(perRun - todo.Count));
        }

        var fill = new List<FillJob>();
        var batchMode = cfg.UseBatchApi;
        _logger.LogInformation(
            "Media Insights: run started, {Items} titles in the library, {New} new and {Old} older ones to write this run",
            items.Count,
            newCount,
            todo.Count - newCount);
        if (todo.Count < perRun)
        {
            var candidates = items.Where(i => !todo.Contains(i) && !_generator.NeedsUpgrade(i) && (rewrites ? _generator.NeedsFill(i) : _generator.NeedsFreeFill(i))).ToList();
            var needFill = candidates.Count;
            if (needFill > 0)
            {
                // In a batch run the lookups share 5-40 % with gathering the new titles' sources.
                var lookupsTo = batchMode && todo.Count > 0 ? 5 + (35.0 * Math.Min(needFill, perRun) / (Math.Min(needFill, perRun) + todo.Count)) : 40;
                status.Phase("lookups", 5, lookupsTo, Math.Min(needFill, perRun - todo.Count));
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
                    status.Working(item.Name);
                    if (looked++ % 10 == 0)
                    {
                        // Most written titles need no fill, so the bar follows the candidates looked at.
                        status.At(Math.Max((double)looked / needFill, (double)fill.Count / Math.Max(1, perRun - todo.Count)));
                    }

                    try
                    {
                        if (await _generator.PrepareFillAsync(item, cancellationToken, wikidata.GetValueOrDefault(item.Id)).ConfigureAwait(false) is { } job && rewrites)
                        {
                            fill.Add(job);
                            status.Step(item.Name);
                        }
                    }
                    catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
                    {
                        _logger.LogWarning("Media Insights: filling in stopped at {Name}, continuing on the next run: {Error}", item.Name, e.Message);
                        stop = true;
                        break;
                    }

                    // Without rewrites only free lookups are left; they stop at the same number of titles.
                    if (todo.Count + fill.Count >= perRun || (!rewrites && todo.Count + looked >= perRun))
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

        if (batchMode)
        {
            _logger.LogInformation("Media Insights: {Count} titles to write and {Fill} to fill in this run, as a batch", todo.Count, fill.Count);
            try
            {
                await _batch.RunAsync(todo, fill, cfg, status, cancellationToken).ConfigureAwait(false);
            }
            catch (Anthropic.Exceptions.AnthropicRateLimitException)
            {
                MarkRateLimited();
                _logger.LogWarning("Media Insights: rate limited by the Claude API; trying again on the next run");
            }
        }
        else
        {
            await RunNowAsync(todo, fill, status, cancellationToken).ConfigureAwait(false);
        }

        await SyncOverviewsAsync(items, status, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Keep Jellyfin's overview in line with the OverviewMode setting (or put the original back).</summary>
    private async Task SyncOverviewsAsync(IReadOnlyList<BaseItem> items, RunProgress status, CancellationToken cancellationToken)
    {
        status.Phase("overview", 100, 100, items.Count);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            status.Step();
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

    private void MarkRateLimited()
    {
        if (UsageLog.Run is { } run)
        {
            run.Status = "ratelimited";
        }
    }

    private void MarkCap()
    {
        if (UsageLog.Run is { } run)
        {
            run.Status = "cap";
        }
    }

    private async Task RunNowAsync(List<BaseItem> todo, List<FillJob> fill, RunProgress status, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Media Insights: {Count} titles to write and {Fill} to fill in this run", todo.Count, fill.Count);

        // Without batches each title gathers its sources and is written in one go: 40-90 %,
        // or up to 100 % when there is nothing to fill in.
        status.Phase("gathering", 40, 40, todo.Count);
        var wikidata = await _generator.PrefetchAsync(todo, forWriting: true, cancellationToken).ConfigureAwait(false);
        status.Phase("writing", 40, fill.Count > 0 ? 90 : 100, todo.Count);
        for (var i = 0; i < todo.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = todo[i];
            status.Working(item.Name);
            try
            {
                await _generator.GenerateAsync(item, cancellationToken, wikidata.GetValueOrDefault(item.Id)).ConfigureAwait(false);
                status.Count(c => c.Written++);
            }
            catch (SourcesFailedException)
            {
                _logger.LogInformation("{Name}: a source could not be reached, left for the next run", item.Name);
                status.Count(c => c.Skipped++);
            }
            catch (Anthropic.Exceptions.AnthropicRateLimitException)
            {
                MarkRateLimited();
                _logger.LogWarning("Media Insights: rate limited by the Claude API; the rest waits for the next run");
                return;
            }
            catch (CostCapReachedException e)
            {
                MarkCap();
                _logger.LogWarning("Media Insights: run stopped: {Reason}", e.Message);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogError(e, "Media Insights: {Name} failed", item.Name);
                status.Count(c => c.Failed++);
            }

            status.Step();
        }

        status.Phase("filling", todo.Count > 0 ? 90 : 40, 100, fill.Count);
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        for (var i = 0; i < fill.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_usage.RewriteShareReached(cfg))
            {
                _logger.LogInformation("Media Insights: rewrites reached their share of the monthly cost cap; {Count} fills wait for next month", fill.Count - i);
                return;
            }

            var job = fill[i];
            status.Working(job.Name);
            try
            {
                if (_libraryManager.GetItemById(job.ItemId) is { } item && _store.Read(item) is { } english)
                {
                    using var forItem = UsageLog.ForItem(item);
                    var result = await _generator.Writer.FillAsync(english, job, item.Overview, Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration(), cancellationToken).ConfigureAwait(false);
                    await _generator.ApplyFillAsync(item, job, result, cancellationToken).ConfigureAwait(false);
                    status.Count(c => c.Filled++);
                }
            }
            catch (Anthropic.Exceptions.AnthropicRateLimitException)
            {
                MarkRateLimited();
                _logger.LogWarning("Media Insights: rate limited by the Claude API; the rest waits for the next run");
                return;
            }
            catch (CostCapReachedException e)
            {
                MarkCap();
                _logger.LogWarning("Media Insights: run stopped: {Reason}", e.Message);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogError(e, "Media Insights: filling in {Name} failed", job.Name);
                status.Count(c => c.Failed++);
            }

            status.Step();
        }
    }
}
