using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>How a finished run of a task went, kept on disk for the dashboard.</summary>
public class RunSummary
{
    public DateTime Started { get; set; }

    public DateTime Finished { get; set; }

    /// <summary>done, cancelled, failed, cap (monthly cost cap) or ratelimited.</summary>
    public string Status { get; set; } = "done";

    /// <summary>Titles written (new or rewritten).</summary>
    public int Written { get; set; }

    /// <summary>Written titles filled in or translated.</summary>
    public int Filled { get; set; }

    /// <summary>Titles left for the next run because a source could not be reached.</summary>
    public int Skipped { get; set; }

    /// <summary>Titles or fills that failed and are tried again on a later run.</summary>
    public int Failed { get; set; }

    /// <summary>Series checked by the renewal check; library connections: films and shows read.</summary>
    public int Checked { get; set; }

    /// <summary>Library connections: people whose TMDb filmography is ready.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int TmdbPeople { get; set; }

    /// <summary>Web searches the renewal check made.</summary>
    public int WebSearches { get; set; }

    /// <summary>Renewal: every series looked at in the first pass; library connections: collections read.</summary>
    public int Series { get; set; }

    /// <summary>Renewal: web checks this run will make (due ones, up to the per-run limit).</summary>
    public int WebPlanned { get; set; }

    /// <summary>Renewal: web checks allowed per run (the setting).</summary>
    public int WebLimit { get; set; }

    /// <summary>Renewal: ended series watched for revivals (null: revival watch off).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? Ended { get; set; }

    /// <summary>Renewal: ended series looked up by title on TMDB this run (weekly).</summary>
    public int RevivalLookups { get; set; }

    /// <summary>Renewal: revivals found this run.</summary>
    public int Revivals { get; set; }

    /// <summary>Renewal: when the weekly revival search runs next.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? NextRevivalSearch { get; set; }

    /// <summary>Renewal: Jellyfin series statuses set to Ended this run.</summary>
    public int StatusToEnded { get; set; }

    /// <summary>Renewal: Jellyfin series statuses set to Continuing this run.</summary>
    public int StatusToContinuing { get; set; }

    /// <summary>Renewal: Jellyfin series statuses put back to their original this run.</summary>
    public int StatusRestored { get; set; }

    /// <summary>Renewal: the latest series status change, e.g. "Example Show to Continuing".</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LastStatusChange { get; set; }

    /// <summary>True when the run sent a batch and stopped before collecting it.</summary>
    public bool BatchLeft { get; set; }

    /// <summary>Estimated Claude cost of the run in US dollars (batch results count in the run that collects them).</summary>
    public decimal Cost { get; set; }

    /// <summary>Calls to a model without a known price, not in <see cref="Cost"/>.</summary>
    public int UnpricedCalls { get; set; }
}

/// <summary>What a task is doing right now, for the status box on the dashboard.</summary>
public class TaskState
{
    public bool Running { get; set; }

    public DateTime? Started { get; set; }

    /// <summary>
    /// labels (translating genres and tags), selecting, lookups (completing finished items: plots, translations and names), gathering (sources for new titles),
    /// batch (waiting for Claude), saving (batch results), writing (one title at a time),
    /// filling, overview, checking (renewal), revivals.
    /// </summary>
    public string? Phase { get; set; }

    public int Done { get; set; }

    public int Total { get; set; }

    /// <summary>The title being worked on, if any.</summary>
    public string? Current { get; set; }

    /// <summary>The progress shown in Jellyfin's scheduled tasks, 0-100.</summary>
    public double Percent { get; set; }

    /// <summary>extract (drawing trivia) or write, while a batch is out.</summary>
    public string? BatchStage { get; set; }

    public DateTime? BatchSent { get; set; }

    public int? BatchRequests { get; set; }

    public int? BatchDone { get; set; }

    /// <summary>Which batch this is (1 or 2) and how many this run sends (2, or 1 when there's no trivia to draw).</summary>
    public int? BatchNumber { get; set; }

    public int? BatchCount { get; set; }

