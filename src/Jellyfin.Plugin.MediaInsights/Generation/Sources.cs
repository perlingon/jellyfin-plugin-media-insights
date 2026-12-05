using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

public class AwardRow
{
    public string Result { get; set; } = string.Empty;

    public string Award { get; set; } = string.Empty;

    public string? For { get; set; }

    public string? Year { get; set; }
}

/// <summary>Trivia material from Wikipedia and awards from Wikidata.</summary>
public partial class Sources
{
    // Wikimedia asks API clients for a descriptive user agent.
    private const string UserAgent = "Jellyfin-MediaInsights/1.0 (self-hosted Jellyfin plugin)";

    private const int MaxSectionChars = 40000;

    private const string ArticleQuery = """
        SELECT ?article WHERE {
          ?work wdt:P345 "IMDBID" .
          ?article schema:about ?work ; schema:isPartOf <https://en.wikipedia.org/> .
        }
        """;

    private const string AwardsQuery = """
        SELECT ?kind ?awardLabel ?forLabel ?year WHERE {
          ?work wdt:P345 "IMDBID" .
          { ?work p:P166 ?st . ?st ps:P166 ?award . BIND("won" AS ?kind) }
          UNION
          { ?work p:P1411 ?st . ?st ps:P1411 ?award . BIND("nominated" AS ?kind) }
          OPTIONAL { ?st pq:P585 ?date . BIND(YEAR(?date) AS ?year) }
          OPTIONAL { ?st pq:P1686 ?for . }
          SERVICE wikibase:label { bd:serviceParam wikibase:language "en". }
        }
        """;

