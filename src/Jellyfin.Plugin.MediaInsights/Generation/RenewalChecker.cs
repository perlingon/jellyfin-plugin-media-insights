using System.Globalization;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MediaInsights.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// The renewal check: TMDB first (a new season listed, or a next episode in a new season);
/// only when TMDB doesn't decide, a web search on a small model, with the rules in code.
/// Optionally watches ended series for revivals.
/// </summary>
public class RenewalChecker
{
    private readonly ILibraryManager _libraryManager;
    private readonly Sources _sources;
    private readonly RenewalStore _store;
    private readonly ClaudeWriter _writer;
    private readonly ILogger<RenewalChecker> _logger;
    private readonly ServerLanguages _languages;
    private readonly UiTextStore _uiText;
    private readonly SeriesTypes _types;

    public RenewalChecker(ILibraryManager libraryManager, Sources sources, RenewalStore store, ClaudeWriter writer, ServerLanguages languages, UiTextStore uiText, SeriesTypes types, ILogger<RenewalChecker> logger)
    {
        _types = types;
        _languages = languages;
        _uiText = uiText;
        _libraryManager = libraryManager;
        _sources = sources;
        _store = store;
        _writer = writer;
        _logger = logger;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    /// <summary>The stored status with its line, or null when nothing should be shown now.</summary>
    public RenewalStatus? Visible(BaseItem series, string? language)
    {
        var cfg = Config;
        if (!cfg.RenewalCheckOn() || _store.Read(series.Id) is not { } status || !status.IsVisible(DateTime.UtcNow, cfg.HideNotConfirmedMonths))
        {
            return null;
        }

        status.WebSources = null; // diagnostics stay in the stored file and the Renewal endpoint
        return status.WithLines(language, Insights.ParseLanguages(cfg.TranslationLanguages()));
    }

    /// <summary>
    /// Why a series is or isn't checked, from fresh TMDB and library data, without saving or
    /// searching anything. For the admin endpoint .../Renewal/Why.
    /// </summary>
    public async Task<RenewalExplanation> ExplainAsync(Series series, CancellationToken ct)
    {
        var cfg = Config;
        var now = DateTime.UtcNow;
        var why = new RenewalExplanation { Title = series.Name, JellyfinStatus = series.Status?.ToString(), Stored = _store.Read(series.Id) };
        var (library, upcoming) = LibrarySeasons(series, now);
        why.LibrarySeasons = library.Select(s => s.Number).OrderBy(n => n).ToList();
        var tmdbId = series.GetProviderId(MetadataProvider.Tmdb);
        why.TmdbId = tmdbId;
        TmdbShow? tmdb = null;
        if (string.IsNullOrWhiteSpace(cfg.TmdbApiKey))
        {
            why.Notes.Add("No TMDB API key set: only Jellyfin's own data is used.");
        }
        else if (string.IsNullOrEmpty(tmdbId))
        {
            why.Notes.Add("The show has no TMDB id in Jellyfin.");
        }
        else
        {
            tmdb = await _sources.TmdbShowAsync(tmdbId, cfg.TmdbApiKey, ct).ConfigureAwait(false);
            if (tmdb is null)
            {
                why.Notes.Add("TMDB lookup failed.");
            }
        }

        why.TmdbStatus = tmdb?.Status;
        why.TmdbType = tmdb?.Type;
        why.TmdbSeasons = tmdb?.Seasons.Select(s => s.Number).ToList();
        why.TmdbNextSeason = tmdb?.NextSeason;
        var (lastSeason, lastAired) = RenewalRules.LastAired(tmdb, library, now);
        why.LastSeason = lastSeason;
        why.LastAired = lastAired;
        var jellyfinEnded = series.Status == SeriesStatus.Ended;
        if (!cfg.RenewalCheckOn())
        {
            why.Notes.Add("The renewal check is turned off.");
        }

        if (jellyfinEnded || (tmdb?.ClearlyEnded ?? false))
        {
            why.Result = "ended";
            why.Notes.Add(jellyfinEnded ? "Jellyfin's status is Ended." : $"TMDB says {tmdb!.Status}{(tmdb.Type == "Miniseries" ? " (miniseries)" : string.Empty)}.");
            why.Notes.Add(cfg.RevivalWatch ? "Watched for revivals only." : "Not checked (revival watch is off).");
            return why;
        }

        if (!RenewalRules.Qualifies(jellyfinEnded, series.Status == SeriesStatus.Continuing, tmdb, lastAired, now, FixedSettings.RenewalQualifyMonths) || lastSeason is null)
        {
            why.Result = "inactive";
            why.Notes.Add(lastSeason is null ? "No aired season found." : "Not active: the last episode is too long ago and Jellyfin's status isn't Continuing.");
            return why;
        }

        why.Result = "active";
        var fromTmdb = tmdb is null ? null : RenewalRules.FromTmdb(tmdb, now, RenewalRules.LibraryLastSeason(library, now));
        if (fromTmdb is not null)
        {
            why.Notes.Add($"TMDB decides it: {fromTmdb.State}, season {fromTmdb.Season}.");
            why.Notes.Add(RenewalRules.DetailsDue(fromTmdb, why.Stored, false, now)
                ? "A web search for its details (final season, filming, premiere) is due on the next run."
                : RenewalRules.PremiereLevel(fromTmdb.Premiere) == RenewalRules.Exact
                    ? "TMDB has the premiere date: no web search for details."
                    : $"Details were searched on the web {why.Stored?.DetailsChecked ?? why.Stored?.WebChecked:yyyy-MM-dd}; again after {(why.Stored is { } st ? RenewalRules.ConfirmedWait(st, now) : RenewalRules.ConfirmedRecheckDays)} days or a TMDB change.");
            return why;
        }

        var last = lastSeason.Value;
        var old = RenewalRules.CarryOver(why.Stored, last + 1);
        if (!ReferenceEquals(old, why.Stored))
        {
            why.Notes.Add($"A multi-season order (through season {why.Stored!.SeasonTo}) also covers season {last + 1}: no search needed for it.");
        }

        var airing = tmdb?.NextSeason == last || upcoming.Contains(last);
        var target = old is not null && old.Season == (old.State == RenewalStatus.Cancelled ? last : last + 1);
        var reset = RenewalRules.ResetsWait(old, RenewalRules.TmdbState(tmdb), lastAired, airing);
        if (target && old!.SourceKind == "web" && old.Rules < RenewalStatus.CurrentRules && old.WebSources is { Count: > 0 } kept)
        {
            var again = RenewalRules.FromWeb(kept, last + 1, now, lastAired);
            why.Notes.Add($"Newer rules: the next run decides again from the stored sources, without searching: {again.State}.");
        }

        if (old?.WebChecked is not { } wc || !target || old.SourceKind == "tmdb" || (old.SourceKind == "web" && old.Rules < RenewalStatus.CurrentRules && old.WebSources is not { Count: > 0 })
            || (old.SourceKind == "web" && old.State == RenewalStatus.NotConfirmed && old.Rules < RenewalStatus.ResearchNotConfirmedBelow)
            || old.NeedsPremiereResearch)
        {
            why.NextWebCheck = now;
            why.Notes.Add("A web search is due on the next run (within the per-run limit).");
        }
        else
        {
            why.NextWebCheck = wc.AddDays(RenewalRules.CurrentWait(old, reset, FixedSettings.RenewalRecheckDays, now));
            why.Notes.Add(why.NextWebCheck <= now ? "A web search is due on the next run (within the per-run limit)." : "Waiting: the web was searched recently.");
        }

        return why;
    }

    /// <summary>
    /// The renewal check. With <paramref name="tmdbOnly"/> it makes no web searches and skips the
    /// revival watch: the quick pass the generate task runs on a fresh install, so the writer
    /// already knows which series were cancelled.
    /// </summary>
    /// <param name="only">Only these series (new ones, checked when they arrive); null for all.</param>
    public async Task RunAsync(RunProgress status, CancellationToken ct, bool tmdbOnly = false, IReadOnlyCollection<Guid>? only = null)
    {
        var cfg = Config;
        if (!cfg.RenewalCheckOn())
        {
            _logger.LogInformation("Media Insights: the renewal check is turned off");
            var off = _store.ReadState();
            if (off.OriginalSeriesStatus.Count > 0)
            {
                await RestoreRemainingAsync(new HashSet<Guid>(), off, status, ct).ConfigureAwait(false);
                _store.WriteState(off);
            }

            return;
        }

        try
        {
            await UiTextStartup.EnsureAllAsync(_languages, _uiText, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "Media Insights: could not write the fixed wording for the server's languages");
        }

        var now = DateTime.UtcNow;
        var series = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Series },
            Recursive = true,
            IsVirtualItem = false,
        }).OfType<Series>().ToList();
        var allSeries = series;
        if (only is not null)
        {
            series = series.Where(s => only.Contains(s.Id)).ToList();
        }

        var webLeft = tmdbOnly ? 0 : Math.Max(0, cfg.RenewalWebChecksPerRun);
        var webAllowed = webLeft;
        var ended = new List<(Series Series, TmdbShow? Tmdb, DateTime? LastAired)>();
        var counts = new Dictionary<string, int>();

        // First pass over every series (TMDB and library lookups) finds the eligible ones; the second
        // pass decides those, with the web where due. Revival watch last.
        var revivals = !tmdbOnly && only is null && cfg.RevivalWatch && !string.IsNullOrWhiteSpace(cfg.TmdbApiKey);
        if (!tmdbOnly && only is null && cfg.RevivalWatch && !revivals)
        {
            _logger.LogWarning("Media Insights: revival watch is on but needs a TMDB API key; skipped");
        }

        var eligible = new List<Prepared>();
        var state = _store.ReadState();

        // How TMDB says each series ended, kept for the "Cancelled too soon" tag. A failed lookup
        // keeps the earlier note; series gone from the library drop out.
        var inLibrary = allSeries.Select(s => s.Id.ToString("N")).ToHashSet();
        var ends = _store.ReadEnds().Where(e => inLibrary.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value);
        var writeStatus = cfg.WriteSeriesStatus;
        status.Plan(revivals ? 3 : 2, only is null ? null : series.Select(s => s.Name).ToList());
        status.Phase("screening", 0, 25, series.Count);
        status.Count(c => c.Series = series.Count);
        foreach (var show in series)
        {
            ct.ThrowIfCancellationRequested();
            status.Working(show.Name);
            try
            {
                var (prepared, endedShow, result) = await PrepareAsync(show, cfg, now, ends, ct).ConfigureAwait(false);
                if (prepared is not null)
                {
                    eligible.Add(prepared);
                }

                if (endedShow is { } e)
                {
                    ended.Add((show, e.Tmdb, e.LastAired));
                }

                if (prepared is null)
                {
                    // Decided in this pass (cancelled, ended or not active): its status is final for this run.
                    await SyncSeriesStatusAsync(show, endedShow is not null, state, writeStatus, status, ct).ConfigureAwait(false);
                }

                if (result is not null)
                {
                    counts[result.State] = counts.GetValueOrDefault(result.State) + 1;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogWarning(e, "Media Insights: renewal check failed for {Name}", show.Name);
                status.Count(c => c.Failed++);
            }

            status.Step();
        }

        _store.WriteEnds(ends);
        _types.KeepOnly(allSeries.Select(s => s.Id));
        _types.Save();
        var webPlanned = Math.Min(webLeft, eligible.Count(p => p.WebDue || p.DetailsDue));
        var webLimit = webLeft;
        status.Count(c => { c.WebPlanned = webPlanned; c.WebLimit = webLimit; });
        status.Phase("checking", 25, revivals ? 80 : 100, eligible.Count);
        // Series TMDB doesn't decide get the web searches first; details for TMDB's renewals after.
        foreach (var p in eligible.OrderBy(p => p.DetailsDue))
        {
            ct.ThrowIfCancellationRequested();
            status.Working(p.Series.Name);
            try
            {
                var (result, usedWeb) = await DecideAsync(p, cfg, now, webLeft > 0, ct).ConfigureAwait(false);
                await SyncSeriesStatusAsync(p.Series, false, state, writeStatus, status, ct).ConfigureAwait(false);
                status.Count(c => c.Checked++);
                if (usedWeb)
                {
                    webLeft--;
                    status.Count(c => c.WebSearches++);
                }

                if (result is not null)
                {
                    counts[result.State] = counts.GetValueOrDefault(result.State) + 1;
                }
            }
            catch (CostCapReachedException e)
            {
                _logger.LogWarning("Media Insights: renewal check stopped: {Reason}", e.Message);
                break;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogWarning(e, "Media Insights: renewal check failed for {Name}", p.Series.Name);
                status.Count(c => c.Failed++);
            }

            status.Step();
        }

        if (revivals)
        {
            status.Phase("revivals", 80, 100);
            try
            {
                await RevivalWatchAsync(ended, state, cfg, now, status, ct).ConfigureAwait(false);
            }
            catch (CostCapReachedException e)
            {
                _logger.LogWarning("Media Insights: revival watch skipped: {Reason}", e.Message);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogWarning(e, "Media Insights: revival watch failed");
            }
        }

        if (!writeStatus && only is null)
        {
            await RestoreRemainingAsync(series.Select(x => x.Id).ToHashSet(), state, status, ct).ConfigureAwait(false);
        }

        if (only is null)
        {
            state.LastRun = now;
        }

        _store.WriteState(state);
        status.Report(100);
        _logger.LogInformation(
            "Media Insights: renewal check{Quick} done: {Active} of {Count} shows active ({Counts}); {Web} of {Limit} available web checks used, {Waiting} waiting for a later run",
            tmdbOnly ? " (quick TMDB pass)" : string.Empty,
            eligible.Count,
            series.Count,
            string.Join(", ", counts.Select(c => $"{c.Key} {c.Value}")),
            webAllowed - webLeft,
            webAllowed,
            Math.Max(0, eligible.Count(p => p.WebDue) - (webAllowed - webLeft)));
    }

    /// <summary>Library seasons (number, premiere, last aired episode), and the seasons with episodes still to air.</summary>
    private (List<(int Number, DateTime? Premiere, DateTime? LastEpisode)> Seasons, HashSet<int> Upcoming) LibrarySeasons(Series series, DateTime now)
    {
        var episodes = _libraryManager.GetItemList(new InternalItemsQuery
        {
            AncestorIds = new[] { series.Id },
            IncludeItemTypes = new[] { BaseItemKind.Episode },
            Recursive = true,
        }).Where(e => e.ParentIndexNumber is > 0 && e.PremiereDate is not null).ToList();
        var seasons = episodes
            .GroupBy(e => e.ParentIndexNumber!.Value)
            .Select(g => (
                Number: g.Key,
                Premiere: (DateTime?)g.Min(e => e.PremiereDate!.Value),
                LastEpisode: g.Where(e => e.PremiereDate <= now).Select(e => e.PremiereDate).Max()))
            .OrderBy(s => s.Number)
            .ToList();
        var upcoming = episodes.Where(e => e.PremiereDate > now).Select(e => e.ParentIndexNumber!.Value).ToHashSet();
        return (seasons, upcoming);
    }

    /// <summary>What the first pass found out about one series that needs a decision.</summary>
    private sealed record Prepared(
        Series Series,
        RenewalStatus? Old,
        TmdbShow? Tmdb,
        int Last,
        DateTime? LastAired,
        bool Airing,
        List<(int Number, DateTime AirDate)> Premieres,
        RenewalStatus? FromTmdb,
        bool WebDue,
        string? TmdbState,
        bool ResetWait,
        bool DetailsDue);

    /// <summary>
    /// First pass for one series: TMDB and library lookups, clearly ended or not eligible series
    /// handled at once. Returns the series' data when it is eligible and still needs a decision.
    /// </summary>
    private async Task<(Prepared? Eligible, (TmdbShow? Tmdb, DateTime? LastAired)? Ended, RenewalStatus? Result)> PrepareAsync(
        Series series, PluginConfiguration cfg, DateTime now, Dictionary<string, SeriesEnd> ends, CancellationToken ct)
    {
        var old = _store.Read(series.Id);
        var (library, upcoming) = LibrarySeasons(series, now);
        TmdbShow? tmdb = null;
        if (!string.IsNullOrWhiteSpace(cfg.TmdbApiKey) && series.GetProviderId(MetadataProvider.Tmdb) is { Length: > 0 } tmdbId)
        {
            tmdb = await _sources.TmdbShowAsync(tmdbId, cfg.TmdbApiKey, ct).ConfigureAwait(false);
            if (tmdb is not null)
            {
                var key = series.Id.ToString("N");
                _types.Record(series.Id, tmdb.Type, now); // served as seriesType
                if (SeriesEnd.From(tmdb, now) is { } end)
                {
                    ends[key] = end;
                }
                else
                {
                    ends.Remove(key);
                }
            }
        }

        var (lastSeason, lastAired) = RenewalRules.LastAired(tmdb, library, now);
        var jellyfinEnded = series.Status == SeriesStatus.Ended;
        var continuing = series.Status == SeriesStatus.Continuing;

        // Clearly ended (TMDB Ended or Canceled, a miniseries, or Jellyfin "Ended"): no check for
        // upcoming seasons. A recent TMDB cancellation is still worth a line.
        if (jellyfinEnded || (tmdb?.ClearlyEnded ?? false))
        {
            if (tmdb?.Status == "Canceled" && lastAired is { } la && la.AddMonths(Math.Max(1, FixedSettings.RenewalQualifyMonths)) >= now)
            {
                var cancelled = new RenewalStatus { State = RenewalStatus.Cancelled, Season = lastSeason, SourceKind = "tmdb", SourceName = "TMDB", SourceField = "status", Source = TmdbUrl(series), LastAired = lastAired };
                return (null, null, Save(series, old, cancelled, now));
            }

            if (old?.State != RenewalStatus.Revival)
            {
                _store.Delete(series.Id);
                old = null;
            }

            return (null, (tmdb, lastAired), old);
        }

        if (!RenewalRules.Qualifies(jellyfinEnded, continuing, tmdb, lastAired, now, FixedSettings.RenewalQualifyMonths) || lastSeason is not { } last)
        {
            if (old is not null)
            {
                _store.Delete(series.Id);
            }

            return (null, null, null);
        }

        var airing = tmdb?.NextSeason == last || upcoming.Contains(last);
        // Season premieres from TMDB, plus the library's for seasons TMDB doesn't date.
        var tmdbPremieres = tmdb?.Seasons.Where(s => s.AirDate is { } d && d <= now).Select(s => (s.Number, s.AirDate!.Value)).ToList() ?? new();
        var premieres = tmdbPremieres
            .Concat(library.Where(s => s.Premiere is { } d && d <= now && tmdbPremieres.All(t => t.Number != s.Number)).Select(s => (s.Number, s.Premiere!.Value)))
            .OrderBy(s => s.Number)
            .ToList();

        RenewalStatus? fromTmdb = tmdb is null ? null : RenewalRules.FromTmdb(tmdb, now, RenewalRules.LibraryLastSeason(library, now));
        if (fromTmdb is not null)
        {
            // A renewal links to TMDB's page of that season, not the show's.
            fromTmdb.Source = RenewalRules.TmdbSeasonUrl(TmdbUrl(series), fromTmdb.Season);
        }

        // A multi-season order also covers the season after the one that just aired.
        old = RenewalRules.CarryOver(old, last + 1);

        // A cancellation names the last season, everything else the next one.
        var target = old is not null && old.Season == (old.State == RenewalStatus.Cancelled ? last : last + 1);
        var tmdbState = RenewalRules.TmdbState(tmdb);
        var reset = RenewalRules.ResetsWait(old, tmdbState, lastAired, airing);
        var webDue = fromTmdb is null && (old?.WebChecked is not { } wc
            || !target
            || (old.SourceKind == "web" && old.Rules < RenewalStatus.CurrentRules && old.WebSources is not { Count: > 0 })
            || (old.SourceKind == "web" && old.State == RenewalStatus.NotConfirmed && old.Rules < RenewalStatus.ResearchNotConfirmedBelow)
            || old.NeedsPremiereResearch
            || wc.AddDays(RenewalRules.CurrentWait(old, reset, FixedSettings.RenewalRecheckDays, now)) <= now
            || old.SourceKind == "tmdb"); // TMDB said renewed before and no longer does: ask the web
        // A season TMDB confirmed: one web search now and then for what TMDB doesn't know.
        var detailsDue = fromTmdb is not null && RenewalRules.DetailsDue(fromTmdb, old, reset, now);
        return (new Prepared(series, old, tmdb, last, lastAired, airing, premieres, fromTmdb, webDue, tmdbState, reset, detailsDue), null, null);
    }

    /// <summary>Second pass for one eligible series: the TMDB answer, or the web when due and allowed.</summary>
    private async Task<(RenewalStatus? Status, bool UsedWeb)> DecideAsync(Prepared p, PluginConfiguration cfg, DateTime now, bool mayUseWeb, CancellationToken ct)
    {
        var (series, old, _, last, lastAired, airing, premieres, status, due, tmdbState, reset, detailsDue) = p;
        var usedWeb = false;
        if (status is null)
        {
            var sameTarget = old is not null && old.Season == (old.State == RenewalStatus.Cancelled ? last : last + 1);
            if (due && mayUseWeb)
            {
                status = await WebAsync(series, last + 1, lastAired, cfg, now, "check", ct).ConfigureAwait(false);
                status.WebChecked = now;
                status.Rules = RenewalStatus.CurrentRules;
                status.Model = FixedSettings.RenewalModel;
                status.WebWaitDays = RenewalRules.NextWait(old, status, reset, FixedSettings.RenewalRecheckDays, now);
                status.NextWebCheck = now.AddDays(status.WebWaitDays.Value);
                usedWeb = true;
            }
            else if (sameTarget && old!.SourceKind == "web" && old.Rules < RenewalStatus.CurrentRules && old.WebSources is { Count: > 0 } kept)
            {
                // Newer rules: decide again from the sources the last search found, without searching.
                status = RenewalRules.FromWeb(kept, last + 1, now, lastAired);
                status.WebSources = kept;
                status.WebChecked = old.WebChecked;
                status.Rules = old.NeedsPremiereResearch ? old.Rules : RenewalStatus.CurrentRules; // the search still runs when a slot is free
                status.Model = old.Model;
                status.WebWaitDays = RenewalRules.NextWait(null, status, reset, FixedSettings.RenewalRecheckDays, now);
                status.NextWebCheck = status.WebChecked?.AddDays(status.WebWaitDays.Value);
            }
            else if (sameTarget)
            {
                status = old!; // not due yet: keep what the web said last time
                status.WebWaitDays = RenewalRules.CurrentWait(status, reset, FixedSettings.RenewalRecheckDays, now);
                status.NextWebCheck = status.WebChecked?.AddDays(status.WebWaitDays.Value);
            }
            else
            {
                return (null, false); // waits for a web check slot in a later run
            }
        }
        else
        {
            // TMDB decides the renewal; details found on the web earlier still hold, and when due
            // one search adds the final-season flag, filming and premiere TMDB doesn't have.
            status = RenewalRules.KeepWebDetails(status, old);
            if (detailsDue && mayUseWeb && status.Season is { } season)
            {
                var web = await WebAsync(series, season, lastAired, cfg, now, "details", ct).ConfigureAwait(false);
                status = RenewalRules.AddWebDetails(status, web, now);
                status.Model = FixedSettings.RenewalModel;
                usedWeb = true;
            }
        }

        if (p.FromTmdb is not null && old is { State: RenewalStatus.Renewed, SeasonTo: { } to } && old.Season == status.Season && status.State == RenewalStatus.Renewed)
        {
            // TMDB knows the next season; the web knew the order goes further.
            status.SeasonTo = to;
            status.FinalOrder = old.FinalOrder;
        }

        if (status.State is RenewalStatus.Renewed or RenewalStatus.FinalSeason && status.Season is { } next)
        {
            // Only a year announced: give it the usual month. Nothing announced: estimate, from the
            // start of filming when a source gives it, else from earlier seasons' premieres.
            if (RenewalRules.PremiereLevel(status.Premiere) == 1
                && (RenewalRules.EstimateFromFilming(status.FilmingStart, now, int.Parse(status.Premiere!, CultureInfo.InvariantCulture), status.FilmingEnd)
                    ?? RenewalRules.Estimate(premieres, next, now, int.Parse(status.Premiere!, CultureInfo.InvariantCulture))) is { } inYear)
            {
                status.Premiere = inYear;
                status.PremiereLevel = "estimated";
            }
            else if (status.Premiere is null
                && (RenewalRules.EstimateFromFilming(status.FilmingStart, now, null, status.FilmingEnd) ?? RenewalRules.Estimate(premieres, next, now)) is { } guess)
            {
                status.Premiere = guess;
                status.PremiereLevel = "estimated";
                status.PremiereSource = null;
            }
        }

        status.Airing = airing;
        status.LastAired = lastAired;
        status.TmdbState = tmdbState;
        return (Save(series, old, status, now), usedWeb);
    }

    /// <summary>
    /// With WriteSeriesStatus on, writes one series' renewal result into Jellyfin's own status
    /// field, keeping the original; otherwise puts the original back if the plugin changed it.
    /// Jellyfin has no lock for this field: a normal metadata refresh keeps it, a full replace
    /// overwrites it until the next run writes it again. Each change is logged and shown live.
    /// </summary>
    private async Task SyncSeriesStatusAsync(Series show, bool clearlyEnded, RenewalState state, bool write, RunProgress? progress, CancellationToken ct)
    {
        var key = show.Id.ToString("N");
        string text;
        var target = write ? RenewalRules.SeriesStatusFor(_store.Read(show.Id), clearlyEnded) : null;
        if (target is { } t)
        {
            if (show.Status == t)
            {
                return;
            }

            state.OriginalSeriesStatus.TryAdd(key, show.Status?.ToString() ?? string.Empty);
            show.Status = t;
            text = $"{show.Name} to {t}";
            progress?.Count(c => { if (t == SeriesStatus.Ended) { c.StatusToEnded++; } else { c.StatusToContinuing++; } });
        }
        else if (state.OriginalSeriesStatus.Remove(key, out var original))
        {
            show.Status = Enum.TryParse<SeriesStatus>(original, out var o) ? o : null;
            text = $"{show.Name} put back to {(original.Length == 0 ? "no status" : original)}";
            progress?.Count(c => c.StatusRestored++);
        }
        else
        {
            return;
        }

        _store.WriteState(state); // the original is safe on disk before the item changes
        await _libraryManager.UpdateItemAsync(show, show.GetParent(), ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
        _logger.LogInformation("Media Insights: show status: {Change}", text);
        progress?.Count(c => c.LastStatusChange = text);
    }

    /// <summary>Puts back the original status of series the run didn't reach (removed from the library list, or the check turned off).</summary>
    private async Task RestoreRemainingAsync(HashSet<Guid> seen, RenewalState state, RunProgress? progress, CancellationToken ct)
    {
        foreach (var key in state.OriginalSeriesStatus.Keys.ToList())
        {
            if (Guid.TryParse(key, out var id) && !seen.Contains(id) && _libraryManager.GetItemById(id) is Series show)
            {
                await SyncSeriesStatusAsync(show, false, state, false, progress, ct).ConfigureAwait(false);
            }
        }
    }

    private static string? TmdbUrl(BaseItem series) =>
        series.GetProviderId(MetadataProvider.Tmdb) is { Length: > 0 } id ? $"https://www.themoviedb.org/tv/{id}" : null;

    private RenewalStatus Save(Series series, RenewalStatus? old, RenewalStatus status, DateTime now)
    {
        status.Title = series.Name;
        status.Checked = now;
        status.WebChecked ??= old?.WebChecked;
        status.Changed = status.SameNews(old) ? old!.Changed : now;
        _store.Write(series.Id, status);
        return status;
    }

    private async Task<RenewalStatus> WebAsync(Series series, int nextSeason, DateTime? lastAired, PluginConfiguration cfg, DateTime now, string kind, CancellationToken ct)
    {
        var request = RenewalPrompts.CheckRequest(series.Name, series.ProductionYear, series.Studios?.FirstOrDefault(), nextSeason, lastAired, now, cfg);
        Anthropic.Models.Messages.Message resp;
        var rounds = new List<Anthropic.Models.Messages.Message>();
        using (UsageLog.ForItem(series))
        {
            resp = await _writer.SendAsync(request, cfg, ct, "renewal", rounds).ConfigureAwait(false);
        }

        var sources = RenewalPrompts.ParseCheck(resp);
        var status = RenewalRules.FromWeb(sources, nextSeason, now, lastAired);
        status.WebSources = sources;
        LogSearches(series, nextSeason, lastAired, now, kind, rounds, sources);
        _logger.LogInformation(
            "Media Insights: {Name} season {Season}: {State} ({Count} sources, {Counted} from network or trade press, {Dated} of them dated)",
            series.Name,
            nextSeason,
            status.State,
            sources.Count,
            sources.Count(s => s.Kind is "network" or "trade"),
            sources.Count(s => s.Kind is "network" or "trade" && TmdbShow.Date(s.Date) is not null));
        if (sources.Count == 0)
        {
            _logger.LogInformation(
                "Media Insights: {Name}: no sources in the answer ({Searches} searches, stop {Stop}): {Answer}",
                series.Name,
                resp.Usage.ServerToolUse?.WebSearchRequests ?? 0,
                resp.StopReason?.ToString(),
                RenewalPrompts.RawAnswer(resp));
        }

        return status;
    }

    /// <summary>Notes in searches.jsonl what each search of a check found and after which one the outcome was settled.</summary>
    private void LogSearches(Series series, int season, DateTime? lastAired, DateTime now, string kind, List<Anthropic.Models.Messages.Message> rounds, List<RenewalSource> sources)
    {
        try
        {
            var trace = SearchTrace.Build(rounds.SelectMany(SearchTrace.Steps).ToList(), sources, found => RenewalRules.Outcome(RenewalRules.FromWeb(found, season, now, lastAired)));
            trace.Time = now;
            trace.Title = UsageLog.TitleOf(series);
            trace.Kind = kind;
            trace.Season = season;
            _store.AppendSearch(trace);
            _logger.LogInformation(
                "Media Insights: {Name}: {Kind} used {Used} searches, outcome settled after {DecidedAt}: {Outcome}",
                series.Name, kind, trace.Used, trace.DecidedAt, trace.Outcome);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Media Insights: could not log the searches for {Name}: {Error}", series.Name, ex.Message);
        }
    }

    /// <summary>
    /// Ended series: TMDB changes since the last run (a new season added to the same entry),
    /// and once a week new TMDB entries with the same title plus one news search, matched in code.
    /// </summary>
    private async Task RevivalWatchAsync(List<(Series Series, TmdbShow? Tmdb, DateTime? LastAired)> ended, RenewalState state, PluginConfiguration cfg, DateTime now, RunProgress status, CancellationToken ct)
    {
        var found = 0;
        var byTmdb = ended
            .Select(e => (e.Series, e.LastAired, Id: e.Series.GetProviderId(MetadataProvider.Tmdb)))
            .Where(e => e.Id is { Length: > 0 })
            .GroupBy(e => e.Id!)
            .ToDictionary(g => g.Key, g => g.First());
        status.Count(c => c.Ended = ended.Count);

        // 1. Same TMDB entry got a new season or a next episode.
        var since = state.LastChanges ?? now.AddDays(-1);
        var changed = await _sources.TmdbChangedTvAsync(since, cfg.TmdbApiKey, ct).ConfigureAwait(false);
        state.LastChanges = now;
        foreach (var id in changed.Where(byTmdb.ContainsKey))
        {
            var (s, lastAired, _) = byTmdb[id];
            if (await _sources.TmdbShowAsync(id, cfg.TmdbApiKey, ct).ConfigureAwait(false) is { } show
                && RenewalRules.FromTmdb(show, now) is { } onTmdb)
            {
                onTmdb.State = RenewalStatus.Revival;
                onTmdb.Source = $"https://www.themoviedb.org/tv/{id}";
                onTmdb.LastAired = lastAired;
                Save(s, _store.Read(s.Id), onTmdb, now);
                found++;
                _logger.LogInformation("Media Insights: revival found on TMDB for {Name}", s.Name);
            }
        }

        var changedCount = changed.Count(byTmdb.ContainsKey);
        if (state.LastRevivalSearch is { } last && last.AddDays(7) > now)
        {
            status.Count(c => { c.Revivals = found; c.NextRevivalSearch = last.AddDays(7); });
            _logger.LogInformation(
                "Media Insights: revival watch: {Ended} ended shows ({WithTmdb} with a TMDB id), {Changed} changed on TMDB, {Found} revivals found; title search and news search next on {Next:yyyy-MM-dd}",
                ended.Count, byTmdb.Count, changedCount, found, last.AddDays(7));
            return;
        }

        // 2. A new TMDB entry with the same title (e.g. a continuation under its own entry).
        status.Phase("revivals", 80, 95, byTmdb.Count);
        foreach (var (s, lastAired, id) in byTmdb.Values)
        {
            ct.ThrowIfCancellationRequested();
            status.Working(s.Name);
            status.Step();
            if (_store.Read(s.Id)?.State == RenewalStatus.Revival)
            {
                continue;
            }

            status.Count(c => c.RevivalLookups++);

            var hits = await _sources.TmdbSearchTvAsync(s.Name, cfg.TmdbApiKey, ct).ConfigureAwait(false);
            var hit = hits.FirstOrDefault(h => h.Id != id
                && Insights.SameTitle(h.Name, s.Name)
                && h.FirstAired > (lastAired ?? now.AddYears(-1))
                && h.FirstAired > now.AddMonths(-12));
            if (hit.Id is not null)
            {
                var revival = new RenewalStatus
                {
                    State = RenewalStatus.Revival,
                    RevivalTitle = hit.Name,
                    RevivalYear = hit.FirstAired?.Year,
                    SourceKind = "tmdb",
                    SourceName = "TMDB",
                    Source = $"https://www.themoviedb.org/tv/{hit.Id}",
                    LastAired = lastAired,
                };
                if (hit.FirstAired is { } fa && fa > now)
                {
                    revival.Premiere = fa.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    revival.PremiereLevel = "exact";
                    revival.PremiereSource = revival.Source;
                }

                Save(s, _store.Read(s.Id), revival, now);
                found++;
                _logger.LogInformation("Media Insights: possible revival of {Name}: {Hit} on TMDB", s.Name, hit.Name);
            }
        }

        // 3. One news search a week, matched to the library's ended series in code.
        status.Phase("revivalNews", 95, 100);
        var request = RenewalPrompts.RevivalNewsRequest(state.LastRevivalSearch ?? now.AddDays(-7), now, cfg);
        var resp = await _writer.SendAsync(request, cfg, ct, "revival").ConfigureAwait(false);
        state.LastRevivalSearch = now;
        foreach (var (title, src) in RenewalPrompts.ParseRevivals(resp))
        {
            if (src.Kind is not ("network" or "trade") || (TmdbShow.Date(src.Date) ?? RenewalPrompts.DateFromUrl(src.Url)) is null || src.Says != "revival")
            {
                continue;
            }

            foreach (var (s, _, lastAired) in ended.Where(e => Insights.SameTitle(e.Series.Name, title) || Insights.SameTitle(e.Series.OriginalTitle, title)))
            {
                var revival = new RenewalStatus
                {
                    State = RenewalStatus.Revival,
                    SourceKind = "web",
                    Source = src.Url,
                    SourceName = src.Publisher,
                    SourceDate = src.Date,
                    LastAired = lastAired,
                    Model = FixedSettings.RenewalModel,
                    WebChecked = now,
                };
                if (RenewalRules.PremiereLevel(src.Premiere) > 0)
                {
                    revival.Premiere = src.Premiere;
                    revival.PremiereLevel = RenewalRules.PremiereLevel(src.Premiere) == RenewalRules.Exact ? "exact" : "window";
                    revival.PremiereSource = src.Url;
                }

                Save(s, _store.Read(s.Id), revival, now);
                found++;
                _logger.LogInformation("Media Insights: revival of {Name} announced ({Url})", s.Name, src.Url);
            }
        }

        status.Count(c => { c.Revivals = found; c.NextRevivalSearch = now.AddDays(7); });
        _logger.LogInformation(
            "Media Insights: revival watch: {Ended} ended shows ({WithTmdb} with a TMDB id), {Changed} changed on TMDB, {Looked} looked up by title, news searched; {Found} revivals found",
            ended.Count, byTmdb.Count, changedCount, byTmdb.Count, found);
    }
}

/// <summary>Why a series is or isn't checked; see <see cref="RenewalChecker.ExplainAsync"/>.</summary>
public class RenewalExplanation
{
    [System.Text.Json.Serialization.JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>active, inactive or ended.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("result")]
    public string? Result { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("notes")]
    public List<string> Notes { get; set; } = new();

    [System.Text.Json.Serialization.JsonPropertyName("jellyfinStatus")]
    public string? JellyfinStatus { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("tmdbId")]
    public string? TmdbId { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("tmdbStatus")]
    public string? TmdbStatus { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("tmdbType")]
    public string? TmdbType { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("tmdbSeasons")]
    public List<int>? TmdbSeasons { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("tmdbNextSeason")]
    public int? TmdbNextSeason { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("librarySeasons")]
    public List<int>? LibrarySeasons { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("lastSeason")]
    public int? LastSeason { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("lastAired")]
    public DateTime? LastAired { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("nextWebCheck")]
    public DateTime? NextWebCheck { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("stored")]
    public RenewalStatus? Stored { get; set; }
}
