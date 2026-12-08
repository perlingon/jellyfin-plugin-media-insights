using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

public class AwardRow
{
    public string Result { get; set; } = string.Empty;

    public string Award { get; set; } = string.Empty;

    public string? For { get; set; }

    public string? Year { get; set; }
}

/// <summary>What identifies a title when looking it up on Wikidata and Wikipedia.</summary>
public class TitleIds
{
    public string? Imdb { get; set; }

    public string? Tmdb { get; set; }

    public bool IsSeries { get; set; }

    public string Name { get; set; } = string.Empty;

    public int? Year { get; set; }

    /// <summary>The Wikidata item (Q-id), once found.</summary>
    public string? WikidataId { get; set; }
}

/// <summary>What one Wikidata lookup found for a title.</summary>
public class WikidataFacts
{
    public string WikidataId { get; set; } = string.Empty;

    public string? ArticleTitle { get; set; }

    public string? ArticleUrl { get; set; }

    public Dictionary<string, string> Titles { get; set; } = new();

    public List<string> OriginalLanguages { get; set; } = new();

    public List<AwardRow> Awards { get; set; } = new();
}

/// <summary>Trivia material from Wikipedia and awards from Wikidata.</summary>
public partial class Sources
{
    // Wikimedia asks API clients for a descriptive user agent.
    private static readonly string UserAgent = "Jellyfin-MediaInsights/" + typeof(Sources).Assembly.GetName().Version + " (https://github.com/perlingon/jellyfin-plugin-media-insights; self-hosted Jellyfin plugin) .NET/" + Environment.Version;

    private const int MaxSectionChars = 40000;

    private const string ArticleQuery = """
        SELECT ?work ?article WHERE {
          WORK
          ?article schema:about ?work ; schema:isPartOf <https://en.wikipedia.org/> .
        } LIMIT 1
        """;

    // Labels are fetched separately (wbgetentities): an OPTIONAL rdfs:label join made
    // this query hang on the new QLever service for titles with many awards.
    private const string AwardsQuery = """
        SELECT ?kind ?award ?for ?year WHERE {
          WORK
          { ?work p:P166 ?st . ?st ps:P166 ?award . BIND("won" AS ?kind) }
          UNION
          { ?work p:P1411 ?st . ?st ps:P1411 ?award . BIND("nominated" AS ?kind) }
          OPTIONAL { ?st pq:P585 ?date . BIND(YEAR(?date) AS ?year) }
          OPTIONAL { ?st pq:P1686 ?for . }
        }
        """;

    private const string TitlesQuery = """
        SELECT ?work ?label ?lang ?original WHERE {
          WORK
          { ?work rdfs:label ?label . FILTER(LANG(?label) IN (LANGS)) BIND(LANG(?label) AS ?lang) }
          UNION
          { ?work wdt:P364 ?ol . ?ol wdt:P218 ?original . }
        }
        """;

