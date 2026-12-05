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

    [JsonPropertyName("withTrivia")]
    public int WithTrivia { get; set; }

    [JsonPropertyName("withPlot")]
    public int WithPlot { get; set; }

    public void Add(Insights? data)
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
            if (data.Version < Insights.FormatVersion)
            {
                OlderFormat++;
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

    [JsonPropertyName("lastGenerated")]
    public DateTime? LastGenerated { get; set; }

    public void Add(bool isSeries, Insights? data)
    {
        (isSeries ? Series : Films).Add(data);
        if (data is null)
        {
            return;
        }

        if (data.Skip is null && data.Label is { Length: > 0 } label)
        {
            Tags[label] = Tags.TryGetValue(label, out var n) ? n + 1 : 1;
        }

        if (data.Generated > DateTime.MinValue && (LastGenerated is null || data.Generated > LastGenerated))
        {
            LastGenerated = data.Generated;
        }
    }
}
