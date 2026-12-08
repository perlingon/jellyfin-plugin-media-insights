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
                kind = new { type = "string", @enum = new[] { "network", "production", "trade", "other" } },
                says = new { type = "string", @enum = new[] { "revival", "reboot", "other" } },
                premiere = new { type = "string", description = "YYYY-MM-DD, YYYY-MM or YYYY when announced, else empty." },
            }
            : new
            {
                url = new { type = "string" },
                publisher = new { type = "string" },
                date = new { type = "string", description = "Publication date, YYYY-MM-DD; empty when the page shows none." },
                kind = new { type = "string", @enum = new[] { "network", "production", "trade", "other" } },
                says = new { type = "string", @enum = new[] { "renewed", "final_season", "cancelled", "not_confirmed" } },
                season = new { type = "integer", description = "The season number the source names (the first one of a multi-season order); 0 when it names none." },
                season_to = new { type = "integer", description = "For an order of several seasons at once (e.g. seasons 16 to 19, or four more seasons), the last season it covers; else 0." },
                special = new { type = "boolean", description = "True when the source is about a special or film rather than a season." },
                premiere = new { type = "string", description = "YYYY-MM-DD, YYYY-MM or YYYY when the source announces one; YYYY-early, YYYY-mid or YYYY-late when it names a part of the year or a slot (midseason, winter, spring = early; summer = mid; fall, autumn = late); else empty." },
                production_stage = new { type = "string", @enum = new[] { "", "in_development", "writing", "filming", "post_production", "wrapped" }, description = "The furthest production stage the source states for that season (wrapped or post_production once filming is over), else empty." },
                production_year = new { type = "integer", description = "The year the source gives for that stage (e.g. filming in 2027); 0 when none." },
                production_date = new { type = "string", description = "When that stage started (for wrapped: when filming wrapped), as YYYY-MM or YYYY-MM-DD, only when the source states it (e.g. filming began in June 2026), else empty." },
            },
        required = withTitle
            ? new[] { "title", "url", "publisher", "date", "kind", "says", "premiere" }
            : new[] { "url", "publisher", "date", "kind", "says", "season", "season_to", "special", "premiere", "production_stage", "production_year", "production_date" },
        additionalProperties = false,
    };

    /// <summary>
    /// The searches to make, fitted to the allowed number so that the next season, its
    /// cancellation and a multi-season order are all covered even with one or two searches.
    /// </summary>
    internal static string SearchPlan(string title, int nextSeason, int maxSearches)
    {
        var season = $"\"{title} season {nextSeason} renewed or cancelled\" (\"series {nextSeason}\" for British shows)";
        var order = $"\"{title} renewed through season\" (multi-season orders)";
        return maxSearches switch
        {
            1 => $"You have one search: \"{title} season {nextSeason} renewed cancelled renewed through\". ",
            2 => $"You have two searches: first {season}, then {order}. ",
            _ => $"You have up to {maxSearches} searches. Start with {season}, then {order}; "
                + "use the rest only for what is still missing, such as the premiere date or filming, or the original press release behind a report. ",
        };
    }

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
            + SearchPlan(title, nextSeason, Math.Clamp(cfg.RenewalMaxSearches, 1, 5))
            + "Long-running series are often ordered several seasons at once (\"renewed through season 19\", \"four more seasons\"), "
            + "possibly a year or more ago: report such an order with season and season_to. "
            + "An announced premiere date or slot for that season also confirms it. Prefer the broadcaster's own press releases and trade press over "
            + "fan sites, explainers and Wikipedia; when Wikipedia or an aggregator mentions a renewal or cancellation, find and "
            + "list the original press release or trade article it is based on. "
            + "List up to 8 relevant sources, newest first, and for each report only what that source itself says: "
            + "kind is \"network\" for the channel or streamer's own press site or account, \"production\" for the production "
            + "company's or studio's own site or account, \"trade\" for trade press "
            + "(Deadline, Variety, The Hollywood Reporter, TVLine, Broadcast, Chortle, Mediaweek, TV Tonight and the like), "
            + "\"other\" for everything else (fan sites, explainers, aggregators). "
            + "says is \"renewed\" only when the source reports an official renewal or order of that season, \"final_season\" when "
            + "it is officially the last, \"cancelled\" when officially cancelled or ended, and \"not_confirmed\" for "
            + "speculation, rumours, hopes or statements by cast or creators. A special, a film or a spin-off is not a season: "
            + "set special. Give a premiere or production status only when the source states it. Never guess; leave fields empty instead. "
            + "Reply with the JSON object only.";

        return new ClaudeRequest
        {
            Model = FixedSettings.RenewalModel,
            MaxTokens = 8000,
            Messages = [new UserMessageParam { Content = prompt }],
            WebSearch = true,
            MaxSearches = Math.Clamp(cfg.RenewalMaxSearches, 1, 5),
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
            Model = FixedSettings.RenewalModel,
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

        return FinalText(resp.Content.Select(b => b.Value).ToList());
    }

    /// <summary>
    /// The reply's answer: all text after the last search, joined. With web search the answer
    /// can arrive in several text blocks (one per cited passage), so the last block alone may be
    /// only the end of the JSON.
    /// </summary>
    internal static string? FinalText(IReadOnlyList<object> blocks)
    {
        var start = 0;
        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is not TextBlock)
            {
                start = i + 1;
            }
        }

        var text = string.Concat(blocks.Skip(start).OfType<TextBlock>().Select(t => t.Text));
        return text.Length > 0 ? text : blocks.OfType<TextBlock>().LastOrDefault()?.Text;
    }

    /// <summary>The raw answer, shortened, for the log when nothing usable came back.</summary>
    public static string RawAnswer(Message resp) =>
        (FinalText(resp.Content.Select(b => b.Value).ToList()) ?? "(no text)") is var t && t.Length > 500 ? t[..500] + "…" : t;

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
                SeasonTo = e.TryGetProperty("season_to", out var st) && st.ValueKind == JsonValueKind.Number && st.GetInt32() > 0 ? st.GetInt32() : null,
                Special = e.TryGetProperty("special", out var sp) && sp.ValueKind == JsonValueKind.True,
                Premiere = RenewalRules.NormalizePremiere(Str(e, "premiere")),
                ProductionStage = Str(e, "production_stage"),
                ProductionYear = e.TryGetProperty("production_year", out var py) && py.ValueKind == JsonValueKind.Number && py.GetInt32() > 1900 ? py.GetInt32() : null,
                ProductionDate = Str(e, "production_date"),
            })
            .ToList();
    }

    public static List<RenewalSource> ParseCheck(Message resp)
    {
        var sources = Text(resp) is { } t ? ParseCheck(t) : new();
        FillDates(sources, PageAges(resp));
        Classify(sources);
        return sources;
    }

    // Broadcasters' and streamers' own press sites, and trade press. The model's own label
    // is kept unless the site is on one of these lists, which win.
    private static readonly string[] NetworkSites =
    {
        "bbc.co.uk", "bbc.com", "channel4.com", "itv.com", "itvx.com", "sky.com", "skygroup.sky", "channel5.com", "paramount.co.uk",
        "press.hulu.com", "apple.com", "netflix.com", "about.netflix.com", "aboutamazon.com", "press.amazonstudios.com",
        "nbcuniversal.com", "nbcumv.com", "paramountpressexpress.com", "cbspressexpress.com", "cbs.com", "nbc.com", "fox.com",
        "foxflash.com", "abc.com", "dgepress.com", "fxnetworks.com", "fxpress.com", "hbo.com", "max.com", "press.wbd.com", "wbd.com",
        "amcnetworks.com", "pbs.org", "pressroom.pbs.org", "showtime.com", "starz.com", "peacocktv.com", "disneyplus.com",
        "abc.net.au", "sbs.com.au", "stan.com.au", "binge.com.au", "foxtel.com.au", "cbc.ca", "crave.ca", "rte.ie", "svt.se", "dr.dk", "nrk.no",
    };

    private static readonly string[] TradeSites =
    {
        "deadline.com", "variety.com", "hollywoodreporter.com", "tvline.com", "thewrap.com", "indiewire.com", "vulture.com",
        "broadcastnow.co.uk", "chortle.co.uk", "comedy.co.uk", "radiotimes.com", "televisual.com", "c21media.net", "tbivision.com",
        "realscreen.com", "rte.ie", "mediaweek.com.au", "tvtonight.com.au", "tvblackbox.com.au", "tvcentral.com.au", "if.com.au",
        "mediaspy.org", "ew.com", "tvinsider.com", "tvguide.com", "screendaily.com", "playbackonline.ca", "kidscreen.com",
        "rollingstone.com", "nme.com", "guardian.co.uk", "theguardian.com", "programminginsider.com", "cynopsis.com",
        "digitalspy.com", "geektown.co.uk",
    };

    internal static string Host(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant().Replace("www.", string.Empty, StringComparison.Ordinal) : string.Empty;

    private static bool OnSite(string host, string site) => host == site || host.EndsWith("." + site, StringComparison.Ordinal);

    internal static void Classify(List<RenewalSource> sources)
    {
        foreach (var s in sources)
        {
            var host = Host(s.Url);
            if (NetworkSites.Any(site => OnSite(host, site)))
            {
                s.Kind = "network";
            }
            else if (TradeSites.Any(site => OnSite(host, site)))
            {
                s.Kind = "trade";
            }
        }
    }

    /// <summary>
    /// The model often leaves the publication date empty; the web search results carry the
    /// page's date (page_age), so fill it in from there by URL.
    /// </summary>
    internal static void FillDates(List<RenewalSource> sources, Dictionary<string, string> pageAges)
    {
        foreach (var s in sources.Where(s => TmdbShow.Date(s.Date) is null))
        {
            if (pageAges.TryGetValue(NormalizeUrl(s.Url), out var age) && ParsePageAge(age) is { } d)
            {
                s.Date = d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (DateFromUrl(s.Url) is { } fromUrl)
            {
                s.Date = fromUrl.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>
    /// The date many news sites put in their URLs: ".../2025/04/02/...", ".../2025-04-02/..." or
    /// ".../2025/04/..." (taken as the 1st). A bare year is too vague and is not used.
    /// </summary>
    internal static DateTime? DateFromUrl(string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        var m = System.Text.RegularExpressions.Regex.Match(url, @"/((?:19|20)\d\d)[/-](0[1-9]|1[0-2])(?:[/-](0[1-9]|[12]\d|3[01]))?(?=[/-]|$)");
        if (!m.Success)
        {
            return null;
        }

        var year = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var month = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        var day = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) : 1;
        return day <= DateTime.DaysInMonth(year, month) ? new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc) : null;
    }


    internal static string NormalizeUrl(string url) =>
        url.Trim().Split('#')[0].Split('?')[0].TrimEnd('/').Replace("://www.", "://", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();

    /// <summary>"May 12, 2026", "2026-05-12" or an ISO time; relative ages ("3 days ago") are not used.</summary>
    internal static DateTime? ParsePageAge(string? age)
    {
        if (string.IsNullOrWhiteSpace(age))
        {
            return null;
        }

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return DateTime.TryParse(age.Trim(), inv, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d.Date : null;
    }

    /// <summary>url → page_age from every web search result in the reply.</summary>
    internal static Dictionary<string, string> PageAges(Message resp)
    {
        var ages = new Dictionary<string, string>();
        try
        {
            Walk(System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(resp.Content)), ages);
        }
        catch (JsonException)
        {
        }

        return ages;
    }

    internal static void Walk(System.Text.Json.Nodes.JsonNode? node, Dictionary<string, string> ages)
    {
        switch (node)
        {
            case System.Text.Json.Nodes.JsonObject o:
                if (o["url"]?.GetValueKind() == JsonValueKind.String && o["page_age"]?.GetValueKind() == JsonValueKind.String)
                {
                    ages.TryAdd(NormalizeUrl(o["url"]!.GetValue<string>()), o["page_age"]!.GetValue<string>());
                }

                foreach (var (_, child) in o)
                {
                    Walk(child, ages);
                }

                break;
            case System.Text.Json.Nodes.JsonArray a:
                foreach (var child in a)
                {
                    Walk(child, ages);
                }

                break;
        }
    }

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
