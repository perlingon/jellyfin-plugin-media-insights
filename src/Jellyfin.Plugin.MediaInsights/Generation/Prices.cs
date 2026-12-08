using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MediaInsights.Configuration;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>Prices of one model, in US dollars per million tokens. Missing cache prices follow the usual multipliers.</summary>
public class ModelPrice
{
    public string? Name { get; set; }

    public decimal? Input { get; set; }

    public decimal? Output { get; set; }

    /// <summary>5-minute cache writes.</summary>
    public decimal? CacheWrite { get; set; }

    /// <summary>1-hour cache writes.</summary>
    public decimal? CacheWrite1h { get; set; }

    public decimal? CacheRead { get; set; }

    /// <summary>Inside <see cref="LongPrompt"/>: the prompt size (all input tokens) above which those prices apply.</summary>
    public long? Over { get; set; }

    public ModelPrice? LongPrompt { get; set; }

    /// <summary>A copy with the fields <paramref name="other"/> sets laid over these.</summary>
    public ModelPrice With(ModelPrice other) => new()
    {
        Name = other.Name ?? Name,
        Input = other.Input ?? Input,
        Output = other.Output ?? Output,
        CacheWrite = other.CacheWrite ?? CacheWrite,
        CacheWrite1h = other.CacheWrite1h ?? CacheWrite1h,
        CacheRead = other.CacheRead ?? CacheRead,
        Over = other.Over ?? Over,
        LongPrompt = other.LongPrompt is null ? LongPrompt : (LongPrompt ?? new ModelPrice()).With(other.LongPrompt),
    };
}

/// <summary>
/// The prices.json format. Old plugin versions read new files too, so fields are only
/// ever added; anything unknown is ignored.
/// </summary>
public class PriceFile
{
    public int? FormatVersion { get; set; }

    public string? Updated { get; set; }

    public string? Currency { get; set; }

    public string? Source { get; set; }

    /// <summary>Share taken off token prices for Message Batches (0.5 = half price).</summary>
    public decimal? BatchDiscount { get; set; }

    /// <summary>Web search fee per 1,000 searches.</summary>
    public decimal? WebSearchPer1000 { get; set; }

    /// <summary>Other names for a model id, e.g. a short alias.</summary>
    public Dictionary<string, string>? Aliases { get; set; }

    public Dictionary<string, ModelPrice>? Models { get; set; }

