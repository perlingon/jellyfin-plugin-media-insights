using System.Text.Json;
using System.Text.Json.Serialization;
using Anthropic.Models.Messages;
using Jellyfin.Plugin.MediaInsights.Configuration;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// One line of usage.jsonl: the usage of one Claude response, or the start or end of a
/// scheduled run. Costs are not stored; they are worked out from the prices when shown.
/// </summary>
public class UsageEntry
{
    /// <summary>"call", "run" (a run started) or "end" (it ended).</summary>
    [JsonPropertyName("k")]
    public string Kind { get; set; } = "call";

    [JsonPropertyName("t")]
    public DateTime Time { get; set; }

    [JsonPropertyName("run")]
    public string? Run { get; set; }

    /// <summary>"generate", "renewal" or "manual" (a call outside a scheduled run).</summary>
    [JsonPropertyName("task")]
    public string? Task { get; set; }

    /// <summary>extract, write, translate, renewal or revival. For "end": how the run ended.</summary>
    [JsonPropertyName("part")]
    public string? Part { get; set; }

    [JsonPropertyName("item")]
    public Guid? Item { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("model")]
    public string? Model { get; set; }

    [JsonPropertyName("batch")]
    public bool Batch { get; set; }

    [JsonPropertyName("in")]
    public long Input { get; set; }

    [JsonPropertyName("out")]
    public long Output { get; set; }

    [JsonPropertyName("cw")]
    public long CacheWrite { get; set; }

    [JsonPropertyName("cw1h")]
    public long CacheWrite1h { get; set; }

    [JsonPropertyName("cr")]
    public long CacheRead { get; set; }

    [JsonPropertyName("ws")]
    public long WebSearches { get; set; }

    /// <summary>The usage of a response, without the context (run, task, title).</summary>
    public static UsageEntry From(Message resp, string part, bool batch)
    {
        var u = resp.Usage;
        long cw1h = 0;
        try
        {
            cw1h = u.CacheCreation?.Ephemeral1hInputTokens ?? 0;
        }
        catch (Exception e) when (e is InvalidOperationException or Anthropic.Exceptions.AnthropicException)
        {
            // Older responses have no breakdown: count every cache write as 5-minute.
        }

        var cw = u.CacheCreationInputTokens ?? 0;
        long ws = 0;
        try
        {
            ws = u.ServerToolUse?.WebSearchRequests ?? 0;
        }
        catch (Exception e) when (e is InvalidOperationException or Anthropic.Exceptions.AnthropicException)
        {
        }

        return new UsageEntry
        {
            Part = part,
            Model = resp.Model.Raw(),
            Batch = batch,
            Input = u.InputTokens,
            Output = u.OutputTokens,
            CacheWrite = Math.Max(0, cw - cw1h),
            CacheWrite1h = cw1h,
            CacheRead = u.CacheReadInputTokens ?? 0,
            WebSearches = ws,
        };
    }
}

/// <summary>Thrown before a Claude call in a scheduled run once the monthly cost cap is reached.</summary>
public class CostCapReachedException : Exception
{
    public CostCapReachedException(decimal used, decimal cap)
        : base($"The monthly cost cap is reached (about ${used:0.00} of ${cap:0.00} this month); the rest waits for next month or a higher cap.")
    {
    }
}

/// <summary>
/// Records the usage of every Claude response in usage.jsonl, with the scheduled run,
/// the part of the work and the title it was for.
/// </summary>
public class UsageLog
{
    private const int KeepDays = 400;

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    private static readonly AsyncLocal<RunScope?> CurrentRun = new();
    private static readonly AsyncLocal<(Guid Id, string Title)?> CurrentItem = new();

    private readonly object _lock = new();
    private readonly string? _path;
    private readonly ILogger<UsageLog>? _logger;
    private List<UsageEntry>? _entries;