    [GeneratedRegex(@"^\s*(={2,})\s*(.+?)\s*=+\s*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"product|develop|background|concept|writ|script|cast|film|shoot|photograph|design|costume|make-?up|effect|visual|animat|music|score|soundtrack|sound|theme|style|influence|inspir|location|set |sets|stunt|easter|cameo|cinematograph|edit|origin", RegexOptions.IgnoreCase)]
    private static partial Regex WantedRegex();

    [GeneratedRegex(@"plot|synopsis|summary|premise|^cast$|cast and characters|characters|reception|critical|box office|release|accolade|award|marketing|home media|legacy|sequel|references|notes|see also|external links|further reading|bibliography|episodes", RegexOptions.IgnoreCase)]
    private static partial Regex UnwantedRegex();

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<Sources> _logger;

    public Sources(IHttpClientFactory httpClientFactory, ILogger<Sources> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>The English Wikipedia article for an IMDb id, via Wikidata; null when there is none.</summary>
    public async Task<(string Title, string Url)?> WikipediaArticleAsync(string imdbId, CancellationToken ct)
    {
        var query = ArticleQuery.Replace("IMDBID", Clean(imdbId), StringComparison.Ordinal);
        var data = await GetJsonAsync("https://query.wikidata.org/sparql?format=json&query=" + Uri.EscapeDataString(query), "application/sparql-results+json", ct).ConfigureAwait(false);
        var url = data?["results"]?["bindings"]?.AsArray().FirstOrDefault()?["article"]?["value"]?.ToString();
        if (url is null)
        {
            return null;
        }

        var title = Uri.UnescapeDataString(url[(url.LastIndexOf('/') + 1)..]).Replace('_', ' ');
        return (title, url);
    }

    /// <summary>
    /// The sections of a Wikipedia article that trivia comes from (production,
    /// background, design, effects, music, themes and the like) as plain text.
    /// Plot, reception, release and similar sections are left out.
    /// </summary>
    public async Task<string> WikipediaTriviaSectionsAsync(string title, CancellationToken ct)
    {
        var url = "https://en.wikipedia.org/w/api.php?action=query&prop=extracts&explaintext=1&exsectionformat=wiki"
            + "&redirects=1&format=json&formatversion=2&titles=" + Uri.EscapeDataString(title);
        var data = await GetJsonAsync(url, "application/json", ct).ConfigureAwait(false);
        var text = data?["query"]?["pages"]?.AsArray().FirstOrDefault()?["extract"]?.ToString() ?? string.Empty;
        return PickSections(text, MaxSectionChars);
    }

    internal static string PickSections(string article, int maxChars)
    {
        var sb = new StringBuilder();
        var keepTop = false; // inside a wanted level-2 section
        var keep = false;
        foreach (var line in article.Split('\n'))
        {
            var h = HeadingRegex().Match(line);
            if (h.Success)
            {
                var level = h.Groups[1].Value.Length;
                var name = h.Groups[2].Value;
                if (level == 2)
                {
                    keepTop = WantedRegex().IsMatch(name) && !UnwantedRegex().IsMatch(name);
                    keep = keepTop;
                }
                else
                {
                    keep = !UnwantedRegex().IsMatch(name) && (keepTop || WantedRegex().IsMatch(name));
                }

                if (keep)
                {
                    sb.Append('\n').Append(line.Trim()).Append('\n');
                }

                continue;
            }

            if (keep && line.Trim().Length > 0)
            {
                sb.Append(line.Trim()).Append('\n');
            }

            if (sb.Length >= maxChars)
            {
                break;
            }
        }

        return sb.Length > maxChars ? sb.ToString(0, maxChars) : sb.ToString();
    }

    private static string Clean(string id) => new(id.Where(char.IsLetterOrDigit).ToArray());

    // Wikidata and Wikipedia answer 429 when asked too quickly, so requests to each
    // host go one at a time with a pause between them, and a 429 is retried later.
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, DateTime> LastRequest = new();
    private static readonly TimeSpan[] Backoff = { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60) };

    internal static TimeSpan MinInterval(string host) =>
        host.Contains("wikidata", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromSeconds(1.5) : TimeSpan.FromSeconds(0.5);

    private async Task<JsonNode?> GetJsonAsync(string url, string accept, CancellationToken ct)
    {
        var host = new Uri(url).Host;
        for (var attempt = 0; ; attempt++)
        {
            await Gate.WaitAsync(ct).ConfigureAwait(false);
            HttpResponseMessage resp;
            try
            {
                if (LastRequest.TryGetValue(host, out var last))
                {
                    var wait = last + MinInterval(host) - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait, ct).ConfigureAwait(false);
                    }
                }

                using var client = _httpClientFactory.CreateClient();
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd(UserAgent);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
                resp = await client.SendAsync(req, ct).ConfigureAwait(false);
                LastRequest[host] = DateTime.UtcNow;
            }
            finally
            {
                Gate.Release();
            }

            using (resp)
            {
                var busy = resp.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.ServiceUnavailable;
                if (busy && attempt < Backoff.Length)
                {
                    var delay = resp.Headers.RetryAfter?.Delta is { } d && d <= TimeSpan.FromMinutes(2) ? d : Backoff[attempt];
                    _logger.LogInformation("{Host} asked to slow down; waiting {Seconds}s", host, (int)delay.TotalSeconds);
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                    continue;
                }

                resp.EnsureSuccessStatusCode();
                return JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
        }
    }

    public async Task<List<AwardRow>> WikidataAwardsAsync(string imdbId, CancellationToken ct)
    {
        var query = AwardsQuery.Replace("IMDBID", Clean(imdbId), StringComparison.Ordinal);
        var data = await GetJsonAsync("https://query.wikidata.org/sparql?format=json&query=" + Uri.EscapeDataString(query), "application/sparql-results+json", ct).ConfigureAwait(false);
        var rows = new List<AwardRow>();
        foreach (var b in data?["results"]?["bindings"]?.AsArray() ?? new JsonArray())
        {
            if (b is null)
            {
                continue;
            }

            rows.Add(new AwardRow
            {
                Result = b["kind"]?["value"]?.ToString() ?? string.Empty,
                Award = b["awardLabel"]?["value"]?.ToString() ?? string.Empty,
                For = b["forLabel"]?["value"]?.ToString(),
                Year = b["year"]?["value"]?.ToString(),
            });
        }

        return rows;
    }
}
