namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// "Run now" on the plugin page: the next generate run first runs the full renewal check, so a
/// new install sees results without waiting for the nightly schedule.
/// </summary>
public static class RunNow
{
    private static int _pending;

    public static void Request() => Interlocked.Exchange(ref _pending, 1);

    /// <summary>Whether "Run now" asked for the renewal check first; clears the request.</summary>
    public static bool Take() => Interlocked.Exchange(ref _pending, 0) == 1;
}