    /// <summary>Renewal: the steps this run takes (2, or 3 with revival watch).</summary>
    public int? Steps { get; set; }

    /// <summary>Renewal: the newly added series this run checks, when it checks only those.</summary>
    public List<string>? NewSeries { get; set; }

    /// <summary>Counts so far in this run.</summary>
    public RunSummary Counts { get; set; } = new();

    public RunSummary? LastRun { get; set; }
}

/// <summary>
/// Live progress of the scheduled tasks. Each run steps through phases that map onto
/// Jellyfin's progress bar, and the same state is served to the dashboard.
/// </summary>
public class TaskProgress
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly object _lock = new();
    private readonly Dictionary<string, TaskState> _tasks = new();
    private readonly string _path;
    private readonly ILogger<TaskProgress> _logger;

    public TaskProgress(IApplicationPaths paths, ILogger<TaskProgress> logger)
    {
        _logger = logger;
        _path = Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "last-runs.json");
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<Dictionary<string, RunSummary>>(File.ReadAllText(_path), Json) is { } last)
            {
                foreach (var (task, run) in last)
                {
                    _tasks[task] = new TaskState { LastRun = run };
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            _logger.LogWarning("Media Insights: could not read {Path}: {Error}", _path, e.Message);
        }
    }

    /// <summary>A copy of every task's state.</summary>
    public Dictionary<string, TaskState> Snapshot()
    {
        lock (_lock)
        {
            return _tasks.ToDictionary(t => t.Key, t => JsonSerializer.Deserialize<TaskState>(JsonSerializer.Serialize(t.Value, Json), Json)!);
        }
    }

    /// <summary>Start tracking a run of <paramref name="task"/> ("generate" or "renewal").</summary>
    public RunProgress Begin(string task, IProgress<double> progress)
    {
        lock (_lock)
        {
            var last = _tasks.TryGetValue(task, out var old) ? old.LastRun : null;
            var state = new TaskState { Running = true, Started = DateTime.UtcNow, Phase = "selecting", LastRun = last };
            state.Counts.Started = state.Started.Value;
            _tasks[task] = state;
            return new RunProgress(this, task, state, progress);
        }
    }

    internal void Update(Action change)
    {
        lock (_lock)
        {
            change();
        }
    }

    internal void Finish(TaskState state, RunSummary summary)
    {
        Dictionary<string, RunSummary> last;
        lock (_lock)
        {
            state.Running = false;
            state.Phase = null;
            state.Current = null;
            state.BatchStage = null;
            state.LastRun = summary;
            last = _tasks.Where(t => t.Value.LastRun is not null).ToDictionary(t => t.Key, t => t.Value.LastRun!);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(last, Json));
            File.Move(_path + ".tmp", _path, true);
        }
        catch (IOException e)
        {
            _logger.LogWarning("Media Insights: could not save {Path}: {Error}", _path, e.Message);
        }
    }
}

/// <summary>One run's progress: phases with a share of the progress bar, and counts.</summary>
public sealed class RunProgress
{
    private readonly TaskProgress _owner;
    private readonly IProgress<double> _progress;
    private double _from;
    private double _to;
    private double _shown;

    // A step run before the rest (translating tags and genres) may take the first part of the bar;
    // the rest of the run is then drawn into what is left
    private double _lead;
    private bool _inLead;

    internal RunProgress(TaskProgress owner, string task, TaskState state, IProgress<double> progress)
    {
        _owner = owner;
        Task = task;
        State = state;
        _progress = progress;
        Report(0);
    }

    public string Task { get; }

    internal TaskState State { get; }

    /// <summary>Where the progress bar is now.</summary>
    public double Percent => _shown;

    /// <summary>Start a phase covering <paramref name="from"/> to <paramref name="to"/> percent of the bar.</summary>
    public void Phase(string phase, double from, double to, int total = 0)
    {
        _from = from;
        _to = Math.Max(from, to);
        _owner.Update(() =>
        {
            State.Phase = phase;
            State.Done = 0;
            State.Total = total;
            State.Current = null;
        });
        Report(from);
    }

