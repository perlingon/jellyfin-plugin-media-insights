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
    [JsonPropertyName("consensus")] public string Consensus { get; set; } = string.Empty;
    [JsonPropertyName("more")] public string More { get; set; } = string.Empty;
    [JsonPropertyName("aiSummary")] public string AiSummary { get; set; } = string.Empty;
    [JsonPropertyName("source")] public string Source { get; set; } = string.Empty;
    [JsonPropertyName("sources")] public string Sources { get; set; } = string.Empty;
    [JsonPropertyName("monthNames")] public string MonthNames { get; set; } = string.Empty;
    [JsonPropertyName("dayFormat")] public string DayFormat { get; set; } = string.Empty;
    [JsonPropertyName("monthFormat")] public string MonthFormat { get; set; } = string.Empty;
    [JsonPropertyName("seasonConfirmed")] public string SeasonConfirmed { get; set; } = string.Empty;
    [JsonPropertyName("newSeasonConfirmed")] public string NewSeasonConfirmed { get; set; } = string.Empty;
    [JsonPropertyName("finalSeasonConfirmed")] public string FinalSeasonConfirmed { get; set; } = string.Empty;
    [JsonPropertyName("seasonConfirmedFinal")] public string SeasonConfirmedFinal { get; set; } = string.Empty;
    [JsonPropertyName("seasonsConfirmed")] public string SeasonsConfirmed { get; set; } = string.Empty;
    [JsonPropertyName("seasonsConfirmedFinal")] public string SeasonsConfirmedFinal { get; set; } = string.Empty;
    [JsonPropertyName("seasonDetail")] public string SeasonDetail { get; set; } = string.Empty;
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
    [JsonPropertyName("filmed")] public string Filmed { get; set; } = string.Empty;
    [JsonPropertyName("earlyYear")] public string EarlyYear { get; set; } = string.Empty;
    [JsonPropertyName("midYear")] public string MidYear { get; set; } = string.Empty;
    [JsonPropertyName("lateYear")] public string LateYear { get; set; } = string.Empty;
    [JsonPropertyName("oftenActsWith")] public string OftenActsWith { get; set; } = string.Empty;
    [JsonPropertyName("directedBy")] public string DirectedBy { get; set; } = string.Empty;
    [JsonPropertyName("directsOften")] public string DirectsOften { get; set; } = string.Empty;
    [JsonPropertyName("keepsComingBack")] public string KeepsComingBack { get; set; } = string.Empty;
    [JsonPropertyName("filmCount")] public string FilmCount { get; set; } = string.Empty;
    [JsonPropertyName("filmsOfCollection")] public string FilmsOfCollection { get; set; } = string.Empty;

    /// <summary>The model that wrote this wording (null for the built-in English).</summary>
    [JsonPropertyName("model")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }

    public static readonly UiText English = new()
    {
        Mood = "Mood", HeadsUp = "Heads-up", Awards = "Awards", Trivia = "Trivia",
        QuickTake = "The quick take", Consensus = "Consensus", More = "More", AiSummary = "AI summary", Source = "Source", Sources = "Sources",
        MonthNames = "January February March April May June July August September October November December",
        DayFormat = "{d} {mon} {y}", MonthFormat = "{month} {y}",
        SeasonConfirmed = "Season {0} confirmed", NewSeasonConfirmed = "New season confirmed", FinalSeasonConfirmed = "Final season confirmed", SeasonConfirmedFinal = "Season {0} confirmed as final",
        SeasonsConfirmed = "Seasons {0}–{1} confirmed", SeasonsConfirmedFinal = "Seasons {0}–{1} confirmed as final", SeasonDetail = "Season {0} {1}",
        CancelledAfter = "Cancelled after season {0}", Cancelled = "Cancelled",
        NotConfirmed = "Season {0} not yet confirmed", NextNotConfirmed = "Next season not yet confirmed", RevivalConfirmed = "Revival confirmed",
        PremieresDay = "Premieres {0}", PremieresMonth = "Premieres {0}", PremieresYear = "Premieres {0}", Estimated = "Estimated {0}",
        InDevelopment = "In development", Writing = "Writing", Filming = "Filming", FilmingYear = "Filming {0}",
        PostProduction = "In post-production", Wrapped = "Filming wrapped", Filmed = "Filmed {0}",
        EarlyYear = "early {0}", MidYear = "mid {0}", LateYear = "late {0}",
        OftenActsWith = "Often acts with", DirectedBy = "Directed by", DirectsOften = "Often directs", KeepsComingBack = "Keeps coming back in",
        FilmCount = "{0} films", FilmsOfCollection = "{0} of {1} films",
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
            ("seasonConfirmed", SeasonConfirmed), ("seasonConfirmedFinal", SeasonConfirmedFinal), ("cancelledAfter", CancelledAfter), ("notConfirmed", NotConfirmed),
            ("premieresDay", PremieresDay), ("premieresMonth", PremieresMonth), ("premieresYear", PremieresYear),
            ("estimated", Estimated), ("filmingYear", FilmingYear), ("filmed", Filmed),
            ("earlyYear", EarlyYear), ("midYear", MidYear), ("lateYear", LateYear), ("filmCount", FilmCount),
        })
        {
            if (!Has(value, "{0}") || value.Replace("{0}", string.Empty, StringComparison.Ordinal).Contains('{', StringComparison.Ordinal))
            {
                return name + " needs exactly the placeholder {0}";
            }
        }

        foreach (var (name, value) in new[] { ("seasonsConfirmed", SeasonsConfirmed), ("seasonsConfirmedFinal", SeasonsConfirmedFinal), ("seasonDetail", SeasonDetail), ("filmsOfCollection", FilmsOfCollection) })
        {
            if (!Has(value, "{0}") || !Has(value, "{1}")
                || value.Replace("{0}", string.Empty, StringComparison.Ordinal).Replace("{1}", string.Empty, StringComparison.Ordinal).Contains('{', StringComparison.Ordinal))
            {
                return name + " needs exactly the placeholders {0} and {1}";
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
        if (Plugin.Instance is { } plugin && !plugin.Configuration.TranslateUiOn())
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
    /// <summary>"early 2027", "mid 2027" or "late 2027" (January-April, May-August, September-December).</summary>
    /// <summary>"Estimated late 2027" → "estimated late 2027", to follow "Season 17".</summary>
    internal static string LowerFirst(string text, string lang)
    {
        if (text.Length == 0 || lang.StartsWith("de", StringComparison.OrdinalIgnoreCase))
        {
            return text; // German capitalises nouns: leave it as written
        }

        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(lang);
        }
        catch (CultureNotFoundException)
        {
            culture = CultureInfo.InvariantCulture;
        }

        return char.ToLower(text[0], culture) + text[1..];
    }

    internal static string PartOfYear(DateTime date, string lang)
    {
        var p = UiTexts.Get(lang);
        var template = date.Month <= 4 ? p.EarlyYear : date.Month <= 8 ? p.MidYear : p.LateYear;
        return string.Format(CultureInfo.InvariantCulture, template, date.Year.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The production part of the line: "Filmed mid 2026" once filming that started in a known
    /// month should be over, else "Filming 2026" and the like.
    /// </summary>
    public static string? Production(string? stage, int? year, string lang, string? filmingStart, DateTime now, string? filmingEnd = null)
    {
        var inv = CultureInfo.InvariantCulture;
        var p = UiTexts.Get(lang);
        var done = stage is "wrapped" or "post_production";
        if (stage is "filming" or "wrapped" or "post_production"
            && DateTime.TryParseExact(filmingStart, "yyyy-MM", inv, DateTimeStyles.None, out var start)
            && (done || start.AddMonths(RenewalRules.FilmingMonths) <= now))
        {
            return string.Format(inv, p.Filmed, PartOfYear(start, lang));
        }

        // Filming known to be over: when it wrapped, else the year it was filmed.
        if (done && DateTime.TryParseExact(filmingEnd, "yyyy-MM", inv, DateTimeStyles.None, out var end))
        {
            return string.Format(inv, p.Filmed, PartOfYear(end, lang));
        }

        // "Filming 2025" read in 2026: that year is over, so it was filmed then.
        if (year is { } y && (done || (stage == "filming" && y < now.Year)))
        {
            return string.Format(inv, p.Filmed, y.ToString(inv));
        }

        return Production(stage, year, lang);
    }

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

    /// <summary>
    /// A date or month written the way the server's culture data writes it in a language
    /// ("4. März 2027", "juni 2028"), or null when the server has no culture data for it
    /// (then the wording's own formats and month names are used). English keeps the built-in form.
    /// </summary>
    internal static string? CultureDate(string lang, DateTime date, bool withDay)
    {
        if (CultureDates(lang) is not { } c)
        {
            return null;
        }

        return Fill(withDay ? c.DayFormat : c.MonthFormat, date, withDay ? c.GenitiveNames : c.MonthNames, c.ShortNames);
    }

    /// <summary>Formats and month names from the server's culture data, converted to the wording's tokens.</summary>
    internal sealed record CultureDateParts(string DayFormat, string MonthFormat, string[] MonthNames, string[] GenitiveNames, string[] ShortNames);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, CultureDateParts?> CultureCache = new();

    internal static CultureDateParts? CultureDates(string lang) => lang == "en" ? null : CultureCache.GetOrAdd(lang, ReadCulture);

    private static CultureDateParts? ReadCulture(string lang)
    {
        try
        {
            var culture = CultureInfo.CreateSpecificCulture(lang);
            var f = culture.DateTimeFormat;
            if (string.IsNullOrEmpty(culture.Name) || f.MonthNames[0] == CultureInfo.InvariantCulture.DateTimeFormat.MonthNames[0])
            {
                return null;
            }

            var day = ToTokens(f.LongDatePattern);
            var month = ToTokens(f.YearMonthPattern);
            bool HasMonth(string s) => s.Contains("{m}", StringComparison.Ordinal) || s.Contains("{month}", StringComparison.Ordinal) || s.Contains("{mon}", StringComparison.Ordinal);
            if (!day.Contains("{d}", StringComparison.Ordinal) || !day.Contains("{y}", StringComparison.Ordinal) || !HasMonth(day)
                || !month.Contains("{y}", StringComparison.Ordinal) || !HasMonth(month))
            {
                return null;
            }

            var genitive = f.MonthGenitiveNames.Take(12).Select((n, i) => string.IsNullOrEmpty(n) ? f.MonthNames[i] : n).ToArray();
            var shortNames = f.AbbreviatedMonthGenitiveNames.Take(12).Select((n, i) => (string.IsNullOrEmpty(n) ? f.AbbreviatedMonthNames[i] : n).TrimEnd('.')).ToArray();
            return new CultureDateParts(day, month, f.MonthNames.Take(12).ToArray(), genitive, shortNames);
        }
        catch (Exception e) when (e is CultureNotFoundException or ArgumentException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>A .NET date pattern ("dddd, d. MMMM yyyy") as wording tokens without the weekday ("{d}. {month} {y}").</summary>
    internal static string ToTokens(string pattern)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < pattern.Length;)
        {
            var c = pattern[i];
            if (c is '\'' or '"')
            {
                var end = pattern.IndexOf(c, i + 1);
                end = end < 0 ? pattern.Length : end;
                sb.Append(pattern, i + 1, end - i - 1);
                i = end + 1;
                continue;
            }

            if (c == '\\' && i + 1 < pattern.Length)
            {
                sb.Append(pattern[i + 1]);
                i += 2;
                continue;
            }

            var run = 1;
            while (i + run < pattern.Length && pattern[i + run] == c)
            {
                run++;
            }

            sb.Append(c switch
            {
                'd' => run <= 2 ? "{d}" : string.Empty,
                'M' => run >= 4 ? "{month}" : run == 3 ? "{mon}" : "{m}",
                'y' => "{y}",
                _ when char.IsLetter(c) => string.Empty,
                _ => new string(c, run),
            });
            i += run;
        }

        return sb.ToString().Trim(' ', ',', '\u060C');
    }

    private static string Fill(string format, DateTime date, string[] names, string[] shortNames) => format
        .Replace("{d}", date.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{month}", names[date.Month - 1], StringComparison.Ordinal)
        .Replace("{mon}", shortNames[date.Month - 1], StringComparison.Ordinal)
        .Replace("{m}", date.Month.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{y}", date.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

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
            text = CultureDate(lang, day, true) ?? FormatDate(p, p.DayFormat, day);
            template = p.PremieresDay;
        }
        else if (DateTime.TryParseExact(premiere, "yyyy-MM", inv, DateTimeStyles.None, out var month))
        {
            text = CultureDate(lang, month, false) ?? FormatDate(p, p.MonthFormat, month);
            template = p.PremieresMonth;
        }
        else if (RenewalRules.PartOfYear(premiere) is { } part)
        {
            text = PartOfYear(part, lang);
            template = p.PremieresYear;
        }
        else
        {
            text = premiere;
            template = p.PremieresYear;
        }

        if (level == "estimated")
        {
            // An estimate never names a month: early, mid or late in the year.
            var when = DateTime.TryParseExact(premiere, "yyyy-MM-dd", inv, DateTimeStyles.None, out var d) ? d
                : DateTime.TryParseExact(premiere, "yyyy-MM", inv, DateTimeStyles.None, out var m) ? m
                : RenewalRules.PartOfYear(premiere);
            return string.Format(inv, p.Estimated, when is { } w ? PartOfYear(w, lang) : premiere);
        }

        return string.Format(inv, template, text);
    }
}
