using System.Net.Mime;
using System.Text.Json;
using Jellyfin.Plugin.MediaInsights.Generation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MediaInsights.Api;

/// <summary>Estimated Claude costs, for the dashboard page.</summary>
[ApiController]
[Route("MediaInsights")]
[Produces(MediaTypeNames.Application.Json)]
public class CostsController : ControllerBase
{
    private readonly UsageLog _usage;

    public CostsController(UsageLog usage)
    {
        _usage = usage;
    }

    /// <summary>Cost estimates in US dollars: this month, the last runs, and the most expensive titles.</summary>
    [HttpGet("Costs")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(typeof(CostReport), StatusCodes.Status200OK)]
    public async Task<ContentResult> GetCosts(CancellationToken ct)
    {
        await _usage.Prices.RefreshAsync(ct).ConfigureAwait(false);
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        var report = CostReport.Build(_usage.Entries(), _usage.Prices.Current(cfg), cfg, DateTime.UtcNow, _usage.Prices.Origin == "online");
        return Content(JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web)), MediaTypeNames.Application.Json);
    }

    /// <summary>The prices in use (built-in, fetched and overridden), in the prices.json format.</summary>
    [HttpGet("Prices")]
    [Authorize(Policy = "RequiresElevation")]
    public ContentResult GetPrices()
    {
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        return Content(JsonSerializer.Serialize(_usage.Prices.Current(cfg), PriceFile.Json), MediaTypeNames.Application.Json);
    }
}
