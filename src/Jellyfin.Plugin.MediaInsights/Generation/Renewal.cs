using MediaBrowser.Model.Entities;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// Whether a series comes back: renewed (with a premiere date when known),
/// final season, cancelled, not yet confirmed, or revived after it ended.
/// Every result keeps where it was found.
/// </summary>
public class RenewalStatus
{
    public const string Renewed = "renewed";
    public const string FinalSeason = "finalSeason";
    public const string Cancelled = "cancelled";
    public const string NotConfirmed = "notConfirmed";
    public const string Revival = "revival";

    /// <summary>Raised when the web rules change, so earlier web results are searched again.</summary>
    public const int CurrentRules = 9; // 9: filming end, furthest production stage (1.8.5.2); 8: announced parts of a year ("midseason 2027" = early 2027) (1.8.5.1); 7: dates from URLs, orders "through season N" (1.8.4.1); 4: the whole answer is read after web searches (1.7.1.0); 5: studios count, corroborated sources (1.7.7.0); 6: multi-season orders (1.8.4.0)

    /// <summary>"Not yet confirmed" results decided under older rules than this are searched again (the old search could not see multi-season orders).</summary>
    public const int ResearchNotConfirmedBelow = 6;

    /// <summary>
    /// Confirmed results from rules older than this whose sources gave only a premiere year are
    /// searched again: earlier searches did not ask for an announced part of the year.
    /// </summary>
    public const int ResearchYearOnlyBelow = 8;

    /// <summary>A confirmed web result whose sources named only the premiere year, from rules before <see cref="ResearchYearOnlyBelow"/>.</summary>
    [JsonIgnore]
    public bool NeedsPremiereResearch =>
        SourceKind == "web" && State is Renewed or FinalSeason && Rules < ResearchYearOnlyBelow
        && WebSources is { Count: > 0 } ws
        && ws.Any(w => RenewalRules.PremiereLevel(w.Premiere) == 1) && ws.All(w => RenewalRules.PremiereLevel(w.Premiere) <= 1);

    /// <summary>The rules version of the last web search.</summary>
    [JsonPropertyName("rules")]
    public int Rules { get; set; }

    /// <summary>renewed, finalSeason, cancelled, notConfirmed or revival.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = NotConfirmed;

    /// <summary>The season the status is about: the next one, or for a cancellation the last one.</summary>
    [JsonPropertyName("season")]
    public int? Season { get; set; }

