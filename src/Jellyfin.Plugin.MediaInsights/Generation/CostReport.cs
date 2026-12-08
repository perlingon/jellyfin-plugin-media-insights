namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>Estimated cost split by part of the work. Web search fees are their own part.</summary>
public class CostParts
{
    public decimal Extract { get; set; }

    public decimal Write { get; set; }

    public decimal Translate { get; set; }

    public decimal Renewal { get; set; }

    public decimal Revival { get; set; }

    public decimal WebSearch { get; set; }

    public void Add(string? part, decimal tokens, decimal search)
    {
        WebSearch += search;
        switch (part)
        {
            case "extract": Extract += tokens; break;
            case "translate": Translate += tokens; break;
            case "renewal": Renewal += tokens; break;
            case "revival": Revival += tokens; break;
            default: Write += tokens; break;
        }
    }
}

/// <summary>Totals over a set of Claude calls.</summary>
public class CostTotals
{
    /// <summary>Estimated cost in US dollars of the calls whose model has a price.</summary>
    public decimal Total { get; set; }

    public int Calls { get; set; }

    public int BatchCalls { get; set; }

    /// <summary>Calls whose model has no known price, so they are not in the total.</summary>
    public int UnknownCalls { get; set; }

    public long WebSearches { get; set; }

    /// <summary>Distinct titles the calls were for (calls not about one title, like the revival news search, don't count).</summary>
    public int Titles { get; set; }

    /// <summary>Total over titles; calls not about one title are included.</summary>
    public decimal? PerTitle { get; set; }

    public CostParts Parts { get; set; } = new();

    internal void Add(UsageEntry e, PriceFile prices)
    {
        Calls++;
        if (e.Batch)
        {
            BatchCalls++;
        }

        WebSearches += e.WebSearches;
        var tokens = prices.TokenCost(e);
        if (tokens is null)
        {
            UnknownCalls++;
        }

        var search = prices.SearchCost(e.WebSearches);
        Total += (tokens ?? 0) + search;
        Parts.Add(e.Part, tokens ?? 0, search);
    }

    internal void Finish(IEnumerable<UsageEntry> calls)
    {
        Titles = calls.Where(c => c.Item is not null).Select(c => c.Item).Distinct().Count();
        PerTitle = Titles > 0 ? Total / Titles : null;
    }
}

/// <summary>One scheduled run.</summary>
public class RunCost : CostTotals
{
    /// <summary>"generate" or "renewal".</summary>
    public string Task { get; set; } = string.Empty;

    public DateTime Started { get; set; }

    public DateTime? Ended { get; set; }

    /// <summary>done, cancelled, failed, cap (stopped by the monthly cap), running or interrupted.</summary>
    public string Status { get; set; } = "done";
}

public class ModelCost
{
    public string Model { get; set; } = string.Empty;

    public string? Name { get; set; }

    /// <summary>False when the price table has no entry for this model ("price unknown").</summary>
    public bool Priced { get; set; }

    public int Calls { get; set; }

    public decimal Total { get; set; }
}

public class TitleCost
{
    public Guid Item { get; set; }

    public string? Title { get; set; }

    public decimal Total { get; set; }

    public int Calls { get; set; }

    public bool SomeUnpriced { get; set; }

    public DateTime Last { get; set; }

    public CostParts Parts { get; set; } = new();
}

/// <summary>The cost statistics for the dashboard page. All figures are estimates in US dollars.</summary>
public class CostReport
{
    public string Currency { get; set; } = "USD";

    public bool Estimate { get; set; } = true;

    /// <summary>"online" (prices.json fetched) or "built-in".</summary>
    public string PricesFrom { get; set; } = "built-in";

    public string? PricesUpdated { get; set; }

    public DateTime? PricesFetched { get; set; }

    public bool PriceOverrides { get; set; }

    public decimal BatchDiscount { get; set; }

    public decimal WebSearchPer1000 { get; set; }

    public decimal MonthlyCap { get; set; }

    public bool CapReached { get; set; }

    public DateTime MonthStart { get; set; }

    public CostTotals Month { get; set; } = new();

    /// <summary>This month by task: generate, renewal, manual (calls outside scheduled runs).</summary>
    public Dictionary<string, decimal> MonthByTask { get; set; } = new();

    public List<ModelCost> MonthByModel { get; set; } = new();

    /// <summary>The latest run of each task.</summary>
    public Dictionary<string, RunCost> LastRun { get; set; } = new();

    /// <summary>The latest runs, newest first.</summary>
    public List<RunCost> RecentRuns { get; set; } = new();

