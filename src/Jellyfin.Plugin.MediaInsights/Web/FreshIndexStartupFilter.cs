using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Jellyfin.Plugin.MediaInsights.Web;

/// <summary>
/// Makes browsers get the current web client index.html. A copy cached before the
/// script was added carries Jellyfin's own ETag/Last-Modified; because the file on
/// disk never changes, Jellyfin would answer "304 Not Modified" forever and the
/// browser would keep the copy without the script.
/// </summary>
public class FreshIndexStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (Plugin.Instance?.Configuration.ShowInWebUi == true && IsIndex(context.Request.Path.Value))
                {
                    context.Request.Headers.Remove("If-None-Match");
                    context.Request.Headers.Remove("If-Modified-Since");
                }

                await nextMiddleware(context);
            });
            next(app);
        };
    }

    internal static bool IsIndex(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var i = path.IndexOf("/web", StringComparison.OrdinalIgnoreCase);
        if (i < 0)
        {
            return false;
        }

        var rest = path[(i + 4)..];
        return rest.Length == 0 || rest == "/" || rest.Equals("/index.html", StringComparison.OrdinalIgnoreCase);
    }
}
