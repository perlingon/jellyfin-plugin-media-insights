using System.Net.Mime;
using System.Text.Json;
using Jellyfin.Plugin.MediaInsights.Generation;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MediaInsights.Api;

/// <summary>Insights for third-party clients.</summary>
[ApiController]
[Route("MediaInsights")]
[Produces(MediaTypeNames.Application.Json)]
public class InsightsController : ControllerBase
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly InsightsStore _store;
    private readonly InsightsGenerator _generator;
    private readonly RenewalChecker _renewal;
    private readonly RenewalStore _renewalStore;
    private readonly ServerLanguages _serverLanguages;
    private readonly PriceTable _prices;
    private readonly SeriesTypes _seriesTypes;
    private readonly LibraryConnections _connections;

    public InsightsController(ILibraryManager libraryManager, IUserManager userManager, InsightsStore store, InsightsGenerator generator, RenewalChecker renewal, RenewalStore renewalStore, ServerLanguages serverLanguages, PriceTable prices, SeriesTypes seriesTypes, LibraryConnections connections)
    {
        _connections = connections;
        _seriesTypes = seriesTypes;
        _prices = prices;
        _serverLanguages = serverLanguages;
        _renewal = renewal;
        _renewalStore = renewalStore;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _store = store;
        _generator = generator;
    }

    /// <summary>Counts of titles done, skipped and waiting, for the dashboard page.</summary>
    [HttpGet("Stats")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(typeof(InsightsStats), StatusCodes.Status200OK)]
    public ContentResult GetStats()
    {
        var stats = new InsightsStats();
        foreach (var lang in Insights.ParseLanguages(Plugin.Instance?.Configuration.TranslationLanguages()))
        {
            stats.Languages[lang] = new LanguageStats();
        }
        var items = _libraryManager.GetItemList(new MediaBrowser.Controller.Entities.InternalItemsQuery
        {
            IncludeItemTypes = new[] { Jellyfin.Data.Enums.BaseItemKind.Movie, Jellyfin.Data.Enums.BaseItemKind.Series },
            Recursive = true,
            IsVirtualItem = false,
        });
        foreach (var item in items)
        {
            stats.Add(item is MediaBrowser.Controller.Entities.TV.Series, _store.Read(item));
            if (item is MediaBrowser.Controller.Entities.TV.Series && _renewalStore.Read(item.Id) is { } renewal)
            {
                stats.Renewal.Add(renewal, Plugin.Instance?.Configuration.HideNotConfirmedMonths ?? 6);
            }
        }

        stats.Renewal.LastRun = _renewalStore.ReadState().LastRun;
        if (Plugin.Instance?.Configuration is { EnableLibraryConnections: true } connectionsCfg)
        {
            stats.Connections = _connections.Stats(connectionsCfg.ThemeCollectionParents);
        }

        stats.ServerLanguages = LanguagesInUse();
        return Content(JsonSerializer.Serialize(stats), MediaTypeNames.Application.Json);
    }

    /// <summary>Languages in use on the server and what writing their interface words costs, for the settings page.</summary>
    [HttpGet("ServerLanguages")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(typeof(ServerLanguagesAnswer), StatusCodes.Status200OK)]
    public ContentResult GetServerLanguages()
    {
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        var languages = LanguagesInUse();
        var prices = _prices.Current(cfg);
        var perLanguage = prices.TokenCost(new UsageEntry { Model = cfg.Model, Input = UiTextStore.EstimatedInputTokens, Output = UiTextStore.EstimatedOutputTokens });
        var missing = languages.Count(l => l.Key != "en" && !l.Value.Wording);
        var answer = new ServerLanguagesAnswer
        {
            Languages = languages,
            Model = cfg.Model,
            Engine = UiTextStore.Engine(cfg),
            Currency = prices.Currency ?? "USD",
            PerLanguage = perLanguage is { } c ? Math.Round(c, 4) : null,
            Missing = missing,
            MissingTotal = perLanguage is { } t ? Math.Round(t * missing, 4) : null,
        };
        return Content(JsonSerializer.Serialize(answer), MediaTypeNames.Application.Json);
    }

    private Dictionary<string, ServerLanguageStats> LanguagesInUse()
    {
        var configured = Insights.ParseLanguages(Plugin.Instance?.Configuration.TranslationLanguages()).Select(UiTexts.Main).ToList();
        var used = _serverLanguages.Detect();
        var result = new Dictionary<string, ServerLanguageStats>();
        foreach (var code in used.Keys.Concat(configured).Append("en").Distinct().OrderBy(c => c))
        {
            result[code] = new ServerLanguageStats
            {
                UsedBy = used.GetValueOrDefault(code) ?? new List<string> { "Translations setting" },
                Wording = UiTexts.Resolve(code) == code,
                Translated = code == "en" || configured.Contains(code),
            };
        }

        return result;
    }

    /// <summary>
    /// Get the insights for a film or series. For an episode or season, the
    /// series' insights are returned.
    /// </summary>
    /// <response code="200">The insights. "skip" is set when there are no texts for this title; with "negative" (poorly reviewed) only the plot and trivia are given, with "unknown" (too little coverage) the plot, trivia and awards.</response>
    /// <response code="404">Unknown item, or no insights written yet.</response>
    [HttpGet("Items/{itemId}")]
    [Authorize]
    [ProducesResponseType(typeof(Insights), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetInsights([FromRoute] Guid itemId, [FromQuery] string? language = null, CancellationToken ct = default)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item is MediaBrowser.Controller.Entities.TV.Episode ep)
        {
            item = ep.Series;
        }
        else if (item is MediaBrowser.Controller.Entities.TV.Season season)
        {
            item = season.Series;
        }

        if (item is null || !CanSee(item))
        {
            return NotFound();
        }

        var data = _store.Read(item);
        if (data is null)
        {
            return NotFound();
        }

        // The language the client asks for; else what the browser or app sends;
        // else the library's metadata language, the way Jellyfin picks overviews.
        var wanted = language;
        if (string.IsNullOrWhiteSpace(wanted))
        {
            wanted = Request.Headers.AcceptLanguage.ToString().Split(',').FirstOrDefault()?.Split(';')[0].Trim();
        }

        if (data.BestLanguage(wanted) is null && string.IsNullOrWhiteSpace(language))
        {
            wanted = item.GetPreferredMetadataLanguage();
        }

        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        var answer = data.Localized(wanted, cfg.OriginalTitleForOwnLanguages ? Insights.ParseLanguages(cfg.TranslationLanguages()) : null, cfg.LocalizedTitleAsMain);
        if (answer.Trivia.Count > cfg.TriviaLimit())
        {
            answer.Trivia = answer.Trivia.Take(cfg.TriviaLimit()).ToList(); // lowered since it was written
        }

        // Types turned off in the settings are still written and stored, only not served.
        if (!cfg.WriteConsensus)
        {
            answer.Consensus = null;
            answer.ConsensusShort = null;
        }

        if (answer.Ui is { } ui)
        {
            if (Configuration.PluginConfiguration.OwnTitle(cfg.ConsensusHeading, "Consensus") is { } heading)
            {
                ui.QuickTake = heading; // the admin's own wording, as written
            }

            ui.HeadlineFormat = cfg.HeadlineFormat == "prefix" ? "prefix" : "replace";
        }

        // Own titles are shown as written in every language; empty keeps the translated default.
        answer.MoodLabel = Configuration.PluginConfiguration.OwnTitle(cfg.MoodTitle, "Mood") ?? answer.MoodLabel;
        answer.HeadsUpLabel = Configuration.PluginConfiguration.OwnTitle(cfg.HeadsUpTitle, "Heads-up") ?? answer.HeadsUpLabel;
        answer.TriviaLabel = Configuration.PluginConfiguration.OwnTitle(cfg.TriviaTitle, "Trivia") ?? answer.TriviaLabel;
        answer.AwardsLabel = Configuration.PluginConfiguration.OwnTitle(cfg.AwardsTitle, "Awards") ?? answer.AwardsLabel;

        if (!string.IsNullOrEmpty(answer.Awards))
        {
            answer.AwardsPlacement = cfg.AwardsPlacement == "trivia" ? "trivia" : "line";
        }

        if (!cfg.WriteMood)
        {
            answer.Mood = null;
        }

        if (!cfg.WriteHeadsUp)
        {
            answer.HeadsUp = null;
        }

        if (!cfg.TagAllowed(data.Label))
        {
            answer.Label = null; // turned off in the settings; the stored texts keep it
        }
        else
        {
            answer.HeadlineIdValue = Insights.HeadlineId(data.Label);
        }
        if (item is MediaBrowser.Controller.Entities.TV.Series series)
        {
            answer.Renewal = _renewal.Visible(item, wanted);
            answer.SeriesType = await _seriesTypes.GetAsync(series, cfg.TmdbApiKey, ct).ConfigureAwait(false);
        }

        if (NotModified(JsonSerializer.SerializeToUtf8Bytes(answer)))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        return Json(answer);
    }

    /// <summary>
    /// TMDB's type of a series (or of an episode's or season's series), e.g. "Miniseries" or
    /// "Scripted". Also given as "seriesType" in the item answer; this one works before any
    /// insights are written.
    /// </summary>
    /// <response code="200">{"seriesType": "Miniseries"}.</response>
    /// <response code="204">Not a series, or the type is unknown (no TMDb key or TMDB id, or TMDB gives none).</response>
    /// <response code="404">Unknown item.</response>
    [HttpGet("Items/{itemId}/SeriesType")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetSeriesType([FromRoute] Guid itemId, CancellationToken ct)
    {
        var item = _libraryManager.GetItemById(itemId) switch
        {
            MediaBrowser.Controller.Entities.TV.Episode ep => ep.Series,
            MediaBrowser.Controller.Entities.TV.Season season => season.Series,
            var other => other,
        };
        if (item is null || !CanSee(item))
        {
            return NotFound();
        }

        if (item is not MediaBrowser.Controller.Entities.TV.Series series
            || await _seriesTypes.GetAsync(series, Plugin.Instance?.Configuration.TmdbApiKey, ct).ConfigureAwait(false) is not { } type)
        {
            return NoContent();
        }

        return Content(JsonSerializer.Serialize(new { seriesType = type }), MediaTypeNames.Application.Json);
    }

    /// <summary>
    /// Why a series is or isn't checked for renewal (TMDB and library data, the active rule,
    /// when the web is searched next). Admin only; looks things up, saves nothing.
    /// </summary>
    [HttpGet("Items/{itemId}/Renewal/Why")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(typeof(RenewalExplanation), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetRenewalWhy([FromRoute] Guid itemId, CancellationToken ct)
    {
        var item = _libraryManager.GetItemById(itemId);
        item = item switch
        {
            MediaBrowser.Controller.Entities.TV.Episode ep => ep.Series,
            MediaBrowser.Controller.Entities.TV.Season season => season.Series,
            _ => item,
        };
        if (item is not MediaBrowser.Controller.Entities.TV.Series series)
        {
            return NotFound();
        }

        var why = await _renewal.ExplainAsync(series, ct).ConfigureAwait(false);
        return new ContentResult
        {
            Content = JsonSerializer.Serialize(why, new JsonSerializerOptions { WriteIndented = true }),
            ContentType = MediaTypeNames.Application.Json,
        };
    }

    /// <summary>
    /// The renewal status of a series (or of an episode's or season's series), with "line" to
    /// show and where it was found. "line" is left out when nothing should be shown now.
    /// </summary>
    /// <response code="200">The status.</response>
    /// <response code="204">The item has no renewal status (not a series, or not checked or not active).</response>
    /// <response code="404">Unknown item.</response>
    [HttpGet("Items/{itemId}/Renewal")]
    [Authorize]
    [ProducesResponseType(typeof(RenewalStatus), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult GetRenewal([FromRoute] Guid itemId, [FromQuery] string? language = null)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item is MediaBrowser.Controller.Entities.TV.Episode ep)
        {
            item = ep.Series;
        }
        else if (item is MediaBrowser.Controller.Entities.TV.Season season)
        {
            item = season.Series;
        }

        if (item is null || !CanSee(item))
        {
            return NotFound();
        }

        // A known item without a status (a film, or a series not checked or not active): 204, so
        // browsers don't log an error for every page without a renewal line.
        if (item is not MediaBrowser.Controller.Entities.TV.Series || _renewalStore.Read(item.Id) is not { } status)
        {
            return NoContent();
        }

        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        var wanted = string.IsNullOrWhiteSpace(language)
            ? Request.Headers.AcceptLanguage.ToString().Split(',').FirstOrDefault()?.Split(';')[0].Trim()
            : language;
        if (string.IsNullOrWhiteSpace(wanted))
        {
            wanted = item.GetPreferredMetadataLanguage();
        }

        if (status.IsVisible(DateTime.UtcNow, cfg.HideNotConfirmedMonths))
        {
            status.WithLines(wanted, Insights.ParseLanguages(cfg.TranslationLanguages()));
        }
        else
        {
            status.Line = null;
            status.LineLanguage = RenewalText.Resolve(wanted);
        }
        var json = JsonSerializer.Serialize(status);
        if (NotModified(System.Text.Encoding.UTF8.GetBytes(json)))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        return new ContentResult
        {
            Content = json,
            ContentType = MediaTypeNames.Application.Json,
            StatusCode = StatusCodes.Status200OK,
        };
    }

    /// <summary>Generate (or regenerate) the insights for a film or series now. Administrators only.</summary>
    /// <param name="itemId">Item id.</param>
    /// <param name="ct">Cancellation.</param>
    [HttpPost("Items/{itemId}/Generate")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(typeof(Insights), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> Generate([FromRoute] Guid itemId, CancellationToken ct)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item is null || !InsightsGenerator.IsSupported(item))
        {
            return NotFound();
        }

        return Json(await _generator.GenerateAsync(item, ct).ConfigureAwait(false));
    }

    // Serialized here rather than by ASP.NET: the plugin ships its own
    // System.Text.Json, so the server's serializer wouldn't see the
    // [JsonPropertyName] attributes on Insights.
    private static ContentResult Json(Insights data) => new()
    {
        Content = JsonSerializer.Serialize(data),
        ContentType = MediaTypeNames.Application.Json,
        StatusCode = StatusCodes.Status200OK,
    };

    /// <summary>
    /// Sets an ETag for the answer (a hash of its content) and tells clients to check it before
    /// reusing a stored copy, so new or rewritten texts, translations and setting changes reach
    /// them on their next request. True when the client's copy is still current (answer 304).
    /// </summary>
    private bool NotModified(byte[] content)
    {
        var tag = "\"" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content), 0, 12).ToLowerInvariant() + "\"";
        Response.Headers.ETag = tag;
        Response.Headers.CacheControl = "no-cache";
        Response.Headers.Vary = "Accept-Language";
        return Request.Headers.IfNoneMatch.Any(v => v is not null && v.Split(',').Any(t => t.Trim() == tag || t.Trim() == "W/" + tag));
    }

    private bool CanSee(MediaBrowser.Controller.Entities.BaseItem item)
    {
        var claim = User.Claims.FirstOrDefault(c => c.Type == "Jellyfin-UserId")?.Value;
        if (!Guid.TryParse(claim, out var userId) || userId == Guid.Empty)
        {
            return true; // API key (no user, or an empty user ID): server-wide access
        }

        var user = _userManager.GetUserById(userId);
        return user is not null && item.IsVisibleStandalone(user);
    }
}
