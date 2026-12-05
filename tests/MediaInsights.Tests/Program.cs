// Small self-checks for the parts that run without a Jellyfin server or the Claude API.
using System.Text.Json;
using Anthropic.Models.Messages;
using Jellyfin.Plugin.MediaInsights.Configuration;
using Jellyfin.Plugin.MediaInsights.Generation;
using Microsoft.Extensions.Logging.Abstractions;

var failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
    if (!ok) failures++;
}

var cfg = new PluginConfiguration();

// Wikipedia section picking
var article = "Intro text.\n\n== Plot ==\nSpoiler here.\n\n== Production ==\n=== Development ===\nDev fact.\n=== Casting ===\nCast fact.\n\n== Cast ==\nA as B\n\n== Release ==\nOpened big.\n=== Visual effects ===\nNot under a wanted section but wanted itself.\n\n== Music ==\nScore fact.\n\n== Reception ==\nGood.\n";
var picked = Jellyfin.Plugin.MediaInsights.Generation.Sources.PickSections(article, 10000);
Console.WriteLine(picked);
Check(picked.Contains("Dev fact") && picked.Contains("Cast fact") && picked.Contains("Score fact") && picked.Contains("Not under"), "keeps production, casting, music, effects");
Check(!picked.Contains("Spoiler") && !picked.Contains("A as B") && !picked.Contains("Opened big") && !picked.Contains("Good."), "drops plot, cast list, release, reception");
var items = new List<TriviaItem> { new() { Text = "Off.", Kind = "off_screen" }, new() { Text = "Egg.", Kind = "hidden_detail" }, new() { Text = "Made.", Kind = "craft" } };
Check(Trivia.Select(items, cfg, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()).Select(t => t.Text).SequenceEqual(new[] { "Egg.", "Made.", "Off." }), "ranked by kind");

Check(Trivia.FirstSentence("J.J. Abrams wanted practical sets. Then more.") == "J.J. Abrams wanted practical sets.", "first sentence keeps initials");
Check(Trivia.ShortenCastNames("Austin Butler shaved his head.", new[] { "Austin Butler" }) == "Butler shaved his head.", "cast by surname");
Check(Trivia.CheckFinal(new[] { "short one", string.Join(' ', Enumerable.Repeat("w", 41)), "", "b", "c", "d" }, cfg).SequenceEqual(new[] { "short one", "b", "c" }), "final trivia rules");

// NFO round trip
var dir = Directory.CreateTempSubdirectory();
var nfo = Path.Combine(dir.FullName, "Dune.nfo");
File.WriteAllBytes(nfo, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes(
    "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n<movie>\n  <plot>A &amp; B</plot>\n  <title>Dune</title>\n</movie>\n")).ToArray());
var data = new Insights
{
    Generated = new DateTime(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc),
    Model = "claude-opus-5-5",
    Consensus = "Vast & strange <in a good way>.",
    ConsensusShort = "Short & sweet.",
    Mood = "focused and contemplative",
    Trivia = new() { "One.", "Two." },
    TriviaSource = "https://en.wikipedia.org/wiki/Dune_(2021_film)",
};
InsightsStore.WriteNfo(nfo, data);
InsightsStore.WriteNfo(nfo, data); // replaces, doesn't add a second block
var text = File.ReadAllText(nfo);
Check(text.Split("<mediainsights").Length == 2, "one block after two writes");
Check(File.ReadAllBytes(nfo)[0] == 0xEF, "BOM kept");
System.Xml.Linq.XDocument.Parse(text);
Check(true, "nfo is still valid XML");

var html = Jellyfin.Plugin.MediaInsights.Web.WebUiInjector.TransformIndex(new() { Contents = "<html><body><div></div></body></html>" });
Check(html.Contains("insights.js?v=") && html.Contains("\" defer></script></body>"), "script added before </body>");
Check(Jellyfin.Plugin.MediaInsights.Web.WebUiInjector.TransformIndex(new() { Contents = html }) == html, "script added once");
Check(new[] { "/web", "/web/", "/web/index.html", "/jf/web/index.html" }.All(Jellyfin.Plugin.MediaInsights.Web.FreshIndexStartupFilter.IsIndex)
    && !new[] { "/web/main.js", "/webhooks", "/Items/1", "/web/a/index.html" }.Any(Jellyfin.Plugin.MediaInsights.Web.FreshIndexStartupFilter.IsIndex), "index paths");
