using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MediaInsights.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>Gathers facts, trivia and awards for a title and has Claude write its insights.</summary>
public class InsightsGenerator
{
    private readonly ILibraryManager _libraryManager;
    private readonly InsightsStore _store;
    private readonly Sources _sources;
    private readonly ClaudeWriter _writer;
    private readonly ILogger<InsightsGenerator> _logger;

    public InsightsGenerator(
        ILibraryManager libraryManager,
        InsightsStore store,
        Sources sources,
        ClaudeWriter writer,
        ILogger<InsightsGenerator> logger)
    {
        _libraryManager = libraryManager;
        _store = store;
        _sources = sources;
        _writer = writer;
        _logger = logger;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    public static bool IsSupported(BaseItem item) =>
        (item is Movie && Config.EnableMovies) || (item is Series && Config.EnableSeries);

    /// <summary>True when the title has no insights yet, or Claude didn't know it and it is time to retry.</summary>
    public bool NeedsWork(BaseItem item)
    {
        var existing = _store.Read(item);
        if (existing is null)
        {
            return true;
        }

        return existing.Skip == "unknown"
            && (DateTime.UtcNow - existing.Generated).TotalDays >= Config.RetryUnknownDays;
    }

    /// <summary>
    /// Whether the title has texts from an older format (e.g. without the short
    /// consensus) and should be rewritten once new titles are done.
    /// </summary>
    public bool NeedsUpgrade(BaseItem item)
    {
        var existing = _store.Read(item);
        return existing is not null && existing.Skip is null && existing.Version < Insights.FormatVersion;
    }

    /// <summary>
    /// Generate and store insights for one title.
    /// </summary>
    /// <param name="item">A movie or series.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<Insights> GenerateAsync(BaseItem item, CancellationToken ct)
    {
        var cfg = Config;
        var name = $"{item.Name} ({item.ProductionYear})";
        var people = _libraryManager.GetPeople(item);
        List<string> Names(PersonKind kind) => people.Where(p => p.Type == kind && !string.IsNullOrEmpty(p.Name)).Select(p => p.Name).ToList();
        var directors = Names(PersonKind.Director);
        var cast = Names(PersonKind.Actor);
        var crew = Names(PersonKind.Composer).Concat(Names(PersonKind.Writer)).Concat(Names(PersonKind.Producer)).ToList();

        var imdb = item.GetProviderId(MetadataProvider.Imdb);

        // Trivia candidates from the English Wikipedia article (found via Wikidata).
        List<TriviaItem> raw = new();
        string? articleUrl = null;
        if (cfg.FetchWikipediaTrivia && imdb is not null)
        {
            try
            {
                var article = await _sources.WikipediaArticleAsync(imdb, ct).ConfigureAwait(false);
                if (article is { } a)
                {
                    var sections = await _sources.WikipediaTriviaSectionsAsync(a.Title, ct).ConfigureAwait(false);
                    raw = await _writer.ExtractTriviaAsync(item.Name, item.ProductionYear, sections, cfg, ct).ConfigureAwait(false);
                    articleUrl = raw.Count > 0 ? a.Url : null;
                    _logger.LogInformation("{Name}: {Count} trivia candidates from {Url}", name, raw.Count, a.Url);
                }
                else
                {
                    _logger.LogInformation("{Name}: no English Wikipedia article found", name);
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("{Name}: Wikipedia failed: {Error}", name, e.Message);
            }
        }

        var candidates = Trivia.Select(raw, cfg, directors, cast, crew);

        List<AwardRow>? awards = null;
        if (cfg.FetchWikidataAwards && imdb is not null)
        {
            try
            {
                awards = await _sources.WikidataAwardsAsync(imdb, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("{Name}: Wikidata failed: {Error}", name, e.Message);
            }
        }

        var facts = new TitleFacts
        {
            Type = item is Series ? "series" : "film",
            Title = item.Name,
            Year = item.ProductionYear,
            Genres = item.Genres,
            Overview = item.Overview,
            Ids = item.ProviderIds,
            Director = directors,
            Cast = cast.Take(15).ToList(),
        };

        var result = await _writer.WriteAsync(facts, candidates, awards, cfg, ct).ConfigureAwait(false);
        result.TriviaSource = result.Trivia.Count > 0 ? articleUrl : null;
        _store.Write(item, result, cfg.WriteToNfo);
        _logger.LogInformation("{Name}: insights {Result}", name, result.Skip is null ? "written" : "skipped (" + result.Skip + ")");
        return result;
    }
}
