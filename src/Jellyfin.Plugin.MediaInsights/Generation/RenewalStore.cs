using System.Text.Json;
using System.Text.Json.Serialization;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>When the revival watch last looked at TMDB changes and the news.</summary>
public class RenewalState
{
    [JsonPropertyName("lastChanges")]
    public DateTime? LastChanges { get; set; }

    [JsonPropertyName("lastRevivalSearch")]
    public DateTime? LastRevivalSearch { get; set; }

    [JsonPropertyName("lastRun")]
    public DateTime? LastRun { get; set; }

    /// <summary>
    /// Jellyfin's own series status before the plugin wrote one (series id → "Continuing",
    /// "Ended", "Unreleased" or "" for none), so it can be put back.
    /// </summary>
    [JsonPropertyName("originalSeriesStatus")]
    public Dictionary<string, string> OriginalSeriesStatus { get; set; } = new();
}

/// <summary>
/// Renewal statuses, one JSON file per series in the plugin's data folder. Kept out of the
/// .nfo files: the status changes often and isn't metadata about the work itself.
/// </summary>
public class RenewalStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _dir;
    private readonly ILogger<RenewalStore> _logger;

    public RenewalStore(IApplicationPaths paths, ILogger<RenewalStore> logger)
        : this(Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "renewal"), logger)
    {
    }

    internal RenewalStore(string dir, ILogger<RenewalStore> logger)
    {
        _dir = dir;
        _logger = logger;
    }

    private string PathFor(Guid itemId) => Path.Combine(_dir, itemId.ToString("N") + ".json");

    private string StatePath => Path.Combine(_dir, "state.json");

    private string EndsPath => Path.Combine(_dir, "series-end.json");

    private string SearchesPath => Path.Combine(_dir, "searches.jsonl");

    private const int KeepSearches = 3000;

    private static readonly JsonSerializerOptions LineOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Adds one web check to searches.jsonl, keeping the newest few thousand.</summary>
    public void AppendSearch(SearchTraceEntry entry)
    {
        lock (SearchesLock)
        {
            Directory.CreateDirectory(_dir);
            File.AppendAllText(SearchesPath, JsonSerializer.Serialize(entry, LineOptions) + "\n");
            var lines = File.ReadAllLines(SearchesPath);
            if (lines.Length > KeepSearches + 500)
            {
                File.WriteAllLines(SearchesPath, lines[^KeepSearches..]);
            }
        }
    }

    private static readonly object SearchesLock = new();

    public RenewalStatus? Read(Guid itemId) => ReadFile<RenewalStatus>(PathFor(itemId));

    public void Write(Guid itemId, RenewalStatus status)
    {
        status.Line = null; // computed when served
        WriteFile(PathFor(itemId), status);
    }

    public void Delete(Guid itemId)
    {
        var p = PathFor(itemId);
        if (File.Exists(p))
        {
            File.Delete(p);
        }
    }

    public RenewalState ReadState() => ReadFile<RenewalState>(StatePath) ?? new RenewalState();

    public void WriteState(RenewalState state) => WriteFile(StatePath, state);

    /// <summary>How TMDB says series ended, by series id ("N" format); see <see cref="SeriesEnd"/>.</summary>
    public Dictionary<string, SeriesEnd> ReadEnds() => ReadFile<Dictionary<string, SeriesEnd>>(EndsPath) ?? new();

    public void WriteEnds(Dictionary<string, SeriesEnd> ends) => WriteFile(EndsPath, ends);

    /// <summary>The TMDB end note for one series, or null.</summary>
    public SeriesEnd? ReadEnd(Guid seriesId) => ReadEnds().GetValueOrDefault(seriesId.ToString("N"));

    private T? ReadFile<T>(string path)
        where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            _logger.LogWarning(e, "Unreadable renewal file {Path}", path);
            return null;
        }
    }

    private void WriteFile<T>(string path, T value)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, JsonOptions));
        File.Move(path + ".tmp", path, true);
    }
}
