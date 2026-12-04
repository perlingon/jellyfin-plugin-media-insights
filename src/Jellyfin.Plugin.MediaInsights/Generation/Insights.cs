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
}
