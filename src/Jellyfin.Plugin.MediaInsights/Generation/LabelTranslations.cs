using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Anthropic.Models.Messages;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MediaInsights.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

internal static class EnumerableExtensions
{
    public static IEnumerable<string> OrEmpty(this IEnumerable<string>? list) => list ?? Enumerable.Empty<string>();
}

/// <summary>One genre or tag of the library with the words people search for it with, per language.</summary>
public class LabelEntry
{
    /// <summary>"genre", "tag" or "collection".</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "tag";

    /// <summary>The name as written in the library.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Language → search words (the translation first). An empty list: nothing to translate.</summary>
    [JsonPropertyName("terms")]
    public Dictionary<string, List<string>> Terms { get; set; } = new();

    /// <summary>Language → where its words came from: "tmdb" (TMDb's genre names) or the model that wrote them.</summary>
    [JsonPropertyName("source")]
    public Dictionary<string, string> Source { get; set; } = new();

    /// <summary>Films and series in the library with this genre or tag.</summary>
    [JsonPropertyName("titles")]
    public int Titles { get; set; }
}

/// <summary>A word to offer while the user types: a genre, tag or person.</summary>
public class Suggestion
{
    /// <summary>The word or name to put in the search box.</summary>
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    /// <summary>"genre", "tag" or "person".</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "tag";

    /// <summary>Films and series it is on, or the person is credited in.</summary>
    [JsonPropertyName("titles")]
    public int Titles { get; set; }

    /// <summary>0 when the text starts with what was typed, 1 when a later word does.</summary>
    [JsonIgnore]
    public int Rank { get; set; }
}

/// <summary>The stored translations (labels.json).</summary>
public class LabelIndex
{
    [JsonPropertyName("built")]
    public DateTime? Built { get; set; }

    /// <summary>Key "genre:Name" or "tag:Name".</summary>
    [JsonPropertyName("labels")]
    public Dictionary<string, LabelEntry> Labels { get; set; } = new();
}

/// <summary>Library genres and tags matched by a search word.</summary>
public class LabelMatches
{
    [JsonPropertyName("genres")]
    public List<string> Genres { get; set; } = new();

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = new();

    /// <summary>Collection names as written in the library.</summary>
    [JsonPropertyName("collections")]
    public List<string> Collections { get; set; } = new();
}

/// <summary>
/// Translates the library's genres and tags into the Languages setting (and gives English
/// search words), so a search for a word in the user's language finds titles by genre or tag.
/// Genres use TMDb's official genre names when a TMDb key is set and TMDb knows the genre;
/// the rest is written by Claude (Haiku by default) in batches. Each label and language is
/// written once and kept in labels.json; later runs only add new labels and new languages.
/// </summary>
public class LabelTranslations
{
    /// <summary>Labels in one Claude call.</summary>
    public const int BatchSize = 80;

    /// <summary>
    /// Most labels written in one run. High enough for a large library to be done in one night: the
    /// words are short, so even several thousand labels cost little with a small model.
    /// </summary>
    public const int MaxPerRun = 8000;

    /// <summary>
    /// Share of the task's progress bar (percent) that translating takes: <see cref="LargeBacklogShare"/>
    /// with more than <see cref="LargeBacklog"/> labels to do, <see cref="LeadShare"/> with more than
    /// <see cref="SmallBacklog"/>, else one percent per request.
    /// </summary>
    private const int LargeBacklog = 3000;

    private const int SmallBacklog = 800;

    private const double LargeBacklogShare = 50;

    private const double LeadShare = 20;

