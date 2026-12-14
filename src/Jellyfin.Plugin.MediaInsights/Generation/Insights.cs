using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>The texts for one film or series, as served by the API.</summary>
public class Insights
{
    public const int FormatVersion = 2;

    /// <summary>Series written from version 3 on use the stricter mood rule (no stock "one episode at a time").</summary>
    public const int SeriesFormatVersion = 3;

    /// <summary>
    /// Texts that are rewritten on their own when the brief's rule for them changes, by the key
    /// used in requests: the rule's current version. Raise a part's version (and add its release
    /// time to <see cref="PartRuleSince"/>) when its rule changes; older titles then get only that
    /// part rewritten in leftover slots, never a full rewrite. mood 2 = a precise feeling plus a
    /// short "why" (1.16.0.0).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> CurrentPartVersions = new Dictionary<string, int>
    {
        ["consensus"] = 1,
        ["consensus_short"] = 1,
        ["mood"] = 2,
        ["headsup"] = 1,
        ["awards"] = 1,
    };

    /// <summary>When each part's current rule was released: texts written after it already follow it.</summary>
    public static readonly IReadOnlyDictionary<string, DateTime> PartRuleSince = new Dictionary<string, DateTime>
    {
        ["mood"] = new(2026, 12, 10, 19, 2, 12, DateTimeKind.Utc),
    };

    /// <summary>The rule version a part was written under.</summary>
    public int PartVersion(string part) =>
        PartVersions is not null && PartVersions.TryGetValue(part, out var v) ? v
        : PartRuleSince.TryGetValue(part, out var since) && Generated >= since ? CurrentPartVersions.GetValueOrDefault(part, 1)
        : 1;

    /// <summary>Parts written under an older rule, to rewrite on their own (only parts that have text).</summary>
    public List<string> OutdatedParts() =>
        Skip is not null
            ? new()
            : CurrentPartVersions.Where(p => !string.IsNullOrWhiteSpace(GetPart(p.Key)) && PartVersion(p.Key) < p.Value).Select(p => p.Key).ToList();

    /// <summary>Marks every part as written under its current rule.</summary>
    public void MarkPartsCurrent() => PartVersions = CurrentPartVersions.Where(p => p.Value > 1).ToDictionary(p => p.Key, p => p.Value);

    /// <summary>Marks one part as written under its current rule.</summary>
    public void MarkPartCurrent(string part)
    {
        if (CurrentPartVersions.TryGetValue(part, out var v))
        {
            PartVersions ??= new();
            PartVersions[part] = v;
        }
    }

    public string? GetPart(string part) => part switch
    {
        "consensus" => Consensus,
        "consensus_short" => ConsensusShort,
        "mood" => Mood,
        "headsup" => HeadsUp,
        "awards" => Awards,
        _ => null,
    };

    public void SetPart(string part, string value)
    {
        switch (part)
        {
            case "consensus": Consensus = value; break;
            case "consensus_short": ConsensusShort = value; break;
            case "mood": Mood = value; break;
            case "headsup": HeadsUp = value; break;
            case "awards": Awards = value; break;
        }
    }

    /// <summary>The current format version for a film or a series.</summary>
    public static int CurrentVersion(bool isSeries) => isSeries ? SeriesFormatVersion : FormatVersion;

    /// <summary>The tags Claude may set; apps can show them as a headline.</summary>
    public static readonly string[] Labels = { "A modern classic", "Aged like fine wine", "A cult classic", "A mind-bender", HiddenGem, CancelledTooSoon, LostGem, FlopToCult };

