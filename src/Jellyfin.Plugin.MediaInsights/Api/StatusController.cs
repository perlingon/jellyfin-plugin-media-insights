using System.Net.Mime;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.MediaInsights.Generation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MediaInsights.Api;

/// <summary>What the scheduled tasks are doing right now, for the status box on the dashboard page.</summary>
[ApiController]
[Route("MediaInsights")]
[Produces(MediaTypeNames.Application.Json)]
public class StatusController : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly TaskProgress _tracker;
    private readonly BatchRunner _batch;

    public StatusController(TaskProgress tracker, BatchRunner batch)
    {
        _tracker = tracker;
        _batch = batch;
    }

    /// <summary>
    /// The state of "Generate media insights" (generate) and "Check renewal status" (renewal):
    /// the phase and counts while running, the last run's summary, and a batch left with Claude.
    /// </summary>
    [HttpGet("Status")]
    [Authorize(Policy = "RequiresElevation")]
    public ContentResult GetStatus()
    {
        var tasks = _tracker.Snapshot();
        var pending = _batch.Peek();
        var answer = new
        {
            Now = DateTime.UtcNow,
            Generate = tasks.GetValueOrDefault("generate") ?? new TaskState(),
            Renewal = tasks.GetValueOrDefault("renewal") ?? new TaskState(),
            PendingBatch = pending is null ? null : new
            {
                pending.Stage,
                Sent = pending.BatchId is null ? null : pending.Sent ?? (DateTime?)pending.Started,
                pending.Requests,
                Titles = pending.Titles.Count,
                Fills = pending.Fill.Count + pending.Translate.Count,
            },
        };
        return Content(JsonSerializer.Serialize(answer, Json), MediaTypeNames.Application.Json);
    }
}
