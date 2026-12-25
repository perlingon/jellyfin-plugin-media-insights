using System.Net.Mime;
using System.Text.Json;
using Jellyfin.Plugin.MediaInsights.Generation;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Api;

/// <summary>Library connections for person pages.</summary>
[ApiController]
[Route("MediaInsights")]
[Produces(MediaTypeNames.Application.Json)]
public class ConnectionsController : ControllerBase
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly LibraryConnections _connections;
    private readonly TmdbConnections _tmdb;
    private readonly ILogger<ConnectionsController> _logger;

    public ConnectionsController(ILibraryManager libraryManager, IUserManager userManager, LibraryConnections connections, TmdbConnections tmdb, ILogger<ConnectionsController> logger)
    {
        _tmdb = tmdb;
        _logger = logger;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _connections = connections;
    }

    /// <summary>
    /// Everything a person page needs in one call: the directors the person has worked with,
    /// their films sorted by recurring co-stars, frequent co-stars and recurring collections.
    /// Acting credits only. Computed from the library, refreshed by the "Find library connections" task.
    /// </summary>
    /// <remarks>
    /// An app connected to a Seerr server asks with <paramref name="seerr"/>. When the server's
    /// "films outside the library" setting is on, the answer is then built from whole TMDb
    /// filmographies ("source": "tmdb"); otherwise, or if TMDb can't answer, from the library.
    /// </remarks>
    /// <response code="200">The connections.</response>
    /// <response code="404">Unknown person, or library connections are turned off.</response>
    [HttpGet("Persons/{personId}/Connections")]
    [Authorize]
    [ProducesResponseType(typeof(PersonConnections), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetConnections([FromRoute] Guid personId, [FromQuery] string? language, [FromQuery] bool? seerr, CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        if (!cfg.EnableLibraryConnections || _libraryManager.GetItemById(personId) is not Person person || string.IsNullOrWhiteSpace(person.Name))
        {
            return NotFound();
        }

        // The first request after installing builds the index (a few seconds on a large library).
        if (!await _connections.EnsureBuiltAsync(ct).ConfigureAwait(false))
        {
            return NotFound();
        }

        var canSee = Visibility();
        PersonConnections? answer = null;
        if (seerr == true && cfg.ConnectionsOutsideLibrary && !string.IsNullOrWhiteSpace(cfg.TmdbApiKey)
            && person.GetProviderId(MediaBrowser.Model.Entities.MetadataProvider.Tmdb) is { Length: > 0 } tmdbId)
        {
            answer = await _tmdb.ForPersonAsync(person.Name, person.Id, tmdbId, cfg.TmdbApiKey, canSee, ct).ConfigureAwait(false);
        }

        answer ??= _connections.ForPerson(person.Name, person.Id, cfg.ThemeCollectionParents, canSee);
        if (answer is not null && !string.IsNullOrWhiteSpace(language))
        {
            // Headings for the web UI; a language stored before these words existed falls back to English per word.
            var words = UiTexts.Get(language);
            string Or(string value, string english) => string.IsNullOrWhiteSpace(value) ? english : value;
            var en = UiText.English;
            answer.UiText = new Dictionary<string, string>
            {
                ["oftenActsWith"] = Or(words.OftenActsWith, en.OftenActsWith),
                ["directedBy"] = Or(words.DirectedBy, en.DirectedBy),
                ["directsOften"] = Or(words.DirectsOften, en.DirectsOften),
                ["keepsComingBack"] = Or(words.KeepsComingBack, en.KeepsComingBack),
                ["filmCount"] = Or(words.FilmCount, en.FilmCount),
                ["filmsOfCollection"] = Or(words.FilmsOfCollection, en.FilmsOfCollection),
            };
        }

        return answer is null ? NotFound() : Content(JsonSerializer.Serialize(answer), MediaTypeNames.Application.Json);
    }

    /// <summary>
    /// Person search over the people credited (in any role) in two or more of the library's movies
    /// and shows, best match first, then most titles. Built by the "Find library connections" task.
    /// </summary>
    /// <response code="200">The people found, possibly none.</response>
    /// <response code="404">Library connections are turned off.</response>
    [HttpGet("Persons/Search")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> SearchPersons([FromQuery] string? query, [FromQuery] int? limit, CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        if (!cfg.EnableLibraryConnections || !await _connections.EnsureBuiltAsync(ct).ConfigureAwait(false))
        {
            return NotFound();
        }

        var people = string.IsNullOrWhiteSpace(query)
            ? new List<FoundPerson>()
            : _connections.SearchPeople(query, limit ?? LibraryConnections.MaxSearchResults);
        var answer = new { built = _connections.LastBuilt, people };
        return Content(JsonSerializer.Serialize(answer), MediaTypeNames.Application.Json);
    }

    /// <summary>Collections that have collections in them, for the settings page. Administrators only.</summary>
    [HttpGet("Connections/ParentCollections")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult> GetParentCollections(CancellationToken ct)
    {
        try
        {
            await _connections.EnsureBuiltAsync(ct).ConfigureAwait(false);
            var answer = new { built = _connections.LastBuilt, parents = _connections.ParentCollections() };
            return Content(JsonSerializer.Serialize(answer), MediaTypeNames.Application.Json);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogError(e, "Media Insights: could not read the library for library connections");
            return new ContentResult
            {
                Content = JsonSerializer.Serialize(new { error = e.GetType().Name + ": " + e.Message }),
                ContentType = MediaTypeNames.Application.Json,
                StatusCode = StatusCodes.Status500InternalServerError,
            };
        }
    }

    /// <summary>Whether the caller may see an item: users only their own titles, API keys everything.</summary>
    private Func<Guid, bool> Visibility()
    {
        var claim = User.Claims.FirstOrDefault(c => c.Type == "Jellyfin-UserId")?.Value;
        if (!Guid.TryParse(claim, out var userId) || userId == Guid.Empty)
        {
            return _ => true;
        }

        var user = _userManager.GetUserById(userId);
        if (user is null)
        {
            return _ => false;
        }

        var seen = new Dictionary<Guid, bool>();
        return id =>
        {
            if (!seen.TryGetValue(id, out var ok))
            {
                seen[id] = ok = _libraryManager.GetItemById(id) is { } item && item.IsVisibleStandalone(user);
            }

            return ok;
        };
    }
}
