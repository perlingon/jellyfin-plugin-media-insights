using System.Globalization;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// The fixed wording of one language: the field headings and the renewal line's phrases.
/// {0} is a season number, a date or a year. Dates use {d}, {m}, {month}, {mon} (first three
/// letters of the month) and {y}; month names are part of the wording, so nothing depends on
/// the server's culture data.
/// </summary>
public sealed class UiText
{
    [JsonPropertyName("mood")] public string Mood { get; set; } = string.Empty;
    [JsonPropertyName("headsUp")] public string HeadsUp { get; set; } = string.Empty;
    [JsonPropertyName("awards")] public string Awards { get; set; } = string.Empty;
    [JsonPropertyName("trivia")] public string Trivia { get; set; } = string.Empty;
    [JsonPropertyName("quickTake")] public string QuickTake { get; set; } = string.Empty;
    [JsonPropertyName("more")] public string More { get; set; } = string.Empty;
    [JsonPropertyName("aiSummary")] public string AiSummary { get; set; } = string.Empty;
    [JsonPropertyName("source")] public string Source { get; set; } = string.Empty;
    [JsonPropertyName("monthNames")] public string MonthNames { get; set; } = string.Empty;
    [JsonPropertyName("dayFormat")] public string DayFormat { get; set; } = string.Empty;
    [JsonPropertyName("monthFormat")] public string MonthFormat { get; set; } = string.Empty;
    [JsonPropertyName("seasonConfirmed")] public string SeasonConfirmed { get; set; } = string.Empty;
    [JsonPropertyName("newSeasonConfirmed")] public string NewSeasonConfirmed { get; set; } = string.Empty;
    [JsonPropertyName("finalSeasonConfirmed")] public string FinalSeasonConfirmed { get; set; } = string.Empty;
    [JsonPropertyName("cancelledAfter")] public string CancelledAfter { get; set; } = string.Empty;
    [JsonPropertyName("cancelled")] public string Cancelled { get; set; } = string.Empty;
    [JsonPropertyName("notConfirmed")] public string NotConfirmed { get; set; } = string.Empty;
    [JsonPropertyName("nextNotConfirmed")] public string NextNotConfirmed { get; set; } = string.Empty;
    [JsonPropertyName("revivalConfirmed")] public string RevivalConfirmed { get; set; } = string.Empty;
    [JsonPropertyName("premieresDay")] public string PremieresDay { get; set; } = string.Empty;
    [JsonPropertyName("premieresMonth")] public string PremieresMonth { get; set; } = string.Empty;
    [JsonPropertyName("premieresYear")] public string PremieresYear { get; set; } = string.Empty;
    [JsonPropertyName("estimated")] public string Estimated { get; set; } = string.Empty;
    [JsonPropertyName("inDevelopment")] public string InDevelopment { get; set; } = string.Empty;
    [JsonPropertyName("writing")] public string Writing { get; set; } = string.Empty;
    [JsonPropertyName("filming")] public string Filming { get; set; } = string.Empty;
    [JsonPropertyName("filmingYear")] public string FilmingYear { get; set; } = string.Empty;
    [JsonPropertyName("postProduction")] public string PostProduction { get; set; } = string.Empty;
    [JsonPropertyName("wrapped")] public string Wrapped { get; set; } = string.Empty;

    /// <summary>The model that wrote this wording (null for the built-in English).</summary>
    [JsonPropertyName("model")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }

    public static readonly UiText English = new()
    {
        Mood = "Mood", HeadsUp = "Heads-up", Awards = "Awards", Trivia = "Trivia",
        QuickTake = "The quick take", More = "More", AiSummary = "AI summary", Source = "Source",
        MonthNames = "January February March April May June July August September October November December",
        DayFormat = "{d} {mon} {y}", MonthFormat = "{month} {y}",
        SeasonConfirmed = "Season {0} confirmed", NewSeasonConfirmed = "New season confirmed", FinalSeasonConfirmed = "Final season confirmed",
        CancelledAfter = "Cancelled after season {0}", Cancelled = "Cancelled",
        NotConfirmed = "Season {0} not yet confirmed", NextNotConfirmed = "Next season not yet confirmed", RevivalConfirmed = "Revival confirmed",
        PremieresDay = "Premieres {0}", PremieresMonth = "Premieres {0}", PremieresYear = "Premieres {0}", Estimated = "Estimated {0}",
        InDevelopment = "In development", Writing = "Writing", Filming = "Filming", FilmingYear = "Filming {0}",
        PostProduction = "In post-production", Wrapped = "Filming wrapped",
    };