    /// <summary>For an order of several seasons: the last season it covers (e.g. 19 for seasons 17 to 19).</summary>
    [JsonPropertyName("seasonTo")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SeasonTo { get; set; }

    /// <summary>The multi-season order was announced as the last one: its last season is the final season.</summary>
    [JsonPropertyName("finalOrder")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FinalOrder { get; set; }

    /// <summary>"2027-01-12", "2027-06" or "2027".</summary>
    [JsonPropertyName("premiere")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Premiere { get; set; }

    /// <summary>exact (a day), window (a month or year announced) or estimated (from earlier seasons); null when none.</summary>
    [JsonPropertyName("premiereLevel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PremiereLevel { get; set; }

    /// <summary>Where the premiere date or window was found (a URL, or a TMDB field); null for an estimate.</summary>
    [JsonPropertyName("premiereSource")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PremiereSource { get; set; }

    /// <summary>Production status as a sourced fact, e.g. "Filming 2027".</summary>
    [JsonPropertyName("production")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Production { get; set; }

    /// <summary>in_development, writing, filming, post_production or wrapped.</summary>
    [JsonPropertyName("productionStage")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProductionStage { get; set; }

    /// <summary>The year the production status is about (e.g. filming in 2027).</summary>
    [JsonPropertyName("productionYear")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ProductionYear { get; set; }

    /// <summary>The month filming started ("2026-06"), from a source's filming date or the date of a report that filming began.</summary>
    [JsonPropertyName("filmingStart")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FilmingStart { get; set; }

    /// <summary>The month filming wrapped ("2026-09"), from a source's wrap or post-production date.</summary>
    [JsonPropertyName("filmingEnd")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FilmingEnd { get; set; }

    [JsonPropertyName("productionSource")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProductionSource { get; set; }

    /// <summary>
    /// For TMDB results, the field that decided it: next_episode_to_air, seasons or status.
    /// </summary>
    [JsonPropertyName("sourceField")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceField { get; set; }

    /// <summary>Where the status was found: the article's URL, or the series' TMDB page.</summary>
    [JsonPropertyName("source")]
    public string? Source { get; set; }

    /// <summary>Who published the source, e.g. "Deadline" or "TMDB".</summary>
    [JsonPropertyName("sourceName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceName { get; set; }

    /// <summary>tmdb or web.</summary>
    [JsonPropertyName("sourceKind")]
    public string? SourceKind { get; set; }

    /// <summary>Publication date of the web source.</summary>
    [JsonPropertyName("sourceDate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceDate { get; set; }

    /// <summary>Air date of the last aired episode (the latest finale), used to hide "not yet confirmed".</summary>
    [JsonPropertyName("lastAired")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LastAired { get; set; }

    /// <summary>A season is airing right now (its finale is still ahead).</summary>
    [JsonPropertyName("airing")]
    public bool Airing { get; set; }

    /// <summary>For a revival under a new title or TMDB entry: its title and first year.</summary>
    [JsonPropertyName("revivalTitle")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RevivalTitle { get; set; }

    [JsonPropertyName("revivalYear")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RevivalYear { get; set; }

    /// <summary>
    /// When the status last changed in a way a viewer would notice (state, season, premiere
    /// date or how exact it is, production status, revival title). Apps can flag news with it.
    /// </summary>
    [JsonPropertyName("changed")]
    public DateTime Changed { get; set; }

    /// <summary>Whether <paramref name="other"/> tells a viewer the same thing.</summary>
    public bool SameNews(RenewalStatus? other) =>
        other is not null
        && other.State == State
        && other.Season == Season
        && other.SeasonTo == SeasonTo
        && other.FinalOrder == FinalOrder
        && other.Premiere == Premiere
        && other.PremiereLevel == PremiereLevel
        && other.Production == Production
        && other.ProductionStage == ProductionStage
        && other.ProductionYear == ProductionYear
        && other.FilmingStart == FilmingStart
        && other.FilmingEnd == FilmingEnd
        && other.RevivalTitle == RevivalTitle
        && other.RevivalYear == RevivalYear;

    /// <summary>
    /// What the last web search found, every source with what it said, including the ones
    /// the rules didn't count, so a result can be checked by hand.
    /// </summary>
    [JsonPropertyName("webSources")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<RenewalSource>? WebSources { get; set; }

    /// <summary>When the series was last checked (TMDB, or the web when TMDB didn't decide).</summary>
    [JsonPropertyName("checked")]
    public DateTime Checked { get; set; }

    /// <summary>When the web was last searched (null: never).</summary>
    [JsonPropertyName("webChecked")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? WebChecked { get; set; }

    /// <summary>
    /// Days between web searches for this series right now: doubles while searches find nothing
    /// new for a "not yet confirmed" series (up to four times the recheck setting), back to the
    /// setting when TMDB changes or a season ends.
    /// </summary>
    [JsonPropertyName("webWaitDays")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? WebWaitDays { get; set; }

    /// <summary>When the web is searched next for this series (null: no web search planned).</summary>
    [JsonPropertyName("nextWebCheck")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? NextWebCheck { get; set; }

    /// <summary>What TMDB said at the last check (status, seasons, next episode), to notice changes.</summary>
    [JsonPropertyName("tmdbState")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TmdbState { get; set; }

    [JsonPropertyName("model")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }

    /// <summary>The series' title, so stored files are easy to tell apart.</summary>
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; set; }

    /// <summary>In an API answer: the language of <see cref="Line"/> ("en" when the asked one has no wording).</summary>
    [JsonPropertyName("lineLanguage")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LineLanguage { get; set; }

    /// <summary>In an API answer: the line in English and every language from the Languages setting.</summary>
    [JsonPropertyName("lines")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Lines { get; set; }

    /// <summary>
    /// For a season TMDB confirmed: when the web was last searched for its details (final season,
    /// filming, premiere). Searched again every 56 days, or 90 while the premiere is far off,
    /// until an exact premiere date is known, and on any TMDB change.
    /// </summary>
    [JsonPropertyName("detailsChecked")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? DetailsChecked { get; set; }

    /// <summary>The web page the added details came from (the renewal itself stays TMDB's).</summary>
    [JsonPropertyName("detailsSource")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DetailsSource { get; set; }

    [JsonPropertyName("detailsSourceName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DetailsSourceName { get; set; }

    /// <summary>In an API answer: "Sources" in the line's language, when the line has a details source too.</summary>
    [JsonPropertyName("sourcesLabel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourcesLabel { get; set; }

    /// <summary>In an API answer: "Source" in the line's language, for a source label under the line.</summary>
    [JsonPropertyName("sourceLabel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceLabel { get; set; }

    /// <summary>In an API answer: the line to show, or null when nothing should be shown.</summary>
    [JsonPropertyName("line")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Line { get; set; }

    /// <summary>Whether this status should be shown at <paramref name="now"/>.</summary>
    public bool IsVisible(DateTime now, int hideNotConfirmedMonths)
    {
        if (State != NotConfirmed)
        {
            return true;
        }

        // While a season is airing, "not yet confirmed" is noise; after the finale it
        // shows for a while, then goes away (checks keep running in the background).
        if (Airing || LastAired is not { } last)
        {
            return false;
        }

        return hideNotConfirmedMonths <= 0 || last.AddMonths(hideNotConfirmedMonths) > now;
    }

    /// <summary>"Season 4 confirmed · Filming 2027 · Estimated June 2028" and the like, in <paramref name="language"/>.</summary>
    public string BuildLine(string? language = "en")
    {
        var lang = RenewalText.Resolve(language);
        var t = UiTexts.Get(lang);
        var inv = CultureInfo.InvariantCulture;
        var parts = new List<string>();
        switch (State)
        {
            case Renewed when Season is { } from && SeasonTo is { } to && to > from:
                parts.Add(string.Format(inv, FinalOrder ? t.SeasonsConfirmedFinal : t.SeasonsConfirmed, from, to));
                break;
            case Renewed:
                parts.Add(Season is { } s ? string.Format(inv, t.SeasonConfirmed, s) : t.NewSeasonConfirmed);
                break;
            case FinalSeason:
                parts.Add(Season is { } f ? string.Format(inv, t.SeasonConfirmedFinal, f) : t.FinalSeasonConfirmed);
                break;
            case Cancelled:
                return Season is { } c ? string.Format(inv, t.CancelledAfter, c) : t.Cancelled;
            case Revival:
                parts.Add(t.RevivalConfirmed);
                if (RevivalTitle is { Length: > 0 } rt)
                {
                    parts.Add(RevivalYear is { } ry ? $"{rt} ({ry})" : rt);
                }

                break;
            default:
                return Season is { } n ? string.Format(inv, t.NotConfirmed, n) : t.NextNotConfirmed;
        }

        var confirmed = parts.Count;

        // Structured production status in any language; an older free-text one only in English.
        if ((RenewalText.Production(ProductionStage, ProductionYear, lang, FilmingStart, DateTime.UtcNow, FilmingEnd) ?? (lang == "en" ? Production : null)) is { Length: > 0 } p)
        {
            parts.Add(p);
        }

        if (RenewalText.Premiere(Premiere, PremiereLevel, lang) is { } when)
        {
            parts.Add(when);
        }

        // A line for several seasons says which season the details belong to:
        // "Seasons 17–19 confirmed · Season 17 estimated late 2027".
        if (State == Renewed && Season is { } first && SeasonTo > first && parts.Count > confirmed)
        {
            parts[confirmed] = string.Format(inv, t.SeasonDetail, first, RenewalText.LowerFirst(parts[confirmed], lang));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Fills <see cref="Line"/>, <see cref="LineLanguage"/> and <see cref="Lines"/> for an API answer.</summary>
    public RenewalStatus WithLines(string? wanted, IEnumerable<string> languages)
    {
        LineLanguage = RenewalText.Resolve(wanted);
        Line = BuildLine(LineLanguage);
        SourceLabel = UiTexts.Get(LineLanguage).Source;
        SourcesLabel = DetailsSource is { Length: > 0 } ? UiTexts.Get(LineLanguage).Sources : null;
        Lines = new[] { "en" }.Concat(languages).Select(RenewalText.Resolve).Distinct().ToDictionary(l => l, l => BuildLine(l));
        return this;
    }
}

/// <summary>What TMDB says about a series (tv/{id}).</summary>
public class TmdbShow
{
    public string? Status { get; set; }

    public string? Type { get; set; }

    public string? Name { get; set; }

    public int? LastSeason { get; set; }

    public DateTime? LastAirDate { get; set; }

    public int? NextSeason { get; set; }

    public int? NextEpisode { get; set; }

    public DateTime? NextAirDate { get; set; }

    /// <summary>Regular seasons (no specials): number, premiere date when TMDB has one, episode count.</summary>
    public List<(int Number, DateTime? AirDate, int Episodes)> Seasons { get; set; } = new();

    public static TmdbShow Parse(JsonNode data)
    {
        var show = new TmdbShow
        {
            Status = data["status"]?.ToString(),
            Type = data["type"]?.ToString(),
            Name = data["name"]?.ToString(),
        };
        if (data["last_episode_to_air"] is JsonObject last)
        {
            show.LastSeason = Int(last["season_number"]);
            show.LastAirDate = Date(last["air_date"]);
        }

        if (data["next_episode_to_air"] is JsonObject next)
        {
            show.NextSeason = Int(next["season_number"]);
            show.NextEpisode = Int(next["episode_number"]);
            show.NextAirDate = Date(next["air_date"]);
        }

        foreach (var s in data["seasons"]?.AsArray() ?? new JsonArray())
        {
            if (s is null || Int(s["season_number"]) is not { } n || n <= 0)
            {
                continue; // specials (season 0) never count
            }

            show.Seasons.Add((n, Date(s["air_date"]), Int(s["episode_count"]) ?? 0));
        }

        return show;
    }

    private static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    internal static DateTime? Date(JsonNode? n) =>
        DateTime.TryParseExact(n?.ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>TMDB says the show is over (Ended or Canceled), or it is a miniseries.</summary>
    public bool ClearlyEnded => Status is "Ended" or "Canceled" || Type == "Miniseries";
}

/// <summary>One web source as Claude reported it.</summary>
public class RenewalSource
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("publisher")]
    public string? Publisher { get; set; }

    /// <summary>yyyy-MM-dd; sources without a date don't count.</summary>
    [JsonPropertyName("date")]
    public string? Date { get; set; }

    /// <summary>network (the channel or streamer itself), trade (Deadline, Variety, THR, TVLine, Broadcast...) or other.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "other";

    /// <summary>renewed, final_season, cancelled or not_confirmed.</summary>
    [JsonPropertyName("says")]
    public string Says { get; set; } = "not_confirmed";

    /// <summary>The season number the source names.</summary>
    [JsonPropertyName("season")]
    public int? Season { get; set; }

    /// <summary>Is a special (Christmas special, film) rather than a season.</summary>
    [JsonPropertyName("special")]
    public bool Special { get; set; }

    /// <summary>"2027-01-12", "2027-06" or "2027".</summary>
    [JsonPropertyName("premiere")]
    public string? Premiere { get; set; }

    /// <summary>in_development, writing, filming, post_production or wrapped; null when the source says nothing.</summary>
    [JsonPropertyName("productionStage")]
    public string? ProductionStage { get; set; }

    [JsonPropertyName("productionYear")]
    public int? ProductionYear { get; set; }

    /// <summary>For an order of several seasons at once: the last season it covers.</summary>
    [JsonPropertyName("seasonTo")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SeasonTo { get; set; }

    /// <summary>When that stage started, as the source gives it ("2026-06" or "2026-06-23").</summary>
    [JsonPropertyName("productionDate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProductionDate { get; set; }

    /// <summary>The production status in English, e.g. "Filming 2027".</summary>
    [JsonIgnore]
    public string? Production => RenewalText.Production(ProductionStage, ProductionYear, "en");
}

/// <summary>The rules that decide a renewal status; no I/O, so they can be checked on their own.</summary>
public static class RenewalRules
{
    /// <summary>
    /// Last aired season and its date: the newer of what TMDB and the library say. TMDB can lag
    /// behind (a season missing there, or without dates); a season the library already has is
    /// never an upcoming one.
    /// </summary>
    public static (int? Season, DateTime? Date) LastAired(TmdbShow? tmdb, IReadOnlyList<(int Number, DateTime? Premiere, DateTime? LastEpisode)> library, DateTime now)
    {
        var aired = library.Where(s => s.Number > 0 && s.LastEpisode is { } d && d <= now).OrderBy(s => s.Number).LastOrDefault();
        var fromLibrary = aired.Number > 0 ? ((int?)aired.Number, aired.LastEpisode) : (null, null);
        if (tmdb?.LastSeason is not { } ts || (aired.Number > ts))
        {
            return fromLibrary;
        }

        var date = tmdb.LastAirDate;
        if (aired.Number == ts && aired.LastEpisode is { } ld && (date is null || ld > date))
        {
            date = ld;
        }

        return (ts, date);
    }

    /// <summary>Days between web searches for the details of a season TMDB confirmed.</summary>
    public const int DetailsRecheckDays = ConfirmedRecheckDays;

    /// <summary>
    /// Whether a season TMDB confirmed is due a web search for its details: not while TMDB has an
    /// exact premiere date; else the first time, after <see cref="DetailsRecheckDays"/> days, or
    /// when TMDB changed. A web result for the same season counts as the first search.
    /// </summary>
    public static bool DetailsDue(RenewalStatus tmdb, RenewalStatus? old, bool tmdbChanged, DateTime now)
    {
        if (tmdb.State != RenewalStatus.Renewed || tmdb.Season is null || PremiereLevel(tmdb.Premiere) == Exact)
        {
            return false;
        }

        if (old is null || old.Season != tmdb.Season || tmdbChanged)
        {
            return true;
        }

        var last = old.DetailsChecked ?? (old.SourceKind == "web" ? old.WebChecked : null);
        return last is not { } d || d.AddDays(ConfirmedWait(old, now)) <= now;
    }

    /// <summary>
    /// Adds what a web search found about a season TMDB confirmed: the final-season flag, the
    /// production status and filming dates, and the premiere when more precise than TMDB's. Only
    /// a web result that confirms the same season counts; the renewal itself stays TMDB's.
    /// </summary>
    public static RenewalStatus AddWebDetails(RenewalStatus tmdb, RenewalStatus web, DateTime now)
    {
        tmdb.DetailsChecked = now;
        tmdb.WebSources = web.WebSources;
        if (web.State is not (RenewalStatus.Renewed or RenewalStatus.FinalSeason) || web.Season != tmdb.Season)
        {
            return tmdb;
        }

        var added = false;
        if (web.State == RenewalStatus.FinalSeason)
        {
            tmdb.State = RenewalStatus.FinalSeason;
            added = true;
        }

        if (web.ProductionStage is { Length: > 0 } || web.FilmingStart is not null || web.FilmingEnd is not null)
        {
            tmdb.ProductionStage = web.ProductionStage;
            tmdb.ProductionYear = web.ProductionYear;
            tmdb.ProductionSource = web.ProductionSource;
            tmdb.FilmingStart = web.FilmingStart;
            tmdb.FilmingEnd = web.FilmingEnd;
            added = true;
        }

        if (PremiereLevel(web.Premiere) > PremiereLevel(tmdb.Premiere))
        {
            tmdb.Premiere = web.Premiere;
            tmdb.PremiereLevel = web.PremiereLevel;
            tmdb.PremiereSource = web.PremiereSource;
            added = true;
        }

        if (added)
        {
            tmdb.DetailsSource = web.Source;
            tmdb.DetailsSourceName = web.SourceName;
        }

        return tmdb;
    }

    /// <summary>Keeps the details an earlier web search added to the same TMDB-confirmed season.</summary>
    public static RenewalStatus KeepWebDetails(RenewalStatus tmdb, RenewalStatus? old)
    {
        if (old is null || old.Season != tmdb.Season || tmdb.State != RenewalStatus.Renewed)
        {
            return tmdb;
        }

        if (old.DetailsChecked is null)
        {
            // Before any details search: a production status found earlier still holds.
            if (old.ProductionStage is { Length: > 0 } && tmdb.ProductionStage is null)
            {
                tmdb.ProductionStage = old.ProductionStage;
                tmdb.ProductionYear = old.ProductionYear;
                tmdb.ProductionSource = old.ProductionSource;
                tmdb.FilmingStart = old.FilmingStart;
                tmdb.FilmingEnd = old.FilmingEnd;
            }

            return tmdb;
        }

        var web = new RenewalStatus
        {
            State = old.State == RenewalStatus.FinalSeason ? RenewalStatus.FinalSeason : RenewalStatus.Renewed,
            Season = old.Season,
            ProductionStage = old.ProductionStage,
            ProductionYear = old.ProductionYear,
            ProductionSource = old.ProductionSource,
            FilmingStart = old.FilmingStart,
            FilmingEnd = old.FilmingEnd,
            Premiere = old.PremiereLevel is "exact" or "window" ? old.Premiere : null,
            PremiereLevel = old.PremiereLevel is "exact" or "window" ? old.PremiereLevel : null,
            PremiereSource = old.PremiereSource,
            Source = old.DetailsSource,
            SourceName = old.DetailsSourceName,
            WebSources = old.WebSources,
        };
        var kept = AddWebDetails(tmdb, web, old.DetailsChecked.Value);
        if (old.DetailsSource is null)
        {
            kept.DetailsSource = null;
            kept.DetailsSourceName = null;
        }

        return kept;
    }

    /// <summary>"https://www.themoviedb.org/tv/1" and season 5 → ".../tv/1/season/5".</summary>
    public static string? TmdbSeasonUrl(string? showUrl, int? season) =>
        showUrl is { Length: > 0 } && season is > 0 ? $"{showUrl.TrimEnd('/')}/season/{season}" : showUrl;

    /// <summary>The last season with aired episodes in the library, or 0.</summary>
    public static int LibraryLastSeason(IReadOnlyList<(int Number, DateTime? Premiere, DateTime? LastEpisode)> library, DateTime now) =>
        library.Where(s => s.Number > 0 && s.LastEpisode is { } d && d <= now).Select(s => s.Number).DefaultIfEmpty(0).Max();

    /// <summary>What TMDB says about a series in one string, so a later check can tell whether anything changed.</summary>
    public static string? TmdbState(TmdbShow? tmdb) =>
        tmdb is null ? null : string.Join('|',
            tmdb.Status ?? string.Empty,
            tmdb.Seasons.Count.ToString(CultureInfo.InvariantCulture),
            tmdb.LastSeason?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            tmdb.NextSeason?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            tmdb.NextAirDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty);

    /// <summary>
    /// Whether the wait between web searches starts over: TMDB says something new, or a season
    /// ended (an episode aired after the last web search and the season isn't airing any more).
    /// </summary>
    public static bool ResetsWait(RenewalStatus? old, string? tmdbState, DateTime? lastAired, bool airing) =>
        old is not null
        && ((old.TmdbState is not null && tmdbState is not null && old.TmdbState != tmdbState)
            || (!airing && lastAired is { } aired && old.WebChecked is { } searched && aired > searched));

    /// <summary>Days between searches for a confirmed season while its premiere is near (or unknown).</summary>
    public const int ConfirmedRecheckDays = 56;

    /// <summary>Days between searches for a confirmed season whose premiere is far off, or already exact.</summary>
    public const int FarRecheckDays = 90;

    /// <summary>How close (months) a premiere must be for the nearer schedule.</summary>
    public const int NearPremiereMonths = 4;

    /// <summary>
    /// Wait after a search for a confirmed season: a premiere date only matters when it is near, so
    /// <see cref="ConfirmedRecheckDays"/> within <see cref="NearPremiereMonths"/> of the (estimated)
    /// premiere or when none is known, else <see cref="FarRecheckDays"/>. An exact date waits longest.
    /// </summary>
    public static int ConfirmedWait(RenewalStatus status, DateTime now)
    {
        if (PremiereLevel(status.Premiere) == Exact)
        {
            return FarRecheckDays;
        }

        var when = PremiereMonth(status.Premiere);
        return when is { } w && w > now.AddMonths(NearPremiereMonths) ? FarRecheckDays : ConfirmedRecheckDays;
    }

    /// <summary>The first day of a premiere's month (mid-year for a bare year, the part's month for early/mid/late).</summary>
    internal static DateTime? PremiereMonth(string? p) =>
        DateTime.TryParseExact(p, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
        : DateTime.TryParseExact(p, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m) ? m
        : PartOfYear(p) is { } part ? part
        : DateTime.TryParseExact(p, "yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var y) ? y.AddMonths(6)
        : null;

    /// <summary>The wait in days that applies before the next web search of <paramref name="old"/>.</summary>
    public static int CurrentWait(RenewalStatus old, bool reset, int recheckDays, DateTime? now = null)
    {
        var baseDays = Math.Max(1, recheckDays);
        if (old.State != RenewalStatus.NotConfirmed)
        {
            // A confirmed result: only the details can change. A TMDB change or a season ending
            // still brings the next search forward.
            return reset ? baseDays : ConfirmedWait(old, now ?? DateTime.UtcNow);
        }

        return reset ? baseDays : old.WebWaitDays ?? baseDays;
    }
    /// <summary>
    /// The wait in days after a web search gave <paramref name="status"/>. "Not yet confirmed"
    /// again with nothing new doubles the wait, up to four times the setting (14, 28, 56 days);
    /// anything new, or a TMDB change or finished season (<paramref name="reset"/>), starts at the
    /// setting. Every other result waits twice the setting, with no backoff.
    /// </summary>
    public static int NextWait(RenewalStatus? old, RenewalStatus status, bool reset, int recheckDays, DateTime? now = null)
    {
        var baseDays = Math.Max(1, recheckDays);
        if (status.State != RenewalStatus.NotConfirmed)
        {
            return ConfirmedWait(status, now ?? DateTime.UtcNow);
        }

        if (reset || old is null || old.State != RenewalStatus.NotConfirmed || !status.SameNews(old))
        {
            return baseDays;
        }

        return Math.Min((old.WebWaitDays ?? baseDays) * 2, baseDays * 4);
    }

    /// <summary>
    /// Whether to check a series at all: not clearly ended, and either still running
    /// (Jellyfin "Continuing") or last aired within <paramref name="qualifyMonths"/>.
    /// </summary>
    public static bool Qualifies(bool jellyfinEnded, bool jellyfinContinuing, TmdbShow? tmdb, DateTime? lastAired, DateTime now, int qualifyMonths)
    {
        if (jellyfinEnded || (tmdb?.ClearlyEnded ?? false))
        {
            return false;
        }

        if (jellyfinContinuing || (lastAired is { } d && d.AddMonths(Math.Max(1, qualifyMonths)) >= now))
        {
            return true;
        }

        // Shows with long gaps between seasons (two-year cycles, British series) are exactly the
        // ones with announced but unaired seasons: TMDB still listing them as returning keeps them
        // active for up to three years after the last episode.
        return tmdb?.Status is "Returning Series" or "In Production" or "Planned"
            && lastAired is { } last && last.AddMonths(Math.Max(36, qualifyMonths)) >= now;
    }

    /// <summary>
    /// The TMDB step: a next episode in a NEW season, or a regular season after the last
    /// aired one, means renewed. An upcoming episode of the current season (a finale)
    /// does not. Returns null when TMDB doesn't decide.
    /// </summary>
    public static RenewalStatus? FromTmdb(TmdbShow tmdb, DateTime now, int libraryLast = 0)
    {
        var last = tmdb.LastSeason ?? 0;
        if (last <= 0)
        {
            return null; // nothing aired yet: not a renewal question
        }

        // TMDB behind the library: a season that has already aired here is not upcoming.
        last = Math.Max(last, libraryLast);

        if (tmdb.NextSeason is { } ns && ns > last && ns > 0)
        {
            var status = new RenewalStatus { State = RenewalStatus.Renewed, Season = ns, SourceKind = "tmdb", SourceName = "TMDB", SourceField = "next_episode_to_air" };
            if (tmdb.NextAirDate is { } d && (tmdb.NextEpisode ?? 1) == 1)
            {
                status.Premiere = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                status.PremiereLevel = "exact";
                status.PremiereSource = "TMDB next_episode_to_air.air_date";
            }

            return status;
        }

        var future = tmdb.Seasons.Where(s => s.Number > last).OrderBy(s => s.Number).FirstOrDefault();
        if (future.Number > 0)
        {
            var status = new RenewalStatus { State = RenewalStatus.Renewed, Season = future.Number, SourceKind = "tmdb", SourceName = "TMDB", SourceField = "seasons" };
            if (future.AirDate is { } d && d > now)
            {
                status.Premiere = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                status.PremiereLevel = "exact";
                status.PremiereSource = "TMDB seasons.air_date";
            }

            return status;
        }

        return null;
    }

    /// <summary>
    /// The web step's rules, applied in code to what Claude found: only dated sources from
    /// the network or the trade press count; a renewal or final season counts only when the
    /// source names the next season number; specials never count; renewed against
    /// cancelled means not yet confirmed.
    /// </summary>
    /// <summary>What a web result says, in a few words, to compare results: "renewed 5 2027-late filming 2026-03".</summary>
    public static string Outcome(RenewalStatus r) =>
        string.Join(' ', new[]
        {
            r.State,
            r.Season is { } s ? (r.SeasonTo is { } to && to > s ? $"{s}-{to}" : s.ToString(CultureInfo.InvariantCulture)) : null,
            r.Premiere,
            r.FilmingStart is null && r.FilmingEnd is null ? null : $"filming {r.FilmingStart}/{r.FilmingEnd}",
            r.ProductionStage,
        }.Where(x => !string.IsNullOrEmpty(x)));

    public static RenewalStatus FromWeb(IReadOnlyList<RenewalSource> sources, int nextSeason, DateTime now, DateTime? lastAired)
    {
        var lastSeason = nextSeason - 1;
        var oldest = (lastAired ?? now).AddYears(-2);
        var usable = sources
            .Where(s => !s.Special && s.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            .Select(s => (Source: s, Date: TmdbShow.Date(s.Date) ?? RenewalPrompts.DateFromUrl(s.Url)))
            .Where(s => s.Date is not { } d || (d <= now.AddDays(1) && (d >= oldest || s.Source.SeasonTo >= nextSeason)))
            .ToList();
        bool Credible(RenewalSource s) => s.Kind is "network" or "trade" or "production";
        // A multi-season order (seasons 16 to 19) confirms every season in it; it was usually
        // announced well before, so it may be older than the last season's finale.
        bool Yes(RenewalSource s) => s.Says is "renewed" or "final_season"
            && (s.Season == nextSeason || ((s.Season ?? 0) < nextSeason && s.SeasonTo >= nextSeason));

        // Dated reports from the broadcaster, the studio or the trade press count on their own.
        var counted = usable.Where(s => Credible(s.Source) && s.Date is not null).ToList();

        // Dated reports of the same renewal from two or more other sites count together.
        // An undated credible report counts when a dated report from another site backs it.
        var datedYes = usable.Where(s => Yes(s.Source) && s.Date is not null).ToList();
        var otherSites = datedYes.Where(s => !Credible(s.Source)).Select(s => RenewalPrompts.Host(s.Source.Url)).Distinct().Count();
        if (otherSites >= 2)
        {
            counted.AddRange(datedYes.Where(s => !Credible(s.Source)));
        }

        foreach (var undated in usable.Where(s => Credible(s.Source) && s.Date is null && Yes(s.Source)).ToList())
        {
            var host = RenewalPrompts.Host(undated.Source.Url);
            if (datedYes.Where(d => RenewalPrompts.Host(d.Source.Url) != host).Select(d => d.Date).Max() is { } backed)
            {
                counted.Add((undated.Source, backed));
            }
        }

        var yes = counted.Where(s => Yes(s.Source)).ToList();
        var no = counted.Where(s => s.Source.Says == "cancelled" && (s.Source.Season is null || s.Source.Season == lastSeason || s.Source.Season == nextSeason)).ToList();

        // Not a conflict but a sequence: a pickup by another network well after a
        // cancellation, or a cancellation well after a renewal. Only overlapping reports conflict.
        if (yes.Count > 0 && no.Count > 0)
        {
            var gap = TimeSpan.FromDays(7);
            if (yes.Min(y => y.Date!.Value) > no.Max(n => n.Date!.Value) + gap)
            {
                no.Clear();
            }
            else if (no.Min(n => n.Date!.Value) > yes.Max(y => y.Date!.Value) + gap)
            {
                yes.Clear();
            }
        }
        if ((yes.Count == 0 && no.Count == 0) || (yes.Count > 0 && no.Count > 0))
        {
            return new RenewalStatus { State = RenewalStatus.NotConfirmed, Season = nextSeason, SourceKind = "web", Source = Best(counted.Select(c => c.Source).ToList())?.Url, SourceName = Best(counted.Select(c => c.Source).ToList())?.Publisher };
        }

        if (no.Count > 0)
        {
            var src = Best(no.Select(n => n.Source).ToList())!;
            return new RenewalStatus { State = RenewalStatus.Cancelled, Season = lastSeason > 0 ? lastSeason : null, SourceKind = "web", Source = src.Url, SourceName = src.Publisher, SourceDate = src.Date };
        }

        var all = yes.Select(y => y.Source).ToList();
        var main = Best(all)!;
        var status = new RenewalStatus
        {
            State = all.Any(s => s.Says == "final_season" && (s.SeasonTo ?? s.Season) == nextSeason) ? RenewalStatus.FinalSeason : RenewalStatus.Renewed,
            SeasonTo = all.Select(s => s.SeasonTo ?? 0).DefaultIfEmpty(0).Max() is var to && to > nextSeason ? to : null,
            FinalOrder = all.Any(s => s.Says == "final_season" && s.SeasonTo > nextSeason),
            Season = nextSeason,
            SourceKind = "web",
            Source = main.Url,
            SourceName = main.Publisher,
            SourceDate = main.Date ?? RenewalPrompts.DateFromUrl(main.Url)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };

        // The most precise premiere any counted source gives; ties go to the newest source.
        var premiere = all
            .Where(s => PremiereLevel(s.Premiere) > 0)
            .OrderByDescending(s => PremiereLevel(s.Premiere))
            .ThenByDescending(s => s.Date, StringComparer.Ordinal)
            .FirstOrDefault();
        if (premiere is not null)
        {
            status.Premiere = premiere.Premiere;
            status.PremiereLevel = PremiereLevel(premiere.Premiere) == Exact ? "exact" : "window";
            status.PremiereSource = premiere.Url;
        }

        // The furthest stage any counted source reports (a wrap beats an older "filming"), then the newest.
        var production = all.Where(s => s.Production is { Length: > 0 })
            .OrderByDescending(s => StageRank(s.ProductionStage))
            .ThenByDescending(s => s.Date, StringComparer.Ordinal)
            .FirstOrDefault();
        if (production is not null)
        {
            status.Production = production.Production;
            status.ProductionStage = production.ProductionStage;
            status.ProductionYear = production.ProductionYear;
            status.ProductionSource = production.Url;
        }

        status.FilmingStart = FilmingStart(all);
        status.FilmingEnd = FilmingEnd(all);

        return status;
    }

    /// <summary>Network over studio over trade press over others, then newest.</summary>
    private static RenewalSource? Best(List<RenewalSource> sources) =>
        sources
            .OrderByDescending(s => s.Kind switch { "network" => 3, "production" => 2, "trade" => 1, _ => 0 })
            .ThenByDescending(s => s.Date, StringComparer.Ordinal)
            .FirstOrDefault();

    /// <summary>3 for a day, 2 for a month, 1 for a year, 0 for nothing usable.</summary>
    internal static int PremiereLevel(string? p)
    {
        var inv = CultureInfo.InvariantCulture;
        if (string.IsNullOrWhiteSpace(p))
        {
            return 0;
        }

        if (DateTime.TryParseExact(p, "yyyy-MM-dd", inv, DateTimeStyles.None, out _))
        {
            return Exact;
        }

        if (DateTime.TryParseExact(p, "yyyy-MM", inv, DateTimeStyles.None, out _))
        {
            return 3;
        }

        if (PartOfYear(p) is not null)
        {
            return 2;
        }

        return DateTime.TryParseExact(p, "yyyy", inv, DateTimeStyles.None, out _) ? 1 : 0;
    }

    /// <summary>Premiere level of an exact date (see <see cref="PremiereLevel"/>).</summary>
    internal const int Exact = 4;

    /// <summary>"2027-early" → a date in that part of the year (February, June or October).</summary>
    internal static DateTime? PartOfYear(string? p)
    {
        var m = p is null ? null : System.Text.RegularExpressions.Regex.Match(p, @"^((?:19|20)\d\d)-(early|mid|late)$");
        if (m is not { Success: true })
        {
            return null;
        }

        var month = m.Groups[2].Value switch { "early" => 2, "mid" => 6, _ => 10 };
        return new DateTime(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), month, 1, 0, 0, 0, DateTimeKind.Utc);
    }

    /// <summary>
    /// A premiere as sources word it, made into one of the stored forms: "2027-01-12", "2027-01",
    /// "2027", or "2027-early/mid/late" for an announced part of the year. US slots map to a part:
    /// midseason, winter and spring are early, summer is mid, fall and autumn are late.
    /// </summary>
    internal static string? NormalizePremiere(string? p)
    {
        if (string.IsNullOrWhiteSpace(p))
        {
            return null;
        }

        var text = p.Trim().ToLowerInvariant();
        if (PremiereLevel(text) > 0)
        {
            return text;
        }

        var year = System.Text.RegularExpressions.Regex.Match(text, @"(?:19|20)\d\d");
        var part = System.Text.RegularExpressions.Regex.Match(text, @"mid-?season|early|mid|late|winter|spring|summer|fall|autumn");
        if (!year.Success)
        {
            return null;
        }

        if (!part.Success)
        {
            return year.Value;
        }

        var name = part.Value.Replace("-", string.Empty, StringComparison.Ordinal) switch
        {
            "midseason" or "winter" or "spring" or "early" => "early",
            "summer" or "mid" => "mid",
            _ => "late",
        };
        return year.Value + "-" + name;
    }

    /// <summary>
    /// The Jellyfin series status a renewal result stands for: Continuing for a confirmed
    /// season or revival, Ended for a cancellation or a series TMDB lists as ended, and null
    /// (leave Jellyfin's own) for "not yet confirmed" or no result.
    /// </summary>
    public static SeriesStatus? SeriesStatusFor(RenewalStatus? status, bool clearlyEnded) =>
        clearlyEnded && status?.State != RenewalStatus.Revival ? SeriesStatus.Ended
        : status?.State switch
        {
            RenewalStatus.Renewed or RenewalStatus.FinalSeason or RenewalStatus.Revival => SeriesStatus.Continuing,
            RenewalStatus.Cancelled => SeriesStatus.Ended,
            _ => null,
        };

    /// <summary>
    /// After a season of a multi-season order has aired, the same order covers the next one:
    /// "Seasons 17–19 confirmed" becomes "Seasons 18–19 confirmed", then "Season 19 confirmed"
    /// (or "Season 19 confirmed as final" for a final order), without a new search. The
    /// premiere and production details belonged to the earlier season and are dropped.
    /// </summary>
    public static RenewalStatus? CarryOver(RenewalStatus? old, int nextSeason)
    {
        if (old is not { State: RenewalStatus.Renewed, Season: { } from, SeasonTo: { } to } || from >= nextSeason || to < nextSeason)
        {
            return old;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<RenewalStatus>(System.Text.Json.JsonSerializer.Serialize(old))!;
        copy.Season = nextSeason;
        copy.SeasonTo = to > nextSeason ? to : null;
        copy.State = to == nextSeason && old.FinalOrder ? RenewalStatus.FinalSeason : RenewalStatus.Renewed;
        copy.FinalOrder = to > nextSeason && old.FinalOrder;
        copy.Premiere = null;
        copy.PremiereLevel = null;
        copy.PremiereSource = null;
        copy.Production = null;
        copy.ProductionStage = null;
        copy.ProductionYear = null;
        copy.ProductionSource = null;
        copy.FilmingStart = null;
        copy.FilmingEnd = null;
        return copy;
    }

    /// <summary>Typical months from the start of filming to the premiere of a scripted season.</summary>
    public const int FilmingToPremiereMonths = 8;

    /// <summary>Typical months a season films for; after that "Filming" becomes "Filmed".</summary>
    public const int FilmingMonths = 3;

    /// <summary>
    /// The month filming started: the earliest filming date a source gives, else the date of the
    /// earliest report that the season is filming.
    /// </summary>
    public static string? FilmingStart(IEnumerable<RenewalSource> sources)
    {
        var inv = CultureInfo.InvariantCulture;
        var starts = sources
            .Where(s => s.ProductionStage is "filming")
            .Select(s => ParseMonth(s.ProductionDate) ?? ParseMonth(s.Date))
            .Where(d => d is not null)
            .Select(d => d!.Value)
            .ToList();
        return starts.Count == 0 ? null : starts.Min().ToString("yyyy-MM", inv);
    }

    private static DateTime? ParseMonth(string? v) =>
        DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
        : DateTime.TryParseExact(v, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m) ? m
        : null;

    /// <summary>How far along a production stage is, for picking the furthest one reported.</summary>
    internal static int StageRank(string? stage) => stage switch
    {
        "in_development" => 1,
        "writing" => 2,
        "filming" => 3,
        "wrapped" or "post_production" => 4,
        _ => 0,
    };

    /// <summary>
    /// The month filming wrapped: the latest wrap or post-production date a source gives, else the
    /// date of the earliest report that filming has wrapped.
    /// </summary>
    public static string? FilmingEnd(IEnumerable<RenewalSource> sources)
    {
        var wrapped = sources.Where(s => s.ProductionStage is "wrapped" or "post_production").ToList();
        var end = wrapped.Select(s => ParseMonth(s.ProductionDate)).Where(d => d is not null).Max()
            ?? wrapped.Select(s => ParseMonth(s.Date)).Where(d => d is not null).Min();
        return end?.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    /// <summary>Typical months from the end of filming to the premiere.</summary>
    public const int WrapToPremiereMonths = 5;

    /// <summary>
    /// A premiere estimate from the end of filming when known, else from its start ("2027-02");
    /// null when that month has already passed.
    /// </summary>
    public static string? EstimateFromFilming(string? filmingStart, DateTime now, int? announcedYear = null, string? filmingEnd = null)
    {
        DateTime guess;
        if (DateTime.TryParseExact(filmingEnd, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
        {
            guess = end.AddMonths(WrapToPremiereMonths);
        }
        else if (DateTime.TryParseExact(filmingStart, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
        {
            guess = start.AddMonths(FilmingToPremiereMonths);
        }
        else
        {
            return null;
        }

        // Already past without a premiere: this season keeps a longer gap than usual, so the
        // earlier seasons' rhythm is the better guess.
        if (guess < new DateTime(now.Year, now.Month, 1).AddMonths(1))
        {
            return null;
        }

        if (announcedYear is { } y && guess.Year != y)
        {
            return null;
        }

        return guess.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Estimate the premiere month of <paramref name="season"/> from earlier premieres: shows
    /// with several seasons a year come back in the same slot a year later (spring and autumn
    /// series), the rest keep their rhythm in whole years (e.g. every two years in June). With only a year announced, that year keeps the usual month.
    /// Returns "yyyy-MM", or null with fewer than two dated seasons.
    /// </summary>
    public static string? Estimate(IReadOnlyList<(int Number, DateTime Premiere)> premieres, int season, DateTime now, int? announcedYear = null)
    {
        var dated = premieres.Where(p => p.Number > 0 && p.Number < season).OrderBy(p => p.Number).ToList();
        if (dated.Count < 2 && announcedYear is null)
        {
            return null;
        }

        DateTime guess;
        if (dated.Count == 0)
        {
            return null;
        }

        var last = dated[^1];
        if (dated.Count >= 2)
        {
            var recent = dated.Skip(Math.Max(0, dated.Count - 5)).ToList();
            var gaps = recent.Zip(recent.Skip(1), (a, b) => Months(a.Premiere, b.Premiere) / (double)Math.Max(1, b.Number - a.Number)).OrderBy(g => g).ToList();
            var median = gaps[gaps.Count / 2];
            if (median < 9)
            {
                // Several seasons a year: the slot of the season a year before.
                var perYear = Math.Max(1, (int)Math.Round(12 / Math.Max(1, median)));
                var slot = dated.LastOrDefault(p => p.Number == season - perYear);
                guess = slot.Number > 0
                    ? slot.Premiere.AddMonths(12)
                    : last.Premiere.AddMonths((int)Math.Round(median) * (season - last.Number));
            }
            else
            {
                var years = Math.Max(1, (int)Math.Round(median / 12));
                guess = last.Premiere.AddYears(years * (season - last.Number));
            }
        }
        else
        {
            guess = last.Premiere;
        }

        if (announcedYear is { } y)
        {
            guess = new DateTime(y, guess.Month, 1);
        }
        else
        {
            while (guess < now)
            {
                guess = guess.AddYears(1);
            }
        }

        return guess.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    private static int Months(DateTime a, DateTime b) => ((b.Year - a.Year) * 12) + b.Month - a.Month;
}
