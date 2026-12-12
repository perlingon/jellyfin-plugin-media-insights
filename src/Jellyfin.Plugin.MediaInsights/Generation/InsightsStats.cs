using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>Counts for one kind of title (films or series).</summary>
public class KindStats
{
    [JsonPropertyName("inLibrary")]
    public int InLibrary { get; set; }

    /// <summary>Titles with texts written.</summary>
    [JsonPropertyName("done")]
    public int Done { get; set; }

    /// <summary>Critics disliked it, so the brief says to stay quiet.</summary>
    [JsonPropertyName("skippedNegative")]
    public int SkippedNegative { get; set; }

    /// <summary>Too little known; retried later.</summary>
    [JsonPropertyName("skippedUnknown")]
    public int SkippedUnknown { get; set; }

    [JsonPropertyName("waiting")]
    public int Waiting { get; set; }

    /// <summary>Written by an older version (e.g. without the short consensus).</summary>
    [JsonPropertyName("olderFormat")]
    public int OlderFormat { get; set; }

    /// <summary>
    /// Written in the current format but with parts from an older rule, waiting for a part-only
    /// rewrite, by part (e.g. "mood"). Titles counted in <see cref="OlderFormat"/> are left out:
    /// their full rewrite brings every part up to date.
    /// </summary>
    [JsonPropertyName("outdatedParts")]
    public Dictionary<string, int> OutdatedParts { get; set; } = new();

    [JsonPropertyName("withTrivia")]
    public int WithTrivia { get; set; }

    [JsonPropertyName("withPlot")]
    public int WithPlot { get; set; }

    public void Add(Insights? data, bool isSeries = false)
    {
        InLibrary++;
        if (data is null)
        {
            Waiting++;
        }
        else if (data.Skip == "negative")
        {
            SkippedNegative++;
        }
        else if (data.Skip is not null)
        {
            SkippedUnknown++;
        }
        else
        {
            Done++;
            if (data.Version < Insights.CurrentVersion(isSeries))
            {
                OlderFormat++;
            }
            else
            {
                foreach (var part in data.OutdatedParts())
                {
                    OutdatedParts[part] = OutdatedParts.GetValueOrDefault(part) + 1;
                }
            }

            if (data.Trivia.Count > 0)
            {
                WithTrivia++;
            }

            if (data.PlotShort is not null)
            {
                WithPlot++;
            }
        }
    }
}

/// <summary>What the plugin has done so far, for the settings page.</summary>
public class InsightsStats
{
    [JsonPropertyName("films")]
    public KindStats Films { get; set; } = new();

    [JsonPropertyName("series")]
    public KindStats Series { get; set; } = new();

    /// <summary>How many titles carry each headline tag.</summary>
    [JsonPropertyName("tags")]
    public Dictionary<string, int> Tags { get; set; } = Insights.Labels.ToDictionary(l => l, _ => 0);

    /// <summary>Per language from the Languages setting: how many written titles have it.</summary>
    [JsonPropertyName("languages")]
    public Dictionary<string, LanguageStats> Languages { get; set; } = new();

    [JsonPropertyName("lastGenerated")]
    public DateTime? LastGenerated { get; set; }

    /// <summary>Languages this server uses (where, and whether the fixed wording exists).</summary>
    [JsonPropertyName("serverLanguages")]
    public Dictionary<string, ServerLanguageStats> ServerLanguages { get; set; } = new();

    /// <summary>Library connections, when turned on and built.</summary>
    [JsonPropertyName("connections")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConnectionsStats? Connections { get; set; }

    /// <summary>Renewal statuses of series.</summary>
    [JsonPropertyName("renewal")]
    public RenewalStats Renewal { get; set; } = new();

    public void Add(bool isSeries, Insights? data)
    {
        (isSeries ? Series : Films).Add(data, isSeries);
        if (data is null)
        {
            return;
        }

        if (data.Skip is null && data.Label is { Length: > 0 } label)
        {
            Tags[label] = Tags.TryGetValue(label, out var n) ? n + 1 : 1;
        }

        if (data.Skip is null)
        {
            foreach (var (lang, l) in Languages)
            {
                var t = data.Translations?.GetValueOrDefault(lang);
                if (t?.Consensus is { Length: > 0 })
                {
                    l.Texts++;
                }

                if (t?.PlotShort is { Length: > 0 })
                {
                    l.Plot++;
                }

                if (data.Titles?.ContainsKey(lang) == true)
                {
                    l.Title++;
                }

                if (data.Taglines?.ContainsKey(lang) == true)
                {
                    l.Tagline++;
                }
            }
        }

        if (data.Generated > DateTime.MinValue && (LastGenerated is null || data.Generated > LastGenerated))
        {
            LastGenerated = data.Generated;
        }
    }
}

/// <summary>How many written titles have a language: translated texts and plot, and a localized title and tagline.</summary>
public class LanguageStats
{
    [JsonPropertyName("texts")]
    public int Texts { get; set; }

