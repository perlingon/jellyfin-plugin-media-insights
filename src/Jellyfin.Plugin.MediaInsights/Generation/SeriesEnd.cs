using System.Globalization;
using System.Text.Json.Serialization;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// How TMDB says a series ended (Canceled or Ended), noted by the renewal check's TMDB pass for
/// every series in the library, however long ago it ended. The writer reads it to decide the
/// "Cancelled too soon" tag.
/// </summary>
public class SeriesEnd
{
    /// <summary>TMDB status: "Canceled" or "Ended".</summary>
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    /// <summary>TMDB type, e.g. "Miniseries" or "Scripted".</summary>
    [JsonPropertyName("type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Type { get; set; }

    /// <summary>Regular seasons TMDB lists.</summary>
    [JsonPropertyName("seasons")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Seasons { get; set; }

    [JsonPropertyName("lastAired")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LastAired { get; set; }

    [JsonPropertyName("checked")]
    public DateTime Checked { get; set; }

    public bool Cancelled => Status == "Canceled";

    public bool Miniseries => Type == "Miniseries";

    /// <summary>The note to record for a TMDB answer; null when TMDB doesn't say it ended.</summary>
    public static SeriesEnd? From(TmdbShow tmdb, DateTime now) =>
        tmdb.Status is "Canceled" or "Ended"
            ? new SeriesEnd
            {
                Status = tmdb.Status,
                Type = string.IsNullOrWhiteSpace(tmdb.Type) ? null : tmdb.Type,
                Seasons = tmdb.Seasons.Count > 0 ? tmdb.Seasons.Count : null,
                LastAired = tmdb.LastAirDate,
                Checked = now,
            }
            : null;

    /// <summary>Whether a written series with no tag gets one check of the "Cancelled too soon" tag.</summary>
    public bool WorthTagCheck => !Miniseries;

    /// <summary>What the writer is told about how the series ended.</summary>
    public string Describe()
    {
        var seasons = Seasons is { } n ? $" after {n} season{(n == 1 ? string.Empty : "s")}" : string.Empty;
        var last = LastAired is { } d ? $"; last episode {d.ToString("yyyy-MM", CultureInfo.InvariantCulture)}" : string.Empty;
        if (Miniseries)
        {
            return $"A miniseries that has ended (TMDB status \"{Status}\"{last}).";
        }

        return Cancelled
            ? $"Cancelled{seasons} (TMDB status \"Canceled\"{last})."
            : $"Ended{seasons} (TMDB status \"Ended\"{last}). TMDB doesn't say whether it was cancelled or ended as its makers planned.";
    }

    /// <summary>
    /// The series_status line for the writer: the TMDB note when there is one, else what the
    /// library's own series status says.
    /// </summary>
    public static string Describe(SeriesEnd? end, Series series) =>
        end?.Describe() ?? series.Status switch
        {
            SeriesStatus.Continuing => "Still running (the library's series status is Continuing).",
            SeriesStatus.Ended => "Ended (the library's series status). Whether it was cancelled is not known.",
            _ => "Not known.",
        };
}