Check(Jellyfin.Plugin.MediaInsights.Web.WebUiInjector.TransformIndex(new() { Contents = "push([1]);" }) == "push([1]);", "non-HTML file left alone");
Check(typeof(Jellyfin.Plugin.MediaInsights.Plugin).Assembly.GetManifestResourceNames().Contains("Jellyfin.Plugin.MediaInsights.Web.insights.js"), "web script embedded");
var store = new InsightsStore(new FakePaths(dir.FullName), NullLogger<InsightsStore>.Instance);
var back = store.ReadNfo(nfo)!;
Check(Insights.Capitalize("tense and gripping") == "Tense and gripping" && Insights.Capitalize("") == "", "mood capitalised");
var rel = Path.Combine(Path.GetTempPath(), "mi-release.nfo");
File.WriteAllText(rel, "  RELEASE GROUP\n  Video: 1080p\n");
Check(!InsightsStore.IsMetadataNfo(rel) && InsightsStore.IsMetadataNfo(nfo), "release .nfo ignored");
var st = new InsightsStats();
st.Add(false, null);
st.Add(false, new Insights { Skip = "negative" });
st.Add(false, new Insights { Version = 1, Label = "A mind-bender", Trivia = new() { "x" }, Generated = new DateTime(2026, 12, 3) });
st.Add(true, new Insights { Skip = "unknown" });
Check(st.Films.InLibrary == 3 && st.Films.Waiting == 1 && st.Films.SkippedNegative == 1 && st.Films.Done == 1 && st.Films.OlderFormat == 1 && st.Films.WithTrivia == 1 && st.Series.SkippedUnknown == 1 && st.Tags["A mind-bender"] == 1 && st.Tags["A modern classic"] == 0, "statistics");
Check(Insights.CurrentLabel("cult favourite") == "A cult classic" && Insights.CurrentLabel("") is null && Insights.CurrentLabel("A hidden gem") == "A hidden gem", "old tag wording mapped");
Check(back.Consensus == data.Consensus && back.ConsensusShort == data.ConsensusShort && back.Trivia.Count == 2 && back.TriviaSource == data.TriviaSource && back.Generated == data.Generated, "block reads back");
Console.WriteLine(text);

// pause_turn: response blocks must survive the round trip to request params.
var respJson = """
[{"type":"text","text":"Let me check.","citations":null},
 {"type":"server_tool_use","id":"srvtoolu_01","name":"web_search","input":{"query":"dune reviews"}},
 {"type":"web_search_tool_result","tool_use_id":"srvtoolu_01","content":[{"type":"web_search_result","url":"https://example.com","title":"Ex","encrypted_content":"abc","page_age":null}]}]
""";
var blocks = JsonSerializer.Deserialize<List<ContentBlock>>(respJson)!;
var asParams = JsonSerializer.Deserialize<List<ContentBlockParam>>(JsonSerializer.Serialize(blocks))!;
var again = JsonSerializer.Serialize(asParams);
Console.WriteLine("     " + again);
Check(asParams.Count == 3 && again.Contains("srvtoolu_01") && again.Contains("encrypted_content"), "pause_turn blocks round-trip");

return failures;

class FakePaths : MediaBrowser.Common.Configuration.IApplicationPaths
{
    public FakePaths(string root) { PluginConfigurationsPath = root; }
    public string ProgramDataPath => "";
    public string WebPath => "";
    public string ProgramSystemPath => "";
    public string DataPath => "";
    public string ImageCachePath => "";
    public string PluginsPath => "";
    public string PluginConfigurationsPath { get; }
    public string LogDirectoryPath => "";
    public string ConfigurationDirectoryPath => "";
    public string SystemConfigurationFilePath => "";
    public string CachePath => "";
    public string TempDirectory => "";
    public string VirtualDataPath => "";
    public string TrickplayPath => "";
    public string BackupPath => "";
    public void MakeSanityCheckOrThrow() { }
    public void CreateAndCheckMarker(string path, string markerName, bool recursive = false) { }
}
