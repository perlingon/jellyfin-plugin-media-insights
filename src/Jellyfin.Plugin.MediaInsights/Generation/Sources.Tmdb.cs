using System.Globalization;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>TMDB lookups for the renewal check.</summary>
public partial class Sources
{
    private async Task<JsonNode?> TmdbGetAsync(string pathAndQuery, string apiKey, CancellationToken ct)
    {
        var key = apiKey.Trim();
        var bearer = key.Length > 40 ? key : null;
        var url = "https://api.themoviedb.org/3/" + pathAndQuery
            + (bearer is null ? (pathAndQuery.Contains('?') ? "&" : "?") + "api_key=" + Uri.EscapeDataString(key) : string.Empty);
        var data = await GetJsonAsync(url, "application/json", ct, allowErrorBody: true, bearer: bearer).ConfigureAwait(false);
        if (data?["status_code"] is { } code && (int)code is 7)
        {
            throw new HttpRequestException("TMDb: invalid API key");
        }

        return data;
    }

    private static readonly SemaphoreSlim TmdbParallel = new(8, 8);

    /// <summary>
    /// A TMDb answer without the one-at-a-time pacing of the other lookups, for filmographies that
    /// someone is waiting on: a few at once (well within TMDb's limit). Null unless it has an id.
    /// </summary>
    internal async Task<JsonNode?> TmdbNowAsync(string pathAndQuery, string apiKey, CancellationToken ct)
    {
        var key = apiKey.Trim();
        var bearer = key.Length > 40 ? key : null;
        var url = "https://api.themoviedb.org/3/" + pathAndQuery
            + (bearer is null ? (pathAndQuery.Contains('?') ? "&" : "?") + "api_key=" + Uri.EscapeDataString(key) : string.Empty);
        await TmdbParallel.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            for (var attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd(UserAgent);
                if (bearer is not null)
                {
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
                }

                using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
                if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests && attempt < 3)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt + 1), ct).ConfigureAwait(false);
                    continue;
                }

                // The URL can hold the key, so the message doesn't include it
                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException($"TMDb answered {(int)response.StatusCode}");
                }

                return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
        }
        finally
        {
            TmdbParallel.Release();
        }
    }

    /// <summary>A film series' (TMDb collection's) English name; null when TMDb doesn't know the id.</summary>
    public async Task<string?> TmdbCollectionNameAsync(string collectionId, string apiKey, CancellationToken ct)
    {
        var data = await TmdbGetAsync($"collection/{Clean(collectionId)}", apiKey, ct).ConfigureAwait(false);
        return data?["id"] is null ? null : data["name"]?.ToString().Trim();
    }

    /// <summary>
    /// TMDb's official genre names for films ("movie") or series ("tv") in one language, by genre id.
    /// Empty when TMDb has no list for the language.
    /// </summary>
    public async Task<Dictionary<int, string>> TmdbGenresAsync(string kind, string language, string apiKey, CancellationToken ct)
    {
        var data = await TmdbGetAsync($"genre/{kind}/list?language={Uri.EscapeDataString(language)}", apiKey, ct).ConfigureAwait(false);
        var genres = new Dictionary<int, string>();
        foreach (var g in data?["genres"]?.AsArray() ?? new JsonArray())
        {
            if (g?["id"] is JsonValue id && id.TryGetValue<int>(out var n) && g["name"]?.ToString().Trim() is { Length: > 0 } name)
            {
                genres[n] = name;
            }
        }

        return genres;
    }

    /// <summary>A series' details (tv/{id}); null when TMDB doesn't know the id.</summary>
    public async Task<TmdbShow?> TmdbShowAsync(string tmdbId, string apiKey, CancellationToken ct)
    {
        var data = await TmdbGetAsync($"tv/{Clean(tmdbId)}", apiKey, ct).ConfigureAwait(false);
        return data?["id"] is null ? null : TmdbShow.Parse(data);
    }

    /// <summary>Series on TMDB with this name: id, name, first air date, origin countries.</summary>
    public async Task<List<(string Id, string Name, DateTime? FirstAired, List<string> Countries)>> TmdbSearchTvAsync(string name, string apiKey, CancellationToken ct)
    {
        var data = await TmdbGetAsync("search/tv?query=" + Uri.EscapeDataString(name), apiKey, ct).ConfigureAwait(false);
        return (data?["results"]?.AsArray() ?? new JsonArray())
            .Where(r => r?["id"] is not null)
            .Select(r => (
                r!["id"]!.ToString(),
                r["name"]?.ToString() ?? string.Empty,
                TmdbShow.Date(r["first_air_date"]),
                (r["origin_country"]?.AsArray() ?? new JsonArray()).Select(c => c?.ToString() ?? string.Empty).ToList()))
            .ToList();
    }

    /// <summary>Ids of series changed on TMDB since <paramref name="since"/> (TMDB keeps 14 days).</summary>
    public async Task<HashSet<string>> TmdbChangedTvAsync(DateTime since, string apiKey, CancellationToken ct, int maxPages = 100)
    {
        var start = since < DateTime.UtcNow.AddDays(-14) ? DateTime.UtcNow.AddDays(-14) : since;
        var ids = new HashSet<string>();
        for (var page = 1; page <= maxPages; page++)
        {
            var data = await TmdbGetAsync(
                $"tv/changes?start_date={start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&end_date={DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&page={page}",
                apiKey,
                ct).ConfigureAwait(false);
            foreach (var r in data?["results"]?.AsArray() ?? new JsonArray())
            {
                if (r?["id"] is { } id)
                {
                    ids.Add(id.ToString());
                }
            }

            var pages = data?["total_pages"] is JsonValue v && v.TryGetValue<int>(out var p) ? p : 1;
            if (page >= pages)
            {
                break;
            }
        }

        return ids;
    }
}
