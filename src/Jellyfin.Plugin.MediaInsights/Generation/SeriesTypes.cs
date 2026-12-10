using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>One series' TMDB type, as last looked up.</summary>
public class SeriesTypeNote
{
    /// <summary>TMDB tv "type", e.g. "Miniseries" or "Scripted"; null when TMDB gave none.</summary>
    [JsonPropertyName("type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Type { get; set; }

    [JsonPropertyName("checked")]
    public DateTime Checked { get; set; }
}

/// <summary>
/// TMDB's type of every series ("Miniseries", "Scripted", "Reality", ...), so apps can tell a
/// miniseries from a show that has (so far) one season. Kept in renewal/series-type.json. The
/// renewal check's TMDB pass refreshes it for free; a series it never reached (the check is off,
/// or hasn't run since the series was added) is looked up once when its insights are asked for.
/// </summary>
public class SeriesTypes
{
    /// <summary>How long an on-demand answer is trusted before it is looked up again.</summary>
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(60);

    /// <summary>How long an item request may wait for TMDB.</summary>
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(4);

    /// <summary>After a failed lookup, how long before the same series is tried again.</summary>
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly Sources _sources;
    private readonly ILogger<SeriesTypes> _logger;
    private readonly object _fileLock = new();
    private readonly ConcurrentDictionary<string, DateTime> _failed = new();
    private ConcurrentDictionary<string, SeriesTypeNote>? _notes;

    public SeriesTypes(IApplicationPaths paths, Sources sources, ILogger<SeriesTypes> logger)
        : this(Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "renewal", "series-type.json"), sources, logger)
    {
    }

    internal SeriesTypes(string path, Sources sources, ILogger<SeriesTypes> logger)
    {
        _path = path;
        _sources = sources;
        _logger = logger;
    }

    private ConcurrentDictionary<string, SeriesTypeNote> Notes
    {
        get
        {
            if (_notes is { } n)
            {
                return n;
            }

            lock (_fileLock)
            {
                _notes ??= new ConcurrentDictionary<string, SeriesTypeNote>(Load());
                return _notes;
            }
        }
    }

    private Dictionary<string, SeriesTypeNote> Load()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<Dictionary<string, SeriesTypeNote>>(File.ReadAllText(_path)) ?? new()
                : new();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            _logger.LogWarning(e, "Unreadable series type file {Path}", _path);
            return new();
        }
    }

    /// <summary>Notes what TMDB said; call <see cref="Save"/> when a run is done.</summary>
    public void Record(Guid seriesId, string? tmdbType, DateTime now) =>
        Notes[seriesId.ToString("N")] = new SeriesTypeNote { Type = Clean(tmdbType), Checked = now };

    /// <summary>Drops series no longer in the library.</summary>
    public void KeepOnly(IEnumerable<Guid> seriesIds)
    {
        var keep = seriesIds.Select(id => id.ToString("N")).ToHashSet();
        foreach (var key in Notes.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            Notes.TryRemove(key, out _);
        }
    }

    public void Save()
    {
        lock (_fileLock)
        {
            var dir = Path.GetDirectoryName(_path)!;
            Directory.CreateDirectory(dir);
            var snapshot = Notes.OrderBy(n => n.Key).ToDictionary(n => n.Key, n => n.Value);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(snapshot, JsonOptions));
            File.Move(_path + ".tmp", _path, true);
        }
    }

    /// <summary>The stored type, without looking anything up; null when unknown.</summary>
    public string? Known(Guid seriesId) => Notes.GetValueOrDefault(seriesId.ToString("N"))?.Type;

    /// <summary>
    /// The series' TMDB type: the stored one, else (or when it's old) one quick TMDB lookup.
    /// Null when there is no TMDb key or TMDB id, TMDB gives no type, or the lookup failed.
    /// </summary>
    public async Task<string?> GetAsync(Series series, string? tmdbApiKey, CancellationToken ct)
    {
        var key = series.Id.ToString("N");
        var now = DateTime.UtcNow;
        var note = Notes.GetValueOrDefault(key);
        if (note is not null && note.Checked + KeepFor > now)
        {
            return note.Type;
        }

        if (string.IsNullOrWhiteSpace(tmdbApiKey)
            || series.GetProviderId(MetadataProvider.Tmdb) is not { Length: > 0 } tmdbId
            || (_failed.TryGetValue(key, out var failedAt) && failedAt + RetryAfterFailure > now))
        {
            return note?.Type;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(LookupTimeout);
        try
        {
            var tmdb = await _sources.TmdbShowAsync(tmdbId, tmdbApiKey, timeout.Token).ConfigureAwait(false);
            if (tmdb is null)
            {
                _failed[key] = now;
                return note?.Type;
            }

            Record(series.Id, tmdb.Type, now);
            _failed.TryRemove(key, out _);
            Save();
            return Clean(tmdb.Type);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException && !ct.IsCancellationRequested)
        {
            _logger.LogDebug(e, "TMDB type lookup failed for series {Id}", key);
            _failed[key] = now;
            return note?.Type;
        }
    }

    private static string? Clean(string? type) => string.IsNullOrWhiteSpace(type) ? null : type.Trim();
}
