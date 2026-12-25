using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// Reads and writes insights. The .nfo file next to the media is the source of
/// truth (a &lt;mediainsights&gt; block; Jellyfin keeps unknown elements when
/// it rewrites an nfo). A JSON copy in the plugin's data folder covers titles
/// without an nfo.
/// </summary>
public partial class InsightsStore
{
    public const string BlockTag = "mediainsights";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _dataDir;
    private readonly ILogger<InsightsStore> _logger;

    public InsightsStore(IApplicationPaths paths, ILogger<InsightsStore> logger)
    {
        _dataDir = Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "items");
        _logger = logger;
    }

    [GeneratedRegex(@"\s*<mediainsights\b[^>]*?(/>|>.*?</mediainsights>)", RegexOptions.Singleline)]
    private static partial Regex BlockRegex();

    [GeneratedRegex(@"</(movie|tvshow)>\s*$")]
    private static partial Regex RootEndRegex();

    private static readonly object HeadlineTagLock = new();

    private string HeadlineTagsPath => Path.Combine(_dataDir, "..", "headline-tags.json");

    /// <summary>The headline tags the plugin itself added to a title, comma-separated (so only those are ever removed).</summary>
    public string? ReadHeadlineTag(Guid id)
    {
        lock (HeadlineTagLock)
        {
            return ReadHeadlineTags().GetValueOrDefault(id.ToString("N"));
        }
    }

    public void WriteHeadlineTag(Guid id, string? tag)
    {
        lock (HeadlineTagLock)
        {
            var all = ReadHeadlineTags();
            if (tag is null)
            {
                if (!all.Remove(id.ToString("N")))
                {
                    return;
                }
            }
            else
            {
                all[id.ToString("N")] = tag;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(HeadlineTagsPath)!);
            File.WriteAllText(HeadlineTagsPath + ".tmp", JsonSerializer.Serialize(all, JsonOptions));
            File.Move(HeadlineTagsPath + ".tmp", HeadlineTagsPath, true);
        }
    }

    private Dictionary<string, string> ReadHeadlineTags()
    {
        try
        {
            return File.Exists(HeadlineTagsPath)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(HeadlineTagsPath)) ?? new()
                : new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    /// <summary>Add or remove a &lt;tag&gt; in the title's nfo (exact match only), so a metadata refresh keeps the tag.</summary>
    public void SetNfoTag(BaseItem item, string? add, string? remove)
    {
        var nfo = NfoPath(item);
        if (nfo is null)
        {
            return;
        }

        try
        {
            var (text, bom) = ReadText(nfo);
            var updated = SetTag(text, add, remove);
            if (updated == text)
            {
                return;
            }

            var tmp = nfo + ".tmp";
            using (var fs = File.Create(tmp))
            {
                if (bom)
                {
                    fs.Write(new byte[] { 0xEF, 0xBB, 0xBF });
                }

                fs.Write(Encoding.UTF8.GetBytes(updated));
            }

            File.Move(tmp, nfo, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Media Insights: could not update the tags in {Path}: {Message}", nfo, e.Message);
        }
    }

    internal static string SetTag(string text, string? add, string? remove)
    {
        if (remove is not null && remove != add)
        {
            text = Regex.Replace(text, @"[ \t]*<tag>\s*" + Regex.Escape(remove) + @"\s*</tag>[ \t]*\r?\n?", string.Empty);
        }

        if (add is not null && !Regex.IsMatch(text, @"<tag>\s*" + Regex.Escape(add) + @"\s*</tag>"))
        {
            var ends = RootEndRegex().Matches(text);
            if (ends.Count > 0)
            {
                var pos = ends[^1].Index;
                text = text[..pos].TrimEnd() + "\n  <tag>" + System.Security.SecurityElement.Escape(add) + "</tag>\n" + text[pos..];
            }
        }

        return text;
    }

    public static string? NfoPath(BaseItem item)
    {
        if (string.IsNullOrEmpty(item.Path))
        {
            return null;
        }

        IEnumerable<string> candidates = item is Series
            ? new[] { Path.Combine(item.Path, "tvshow.nfo") }
            : new[]
            {
                // movie.nfo first: that is the one Jellyfin itself reads and writes.
                Path.Combine(Path.GetDirectoryName(item.Path) ?? string.Empty, "movie.nfo"),
                Path.Combine(item.Path, "movie.nfo"), // DVD/BD folder
                Path.ChangeExtension(item.Path, ".nfo"),
            };

        // Skip files that aren't Kodi/Jellyfin metadata (e.g. a release .nfo with a text banner).
        return candidates.FirstOrDefault(p => File.Exists(p) && IsMetadataNfo(p));
    }

    internal static bool IsMetadataNfo(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            return text.Contains("</movie>", StringComparison.OrdinalIgnoreCase)
                || text.Contains("</tvshow>", StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
    }

    public Insights? Read(BaseItem item)
    {
        var data = ReadStored(item);
        if (data is not null)
        {
            data.Title ??= item.Name;
            data.Label = Insights.CurrentLabel(data.Label);
            data.Mood = Insights.Capitalize(data.Mood);
            data.Year ??= item.ProductionYear;
        }

        return data;
    }

    private Insights? ReadStored(BaseItem item)
    {
        var nfo = NfoPath(item);
        if (nfo is not null)
        {
            var fromNfo = ReadNfo(nfo);
            if (fromNfo is not null)
            {
                // Before 1.26.3.0 a skipped title's .nfo block held only the skip flag; the JSON
                // file has its plot and trivia.
                if (fromNfo.Skip is not null && fromNfo.PlotSource is null && ReadJson(item) is { Skip: not null } full)
                {
                    return full;
                }

                // .nfo blocks written before 1.16.2.0 lack the one-time check flags; the JSON file has them.
                if (fromNfo.PartVersions is null || !fromNfo.EndTagChecked || !fromNfo.LostGemChecked)
                {
                    var stored = ReadJson(item);
                    fromNfo.PartVersions ??= stored?.PartVersions;
                    fromNfo.EndTagChecked |= stored?.EndTagChecked == true;
                    fromNfo.LostGemChecked |= stored?.LostGemChecked == true;
                }

                return fromNfo;
            }
        }

        return ReadJson(item);
    }

    private Insights? ReadJson(BaseItem item)
    {
        var json = JsonPath(item);
        if (!File.Exists(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Insights>(File.ReadAllText(json));
        }
        catch (JsonException e)
        {
            _logger.LogWarning(e, "Unreadable insights file {Path}", json);
            return null;
        }
    }

    public void Write(BaseItem item, Insights data, bool writeNfo)
    {
        data.Title = item.Name;
        data.Year = item.ProductionYear;
        Directory.CreateDirectory(_dataDir);
        var json = JsonPath(item);
        File.WriteAllText(json + ".tmp", JsonSerializer.Serialize(data, JsonOptions));
        File.Move(json + ".tmp", json, true);

        var nfo = NfoPath(item);
        if (writeNfo && nfo is not null)
        {
            TryWriteNfo(nfo, data);
        }
    }

    /// <summary>
    /// Put the stored texts into the nfo when it lacks them, e.g. because the nfo
    /// was missing or unreadable when the texts were written, or Jellyfin rewrote it.
    /// </summary>
    public void EnsureNfo(BaseItem item)
    {
        var nfo = NfoPath(item);
        var json = JsonPath(item);
        if (nfo is null || !File.Exists(json) || ReadNfo(nfo) is not null)
        {
            return;
        }

        try
        {
            if (JsonSerializer.Deserialize<Insights>(File.ReadAllText(json)) is { } data)
            {
                TryWriteNfo(nfo, data);
            }
        }
        catch (JsonException e)
        {
            _logger.LogWarning(e, "Broken insights file {Path}", json);
        }
    }

    private void TryWriteNfo(string nfo, Insights data)
    {
        try
        {
            WriteNfo(nfo, data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // The texts are already saved in the plugin's own folder; the nfo copy is a bonus.
            _logger.LogWarning("Media Insights: could not write {Path}: {Message}", nfo, e.Message);
        }
    }

    /// <summary>Add title and year to a stored JSON file written before they were included.</summary>
    public void AddTitleIfMissing(BaseItem item)
    {
        var json = JsonPath(item);
        if (!File.Exists(json))
        {
            return;
        }

        try
        {
            var data = JsonSerializer.Deserialize<Insights>(File.ReadAllText(json));
            if (data is null || data.Title is not null)
            {
                return;
            }

            data.Title = item.Name;
            data.Year = item.ProductionYear;
            File.WriteAllText(json + ".tmp", JsonSerializer.Serialize(data, JsonOptions));
            File.Move(json + ".tmp", json, true);
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            _logger.LogWarning(e, "Could not update {Path}", json);
        }
    }

    private string JsonPath(BaseItem item) => Path.Combine(_dataDir, item.Id.ToString("N") + ".json");

    // ---- Plots fetched when a title arrives, before its insights are written ----
    private string EarlyPath(BaseItem item) => Path.Combine(_dataDir, "early", item.Id.ToString("N") + ".json");

    public EarlyPlot? ReadEarly(BaseItem item)
    {
        var path = EarlyPath(item);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<EarlyPlot>(File.ReadAllText(path)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void WriteEarly(BaseItem item, EarlyPlot plot)
    {
        var path = EarlyPath(item);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(plot, JsonOptions));
    }

    public void DeleteEarly(BaseItem item)
    {
        try
        {
            File.Delete(EarlyPath(item));
        }
        catch (IOException)
        {
        }
    }

    private static (string Text, bool Bom) ReadText(string path)
    {
        var raw = File.ReadAllBytes(path);
        var bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
        return (Encoding.UTF8.GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0)), bom);
    }

    internal Insights? ReadNfo(string path)
    {
        string text;
        try
        {
            text = ReadText(path).Text;
        }
        catch (IOException e)
        {
            _logger.LogWarning(e, "Could not read {Path}", path);
            return null;
        }

        var m = BlockRegex().Match(text);
        if (!m.Success)
        {
            return null;
        }

        try
        {
            var el = XElement.Parse(m.Value.Trim());
            string? Child(string name) => el.Element(name)?.Value is { Length: > 0 } v ? v : null;
            return new Insights
            {
                Version = int.TryParse((string?)el.Attribute("version"), out var v) ? v : Insights.FormatVersion,
                Generated = DateTime.TryParse((string?)el.Attribute("generated"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var g) ? g : DateTime.MinValue,
                Model = (string?)el.Attribute("model"),
                Skip = (string?)el.Attribute("skip"),
                PartVersions = ParsePartVersions((string?)el.Attribute("partversions")),
                EndTagChecked = (string?)el.Attribute("endtagchecked") == "true",
                LostGemChecked = (string?)el.Attribute("lostgemchecked") == "true",
                Label = Child("label"),
                Consensus = Child("consensus"),
                ConsensusShort = Child("consensusshort"),
                PlotShort = Child("plotshort"),
                PlotLong = Child("plotlong"),
                PlotSource = Child("plotsource"),
                ImdbVotes = int.TryParse(Child("imdbvotes"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv) ? iv : null,
                TmdbVotes = int.TryParse(Child("tmdbvotes"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tv) ? tv : null,
                OriginalOverview = el.Element("originaloverview")?.Value,
                Mood = Child("mood"),
                HeadsUp = Child("headsup"),
                Awards = Child("awards"),
                TriviaSource = (string?)el.Element("trivia")?.Attribute("source"),
                Trivia = el.Element("trivia")?.Elements("item").Select(i => i.Value).Where(s => s.Length > 0).ToList() ?? new(),
                Translations = ReadTranslations(el),
                Titles = el.Element("titles")?.Elements("title")
                    .Where(t => !string.IsNullOrEmpty((string?)t.Attribute("lang")) && t.Value.Length > 0)
                    .GroupBy(t => ((string)t.Attribute("lang")!).ToLowerInvariant())
                    .ToDictionary(g => g.Key, g => g.First().Value) is { Count: > 0 } titles ? titles : null,
                TitlesChecked = ((string?)el.Element("titles")?.Attribute("checked"))?
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                OriginalLanguages = ((string?)el.Element("titles")?.Attribute("originallanguage"))?
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                OriginalTitle = (string?)el.Element("titles")?.Attribute("originaltitle") is { Length: > 0 } ot ? ot : null,
                Tagline = Child("tagline"),
                Taglines = el.Element("taglines")?.Elements("tagline")
                    .Where(t => !string.IsNullOrEmpty((string?)t.Attribute("lang")) && t.Value.Length > 0)
                    .GroupBy(t => ((string)t.Attribute("lang")!).ToLowerInvariant())
                    .ToDictionary(g => g.Key, g => g.First().Value) is { Count: > 0 } taglines ? taglines : null,
                TaglinesChecked = ((string?)el.Element("taglines")?.Attribute("checked"))?
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            };
        }
        catch (System.Xml.XmlException e)
        {
            _logger.LogWarning(e, "Broken <{Tag}> block in {Path}", BlockTag, path);
            return null;
        }
    }

    /// <summary>"mood:2,consensus:1" → part versions; null when absent.</summary>
    internal static Dictionary<string, int>? ParsePartVersions(string? text)
    {
        var parsed = (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split(':'))
            .Where(p => p.Length == 2 && int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            .ToDictionary(p => p[0], p => int.Parse(p[1], CultureInfo.InvariantCulture));
        return parsed.Count > 0 ? parsed : null;
    }

    private static Dictionary<string, InsightsText>? ReadTranslations(XElement el)
    {
        var all = el.Elements("translation")
            .Where(t => !string.IsNullOrEmpty((string?)t.Attribute("lang")))
            .ToDictionary(
                t => ((string)t.Attribute("lang")!).ToLowerInvariant(),
                t =>
                {
                    string? C(string name) => t.Element(name)?.Value is { Length: > 0 } v ? v : null;
                    return new InsightsText
                    {
                        Label = C("label"),
                        Consensus = C("consensus"),
                        ConsensusShort = C("consensusshort"),
                        PlotShort = C("plotshort"),
                        PlotLong = C("plotlong"),
                        Mood = C("mood"),
                        HeadsUp = C("headsup"),
                        Awards = C("awards"),
                        Trivia = t.Element("trivia")?.Elements("item").Select(i => i.Value).Where(s => s.Length > 0).ToList() ?? new(),
                    };
                });
        return all.Count == 0 ? null : all;
    }

    private static string BuildBlock(Insights data)
    {
        var el = new XElement(
            BlockTag,
            new XAttribute("version", data.Version),
            new XAttribute("generated", data.Generated.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)),
            new XAttribute("model", data.Model ?? string.Empty));

        // Flags that stop one-time checks from repeating: the .nfo is read before the JSON file.
        if (data.PartVersions is { Count: > 0 } pv)
        {
            el.Add(new XAttribute("partversions", string.Join(',', pv.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + ":" + p.Value.ToString(CultureInfo.InvariantCulture)))));
        }

        if (data.EndTagChecked)
        {
            el.Add(new XAttribute("endtagchecked", "true"));
        }

        if (data.LostGemChecked)
        {
            el.Add(new XAttribute("lostgemchecked", "true"));
        }

        if (data.Skip is not null)
        {
            el.Add(new XAttribute("skip", data.Skip));
        }

        // Skipped titles keep their plot, trivia and (unknown) awards, and plotsource marks them
        // as written with those: without it the block reads as "never filled" and the title is
        // written again on every run.
        {
            void Add(string name, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    el.Add(new XElement(name, value));
                }
            }

            Add("label", data.Label);
            Add("consensus", data.Consensus);
            Add("consensusshort", data.ConsensusShort);
            Add("plotshort", data.PlotShort);
            Add("plotlong", data.PlotLong);
            Add("imdbvotes", data.ImdbVotes?.ToString(CultureInfo.InvariantCulture));
            Add("tmdbvotes", data.TmdbVotes?.ToString(CultureInfo.InvariantCulture));
            Add("plotsource", data.PlotSource);
            if (data.OriginalOverview is not null)
            {
                // Written even when empty: it marks that the plugin replaced the overview.
                el.Add(new XElement("originaloverview", data.OriginalOverview));
            }

            Add("mood", data.Mood);
            Add("headsup", data.HeadsUp);
            Add("awards", data.Awards);
            if (data.Trivia.Count > 0)
            {
                var trivia = new XElement("trivia", data.Trivia.Select(t => new XElement("item", t)));
                if (data.TriviaSource is not null)
                {
                    trivia.Add(new XAttribute("source", data.TriviaSource));
                }

                el.Add(trivia);
            }

            if (data.TitlesChecked is { Count: > 0 } || data.Titles is { Count: > 0 } || data.OriginalLanguages is not null)
            {
                var titles = new XElement("titles", new XAttribute("checked", string.Join(',', data.TitlesChecked ?? new())));
                if (data.OriginalLanguages is not null)
                {
                    titles.Add(new XAttribute("originallanguage", string.Join(',', data.OriginalLanguages)));
                }

                if (data.OriginalTitle is not null)
                {
                    titles.Add(new XAttribute("originaltitle", data.OriginalTitle));
                }

                foreach (var (lang, title) in data.Titles ?? new())
                {
                    titles.Add(new XElement("title", new XAttribute("lang", lang), title));
                }

                el.Add(titles);
            }

            Add("tagline", data.Tagline);
            if (data.TaglinesChecked is { Count: > 0 } || data.Taglines is { Count: > 0 })
            {
                var taglines = new XElement("taglines", new XAttribute("checked", string.Join(',', data.TaglinesChecked ?? new())));
                foreach (var (lang, tagline) in data.Taglines ?? new())
                {
                    taglines.Add(new XElement("tagline", new XAttribute("lang", lang), tagline));
                }

                el.Add(taglines);
            }

            foreach (var (lang, t) in data.Translations ?? new())
            {
                var tr = new XElement("translation", new XAttribute("lang", lang));
                void AddT(string name, string? value)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        tr.Add(new XElement(name, value));
                    }
                }

                AddT("label", t.Label);
                AddT("consensus", t.Consensus);
                AddT("consensusshort", t.ConsensusShort);
                AddT("plotshort", t.PlotShort);
                AddT("plotlong", t.PlotLong);
                AddT("mood", t.Mood);
                AddT("headsup", t.HeadsUp);
                AddT("awards", t.Awards);
                if (t.Trivia.Count > 0)
                {
                    tr.Add(new XElement("trivia", t.Trivia.Select(x => new XElement("item", x))));
                }

                el.Add(tr);
            }
        }

        // Indent the block one level, like the rest of a Jellyfin nfo.
        var lines = el.ToString().Split('\n');
        return string.Join('\n', lines.Select(l => "  " + l.TrimEnd('\r')));
    }

    internal static void WriteNfo(string path, Insights data)
    {
        var (text, bom) = ReadText(path);
        text = BlockRegex().Replace(text, string.Empty);
        var ends = RootEndRegex().Matches(text);
        if (ends.Count == 0)
        {
            throw new InvalidDataException($"No closing </movie> or </tvshow> in {path}");
        }

        var pos = ends[^1].Index;
        var updated = text[..pos].TrimEnd() + "\n" + BuildBlock(data) + "\n" + text[pos..];
        var bytes = Encoding.UTF8.GetBytes(updated);
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        {
            if (bom)
            {
                fs.Write(new byte[] { 0xEF, 0xBB, 0xBF });
            }

            fs.Write(bytes);
        }

        File.Move(tmp, path, true);
    }
}

/// <summary>
/// OMDb's plots for a title fetched when it was added, and the overview Jellyfin had before the
/// plot was written into it. Moved into the title's insights when they are written.
/// </summary>
public class EarlyPlot
{
    public string? PlotShort { get; set; }

    public string? PlotLong { get; set; }

    /// <summary>Jellyfin's overview before the plugin replaced it ("" for none); null when untouched.</summary>
    public string? OriginalOverview { get; set; }

    public DateTime Fetched { get; set; }
}
