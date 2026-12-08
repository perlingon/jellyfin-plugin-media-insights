using System.Text.Json;
using Anthropic.Models.Messages;
using Jellyfin.Plugin.MediaInsights.Configuration;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// The web step of the renewal check, run on a small model (Haiku by default). Claude only
/// reports what each source says; the rules that decide the status are in <see cref="RenewalRules"/>.
/// </summary>
public static class RenewalPrompts
{
    private static Dictionary<string, JsonElement> Schema(object schema) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(schema))!;

    private static object SourceSchema(bool withTitle) => new
    {
        type = "object",
        properties = withTitle
            ? (object)new
            {
                title = new { type = "string" },
                url = new { type = "string" },
                publisher = new { type = "string" },
                date = new { type = "string", description = "Publication date, YYYY-MM-DD; empty when the page shows none." },
                kind = new { type = "string", @enum = new[] { "network", "trade", "other" } },
                says = new { type = "string", @enum = new[] { "revival", "reboot", "other" } },
                premiere = new { type = "string", description = "YYYY-MM-DD, YYYY-MM or YYYY when announced, else empty." },
            }
            : new
            {
                url = new { type = "string" },
                publisher = new { type = "string" },
                date = new { type = "string", description = "Publication date, YYYY-MM-DD; empty when the page shows none." },
                kind = new { type = "string", @enum = new[] { "network", "trade", "other" } },
                says = new { type = "string", @enum = new[] { "renewed", "final_season", "cancelled", "not_confirmed" } },
                season = new { type = "integer", description = "The season number the source names; 0 when it names none." },
                special = new { type = "boolean", description = "True when the source is about a special or film rather than a season." },
                premiere = new { type = "string", description = "YYYY-MM-DD, YYYY-MM or YYYY when the source announces one, else empty." },
                production = new { type = "string", description = "Production status the source states, e.g. \"Filming 2027\", else empty." },
            },
        required = withTitle
            ? new[] { "title", "url", "publisher", "date", "kind", "says", "premiere" }
            : new[] { "url", "publisher", "date", "kind", "says", "season", "special", "premiere", "production" },
        additionalProperties = false,
    };

    /// <summary>Ask what the web says about season <paramref name="nextSeason"/> of a series.</summary>
    public static ClaudeRequest CheckRequest(string title, int? year, string? network, int nextSeason, DateTime? lastAired, DateTime now, PluginConfiguration cfg)
    {
        var schema = new
        {
            type = "object",
            properties = new { sources = new { type = "array", items = SourceSchema(false) } },
            required = new[] { "sources" },
            additionalProperties = false,
        };
        var about = new[] { year?.ToString(System.Globalization.CultureInfo.InvariantCulture), network }.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        var show = $"\"{title}\"" + (about.Count > 0 ? $" ({string.Join(", ", about)})" : string.Empty);
        var prompt =
            $"Today is {now:yyyy-MM-dd}. Search the web for whether the TV series {show} has been renewed for season {nextSeason}, "
            + $"is ending, or was cancelled after season {nextSeason - 1}"
            + (lastAired is { } d ? $" (its latest episode aired {d:yyyy-MM-dd})" : string.Empty) + ". "
            + "Make sure each source is about this series and not another version or a remake with the same name. "
            + "List up to 6 relevant sources, newest first, and for each report only what that source itself says: "
            + "kind is \"network\" for the channel or streamer's own press site or account, \"trade\" for trade press "
            + "(Deadline, Variety, The Hollywood Reporter, TVLine, Broadcast, Chortle, Mediaweek, TV Tonight and the like), "
            + "\"other\" for everything else (fan sites, explainers, aggregators). "
            + "says is \"renewed\" only when the source reports an official renewal or order of that season, \"final_season\" when "
            + "it is officially the last, \"cancelled\" when officially cancelled or ended, and \"not_confirmed\" for "
            + "speculation, rumours, hopes or statements by cast or creators. A special, a film or a spin-off is not a season: "
            + "set special. Give a premiere or production status only when the source states it. Never guess; leave fields empty instead. "
            + "Reply with the JSON object only.";

        return new ClaudeRequest
        {
            Model = cfg.RenewalModel,
            MaxTokens = 8000,
            Messages = [new UserMessageParam { Content = prompt }],
            WebSearch = true,
            Output = new OutputConfig { Format = new JsonOutputFormat { Schema = Schema(schema) } },
        };
    }

    /// <summary>One search for revivals and reboots announced lately; matched to the library in code.</summary>
    public static ClaudeRequest RevivalNewsRequest(DateTime since, DateTime now, PluginConfiguration cfg)
    {
        var schema = new
        {
            type = "object",
            properties = new { revivals = new { type = "array", items = SourceSchema(true) } },
            required = new[] { "revivals" },
            additionalProperties = false,
        };
        var prompt =
            $"Today is {now:yyyy-MM-dd}. Search the web for TV series revivals, continuations and reboots of ended or cancelled "
            + $"series that were officially announced or ordered between {since:yyyy-MM-dd} and today. "
            + "List up to 25, each with the original series' title exactly as it is usually written, the source, its date "
            + "and kind (\"network\" for the channel or streamer itself, \"trade\" for trade press such as Deadline, Variety, "
            + "The Hollywood Reporter, TVLine or Broadcast, \"other\" for the rest), whether it is a revival (same story "
            + "continued) or a reboot, and the premiere when announced. Only new seasons or series: leave out films, specials "
            + "and one-off episodes. Only official announcements; no rumours or wishes. "
            + "Reply with the JSON object only.";
        return new ClaudeRequest
        {
            Model = cfg.RenewalModel,
            MaxTokens = 8000,
            Messages = [new UserMessageParam { Content = prompt }],
            WebSearch = true,
            Output = new OutputConfig { Format = new JsonOutputFormat { Schema = Schema(schema) } },
        };
    }

    private static string? Text(Message resp)
    {
        if (resp.StopReason != StopReason.EndTurn)
        {
            throw new InvalidOperationException($"Claude stopped early: {resp.StopReason}");
        }

        return resp.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;

    /// <summary>The sources from a <see cref="CheckRequest"/> reply.</summary>
    public static List<RenewalSource> ParseCheck(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("sources").EnumerateArray()
            .Select(e => new RenewalSource
            {
                Url = Str(e, "url") ?? string.Empty,
                Publisher = Str(e, "publisher"),
                Date = Str(e, "date"),
                Kind = Str(e, "kind") ?? "other",
                Says = Str(e, "says") ?? "not_confirmed",
                Season = e.TryGetProperty("season", out var s) && s.ValueKind == JsonValueKind.Number && s.GetInt32() > 0 ? s.GetInt32() : null,
                Special = e.TryGetProperty("special", out var sp) && sp.ValueKind == JsonValueKind.True,
                Premiere = Str(e, "premiere"),
                Production = Str(e, "production"),
            })
            .ToList();
    }

    public static List<RenewalSource> ParseCheck(Message resp) => Text(resp) is { } t ? ParseCheck(t) : new();

    /// <summary>The revivals from a <see cref="RevivalNewsRequest"/> reply: original title and the source.</summary>
    public static List<(string Title, RenewalSource Source)> ParseRevivals(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("revivals").EnumerateArray()
            .Where(e => Str(e, "title") is not null)
            .Select(e => (Str(e, "title")!, new RenewalSource
            {
                Url = Str(e, "url") ?? string.Empty,
                Publisher = Str(e, "publisher"),
                Date = Str(e, "date"),
                Kind = Str(e, "kind") ?? "other",
                Says = Str(e, "says") ?? "other",
                Premiere = Str(e, "premiere"),
            }))
            .ToList();
    }

    public static List<(string Title, RenewalSource Source)> ParseRevivals(Message resp) => Text(resp) is { } t ? ParseRevivals(t) : new();
}