    /// <summary>
    /// Stable one-word IDs for the headlines, used for Jellyfin tags and the on/off list, so the
    /// wording can change (or more headlines come) without breaking collections built on them.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> HeadlineIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["A modern classic"] = "Classic",
        ["Aged like fine wine"] = "Reappraised",
        ["A cult classic"] = "Cult",
        ["A mind-bender"] = "Mindbender",
        [HiddenGem] = "Underseen",
        [CancelledTooSoon] = "Cut-short",
        [LostGem] = "Overlooked",
        [FlopToCult] = "Flop-to-cult",
    };

    /// <summary>The headline's stable ID, or null for no headline (or one the plugin doesn't know).</summary>
    public static string? HeadlineId(string? label) =>
        CurrentLabel(label) is { } l && HeadlineIds.TryGetValue(l, out var id) ? id : null;

    /// <summary>
    /// The Jellyfin tags for a headline: its ID, and for a combined headline also the IDs of the
    /// two headlines it combines (Overlooked → Overlooked, Underseen, Cut-short), so collections
    /// built on either still find the title.
    /// </summary>
    public static List<string> HeadlineTags(string? label)
    {
        if (HeadlineId(label) is not { } id)
        {
            return new();
        }

        var tags = new List<string> { id };
        if (Combined.TryGetValue(CurrentLabel(label)!, out var parts))
        {
            tags.AddRange(parts.Select(p => HeadlineIds[p]));
        }

        return tags;
    }

    /// <summary>The two headlines each combined headline stands for.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Combined = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        [LostGem] = new[] { HiddenGem, CancelledTooSoon },
        [FlopToCult] = new[] { "Aged like fine wine", "A cult classic" },
    };

    /// <summary>The series tag that depends on how the series ended.</summary>
    public const string CancelledTooSoon = "Cancelled too soon";

    /// <summary>The hidden gem tag, which depends on how few people have seen the title.</summary>
    public const string HiddenGem = "A hidden gem";

    /// <summary>A series that is both a hidden gem and cancelled too soon: one headline for both.</summary>
    public const string LostGem = "Cancelled before it was found";

    /// <summary>Panned or ignored at release AND now a cult classic: one headline for both.</summary>
    public const string FlopToCult = "From flop to cult classic";

    /// <summary>Whether the headline needs few viewers (checked against the vote limit).</summary>
    public static bool NeedsFewVotes(string? label) => CurrentLabel(label) is HiddenGem or LostGem;

    /// <summary>First letter upper case, e.g. for the mood line.</summary>
    public static string? Capitalize(string? text) =>
        string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>Wording from earlier versions, shown with today's wording.</summary>
    public static string? CurrentLabel(string? label) => label?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "reappraised" => "Aged like fine wine",
        "cult favourite" => "A cult classic",
        "ended early" => "Cancelled too soon",
        _ => label.Trim(),
    };

    [JsonPropertyName("version")]
    public int Version { get; set; } = FormatVersion;

    /// <summary>The film or series, so the stored files are easy to tell apart.</summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("year")]
    public int? Year { get; set; }

    /// <summary>The title in other languages, from Wikidata, keyed by language code.</summary>
    [JsonPropertyName("titles")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Titles { get; set; }

    /// <summary>The English tagline (Jellyfin's, else TMDb's).</summary>
    [JsonPropertyName("tagline")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tagline { get; set; }

    /// <summary>The tagline in other languages, from TMDb, keyed by language code. Never machine-translated.</summary>
    [JsonPropertyName("taglines")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Taglines { get; set; }

    /// <summary>
    /// In an API answer: the language of <see cref="Tagline"/> ("en" when no
    /// localized tagline exists), so an app can hide an English one.
    /// </summary>
    [JsonPropertyName("taglineLanguage")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TaglineLanguage { get; set; }

    /// <summary>
    /// In an API answer: a second title to show as "aka": the one in the answer's
    /// language from Wikidata, or the library's title when <see cref="Title"/> is the
    /// original one. Null when there is none, or it is the same.
    /// </summary>
    [JsonPropertyName("akaTitle")]
    public string? AkaTitle { get; set; }

    /// <summary>The work's original language(s) from Wikidata (ISO 639-1); empty when unknown, null when not looked up.</summary>
    [JsonPropertyName("originalLanguages")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? OriginalLanguages { get; set; }

    /// <summary>The title in its original language (Jellyfin's original title).</summary>
    [JsonPropertyName("originalTitle")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalTitle { get; set; }

    /// <summary>Languages already looked up on TMDb for <see cref="Taglines"/>, found or not.</summary>
    [JsonPropertyName("taglinesChecked")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TaglinesChecked { get; set; }

    /// <summary>Languages already looked up on Wikidata for <see cref="Titles"/>, found or not.</summary>
    [JsonPropertyName("titlesChecked")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TitlesChecked { get; set; }

    [JsonPropertyName("generated")]
    public DateTime Generated { get; set; }

    [JsonPropertyName("model")]
    public string? Model { get; set; }

    /// <summary>
    /// Set when no verdict was written: "negative" (critics disliked it, the
    /// brief says to stay quiet; plot and trivia only) or "unknown" (reception too
    /// thinly covered; plot, trivia and awards only; retried later).
    /// </summary>
    [JsonPropertyName("skip")]
    public string? Skip { get; set; }

    /// <summary>
    /// For a series: the "Cancelled too soon" tag was decided knowing how the series ended
    /// (TMDB Canceled or Ended), so it isn't checked again.
    /// </summary>
    /// <summary>The rule version each part was written under, by part (see <see cref="CurrentPartVersions"/>); missing = 1.</summary>
    [JsonPropertyName("partVersions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? PartVersions { get; set; }

    [JsonPropertyName("endTagChecked")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EndTagChecked { get; set; }

    /// <summary>
    /// For a series tagged a hidden gem: whether "Cancelled before it was found" was considered
    /// (written knowing how the series ended, or checked once afterwards), so it isn't checked again.
    /// </summary>
    [JsonPropertyName("lostGemChecked")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LostGemChecked { get; set; }

    /// <summary>IMDb votes (from OMDb) when the texts were written; how widely seen the title is.</summary>
    [JsonPropertyName("imdbVotes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ImdbVotes { get; set; }

    /// <summary>TMDb votes when last looked up; how widely seen the title is (0 when TMDb doesn't know it).</summary>
    [JsonPropertyName("tmdbVotes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TmdbVotes { get; set; }

    /// <summary>
    /// "A hidden gem" and "Cancelled before it was found" need few viewers: drop the tag when
    /// TMDb has at least <paramref name="maxVotes"/> votes. Returns true when the tag was dropped.
    /// A dropped "Cancelled before it was found" gets the series' ending checked again, so it can
    /// still be tagged "Cancelled too soon" (with its translations).
    /// </summary>
    public bool ApplyHiddenGemLimit(int maxVotes)
    {
        if (maxVotes <= 0 || !NeedsFewVotes(Label) || TmdbVotes is not { } votes || votes < maxVotes)
        {
            return false;
        }

        if (CurrentLabel(Label) == LostGem)
        {
            EndTagChecked = false;
        }

        Label = null;
        foreach (var t in Translations?.Values ?? Enumerable.Empty<InsightsText>())
        {
            t.Label = null;
        }

        return true;
    }

    /// <summary>
    /// Removes everything that judges the title, keeping plot and trivia: poorly
    /// reviewed titles lose the awards too, titles with too little coverage keep them.
    /// </summary>
    public void ClearVerdict(bool keepAwards = false)
    {
        Label = Consensus = ConsensusShort = Mood = HeadsUp = null;
        if (!keepAwards)
        {
            Awards = null;
        }

        foreach (var t in Translations?.Values ?? Enumerable.Empty<InsightsText>())
        {
            t.Label = t.Consensus = t.ConsensusShort = t.Mood = t.HeadsUp = null;
            if (!keepAwards)
            {
                t.Awards = null;
            }
        }
    }

    /// <summary>Headline tag: one of <see cref="Labels"/>, or null.</summary>
    [JsonPropertyName("consensusLabel")]
    public string? Label { get; set; }

    /// <summary>
    /// Where the server's settings place awards: "line" (own line) or "trivia" (last trivia item).
    /// A hint for apps, set only in API answers when there are awards.
    /// </summary>
    [JsonPropertyName("awardsPlacement")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AwardsPlacement { get; set; }

    /// <summary>The headline's stable one-word ID (e.g. "Cult"), set only in API answers.</summary>
    [JsonPropertyName("headlineId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeadlineIdValue { get; set; }

    /// <summary>Reads the field's name before 1.4.0.3 ("label") from stored files; never written.</summary>
    [JsonPropertyName("label")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyLabel
    {
        get => null;
        set => Label ??= value;
    }

    /// <summary>In an API answer: the heading for <see cref="Mood"/> in the answer's language.</summary>
    [JsonPropertyName("moodLabel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MoodLabel { get; set; }

    /// <summary>In an API answer: the heading for <see cref="HeadsUp"/> in the answer's language.</summary>
    [JsonPropertyName("headsupLabel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeadsUpLabel { get; set; }

    /// <summary>In an API answer: the heading for <see cref="Awards"/> in the answer's language.</summary>
    [JsonPropertyName("awardsLabel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AwardsLabel { get; set; }

    /// <summary>In an API answer: the heading for <see cref="Trivia"/> in the answer's language.</summary>
    [JsonPropertyName("triviaLabel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TriviaLabel { get; set; }

    /// <summary>In an API answer: small interface words in the answer's language (default heading, "More", "AI summary", "Source").</summary>
    [JsonPropertyName("uiText")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InsightsUiText? Ui { get; set; }


    /// <summary>3-5 sentences on how critics received it.</summary>
    [JsonPropertyName("consensus")]
    public string? Consensus { get; set; }

    /// <summary>One sentence (about 20-25 words) version of the consensus.</summary>
    [JsonPropertyName("consensusShort")]
    public string? ConsensusShort { get; set; }

    /// <summary>The plot in one or two sentences, without spoilers.</summary>
    [JsonPropertyName("plotShort")]
    public string? PlotShort { get; set; }

    /// <summary>The plot in a paragraph, without spoilers.</summary>
    [JsonPropertyName("plotLong")]
    public string? PlotLong { get; set; }

    /// <summary>"omdb" when the English plots come from OMDb, "ai" when Claude wrote them.</summary>
    [JsonPropertyName("plotSource")]
    public string? PlotSource { get; set; }

    /// <summary>Jellyfin's overview before the plugin replaced it, to put back when that setting is turned off.</summary>
    [JsonPropertyName("originalOverview")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalOverview { get; set; }

    /// <summary>One line on the headspace it suits.</summary>
    [JsonPropertyName("mood")]
    public string? Mood { get; set; }

    /// <summary>One line when tone or weight could surprise, otherwise null.</summary>
    [JsonPropertyName("headsup")]
    public string? HeadsUp { get; set; }

    /// <summary>One line on won and nominated awards, or null.</summary>
    [JsonPropertyName("awards")]
    public string? Awards { get; set; }

    /// <summary>The Wikipedia article the trivia was drawn from (CC BY-SA), for attribution.</summary>
    [JsonPropertyName("triviaSource")]
    public string? TriviaSource { get; set; }

    /// <summary>A few trivia items (TriviaMaxItems, default 3), at most TriviaMaxWords words each.</summary>
    [JsonPropertyName("trivia")]
    public List<string> Trivia { get; set; } = new();

    /// <summary>The texts in other languages, keyed by language code ("sv", "de").</summary>
    [JsonPropertyName("translations")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, InsightsText>? Translations { get; set; }

    /// <summary>In an API answer: the language of the texts above.</summary>
    [JsonPropertyName("language")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; set; }

    /// <summary>
    /// In an API answer for a series (or its season or episode): TMDB's type, e.g. "Miniseries",
    /// "Scripted", "Reality", "Documentary", "News" or "Talk Show". Omitted when unknown. Never stored here.
    /// </summary>
    [JsonPropertyName("seriesType")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SeriesType { get; set; }

    /// <summary>In an API answer for a series: its renewal status, when there is one to show. Never stored here.</summary>
    [JsonPropertyName("renewal")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RenewalStatus? Renewal { get; set; }

    /// <summary>In an API answer: every language the texts exist in.</summary>
    [JsonPropertyName("languages")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Languages { get; set; }

    /// <summary>Language codes from a setting like "sv, de; fr", lower case, without English.</summary>
    public static List<string> ParseLanguages(string? setting) =>
        (setting ?? string.Empty)
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().ToLowerInvariant())
            .Where(l => l.Length >= 2 && l != "en" && !l.StartsWith("en-", StringComparison.Ordinal))
            .Distinct()
            .ToList();

    /// <summary>The stored language that best fits a wanted one ("sv-SE" finds "sv"); null for English.</summary>
    public string? BestLanguage(string? wanted)
    {
        if (string.IsNullOrWhiteSpace(wanted) || Translations is null || Translations.Count == 0)
        {
            return null;
        }

        var w = wanted.Trim().ToLowerInvariant().Replace('_', '-');
        if (Translations.ContainsKey(w))
        {
            return w;
        }

        var main = w.Split('-')[0];
        return Translations.Keys.FirstOrDefault(k => k == main)
            ?? Translations.Keys.FirstOrDefault(k => k.Split('-')[0] == main);
    }

    /// <summary>The title in <paramref name="wanted"/> ("sv-SE" finds "sv"), or null when there is none.</summary>
    public string? TitleIn(string? wanted) =>
        Pick(Titles, wanted) is { } t && !NotATranslation(t, Title) ? t : null;

    /// <summary>
    /// Whether two titles differ only in case, punctuation, spacing, accents or
    /// spelling of "number" and "and" ("Mother, Couch" and "Mother Couch", "Juror #2"
    /// and "Juror No. 2").
    /// </summary>
    public static bool SameTitle(string? a, string? b) =>
        a is not null && b is not null && TitleWords(a).SequenceEqual(TitleWords(b));

    /// <summary>
    /// Whether a localized title is really just the English one, or part of it
    /// ("The Road Warrior" for "Mad Max 2: The Road Warrior"), rather than a translation.
    /// </summary>
    public static bool NotATranslation(string? local, string? english)
    {
        if (local is null || english is null)
        {
            return false;
        }

        var words = TitleWords(local);
        var englishWords = TitleWords(english).ToHashSet();
        return words.Count > 0 && words.All(englishWords.Contains);
    }

    private static List<string> TitleWords(string title)
    {
        var plain = new string(title.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray())
            .ToLowerInvariant()
            .Replace("&", " and ", StringComparison.Ordinal)
            .Replace("#", " no ", StringComparison.Ordinal);
        return Regex.Split(plain, @"[^\p{L}\p{N}]+")
            .Where(w => w.Length > 0)
            .Select(w => w is "nr" or "number" or "num" ? "no" : w)
            .ToList();
    }

    /// <summary>The tagline in <paramref name="wanted"/>, or null when TMDb has none.</summary>
    public string? LocalTagline(string? wanted) => Pick(Taglines, wanted);

    private static string? Pick(Dictionary<string, string>? values, string? wanted) =>
        PickKey(values, wanted) is { } key ? values![key] : null;

    private static string? PickKey(Dictionary<string, string>? values, string? wanted)
    {
        if (string.IsNullOrWhiteSpace(wanted) || values is null || values.Count == 0)
        {
            return null;
        }

        var w = wanted.Trim().ToLowerInvariant().Replace('_', '-');
        if (values.ContainsKey(w))
        {
            return w;
        }

        var main = w.Split('-')[0];
        return values.Keys.FirstOrDefault(k => k.Split('-')[0] == main);
    }

    /// <summary>A copy with the texts in <paramref name="wanted"/> when there is a translation, else English.</summary>
    /// <param name="wanted">The language asked for.</param>
    /// <param name="originalTitleLanguages">
    /// When the work's original language is one of these, its original title becomes
    /// the main title and the library's title the "aka".
    /// </param>
    /// <param name="localizedTitleMain">The title in the asked language, when there is one, is the main title.</param>
    public Insights Localized(string? wanted, IReadOnlyCollection<string>? originalTitleLanguages = null, bool localizedTitleMain = false)
    {
        var copy = (Insights)MemberwiseClone();
        copy.Translations = null;
        copy.OriginalOverview = null;
        copy.Titles = null;
        copy.TitlesChecked = null;
        copy.Taglines = null;
        copy.TaglinesChecked = null;
        // Fixed headings in the texts' language; written once per language the server uses (UiTextStore).
        var labels = UiTexts.Get(BestLanguage(wanted) ?? "en");
        copy.MoodLabel = labels.Mood;
        copy.HeadsUpLabel = labels.HeadsUp;
        copy.AwardsLabel = labels.Awards;
        copy.TriviaLabel = labels.Trivia;
        copy.Ui = new InsightsUiText { QuickTake = string.IsNullOrWhiteSpace(labels.Consensus) ? labels.QuickTake : labels.Consensus, More = labels.More, AiSummary = labels.AiSummary, Source = labels.Source };
        copy.OriginalLanguages = null;
        copy.OriginalTitle = null;
        copy.AkaTitle = TitleIn(wanted);
        if (localizedTitleMain && copy.AkaTitle is { } local)
        {
            copy.AkaTitle = Title;
            copy.Title = local;
            return FinishLocalized(copy, wanted);
        }

        var original = OriginalTitle ?? OriginalLanguages?.Select(o => Pick(Titles, o)).FirstOrDefault(t => t is not null);
        if (original is { Length: > 0 }
            && !SameTitle(original, Title)
            && originalTitleLanguages is { Count: > 0 }
            && OriginalLanguages is { Count: > 0 }
            && OriginalLanguages.Any(o => originalTitleLanguages.Any(l => l.Split('-')[0] == o)))
        {
            copy.AkaTitle = Title;
            copy.Title = original;
        }

        return FinishLocalized(copy, wanted);
    }

    private Insights FinishLocalized(Insights copy, string? wanted)
    {
        // Only a real localized tagline; otherwise the English one stays.
        copy.TaglineLanguage = Tagline is null ? null : "en";
        if (LocalTagline(wanted) is { } localTagline)
        {
            copy.Tagline = localTagline;
            copy.TaglineLanguage = PickKey(Taglines, wanted);
        }

        copy.Languages = new[] { "en" }.Concat(Translations?.Keys ?? Enumerable.Empty<string>()).ToList();
        var lang = BestLanguage(wanted);
        copy.Language = lang ?? "en";
        if (lang is not null && Translations![lang] is { } t)
        {
            copy.Label = Label is null ? null : t.Label ?? Label;
            copy.Consensus = t.Consensus ?? Consensus;
            copy.PlotShort = t.PlotShort ?? PlotShort;
            copy.PlotLong = t.PlotLong ?? PlotLong;
            copy.ConsensusShort = t.ConsensusShort ?? ConsensusShort;
            copy.Mood = Capitalize(t.Mood) ?? Mood;
            copy.HeadsUp = t.HeadsUp ?? HeadsUp;
            copy.Awards = t.Awards ?? Awards;
            copy.Trivia = t.Trivia.Count == Trivia.Count ? t.Trivia : Trivia;
        }

        return copy;
    }
}

/// <summary>The texts of <see cref="Insights"/> in one other language.</summary>
public class InsightsText
{
    [JsonPropertyName("label")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; set; }

    [JsonPropertyName("consensus")]
    public string? Consensus { get; set; }

    [JsonPropertyName("consensusShort")]
    public string? ConsensusShort { get; set; }

    [JsonPropertyName("plotShort")]
    public string? PlotShort { get; set; }

    [JsonPropertyName("plotLong")]
    public string? PlotLong { get; set; }

    [JsonPropertyName("mood")]
    public string? Mood { get; set; }

    [JsonPropertyName("headsup")]
    public string? HeadsUp { get; set; }

    [JsonPropertyName("awards")]
    public string? Awards { get; set; }

    [JsonPropertyName("trivia")]
    public List<string> Trivia { get; set; } = new();

    public void SetPart(string part, string value)
    {
        switch (part)
        {
            case "consensus": Consensus = value; break;
            case "consensus_short": ConsensusShort = value; break;
            case "mood": Mood = value; break;
            case "headsup": HeadsUp = value; break;
            case "awards": Awards = value; break;
        }
    }
}

/// <summary>Small interface words for apps that show the texts, in the answer's language.</summary>
public class InsightsUiText
{
    /// <summary>The consensus heading from the settings ("Consensus" by default, translated).</summary>
    [JsonPropertyName("quickTake")]
    public string QuickTake { get; set; } = string.Empty;

    /// <summary>
    /// How a consensus headline uses the heading: "replace" (the headline is the heading) or
    /// "prefix" ("Consensus – A cult classic").
    /// </summary>
    [JsonPropertyName("headlineFormat")]
    public string HeadlineFormat { get; set; } = "replace";

    /// <summary>Link that shows the long consensus ("More").</summary>
    [JsonPropertyName("more")]
    public string More { get; set; } = string.Empty;

    /// <summary>Note under AI-written texts ("AI summary").</summary>
    [JsonPropertyName("aiSummary")]
    public string AiSummary { get; set; } = string.Empty;

    /// <summary>Word before a source name ("Source").</summary>
    [JsonPropertyName("source")]
    public string Source { get; set; } = string.Empty;
}
