using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Web;

/// <summary>
/// Adds a script tag to the Jellyfin web client's index.html through the File
/// Transformation plugin, so the web UI shows insights on detail pages. The
/// script only does something when "Show in the web UI" is on.
/// </summary>
public class WebUiInjector : IHostedService
{
    private const string TransformationId = "5c1d8e57-6a52-4f0e-9b8a-1f2b6d3c7e44";
    // The version in the URL makes browsers fetch the script again after an update.
    private static readonly string ScriptTag = "<script plugin=\"MediaInsights\" src=\"../MediaInsights/web/insights.js?v="
        + typeof(WebUiInjector).Assembly.GetName().Version + "\" defer></script>";

    private readonly ILogger<WebUiInjector> _logger;

    /// <summary>Gets whether the script is hooked into the web client through File Transformation.</summary>
    public static bool Registered { get; private set; }

    public WebUiInjector(ILogger<WebUiInjector> logger)
    {
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            Register();
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Media Insights: could not register with File Transformation; insights won't show in the web UI");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void Register()
    {
        // File Transformation lives in its own load context, so it is reached by reflection.
        var assemblies = AssemblyLoadContext.All.SelectMany(c => c.Assemblies).ToList();
        var ft = assemblies.FirstOrDefault(a => a.FullName?.Contains(".FileTransformation", StringComparison.Ordinal) ?? false);
        var pluginInterface = ft?.GetType("Jellyfin.Plugin.FileTransformation.PluginInterface");
        var register = pluginInterface?.GetMethod("RegisterTransformation");
        if (register is null)
        {
            _logger.LogInformation("Media Insights: File Transformation plugin not found; insights won't show in the web UI");
            return;
        }

        var json = JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["id"] = TransformationId,
            // Must be exactly "index.html": File Transformation runs only the first pattern
            // that matches a path (exact key first), so a different pattern for index.html is
            // skipped when another plugin already registered "index.html". The pattern also
            // matches some .js chunks; TransformIndex leaves anything without </body> alone.
            ["fileNamePattern"] = "index.html",
            ["callbackAssembly"] = typeof(WebUiInjector).Assembly.FullName,
            ["callbackClass"] = typeof(WebUiInjector).FullName,
            ["callbackMethod"] = nameof(TransformIndex),
        });

        // RegisterTransformation takes a Newtonsoft JObject.
        var jobjectType = assemblies.Select(a => a.GetType("Newtonsoft.Json.Linq.JObject")).FirstOrDefault(t => t is not null)
            ?? throw new InvalidOperationException("Newtonsoft.Json is not loaded");
        var parse = jobjectType.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string) })!;
        register.Invoke(null, new[] { parse.Invoke(null, new object[] { json }) });
        Registered = true;
        _logger.LogInformation("Media Insights: registered the web UI script with File Transformation");
    }

    /// <summary>Called by File Transformation with the current index.html.</summary>
    public static string TransformIndex(PatchRequestPayload payload)
    {
        var html = payload.Contents ?? string.Empty;
        if (html.Contains("plugin=\"MediaInsights\"", StringComparison.Ordinal))
        {
            return html;
        }

        // Only touch a real HTML page; never append to anything else.
        var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? html : html.Insert(end, ScriptTag);
    }
}

/// <summary>What File Transformation hands the callback.</summary>
public class PatchRequestPayload
{
    [System.Text.Json.Serialization.JsonPropertyName("contents")]
    public string? Contents { get; set; }
}
