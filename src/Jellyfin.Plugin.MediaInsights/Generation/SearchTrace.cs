using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Anthropic.Models.Messages;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>One web search inside a renewal check: what was asked and what it brought.</summary>
public class SearchStep
{
    [JsonPropertyName("q")]
    public string Query { get; set; } = string.Empty;

    /// <summary>Results the search returned.</summary>
    [JsonPropertyName("results")]
    public int Results { get; set; }

    /// <summary>Sources in the answer that first turned up in this search.</summary>
    [JsonPropertyName("new")]
    public int NewSources { get; set; }

    [JsonIgnore]
    public List<string> Urls { get; } = new();
}

/// <summary>
/// One renewal web check in searches.jsonl: the searches it made and after which of them the
/// outcome was already settled, to see whether the later searches change anything.
/// </summary>
public class SearchTraceEntry
{
    [JsonPropertyName("t")]
    public DateTime Time { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>"check" (is the next season confirmed?) or "details" (a season TMDB confirmed: final flag, filming, premiere).</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "check";

    [JsonPropertyName("season")]
    public int Season { get; set; }

    /// <summary>Searches made.</summary>
    [JsonPropertyName("used")]
    public int Used { get; set; }

    /// <summary>
    /// The first search after which the sources found so far already give the final outcome;
    /// 0 when no search was needed for it (nothing found at all counts as settled at 0).
    /// </summary>
    [JsonPropertyName("decidedAt")]
    public int DecidedAt { get; set; }

    /// <summary>State, and the premiere when there is one, e.g. "renewed 2027-late".</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; set; } = string.Empty;

    [JsonPropertyName("sources")]
    public int Sources { get; set; }

    [JsonPropertyName("searches")]
    public List<SearchStep> Searches { get; set; } = new();
}

public static class SearchTrace
{
    /// <summary>The web searches in a reply, in order, with the result URLs of each.</summary>
    public static List<SearchStep> Steps(Message resp)
    {
        try
        {
            return Steps(JsonNode.Parse(JsonSerializer.Serialize(resp.Content)));
        }
        catch (JsonException)
        {
            return new();
        }
    }

    internal static List<SearchStep> Steps(JsonNode? content)
    {
        var steps = new List<SearchStep>();
        var byId = new Dictionary<string, SearchStep>();
        Walk(content, steps, byId);
        return steps;
    }

    private static void Walk(JsonNode? node, List<SearchStep> steps, Dictionary<string, SearchStep> byId)
    {
        switch (node)
        {
            case JsonObject o when Str(o, "type") == "server_tool_use" && Str(o, "name") == "web_search":
                var step = new SearchStep { Query = o["input"] is JsonObject input ? Str(input, "query") ?? string.Empty : string.Empty };
                steps.Add(step);
                if (Str(o, "id") is { } id)
                {
                    byId[id] = step;
                }

                break;
            case JsonObject o when Str(o, "type") == "web_search_tool_result":
                var target = Str(o, "tool_use_id") is { } useId && byId.TryGetValue(useId, out var s) ? s : steps.LastOrDefault();
                if (target is not null && o["content"] is JsonArray results)
                {
                    foreach (var r in results.OfType<JsonObject>())
                    {
                        if (Str(r, "url") is { } url)
                        {
                            target.Urls.Add(RenewalPrompts.NormalizeUrl(url));
                        }
                    }

                    target.Results = target.Urls.Count;
                }

                break;
            case JsonObject o:
                foreach (var (_, child) in o)
                {
                    Walk(child, steps, byId);
                }

                break;
            case JsonArray a:
                foreach (var child in a)
                {
                    Walk(child, steps, byId);
                }

                break;
        }
    }

    /// <summary>
    /// Fills in which search first found each source, and after which search the sources found
    /// so far already give the same outcome as all of them. A source no search result lists
    /// counts as found by the last search.
    /// </summary>
    public static SearchTraceEntry Build(List<SearchStep> steps, IReadOnlyList<RenewalSource> sources, Func<IReadOnlyList<RenewalSource>, string> outcome)
    {
        var foundAt = sources.Select(src =>
        {
            var url = RenewalPrompts.NormalizeUrl(src.Url);
            var i = steps.FindIndex(st => st.Urls.Contains(url));
            return i >= 0 ? i + 1 : steps.Count;
        }).ToList();
        for (var i = 0; i < steps.Count; i++)
        {
            steps[i].NewSources = foundAt.Count(f => f == i + 1);
        }

        var final = outcome(sources);
        var decidedAt = steps.Count;
        for (var k = 0; k < steps.Count; k++)
        {
            if (outcome(sources.Where((_, j) => foundAt[j] <= k).ToList()) == final)
            {
                decidedAt = k;
                break;
            }
        }

        return new SearchTraceEntry { Used = steps.Count, DecidedAt = decidedAt, Outcome = final, Sources = sources.Count, Searches = steps };
    }

    private static string? Str(JsonObject o, string name) =>
        o[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
}
