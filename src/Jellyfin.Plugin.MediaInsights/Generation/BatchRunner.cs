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

    /// <summary>True when there was no trivia to draw, so the write batch is the only one.</summary>
    public bool NoExtract { get; set; }

    public string? BatchId { get; set; }

    public DateTime Started { get; set; } = DateTime.UtcNow;

    /// <summary>When the current batch was sent (missing in files from before 1.7).</summary>
    public DateTime? Sent { get; set; }

    /// <summary>How many requests the current batch holds.</summary>
    public int? Requests { get; set; }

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

    /// <summary>The batch waiting on disk, for the dashboard; null when there is none or it can't be read.</summary>
    public PendingBatch? Peek()
    {
        try
        {
            return File.Exists(_statePath) ? JsonSerializer.Deserialize<PendingBatch>(File.ReadAllText(_statePath)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Finish a batch left from an earlier run, or start one for <paramref name="todo"/>.
    /// Cancelling only stops waiting; the batch keeps going and the next run collects it.
    /// </summary>
    public async Task RunAsync(IReadOnlyList<BaseItem> todo, IReadOnlyList<FillJob> fill, PluginConfiguration cfg, RunProgress status, CancellationToken ct)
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
            status.Phase("gathering", status.Percent, 40, todo.Count);
            var wikidata = await _generator.PrefetchAsync(todo, forWriting: true, ct).ConfigureAwait(false);

            // Several titles at a time: each service still gets one request at a time
            // with its pause, but Wikipedia, OMDb and TMDb no longer wait for each other.
            var prepared = new PreparedTitle?[todo.Count];
            using (var slots = new SemaphoreSlim(4))
            {
                await Task.WhenAll(todo.Select(async (item, i) =>
                {
                    await slots.WaitAsync(ct).ConfigureAwait(false);
                    status.Working(item.Name);
                    try
                    {
                        prepared[i] = await _generator.PrepareAsync(item, cfg, ct, wikidata.GetValueOrDefault(item.Id)).ConfigureAwait(false);
                    }
                    finally
                    {
                        slots.Release();
                        status.Step();
                    }
                })).ConfigureAwait(false);
            }

            foreach (var p in prepared.OfType<PreparedTitle>())
            {
                if (p.SourcesFailed)
                {
                    _logger.LogInformation("{Name}: left for the next run", p.Name);
                    status.Count(c => c.Skipped++);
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

                state.BatchId = requests.Count > 0 ? await SubmitAsync(state, requests, cfg, ct).ConfigureAwait(false) : null;
                if (state.BatchId is null)
                {
                    state.Stage = "write";
                    state.NoExtract = true;
                }

                Save(state);
            }

            if (state.BatchId is not null)
            {
                await WaitAsync(state, "extract", cfg, status, ct).ConfigureAwait(false);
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
                .Select(t => (t.ItemId.ToString("N"), ClaudeWriter.WriteRequest(t.Facts, InsightsGenerator.Candidates(t, cfg), t.Awards, cfg, t.OmdbShort, t.OmdbLong, t.TmdbVotes)))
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

            state.BatchId = await SubmitAsync(state, requests, cfg, ct).ConfigureAwait(false);
            Save(state);
        }

        await WaitAsync(state, "write", cfg, status, ct).ConfigureAwait(false);
        int written = 0, failed = 0;
        var fillById = state.Fill.ToDictionary(j => "f" + j.ItemId.ToString("N"));

        // Saving: the new titles take 40-90 %, translations and fills 90-100 %
        // (either one takes all of 40-100 % when the other has nothing).
        int titlesTotal = state.Titles.Count, fillsTotal = state.Fill.Count + state.Translate.Count, titlesDone = 0, fillsDone = 0;
        double titleSpan = fillsTotal > 0 ? 50 : 60, fillSpan = titlesTotal > 0 ? 10 : 60;
        status.Phase("saving", 40, 40, titlesTotal + fillsTotal);
        void Saved(bool isTitle, bool ok, string? name)
        {
            if (isTitle)
            {
                titlesDone++;
            }
            else
            {
                fillsDone++;
            }

            status.Count(c =>
            {
                if (!ok)
                {
                    c.Failed++;
                }
                else if (isTitle)
                {
                    c.Written++;
                }
                else
                {
                    c.Filled++;
                }
            });
            status.Step(name);
            status.Report(40 + (titlesTotal > 0 ? titleSpan * titlesDone / titlesTotal : 0) + (fillsTotal > 0 ? fillSpan * fillsDone / fillsTotal : 0));
        }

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
                        Saved(false, true, job.Name);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        _logger.LogWarning("{Name}: not filled in: {Error}", job.Name, e.Message);
                        failed++;
                        Saved(false, false, job.Name);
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
                            Saved(false, true, ti.Name);
                        }
                        catch (Exception e) when (e is InvalidOperationException or JsonException)
                        {
                            _logger.LogWarning("{Name}: not translated: {Error}", ti.Name, e.Message);
                            failed++;
                            Saved(false, false, ti.Name);
                        }
                    }
                    else
                    {
                        _logger.LogWarning("{Name}: not translated: {Error}", ti.Name, Describe(r.Result));
                        failed++;
                        Saved(false, false, ti.Name);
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
                    var request = ClaudeWriter.WriteRequest(t.Facts, InsightsGenerator.Candidates(t, cfg), t.Awards, cfg, t.OmdbShort, t.OmdbLong, t.TmdbVotes);
                    resp = await _writer.ContinuePausedAsync(request, resp, cfg, ct).ConfigureAwait(false);
                }

                var saved = _generator.Save(item, t, ClaudeWriter.ParseWrite(resp, cfg), cfg);
                await _generator.SyncOverviewAsync(item, saved, ct).ConfigureAwait(false);
                written++;
                Saved(true, true, t.Name);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Left without insights, so the next run tries it again.
                _logger.LogWarning("{Name}: not written: {Error}", t.Name, e.Message);
                failed++;
                Saved(true, false, t.Name);
            }
        }

        _logger.LogInformation("Media Insights: batch done, {Written} written, {Failed} failed", written, failed);
        File.Delete(_statePath);
        status.Report(100);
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

    private async Task<string> SubmitAsync(PendingBatch state, List<(string Id, ClaudeRequest Request)> requests, PluginConfiguration cfg, CancellationToken ct)
    {
        var batch = await ClaudeWriter.Client(cfg).Messages.Batches.Create(
            new BatchCreateParams
            {
                Requests = requests.Select(r => new Request { CustomID = r.Id, Params = r.Request.ToBatchParams() }).ToList(),
            },
            ct).ConfigureAwait(false);
        _logger.LogInformation("Media Insights: sent batch {Id} with {Count} requests", batch.ID, requests.Count);
        state.Sent = DateTime.UtcNow;
        state.Requests = requests.Count;
        return batch.ID;
    }

    // The progress bar holds at 40 % while a batch is out; the dashboard shows how far Claude is.
    private async Task WaitAsync(PendingBatch state, string stage, PluginConfiguration cfg, RunProgress status, CancellationToken ct)
    {
        status.Phase("batch", 40, 40);
        var sent = state.Sent ?? state.Started;
        var (number, count) = stage == "extract" ? (1, 2) : state.NoExtract ? (1, 1) : (2, 2);
        status.Batch(stage, sent, state.Requests ?? 0, 0, number, count);
        while (true)
        {
            var batch = await ClaudeWriter.Client(cfg).Messages.Batches.Retrieve(state.BatchId!, cancellationToken: ct).ConfigureAwait(false);
            var c = batch.RequestCounts;
            var total = c.Processing + c.Succeeded + c.Errored + c.Canceled + c.Expired;
            status.Batch(stage, state.Sent ?? batch.CreatedAt.UtcDateTime, (int)total, (int)(total - c.Processing), number, count);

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
