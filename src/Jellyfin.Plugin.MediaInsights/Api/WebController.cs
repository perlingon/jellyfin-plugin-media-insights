using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MediaInsights.Api;

/// <summary>The script the web UI loads, and the one setting it needs.</summary>
[ApiController]
[Route("MediaInsights/web")]
public class WebController : ControllerBase
{
    private static readonly Lazy<string> Script = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(typeof(Plugin).Namespace + ".Web.insights.js")!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    [HttpGet("insights.js")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ContentResult GetScript()
    {
        Response.Headers.CacheControl = "no-cache";
        return Content(Script.Value, "application/javascript; charset=utf-8");
    }

    [HttpGet("config")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ContentResult GetConfig()
    {
        var ft = Web.WebUiInjector.Registered;
        var cfg = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        var show = ft && cfg.ShowInWebUi;
        // Which parts the detail page shows, and where awards go.
        return Content(
            JsonSerializer.Serialize(new
            {
                showInWebUi = show,
                fileTransformation = ft,
                show = new { consensus = cfg.WebShowConsensus, mood = cfg.WebShowMood, headsup = cfg.WebShowHeadsUp, trivia = cfg.WebShowTrivia, awards = cfg.WebShowAwards, renewal = cfg.WebShowRenewal, connections = cfg.WebShowConnections && cfg.EnableLibraryConnections },
                awardsPlacement = cfg.AwardsPlacement == "trivia" ? "trivia" : "line",
            }),
            "application/json");
    }
}