    public UsageLog(IApplicationPaths paths, PriceTable prices, ILogger<UsageLog> logger)
    {
        _path = Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "usage.jsonl");
        Prices = prices;
        _logger = logger;
    }

    /// <summary>A log kept in memory only, for tests.</summary>
    internal UsageLog(PriceTable prices)
    {
        Prices = prices;
        _entries = new();
    }

    public PriceTable Prices { get; }

    /// <summary>The scheduled run the current code belongs to, if any.</summary>
    public static RunScope? Run => CurrentRun.Value;

    /// <summary>
    /// Start a scheduled run; dispose it when the run ends. Synchronous on purpose: the
    /// run is kept in an AsyncLocal, which an async method could not hand back to its caller.
    /// </summary>
    public RunScope BeginRun(string task)
    {
        var scope = new RunScope(this, task, Guid.NewGuid().ToString("N"), CurrentRun.Value);
        CurrentRun.Value = scope;
        Append(new UsageEntry { Kind = "run", Time = DateTime.UtcNow, Run = scope.Id, Task = task });
        return scope;
    }

    /// <summary>Calls made until the returned scope is disposed are counted for this title.</summary>
    public static IDisposable ForItem(Guid id, string title)
    {
        var old = CurrentItem.Value;
        CurrentItem.Value = (id, title);
        return new Restore(() => CurrentItem.Value = old);
    }

    /// <summary>Calls made until the returned scope is disposed are counted for this title, shown as "Name (Year)".</summary>
    public static IDisposable ForItem(MediaBrowser.Controller.Entities.BaseItem item) => ForItem(item.Id, TitleOf(item));

    public static string TitleOf(MediaBrowser.Controller.Entities.BaseItem item) =>
        item.ProductionYear is { } y ? $"{item.Name} ({y})" : item.Name;

    /// <summary>Record the usage of one Claude response.</summary>
    public void Record(Message resp, string part, bool batch = false, Guid? item = null, string? title = null)
    {
        try
        {
            var e = UsageEntry.From(resp, part, batch);
            e.Time = DateTime.UtcNow;
            e.Run = Run?.Id;
            e.Task = Run?.Task ?? "manual";
            var ambient = CurrentItem.Value;
            e.Item = item ?? ambient?.Id;
            e.Title = title ?? (item is null ? ambient?.Title : null);
            Append(e);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never let bookkeeping break the work itself.
            _logger?.LogWarning("Media Insights: could not record usage: {Error}", ex.Message);
        }
    }

    /// <summary>Everything kept (about the last 13 months), oldest first.</summary>
    public List<UsageEntry> Entries()
    {
        lock (_lock)
        {
            return Load().ToList();
        }
    }

    /// <summary>Estimated cost so far this calendar month (UTC); models without a price count as zero.</summary>
    public decimal MonthCost(DateTime now)
    {
        var prices = Prices.Current();
        var start = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        lock (_lock)
        {
            return Load().Where(e => e.Kind == "call" && e.Time >= start)
                .Sum(e => (prices.TokenCost(e) ?? 0) + prices.SearchCost(e.WebSearches));
        }
    }

    /// <summary>Throws when a scheduled run is going and this month's cost has reached the cap.</summary>
    public void CheckCap(PluginConfiguration cfg)
    {
        if (Run is null || cfg.MonthlyCostCapUsd <= 0)
        {
            return;
        }

        var used = MonthCost(DateTime.UtcNow);
        if (used >= cfg.MonthlyCostCapUsd)
        {
            Run.Status = "cap";
            throw new CostCapReachedException(used, cfg.MonthlyCostCapUsd);
        }
    }

    /// <summary>True when a scheduled run should send nothing more this month.</summary>
    public bool CapReached(PluginConfiguration cfg) => cfg.MonthlyCostCapUsd > 0 && MonthCost(DateTime.UtcNow) >= cfg.MonthlyCostCapUsd;

    /// <summary>
    /// True when rewrites should wait for next month: this month's cost has reached their share of
    /// the cap, so what is left goes to titles without insights.
    /// </summary>
    public bool RewriteShareReached(PluginConfiguration cfg) =>
        cfg.MonthlyCostCapUsd > 0 && MonthCost(DateTime.UtcNow) >= cfg.MonthlyCostCapUsd * FixedSettings.RewriteCapShare;

    internal void Append(UsageEntry e)
    {
        lock (_lock)
        {
            Load().Add(e);
            if (_path is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.AppendAllText(_path, JsonSerializer.Serialize(e, Json) + "\n");
            }
        }
    }

    private List<UsageEntry> Load()
    {
        if (_entries is not null)
        {
            return _entries;
        }

        var list = new List<UsageEntry>();
        if (_path is not null && File.Exists(_path))
        {
            var lines = File.ReadAllLines(_path);
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    if (JsonSerializer.Deserialize<UsageEntry>(line, Json) is { } e)
                    {
                        list.Add(e);
                    }
                }
                catch (JsonException)
                {
                    // A line cut off by a crash: skip it.
                }
            }

            var cutoff = DateTime.UtcNow.AddDays(-KeepDays);
            if (list.Count > 0 && list[0].Time < cutoff)
            {
                list = list.Where(e => e.Time >= cutoff).ToList();
                File.WriteAllLines(_path + ".tmp", list.Select(e => JsonSerializer.Serialize(e, Json)));
                File.Move(_path + ".tmp", _path, true);
            }
        }

        _entries = list;
        return list;
    }

    /// <summary>A scheduled run. Disposing it records the end.</summary>
    public sealed class RunScope : IDisposable
    {
        private readonly UsageLog _log;
        private readonly RunScope? _outer;
        private bool _done;

        internal RunScope(UsageLog log, string task, string id, RunScope? outer)
        {
            _log = log;
            Task = task;
            Id = id;
            _outer = outer;
        }

        public string Id { get; }

        public string Task { get; }

        /// <summary>How the run ended: done, cancelled, failed, cap (stopped by the monthly cap).</summary>
        public string Status { get; set; } = "done";

        public void Dispose()
        {
            if (_done)
            {
                return;
            }

            _done = true;
            _log.Append(new UsageEntry { Kind = "end", Time = DateTime.UtcNow, Run = Id, Task = Task, Part = Status });
            CurrentRun.Value = _outer;
        }
    }

    private sealed class Restore : IDisposable
    {
        private readonly Action _undo;

        public Restore(Action undo) => _undo = undo;

        public void Dispose() => _undo();
    }
}
