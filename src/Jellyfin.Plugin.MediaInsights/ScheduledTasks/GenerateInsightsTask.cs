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
    private readonly ILogger<GenerateInsightsTask> _logger;

    public GenerateInsightsTask(ILibraryManager libraryManager, InsightsGenerator generator, InsightsStore store, BatchRunner batch, ILogger<GenerateInsightsTask> logger)
    {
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
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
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
        // Then titles that lack a language added since they were written (a cheap call each).
        var translate = todo.Count < perRun
            ? items.Where(i => !todo.Contains(i) && _generator.MissingLanguages(i).Count > 0).Take(perRun - todo.Count).ToList()
            : new List<BaseItem>();

        if (todo.Count + translate.Count < perRun && cfg.UpgradeOldTexts)
        {
            // New titles first; leftover slots rewrite titles from an older format.
            todo.AddRange(items.Where(i => !translate.Contains(i) && _generator.NeedsUpgrade(i)).Take(perRun - todo.Count - translate.Count));
        }
        if (cfg.UseBatchApi || _batch.HasPending)
        {
            // A batch left from an earlier run is always finished first, even if batches were turned off since.
            if (_batch.HasPending)
            {
                todo.Clear();
                translate.Clear();
            }

            _logger.LogInformation("Media Insights: {Count} titles to write and {Translate} to translate this run, as a batch", todo.Count, translate.Count);
            try
            {
                await _batch.RunAsync(todo, translate, cfg, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (Anthropic.Exceptions.AnthropicRateLimitException)
            {
                _logger.LogWarning("Media Insights: rate limited by the Claude API; trying again on the next run");
            }

            return;
        }

        _logger.LogInformation("Media Insights: {Count} titles to write and {Translate} to translate this run", todo.Count, translate.Count);
        var total = todo.Count + translate.Count;
        for (var i = 0; i < todo.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = todo[i];
            try
            {
                await _generator.GenerateAsync(item, cancellationToken).ConfigureAwait(false);
            }
            catch (Anthropic.Exceptions.AnthropicRateLimitException)
            {
                _logger.LogWarning("Media Insights: rate limited by the Claude API; the rest waits for the next run");
                break;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogError(e, "Media Insights: {Name} failed", item.Name);
            }

            progress.Report(100.0 * (i + 1) / total);
        }

        for (var i = 0; i < translate.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _generator.TranslateAsync(translate[i], cancellationToken).ConfigureAwait(false);
            }
            catch (Anthropic.Exceptions.AnthropicRateLimitException)
            {
                _logger.LogWarning("Media Insights: rate limited by the Claude API; the rest waits for the next run");
                break;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogError(e, "Media Insights: translating {Name} failed", translate[i].Name);
            }

            progress.Report(100.0 * (todo.Count + i + 1) / total);
        }
    }
}