    /// <summary>Most expensive titles over the kept history (about 13 months), most expensive first.</summary>
    public List<TitleCost> TopTitles { get; set; } = new();

    /// <summary>Most expensive titles this month.</summary>
    public List<TitleCost> TopTitlesMonth { get; set; } = new();

    public DateTime? Since { get; set; }

    public static CostReport Build(IReadOnlyList<UsageEntry> entries, PriceFile prices, Configuration.PluginConfiguration cfg, DateTime now, bool fromOnline = false)
    {
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var calls = entries.Where(e => e.Kind == "call").ToList();
        var report = new CostReport
        {
            PricesFrom = fromOnline ? "online" : "built-in",
            PricesUpdated = prices.Updated,
            PricesFetched = prices.Fetched,
            PriceOverrides = !string.IsNullOrWhiteSpace(cfg.PriceOverrides),
            BatchDiscount = prices.BatchDiscount ?? 0.5m,
            WebSearchPer1000 = prices.WebSearchPer1000 ?? 10m,
            MonthlyCap = cfg.MonthlyCostCapUsd,
            MonthStart = monthStart,
            Since = entries.Count > 0 ? entries.Min(e => e.Time) : null,
        };

        var month = calls.Where(c => c.Time >= monthStart).ToList();
        foreach (var c in month)
        {
            report.Month.Add(c, prices);
            var task = c.Task ?? "manual";
            report.MonthByTask[task] = report.MonthByTask.GetValueOrDefault(task) + ((prices.TokenCost(c) ?? 0) + prices.SearchCost(c.WebSearches));
        }

        report.Month.Finish(month);
        report.CapReached = cfg.MonthlyCostCapUsd > 0 && report.Month.Total >= cfg.MonthlyCostCapUsd;
        report.MonthByModel = month.GroupBy(c => c.Model ?? "?")
            .Select(g =>
            {
                var p = prices.Find(g.Key);
                return new ModelCost
                {
                    Model = g.Key,
                    Name = p?.Name,
                    Priced = p is not null,
                    Calls = g.Count(),
                    Total = g.Sum(c => (prices.TokenCost(c) ?? 0) + prices.SearchCost(c.WebSearches)),
                };
            })
            .OrderByDescending(m => m.Total)
            .ToList();

        // Runs: a start line, the calls, and an end line, joined by the run id.
        var byRun = calls.Where(c => c.Run is not null).ToLookup(c => c.Run!);
        var ends = entries.Where(e => e.Kind == "end" && e.Run is not null).GroupBy(e => e.Run!).ToDictionary(g => g.Key, g => g.Last());
        var runs = new List<RunCost>();
        foreach (var start in entries.Where(e => e.Kind == "run" && e.Run is not null))
        {
            var run = new RunCost { Task = start.Task ?? "?", Started = start.Time };
            if (ends.TryGetValue(start.Run!, out var end))
            {
                run.Ended = end.Time;
                run.Status = end.Part ?? "done";
            }
            else
            {
                run.Status = now - start.Time < TimeSpan.FromHours(30) ? "running" : "interrupted";
            }

            var rc = byRun[start.Run!].ToList();
            foreach (var c in rc)
            {
                run.Add(c, prices);
            }

            run.Finish(rc);
            runs.Add(run);
        }

        runs = runs.OrderByDescending(r => r.Started).ToList();
        foreach (var r in runs)
        {
            report.LastRun.TryAdd(r.Task, r);
        }

        report.RecentRuns = runs.Take(15).ToList();
        report.TopTitles = Rank(calls, prices, 10);
        report.TopTitlesMonth = Rank(month, prices, 10);
        return report;
    }

    private static List<TitleCost> Rank(IEnumerable<UsageEntry> calls, PriceFile prices, int count) =>
        calls.Where(c => c.Item is not null)
            .GroupBy(c => c.Item!.Value)
            .Select(g =>
            {
                var t = new TitleCost { Item = g.Key, Title = g.LastOrDefault(c => c.Title is not null)?.Title, Last = g.Max(c => c.Time) };
                foreach (var c in g)
                {
                    var tokens = prices.TokenCost(c);
                    var search = prices.SearchCost(c.WebSearches);
                    t.Calls++;
                    t.SomeUnpriced |= tokens is null;
                    t.Total += (tokens ?? 0) + search;
                    t.Parts.Add(c.Part, tokens ?? 0, search);
                }

                return t;
            })
            .OrderByDescending(t => t.Total)
            .Take(count)
            .ToList();
}
