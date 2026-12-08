using System.Text.Json;
using Anthropic.Core;
using Anthropic.Models.Messages;
using Anthropic.Models.Messages.Batches;
using Jellyfin.Plugin.MediaInsights.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>Where a batch run is, saved so a restart or cancelled task can pick it up.</summary>
public class PendingBatch
{
    /// <summary>"extract" (drawing trivia) or "write" (the texts).</summary>
    public string Stage { get; set; } = "extract";

    public string? BatchId { get; set; }

    public DateTime Started { get; set; } = DateTime.UtcNow;

    public List<PreparedTitle> Titles { get; set; } = new();

    /// <summary>Titles that only need translating, with the languages they lack (batches from 1.3).</summary>
    public Dictionary<Guid, List<string>> Translate { get; set; } = new();

    /// <summary>Titles written earlier that lack a plot or a language.</summary>
    public List<FillJob> Fill { get; set; } = new();
}

/// <summary>
/// Runs a scheduled run through the Message Batches API: about half the price,
/// but Claude answers within 24 hours instead of right away. Two batches run one
/// after the other: drawing trivia from Wikipedia, then writing the texts.
/// </summary>
public class BatchRunner
{
    private static readonly TimeSpan PollEvery = TimeSpan.FromMinutes(1);

    private readonly ILibraryManager _libraryManager;
    private readonly InsightsGenerator _generator;
    private readonly ClaudeWriter _writer;
    private readonly InsightsStore _store;
    private readonly ILogger<BatchRunner> _logger;
    private readonly string _statePath;

