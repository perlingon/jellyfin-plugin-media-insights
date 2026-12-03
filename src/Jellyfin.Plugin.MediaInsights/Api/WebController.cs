using System.Reflection;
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
        var show = ft && (Plugin.Instance?.Configuration.ShowInWebUi ?? false);
        return Content(
            "{\"showInWebUi\":" + (show ? "true" : "false") + ",\"fileTransformation\":" + (ft ? "true" : "false") + "}",
            "application/json");
    }
}
