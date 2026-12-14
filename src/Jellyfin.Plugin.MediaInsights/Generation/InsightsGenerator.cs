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
    private readonly RenewalStore _renewal;
    private readonly ILogger<InsightsGenerator> _logger;

    public InsightsGenerator(
        ILibraryManager libraryManager,
        InsightsStore store,
        Sources sources,
        ClaudeWriter writer,
        RenewalStore renewal,
        ILogger<InsightsGenerator> logger)
    {
        _renewal = renewal;
        _libraryManager = libraryManager;
        _store = store;
        _sources = sources;
        _writer = writer;
        _logger = logger;
    }

    /// <summary>The Claude writer, for callers that run a prepared fill.</summary>
    public ClaudeWriter Writer => _writer;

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
            && ((DateTime.UtcNow - existing.Generated).TotalDays >= FixedSettings.RetryUnknownDays
                || (Config.RetryUnknownAfter is { } retry && existing.Generated < retry));
    }

    /// <summary>Configured languages this title has English texts for but no translation yet.</summary>
    public List<string> MissingLanguages(BaseItem item)
    {
        var wanted = Insights.ParseLanguages(Config.TranslationLanguages());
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

    /// <summary>
    /// True when a title written earlier lacks something added since: a plot,
    /// a language, or its title in a language.
    /// </summary>
    public bool NeedsFill(BaseItem item)
    {
        var cfg = Config;
        var existing = _store.Read(item);
        if (existing is null || existing.Skip is not null)
        {
            return false;
        }

        var wanted = Insights.ParseLanguages(cfg.TranslationLanguages());
        return (cfg.PlotsOn() && existing.PlotSource is null)
            || wanted.Any(l => existing.Translations is null || !existing.Translations.TryGetValue(l, out var t)
                || (cfg.PlotsOn() && existing.PlotShort is not null && t.PlotShort is null))
            || wanted.Any(l => existing.TitlesChecked is null || !existing.TitlesChecked.Contains(l))
            || (wanted.Count > 0 && existing.OriginalLanguages is null)
            || TaglineLanguages(item, existing, cfg).Count > 0
            || NeedsVotes(item, existing, cfg)
            || EndTagCheck(item, existing) is not null
            || existing.OutdatedParts().Count > 0;
    }

    /// <summary>
    /// True when a written title lacks something that lookups alone bring (titles, original
    /// languages, taglines, TMDb votes, an OMDb plot), without a call to Claude.
    /// </summary>
    public bool NeedsFreeFill(BaseItem item)
    {
        var cfg = Config;
        var existing = _store.Read(item);
        if (existing is null || existing.Skip is not null)
        {
            return false;
        }

        var wanted = Insights.ParseLanguages(cfg.TranslationLanguages());
        return wanted.Any(l => existing.TitlesChecked is null || !existing.TitlesChecked.Contains(l))
            || (wanted.Count > 0 && existing.OriginalLanguages is null)
            || TaglineLanguages(item, existing, cfg).Count > 0
            || NeedsVotes(item, existing, cfg)
            || (cfg.PlotsOn() && existing.PlotSource is null && !string.IsNullOrWhiteSpace(cfg.OmdbApiKey)
                && !string.IsNullOrEmpty(item.GetProviderId(MetadataProvider.Imdb)));
    }

    /// <summary>
    /// A series that TMDB says ended (noted by the renewal check), written without a tag before
    /// that was known, or tagged a hidden gem without "Cancelled before it was found" being
    /// considered: returns how it ended, so Claude decides once on the ending tags.
    /// </summary>
    private SeriesEnd? EndTagCheck(BaseItem item, Insights existing) =>
        item is Series && existing.Skip is null
        && ((existing.Label is null && !existing.EndTagChecked)
            || (Insights.CurrentLabel(existing.Label) == Insights.HiddenGem && !existing.LostGemChecked))
        && _renewal.ReadEnd(item.Id) is { WorthTagCheck: true } end
            ? end
            : null;

    /// <summary>A hidden gem whose TMDb votes aren't known yet (written before the limit used TMDb): looked up once.</summary>
    private static bool NeedsVotes(BaseItem item, Insights existing, PluginConfiguration cfg) =>
        cfg.HiddenGemMaxTmdbVotes > 0 && Insights.NeedsFewVotes(existing.Label) && existing.TmdbVotes is null
        && !string.IsNullOrWhiteSpace(cfg.TmdbApiKey) && !string.IsNullOrEmpty(item.GetProviderId(MetadataProvider.Tmdb));

    /// <summary>
    /// Languages still to look up taglines for: all of them with a TMDb key and id, else only the
    /// library's own language when Jellyfin already has a tagline (most likely taken from TMDb).
    /// </summary>
    private static List<string> TaglineLanguages(BaseItem item, Insights existing, PluginConfiguration cfg)
    {
        var tmdb = !string.IsNullOrWhiteSpace(cfg.TmdbApiKey) && !string.IsNullOrEmpty(item.GetProviderId(MetadataProvider.Tmdb));
        var ownTagline = !string.IsNullOrWhiteSpace(item.Tagline);
        var library = item.GetPreferredMetadataLanguage();
        return Insights.ParseLanguages(cfg.TranslationLanguages())
            .Where(l => existing.TaglinesChecked is null || !existing.TaglinesChecked.Contains(l))
            .Where(l => tmdb || (ownTagline && SameLanguage(l, library)))
            .ToList();
    }

    /// <summary>Whether two language codes name the same language ("sv" and "sv-SE" do).</summary>
    internal static bool SameLanguage(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
            || ((!a.Contains('-') || !b.Contains('-')) && string.Equals(a.Split('-')[0], b.Split('-')[0], StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Picks the English tagline and the translated ones. Jellyfin's own tagline is in the library's
    /// metadata language, so it is used for that language (and as the English one in an English
    /// library); TMDb fills the rest.
    /// </summary>
    internal static (string? English, Dictionary<string, string> Others) PickTaglines(
        string? jellyfinTagline, string? libraryLanguage, IReadOnlyDictionary<string, string> tmdb, IEnumerable<string> languages, string? englishBefore)
    {
        var own = string.IsNullOrWhiteSpace(jellyfinTagline) ? null : jellyfinTagline.Trim();
        var english = own is not null && (string.IsNullOrWhiteSpace(libraryLanguage) || SameLanguage(libraryLanguage, "en"))
            ? own
            : tmdb.GetValueOrDefault("en") ?? englishBefore;
        var others = new Dictionary<string, string>();
        foreach (var lang in languages)
        {
            var t = own is not null && SameLanguage(lang, libraryLanguage) ? own : tmdb.GetValueOrDefault(lang);
            if (t is not null && t != english)
            {
                others[lang] = t;
            }
        }

        return (english, others);
    }

    /// <summary>Look up taglines (Jellyfin's own, then TMDb) and store them in <paramref name="data"/>.</summary>
    private async Task FetchTaglinesAsync(BaseItem item, Insights data, List<string> languages, PluginConfiguration cfg, CancellationToken ct)
    {
        var library = item.GetPreferredMetadataLanguage();
        var own = !string.IsNullOrWhiteSpace(item.Tagline);
        var fromTmdb = languages.Where(l => !(own && SameLanguage(l, library))).ToList();
        if (!(own && (string.IsNullOrWhiteSpace(library) || SameLanguage(library, "en"))))
        {
            fromTmdb.Add("en");
        }

        var found = new Dictionary<string, string>();
        if (fromTmdb.Count > 0 && !string.IsNullOrWhiteSpace(cfg.TmdbApiKey) && item.GetProviderId(MetadataProvider.Tmdb) is { Length: > 0 } tmdbId)
        {
            int? votes;
            (found, _, votes) = await _sources.TmdbTaglinesAsync(tmdbId, item is Series, fromTmdb, cfg.TmdbApiKey, ct).ConfigureAwait(false);
            data.TmdbVotes = votes ?? data.TmdbVotes;
        }

        var (english, others) = PickTaglines(item.Tagline, library, found, languages, data.Tagline);
        data.Tagline = english;
        data.TaglinesChecked = (data.TaglinesChecked ?? new()).Union(languages).ToList();
        foreach (var (lang, t) in others)
        {
            (data.Taglines ??= new())[lang] = t;
        }
    }

    private static TitleIds Ids(BaseItem item) => new()
    {
        Imdb = item.GetProviderId(MetadataProvider.Imdb),
        Tmdb = item.GetProviderId(MetadataProvider.Tmdb),
        IsSeries = item is Series,
        Name = item.Name,
        Year = item.ProductionYear,
    };

    /// <summary>
    /// Do the parts of a fill that need no Claude (Wikidata titles, OMDb plot) and
    /// save them. Returns what is left for Claude, or null when nothing is.
    /// Throws <see cref="HttpRequestException"/> when Wikidata or OMDb can't be reached,
    /// so the caller can stop filling for this run.
    /// </summary>
    public async Task<FillJob?> PrepareFillAsync(BaseItem item, CancellationToken ct, WikidataFacts? wd = null)
    {
        var cfg = Config;
        if (!NeedsFill(item) || _store.Read(item) is not { } existing)
        {
            return null;
        }

        var wanted = Insights.ParseLanguages(cfg.TranslationLanguages());
        var ids = Ids(item);
        var changed = false;

        var titleLangs = wanted.Where(l => existing.TitlesChecked is null || !existing.TitlesChecked.Contains(l)).ToList();
        if (titleLangs.Count > 0 || (wanted.Count > 0 && existing.OriginalLanguages is null))
        {
            var (titles, originals) = wd is not null
                ? (wd.Titles.Where(t => titleLangs.Contains(t.Key)).ToDictionary(t => t.Key, t => t.Value), wd.OriginalLanguages)
                : await _sources.WikidataTitlesAsync(ids, titleLangs, ct).ConfigureAwait(false);
            MergeTitles(existing, titleLangs, titles);
            existing.OriginalLanguages = originals;
            existing.OriginalTitle = string.IsNullOrWhiteSpace(item.OriginalTitle) ? null : item.OriginalTitle.Trim();
            changed = true;
        }

        if (TaglineLanguages(item, existing, cfg) is { Count: > 0 } taglineLangs)
        {
            await FetchTaglinesAsync(item, existing, taglineLangs, cfg, ct).ConfigureAwait(false);
            changed = true;
        }

        if (cfg.PlotsOn() && existing.PlotSource is null && !string.IsNullOrWhiteSpace(cfg.OmdbApiKey) && ids.Imdb is { Length: > 0 } imdb)
        {
            var (shortPlot, longPlot, votes) = await _sources.OmdbPlotsAsync(imdb, cfg.OmdbApiKey, ct).ConfigureAwait(false);
            existing.ImdbVotes = votes ?? existing.ImdbVotes;
            if (shortPlot is not null || longPlot is not null)
            {
                var tmdbOverview = await TmdbOverviewAsync(item, existing.OriginalOverview, cfg, ct).ConfigureAwait(false);
                existing.PlotShort = ShortestPlot(shortPlot ?? longPlot, tmdbOverview);
                existing.PlotLong = longPlot ?? shortPlot;
                existing.PlotSource = "omdb";
                changed = true;
            }
        }

        if (NeedsVotes(item, existing, cfg))
        {
            // 0 when TMDb doesn't know the title, so it isn't looked up again.
            var (_, _, votes) = await _sources.TmdbTaglinesAsync(item.GetProviderId(MetadataProvider.Tmdb)!, item is Series, Array.Empty<string>(), cfg.TmdbApiKey, ct).ConfigureAwait(false);
            existing.TmdbVotes = votes ?? 0;
            changed = true;
        }

        if (existing.ApplyHiddenGemLimit(cfg.HiddenGemMaxTmdbVotes))
        {
            _logger.LogInformation("{Name} ({Year}): no longer tagged a hidden gem ({Votes} TMDb votes)", item.Name, item.ProductionYear, existing.TmdbVotes);
            changed = true;
        }

        if (changed)
        {
            _store.Write(item, existing, cfg.WriteToNfo);
            _logger.LogInformation(
                "{Name} ({Year}): looked up{Titles}{Taglines}{Plot}",
                item.Name,
                item.ProductionYear,
                titleLangs.Count > 0 ? $" titles ({(existing.Titles is { Count: > 0 } t ? string.Join(", ", t.Select(x => x.Key + ": " + x.Value)) : "none found")})" : string.Empty,
                existing.Taglines is { Count: > 0 } tl ? $", taglines ({string.Join(", ", tl.Keys)})" : string.Empty,
                existing.PlotSource == "omdb" ? ", OMDb plot" : string.Empty);
        }

        var job = new FillJob
        {
            ItemId = item.Id,
            Name = $"{item.Name} ({item.ProductionYear})",
            WritePlot = cfg.PlotsOn() && existing.PlotSource is null,
            Languages = wanted.Where(l => existing.Translations is null || !existing.Translations.ContainsKey(l)).ToList(),
            RewriteParts = existing.OutdatedParts(),
        };
        if (EndTagCheck(item, existing) is { } end)
        {
            job.CheckEndTag = true;
            job.SeriesStatus = end.Describe();
            job.LostGemAllowed = cfg.HiddenGemMaxTmdbVotes <= 0 || existing.TmdbVotes is not { } v || v < cfg.HiddenGemMaxTmdbVotes;
        }

        if (cfg.PlotsOn())
        {
            job.PlotLanguages = wanted
                .Where(l => existing.Translations is not null && existing.Translations.TryGetValue(l, out var t) && t.PlotShort is null)
                .Where(_ => existing.PlotShort is not null || job.WritePlot)
                .ToList();
        }

        if (!job.NeedsClaude)
        {
            await SyncOverviewAsync(item, existing, ct).ConfigureAwait(false);
            return null;
        }

        return job;
    }

    /// <summary>
    /// TMDb's English overview, to weigh against OMDb's short plot: from TMDb when a
    /// key is set, else Jellyfin's own overview (usually TMDb's) in an English library.
    /// </summary>
    private async Task<string?> TmdbOverviewAsync(BaseItem item, string? originalOverview, PluginConfiguration cfg, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(cfg.TmdbApiKey) && item.GetProviderId(MetadataProvider.Tmdb) is { Length: > 0 } tmdb)
        {
            try
            {
                var (_, overview, _) = await _sources.TmdbTaglinesAsync(tmdb, item is Series, Array.Empty<string>(), cfg.TmdbApiKey, ct).ConfigureAwait(false);
                return overview;
            }
            catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("{Name}: TMDb failed: {Error}", item.Name, e.Message);
            }
        }

        var lang = item.GetPreferredMetadataLanguage();
        return string.IsNullOrEmpty(lang) || lang.StartsWith("en", StringComparison.OrdinalIgnoreCase)
            ? (originalOverview ?? item.Overview)?.Trim()
            : null;
    }

    /// <summary>
    /// For a title just added: OMDb's short and long plot right away (no Claude, so also in batch
    /// mode), written into Jellyfin's overview when OverviewMode asks for it and the library's
    /// metadata language is English (OMDb's plots are English; translations come with the
    /// insights). Returns whether a plot was found.
    /// </summary>
    public async Task<bool> EarlyPlotAsync(BaseItem item, CancellationToken ct)
    {
        var cfg = Config;
        if (!cfg.PlotsOn() || string.IsNullOrWhiteSpace(cfg.OmdbApiKey) || item.GetProviderId(MetadataProvider.Imdb) is not { Length: > 0 } imdb
            || _store.Read(item) is not null || _store.ReadEarly(item) is not null)
        {
            return false;
        }

        var (shortPlot, longPlot, _) = await _sources.OmdbPlotsAsync(imdb, cfg.OmdbApiKey, ct).ConfigureAwait(false);
        if (shortPlot is null && longPlot is null)
        {
            return false;
        }

        var early = new EarlyPlot
        {
            PlotShort = ShortestPlot(shortPlot ?? longPlot, await TmdbOverviewAsync(item, null, cfg, ct).ConfigureAwait(false)),
            PlotLong = longPlot ?? shortPlot,
            Fetched = DateTime.UtcNow,
        };
        var mode = (cfg.OverviewMode ?? "off").Trim().ToLowerInvariant();
        var lang = item.GetPreferredMetadataLanguage();
        var text = mode == "short" ? early.PlotShort : mode == "long" ? early.PlotLong : null;
        if (!string.IsNullOrWhiteSpace(text) && (string.IsNullOrEmpty(lang) || lang.StartsWith("en", StringComparison.OrdinalIgnoreCase)) && item.Overview != text)
        {
            early.OriginalOverview = item.Overview ?? string.Empty;
            item.Overview = text;
            if (!item.LockedFields.Contains(MetadataField.Overview))
            {
                item.LockedFields = item.LockedFields.Append(MetadataField.Overview).ToArray();
            }

            _store.WriteEarly(item, early); // before the update, so the original is never lost
            await _libraryManager.UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
        }
        else
        {
            _store.WriteEarly(item, early);
        }

        _logger.LogInformation("{Name} ({Year}): OMDb plot fetched on arrival{Overview}", item.Name, item.ProductionYear, early.OriginalOverview is null ? string.Empty : ", written into the overview");
        return true;
    }

    /// <summary>The shorter of OMDb's short plot and TMDb's overview.</summary>
    internal static string? ShortestPlot(string? omdbShort, string? tmdbOverview) =>
        !string.IsNullOrWhiteSpace(tmdbOverview) && (omdbShort is null || tmdbOverview.Length < omdbShort.Length)
            ? tmdbOverview
            : omdbShort;

    private static void MergeTitles(Insights data, IEnumerable<string> checkedLangs, Dictionary<string, string>? titles)
    {
        data.TitlesChecked = (data.TitlesChecked ?? new()).Union(checkedLangs).ToList();
        if (titles is { Count: > 0 })
        {
            data.Titles ??= new();
            foreach (var (lang, title) in titles)
            {
                data.Titles[lang] = title;
            }
        }
    }

    /// <summary>
    /// Look many titles up on Wikidata at once (see <see cref="Sources.WikidataBulkAsync"/>).
    /// Titles not in the answer are looked up one by one later.
    /// </summary>
    public async Task<Dictionary<Guid, WikidataFacts>> PrefetchAsync(IReadOnlyList<BaseItem> items, bool forWriting, CancellationToken ct)
    {
        var cfg = Config;
        var ids = items.Select(i => (Item: i, Ids: Ids(i))).ToList();
        var found = await _sources.WikidataBulkAsync(
            ids.Select(x => x.Ids).ToList(),
            Insights.ParseLanguages(cfg.TranslationLanguages()),
            article: forWriting && cfg.FetchWikipediaTrivia,
            awards: forWriting && cfg.FetchWikidataAwards,
            ct).ConfigureAwait(false);
        var byItem = new Dictionary<Guid, WikidataFacts>();
        foreach (var (item, i) in ids)
        {
            if (i.Imdb is { Length: > 2 } imdb && found.TryGetValue(new string(imdb.Where(char.IsLetterOrDigit).ToArray()), out var f))
            {
                byItem[item.Id] = f;
            }
        }

        if (items.Count > 0)
        {
            _logger.LogInformation("Media Insights: looked up {Found} of {Count} titles on Wikidata at once", byItem.Count, items.Count);
        }

        return byItem;
    }

    /// <summary>Store what Claude returned for a fill.</summary>
    public async Task ApplyFillAsync(BaseItem item, FillJob job, FillResult result, CancellationToken ct)
    {
        if (_store.Read(item) is not { } existing)
        {
            return;
        }

        if (job.WritePlot)
        {
            existing.PlotShort = result.PlotShort ?? result.PlotLong;
            existing.PlotLong = result.PlotLong ?? result.PlotShort;
            existing.PlotSource = existing.PlotShort is null ? "none" : "ai";
        }

        existing.Translations ??= new();
        foreach (var lang in job.Languages)
        {
            if (result.Translations.TryGetValue(lang, out var t))
            {
                existing.Translations[lang] = t;
            }
        }

        foreach (var lang in job.PlotLanguages)
        {
            if (result.Translations.TryGetValue(lang, out var t) && existing.Translations.TryGetValue(lang, out var have))
            {
                have.PlotShort = t.PlotShort;
                have.PlotLong = t.PlotLong;
            }
        }

        foreach (var part in job.RewriteParts)
        {
            // Marked as done even when nothing came back, so it isn't asked again every run.
            existing.MarkPartCurrent(part);
            if (result.Rewritten.GetValueOrDefault(part) is { } text)
            {
                existing.SetPart(part, part == "mood" ? Insights.Capitalize(text)! : text);
                foreach (var (lang, t) in existing.Translations)
                {
                    if (result.RewrittenTranslations.GetValueOrDefault(lang)?.GetValueOrDefault(part) is { } tr)
                    {
                        t.SetPart(part, tr);
                    }
                }
            }
        }

        if (job.CheckEndTag)
        {
            existing.EndTagChecked = true;
            existing.LostGemChecked = true;
            var current = Insights.CurrentLabel(existing.Label);
            if (result.EndTag is { } tag && existing.Skip is null
                && (current is null || (current == Insights.HiddenGem && tag == Insights.LostGem)))
            {
                existing.Label = tag;
                foreach (var (lang, t) in existing.Translations)
                {
                    t.Label = result.EndTagTranslations.GetValueOrDefault(lang) ?? t.Label;
                }
            }
        }

        if (existing.Translations.Count == 0)
        {
            existing.Translations = null;
        }

        _store.Write(item, existing, Config.WriteToNfo);
        _logger.LogInformation(
            "{Name}: filled in{Plot}{Languages}{Tag}{Mood}",
            job.Name,
            job.WritePlot ? (existing.PlotSource == "ai" ? " the plot" : " (no plot found)") : string.Empty,
            job.Languages.Count + job.PlotLanguages.Count > 0 ? " " + string.Join(", ", job.Languages.Concat(job.PlotLanguages).Distinct()) : string.Empty,
            job.CheckEndTag ? (result.EndTag is null ? "; ending checked, no tag" : "; tagged " + result.EndTag) : string.Empty,
            job.RewriteParts.Count > 0 ? "; rewritten under the current rule: " + string.Join(", ", job.RewriteParts.Where(result.Rewritten.ContainsKey)) : string.Empty);
        await SyncOverviewAsync(item, existing, ct).ConfigureAwait(false);
    }

    /// <summary>Fill in one title right away.</summary>
    public async Task FillAsync(BaseItem item, CancellationToken ct)
    {
        var job = await PrepareFillAsync(item, ct).ConfigureAwait(false);
        if (job is null || _store.Read(item) is not { } english)
        {
            return;
        }

        using var forItem = UsageLog.ForItem(item);
        var result = await _writer.FillAsync(english, job, item.Overview, Config, ct).ConfigureAwait(false);
        await ApplyFillAsync(item, job, result, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Put the plot into Jellyfin's own overview, or put the original back, as the
    /// OverviewMode setting says. Uses the library's metadata language.
    /// </summary>
    public async Task SyncOverviewAsync(BaseItem item, Insights? data, CancellationToken ct)
    {
        await SyncHeadlineTagAsync(item, data, ct).ConfigureAwait(false);
        if (data is null || data.Skip is not null)
        {
            return;
        }

        var mode = (Config.OverviewMode ?? "off").Trim().ToLowerInvariant();
        if (mode is "short" or "long")
        {
            var loc = data.Localized(item.GetPreferredMetadataLanguage());
            var text = mode == "short" ? loc.PlotShort ?? loc.PlotLong : loc.PlotLong ?? loc.PlotShort;
            if (string.IsNullOrWhiteSpace(text) || item.Overview == text)
            {
                return;
            }

            data.OriginalOverview ??= item.Overview ?? string.Empty;
            item.Overview = text;
            if (!item.LockedFields.Contains(MetadataField.Overview))
            {
                item.LockedFields = item.LockedFields.Append(MetadataField.Overview).ToArray();
            }
        }
        else
        {
            if (data.OriginalOverview is null)
            {
                return;
            }

            item.Overview = data.OriginalOverview.Length == 0 ? null : data.OriginalOverview;
            data.OriginalOverview = null;
            item.LockedFields = item.LockedFields.Where(f => f != MetadataField.Overview).ToArray();
        }

        await _libraryManager.UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
        _store.Write(item, data, Config.WriteToNfo);
    }

    /// <summary>
    /// Keep the title's Jellyfin tags in line with its consensus headline (HeadlineAsTag): add the
    /// headline's ID (and for a combined headline the IDs of both headlines it combines), and remove
    /// the ones the plugin added before when the headline changed, was turned off, or the setting is
    /// off. A tag that was already there is never taken over.
    /// </summary>
    public async Task SyncHeadlineTagAsync(BaseItem item, Insights? data, CancellationToken ct)
    {
        var cfg = Config;
        var want = cfg.HeadlineAsTag && data is not null && data.Skip is not "negative" && cfg.TagAllowed(data.Label)
            ? Insights.HeadlineTags(data.Label)
            : new List<string>();
        var ours = (_store.ReadHeadlineTag(item.Id) ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var cmp = StringComparer.OrdinalIgnoreCase;
        if (want.SequenceEqual(ours, cmp) && want.All(t => item.Tags.Contains(t, cmp)))
        {
            return;
        }

        var tags = item.Tags.ToList();
        var changed = false;
        var keep = new List<string>();
        foreach (var old in ours)
        {
            if (want.Contains(old, cmp))
            {
                keep.Add(old);
                continue;
            }

            changed |= tags.RemoveAll(t => cmp.Equals(t, old)) > 0;
            _store.SetNfoTag(item, null, old);
        }

        foreach (var tag in want.Where(t => !keep.Contains(t, cmp)))
        {
            if (tags.Contains(tag, cmp))
            {
                // Someone set this tag already: leave it theirs.
                continue;
            }

            tags.Add(tag);
            keep.Add(tag);
            changed = true;
        }

        if (cfg.WriteToNfo)
        {
            foreach (var tag in keep)
            {
                _store.SetNfoTag(item, tag, null);
            }
        }

        // Kept in the headline's order, so an unchanged headline is recognised next time.
        var owned = want.Where(t => keep.Contains(t, cmp)).ToList();
        _store.WriteHeadlineTag(item.Id, owned.Count > 0 ? string.Join(',', owned) : null);
        if (changed)
        {
            item.Tags = tags.ToArray();
            await _libraryManager.UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
            _logger.LogInformation("Media Insights: tags of {Name}: {Tags}", item.Name, owned.Count > 0 ? string.Join(", ", owned) : "headline tags removed");
        }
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
        return existing is not null
            && ((existing.Skip is null && existing.Version < Insights.CurrentVersion(item is Series))
                // Poorly reviewed titles skipped before they got a plot and trivia.
                || (existing.Skip is "negative" or "unknown" && existing.PlotSource is null));
    }

    /// <summary>Generate and store insights for one title, right away.</summary>
    /// <param name="item">A movie or series.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="wd">What a bulk Wikidata lookup found for the title, if any.</param>
    public async Task<Insights> GenerateAsync(BaseItem item, CancellationToken ct, WikidataFacts? wd = null)
    {
        var cfg = Config;
        var prepared = await PrepareAsync(item, cfg, ct, wd).ConfigureAwait(false);
        using var forItem = UsageLog.ForItem(item);
        if (prepared.SourcesFailed)
        {
            throw new SourcesFailedException();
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

        var result = await _writer.WriteAsync(prepared.Facts, Candidates(prepared, cfg), prepared.Awards, cfg, ct, prepared.OmdbShort, prepared.OmdbLong, prepared.TmdbVotes).ConfigureAwait(false);
        var saved = Save(item, prepared, result, cfg);
        await SyncOverviewAsync(item, saved, ct).ConfigureAwait(false);
        return saved;
    }

    /// <summary>
    /// Everything that doesn't need Claude: people, the Wikipedia sections and
    /// Wikidata awards.
    /// </summary>
    public async Task<PreparedTitle> PrepareAsync(BaseItem item, PluginConfiguration cfg, CancellationToken ct, WikidataFacts? wd = null)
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

        var ids = Ids(item);
        if (wd is not null)
        {
            ids.WikidataId = wd.WikidataId;
        }

        // Trivia candidates come from the English Wikipedia article (found via Wikidata).
        if (cfg.FetchWikipediaTrivia)
        {
            try
            {
                var article = wd is null
                    ? await _sources.WikipediaArticleAsync(ids, ct).ConfigureAwait(false)
                    : wd.ArticleUrl is { } url ? (wd.ArticleTitle!, url) : await _sources.WikipediaArticleByNameAsync(ids, ct).ConfigureAwait(false);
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
                p.Awards = wd?.Awards ?? await _sources.WikidataAwardsAsync(ids, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("{Name}: Wikidata failed: {Error}", name, e.Message);
                p.SourcesFailed = true;
            }
        }

        var languages = Insights.ParseLanguages(cfg.TranslationLanguages());
        if (languages.Count > 0)
        {
            try
            {
                (p.Titles, p.OriginalLanguages) = wd is not null
                    ? (wd.Titles, wd.OriginalLanguages)
                    : await _sources.WikidataTitlesAsync(ids, languages, ct).ConfigureAwait(false);
                p.TitlesChecked = languages;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                // Not worth holding the texts back for; a later run looks the titles up again.
                _logger.LogWarning("{Name}: Wikidata titles failed: {Error}", name, e.Message);
            }
        }

        if (languages.Count > 0 && !string.IsNullOrWhiteSpace(cfg.TmdbApiKey) && !string.IsNullOrEmpty(item.GetProviderId(MetadataProvider.Tmdb)))
        {
            try
            {
                // Looked up now so the next run's fill pass has nothing left to do for this title.
                var scratch = new Insights();
                await FetchTaglinesAsync(item, scratch, languages, cfg, ct).ConfigureAwait(false);
                (p.Tagline, p.Taglines, p.TaglinesChecked, p.TmdbVotes) = (scratch.Tagline, scratch.Taglines, scratch.TaglinesChecked, scratch.TmdbVotes);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("{Name}: TMDb taglines failed: {Error}", name, e.Message);
            }
        }

        // How widely seen the title is, for the hidden gem limit (the tagline call above brings it when it runs).
        if (p.TmdbVotes is null && cfg.HiddenGemMaxTmdbVotes > 0 && !string.IsNullOrWhiteSpace(cfg.TmdbApiKey) && item.GetProviderId(MetadataProvider.Tmdb) is { Length: > 0 } tmdbForVotes)
        {
            try
            {
                (_, _, p.TmdbVotes) = await _sources.TmdbTaglinesAsync(tmdbForVotes, item is Series, Array.Empty<string>(), cfg.TmdbApiKey, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("{Name}: TMDb votes failed: {Error}", name, e.Message);
            }
        }

        if (cfg.PlotsOn() && !string.IsNullOrWhiteSpace(cfg.OmdbApiKey) && ids.Imdb is { Length: > 0 } imdb)
        {
            try
            {
                (p.OmdbShort, p.OmdbLong, p.ImdbVotes) = await _sources.OmdbPlotsAsync(imdb, cfg.OmdbApiKey, ct).ConfigureAwait(false);
                if (p.OmdbShort is not null || p.OmdbLong is not null)
                {
                    // Sometimes TMDb's overview is the shorter one; the short plot is the shortest of the two.
                    var tmdbOverview = await TmdbOverviewAsync(item, _store.Read(item)?.OriginalOverview, cfg, ct).ConfigureAwait(false);
                    p.OmdbShort = ShortestPlot(p.OmdbShort ?? p.OmdbLong, tmdbOverview);
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("{Name}: OMDb failed: {Error}", name, e.Message);
                p.SourcesFailed = true;
            }
        }

        _logger.LogInformation(
            "{Name}: gathered sources ({Article}, {Awards} award rows{Plot}{Titles}){Failed}",
            name,
            p.ArticleUrl is null ? "no Wikipedia article" : "Wikipedia article",
            p.Awards?.Count ?? 0,
            p.OmdbShort is not null || p.OmdbLong is not null ? ", OMDb plot" : string.Empty,
            p.Titles is { Count: > 0 } ? ", titles: " + string.Join(", ", p.Titles.Select(t => t.Key + " " + t.Value)) : string.Empty,
            p.SourcesFailed ? "; a source failed, left for the next run" : string.Empty);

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
        if (item is Series series)
        {
            // How the series ended, as the renewal check's TMDB pass noted it (else the library's status).
            var end = _renewal.ReadEnd(series.Id);
            p.Facts.SeriesStatus = SeriesEnd.Describe(end, series);
            p.EndTagChecked = end is not null;
        }

        return p;
    }

    public void LogCandidates(PreparedTitle p) =>
        _logger.LogInformation("{Name}: {Count} trivia candidates from {Url}", p.Name, p.Raw?.Count ?? 0, p.ArticleUrl);

    /// <summary>The ranked trivia candidates Claude picks from.</summary>
    public static List<TriviaItem> Candidates(PreparedTitle p, PluginConfiguration cfg) =>
        Trivia.Select(p.Raw ?? new(), cfg, p.Directors, p.Cast, p.Crew);

    /// <summary>
    /// True when a rewrite came back "unknown" for a title that already has texts,
    /// so the earlier texts should be kept rather than replaced with nothing.
    /// </summary>
    internal static bool KeepsEarlierTexts(Insights? earlier, Insights result) =>
        result.Skip == "unknown"
        && earlier is { Skip: null }
        && (!string.IsNullOrWhiteSpace(earlier.Consensus) || !string.IsNullOrWhiteSpace(earlier.ConsensusShort));

    /// <summary>Store what Claude wrote for a prepared title.</summary>
    public Insights Save(BaseItem item, PreparedTitle p, Insights result, PluginConfiguration cfg)
    {
        var earlier = _store.Read(item);
        if (KeepsEarlierTexts(earlier, result))
        {
            // A rewrite (e.g. after a format change) that comes back "unknown" would
            // replace good texts with nothing. Keep them, marked as current so the
            // title isn't rewritten again on every run.
            earlier!.Version = Insights.CurrentVersion(item is Series);
            _store.Write(item, earlier, cfg.WriteToNfo);
            _logger.LogInformation("{Name}: rewrite came back unknown; earlier texts kept", p.Name);
            return earlier;
        }

        result.TriviaSource = result.Trivia.Count > 0 && p.Raw is { Count: > 0 } ? p.ArticleUrl : null;
        result.Version = Insights.CurrentVersion(item is Series);
        result.EndTagChecked = p.EndTagChecked;
        result.MarkPartsCurrent();
        result.LostGemChecked = p.EndTagChecked;
        if (result.Skip == "negative")
        {
            // Poorly reviewed: no verdict at all, only the plot and trivia.
            result.ClearVerdict();
        }
        else if (result.Skip == "unknown")
        {
            // Reception too thinly covered to sum up: no verdict, but the facts
            // (plot, trivia, awards) are still kept.
            result.ClearVerdict(keepAwards: true);
        }

        if (result.Skip is null or "negative" or "unknown")
        {
            if (p.OmdbShort is not null || p.OmdbLong is not null)
            {
                result.PlotShort = p.OmdbShort ?? p.OmdbLong;
                result.PlotLong = p.OmdbLong ?? p.OmdbShort;
                result.PlotSource = "omdb";
            }
            else if (cfg.PlotsOn())
            {
                result.PlotShort ??= result.PlotLong;
                result.PlotLong ??= result.PlotShort;
                result.PlotSource = result.PlotShort is null ? "none" : "ai";
            }

            if (result.Skip is "negative" or "unknown")
            {
                // Marks a skipped title as written with plot and trivia.
                result.PlotSource ??= "none";
            }

            if (p.TitlesChecked is not null)
            {
                MergeTitles(result, p.TitlesChecked, p.Titles);
                result.OriginalLanguages = p.OriginalLanguages;
                result.OriginalTitle = string.IsNullOrWhiteSpace(item.OriginalTitle) ? null : item.OriginalTitle.Trim();
            }

            if (p.TaglinesChecked is not null)
            {
                result.Tagline = p.Tagline ?? result.Tagline;
                result.Taglines = p.Taglines;
                result.TaglinesChecked = p.TaglinesChecked;
            }

            result.ImdbVotes = p.ImdbVotes;
            result.TmdbVotes = p.TmdbVotes;
            if (result.ApplyHiddenGemLimit(cfg.HiddenGemMaxTmdbVotes))
            {
                _logger.LogInformation("{Name}: not tagged a hidden gem ({Votes} TMDb votes)", p.Name, p.TmdbVotes);
            }

            // A rewrite keeps the overview Jellyfin had before the plugin replaced it.
            result.OriginalOverview ??= _store.Read(item)?.OriginalOverview;
        }

        // The overview replaced when the title arrived, so it can be put back later.
        if (_store.ReadEarly(item) is { } early)
        {
            result.OriginalOverview ??= early.OriginalOverview;
        }

        _store.Write(item, result, cfg.WriteToNfo);
        _store.DeleteEarly(item);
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

    /// <summary>OMDb's short plot, when it has one.</summary>
    public string? OmdbShort { get; set; }

    /// <summary>OMDb's full plot, when it has one.</summary>
    public string? OmdbLong { get; set; }

    /// <summary>IMDb votes from OMDb, when known.</summary>
    public int? ImdbVotes { get; set; }

    /// <summary>TMDb votes, when known: how widely seen the title is, for the hidden gem limit.</summary>
    public int? TmdbVotes { get; set; }

    /// <summary>The title in other languages, from Wikidata.</summary>
    public Dictionary<string, string>? Titles { get; set; }

    /// <summary>The work's original language(s) from Wikidata.</summary>
    public List<string>? OriginalLanguages { get; set; }

    /// <summary>Languages looked up for <see cref="Titles"/>; null when the lookup failed.</summary>
    public List<string>? TitlesChecked { get; set; }

    /// <summary>The English tagline and the localized ones from TMDb.</summary>
    public string? Tagline { get; set; }

    public Dictionary<string, string>? Taglines { get; set; }

    /// <summary>Languages looked up on TMDb; null when not looked up.</summary>
    public List<string>? TaglinesChecked { get; set; }

    /// <summary>A series written knowing how it ended (TMDB), so its tag needs no later check.</summary>
    public bool EndTagChecked { get; set; }

    /// <summary>Trivia candidates drawn from <see cref="Sections"/>, once extracted.</summary>
    public List<TriviaItem>? Raw { get; set; }
}

/// <summary>A source could not be reached; the title is left for the next run.</summary>
public class SourcesFailedException : InvalidOperationException
{
    public SourcesFailedException()
        : base("Wikipedia or Wikidata could not be reached; the title is left for the next run.")
    {
    }
}