    /// <summary>Time the plugin fetched it (only in the local copy).</summary>
    public DateTime? Fetched { get; set; }

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    public static PriceFile? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PriceFile>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>These prices with <paramref name="over"/> laid on top, model by model and field by field.</summary>
    public PriceFile With(PriceFile? over)
    {
        if (over is null)
        {
            return this;
        }

        var models = new Dictionary<string, ModelPrice>(Models ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (var (id, p) in over.Models ?? new())
        {
            models[id] = models.TryGetValue(id, out var old) ? old.With(p) : p;
        }

        var aliases = new Dictionary<string, string>(Aliases ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (var (a, id) in over.Aliases ?? new())
        {
            aliases[a] = id;
        }

        return new PriceFile
        {
            FormatVersion = over.FormatVersion ?? FormatVersion,
            Updated = over.Updated ?? Updated,
            Currency = over.Currency ?? Currency,
            Source = over.Source ?? Source,
            BatchDiscount = over.BatchDiscount ?? BatchDiscount,
            WebSearchPer1000 = over.WebSearchPer1000 ?? WebSearchPer1000,
            Aliases = aliases,
            Models = models,
            Fetched = over.Fetched ?? Fetched,
        };
    }

    private static readonly Regex DateSuffix = new(@"-\d{8}$", RegexOptions.Compiled);

    /// <summary>
    /// The prices of a model id as the API reports it: exact, without a date suffix,
    /// or through an alias. Unknown models give null: no guessing.
    /// </summary>
    public ModelPrice? Find(string? model)
    {
        if (string.IsNullOrWhiteSpace(model) || Models is null)
        {
            return null;
        }

        var models = new Dictionary<string, ModelPrice>(Models, StringComparer.OrdinalIgnoreCase);
        var aliases = new Dictionary<string, string>(Aliases ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (var id in new[] { model.Trim(), DateSuffix.Replace(model.Trim(), string.Empty) })
        {
            if (models.TryGetValue(id, out var p) && p.Input is not null && p.Output is not null)
            {
                return p;
            }

            if (aliases.TryGetValue(id, out var to) && models.TryGetValue(to, out p) && p.Input is not null && p.Output is not null)
            {
                return p;
            }
        }

        return null;
    }

    /// <summary>The fee for web searches, which doesn't depend on the model.</summary>
    public decimal SearchCost(long searches) => searches * (WebSearchPer1000 ?? 10m) / 1000m;

    /// <summary>The token cost of one response, or null when the model's price is unknown.</summary>
    public decimal? TokenCost(UsageEntry e)
    {
        if (Find(e.Model) is not { } p)
        {
            return null;
        }

        if (p.LongPrompt is { Over: { } over } lp && e.Input + e.CacheWrite + e.CacheWrite1h + e.CacheRead > over)
        {
            p = p.With(lp);
        }

        var input = p.Input!.Value;
        var cost = (e.Input * input)
            + (e.Output * p.Output!.Value)
            + (e.CacheWrite * (p.CacheWrite ?? input * 1.25m))
            + (e.CacheWrite1h * (p.CacheWrite1h ?? input * 2m))
            + (e.CacheRead * (p.CacheRead ?? input * 0.1m));
        cost /= 1_000_000m;
        if (e.Batch)
        {
            cost *= 1 - (BatchDiscount ?? 0.5m);
        }

        return cost;
    }
}

/// <summary>
/// Claude prices: built into the plugin, refreshed about once a day from prices.json in
/// the plugin's repository, with the settings' overrides on top.
/// </summary>
public class PriceTable
{
    public const string RemoteUrl = "https://raw.githubusercontent.com/perlingon/jellyfin-plugin-media-insights/main/prices.json";

    private static readonly TimeSpan RefreshEvery = TimeSpan.FromHours(23);

    private static readonly Lazy<PriceFile> BuiltIn = new(() =>
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream(typeof(Plugin).Namespace + ".Resources.prices.json")
            ?? throw new InvalidOperationException("prices.json is missing from the plugin");
        using var r = new StreamReader(s);
        return PriceFile.Parse(r.ReadToEnd()) ?? new PriceFile();
    });

    private readonly IHttpClientFactory? _http;
    private readonly ILogger<PriceTable>? _logger;
    private readonly string? _cachePath;
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private PriceFile? _remote;
    private DateTime _lastTry;

    public PriceTable(IApplicationPaths paths, IHttpClientFactory http, ILogger<PriceTable> logger)
    {
        _http = http;
        _logger = logger;
        _cachePath = Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "prices-cache.json");
    }

    /// <summary>Prices without the network or the disk (built-in, or what a test gives).</summary>
    internal PriceTable(PriceFile? remote = null)
    {
        _remote = remote;
        _lastTry = DateTime.MaxValue;
    }

    /// <summary>Prices built into this plugin version.</summary>
    public static PriceFile Defaults => BuiltIn.Value;

    /// <summary>Where the current prices came from: "built-in" or "online".</summary>
    public string Origin => Remote is not null ? "online" : "built-in";

    private PriceFile? Remote
    {
        get
        {
            if (_remote is null && _cachePath is not null && File.Exists(_cachePath))
            {
                _remote = PriceFile.Parse(File.ReadAllText(_cachePath));
            }

            return _remote;
        }
    }

    /// <summary>The prices in use now.</summary>
    public PriceFile Current(PluginConfiguration? cfg = null)
    {
        cfg ??= Plugin.Instance?.Configuration;
        return Defaults.With(Remote).With(PriceFile.Parse(cfg?.PriceOverrides));
    }

    /// <summary>Fetch prices.json when the copy on disk is about a day old. Failures keep the old prices.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration;
        if (_http is null || cfg is { FetchPrices: false })
        {
            return;
        }

        if ((Remote?.Fetched is { } f && DateTime.UtcNow - f < RefreshEvery) || DateTime.UtcNow - _lastTry < TimeSpan.FromHours(1))
        {
            return;
        }

        await _refresh.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _lastTry = DateTime.UtcNow;
            using var client = _http.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MediaInsights-Jellyfin-Plugin (+https://github.com/perlingon/jellyfin-plugin-media-insights)");
            var json = await client.GetStringAsync(RemoteUrl, ct).ConfigureAwait(false);
            if (PriceFile.Parse(json) is not { Models.Count: > 0 } file)
            {
                _logger?.LogWarning("Media Insights: prices.json could not be read; keeping the prices in use");
                return;
            }

            file.Fetched = DateTime.UtcNow;
            _remote = file;
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            await File.WriteAllTextAsync(_cachePath!, JsonSerializer.Serialize(file, PriceFile.Json), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            _logger?.LogInformation("Media Insights: could not fetch prices.json ({Error}); keeping the prices in use", e.Message);
        }
        finally
        {
            _refresh.Release();
        }
    }
}