    public BatchRunner(IApplicationPaths paths, ILibraryManager libraryManager, InsightsGenerator generator, ClaudeWriter writer, InsightsStore store, ILogger<BatchRunner> logger)
    {
        _store = store;
        _libraryManager = libraryManager;
        _generator = generator;
        _writer = writer;
        _logger = logger;
        _statePath = Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "pending-batch.json");
    }

    public bool HasPending => File.Exists(_statePath);

    /// <summary>
    /// Finish a batch left from an earlier run, or start one for <paramref name="todo"/>.
    /// Cancelling only stops waiting; the batch keeps going and the next run collects it.
    /// </summary>
    public async Task RunAsync(IReadOnlyList<BaseItem> todo, IReadOnlyList<FillJob> fill, PluginConfiguration cfg, IProgress<double> progress, CancellationToken ct)
    {
        var state = Load();
        if (state is null)
        {
            if (todo.Count + fill.Count == 0)
            {
                return;
            }

            state = new PendingBatch { Fill = fill.ToList() };

            _logger.LogInformation("Media Insights: gathering Wikipedia, Wikidata and plot sources for {Count} titles before sending the batch", todo.Count);
            var wikidata = await _generator.PrefetchAsync(todo, forWriting: true, ct).ConfigureAwait(false);

            // Several titles at a time: each service still gets one request at a time
            // with its pause, but Wikipedia, OMDb and TMDb no longer wait for each other.
            var prepared = new PreparedTitle?[todo.Count];
            var done = 0;
            using (var slots = new SemaphoreSlim(4))
            {
                await Task.WhenAll(todo.Select(async (item, i) =>
                {
                    await slots.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        prepared[i] = await _generator.PrepareAsync(item, cfg, ct, wikidata.GetValueOrDefault(item.Id)).ConfigureAwait(false);
                    }
                    finally
                    {
                        slots.Release();
                        progress.Report(10.0 * Interlocked.Increment(ref done) / todo.Count);
                    }
                })).ConfigureAwait(false);
            }

            foreach (var p in prepared.OfType<PreparedTitle>())
            {
                if (p.SourcesFailed)
                {
                    _logger.LogInformation("{Name}: left for the next run", p.Name);
                }
                else
                {
                    state.Titles.Add(p);
                }
            }

            if (state.Titles.Count + state.Fill.Count == 0)
            {
                return;
            }

            Save(state);
        }
        else
        {
            _logger.LogInformation("Media Insights: picking up the {Stage} batch from {Started:u} ({Count} titles)", state.Stage, state.Started, state.Titles.Count);
        }

        var byId = state.Titles.ToDictionary(t => t.ItemId.ToString("N"));

        if (state.Stage == "extract")
        {
            if (state.BatchId is null)
            {
                var requests = state.Titles
                    .Where(t => !string.IsNullOrWhiteSpace(t.Sections))
                    .Select(t => (t.ItemId.ToString("N"), ClaudeWriter.ExtractRequest(t.Facts.Title, t.Facts.Year, t.Sections!, cfg)))
                    .ToList();
                if (requests.Count > 0 && CapReached(cfg))
                {
                    return;
                }

                state.BatchId = requests.Count > 0 ? await SubmitAsync(requests, cfg, ct).ConfigureAwait(false) : null;
                if (state.BatchId is null)
                {
                    state.Stage = "write";
                }

                Save(state);
            }

            if (state.BatchId is not null)
            {
                await WaitAsync(state.BatchId, cfg, progress, 10, 40, ct).ConfigureAwait(false);
                await foreach (var r in ClaudeWriter.Client(cfg).Messages.Batches.ResultsStreaming(state.BatchId, cancellationToken: ct).ConfigureAwait(false))
                {
                    if (!byId.TryGetValue(r.CustomID, out var t))
                    {
                        continue;
                    }

                    if (r.Result.TryPickSucceeded(out var ok))
                    {
                        _writer.Usage.Record(ok.Message, "extract", batch: true, item: t.ItemId, title: t.Name);
                        t.Raw = _writer.ParseExtract(ok.Message);
                        _generator.LogCandidates(t);
                    }
                    else
                    {
                        _logger.LogWarning("{Name}: drawing trivia failed in the batch: {Result}", t.Name, Describe(r.Result));
                    }
                }

                state.Stage = "write";
                state.BatchId = null;
                Save(state);
            }
        }

        if (state.BatchId is null)
        {
            var requests = state.Titles
                .Select(t => (t.ItemId.ToString("N"), ClaudeWriter.WriteRequest(t.Facts, InsightsGenerator.Candidates(t, cfg), t.Awards, cfg, t.OmdbShort, t.OmdbLong, t.ImdbVotes)))
                .ToList();
            foreach (var job in state.Fill)
            {
                if (_libraryManager.GetItemById(job.ItemId) is { } fi && _store.Read(fi) is { } english)
                {
                    requests.Add(("f" + job.ItemId.ToString("N"), ClaudeWriter.FillRequest(english, job, fi.Overview, cfg)));
                }
            }

            foreach (var (id, langs) in state.Translate)
            {
                if (_libraryManager.GetItemById(id) is { } ti && _store.Read(ti) is { } english)
                {
                    requests.Add(("t" + id.ToString("N"), ClaudeWriter.TranslateRequest(english, langs, cfg)));
                }
            }
            if (CapReached(cfg))
            {
                return;
            }

            state.BatchId = await SubmitAsync(requests, cfg, ct).ConfigureAwait(false);
            Save(state);
        }

        await WaitAsync(state.BatchId, cfg, progress, 50, 45, ct).ConfigureAwait(false);
        int written = 0, failed = 0;
        var fillById = state.Fill.ToDictionary(j => "f" + j.ItemId.ToString("N"));
        await foreach (var r in ClaudeWriter.Client(cfg).Messages.Batches.ResultsStreaming(state.BatchId, cancellationToken: ct).ConfigureAwait(false))
        {
            if (fillById.TryGetValue(r.CustomID, out var job))
            {
                if (_libraryManager.GetItemById(job.ItemId) is { } fi && _store.Read(fi) is { } english)
                {
                    try
                    {
                        if (!r.Result.TryPickSucceeded(out var fok))
                        {
                            throw new InvalidOperationException(Describe(r.Result));
                        }

                        var resp = fok.Message;
                        using var forItem = UsageLog.ForItem(fi);
                        _writer.Usage.Record(resp, job.WritePlot ? "write" : "translate", batch: true);
                        if (resp.StopReason == StopReason.PauseTurn)
                        {
                            resp = await _writer.ContinuePausedAsync(ClaudeWriter.FillRequest(english, job, fi.Overview, cfg), resp, cfg, ct).ConfigureAwait(false);
                        }

                        await _generator.ApplyFillAsync(fi, job, ClaudeWriter.ParseFill(resp), ct).ConfigureAwait(false);
                        written++;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        _logger.LogWarning("{Name}: not filled in: {Error}", job.Name, e.Message);
                        failed++;
                    }
                }

                continue;
            }

            if (r.CustomID.StartsWith('t') && Guid.TryParseExact(r.CustomID[1..], "N", out var tid))
            {
                if (_libraryManager.GetItemById(tid) is { } ti && _store.Read(ti) is { } english)
                {
                    if (r.Result.TryPickSucceeded(out var tok))
                    {
                        _writer.Usage.Record(tok.Message, "translate", batch: true, item: ti.Id, title: UsageLog.TitleOf(ti));
                        try
                        {
                            _generator.SaveTranslations(ti, english, ClaudeWriter.ParseTranslate(tok.Message));
                            written++;
                        }
                        catch (Exception e) when (e is InvalidOperationException or JsonException)
                        {
                            _logger.LogWarning("{Name}: not translated: {Error}", ti.Name, e.Message);
                            failed++;
                        }
                    }
                    else
                    {
                        _logger.LogWarning("{Name}: not translated: {Error}", ti.Name, Describe(r.Result));
                        failed++;
                    }
                }

                continue;
            }

            if (!byId.TryGetValue(r.CustomID, out var t) || _libraryManager.GetItemById(t.ItemId) is not { } item)
            {
                continue;
            }

            try
            {
                if (!r.Result.TryPickSucceeded(out var ok))
                {
                    throw new InvalidOperationException(Describe(r.Result));
                }

                var resp = ok.Message;
                using var forItem = UsageLog.ForItem(item);
                _writer.Usage.Record(resp, "write", batch: true);
                if (resp.StopReason == StopReason.PauseTurn)
                {
                    // Rare: a long web search paused. Finish this one right away.
                    var request = ClaudeWriter.WriteRequest(t.Facts, InsightsGenerator.Candidates(t, cfg), t.Awards, cfg, t.OmdbShort, t.OmdbLong, t.ImdbVotes);
                    resp = await _writer.ContinuePausedAsync(request, resp, cfg, ct).ConfigureAwait(false);
                }

                var saved = _generator.Save(item, t, ClaudeWriter.ParseWrite(resp, cfg), cfg);
                await _generator.SyncOverviewAsync(item, saved, ct).ConfigureAwait(false);
                written++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Left without insights, so the next run tries it again.
                _logger.LogWarning("{Name}: not written: {Error}", t.Name, e.Message);
                failed++;
            }
        }

        _logger.LogInformation("Media Insights: batch done, {Written} written, {Failed} failed", written, failed);
        File.Delete(_statePath);
        progress.Report(100);
    }

    /// <summary>The monthly cap stops a new batch from being sent; the prepared titles wait on disk.</summary>
    private bool CapReached(PluginConfiguration cfg)
    {
        if (!_writer.Usage.CapReached(cfg))
        {
            return false;
        }

        if (UsageLog.Run is { } run)
        {
            run.Status = "cap";
        }

        _logger.LogWarning("Media Insights: the monthly cost cap is reached; the batch is sent on a later run");
        return true;
    }

    private async Task<string> SubmitAsync(List<(string Id, ClaudeRequest Request)> requests, PluginConfiguration cfg, CancellationToken ct)
    {
        var batch = await ClaudeWriter.Client(cfg).Messages.Batches.Create(
            new BatchCreateParams
            {
                Requests = requests.Select(r => new Request { CustomID = r.Id, Params = r.Request.ToBatchParams() }).ToList(),
            },
            ct).ConfigureAwait(false);
        _logger.LogInformation("Media Insights: sent batch {Id} with {Count} requests", batch.ID, requests.Count);
        return batch.ID;
    }

    private async Task WaitAsync(string batchId, PluginConfiguration cfg, IProgress<double> progress, double from, double span, CancellationToken ct)
    {
        while (true)
        {
            var batch = await ClaudeWriter.Client(cfg).Messages.Batches.Retrieve(batchId, cancellationToken: ct).ConfigureAwait(false);
            var c = batch.RequestCounts;
            var total = c.Processing + c.Succeeded + c.Errored + c.Canceled + c.Expired;
            if (total > 0)
            {
                progress.Report(from + (span * (total - c.Processing) / total));
            }

            if (batch.ProcessingStatus == ProcessingStatus.Ended)
            {
                return;
            }

            await Task.Delay(PollEvery, ct).ConfigureAwait(false);
        }
    }

    private static string Describe(MessageBatchResult result) =>
        result.TryPickErrored(out var e) ? "error " + JsonSerializer.Serialize(e.Error)
        : result.TryPickExpired(out _) ? "expired (not handled within 24 hours)"
        : result.TryPickCanceled(out _) ? "canceled"
        : "unknown result";

    private PendingBatch? Load()
    {
        if (!File.Exists(_statePath))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PendingBatch>(File.ReadAllText(_statePath));
        }
        catch (JsonException e)
        {
            _logger.LogWarning(e, "Media Insights: unreadable {Path}; starting over", _statePath);
            File.Delete(_statePath);
            return null;
        }
    }

    private void Save(PendingBatch state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        File.WriteAllText(_statePath + ".tmp", JsonSerializer.Serialize(state));
        File.Move(_statePath + ".tmp", _statePath, true);
    }
}
