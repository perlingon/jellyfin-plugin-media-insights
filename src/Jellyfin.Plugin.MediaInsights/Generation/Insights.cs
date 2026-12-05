using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>The texts for one film or series, as served by the API.</summary>
public class Insights
{
    public const int FormatVersion = 2;

    /// <summary>The tags Claude may set; apps can show them as a headline.</summary>
    public static readonly string[] Labels = { "A modern classic", "Aged like fine wine", "A cult classic", "A mind-bender", "A hidden gem", "Cancelled too soon" };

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

    [JsonPropertyName("generated")]
    public DateTime Generated { get; set; }

    [JsonPropertyName("model")]
    public string? Model { get; set; }

    /// <summary>
    /// Set when no texts were written: "negative" (critics disliked it, the
    /// brief says to stay quiet) or "unknown" (too little known; retried later).
    /// </summary>
    [JsonPropertyName("skip")]
    public string? Skip { get; set; }

    /// <summary>Headline tag: one of <see cref="Labels"/>, or null.</summary>
    [JsonPropertyName("label")]
    public string? Label { get; set; }

    /// <summary>3-5 sentences on how critics received it.</summary>
    [JsonPropertyName("consensus")]
    public string? Consensus { get; set; }

    /// <summary>One sentence (about 20-25 words) version of the consensus.</summary>
    [JsonPropertyName("consensusShort")]
    public string? ConsensusShort { get; set; }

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

    /// <summary>0-3 trivia items, at most 40 words each.</summary>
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

    /// <summary>A copy with the texts in <paramref name="wanted"/> when there is a translation, else English.</summary>
    public Insights Localized(string? wanted)
    {
        var copy = (Insights)MemberwiseClone();
        copy.Translations = null;
        copy.Languages = new[] { "en" }.Concat(Translations?.Keys ?? Enumerable.Empty<string>()).ToList();
        var lang = BestLanguage(wanted);
        copy.Language = lang ?? "en";
        if (lang is not null && Translations![lang] is { } t)
        {
            copy.Label = Label is null ? null : t.Label ?? Label;
            copy.Consensus = t.Consensus ?? Consensus;
            copy.ConsensusShort = t.ConsensusShort ?? ConsensusShort;
            copy.Mood = Capitalize(t.Mood) ?? Mood;
            copy.HeadsUp = t.HeadsUp;
            copy.Awards = t.Awards;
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

    [JsonPropertyName("mood")]
    public string? Mood { get; set; }

    [JsonPropertyName("headsup")]
    public string? HeadsUp { get; set; }

    [JsonPropertyName("awards")]
    public string? Awards { get; set; }

    [JsonPropertyName("trivia")]
    public List<string> Trivia { get; set; } = new();
}
