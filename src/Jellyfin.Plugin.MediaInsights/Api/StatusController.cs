using System.Net.Mime;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.MediaInsights.Generation;
using Jellyfin.Plugin.MediaInsights.ScheduledTasks;
using ITaskManager = MediaBrowser.Model.Tasks.ITaskManager;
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
    private readonly ITaskManager _tasks;

    public StatusController(TaskProgress tracker, BatchRunner batch, ITaskManager tasks)
    {
        _tasks = tasks;
        _tracker = tracker;
        _batch = batch;
    }

    /// <summary>"Retry unknown titles now": titles Claude didn't know are written again on the next generate run.</summary>
    [HttpPost("RetryUnknown")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult RetryUnknown()
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.Configuration.RetryUnknownAfter = DateTime.UtcNow;
            plugin.SaveConfiguration();
        }

        return NoContent();
    }

    /// <summary>Whether the server has an ANTHROPIC_API_KEY environment variable, so the settings page can treat its own key field as optional. Never returns the key.</summary>
    [HttpGet("ServerApiKey")]
    [Authorize(Policy = "RequiresElevation")]
    public ContentResult GetServerApiKey() =>
        Content(JsonSerializer.Serialize(new { set = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")) }), MediaTypeNames.Application.Json);

    /// <summary>Default value of every setting, keyed like the saved configuration, for the settings page's reset buttons.</summary>
    [HttpGet("ConfigDefaults")]
    [Authorize(Policy = "RequiresElevation")]
    public ContentResult GetConfigDefaults() =>
        Content(JsonSerializer.Serialize(new Configuration.PluginConfiguration()), MediaTypeNames.Application.Json);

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
            Connections = tasks.GetValueOrDefault("connections") ?? new TaskState(),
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

    /// <summary>
    /// "Run now": the renewal check, then "Generate media insights", as one generate run, for a
    /// new install that doesn't want to wait for the nightly schedule. 409 while either runs.
    /// </summary>
    [HttpPost("RunNow")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult PostRunNow()
    {
        var tasks = _tracker.Snapshot();
        if (tasks.GetValueOrDefault("generate")?.Running == true || tasks.GetValueOrDefault("renewal")?.Running == true)
        {
            return Conflict();
        }

        RunNow.Request();
        _tasks.QueueIfNotRunning<GenerateInsightsTask>();
        return NoContent();
    }

    /// <summary>Starts "Generate media insights" (generate), "Check renewal status" (renewal) or "Find library connections" (connections) now. 409 while it runs.</summary>
    [HttpPost("Run/{task}")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult PostRun([FromRoute] string task)
    {
        if (task is not ("generate" or "renewal" or "connections"))
        {
            return NotFound();
        }

        if (_tracker.Snapshot().GetValueOrDefault(task)?.Running == true)
        {
            return Conflict();
        }

        if (task == "generate")
        {
            _tasks.QueueIfNotRunning<GenerateInsightsTask>();
        }
        else if (task == "connections")
        {
            _tasks.QueueIfNotRunning<BuildConnectionsTask>();
        }
        else
        {
            _tasks.QueueIfNotRunning<CheckRenewalTask>();
        }

        return NoContent();
    }
}
