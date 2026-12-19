using System.Reflection;
using System.Text.Json;
using Anthropic;
using Anthropic.Core;
using Anthropic.Models.Messages;
using Jellyfin.Plugin.MediaInsights.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>Facts about a title that Claude writes from.</summary>
public class TitleFacts
{
    public string Type { get; set; } = "film";

    public string Title { get; set; } = string.Empty;

    public int? Year { get; set; }

    public IReadOnlyList<string> Genres { get; set; } = Array.Empty<string>();

    public string? Overview { get; set; }

    public IReadOnlyDictionary<string, string> Ids { get; set; } = new Dictionary<string, string>();

    public IReadOnlyList<string> Director { get; set; } = Array.Empty<string>();

    public IReadOnlyList<string> Cast { get; set; } = Array.Empty<string>();

    /// <summary>For a series: whether it still runs, or how it ended (see <see cref="SeriesEnd"/>).</summary>
    public string? SeriesStatus { get; set; }
}

/// <summary>What a title written earlier still lacks. Kept on disk while a batch runs.</summary>
public class FillJob
{
    public Guid ItemId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>OMDb had no plot, so Claude writes the English one.</summary>
    public bool WritePlot { get; set; }

    /// <summary>Languages that need every text translated.</summary>
    public List<string> Languages { get; set; } = new();

    /// <summary>Languages that have the other texts but lack the plot.</summary>
    public List<string> PlotLanguages { get; set; } = new();

    /// <summary>
    /// A series that ended (per TMDB) was written without a tag and before its ending was
    /// known: Claude decides once whether "Cancelled too soon" fits.
    /// </summary>
    public bool CheckEndTag { get; set; }

    /// <summary>
    /// For <see cref="CheckEndTag"/>: "Cancelled before it was found" may be picked (the series
    /// isn't over the hidden gem vote limit).
    /// </summary>
    public bool LostGemAllowed { get; set; } = true;

    /// <summary>How the series ended, for <see cref="CheckEndTag"/>.</summary>
    public string? SeriesStatus { get; set; }

    /// <summary>
    /// Texts written under an older rule (request keys such as "mood"): Claude writes only these
    /// again, leaving the rest as it is.
    /// </summary>
    public List<string> RewriteParts { get; set; } = new();

    public bool NeedsClaude => WritePlot || Languages.Count > 0 || PlotLanguages.Count > 0 || CheckEndTag || RewriteParts.Count > 0;
}

/// <summary>What Claude returned for a <see cref="FillJob"/>.</summary>
public class FillResult
{
    public string? PlotShort { get; set; }

    public string? PlotLong { get; set; }

    public Dictionary<string, InsightsText> Translations { get; set; } = new();

    /// <summary>For <see cref="FillJob.CheckEndTag"/>: the tag, or null when it doesn't fit.</summary>
    public string? EndTag { get; set; }

    /// <summary>The tag as a headline in each language, keyed by language code.</summary>
    public Dictionary<string, string> EndTagTranslations { get; set; } = new();

    /// <summary>For <see cref="FillJob.RewriteParts"/>: the rewritten texts by part (parts that came back empty are left out).</summary>
    public Dictionary<string, string> Rewritten { get; set; } = new();

    /// <summary>The rewritten texts in each language: language code → part → text.</summary>
    public Dictionary<string, Dictionary<string, string>> RewrittenTranslations { get; set; } = new();
}

/// <summary>One Claude request, sendable directly or as part of a batch.</summary>
public class ClaudeRequest
{
    public required string Model { get; init; }

    public long MaxTokens { get; init; } = 32000;

    public string? System { get; init; }

    public required List<MessageParam> Messages { get; init; }

    public bool WebSearch { get; init; }

    /// <summary>Most web searches Claude may make in this request.</summary>
    public int MaxSearches { get; init; } = 5;

    public required OutputConfig Output { get; init; }

    /// <summary>Which part of the work this is, for the cost statistics: extract, write, translate, renewal or revival.</summary>
    public string Part { get; init; } = "write";