    /// <summary>
    /// Labels given fixed words instead of a translation: the name, then its words by language ("*"
    /// for every other language). "1900s" is the decade 1900-1909 (next to "1910s" and the rest),
    /// which a translation would read as the whole century.
    /// </summary>
    internal static readonly Dictionary<string, Dictionary<string, string>> FixedTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1900s"] = new() { ["sv"] = "1900-talets början", ["*"] = "1900–1909" },
    };

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ILibraryManager? _libraryManager;
    private readonly Sources? _sources;
    private readonly UsageLog? _usage;
    private readonly ILogger _logger;
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LabelIndex? _index;

    public LabelTranslations(IApplicationPaths paths, ILibraryManager libraryManager, Sources sources, UsageLog usage, ILogger<LabelTranslations> logger)
        : this(Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "labels.json"), logger)
    {
        _libraryManager = libraryManager;
        _sources = sources;
        _usage = usage;
    }

    /// <summary>Only the store, for tests.</summary>
    internal LabelTranslations(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
    }

    /// <summary>When the translations were last updated; null before the first run.</summary>
    public DateTime? LastBuilt => Index().Built;

    /// <summary>The languages labels are translated into: the Languages setting, plus English search words.</summary>
    public static List<string> TargetLanguages(PluginConfiguration cfg) =>
        cfg.TranslationLanguages().Split(',')
            .Select(l => ServerLanguages.ToTwoLetter(l))
            .OfType<string>()
            .Append("en")
            .Distinct()
            .ToList();

    internal LabelIndex Index()
    {
        if (_index is not null)
        {
            return _index;
        }

        try
        {
            _index = File.Exists(_path) ? JsonSerializer.Deserialize<LabelIndex>(File.ReadAllText(_path)) ?? new() : new();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            _logger.LogWarning(e, "Media Insights: unreadable {Path}; genres, tags and collections are translated again", _path);
            _index = new();
        }

        ApplyFixedTerms(_index);
        return _index;
    }

    internal void Save(LabelIndex index)
    {
        ApplyFixedTerms(index);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(index, Indented));
        File.Move(_path + ".tmp", _path, true);
        _index = index;
    }

    /// <summary>Gives the labels in <see cref="FixedTerms"/> their fixed words in every stored language.</summary>
    internal static void ApplyFixedTerms(LabelIndex index)
    {
        foreach (var e in index.Labels.Values)
        {
            if (FixedTerms.TryGetValue(e.Name, out var fixedWords))
            {
                foreach (var lang in e.Terms.Keys.ToList())
                {
                    e.Terms[lang] = new List<string> { fixedWords.GetValueOrDefault(lang) ?? fixedWords["*"] };
                }
            }
        }
    }

    /// <summary>
    /// Search words: library genres and tags whose name or translation in <paramref name="language"/>
    /// (or English) holds <paramref name="query"/> as a whole word, case ignored. A partly typed word
    /// ("chri") finds nothing. Without a language, every stored language counts.
    /// </summary>
    public LabelMatches Search(string query, string? language) => Match(Index(), query, language);

    /// <summary>The separate words of a search, split at spaces and commas; one word gives an empty list.</summary>
    public static List<string> Words(string query)
    {
        var words = Regex.Split(query.Trim(), @"[\s,]+").Where(w => w.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return words.Count > 1 ? words : new List<string>();
    }

    internal static LabelMatches Match(LabelIndex index, string query, string? language)
    {
        var result = new LabelMatches();
        var q = query.Trim();
        if (q.Length == 0)
        {
            return result;
        }

        var word = new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(q) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var lang = ServerLanguages.ToTwoLetter(language);
        foreach (var e in index.Labels.Values.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var words = e.Terms
                .Where(t => lang is null || t.Key == lang || t.Key == "en")
                .SelectMany(t => t.Value)
                .Prepend(e.Name);
            if (words.Any(w => word.IsMatch(w)))
            {
                (e.Kind switch { "genre" => result.Genres, "collection" => result.Collections, _ => result.Tags }).Add(e.Name);
            }
        }

        return result;
    }

    /// <summary>
    /// Collection names in <paramref name="language"/>: library name → its name in that language, for
    /// collections translated into it (the first word written for it).
    /// </summary>
    public Dictionary<string, string> CollectionNames(string? language)
    {
        var lang = ServerLanguages.ToTwoLetter(language);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (lang is null || lang == "en")
        {
            return names;
        }

        foreach (var e in Index().Labels.Values.Where(e => e.Kind == "collection"))
        {
            if (e.Terms.GetValueOrDefault(lang) is { Count: > 0 } words)
            {
                names[e.Name] = words[0];
            }
        }

        return names;
    }

    /// <summary>Most suggestions in one answer.</summary>
    public const int MaxSuggestions = 20;

    /// <summary>
    /// Where <paramref name="prefix"/> starts a word of <paramref name="text"/> (any case): 0 at the
    /// start, 1 at a later word, -1 nowhere.
    /// </summary>
    public static int WordStartRank(string text, string prefix)
    {
        var m = new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(prefix.Trim()), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Match(text);
        return !m.Success ? -1 : m.Index == 0 ? 0 : 1;
    }

    /// <summary>
    /// Genres and tags with a word starting with <paramref name="prefix"/>, each once, in the words of
    /// <paramref name="language"/> when it has them, else the library's name (or English words).
    /// </summary>
    public List<Suggestion> SuggestLabels(string prefix, string? language) => SuggestLabels(Index(), prefix, language);

    internal static List<Suggestion> SuggestLabels(LabelIndex index, string prefix, string? language)
    {
        var result = new List<Suggestion>();
        if (prefix.Trim().Length == 0)
        {
            return result;
        }

        var lang = ServerLanguages.ToTwoLetter(language) ?? "en";
        foreach (var e in index.Labels.Values)
        {
            // The user's own language first, then the library's name, then English words.
            var texts = e.Terms.GetValueOrDefault(lang).OrEmpty()
                .Append(e.Name)
                .Concat(lang == "en" ? Enumerable.Empty<string>() : e.Terms.GetValueOrDefault("en").OrEmpty());
            var best = texts.Select(t => (t, rank: WordStartRank(t, prefix))).Where(x => x.rank >= 0).OrderBy(x => x.rank).FirstOrDefault();
            if (best.t is not null)
            {
                result.Add(new Suggestion { Text = best.t, Kind = e.Kind, Titles = e.Titles, Rank = best.rank });
            }
        }

        return result;
    }

    /// <summary>People among the suggestions while a genre or tag matches too (people can be thousands).</summary>
    public const int MaxPeopleWithLabels = 2;

    /// <summary>
    /// Suggestions merged: each text once; genres and tags first, people only in the places left, and
    /// at most <see cref="MaxPeopleWithLabels"/> of them while any genre or tag matches (else people fill
    /// every place); within each, word start before later words, then most titles.
    /// </summary>
    public static List<Suggestion> Merge(IEnumerable<Suggestion> all, int limit)
    {
        var max = Math.Clamp(limit, 1, MaxSuggestions);
        var unique = all.GroupBy(x => x.Text, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.Kind == "person" ? 1 : 0).ThenByDescending(x => x.Titles).First())
            .OrderBy(x => x.Rank)
            .ThenByDescending(x => x.Titles)
            .ThenBy(x => x.Text, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var labels = unique.Where(x => x.Kind != "person").Take(max).ToList();
        var places = labels.Count == 0 ? max : Math.Min(MaxPeopleWithLabels, max - labels.Count);
        return labels.Concat(unique.Where(x => x.Kind == "person").Take(places)).ToList();
    }

    /// <summary>Every genre and tag of the library's films and series ("genre:Name"/"tag:Name" → entry).</summary>
    private Dictionary<string, LabelEntry> ReadLibrary()
    {
        var found = new Dictionary<string, LabelEntry>(StringComparer.OrdinalIgnoreCase);
        var items = _libraryManager!.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            Recursive = true,
            IsVirtualItem = false,
        });
        // Collections too: searched by name in the user's language, and shown with that name
        foreach (var boxSet in _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.BoxSet],
            Recursive = true,
        }))
        {
            Add("collection", boxSet.Name ?? string.Empty);
        }

        foreach (var item in items)
        {
            foreach (var g in item.Genres ?? Array.Empty<string>())
            {
                Add("genre", g);
            }

            foreach (var t in item.Tags ?? Array.Empty<string>())
            {
                Add("tag", t);
            }
        }

        return found;

        void Add(string kind, string name)
        {
            var n = name.Trim();
            if (n.Length > 0)
            {
                if (!found.TryGetValue(kind + ":" + n, out var e))
                {
                    found[kind + ":" + n] = e = new LabelEntry { Kind = kind, Name = n };
                }

                e.Titles++;
            }
        }
    }

    /// <summary>
    /// Add the library's new genres and tags and the languages they lack. Genres from TMDb first;
    /// Claude writes the rest. Labels no longer in the library are dropped. Returns how many labels
    /// got new words.
    /// </summary>
    public async Task<int> UpdateAsync(PluginConfiguration cfg, CancellationToken ct, RunProgress? status = null)
    {
        if (!cfg.TranslateLabels)
        {
            return 0;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var languages = TargetLanguages(cfg);
            var old = Index();
            var index = new LabelIndex { Built = old.Built };
            var changed = false;
            foreach (var (key, fresh) in ReadLibrary())
            {
                if (old.Labels.TryGetValue(key, out var kept))
                {
                    changed |= kept.Titles != fresh.Titles;
                    kept.Titles = fresh.Titles;
                    index.Labels[key] = kept;
                }
                else
                {
                    index.Labels[key] = fresh;
                }
            }

            changed |= !index.Labels.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(old.Labels.Keys);
            var updated = new HashSet<string>();
            updated.UnionWith(await TmdbGenresAsync(index, languages, cfg, ct).ConfigureAwait(false));

            var todo = index.Labels.Values
                .Where(e => languages.Any(l => !e.Terms.ContainsKey(l)))
                // Genres, then collections (few, and shown by name), then tags
                .OrderBy(e => e.Kind switch { "genre" => 0, "collection" => 1, _ => 2 })
                // The labels on the most titles first: they matter most in a search
                .ThenByDescending(e => e.Titles)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Take(MaxPerRun)
                .ToList();
            if (todo.Count > 0 && UiTextStore.Engine(cfg) == "claude")
            {
                // Shown on the dashboard with its own share of the bar, as this can take a while on a
                // large library: half the bar for a large backlog, a fifth for a medium one, and for
                // a few new labels a percent per request
                var share = todo.Count > LargeBacklog ? LargeBacklogShare
                    : todo.Count > SmallBacklog ? LeadShare
                    : (todo.Count + BatchSize - 1) / BatchSize;
                status?.Lead("labels", share, todo.Count);
                _logger.LogInformation("Media Insights: translating {Count} genres, tags and collections, {Size} per request", todo.Count, BatchSize);
                var done = 0;
                foreach (var batch in todo.Chunk(BatchSize))
                {
                    done += batch.Length;
                    var missing = languages.Where(l => batch.Any(e => !e.Terms.ContainsKey(l))).ToList();
                    var request = Request(batch, missing, cfg);
                    _usage?.CheckCap(cfg);
                    var resp = await ClaudeWriter.Client(cfg).Messages.Create(request.ToCreateParams(), cancellationToken: ct).ConfigureAwait(false);
                    _usage?.Record(resp, request.Part);
                    var written = Parse(resp, batch, missing);
                    if (written is null)
                    {
                        var text = resp.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text ?? string.Empty;
                        _logger.LogWarning(
                            "Media Insights: tag and genre words came back unusable ({Stop}); trying again on the next run. Labels: {Names}. Reply starts: {Reply}",
                            resp.StopReason,
                            string.Join(" | ", batch.Select(e => e.Name)),
                            text.Length > 600 ? text[..600] + "…" : text);
                        status?.Update(done);
                        continue;
                    }

                    foreach (var e in batch)
                    {
                        if (!written.TryGetValue(e.Name, out var terms))
                        {
                            continue;
                        }

                        foreach (var l in missing.Where(l => !e.Terms.ContainsKey(l)))
                        {
                            e.Terms[l] = terms.GetValueOrDefault(l) ?? new();
                            e.Source[l] = cfg.LabelModel;
                        }

                        updated.Add(e.Name);
                    }

                    // Keep what is done even if a later batch fails or the cap stops the run.
                    index.Built = DateTime.UtcNow;
                    Save(index);
                    status?.Update(done);
                    _logger.LogInformation("Media Insights: genres, tags and collections {Done} of {Total} done", done, todo.Count);
                }

                status?.EndLead();
            }

            if (changed || updated.Count > 0 || old.Built is null)
            {
                index.Built = DateTime.UtcNow;
                Save(index);
            }

            if (updated.Count > 0)
            {
                _logger.LogInformation("Media Insights: translated {Count} genres, tags and collections", updated.Count);
            }

            return updated.Count;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Genres TMDb knows get its official names in each language. Returns the genres given words.</summary>
    private async Task<List<string>> TmdbGenresAsync(LabelIndex index, List<string> languages, PluginConfiguration cfg, CancellationToken ct)
    {
        var done = new List<string>();
        var genres = index.Labels.Values.Where(e => e.Kind == "genre" && languages.Any(l => !e.Terms.ContainsKey(l))).ToList();
        if (genres.Count == 0 || _sources is null || string.IsNullOrWhiteSpace(cfg.TmdbApiKey))
        {
            return done;
        }

        try
        {
            // Library genres are TMDb's names in the library's metadata language, usually English.
            var english = new List<Dictionary<int, string>>();
            var byLanguage = new Dictionary<string, List<Dictionary<int, string>>>();
            foreach (var kind in new[] { "movie", "tv" })
            {
                english.Add(await _sources.TmdbGenresAsync(kind, "en", cfg.TmdbApiKey, ct).ConfigureAwait(false));
                foreach (var l in languages.Where(l => l != "en"))
                {
                    if (!byLanguage.TryGetValue(l, out var lists))
                    {
                        byLanguage[l] = lists = new();
                    }

                    lists.Add(await _sources.TmdbGenresAsync(kind, l, cfg.TmdbApiKey, ct).ConfigureAwait(false));
                }
            }

            foreach (var e in genres)
            {
                var ids = english.Select(list => list.FirstOrDefault(g => string.Equals(g.Value, e.Name, StringComparison.OrdinalIgnoreCase)).Key).ToList();
                if (ids.All(id => id == 0))
                {
                    continue;
                }

                var any = false;
                foreach (var l in languages.Where(l => !e.Terms.ContainsKey(l)))
                {
                    var names = l == "en"
                        ? new List<string>()
                        : ids.Select((id, i) => id != 0 && byLanguage[l][i].TryGetValue(id, out var n) ? n : null).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (l != "en" && names.Count == 0)
                    {
                        continue;
                    }

                    // English: the genre's own name is already searched; Claude adds no synonyms for TMDb genres.
                    e.Terms[l] = names;
                    e.Source[l] = "tmdb";
                    any = true;
                }

                if (any)
                {
                    done.Add(e.Name);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Media Insights: could not read TMDb's genre names; Claude translates the genres instead");
        }

        return done;
    }

    /// <summary>The request that gives search words for a batch of labels in the given languages.</summary>
    public static ClaudeRequest Request(IReadOnlyList<LabelEntry> batch, IReadOnlyList<string> languages, PluginConfiguration cfg)
    {
        var termsSchema = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = languages.ToDictionary(l => l, _ => (object)new { type = "array", items = new { type = "string" } }),
            ["required"] = languages.ToArray(),
            ["additionalProperties"] = false,
        };
        var schema = new
        {
            type = "object",
            properties = new
            {
                labels = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object> { ["name"] = new { type = "string" }, ["terms"] = termsSchema },
                        required = new[] { "name", "terms" },
                        additionalProperties = false,
                    },
                },
            },
            required = new[] { "labels" },
            additionalProperties = false,
        };
        var list = string.Join("\n", batch.Select(e => $"- {e.Name} ({e.Kind})"));
        var prompt =
            "These are genres, tags and collections from a film and TV library. For each one, give the words a viewer would type into "
            + $"the search box to find it, in each of these languages: {ClaudeWriter.LanguageNames(languages)}. "
            + "Give the usual translation first, then at most two other common words or short forms with the same meaning "
            + "(for example \"sci-fi\" for science fiction). For English, give only other common words, not the name itself. "
            + "Write them the way they are written in running text in that language. A label may already be in another "
            + "language than English; translate from what it means. Return an empty list when a label has no meaning to "
            + "translate (a name, a code, a technical or bookkeeping tag such as a resolution or a source) or when nothing "
            + "else fits. Never add words that are broader or narrower than the label. Keep each name exactly as given. "
            + "A collection is the name of a group of films or series: first give the whole name as it is written in that "
            + "language, translating only ordinary words (\"Christmas Movies\" → \"Julfilmer\", \"Batman Collection\" → "
            + "\"Batman-samlingen\"); names of films, series, franchises and people in it stay exactly as they are. "
            + "Reply with the JSON object only.\n\n" + list;
        return new ClaudeRequest
        {
            Model = string.IsNullOrWhiteSpace(cfg.LabelModel) ? "claude-haiku-5-5" : cfg.LabelModel.Trim(),
            MaxTokens = 16000,
            Part = "translate",
            Messages = [new UserMessageParam { Content = prompt }],
            Output = new OutputConfig { Format = new JsonOutputFormat { Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(schema))! } },
        };
    }

    /// <summary>Read a <see cref="Request"/> reply: label name → language → words. Null when unusable.</summary>
    internal static Dictionary<string, Dictionary<string, List<string>>>? Parse(Message resp, IReadOnlyList<LabelEntry> batch, IReadOnlyList<string> languages)
    {
        if (resp.StopReason != StopReason.EndTurn
            || resp.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text is not { } json)
        {
            return null;
        }

        return ParseJson(json, batch, languages);
    }

    internal static Dictionary<string, Dictionary<string, List<string>>>? ParseJson(string json, IReadOnlyList<LabelEntry> batch, IReadOnlyList<string> languages)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("labels", out var labels) || labels.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var names = batch.Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in labels.EnumerateArray())
            {
                if (l.TryGetProperty("name", out var n) && n.GetString()?.Trim() is { } name && names.Contains(name)
                    && l.TryGetProperty("terms", out var terms) && terms.ValueKind == JsonValueKind.Object)
                {
                    result[name] = languages.ToDictionary(
                        lang => lang,
                        lang => terms.TryGetProperty(lang, out var words) && words.ValueKind == JsonValueKind.Array
                            ? words.EnumerateArray()
                                .Select(w => w.ValueKind == JsonValueKind.String ? w.GetString()?.Trim() : null)
                                .OfType<string>()
                                .Where(w => w.Length > 0 && !string.Equals(w, name, StringComparison.OrdinalIgnoreCase))
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .Take(3)
                                .ToList()
                            : new List<string>());
                }
            }

            return result.Count == 0 ? null : result;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
