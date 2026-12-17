using System.Net.Mime;
using System.Text.Json;
using Jellyfin.Plugin.MediaInsights.Generation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MediaInsights.Api;

/// <summary>Search words for the library's genres and tags, in the user's language.</summary>
[ApiController]
[Route("MediaInsights")]
[Produces(MediaTypeNames.Application.Json)]
public class LabelsController : ControllerBase
{
    private readonly LabelTranslations _labels;

    public LabelsController(LabelTranslations labels)
    {
        _labels = labels;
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
            return new { word = w, genres = m.Genres, tags = m.Tags };
        }).ToList();
        var answer = new { built = _labels.LastBuilt, genres = whole.Genres, tags = whole.Tags, words };
        return Content(JsonSerializer.Serialize(answer), MediaTypeNames.Application.Json);
    }
}
