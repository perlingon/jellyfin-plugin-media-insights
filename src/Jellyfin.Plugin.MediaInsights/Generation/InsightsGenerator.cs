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

    /// <summary>Configured languages this title has English texts for but no translation yet.</summary>
    public List<string> MissingLanguages(BaseItem item)
    {
        var wanted = Insights.ParseLanguages(Config.Languages);
        if (wanted.Count == 0)
        {
            return wanted;
        }

        var existing = _store.Read(item);
        if (existing is null || existing.Skip is not null)
        {
            return new();
        }

        return wanted.Where(l => existing.Translations is null || !existing.Translations.ContainsKey(l)).ToList();
    }

    /// <summary>Translate a title's English texts into the languages it lacks, right away.</summary>
    public async Task TranslateAsync(BaseItem item, CancellationToken ct)
    {
        var missing = MissingLanguages(item);
        if (missing.Count == 0 || _store.Read(item) is not { } existing)
        {
            return;
        }

        var translated = await _writer.TranslateAsync(existing, missing, Config, ct).ConfigureAwait(false);
        SaveTranslations(item, existing, translated);
    }

    /// <summary>Add translations to the stored texts of a title.</summary>
    public void SaveTranslations(BaseItem item, Insights existing, Dictionary<string, InsightsText> translated)
    {
        existing.Translations ??= new();
        foreach (var (lang, t) in translated)
        {
            existing.Translations[lang] = t;
        }

        _store.Write(item, existing, Config.WriteToNfo);
        _logger.LogInformation("{Name} ({Year}): translated into {Languages}", item.Name, item.ProductionYear, string.Join(", ", translated.Keys));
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

    /// <summary>Generate and store insights for one title, right away.</summary>
    /// <param name="item">A movie or series.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<Insights> GenerateAsync(BaseItem item, CancellationToken ct)
    {
        var cfg = Config;
        var prepared = await PrepareAsync(item, cfg, ct).ConfigureAwait(false);
        if (prepared.SourcesFailed)
        {
            throw new InvalidOperationException("Wikipedia or Wikidata could not be reached; the title is left for the next run.");
        }

        if (!string.IsNullOrWhiteSpace(prepared.Sections))
        {
            try
            {
                prepared.Raw = await _writer.ExtractTriviaAsync(item.Name, item.ProductionYear, prepared.Sections, cfg, ct).ConfigureAwait(false);
                LogCandidates(prepared);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("{Name}: drawing trivia failed: {Error}", prepared.Name, e.Message);
            }
        }

        var result = await _writer.WriteAsync(prepared.Facts, Candidates(prepared, cfg), prepared.Awards, cfg, ct).ConfigureAwait(false);
        return Save(item, prepared, result, cfg);
    }

    /// <summary>
    /// Everything that doesn't need Claude: people, the Wikipedia sections and
    /// Wikidata awards.
    /// </summary>
    public async Task<PreparedTitle> PrepareAsync(BaseItem item, PluginConfiguration cfg, CancellationToken ct)
    {
        var name = $"{item.Name} ({item.ProductionYear})";
        var people = _libraryManager.GetPeople(item);
        List<string> Names(PersonKind kind) => people.Where(p => p.Type == kind && !string.IsNullOrEmpty(p.Name)).Select(p => p.Name).ToList();
        var p = new PreparedTitle
        {
            ItemId = item.Id,
            Name = name,
            Directors = Names(PersonKind.Director),
            Cast = Names(PersonKind.Actor),
            Crew = Names(PersonKind.Composer).Concat(Names(PersonKind.Writer)).Concat(Names(PersonKind.Producer)).ToList(),
        };

        var ids = new TitleIds
        {
            Imdb = item.GetProviderId(MetadataProvider.Imdb),
            Tmdb = item.GetProviderId(MetadataProvider.Tmdb),
            IsSeries = item is Series,
            Name = item.Name,
            Year = item.ProductionYear,
        };

        // Trivia candidates come from the English Wikipedia article (found via Wikidata).
        if (cfg.FetchWikipediaTrivia)
        {
            try
            {
                var article = await _sources.WikipediaArticleAsync(ids, ct).ConfigureAwait(false);
                if (article is { } a)
                {
                    p.Sections = await _sources.WikipediaTriviaSectionsAsync(a.Title, ct).ConfigureAwait(false);
                    p.ArticleUrl = a.Url;
                }
                else
                {
                    _logger.LogInformation("{Name}: no English Wikipedia article found", name);
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("{Name}: Wikipedia failed: {Error}", name, e.Message);
                p.SourcesFailed = true;
            }
        }

        if (cfg.FetchWikidataAwards && (ids.WikidataId is not null || ids.Imdb is not null || ids.Tmdb is not null))
        {
            try
            {
                p.Awards = await _sources.WikidataAwardsAsync(ids, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("{Name}: Wikidata failed: {Error}", name, e.Message);
                p.SourcesFailed = true;
            }
        }

        p.Facts = new TitleFacts
        {
            Type = item is Series ? "series" : "film",
            Title = item.Name,
            Year = item.ProductionYear,
            Genres = item.Genres,
            Overview = item.Overview,
            Ids = item.ProviderIds,
            Director = p.Directors,
            Cast = p.Cast.Take(15).ToList(),
        };
        return p;
    }

    public void LogCandidates(PreparedTitle p) =>
        _logger.LogInformation("{Name}: {Count} trivia candidates from {Url}", p.Name, p.Raw?.Count ?? 0, p.ArticleUrl);

    /// <summary>The ranked trivia candidates Claude picks from.</summary>
    public static List<TriviaItem> Candidates(PreparedTitle p, PluginConfiguration cfg) =>
        Trivia.Select(p.Raw ?? new(), cfg, p.Directors, p.Cast, p.Crew);

    /// <summary>Store what Claude wrote for a prepared title.</summary>
    public Insights Save(BaseItem item, PreparedTitle p, Insights result, PluginConfiguration cfg)
    {
        result.TriviaSource = result.Trivia.Count > 0 && p.Raw is { Count: > 0 } ? p.ArticleUrl : null;
        _store.Write(item, result, cfg.WriteToNfo);
        _logger.LogInformation("{Name}: insights {Result}", p.Name, result.Skip is null ? "written" : "skipped (" + result.Skip + ")");
        return result;
    }
}

/// <summary>A title with everything gathered that doesn't need Claude. Kept on disk while a batch runs.</summary>
public class PreparedTitle
{
    public Guid ItemId { get; set; }

    public string Name { get; set; } = string.Empty;

    public List<string> Directors { get; set; } = new();

    public List<string> Cast { get; set; } = new();

    public List<string> Crew { get; set; } = new();

    public string? Sections { get; set; }

    public string? ArticleUrl { get; set; }

    public List<AwardRow>? Awards { get; set; }

    public TitleFacts Facts { get; set; } = new();

    /// <summary>Wikipedia or Wikidata failed, so the title is left for the next run rather than written without them.</summary>
    public bool SourcesFailed { get; set; }

    /// <summary>Trivia candidates drawn from <see cref="Sections"/>, once extracted.</summary>
    public List<TriviaItem>? Raw { get; set; }
}