    // Optional fields are left unset rather than set to null: the Batches API rejects
    // "system": null ("Input should be a valid list") and "tools": null.
    public MessageCreateParams ToCreateParams()
    {
        var p = new MessageCreateParams { Model = Model, MaxTokens = MaxTokens, Messages = Messages, OutputConfig = Output };
        if (System is not null)
        {
            p = p with { System = System };
        }

        if (WebSearch)
        {
            p = p with { Tools = [new ToolUnion(new WebSearchTool20260209 { MaxUses = Math.Max(1, MaxSearches) })] };
        }

        return p;
    }

    public Anthropic.Models.Messages.Batches.Params ToBatchParams()
    {
        var p = new Anthropic.Models.Messages.Batches.Params { Model = Model, MaxTokens = MaxTokens, Messages = Messages, OutputConfig = Output };
        if (System is not null)
        {
            p = p with { System = System };
        }

        if (WebSearch)
        {
            p = p with { Tools = [new ToolUnion(new WebSearchTool20260209 { MaxUses = Math.Max(1, MaxSearches) })] };
        }

        return p;
    }
}

/// <summary>The two Claude calls: sorting trivia by kind, and writing the texts.</summary>
public class ClaudeWriter
{
    private static readonly Lazy<string> Brief = new(() =>
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream(typeof(Plugin).Namespace + ".Resources.brief.md")
            ?? throw new InvalidOperationException("brief.md is missing from the plugin");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ILogger<ClaudeWriter> _logger;

    public ClaudeWriter(UsageLog usage, ILogger<ClaudeWriter> logger)
    {
        Usage = usage;
        _logger = logger;
    }

    /// <summary>Where every response's usage is recorded.</summary>
    public UsageLog Usage { get; }

    /// <summary>
    /// Send one request right away, finish it if a long web search paused it, and record
    /// the usage of every response. In a scheduled run, stops once the monthly cap is reached.
    /// </summary>
    /// <param name="rounds">When given, receives every response of the turn (more than one when it paused).</param>
    public async Task<Message> SendAsync(ClaudeRequest request, PluginConfiguration cfg, CancellationToken ct, string? part = null, List<Message>? rounds = null)
    {
        Usage.CheckCap(cfg);
        var resp = await Client(cfg).Messages.Create(request.ToCreateParams(), cancellationToken: ct).ConfigureAwait(false);
        Usage.Record(resp, part ?? request.Part);
        return await ContinuePausedAsync(request, resp, cfg, ct, part, rounds).ConfigureAwait(false);
    }

    internal static AnthropicClient Client(PluginConfiguration cfg)
    {
        var key = string.IsNullOrWhiteSpace(cfg.ApiKey) ? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") : cfg.ApiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidOperationException("No Claude API key: set one on the Media Insights settings page.");
        }

        return new AnthropicClient { ApiKey = key };
    }