    /// <summary>
    /// Give a step run before the rest the first <paramref name="share"/> percent of the bar, as a
    /// phase of its own. <see cref="EndLead"/> hands the rest of the bar to the rest of the run.
    /// </summary>
    public void Lead(string phase, double share, int total)
    {
        _lead = Math.Clamp(share, 0, 90);
        _inLead = true;
        Phase(phase, 0, _lead, total);
    }

    /// <summary>The lead step is done; the run's phases use the rest of the bar from here.</summary>
    public void EndLead()
    {
        if (!_inLead)
        {
            return;
        }

        Report(_lead);
        _inLead = false;
    }

    /// <summary>Renewal: how many steps this run takes, and the new series when it checks only those.</summary>
    public void Plan(int steps, List<string>? newSeries) => _owner.Update(() => { State.Steps = steps; State.NewSeries = newSeries; });

    /// <summary>Name the title being worked on.</summary>
    public void Working(string? current) => _owner.Update(() => State.Current = current);

    /// <summary>One more of the phase's steps is done.</summary>
    public void Step(string? current = null)
    {
        double at = 0;
        _owner.Update(() =>
        {
            State.Done++;
            if (current is not null)
            {
                State.Current = current;
            }

            at = State.Total > 0 ? _from + ((_to - _from) * Math.Min(1.0, (double)State.Done / State.Total)) : _from;
        });
        Report(at);
    }

    /// <summary>Set how many of the phase's steps are done.</summary>
    public void Update(int done)
    {
        double at = 0;
        _owner.Update(() =>
        {
            State.Done = done;
            at = State.Total > 0 ? _from + ((_to - _from) * Math.Min(1.0, (double)done / State.Total)) : _from;
        });
        Report(at);
    }

    /// <summary>Set the bar within the phase, as a fraction from 0 to 1.</summary>
    public void At(double fraction) => Report(_from + ((_to - _from) * Math.Clamp(fraction, 0, 1)));

    /// <summary>A batch is out with Claude; the bar holds while the dashboard shows how far Claude is.</summary>
    public void Batch(string stage, DateTime sent, int requests, int done, int number = 1, int count = 1) =>
        _owner.Update(() =>
        {
            State.Phase = "batch";
            State.BatchStage = stage;
            State.BatchSent = sent;
            State.BatchRequests = requests;
            State.BatchDone = done;
            State.BatchNumber = number;
            State.BatchCount = count;
            State.Current = null;
        });

    /// <summary>Change the counts of this run.</summary>
    public void Count(Action<RunSummary> change) => _owner.Update(() => change(State.Counts));

    public void Report(double percent)
    {
        percent = _inLead ? percent : _lead + (Math.Clamp(percent, 0, 100) * (100 - _lead) / 100);
        double value = 0;
        _owner.Update(() =>
        {
            // Never move the bar backwards within a run.
            _shown = Math.Max(_shown, Math.Clamp(percent, 0, 100));
            State.Percent = _shown;
            value = _shown;
        });
        _progress.Report(value);
    }

    /// <summary>End the run and keep its summary, with the cost of the calls made under <paramref name="runId"/>.</summary>
    public void Finish(string status, string? runId, UsageLog usage)
    {
        RunSummary summary = null!;
        _owner.Update(() =>
        {
            summary = State.Counts;
        });
        summary.Finished = DateTime.UtcNow;
        summary.Status = status;
        if (runId is not null)
        {
            try
            {
                var prices = usage.Prices.Current();
                foreach (var c in usage.Entries().Where(e => e.Kind == "call" && e.Run == runId))
                {
                    var tokens = prices.TokenCost(c);
                    summary.UnpricedCalls += tokens is null ? 1 : 0;
                    summary.Cost += (tokens ?? 0) + prices.SearchCost(c.WebSearches);
                }
            }
            catch (Exception e) when (e is IOException or JsonException)
            {
                // The cost is a nice-to-have; the run itself is done.
            }
        }

        if (status == "done")
        {
            Report(100);
        }

        _owner.Finish(State, summary);
    }
}