    /// <summary>Why this wording can't be used (a missing placeholder, not 12 months...), or null when it can.</summary>
    public string? Problem()
    {
        foreach (var p in typeof(UiText).GetProperties().Where(p => p.PropertyType == typeof(string) && p.Name != nameof(Model)))
        {
            if (string.IsNullOrWhiteSpace((string?)p.GetValue(this)))
            {
                return p.Name + " is empty";
            }
        }

        if (MonthNames.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length != 12)
        {
            return "monthNames needs 12 names separated by spaces";
        }

        bool Has(string s, string token) => s.Contains(token, StringComparison.Ordinal);
        if (!Has(DayFormat, "{d}") || !Has(DayFormat, "{y}") || !(Has(DayFormat, "{m}") || Has(DayFormat, "{month}") || Has(DayFormat, "{mon}")))
        {
            return "dayFormat needs {d}, a month and {y}";
        }

        if (!Has(MonthFormat, "{y}") || !(Has(MonthFormat, "{m}") || Has(MonthFormat, "{month}") || Has(MonthFormat, "{mon}")))
        {
            return "monthFormat needs a month and {y}";
        }

        foreach (var (name, value) in new[]
        {
            ("seasonConfirmed", SeasonConfirmed), ("cancelledAfter", CancelledAfter), ("notConfirmed", NotConfirmed),
            ("premieresDay", PremieresDay), ("premieresMonth", PremieresMonth), ("premieresYear", PremieresYear),
            ("estimated", Estimated), ("filmingYear", FilmingYear),
        })
        {
            if (!Has(value, "{0}") || value.Replace("{0}", string.Empty, StringComparison.Ordinal).Contains('{', StringComparison.Ordinal))
            {
                return name + " needs exactly the placeholder {0}";
            }
        }

        return null;
    }
}

/// <summary>
/// The wording per language: English built in, the others written once per language in use
/// on the server and kept in the plugin's data folder (see <see cref="UiTextStore"/>).
/// </summary>
public static class UiTexts
{
    private static Dictionary<string, UiText> _all = new() { ["en"] = UiText.English };

    public static IReadOnlyDictionary<string, UiText> All => _all;

    /// <summary>Replace the non-English wording (English always stays built in).</summary>
    public static void Set(IReadOnlyDictionary<string, UiText> languages)
    {
        var next = new Dictionary<string, UiText> { ["en"] = UiText.English };
        foreach (var (code, text) in languages)
        {
            if (code != "en" && text.Problem() is null)
            {
                next[code] = text;
            }
        }

        _all = next;
    }

    /// <summary>The main language code ("sv-SE" → "sv", "nn"/"no" → "nb").</summary>
    public static string Main(string? language)
    {
        var main = (language ?? string.Empty).Trim().ToLowerInvariant().Replace('_', '-').Split('-')[0];
        return main is "no" or "nn" ? "nb" : main;
    }

    /// <summary>The key of the wording to use for a wanted language; "en" when there is none or interface translation is off.</summary>
    public static string Resolve(string? wanted)
    {
        if (Plugin.Instance is { } plugin && !plugin.Configuration.TranslateUi)
        {
            return "en";
        }

        var main = Main(wanted);
        return _all.ContainsKey(main) ? main : "en";
    }

    public static UiText Get(string? wanted) => _all[Resolve(wanted)];
}

/// <summary>Builds the parts of the renewal line in a language.</summary>
public static class RenewalText
{
    public static string Resolve(string? wanted) => UiTexts.Resolve(wanted);

    /// <summary>Production status as a short phrase: stage plus year for filming.</summary>
    public static string? Production(string? stage, int? year, string lang)
    {
        var p = UiTexts.Get(lang);
        var y = year?.ToString(CultureInfo.InvariantCulture);
        return stage switch
        {
            "in_development" => p.InDevelopment,
            "writing" => p.Writing,
            "filming" => y is null ? p.Filming : string.Format(CultureInfo.InvariantCulture, p.FilmingYear, y),
            "post_production" => p.PostProduction,
            "wrapped" => p.Wrapped,
            _ => null,
        };
    }

    private static string FormatDate(UiText p, string format, DateTime date)
    {
        var names = p.MonthNames.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var name = names.Length == 12 ? names[date.Month - 1] : date.Month.ToString(CultureInfo.InvariantCulture);
        return format
            .Replace("{d}", date.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{month}", name, StringComparison.Ordinal)
            .Replace("{mon}", name.Length > 3 ? name[..3] : name, StringComparison.Ordinal)
            .Replace("{m}", date.Month.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{y}", date.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    internal static string? Premiere(string? premiere, string? level, string lang)
    {
        if (string.IsNullOrEmpty(premiere))
        {
            return null;
        }

        var p = UiTexts.Get(lang);
        var inv = CultureInfo.InvariantCulture;
        string text;
        string template;
        if (DateTime.TryParseExact(premiere, "yyyy-MM-dd", inv, DateTimeStyles.None, out var day))
        {
            text = FormatDate(p, p.DayFormat, day);
            template = p.PremieresDay;
        }
        else if (DateTime.TryParseExact(premiere, "yyyy-MM", inv, DateTimeStyles.None, out var month))
        {
            text = FormatDate(p, p.MonthFormat, month);
            template = p.PremieresMonth;
        }
        else
        {
            text = premiere;
            template = p.PremieresYear;
        }

        return string.Format(inv, level == "estimated" ? p.Estimated : template, text);
    }
}
