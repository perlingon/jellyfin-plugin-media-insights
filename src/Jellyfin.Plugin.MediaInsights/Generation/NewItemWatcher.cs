using Jellyfin.Plugin.MediaInsights.ScheduledTasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ITaskManager = MediaBrowser.Model.Tasks.ITaskManager;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// Titles added to the library are handled about 10 minutes later instead of at night: new
/// series get a renewal check of their own, new films and series get OMDb's plots (free, also
/// in batch mode), and they are written by a generate run. Each addition restarts the wait, so a bulk import becomes one run. With the Batch API on,
/// new titles wait for the nightly batch (a run now would pay full price or start a tiny batch).
/// Library connections are updated the same way (no AI, so also in batch mode), which with films
/// outside the library turned on fetches the filmographies of people now in two or more films.
/// </summary>
public sealed class NewItemWatcher : IHostedService, IDisposable
{
    /// <summary>Quiet time after the last addition before the run starts.</summary>
    internal static readonly TimeSpan Delay = TimeSpan.FromMinutes(10);

    private readonly ILibraryManager _library;
    private readonly RenewalChecker _renewal;
    private readonly UsageLog _usage;
    private readonly TaskProgress _tracker;
    private readonly ITaskManager _tasks;
    private readonly ILogger<NewItemWatcher> _logger;
    private readonly InsightsGenerator _generator;
    private readonly object _lock = new();
    private readonly HashSet<Guid> _newSeries = new();
    private readonly HashSet<Guid> _newPlots = new();
    private readonly CancellationTokenSource _stop = new();
    private bool _newTitles;
    private bool _newConnections;
    private Timer? _timer;

    public NewItemWatcher(ILibraryManager library, RenewalChecker renewal, UsageLog usage, TaskProgress tracker, ITaskManager tasks, InsightsGenerator generator, ILogger<NewItemWatcher> logger)
    {
        _generator = generator;
        _library = library;
        _renewal = renewal;
        _usage = usage;
        _tracker = tracker;
        _tasks = tasks;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded += OnItemAdded;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded -= OnItemAdded;
        _stop.Cancel();
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _stop.Dispose();
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg is null || e.Item is not (Series or Movie) || e.Item.IsVirtualItem)
        {
            return;
        }

        var series = e.Item is Series && cfg.CheckNewSeries && cfg.RenewalCheckOn() && cfg.EnableSeries;
        var wanted = e.Item is Series ? cfg.EnableSeries : cfg.EnableMovies;
        var write = cfg.WriteNewTitles && !cfg.UseBatchApi && wanted;
        var plot = wanted && cfg.PlotsOn() && !string.IsNullOrWhiteSpace(cfg.OmdbApiKey); // free: also in batch mode
        var connections = cfg.EnableLibraryConnections;
        if (!series && !write && !plot && !connections)
        {
            return;
        }

        lock (_lock)
        {
            if (series)
            {
                _newSeries.Add(e.Item.Id);
            }

            if (plot)
            {
                _newPlots.Add(e.Item.Id);
            }

            _newTitles |= write;
            _newConnections |= connections;
            Restart(Delay);
        }
    }

    // Called under _lock.
    private void Restart(TimeSpan wait)
    {
        _timer?.Dispose();
        _timer = new Timer(_ => _ = RunAsync(), null, wait, Timeout.InfiniteTimeSpan);
    }

    private async Task RunAsync()
    {
        var running = _tracker.Snapshot();
        List<Guid> series;
        List<Guid> plots;
        bool write;
        bool connections;
        lock (_lock)
        {
            connections = _newConnections;
            _newConnections = false;
        }

        // Free and independent of the other runs; queued behind a connections run already going
        if (connections)
        {
            _logger.LogInformation("Media Insights: new titles in the library; updating library connections");
            _tasks.QueueScheduledTask<BuildConnectionsTask>();
        }

        lock (_lock)
        {
            if (running.GetValueOrDefault("renewal")?.Running == true || running.GetValueOrDefault("generate")?.Running == true)
            {
                Restart(Delay); // a run is going on: try again once it has had time to finish
                return;
            }

            series = _newSeries.ToList();
            plots = _newPlots.ToList();
            write = _newTitles;
            _newSeries.Clear();
            _newPlots.Clear();
            _newTitles = false;
        }

        try
        {
            // OMDb plots first: free, and with OverviewMode on they show in Jellyfin at once.
            foreach (var id in plots)
            {
                if (_library.GetItemById(id) is { } item)
                {
                    try
                    {
                        await _generator.EarlyPlotAsync(item, _stop.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning("Media Insights: {Name}: OMDb plot on arrival failed: {Error}", item.Name, ex.Message);
                    }
                }
            }

            if (series.Count > 0)
            {
                _logger.LogInformation("Media Insights: checking the renewal status of {Count} new shows", series.Count);
                await CheckRenewalTask.RunTrackedAsync(_renewal, _usage, _tracker, new Progress<double>(), false, _stop.Token, series).ConfigureAwait(false);
            }

            if (write)
            {
                _logger.LogInformation("Media Insights: new titles in the library; starting a generate run");
                _tasks.QueueIfNotRunning<GenerateInsightsTask>();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Media Insights: handling new titles failed; the nightly runs will pick them up");
        }
    }
}
