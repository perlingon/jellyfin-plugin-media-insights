using System.Net.Mime;
using System.Text.Json;
using Jellyfin.Plugin.MediaInsights.Generation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MediaInsights.Api;

/// <summary>Search words for the library's genres, tags and collections, in the user's language.</summary>
[ApiController]
[Route("MediaInsights")]
[Produces(MediaTypeNames.Application.Json)]
public class LabelsController : ControllerBase
{
    private readonly LabelTranslations _labels;
    private readonly LibraryConnections _connections;

    public LabelsController(LabelTranslations labels, LibraryConnections connections)
    {
        _labels = labels;
        _connections = connections;
    }

    /// <summary>
    /// Words to offer while the user types the last word of a search: genres and tags (in
    /// <paramref name="language"/> when translated) and people credited in two or more titles, with a
    /// word starting with <paramref name="prefix"/>. Those starting with it come first, then most titles.
    /// At most 5 (<paramref name="limit"/>, up to 20).
    /// </summary>
    /// <response code="200">The suggestions, possibly none.</response>
    /// <response code="404">Both genre and tag search and library connections are turned off.</response>
    [HttpGet("Suggest")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> Suggest([FromQuery] string? prefix, [FromQuery] string? language, [FromQuery] int? limit, CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        if (!cfg.TranslateLabels && !cfg.EnableLibraryConnections)
        {
            return NotFound();
        }

        var p = prefix ?? string.Empty;
        var all = new List<Suggestion>();
        if (cfg.TranslateLabels)
        {
            all.AddRange(_labels.SuggestLabels(p, language));
        }

        if (cfg.EnableLibraryConnections && p.Trim().Length > 0 && await _connections.EnsureBuiltAsync(ct).ConfigureAwait(false))
        {
            all.AddRange(_connections.SuggestPeople(p));
        }

        var answer = new { suggestions = LabelTranslations.Merge(all, limit ?? 5) };
        return Content(JsonSerializer.Serialize(answer), MediaTypeNames.Application.Json);
    }

    /// <summary>
    /// The library genres and tags a search finds: those whose name, or translation into
    /// <paramref name="language"/> (or English), holds the search as a whole word, case ignored.
    /// A search of several words (spaces or commas) also gives each word's matches in <c>words</c>,
    /// so an app can rank titles that match every word first.
    /// </summary>
    /// <response code="200">The genres and tags found, possibly none.</response>
    /// <response code="404">Translating genres and tags is turned off.</response>
    [HttpGet("Labels/Search")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Search([FromQuery] string? query, [FromQuery] string? language)
    {
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        if (!cfg.TranslateLabels)
        {
            return NotFound();
        }

        var q = query ?? string.Empty;
        var whole = _labels.Search(q, language);
        var words = LabelTranslations.Words(q).Select(w =>
        {
            var m = _labels.Search(w, language);
            return new { word = w, genres = m.Genres, tags = m.Tags, collections = m.Collections };
        }).ToList();
        var answer = new { built = _labels.LastBuilt, genres = whole.Genres, tags = whole.Tags, collections = whole.Collections, words };
        return Content(JsonSerializer.Serialize(answer), MediaTypeNames.Application.Json);
    }

    /// <summary>
    /// The library's collection names in <paramref name="language"/>: <c>names</c> maps each translated
    /// collection's library name to its name in that language. Empty for English or before translation.
    /// </summary>
    /// <response code="200">The names, possibly none.</response>
    /// <response code="404">Translating genres and tags is turned off.</response>
    [HttpGet("Labels/Collections")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Collections([FromQuery] string? language)
    {
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        if (!cfg.TranslateLabels)
        {
            return NotFound();
        }

        var answer = new { built = _labels.LastBuilt, names = _labels.CollectionNames(language) };
        return Content(JsonSerializer.Serialize(answer), MediaTypeNames.Application.Json);
    }
}