    private static Dictionary<string, JsonElement> Schema(object schema) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(schema))!;

    private static ApiEnum<string, Effort> ParseEffort(string? s) => s?.ToLowerInvariant() switch
    {
        "low" => Effort.Low,
        "high" => Effort.High,
        "max" => Effort.Max,
        _ => Effort.Medium,
    };

    /// <summary>
    /// Draw trivia candidates out of Wikipedia article sections, each sorted
    /// into a kind, with one cheap call.
    /// </summary>
    public async Task<List<TriviaItem>> ExtractTriviaAsync(string title, int? year, string sections, PluginConfiguration cfg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sections))
        {
            return new();
        }

        var resp = await SendAsync(ExtractRequest(title, year, sections, cfg), cfg, ct).ConfigureAwait(false);
        return ParseExtract(resp);
    }

    /// <summary>The request behind <see cref="ExtractTriviaAsync"/>.</summary>
    public static ClaudeRequest ExtractRequest(string title, int? year, string sections, PluginConfiguration cfg)
    {
        var kinds = string.Join('\n', Trivia.Kinds.Select(k => $"- {k.Key}: {k.Value}"));
        var schema = new
        {
            type = "object",
            properties = new
            {
                trivia = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new
                        {
                            text = new { type = "string" },
                            kind = new { type = "string", @enum = Trivia.Kinds.Keys.ToArray() },
                        },
                        required = new[] { "text", "kind" },
                        additionalProperties = false,
                    },
                },
            },
            required = new[] { "trivia" },
            additionalProperties = false,
        };

        var prompt =
            $"Below are sections of the Wikipedia article on \"{title}\"{(year is null ? string.Empty : $" ({year})")}. "
            + "List up to 30 standalone trivia facts from them that a viewer would enjoy: one or two sentences each, "
            + "at most 60 words, in your own words, each understandable without the others. Keep names as written. "
            + "Only use facts stated in the text. Leave out spoilers: anything that gives away a turn in the story "
            + "(who dies, who someone really is, who appears late or only at the end, twists, how it ends, changed endings), "
            + "even as a hint; when in doubt, leave it out. Also leave out plain lists of names, dates and numbers, "
            + "and anything you would have to guess. Keep the article's order.\n\n"
            + "Sort each fact into exactly one kind. When several fit, pick the first that fits in this order:\n"
            + kinds + "\n\nArticle sections:\n" + sections;

        return new ClaudeRequest
        {
            Model = cfg.Model,
            Part = "extract",
            Messages = [new UserMessageParam { Content = prompt }],
            Output = new OutputConfig
            {
                Effort = Effort.Low,
                Format = new JsonOutputFormat { Schema = Schema(schema) },
            },
        };
    }

    /// <summary>Read the trivia candidates out of an extraction reply.</summary>
    public List<TriviaItem> ParseExtract(Message resp)
    {
        if (resp.StopReason != StopReason.EndTurn)
        {
            _logger.LogWarning("Drawing trivia from Wikipedia stopped: {Reason}", resp.StopReason);
            return new();
        }

        var text = resp.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text;
        if (text is null)
        {
            return new();
        }

        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.GetProperty("trivia").EnumerateArray()
            .Select(row => new TriviaItem
            {
                Text = row.GetProperty("text").GetString() ?? string.Empty,
                Kind = row.GetProperty("kind").GetString(),
            })
            .Where(t => t.Text.Length > 0)
            .ToList();
    }

    private static object TextSchema(bool plots)
    {
        var properties = new Dictionary<string, object>
        {
            ["label"] = new { type = "string", description = "The tag translated as a short headline; empty string when there is no tag." },
            ["consensus"] = new { type = "string" },
            ["consensus_short"] = new { type = "string" },
            ["mood"] = new { type = "string" },
            ["headsup"] = new { type = "string" },
            ["awards"] = new { type = "string" },
            ["trivia"] = new { type = "array", items = new { type = "string" } },
        };
        if (plots)
        {
            properties["plot_short"] = new { type = "string" };
            properties["plot_long"] = new { type = "string" };
        }

        return new { type = "object", properties, required = properties.Keys.ToArray(), additionalProperties = false };
    }

    private static object PlotOnlySchema() => new
    {
        type = "object",
        properties = new { plot_short = new { type = "string" }, plot_long = new { type = "string" } },
        required = new[] { "plot_short", "plot_long" },
        additionalProperties = false,
    };

    private static object TranslationsSchema(IReadOnlyList<string> languages, bool plots, IReadOnlyList<string>? plotOnly = null)
    {
        var properties = languages.ToDictionary(l => l, _ => TextSchema(plots));
        foreach (var l in plotOnly ?? Array.Empty<string>())
        {
            properties[l] = PlotOnlySchema();
        }

        return new { type = "object", properties, required = properties.Keys.ToArray(), additionalProperties = false };
    }

    private static object OutputSchema(IReadOnlyList<string> languages, bool plots)
    {
        var properties = new Dictionary<string, object>
        {
            ["skip"] = new { type = "string", @enum = new[] { string.Empty, "negative", "unknown" }, description = "Empty string unless the title should be skipped." },
            ["label"] = new { type = "string", @enum = new[] { string.Empty }.Concat(Insights.Labels).ToArray() },
            ["consensus"] = new { type = "string" },
            ["consensus_short"] = new { type = "string" },
            ["mood"] = new { type = "string" },
            ["headsup"] = new { type = "string", description = "Empty string when not needed." },
            ["trivia"] = new { type = "array", items = new { type = "string" } },
            ["awards"] = new { type = "string", description = "Empty string when nothing notable." },
        };
        if (plots)
        {
            properties["plot_short"] = new { type = "string", description = "Empty string when omdb_plot is given." };
            properties["plot_long"] = new { type = "string", description = "Empty string when omdb_plot is given." };
        }

        if (languages.Count > 0)
        {
            properties["translations"] = TranslationsSchema(languages, plots);
        }

        return new
        {
            type = "object",
            properties,
            required = properties.Keys.ToArray(),
            additionalProperties = false,
        };
    }

    internal static string LanguageNames(IEnumerable<string> languages) => string.Join(", ", languages.Select(l =>
    {
        try
        {
            return $"{l} ({System.Globalization.CultureInfo.GetCultureInfo(l).EnglishName})";
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return l;
        }
    }));

    internal static Dictionary<string, InsightsText>? ParseTranslations(JsonElement root)
    {
        if (!root.TryGetProperty("translations", out var tr) || tr.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var all = new Dictionary<string, InsightsText>();
        foreach (var lang in tr.EnumerateObject())
        {
            var t = lang.Value;
            string? S(string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } x ? x.Trim() : null;
            all[lang.Name.ToLowerInvariant()] = new InsightsText
            {
                Label = S("label"),
                Consensus = S("consensus"),
                ConsensusShort = S("consensus_short"),
                Mood = S("mood"),
                HeadsUp = S("headsup"),
                Awards = S("awards"),
                PlotShort = S("plot_short"),
                PlotLong = S("plot_long"),
                Trivia = t.TryGetProperty("trivia", out var tv) && tv.ValueKind == JsonValueKind.Array
                    ? tv.EnumerateArray().Select(e => e.GetString()?.Trim() ?? string.Empty).Where(x => x.Length > 0).ToList()
                    : new(),
            };
        }

        return all.Count == 0 ? null : all;
    }

    /// <summary>
    /// Translate texts already written in English into the given languages.
    /// Used for titles written before a language was added.
    /// </summary>
    public static ClaudeRequest TranslateRequest(Insights english, IReadOnlyList<string> languages, PluginConfiguration cfg)
    {
        var source = new Dictionary<string, object?>
        {
            ["label"] = english.Label ?? string.Empty,
            ["consensus"] = english.Consensus ?? string.Empty,
            ["consensus_short"] = english.ConsensusShort ?? string.Empty,
            ["mood"] = english.Mood ?? string.Empty,
            ["headsup"] = english.HeadsUp ?? string.Empty,
            ["awards"] = english.Awards ?? string.Empty,
            ["trivia"] = english.Trivia,
        };
        var prompt = $"Translate these texts about the {(english.Title is null ? "title" : $"title \"{english.Title}\"")} into: {LanguageNames(languages)}. "
            + "They appear on a media app's detail page. Write natural, idiomatic text in each language, as a native film writer would, "
            + "not word for word. Keep names as written, and keep film and series titles exactly as in the English text: never translate a title. "
            + "The label is a short editorial headline; translate it as one. Keep empty strings empty and keep the trivia in the same order. "
            + "Reply with the JSON object only.\n\n" + JsonSerializer.Serialize(source, Indented);
        return new ClaudeRequest
        {
            Model = cfg.Model,
            Part = "translate",
            Messages = [new UserMessageParam { Content = prompt }],
            Output = new OutputConfig
            {
                Effort = Effort.Low,
                Format = new JsonOutputFormat
                {
                    Schema = Schema(new
                    {
                        type = "object",
                        properties = new { translations = TranslationsSchema(languages, plots: false) },
                        required = new[] { "translations" },
                        additionalProperties = false,
                    }),
                },
            },
        };
    }

    /// <summary>Read the translations out of a <see cref="TranslateRequest"/> reply.</summary>
    public static Dictionary<string, InsightsText> ParseTranslate(Message resp)
    {
        if (resp.StopReason != StopReason.EndTurn)
        {
            throw new InvalidOperationException($"Translating stopped early: {resp.StopReason}");
        }

        var text = resp.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text
            ?? throw new InvalidOperationException("No text in Claude's reply.");
        using var doc = JsonDocument.Parse(text);
        return ParseTranslations(doc.RootElement) ?? new();
    }

    /// <summary>
    /// Fill in what a title written earlier lacks: the English plot (written by
    /// Claude when OMDb had none), whole translations for new languages, and the
    /// plot in languages that already have the other texts.
    /// </summary>
    public static ClaudeRequest FillRequest(Insights english, FillJob job, string? overview, PluginConfiguration cfg)
    {
        var source = new Dictionary<string, object?>
        {
            ["title"] = english.Title,
            ["year"] = english.Year,
            ["overview"] = overview,
            ["label"] = english.Label ?? string.Empty,
            ["consensus"] = english.Consensus ?? string.Empty,
            ["consensus_short"] = english.ConsensusShort ?? string.Empty,
            ["mood"] = english.Mood ?? string.Empty,
            ["headsup"] = english.HeadsUp ?? string.Empty,
            ["awards"] = english.Awards ?? string.Empty,
            ["trivia"] = english.Trivia,
        };
        var plots = cfg.PlotsOn();
        if (plots && !job.WritePlot)
        {
            source["plot_short"] = english.PlotShort ?? string.Empty;
            source["plot_long"] = english.PlotLong ?? string.Empty;
        }

        var parts = new List<string>();
        if (job.WritePlot)
        {
            parts.Add("Write plot_short and plot_long in English for this title, following the Plot section of the brief. "
                + "Check the story with web search unless you know it well. Leave both empty if you can't find out what it is about.");
        }

        if (job.Languages.Count > 0)
        {
            parts.Add($"Translate the texts{(plots ? ", the plot included," : string.Empty)} into {LanguageNames(job.Languages)}. "
                + "Write natural, idiomatic text, as a native film writer would, not word for word. Keep names as written, and keep film and series titles exactly as in the English text: never translate a title. "
                + "The label is a short editorial headline; translate it as one. Keep empty strings empty and keep the trivia in the same order.");
        }

        if (job.PlotLanguages.Count > 0)
        {
            parts.Add($"Translate only the plot (plot_short and plot_long) into {LanguageNames(job.PlotLanguages)}, naturally and idiomatically.");
        }

        var tagLanguages = EndTagLanguages(english, job);
        if (job.RewriteParts.Count > 0 && !job.CheckEndTag)
        {
            // The same languages: those already translated and those being added.
            tagLanguages = EndTagLanguages(english, new FillJob { CheckEndTag = true, Languages = job.Languages });
        }
        if (job.CheckEndTag)
        {
            source["series_status"] = job.SeriesStatus;
            parts.Add("This series has ended (see series_status), and its label was decided before that was known. "
                + (job.LostGemAllowed
                    ? "Decide only whether an ending tag fits, following the Label section of the brief: `Cancelled before it was found` when it was cancelled too soon AND is a hidden gem (its label says `A hidden gem`, or it clearly meets that rule), else `Cancelled too soon` when only that fits. Set end_tag to the tag, or to an empty string when neither fits. "
                    : "Decide only whether the `Cancelled too soon` tag fits, following the Label section of the brief (it is too widely seen to be a hidden gem): set end_tag to it, or to an empty string when it doesn't fit. ")
                + "Check with web search whether it was cancelled and how that was received, unless you know it well. Don't change the other texts."
                + (tagLanguages.Count > 0 ? $" Give the tag as a short headline in {LanguageNames(tagLanguages)} under end_tag_translations (empty strings when end_tag is empty)." : string.Empty));
        }

        if (job.RewriteParts.Count > 0)
        {
            var names = string.Join(", ", job.RewriteParts.Select(p => $"`{p}`"));
            parts.Add($"These texts were written under an older rule: {names}. Write only these again, following their sections in the brief, "
                + "and put them under rewritten. Base them on the other texts and what you know of the title. Don't change the other texts."
                + (tagLanguages.Count > 0 ? $" Give the rewritten texts in {LanguageNames(tagLanguages)} too, under rewritten_translations, written as a native film writer would." : string.Empty));
        }

        var properties = new Dictionary<string, object>();
        if (job.RewriteParts.Count > 0)
        {
            object PartsObject() => new
            {
                type = "object",
                properties = job.RewriteParts.ToDictionary(p => p, _ => (object)new { type = "string" }),
                required = job.RewriteParts.ToArray(),
                additionalProperties = false,
            };
            properties["rewritten"] = PartsObject();
            if (tagLanguages.Count > 0)
            {
                properties["rewritten_translations"] = new
                {
                    type = "object",
                    properties = tagLanguages.ToDictionary(l => l, _ => PartsObject()),
                    required = tagLanguages.ToArray(),
                    additionalProperties = false,
                };
            }
        }

        if (job.WritePlot)
        {
            properties["plot_short"] = new { type = "string" };
            properties["plot_long"] = new { type = "string" };
        }

        if (job.Languages.Count + job.PlotLanguages.Count > 0)
        {
            properties["translations"] = TranslationsSchema(job.Languages, plots, job.PlotLanguages);
        }

        if (job.CheckEndTag)
        {
            properties["end_tag"] = new
            {
                type = "string",
                @enum = job.LostGemAllowed
                    ? new[] { string.Empty, Insights.CancelledTooSoon, Insights.LostGem }
                    : new[] { string.Empty, Insights.CancelledTooSoon },
            };
            if (tagLanguages.Count > 0)
            {
                properties["end_tag_translations"] = new
                {
                    type = "object",
                    properties = tagLanguages.ToDictionary(l => l, _ => (object)new { type = "string" }),
                    required = tagLanguages.ToArray(),
                    additionalProperties = false,
                };
            }
        }

        // A mood line alone needs the brief but no web search, and less effort.
        var writes = job.WritePlot || job.CheckEndTag;
        var brief = writes || job.RewriteParts.Count > 0;
        var prompt = $"These texts appear on a media app's detail page for the {(english.Title is null ? "title" : $"title \"{english.Title}\"")}. "
            + string.Join(' ', parts)
            + (job.WritePlot ? " Translate the plot you write." : string.Empty)
            + " Reply with the JSON object only.\n\n" + JsonSerializer.Serialize(source, Indented);
        return new ClaudeRequest
        {
            Model = cfg.Model,
            System = brief ? Brief.Value : null,
            Part = brief ? "write" : "translate",
            Messages = [new UserMessageParam { Content = prompt }],
            WebSearch = writes,
            Output = new OutputConfig
            {
                Effort = writes ? ParseEffort(cfg.Effort) : brief ? Effort.Medium : Effort.Low,
                Format = new JsonOutputFormat
                {
                    Schema = Schema(new
                    {
                        type = "object",
                        properties,
                        required = properties.Keys.ToArray(),
                        additionalProperties = false,
                    }),
                },
            },
        };
    }

    /// <summary>Languages the "Cancelled too soon" tag is needed in: those already translated and those being added.</summary>
    internal static List<string> EndTagLanguages(Insights english, FillJob job) =>
        job.CheckEndTag
            ? (english.Translations?.Keys ?? Enumerable.Empty<string>()).Concat(job.Languages).Distinct().OrderBy(l => l, StringComparer.Ordinal).ToList()
            : new();

    private static Dictionary<string, string> Texts(JsonElement el) =>
        el.ValueKind == JsonValueKind.Object
            ? el.EnumerateObject()
                .Where(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 })
                .ToDictionary(p => p.Name, p => p.Value.GetString()!.Trim())
            : new();

    /// <summary>Read a <see cref="FillRequest"/> reply.</summary>
    public static FillResult ParseFill(Message resp)
    {
        if (resp.StopReason != StopReason.EndTurn)
        {
            throw new InvalidOperationException($"Claude stopped early: {resp.StopReason}");
        }

        var text = resp.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text
            ?? throw new InvalidOperationException("No text in Claude's reply.");
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } x ? x.Trim() : null;
        return new FillResult
        {
            PlotShort = Str("plot_short"),
            PlotLong = Str("plot_long"),
            Translations = ParseTranslations(root) ?? new(),
            EndTag = Insights.CurrentLabel(Str("end_tag")) is Insights.CancelledTooSoon or Insights.LostGem ? Insights.CurrentLabel(Str("end_tag")) : null,
            EndTagTranslations = root.TryGetProperty("end_tag_translations", out var et) && et.ValueKind == JsonValueKind.Object
                ? et.EnumerateObject()
                    .Where(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 })
                    .ToDictionary(p => p.Name, p => p.Value.GetString()!.Trim())
                : new(),
            Rewritten = root.TryGetProperty("rewritten", out var rw) ? Texts(rw) : new(),
            RewrittenTranslations = root.TryGetProperty("rewritten_translations", out var rt) && rt.ValueKind == JsonValueKind.Object
                ? rt.EnumerateObject().ToDictionary(p => p.Name, p => Texts(p.Value))
                : new(),
        };
    }

    /// <summary>Fill in one title right away.</summary>
    public async Task<FillResult> FillAsync(Insights english, FillJob job, string? overview, PluginConfiguration cfg, CancellationToken ct)
    {
        var resp = await SendAsync(FillRequest(english, job, overview, cfg), cfg, ct).ConfigureAwait(false);
        return ParseFill(resp);
    }

    /// <summary>Translate one title right away.</summary>
    public async Task<Dictionary<string, InsightsText>> TranslateAsync(Insights english, IReadOnlyList<string> languages, PluginConfiguration cfg, CancellationToken ct)
    {
        var resp = await SendAsync(TranslateRequest(english, languages, cfg), cfg, ct).ConfigureAwait(false);
        return ParseTranslate(resp);
    }

    /// <summary>Write the texts for one title following brief.md.</summary>
    public async Task<Insights> WriteAsync(
        TitleFacts facts,
        IReadOnlyList<TriviaItem> trivia,
        IReadOnlyList<AwardRow>? awards,
        PluginConfiguration cfg,
        CancellationToken ct,
        string? omdbShort = null,
        string? omdbLong = null,
        int? tmdbVotes = null)
    {
        var resp = await SendAsync(WriteRequest(facts, trivia, awards, cfg, omdbShort, omdbLong, tmdbVotes), cfg, ct).ConfigureAwait(false);
        return ParseWrite(resp, cfg);
    }

    /// <summary>The request behind <see cref="WriteAsync"/>.</summary>
    public static ClaudeRequest WriteRequest(
        TitleFacts facts,
        IReadOnlyList<TriviaItem> trivia,
        IReadOnlyList<AwardRow>? awards,
        PluginConfiguration cfg,
        string? omdbShort = null,
        string? omdbLong = null,
        int? tmdbVotes = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["type"] = facts.Type,
            ["title"] = facts.Title,
            ["year"] = facts.Year,
            ["genres"] = facts.Genres,
            ["overview"] = facts.Overview,
            ["ids"] = facts.Ids,
            ["director"] = facts.Director,
            ["cast"] = facts.Cast,
            ["series_status"] = facts.SeriesStatus,
            ["trivia_candidates"] = trivia.Select(t => new Dictionary<string, object?>
            {
                ["text"] = t.Text,
                ["words"] = Trivia.WordCount(t.Text),
                ["needs_shortening"] = Trivia.WordCount(t.Text) > cfg.TriviaMaxWords,
                ["about_director"] = t.AboutDirector,
                ["director_also_acts"] = t.DirectorAlsoActs,
                ["prominent_person"] = t.ProminentPerson,
            }).ToList(),
            ["max_trivia"] = cfg.TriviaLimit(),
            ["wikidata_awards"] = awards is null
                ? "not available"
                : awards.Select(a => new Dictionary<string, string?>
                {
                    ["result"] = a.Result,
                    ["award"] = a.Award,
                    ["for"] = a.For,
                    ["year"] = a.Year,
                }).ToList(),
        };
        if (cfg.PlotsOn())
        {
            payload["omdb_plot"] = omdbShort is null && omdbLong is null
                ? "not available"
                : new Dictionary<string, string?> { ["short"] = omdbShort ?? omdbLong, ["long"] = omdbLong ?? omdbShort };
        }

        if (tmdbVotes is { } votes)
        {
            payload["tmdb_votes"] = votes;
            if (cfg.HiddenGemMaxTmdbVotes > 0 && votes >= cfg.HiddenGemMaxTmdbVotes)
            {
                payload["not_a_hidden_gem"] = $"{votes} TMDb votes is too widely seen for \"A hidden gem\" (the limit is {cfg.HiddenGemMaxTmdbVotes}).";
            }
        }

        return WriteRequest(payload, cfg);
    }

    private static ClaudeRequest WriteRequest(Dictionary<string, object?> payload, PluginConfiguration cfg)
    {
        var type = payload["type"];
        var languages = Insights.ParseLanguages(cfg.TranslationLanguages());
        var prompt = $"Write the detail-page texts for this {type}. Use web search to check how critics "
            + "received it unless you know it well. "
            + (cfg.PlotsOn()
                ? payload["omdb_plot"] is string
                    ? "Write plot_short and plot_long yourself, following the Plot section. "
                    : "Leave plot_short and plot_long empty: the OMDb plot in omdb_plot is used in English. "
                : string.Empty)
            + (languages.Count > 0
                ? $"Also give every text in these languages under \"translations\": {LanguageNames(languages)}. "
                    + (cfg.PlotsOn() ? "Translations always include the plot (the OMDb plot when given). " : string.Empty)
                : string.Empty)
            + "Reply with the JSON object only.\n\n"
            + JsonSerializer.Serialize(payload, Indented);
        return new ClaudeRequest
        {
            Model = cfg.Model,
            System = Brief.Value,
            Messages = [new UserMessageParam { Content = prompt }],
            WebSearch = true,
            Output = new OutputConfig
            {
                Effort = ParseEffort(cfg.Effort),
                Format = new JsonOutputFormat { Schema = Schema(OutputSchema(languages, cfg.PlotsOn())) },
            },
        };
    }

    /// <summary>
    /// Searches left for a resumed turn: the cap counts for the whole turn, not each round
    /// (the tool needs at least 1 while earlier searches are in the conversation).
    /// </summary>
    internal static int RemainingSearches(int max, long searched) => (int)Math.Max(1, max - searched);

    /// <summary>
    /// A long web-search turn can pause; send the turn back until it finishes.
    /// Also used for batch results that came back paused.
    /// </summary>
    public async Task<Message> ContinuePausedAsync(ClaudeRequest request, Message resp, PluginConfiguration cfg, CancellationToken ct, string? part = null, List<Message>? rounds = null)
    {
        var messages = new List<MessageParam>(request.Messages);
        rounds?.Add(resp);
        var searched = resp.Usage.ServerToolUse?.WebSearchRequests ?? 0;
        for (var round = 0; resp.StopReason == StopReason.PauseTurn && round < 5; round++)
        {
            var blocks = JsonSerializer.Deserialize<List<ContentBlockParam>>(JsonSerializer.Serialize(resp.Content))!;
            messages.Add(new AssistantMessageParam { Content = blocks });
            var next = new ClaudeRequest
            {
                Model = request.Model,
                MaxTokens = request.MaxTokens,
                System = request.System,
                Messages = messages,
                WebSearch = request.WebSearch,
                MaxSearches = RemainingSearches(request.MaxSearches, searched),
                Output = request.Output,
                Part = request.Part,
            };
            resp = await Client(cfg).Messages.Create(next.ToCreateParams(), cancellationToken: ct).ConfigureAwait(false);
            Usage.Record(resp, part ?? request.Part);
            rounds?.Add(resp);
            searched += resp.Usage.ServerToolUse?.WebSearchRequests ?? 0;
        }

        return resp;
    }

    /// <summary>Turn a finished write reply into insights.</summary>
    public static Insights ParseWrite(Message resp, PluginConfiguration cfg)
    {
        if (resp.StopReason == StopReason.Refusal)
        {
            throw new InvalidOperationException("Claude declined to write texts for this title.");
        }

        if (resp.StopReason != StopReason.EndTurn)
        {
            throw new InvalidOperationException($"Claude stopped early: {resp.StopReason}");
        }

        var text = resp.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text
            ?? throw new InvalidOperationException("No text in Claude's reply.");
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        string? Str(string name) => root.TryGetProperty(name, out var v) && v.GetString() is { Length: > 0 } s ? s.Trim() : null;
        var triviaOut = root.TryGetProperty("trivia", out var tv)
            ? tv.EnumerateArray().Select(e => e.GetString() ?? string.Empty)
            : Enumerable.Empty<string>();

        return new Insights
        {
            Generated = DateTime.UtcNow,
            Model = resp.Model.Raw(),
            Skip = Str("skip"),
            Label = Str("label"),
            Consensus = Str("consensus"),
            ConsensusShort = Str("consensus_short"),
            PlotShort = Str("plot_short"),
            PlotLong = Str("plot_long"),
            Mood = Insights.Capitalize(Str("mood")),
            HeadsUp = Str("headsup"),
            Awards = Str("awards"),
            Trivia = Trivia.CheckFinal(triviaOut, cfg),
            Translations = ParseTranslations(root),
        };
    }
}