    [JsonPropertyName("plot")]
    public int Plot { get; set; }

    [JsonPropertyName("title")]
    public int Title { get; set; }

    [JsonPropertyName("tagline")]
    public int Tagline { get; set; }
}

/// <summary>How many series have each renewal status.</summary>
public class RenewalStats
{
    [JsonPropertyName("renewed")]
    public int Renewed { get; set; }

    [JsonPropertyName("finalSeason")]
    public int FinalSeason { get; set; }

    [JsonPropertyName("cancelled")]
    public int Cancelled { get; set; }

    [JsonPropertyName("revival")]
    public int Revival { get; set; }

    /// <summary>Not yet confirmed and shown (finale within the hide period).</summary>
    [JsonPropertyName("notConfirmed")]
    public int NotConfirmed { get; set; }

    /// <summary>Not yet confirmed but hidden (airing now, or the finale is longer ago).</summary>
    [JsonPropertyName("notConfirmedHidden")]
    public int NotConfirmedHidden { get; set; }

    /// <summary>Premiere dates that are estimates.</summary>
    [JsonPropertyName("estimated")]
    public int Estimated { get; set; }

    [JsonPropertyName("lastRun")]
    public DateTime? LastRun { get; set; }

    public void Add(RenewalStatus status, int hideMonths)
    {
        switch (status.State)
        {
            case RenewalStatus.Renewed: Renewed++; break;
            case RenewalStatus.FinalSeason: FinalSeason++; break;
            case RenewalStatus.Cancelled: Cancelled++; break;
            case RenewalStatus.Revival: Revival++; break;
            default:
                if (status.IsVisible(DateTime.UtcNow, hideMonths))
                {
                    NotConfirmed++;
                }
                else
                {
                    NotConfirmedHidden++;
                }

                break;
        }

        if (status.PremiereLevel == "estimated")
        {
            Estimated++;
        }
    }
}

/// <summary>One language in use on the server.</summary>
public class ServerLanguageStats
{
    /// <summary>Where it is used: server display or metadata language, a library, users' audio or subtitles.</summary>
    [JsonPropertyName("usedBy")]
    public List<string> UsedBy { get; set; } = new();

    /// <summary>Whether the fixed wording (headings, renewal line) exists; otherwise English is shown.</summary>
    [JsonPropertyName("wording")]
    public bool Wording { get; set; }

    /// <summary>In the Languages setting (texts are translated into it).</summary>
    [JsonPropertyName("translated")]
    public bool Translated { get; set; }
}

/// <summary>GET /MediaInsights/ServerLanguages: languages in use and the estimated cost of their wording.</summary>
public class ServerLanguagesAnswer
{
    [JsonPropertyName("languages")]
    public Dictionary<string, ServerLanguageStats> Languages { get; set; } = new();

    /// <summary>Which service writes missing wording: claude, deepl or none (no key).</summary>
    [JsonPropertyName("engine")]
    public string Engine { get; set; } = "none";

    /// <summary>The model the wording is written with (the main Model setting).</summary>
    [JsonPropertyName("model")]
    public string? Model { get; set; }

    [JsonPropertyName("currency")]
    public string Currency { get; set; } = "USD";

    /// <summary>Estimated cost of writing one language's wording; null when the model's price is unknown.</summary>
    [JsonPropertyName("perLanguage")]
    public decimal? PerLanguage { get; set; }

    /// <summary>Languages in use that have no wording yet.</summary>
    [JsonPropertyName("missing")]
    public int Missing { get; set; }

    /// <summary>Estimated cost of writing all missing languages.</summary>
    [JsonPropertyName("missingTotal")]
    public decimal? MissingTotal { get; set; }
}

/// <summary>What the library connections were built from, for the Overview tab.</summary>
public class ConnectionsStats
{
    [JsonPropertyName("built")]
    public DateTime Built { get; set; }

    [JsonPropertyName("films")]
    public int Films { get; set; }

    [JsonPropertyName("shows")]
    public int Shows { get; set; }

    /// <summary>People with at least one acting credit.</summary>
    [JsonPropertyName("actors")]
    public int Actors { get; set; }

    /// <summary>Actors in more than one title (the ones who can be recurring co-stars).</summary>
    [JsonPropertyName("recurringActors")]
    public int RecurringActors { get; set; }

    /// <summary>Collections without collections in them that count as themes under the current setting.</summary>
    [JsonPropertyName("themeCollections")]
    public int ThemeCollections { get; set; }

    [JsonPropertyName("collections")]
    public int Collections { get; set; }

    /// <summary>Actors with at least one recurring theme.</summary>
    [JsonPropertyName("actorsWithThemes")]
    public int ActorsWithThemes { get; set; }
}