    // A disambiguation tail some labels carry: "Papillon (film, 2017)", "Dark (TV-serie)".
    [GeneratedRegex(@"\s*\((?=[^()]*(?:film|serie|series|tv|\d{4}))[^()]*\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex DisambiguationRegex();

    [GeneratedRegex(@"^\s*(={2,})\s*(.+?)\s*=+\s*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"product|develop|background|concept|writ|script|cast|film|shoot|photograph|design|costume|make-?up|effect|visual|animat|music|score|soundtrack|sound|theme|style|influence|inspir|location|set |sets|stunt|easter|cameo|cinematograph|edit|origin", RegexOptions.IgnoreCase)]
    private static partial Regex WantedRegex();

    [GeneratedRegex(@"plot|synopsis|summary|premise|^cast$|cast and characters|characters|reception|critical|box office|release|accolade|award|marketing|home media|legacy|sequel|references|notes|see also|external links|further reading|bibliography|episodes", RegexOptions.IgnoreCase)]
    private static partial Regex UnwantedRegex();

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<Sources> _logger;

    public Sources(IHttpClientFactory httpClientFactory, ILogger<Sources> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// SPARQL that binds ?work: the Wikidata item itself when known, otherwise
    /// any item with the title's IMDb or TMDb id (Wikidata often has only one of them).
    /// </summary>
    internal static string? WorkPattern(TitleIds ids)
    {
        if (ids.WikidataId is { Length: > 0 } q)
        {
            return $"BIND(wd:{Clean(q)} AS ?work) .";
        }

        var parts = new List<string>();
        if (ids.Imdb is { Length: > 0 } imdb)
        {
            parts.Add($"{{ ?work wdt:P345 \"{Clean(imdb)}\" . }}");
        }

        if (ids.Tmdb is { Length: > 0 } tmdb)
        {
            parts.Add($"{{ ?work wdt:{(ids.IsSeries ? "P4983" : "P4947")} \"{Clean(tmdb)}\" . }}");
        }

        return parts.Count == 0 ? null : string.Join(" UNION ", parts);
    }

    /// <summary>
    /// The English Wikipedia article for a title: via Wikidata by IMDb or TMDb id,
    /// else by trying the usual article names ("Papillon (2017 film)").
    /// Sets <see cref="TitleIds.WikidataId"/> when found.
    /// </summary>
    public async Task<(string Title, string Url)?> WikipediaArticleAsync(TitleIds ids, CancellationToken ct)
    {
        if (WorkPattern(ids) is { } work)
        {
            var query = ArticleQuery.Replace("WORK", work, StringComparison.Ordinal);
            var data = await SparqlAsync(query, ct).ConfigureAwait(false);
            var row = data?["results"]?["bindings"]?.AsArray().FirstOrDefault();
            if (row?["article"]?["value"]?.ToString() is { } url)
            {
                ids.WikidataId = row["work"]?["value"]?.ToString() is { } w ? w[(w.LastIndexOf('/') + 1)..] : null;
                return (Uri.UnescapeDataString(url[(url.LastIndexOf('/') + 1)..]).Replace('_', ' '), url);
            }
        }

        return await ArticleByNameAsync(ids, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The title's name in each language, from its Wikidata labels (which follow
    /// the local release title). Languages without a label, or whose label is the
    /// same as the library's title, are left out.
    /// Sets <see cref="TitleIds.WikidataId"/> when found.
    /// </summary>
    /// <remarks>Also returns the original language(s) of the work (P364, as ISO 639-1 codes).</remarks>
    public async Task<(Dictionary<string, string> Titles, List<string> OriginalLanguages)> WikidataTitlesAsync(TitleIds ids, IReadOnlyCollection<string> languages, CancellationToken ct)
    {
        var titles = new Dictionary<string, string>();
        var originals = new List<string>();
        if (WorkPattern(ids) is not { } work)
        {
            return (titles, originals);
        }

        var langs = languages.Count == 0 ? "\"-\"" : string.Join(", ", languages.Select(l => "\"" + new string(l.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray()) + "\""));
        var query = TitlesQuery.Replace("WORK", work, StringComparison.Ordinal).Replace("LANGS", langs, StringComparison.Ordinal);
        var data = await SparqlAsync(query, ct).ConfigureAwait(false);
        foreach (var row in data?["results"]?["bindings"]?.AsArray() ?? new JsonArray())
        {
            if (ids.WikidataId is null && row?["work"]?["value"]?.ToString() is { } w)
            {
                ids.WikidataId = w[(w.LastIndexOf('/') + 1)..];
            }

            if (row?["original"]?["value"]?.ToString()?.Trim().ToLowerInvariant() is { Length: > 0 } original && !originals.Contains(original))
            {
                originals.Add(original);
            }

            if (row?["lang"]?["value"]?.ToString()?.ToLowerInvariant() is { } lang
                && CleanTitle(row["label"]?["value"]?.ToString()) is { } label
                && !titles.ContainsKey(lang)
                && !Insights.NotATranslation(label, ids.Name))
            {
                titles[lang] = label;
            }
        }

        return (titles, originals);
    }

    internal static string? CleanTitle(string? label) =>
        string.IsNullOrWhiteSpace(label) ? null : DisambiguationRegex().Replace(label.Trim(), string.Empty) is { Length: > 0 } t ? t : null;

    internal static List<string> ArticleNameGuesses(TitleIds ids)
    {
        var kind = ids.IsSeries ? "TV series" : "film";
        var names = new List<string>();
        if (ids.Year is { } y)
        {
            names.Add($"{ids.Name} ({y} {kind})");
        }

        names.Add($"{ids.Name} ({kind})");
        names.Add(ids.Name);
        return names;
    }

    /// <summary>The English Wikipedia article found by trying the usual article names.</summary>
    public Task<(string Title, string Url)?> WikipediaArticleByNameAsync(TitleIds ids, CancellationToken ct) => ArticleByNameAsync(ids, ct);

    /// <summary>
    /// Everything the plugin needs from Wikidata for many titles at once, found by
    /// IMDb id, 50 titles per query instead of three queries per title. Titles that
    /// are missing from the answer (no IMDb id, or not on Wikidata by it) are left
    /// out, and so is everything when the query fails: callers then look those
    /// titles up one by one.
    /// </summary>
    public async Task<Dictionary<string, WikidataFacts>> WikidataBulkAsync(
        IReadOnlyList<TitleIds> titles,
        IReadOnlyCollection<string> languages,
        bool article,
        bool awards,
        CancellationToken ct)
    {
        var found = new Dictionary<string, WikidataFacts>();
        var byImdb = titles.Where(t => t.Imdb is { Length: > 2 }).GroupBy(t => Clean(t.Imdb!)).ToDictionary(g => g.Key, g => g.First());
        foreach (var chunk in byImdb.Keys.Chunk(50))
        {
            try
            {
                await BulkChunkAsync(chunk, byImdb, languages, article, awards, found, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException)
            {
                _logger.LogWarning("Media Insights: Wikidata lookup for {Count} titles at once failed ({Error}); looking them up one by one", chunk.Length, e.Message);
            }
        }

        return found;
    }

    private async Task BulkChunkAsync(
        string[] keys,
        Dictionary<string, TitleIds> byImdb,
        IReadOnlyCollection<string> languages,
        bool article,
        bool awards,
        Dictionary<string, WikidataFacts> found,
        CancellationToken ct)
    {
        var branches = new List<string>();
        if (article)
        {
            branches.Add("{ ?article schema:about ?work ; schema:isPartOf <https://en.wikipedia.org/> . }");
        }

        if (languages.Count > 0)
        {
            var langs = string.Join(", ", languages.Select(l => "\"" + new string(l.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray()) + "\""));
            branches.Add($"{{ ?work rdfs:label ?label . FILTER(LANG(?label) IN ({langs})) BIND(LANG(?label) AS ?lang) }}");
        }

        branches.Add("{ ?work wdt:P364 ?ol . ?ol wdt:P218 ?original . }");
        if (awards)
        {
            const string qualifiers = "OPTIONAL { ?st pq:P585 ?date . BIND(YEAR(?date) AS ?year) } OPTIONAL { ?st pq:P1686 ?for . }";
            branches.Add($"{{ ?work p:P166 ?st . ?st ps:P166 ?award . BIND(\"won\" AS ?kind) {qualifiers} }}");
            branches.Add($"{{ ?work p:P1411 ?st . ?st ps:P1411 ?award . BIND(\"nominated\" AS ?kind) {qualifiers} }}");
        }

        var query = "SELECT ?key ?work ?article ?label ?lang ?original ?kind ?award ?for ?year WHERE {\n"
            + "  VALUES ?key { " + string.Join(' ', keys.Select(k => "\"" + k + "\"")) + " }\n"
            + "  ?work wdt:P345 ?key .\n  "
            + string.Join("\n  UNION ", branches) + "\n}";
        var data = await SparqlAsync(query, ct).ConfigureAwait(false);

        static string? Value(JsonNode? b, string name) => b?[name]?["value"]?.ToString();
        static string? QId(JsonNode? b, string name) =>
            Value(b, name) is { } uri && uri.LastIndexOf('/') is var i and >= 0 && uri[(i + 1)..] is { Length: > 1 } q && q[0] == 'Q' ? q : null;

        var chunkFacts = new Dictionary<string, WikidataFacts>();
        var awardRows = new List<(WikidataFacts Facts, string Kind, string Award, string? For, string? Year)>();
        foreach (var b in data?["results"]?["bindings"]?.AsArray() ?? new JsonArray())
        {
            if (Value(b, "key") is not { } key || !byImdb.TryGetValue(key, out var ids) || QId(b, "work") is not { } work)
            {
                continue;
            }

            if (!chunkFacts.TryGetValue(key, out var f))
            {
                f = chunkFacts[key] = new WikidataFacts { WikidataId = work };
            }
            else if (f.WikidataId != work)
            {
                continue; // two items share the IMDb id; keep the first
            }

            if (Value(b, "article") is { } url && f.ArticleUrl is null)
            {
                f.ArticleUrl = url;
                f.ArticleTitle = Uri.UnescapeDataString(url[(url.LastIndexOf('/') + 1)..]).Replace('_', ' ');
            }

            if (Value(b, "lang")?.ToLowerInvariant() is { } lang && CleanTitle(Value(b, "label")) is { } label
                && !f.Titles.ContainsKey(lang) && !Insights.NotATranslation(label, ids.Name))
            {
                f.Titles[lang] = label;
            }

            if (Value(b, "original")?.Trim().ToLowerInvariant() is { Length: > 0 } original && !f.OriginalLanguages.Contains(original))
            {
                f.OriginalLanguages.Add(original);
            }

            if (QId(b, "award") is { } award)
            {
                awardRows.Add((f, Value(b, "kind") ?? string.Empty, award, QId(b, "for"), Value(b, "year")));
            }
        }

        if (awards)
        {
            var labels = await WikidataLabelsAsync(awardRows.SelectMany(r => new[] { r.Award, r.For }).OfType<string>().Distinct().ToList(), ct).ConfigureAwait(false);
            foreach (var r in awardRows.Where(r => labels.ContainsKey(r.Award)))
            {
                r.Facts.Awards.Add(new AwardRow { Result = r.Kind, Award = labels[r.Award], For = r.For is null ? null : labels.GetValueOrDefault(r.For), Year = r.Year });
            }
        }

        foreach (var (key, f) in chunkFacts)
        {
            found[key] = f;
        }
    }

    private async Task<(string Title, string Url)?> ArticleByNameAsync(TitleIds ids, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ids.Name))
        {
            return null;
        }

        var guesses = ArticleNameGuesses(ids);
        var url = "https://en.wikipedia.org/w/api.php?action=query&prop=pageprops|extracts&exintro=1&explaintext=1&exlimit=max"
            + "&redirects=1&format=json&formatversion=2&titles=" + Uri.EscapeDataString(string.Join('|', guesses));
        var data = await GetJsonAsync(url, "application/json", ct).ConfigureAwait(false);
        var pages = data?["query"]?["pages"]?.AsArray().OfType<JsonNode>().ToList() ?? new();

        // Map each guess to the page it lands on (after normalising and redirects).
        string Resolve(string t)
        {
            foreach (var key in new[] { "normalized", "redirects" })
            {
                foreach (var m in data?["query"]?[key]?.AsArray().OfType<JsonNode>() ?? Enumerable.Empty<JsonNode>())
                {
                    if (m["from"]?.ToString() == t)
                    {
                        t = m["to"]?.ToString() ?? t;
                    }
                }
            }

            return t;
        }

        foreach (var guess in guesses)
        {
            var page = pages.FirstOrDefault(p => p["title"]?.ToString() == Resolve(guess));
            if (page is null || page["missing"] is not null || page["pageprops"]?["disambiguation"] is not null)
            {
                continue;
            }

            var intro = page["extract"]?.ToString() ?? string.Empty;
            if (!LooksLikeTheTitle(intro, ids))
            {
                continue;
            }

            var title = page["title"]!.ToString();
            ids.WikidataId = page["pageprops"]?["wikibase_item"]?.ToString();
            _logger.LogInformation("{Name}: Wikipedia article found by name: {Title}", ids.Name, title);
            return (title, "https://en.wikipedia.org/wiki/" + Uri.EscapeDataString(title.Replace(' ', '_')));
        }

        return null;
    }

    /// <summary>The article's opening must call it a film (or series) and, when known, mention the year.</summary>
    internal static bool LooksLikeTheTitle(string intro, TitleIds ids)
    {
        var kindOk = ids.IsSeries
            ? intro.Contains("series", StringComparison.OrdinalIgnoreCase) || intro.Contains("television", StringComparison.OrdinalIgnoreCase)
            : intro.Contains("film", StringComparison.OrdinalIgnoreCase) || intro.Contains("movie", StringComparison.OrdinalIgnoreCase);
        var yearOk = ids.Year is not { } y
            || intro.Contains(y.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            || intro.Contains((y - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return kindOk && yearOk;
    }

    /// <summary>
    /// The sections of a Wikipedia article that trivia comes from (production,
    /// background, design, effects, music, themes and the like) as plain text.
    /// Plot, reception, release and similar sections are left out.
    /// </summary>
    public async Task<string> WikipediaTriviaSectionsAsync(string title, CancellationToken ct)
    {
        var url = "https://en.wikipedia.org/w/api.php?action=query&prop=extracts&explaintext=1&exsectionformat=wiki"
            + "&redirects=1&format=json&formatversion=2&titles=" + Uri.EscapeDataString(title);
        var data = await GetJsonAsync(url, "application/json", ct).ConfigureAwait(false);
        var text = data?["query"]?["pages"]?.AsArray().FirstOrDefault()?["extract"]?.ToString() ?? string.Empty;
        return PickSections(text, MaxSectionChars);
    }

    internal static string PickSections(string article, int maxChars)
    {
        var sb = new StringBuilder();
        var keepTop = false; // inside a wanted level-2 section
        var keep = false;
        foreach (var line in article.Split('\n'))
        {
            var h = HeadingRegex().Match(line);
            if (h.Success)
            {
                var level = h.Groups[1].Value.Length;
                var name = h.Groups[2].Value;
                if (level == 2)
                {
                    keepTop = WantedRegex().IsMatch(name) && !UnwantedRegex().IsMatch(name);
                    keep = keepTop;
                }
                else
                {
                    keep = !UnwantedRegex().IsMatch(name) && (keepTop || WantedRegex().IsMatch(name));
                }

                if (keep)
                {
                    sb.Append('\n').Append(line.Trim()).Append('\n');
                }

                continue;
            }

            if (keep && line.Trim().Length > 0)
            {
                sb.Append(line.Trim()).Append('\n');
            }

            if (sb.Length >= maxChars)
            {
                break;
            }
        }

        return sb.Length > maxChars ? sb.ToString(0, maxChars) : sb.ToString();
    }

    private static string Clean(string id) => new(id.Where(char.IsLetterOrDigit).ToArray());

    // Wikidata and Wikipedia answer 429 when asked too quickly, so requests to each
    // host go one at a time with a pause between them, and a 429 is retried later.
    // One queue per host: requests to a host go one at a time with its pause between
    // them, while different hosts (Wikidata, Wikipedia, OMDb, TMDb) run side by side.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Gates = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> LastRequest = new();
    private static readonly TimeSpan[] Backoff = { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60) };

    internal static TimeSpan MinInterval(string host) =>
        host.Contains("wikidata", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromSeconds(1.5)
        : host.Contains("omdbapi", StringComparison.OrdinalIgnoreCase) || host.Contains("themoviedb", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromSeconds(0.2)
        : TimeSpan.FromSeconds(1);

    // Wikidata moved its query service to a QLever backend at query-next.wikidata.org;
    // the old Blazegraph host stays as a fallback while it still answers. Prefixes are
    // declared explicitly and no Blazegraph-only features (SERVICE wikibase:label) are used.
    private static readonly string[] SparqlEndpoints = { "https://query-next.wikidata.org/sparql", "https://query.wikidata.org/sparql" };

    private const string SparqlPrefixes = """
        PREFIX wd: <http://www.wikidata.org/entity/>
        PREFIX wdt: <http://www.wikidata.org/prop/direct/>
        PREFIX p: <http://www.wikidata.org/prop/>
        PREFIX ps: <http://www.wikidata.org/prop/statement/>
        PREFIX pq: <http://www.wikidata.org/prop/qualifier/>
        PREFIX rdfs: <http://www.w3.org/2000/01/rdf-schema#>
        PREFIX schema: <http://schema.org/>

        """;

    private static DateTime _fallbackUntil;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private async Task<JsonNode?> SparqlAsync(string query, CancellationToken ct)
    {
        // After the new service fails, use the old one for an hour before trying again.
        var first = DateTime.UtcNow < _fallbackUntil ? 1 : 0;
        for (var i = first; ; i++)
        {
            try
            {
                return await GetJsonAsync(SparqlEndpoints[i] + "?query=" + Uri.EscapeDataString(SparqlPrefixes + query), "application/sparql-results+json", ct).ConfigureAwait(false);
            }
            catch (Exception e) when ((e is HttpRequestException or System.Text.Json.JsonException) && i + 1 < SparqlEndpoints.Length)
            {
                _fallbackUntil = DateTime.UtcNow.AddHours(1);
                _logger.LogWarning("Media Insights: {Endpoint} failed ({Error}); using {Next} for the next hour", SparqlEndpoints[i], e.Message, SparqlEndpoints[i + 1]);
            }
        }
    }

    /// <summary>
    /// OMDb's short and long plot, looked up by IMDb id (exact, unlike a title and
    /// year search). Nulls when OMDb doesn't know the title or has no plot.
    /// </summary>
    public async Task<(string? Short, string? Long, int? Votes)> OmdbPlotsAsync(string imdbId, string apiKey, CancellationToken ct)
    {
        int? votes = null;
        async Task<string?> Plot(string kind)
        {
            var url = $"https://www.omdbapi.com/?i={Clean(imdbId)}&plot={kind}&r=json&apikey={Uri.EscapeDataString(apiKey.Trim())}";
            var data = await GetJsonAsync(url, "application/json", ct, allowErrorBody: true).ConfigureAwait(false);
            if (data?["Response"]?.ToString() == "False")
            {
                var error = data["Error"]?.ToString() ?? "unknown error";
                if (error.Contains("not found", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                // Invalid key, daily limit reached and the like: worth trying again later.
                throw new HttpRequestException("OMDb: " + error);
            }

            votes ??= ParseVotes(data?["imdbVotes"]?.ToString());
            var plot = data?["Plot"]?.ToString();
            return string.IsNullOrWhiteSpace(plot) || plot == "N/A" ? null : System.Net.WebUtility.HtmlDecode(plot.Trim());
        }

        var shortPlot = await Plot("short").ConfigureAwait(false);
        var longPlot = await Plot("full").ConfigureAwait(false);
        return (shortPlot, longPlot, votes);
    }

    /// <summary>The number of IMDb votes, from OMDb, or null when unknown.</summary>
    public async Task<int?> OmdbVotesAsync(string imdbId, string apiKey, CancellationToken ct)
    {
        var url = $"https://www.omdbapi.com/?i={Clean(imdbId)}&r=json&apikey={Uri.EscapeDataString(apiKey.Trim())}";
        var data = await GetJsonAsync(url, "application/json", ct, allowErrorBody: true).ConfigureAwait(false);
        if (data?["Response"]?.ToString() == "False")
        {
            var error = data["Error"]?.ToString() ?? "unknown error";
            return error.Contains("not found", StringComparison.OrdinalIgnoreCase) ? null : throw new HttpRequestException("OMDb: " + error);
        }

        return ParseVotes(data?["imdbVotes"]?.ToString());
    }

    internal static int? ParseVotes(string? votes) =>
        int.TryParse((votes ?? string.Empty).Replace(",", string.Empty, StringComparison.Ordinal), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>
    /// The title's taglines from TMDb's translations, keyed by the wanted language
    /// codes ("en" included when asked for), and its TMDb vote count, in one call (details
    /// with the translations appended). Languages TMDb has no tagline for are left out.
    /// Accepts a v3 API key or a v4 read access token.
    /// </summary>
    public async Task<(Dictionary<string, string> Taglines, string? EnglishOverview, int? Votes)> TmdbTaglinesAsync(string tmdbId, bool isSeries, IReadOnlyCollection<string> languages, string apiKey, CancellationToken ct)
    {
        var key = apiKey.Trim();
        var bearer = key.Length > 40 ? key : null;
        var url = $"https://api.themoviedb.org/3/{(isSeries ? "tv" : "movie")}/{Clean(tmdbId)}?append_to_response=translations"
            + (bearer is null ? "&api_key=" + Uri.EscapeDataString(key) : string.Empty);
        var data = await GetJsonAsync(url, "application/json", ct, allowErrorBody: true, bearer: bearer).ConfigureAwait(false);
        if (data?["status_code"] is { } code && (int)code is 7)
        {
            throw new HttpRequestException("TMDb: invalid API key");
        }

        int? votes = data?["vote_count"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;
        var all = data?["translations"]?["translations"]?.AsArray() ?? new JsonArray();
        var englishOverview = all
            .Where(t => t?["iso_639_1"]?.ToString() == "en")
            .OrderByDescending(t => t?["iso_3166_1"]?.ToString() == "US")
            .Select(t => t?["data"]?["overview"]?.ToString().Trim())
            .FirstOrDefault(o => !string.IsNullOrEmpty(o));
        var entries = all
            .Select(t => (
                Lang: t?["iso_639_1"]?.ToString().ToLowerInvariant() ?? string.Empty,
                Region: t?["iso_3166_1"]?.ToString().ToLowerInvariant() ?? string.Empty,
                Tagline: t?["data"]?["tagline"]?.ToString().Trim() ?? string.Empty))
            .Where(t => t.Tagline.Length > 0)
            .ToList();
        var taglines = new Dictionary<string, string>();
        foreach (var wanted in languages)
        {
            var parts = wanted.ToLowerInvariant().Split('-');
            var match = entries.Where(e => e.Lang == parts[0])
                .OrderByDescending(e => parts.Length > 1 && e.Region == parts[1])
                .ThenByDescending(e => e.Region == parts[0] || (parts[0] == "en" && e.Region == "us"))
                .Select(e => e.Tagline)
                .FirstOrDefault();
            if (match is not null)
            {
                taglines[wanted] = match;
            }
        }

        return (taglines, englishOverview, votes);
    }

    private async Task<JsonNode?> GetJsonAsync(string url, string accept, CancellationToken ct, bool allowErrorBody = false, string? bearer = null)
    {
        var host = new Uri(url).Host;
        for (var attempt = 0; ; attempt++)
        {
            var gate = Gates.GetOrAdd(host, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct).ConfigureAwait(false);
            HttpResponseMessage resp;
            try
            {
                if (LastRequest.TryGetValue(host, out var last))
                {
                    var wait = last + MinInterval(host) - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait, ct).ConfigureAwait(false);
                    }
                }

                using var client = _httpClientFactory.CreateClient();
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd(UserAgent);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
                if (bearer is not null)
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                }

                // A hung query would otherwise wait for HttpClient's 100 s default.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(RequestTimeout);
                try
                {
                    resp = await client.SendAsync(req, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new HttpRequestException($"{host} did not answer within {RequestTimeout.TotalSeconds:0} s");
                }
            }
            finally
            {
                LastRequest.AddOrUpdate(host, DateTime.UtcNow, (_, old) => old > DateTime.UtcNow ? old : DateTime.UtcNow);
                gate.Release();
            }

            using (resp)
            {
                // 502/504: the Wikidata query service timed out or was overloaded; worth another try.
                var busy = resp.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.ServiceUnavailable
                    or System.Net.HttpStatusCode.BadGateway or System.Net.HttpStatusCode.GatewayTimeout;
                if (busy && attempt < Backoff.Length)
                {
                    var delay = resp.Headers.RetryAfter?.Delta is { } d && d <= TimeSpan.FromMinutes(2) ? d : Backoff[attempt];
                    // Hold back every request to this host, not just this one, so titles prepared
                    // side by side don't keep knocking while the host wants a pause.
                    var until = DateTime.UtcNow + delay - MinInterval(host);
                    LastRequest.AddOrUpdate(host, until, (_, old) => old > until ? old : until);
                    _logger.LogInformation("{Host} asked to slow down; pausing requests to it for {Seconds}s", host, (int)delay.TotalSeconds);
                    continue;
                }

                if (!(allowErrorBody && (int)resp.StatusCode is 401 or 404))
                {
                    resp.EnsureSuccessStatusCode();
                }

                return JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
        }
    }

    /// <summary>English labels for Wikidata items, 50 per request.</summary>
    private async Task<Dictionary<string, string>> WikidataLabelsAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        var labels = new Dictionary<string, string>();
        foreach (var chunk in ids.Chunk(50))
        {
            var url = "https://www.wikidata.org/w/api.php?action=wbgetentities&format=json&props=labels&languages=en&ids=" + string.Join("%7C", chunk.Select(Clean));
            var data = await GetJsonAsync(url, "application/json", ct).ConfigureAwait(false);
            foreach (var id in chunk)
            {
                if (data?["entities"]?[id]?["labels"]?["en"]?["value"]?.ToString() is { Length: > 0 } label)
                {
                    labels[id] = label;
                }
            }
        }

        return labels;
    }

    public async Task<List<AwardRow>> WikidataAwardsAsync(TitleIds ids, CancellationToken ct)
    {
        if (WorkPattern(ids) is not { } work)
        {
            return new();
        }

        var query = AwardsQuery.Replace("WORK", work, StringComparison.Ordinal);
        var data = await SparqlAsync(query, ct).ConfigureAwait(false);
        static string? QId(JsonNode? b, string name) =>
            b?[name]?["value"]?.ToString() is { } uri && uri.LastIndexOf('/') is var i and >= 0 && uri[(i + 1)..] is { Length: > 1 } q && q[0] == 'Q' ? q : null;
        var bindings = (data?["results"]?["bindings"]?.AsArray() ?? new JsonArray()).Where(b => b is not null).ToList();
        var labels = await WikidataLabelsAsync(bindings.SelectMany(b => new[] { QId(b, "award"), QId(b, "for") }).OfType<string>().Distinct().ToList(), ct).ConfigureAwait(false);
        var rows = new List<AwardRow>();
        foreach (var b in bindings)
        {
            if (QId(b, "award") is not { } award || !labels.TryGetValue(award, out var awardLabel))
            {
                continue;
            }

            rows.Add(new AwardRow
            {
                Result = b!["kind"]?["value"]?.ToString() ?? string.Empty,
                Award = awardLabel,
                For = QId(b, "for") is { } f ? labels.GetValueOrDefault(f) : null,
                Year = b["year"]?["value"]?.ToString(),
            });
        }

        return rows;
    }
}
