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

// A rewrite that comes back "unknown" keeps the texts a title already had.
Check(InsightsGenerator.KeepsEarlierTexts(new Insights { Consensus = "Good." }, new Insights { Skip = "unknown" })
    && !InsightsGenerator.KeepsEarlierTexts(null, new Insights { Skip = "unknown" })
    && !InsightsGenerator.KeepsEarlierTexts(new Insights { Skip = "unknown" }, new Insights { Skip = "unknown" })
    && !InsightsGenerator.KeepsEarlierTexts(new Insights { Consensus = "Good." }, new Insights { Skip = "negative" })
    && !InsightsGenerator.KeepsEarlierTexts(new Insights { Consensus = "Good." }, new Insights { Consensus = "New." }), "unknown rewrite keeps earlier texts");

var unk = new Insights { Consensus = "C.", Mood = "M.", Awards = "Won an award.", Trivia = new() { "T." }, Translations = new() { ["sv"] = new InsightsText { Consensus = "K.", Awards = "Vann." } } };
unk.ClearVerdict(keepAwards: true);
var neg = new Insights { Consensus = "C.", Awards = "Won an award." };
neg.ClearVerdict();
Check(unk.Consensus is null && unk.Mood is null && unk.Awards == "Won an award." && unk.Trivia.Count == 1 && unk.Translations!["sv"].Consensus is null && unk.Translations["sv"].Awards == "Vann."
    && neg.Consensus is null && neg.Awards is null, "unknown keeps awards and trivia, negative drops awards");

// Fixed wording: English is built in, other languages are written by Claude once per language the
// server uses and kept in ui-text.json. Load test wording for sv, de and nb the same way.
UiText Wording(Action<UiText> set)
{
    var t = JsonSerializer.Deserialize<UiText>(JsonSerializer.Serialize(UiText.English))!;
    set(t);
    return t;
}

var uiTexts = new Dictionary<string, UiText>
{
    ["sv"] = Wording(t =>
    {
        t.Mood = "Stämning"; t.HeadsUp = "Bra att veta"; t.Awards = "Priser"; t.Trivia = "Trivia"; t.More = "Mer";
        t.MonthNames = "januari februari mars april maj juni juli augusti september oktober november december";
        t.DayFormat = "{d} {month} {y}"; t.MonthFormat = "{month} {y}";
        t.SeasonConfirmed = "Säsong {0} bekräftad"; t.FinalSeasonConfirmed = "Sista säsongen bekräftad"; t.SeasonConfirmedFinal = "Säsong {0} bekräftad som sista"; t.SeasonsConfirmed = "Säsong {0}–{1} bekräftade"; t.SeasonsConfirmedFinal = "Säsong {0}–{1} bekräftade som sista"; t.SeasonDetail = "Säsong {0} {1}";
        t.Estimated = "Beräknad premiär {0}"; t.FilmingYear = "Inspelning {0}";
        t.Filmed = "Inspelad {0}"; t.EarlyYear = "början av {0}"; t.MidYear = "mitten av {0}"; t.LateYear = "slutet av {0}";
    }),
    ["de"] = Wording(t =>
    {
        t.MonthNames = "Januar Februar März April Mai Juni Juli August September Oktober November Dezember";
        t.DayFormat = "{d}. {month} {y}"; t.SeasonConfirmed = "Staffel {0} bestätigt"; t.PremieresDay = "Start am {0}";
    }),
    ["nb"] = Wording(t => t.CancelledAfter = "Kansellert etter sesong {0}"),
    ["xx"] = Wording(t => t.SeasonConfirmed = "Season confirmed"),
};
var uiDir = Directory.CreateTempSubdirectory();
File.WriteAllText(Path.Combine(uiDir.FullName, "ui-text.json"), JsonSerializer.Serialize(uiTexts));
var uiStore = new UiTextStore(Path.Combine(uiDir.FullName, "ui-text.json"), NullLogger<UiTextStore>.Instance);
Check(UiTexts.All.Keys.OrderBy(k => k).SequenceEqual(new[] { "de", "en", "nb", "sv" }), "wording loaded from ui-text.json; unusable wording dropped");
Check(UiText.English.Problem() is null && uiTexts["xx"].Problem() == "seasonConfirmed needs exactly the placeholder {0}"
    && Wording(t => t.MonthNames = "a b c").Problem() is not null && Wording(t => t.DayFormat = "{month} {y}").Problem() is not null
    && Wording(t => t.Mood = "").Problem() == "Mood is empty", "wording checked before use");
Check(UiTexts.Resolve("sv-SE") == "sv" && UiTexts.Resolve("no") == "nb" && UiTexts.Resolve("nn-NO") == "nb" && UiTexts.Resolve("ja") == "en" && UiTexts.Resolve(null) == "en", "wording language resolved");
Check(ServerLanguages.ToTwoLetter("swe") == "sv" && ServerLanguages.ToTwoLetter("ger") == "de" && ServerLanguages.ToTwoLetter("sv-SE") == "sv"
    && ServerLanguages.ToTwoLetter("nor") == "nb" && ServerLanguages.ToTwoLetter("en_US") == "en" && ServerLanguages.ToTwoLetter("") is null
    && ServerLanguages.ToTwoLetter("zzzz") is null, "server language codes made two-letter");
Check(RenewalText.ToTokens("dddd, d. MMMM yyyy") == "{d}. {month} {y}" && RenewalText.ToTokens("dddd, MMMM d, yyyy") == "{month} {d}, {y}"
    && RenewalText.ToTokens("yyyy'年'M'月'd'日'") == "{y}年{m}月{d}日" && RenewalText.ToTokens("MMMM yyyy") == "{month} {y}", "culture date patterns turned into wording tokens");
Check(UiTextStore.RestorePlaceholders(UiTextStore.ProtectPlaceholders("Season {0} confirmed")) == "Season {0} confirmed" && UiTextStore.RestorePlaceholders("Säsong <x> 0 </x> bekräftad") == "Säsong {0} bekräftad"
    && UiTextStore.DeepLTarget("pt") == "PT-PT" && UiTextStore.DeepLTarget("sv") == "SV" && UiTextStore.DeepLTarget("en") is null, "DeepL placeholders and language codes");
Check(UiTextStore.Engine(new PluginConfiguration { ApiKey = "a", DeepLApiKey = "d" }) == "claude" && (Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") is { Length: > 0 } || UiTextStore.Engine(new PluginConfiguration { DeepLApiKey = "d" }) == "deepl"), "Claude preferred, DeepL without a Claude key");
var wordingJson = JsonSerializer.Serialize(UiTextStore.WordingRequest("fi", cfg).ToCreateParams());
Check(wordingJson.Contains("monthNames") && wordingJson.Contains("seasonConfirmed") && wordingJson.Contains("filmingYear"), "wording request asks for every field");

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
Check(Trivia.CheckFinal(new[] { "a", "b", "c" }, new PluginConfiguration { TriviaMaxItems = 2 }).SequenceEqual(new[] { "a", "b" }), "trivia limit setting");
Check(new PluginConfiguration { TriviaMaxItems = 0 }.TriviaLimit() == 1 && new PluginConfiguration { TriviaMaxItems = 50 }.TriviaLimit() == 10, "trivia limit clamped");
Check(!new PluginConfiguration { WriteConsensus = false }.TagAllowed("A cult classic") && new PluginConfiguration().TagAllowed("A cult classic"), "consensus off hides the headline");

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
var pb = new PendingBatch { Stage = "write", BatchId = "b1", Titles = { new PreparedTitle { ItemId = Guid.NewGuid(), Name = "X (2001)", Facts = new TitleFacts { Title = "X", Year = 2001, Genres = new[] { "Drama" }, Ids = new Dictionary<string, string> { ["Imdb"] = "tt1" } }, Raw = new() { new TriviaItem { Text = "t", Kind = "craft" } }, Awards = new() { new AwardRow { Result = "won", Award = "A" } } } } };
var pb2 = System.Text.Json.JsonSerializer.Deserialize<PendingBatch>(System.Text.Json.JsonSerializer.Serialize(pb))!;
Check(pb2.BatchId == "b1" && pb2.Titles[0].Facts.Ids["Imdb"] == "tt1" && pb2.Titles[0].Raw![0].Kind == "craft" && pb2.Titles[0].Awards![0].Award == "A", "pending batch round-trips");
var bp = ClaudeWriter.WriteRequest(pb.Titles[0].Facts, pb.Titles[0].Raw!, null, cfg).ToBatchParams();
var bpJson = System.Text.Json.JsonSerializer.Serialize(bp);
var exJson = System.Text.Json.JsonSerializer.Serialize(ClaudeWriter.ExtractRequest("X", 2000, "== Production ==\nFact.", cfg).ToBatchParams());
Console.WriteLine("EXTRACT " + exJson[..Math.Min(400, exJson.Length)]);
Check(!exJson.Contains("\"system\":null") && !exJson.Contains("\"tools\":null") && !exJson.Contains(":null"), "batch request without a system prompt leaves system out");
Check(bpJson.Contains("\"tools\"") && bpJson.Contains("web_search_20260209") && bpJson.Contains("\"system\"") && bpJson.Contains("output_config") && bpJson.Contains(cfg.Model), "batch request carries tools, system and schema");
var pap = new TitleIds { Imdb = "tt5093026", Tmdb = "335787", Name = "Papillon", Year = 2017 };
Check(Sources.WorkPattern(pap)!.Contains("P345") && Sources.WorkPattern(pap)!.Contains("P4947 \"335787\"") && Sources.WorkPattern(new TitleIds { Tmdb = "1", IsSeries = true })!.Contains("P4983") && Sources.WorkPattern(new TitleIds { Imdb = "tt1", WikidataId = "Q42" }) == "BIND(wd:Q42 AS ?work) ." && Sources.WorkPattern(new TitleIds()) is null, "wikidata match by imdb or tmdb");
Check(Sources.ArticleNameGuesses(pap)[0] == "Papillon (2017 film)" && Sources.LooksLikeTheTitle("Papillon is a 2017 biographical film directed by Michael Noer.", pap) && !Sources.LooksLikeTheTitle("Papillon is a 1973 film.", pap) && !Sources.LooksLikeTheTitle("A papillon is a dog breed.", pap), "article by name");
Check(Insights.ParseLanguages(" sv, DE;fr en sv") .SequenceEqual(new[] { "sv", "de", "fr" }), "language setting parsed");
var tri = new Insights { Label = "A cult classic", Consensus = "Long.", ConsensusShort = "Short.", Mood = "Tense.", Trivia = new() { "One.", "Two." },
    Translations = new() { ["sv"] = new InsightsText { Label = "En kultklassiker", Consensus = "Lång.", ConsensusShort = "Kort.", Mood = "spänd.", Trivia = new() { "Ett.", "Två." } } } };
var loc = tri.Localized("sv-SE");
Check(loc.Language == "sv" && loc.Consensus == "Lång." && loc.Mood == "Spänd." && loc.Label == "En kultklassiker" && loc.Trivia[1] == "Två." && loc.Translations is null && loc.Languages!.SequenceEqual(new[] { "en", "sv" }), "served in Swedish");
var locEn = tri.Localized("de");
Check(locEn.Language == "en" && locEn.Consensus == "Long." && tri.Consensus == "Long.", "falls back to English");
var trNfo = Path.Combine(Path.GetTempPath(), "mi-tr.nfo");
File.WriteAllText(trNfo, "<?xml version=\"1.0\"?>\n<movie>\n  <title>X</title>\n</movie>\n");
InsightsStore.WriteNfo(trNfo, tri);
var trBack = store.ReadNfo(trNfo)!;
Check(trBack.Translations!["sv"].ConsensusShort == "Kort." && trBack.Translations["sv"].Trivia.Count == 2, "translations kept in the nfo");
var tcfg = new PluginConfiguration { Languages = "sv, de" };
var wjson = System.Text.Json.JsonSerializer.Serialize(ClaudeWriter.WriteRequest(new TitleFacts { Title = "X" }, new List<TriviaItem>(), null, tcfg).ToBatchParams());
Check(wjson.Contains("translations") && wjson.Contains("Swedish") && wjson.Contains("German"), "write request asks for translations");
var tjson = System.Text.Json.JsonSerializer.Serialize(ClaudeWriter.TranslateRequest(tri, new[] { "de" }, tcfg).ToBatchParams());
Check(tjson.Contains("German") && !tjson.Contains("web_search") && tjson.Contains("Long."), "translate-only request");
// "Cancelled too soon": the writer learns how a series ended from the renewal check's TMDB pass.
var cancelledShow = new TmdbShow { Status = "Canceled", Type = "Scripted", LastAirDate = new DateTime(2024, 6, 1) };
cancelledShow.Seasons.Add((1, new DateTime(2023, 1, 1), 10));
cancelledShow.Seasons.Add((2, new DateTime(2024, 4, 1), 10));
var cancelledEnd = SeriesEnd.From(cancelledShow, DateTime.UtcNow)!;
Check(cancelledEnd.Cancelled && cancelledEnd.WorthTagCheck && cancelledEnd.Describe().StartsWith("Cancelled after 2 seasons") && cancelledEnd.Describe().Contains("2024-06"), "TMDB cancellation noted for the tag");
Check(SeriesEnd.From(new TmdbShow { Status = "Returning Series" }, DateTime.UtcNow) is null
    && !SeriesEnd.From(new TmdbShow { Status = "Ended", Type = "Miniseries" }, DateTime.UtcNow)!.WorthTagCheck
    && SeriesEnd.From(new TmdbShow { Status = "Ended" }, DateTime.UtcNow)!.Describe().Contains("doesn't say whether it was cancelled"), "running series get no note, miniseries no tag check");
var swJson = JsonSerializer.Serialize(ClaudeWriter.WriteRequest(new TitleFacts { Type = "series", Title = "Example Show", SeriesStatus = cancelledEnd.Describe() }, new List<TriviaItem>(), null, cfg).ToBatchParams());
Check(swJson.Contains("series_status") && swJson.Contains("Cancelled after 2 seasons"), "write request tells how the series ended");
var untagged = new Insights { Title = "Example Show", Consensus = "Long.", Translations = new() { ["sv"] = new InsightsText { Consensus = "Lång." } } };
var tagJob = new FillJob { CheckEndTag = true, SeriesStatus = cancelledEnd.Describe(), Languages = new() { "de" } };
var tagJson = JsonSerializer.Serialize(ClaudeWriter.FillRequest(untagged, tagJob, null, tcfg).ToBatchParams());
Check(tagJob.NeedsClaude && tagJson.Contains("end_tag") && tagJson.Contains("Cancelled too soon") && tagJson.Contains("end_tag_translations")
    && tagJson.Contains("web_search") && tagJson.Contains("\"system\"") && ClaudeWriter.EndTagLanguages(untagged, tagJob).SequenceEqual(new[] { "de", "sv" }), "tag check asks for the tag in every language");
Check(!JsonSerializer.Serialize(ClaudeWriter.FillRequest(untagged, new FillJob { Languages = new() { "de" } }, null, tcfg).ToBatchParams()).Contains("end_tag"), "other fills don't ask for the tag");
var endDir = Directory.CreateTempSubdirectory();
var endStore = new RenewalStore(endDir.FullName, NullLogger<RenewalStore>.Instance);
var endId = Guid.NewGuid();
endStore.WriteEnds(new() { [endId.ToString("N")] = cancelledEnd });
Check(endStore.ReadEnd(endId)?.Status == "Canceled" && endStore.ReadEnd(Guid.NewGuid()) is null, "end notes stored per series");
Check(!JsonSerializer.Serialize(new Insights()).Contains("endTagChecked") && JsonSerializer.Deserialize<Insights>("{\"endTagChecked\":true}")!.EndTagChecked, "tag check flag stored only when set");
var st = new InsightsStats();
st.Add(false, null);
st.Add(false, new Insights { Skip = "negative" });
st.Add(false, new Insights { Version = 1, Label = "A mind-bender", Trivia = new() { "x" }, Generated = new DateTime(2026, 12, 3) });
st.Add(true, new Insights { Skip = "unknown" });
Check(st.Films.InLibrary == 3 && st.Films.Waiting == 1 && st.Films.SkippedNegative == 1 && st.Films.Done == 1 && st.Films.OlderFormat == 1 && st.Films.WithTrivia == 1 && st.Series.SkippedUnknown == 1 && st.Tags["A mind-bender"] == 1 && st.Tags["A modern classic"] == 0, "statistics");
Check(Insights.CurrentLabel("cult favourite") == "A cult classic" && Insights.CurrentLabel("") is null && Insights.CurrentLabel("A hidden gem") == "A hidden gem", "old tag wording mapped");
Check(back.Consensus == data.Consensus && back.ConsensusShort == data.ConsensusShort && back.Trivia.Count == 2 && back.TriviaSource == data.TriviaSource && back.Generated == data.Generated, "block reads back");

// Plots, localized titles and taglines
var pl = new Insights { Title = "Papillon", Consensus = "Long.", PlotShort = "A safecracker is sent to a penal colony.", PlotLong = "Long plot.", PlotSource = "omdb", OriginalOverview = "",
    Tagline = "Escape is everything.", Titles = new() { ["sv"] = "Papillon – flykten" }, TitlesChecked = new() { "sv", "de" },
    Taglines = new() { ["de"] = "Flucht ist alles." }, TaglinesChecked = new() { "sv", "de" },
    Translations = new() { ["sv"] = new InsightsText { Consensus = "Lång.", PlotShort = "En kassaskåpssprängare skickas till en straffkoloni.", PlotLong = "Lång handling." } } };
var plSv = pl.Localized("sv");
Check(plSv.Title == "Papillon" && plSv.AkaTitle == "Papillon – flykten" && plSv.PlotShort!.StartsWith("En kassa") && plSv.Tagline == "Escape is everything." && plSv.Titles is null && plSv.OriginalOverview is null, "Swedish title and plot, English tagline");
var plDe = pl.Localized("de-DE");
Check(plDe.Title == "Papillon" && plDe.Tagline == "Flucht ist alles." && plDe.PlotShort == pl.PlotShort, "German tagline, English title and plot");
Check(plSv.TaglineLanguage == "en" && plSv.AkaTitle == "Papillon – flykten" && plSv.Title == "Papillon" && plDe.TaglineLanguage == "de" && plDe.AkaTitle is null && new Insights { Title = "Dark", Titles = new() { ["sv"] = "dark" } }.Localized("sv").AkaTitle is null && new Insights().Localized("sv").TaglineLanguage is null, "tagline and title language reported");
var legacy = System.Text.Json.JsonSerializer.Deserialize<Insights>("{\"label\":\"A cult classic\",\"consensus\":\"x\"}")!;
var ljson = System.Text.Json.JsonSerializer.Serialize(legacy.Localized("sv"));
Check(legacy.Label == "A cult classic" && ljson.Contains("\"consensusLabel\":\"A cult classic\"") && !ljson.Contains("\"label\"") && ljson.Contains("\"moodLabel\":\"Stämning\"") == false && ljson.Contains("\"moodLabel\":\"Mood\""), "old label field read, served as consensusLabel");
Check(plSv.MoodLabel == "Stämning" && plSv.HeadsUpLabel == "Bra att veta" && plSv.AwardsLabel == "Priser" && plSv.TriviaLabel == "Trivia" && pl.Localized("de").TriviaLabel == "Trivia" && plDe.MoodLabel == "Mood", "field labels follow the texts' language");
Check(plSv.Ui?.More == "Mer" && plSv.Ui.QuickTake == "Consensus" && plDe.Ui?.More == "More" && JsonSerializer.Serialize(plSv).Contains("\"uiText\":{"), "web UI words follow the texts' language");
Check(plDe.Ui?.QuickTake == "Consensus" && plDe.Ui.HeadlineFormat == "replace", "consensus heading defaults to Consensus");
Check(PluginConfiguration.OwnTitle("", "Trivia") is null && PluginConfiguration.OwnTitle("Trivia", "Trivia") is null && PluginConfiguration.OwnTitle(" Fun facts ", "Trivia") == "Fun facts", "own titles: empty or default keeps the translated title");
var plNfo = Path.Combine(Path.GetTempPath(), "mi-pl.nfo");
File.WriteAllText(plNfo, "<?xml version=\"1.0\"?>\n<movie>\n  <title>X</title>\n</movie>\n");
InsightsStore.WriteNfo(plNfo, pl);
var plBack = store.ReadNfo(plNfo)!;
Check(plBack.PlotShort == pl.PlotShort && plBack.PlotSource == "omdb" && plBack.OriginalOverview == "" && plBack.Titles!["sv"] == "Papillon – flykten"
    && plBack.TitlesChecked!.SequenceEqual(new[] { "sv", "de" }) && plBack.Taglines!["de"] == "Flucht ist alles." && plBack.Tagline == pl.Tagline
    && plBack.Translations!["sv"].PlotLong == "Lång handling.", "plots, titles and taglines kept in the nfo");
var skNfo = Path.Combine(Path.GetTempPath(), "mi-skip.nfo");
File.WriteAllText(skNfo, "<?xml version=\"1.0\"?>\n<movie>\n  <title>X</title>\n</movie>\n");
InsightsStore.WriteNfo(skNfo, new Insights { Skip = "negative", PlotShort = "A plot.", PlotLong = "A plot.", PlotSource = "omdb", Trivia = new() { "One." } });
var skBack = store.ReadNfo(skNfo)!;
Check(skBack.Skip == "negative" && skBack.PlotSource == "omdb" && skBack.PlotShort == "A plot." && skBack.Trivia.Count == 1, "skipped title keeps plot, plot source and trivia in the nfo");
Check(Sources.CleanTitle("Papillon (film, 2017)") == "Papillon" && Sources.CleanTitle("Dark (TV-serie)") == "Dark" && Sources.CleanTitle("Gudfadern") == "Gudfadern" && Sources.CleanTitle("M (Fritz Lang)") == "M (Fritz Lang)", "wikidata label cleaned");
var tl = InsightsGenerator.PickTaglines("En svensk tagline", "sv", new Dictionary<string, string> { ["en"] = "An English tagline", ["de"] = "Ein Slogan" }, new[] { "sv", "de" }, null);
Check(tl.English == "An English tagline" && tl.Others["sv"] == "En svensk tagline" && tl.Others["de"] == "Ein Slogan", "taglines: Jellyfin's own for the library language, TMDb for the rest");
var tl2 = InsightsGenerator.PickTaglines("Own English", "en", new Dictionary<string, string>(), new[] { "sv" }, null);
Check(tl2.English == "Own English" && tl2.Others.Count == 0, "taglines: English library keeps its own tagline as English");
var tl3 = InsightsGenerator.PickTaglines("Egen", "sv-SE", new Dictionary<string, string>(), new[] { "sv" }, "Earlier English");
Check(tl3.English == "Earlier English" && tl3.Others["sv"] == "Egen" && InsightsGenerator.SameLanguage("sv", "sv-SE") && !InsightsGenerator.SameLanguage("pt-BR", "pt-PT"), "taglines without TMDb: library language from Jellyfin, regions match");
Check(InsightsGenerator.ShortestPlot("A long OMDb short plot here.", "Shorter TMDb.") == "Shorter TMDb." && InsightsGenerator.ShortestPlot("Short.", "A longer TMDb overview.") == "Short." && InsightsGenerator.ShortestPlot("Short.", null) == "Short.", "shortest short plot");
var swe = new Insights { Title = "Together", OriginalTitle = "Tillsammans", OriginalLanguages = new() { "sv" } };
var sweOn = swe.Localized("en", new[] { "sv" });
var sweOff = swe.Localized("en");
var eng = new Insights { Title = "Dune", OriginalTitle = "Dune", OriginalLanguages = new() { "en" }, Titles = new() { ["sv"] = "Dune – del ett" } }.Localized("sv", new[] { "sv" });
var noOt = new Insights { Title = "Together", OriginalLanguages = new() { "sv" }, Titles = new() { ["sv"] = "Tillsammans" } }.Localized("de", new[] { "sv" });
Check(sweOn.Title == "Tillsammans" && sweOn.AkaTitle == "Together" && sweOff.Title == "Together" && eng.Title == "Dune" && eng.AkaTitle == "Dune – del ett" && noOt.Title == "Tillsammans" && sweOn.OriginalTitle is null, "original title as main title for films in a chosen language");
var otNfo = Path.Combine(Path.GetTempPath(), "mi-ot.nfo");
File.WriteAllText(otNfo, "<?xml version=\"1.0\"?>\n<movie>\n  <title>X</title>\n</movie>\n");
InsightsStore.WriteNfo(otNfo, new Insights { Consensus = "c", OriginalTitle = "Tillsammans", OriginalLanguages = new() { "sv" }, TitlesChecked = new() { "sv" } });
var otBack = store.ReadNfo(otNfo)!;
Check(otBack.OriginalTitle == "Tillsammans" && otBack.OriginalLanguages!.SequenceEqual(new[] { "sv" }), "original language kept in the nfo");
var mc = new Insights { Title = "Men & Chicken", OriginalTitle = "Mænd & høns", OriginalLanguages = new() { "da" }, Titles = new() { ["sv"] = "Män & höns" }, Consensus = "x" };
var mcSv = mc.Localized("sv", new[] { "sv", "da" }, localizedTitleMain: true);
var mcEn = mc.Localized("en", new[] { "sv", "da" }, localizedTitleMain: true);
var mcOff = mc.Localized("sv", new[] { "sv" });
Check(mcSv.Title == "Män & höns" && mcSv.AkaTitle == "Men & Chicken" && mcEn.Title == "Mænd & høns" && mcEn.AkaTitle == "Men & Chicken" && mcOff.Title == "Men & Chicken" && mcOff.AkaTitle == "Män & höns" && mcSv.MoodLabel == "Mood" && mcSv.Titles is null, "localized title as main title");
Check(Insights.SameTitle("Mother, Couch", "Mother Couch") && Insights.SameTitle("Amélie", "AMELIE") && !Insights.SameTitle("Män & höns", "Men & Chicken"), "titles differing only in punctuation count as the same");
Check(Insights.NotATranslation("Juror No. 2", "Juror #2") && Insights.NotATranslation("The Road Warrior", "Mad Max 2: The Road Warrior (1981)") && Insights.NotATranslation("Men and Chicken", "Men & Chicken")
    && !Insights.NotATranslation("Män & höns", "Men & Chicken") && !Insights.NotATranslation("Papillon – flykten", "Papillon") && !Insights.NotATranslation("Gudfadern", "The Godfather"), "English or partial titles are not translations");
var pcfg = new PluginConfiguration { Languages = "sv", OmdbApiKey = "example" };
var withOmdb = System.Text.Json.JsonSerializer.Serialize(ClaudeWriter.WriteRequest(new TitleFacts { Title = "X" }, new List<TriviaItem>(), null, pcfg, "Short.", "Long.").ToBatchParams());
var noOmdb = System.Text.Json.JsonSerializer.Serialize(ClaudeWriter.WriteRequest(new TitleFacts { Title = "X" }, new List<TriviaItem>(), null, pcfg).ToBatchParams());
Check(withOmdb.Contains("plot_short") && withOmdb.Contains("Leave plot_short and plot_long empty") && noOmdb.Contains("Write plot_short and plot_long yourself") && noOmdb.Contains("not available"), "write request asks for plots");
var fjob = new FillJob { WritePlot = false, Languages = new() { "de" }, PlotLanguages = new() { "sv" } };
var fjson = System.Text.Json.JsonSerializer.Serialize(ClaudeWriter.FillRequest(pl, fjob, "Overview.", pcfg).ToBatchParams());
Check(fjson.Contains("German") && fjson.Contains("Translate only the plot") && !fjson.Contains("web_search") && fjson.Contains("never translate a title"), "fill request: plot-only languages, no web search, titles kept");
var fjson2 = System.Text.Json.JsonSerializer.Serialize(ClaudeWriter.FillRequest(pl, new FillJob { WritePlot = true }, "Overview.", pcfg).ToBatchParams());
Check(fjson2.Contains("web_search") && fjson2.Contains("Write plot_short and plot_long in English"), "fill request writes a plot with web search");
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

// The batch calls against a fake API, to check the wire format the SDK sends and reads.
var seen = new List<string>();
var listener = new System.Net.HttpListener();
listener.Prefixes.Add("http://localhost:18081/");
listener.Start();
_ = Task.Run(async () =>
{
    while (listener.IsListening)
    {
        var ctx = await listener.GetContextAsync();
        var body = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
        var path = ctx.Request.Url!.AbsolutePath;
        seen.Add(ctx.Request.HttpMethod + " " + path + (body.Contains("custom_id") && body.Contains("output_config") ? " ok-body" : string.Empty));
        string resp;
        var batchJson = "{\"id\":\"msgbatch_1\",\"type\":\"message_batch\",\"processing_status\":\"ended\",\"request_counts\":{\"processing\":0,\"succeeded\":1,\"errored\":1,\"canceled\":0,\"expired\":0},"
            + "\"created_at\":\"2026-12-05T00:00:00Z\",\"expires_at\":\"2026-12-06T00:00:00Z\",\"ended_at\":\"2026-12-05T00:01:00Z\",\"archived_at\":null,\"cancel_initiated_at\":null,\"results_url\":\"http://localhost:18081/v1/messages/batches/msgbatch_1/results\"}";
        if (path.EndsWith("/results"))
        {
            var text = JsonSerializer.Serialize("{\"skip\":\"\",\"label\":\"\",\"consensus\":\"Long.\",\"consensus_short\":\"Short.\",\"mood\":\"tense\",\"headsup\":\"\",\"trivia\":[],\"awards\":\"\"}");
            var msg = "{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-sonnet-5-5\",\"content\":[{\"type\":\"text\",\"text\":" + text + "}],\"stop_reason\":\"end_turn\",\"stop_sequence\":null,\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}";
            resp = "{\"custom_id\":\"a\",\"result\":{\"type\":\"succeeded\",\"message\":" + msg + "}}\n"
                + "{\"custom_id\":\"b\",\"result\":{\"type\":\"errored\",\"error\":{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"bad\"}}}}\n";
            ctx.Response.ContentType = "application/x-jsonl";
        }
        else
        {
            resp = batchJson;
            ctx.Response.ContentType = "application/json";
        }

        var bytes = System.Text.Encoding.UTF8.GetBytes(resp);
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }
});
Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", "http://localhost:18081");
var bcfg = new PluginConfiguration { ApiKey = "test", Model = "claude-sonnet-5-5" };
var bclient = ClaudeWriter.Client(bcfg);
var created = await bclient.Messages.Batches.Create(new Anthropic.Models.Messages.Batches.BatchCreateParams
{
    Requests = new[] { "a", "b" }.Select(id => new Anthropic.Models.Messages.Batches.Request { CustomID = id, Params = bp }).ToList(),
});
var got = await bclient.Messages.Batches.Retrieve(created.ID);
var results = new List<string>();
await foreach (var r in bclient.Messages.Batches.ResultsStreaming(created.ID))
{
    results.Add(r.CustomID + ":" + (r.Result.TryPickSucceeded(out var okr) ? ClaudeWriter.ParseWrite(okr.Message, bcfg).ConsensusShort : "failed"));
}

listener.Stop();
Check(seen.Any(x => x == "POST /v1/messages/batches ok-body") && got.ProcessingStatus == Anthropic.Models.Messages.Batches.ProcessingStatus.Ended, "batch submitted and polled");
Check(results.SequenceEqual(new[] { "a:Short.", "b:failed" }), "batch results read (" + string.Join(", ", results) + ")");


// Cost statistics: prices, usage and per-run totals
var builtIn = PriceTable.Defaults;
Check(builtIn.Models?.Count > 10 && builtIn.Find("claude-sonnet-5-5")?.Input == 2m, "built-in prices.json read");
Check(builtIn.Find("claude-haiku-4-5-20251001")?.Input == 1m, "dated model id found");
Check(builtIn.Find("claude-opus-4-20250514")?.Input == 15m, "model alias found");
Check(builtIn.Find("claude-example-9") is null, "unknown model has no price");
var usageMsg = JsonSerializer.Deserialize<Message>("""
{"id":"msg_2","type":"message","role":"assistant","model":"claude-sonnet-5-5","content":[{"type":"text","text":"{}"}],"stop_reason":"end_turn","stop_sequence":null,
 "usage":{"input_tokens":100000,"output_tokens":10000,"cache_creation_input_tokens":3000,"cache_read_input_tokens":20000,
  "cache_creation":{"ephemeral_5m_input_tokens":2000,"ephemeral_1h_input_tokens":1000},"server_tool_use":{"web_search_requests":3}}}
""")!;
var ue = UsageEntry.From(usageMsg, "write", batch: false);
Check(ue.Input == 100000 && ue.Output == 10000 && ue.CacheWrite == 2000 && ue.CacheWrite1h == 1000 && ue.CacheRead == 20000 && ue.WebSearches == 3 && ue.Model == "claude-sonnet-5-5", "usage read from a response");
// 0.1M*2 + 0.01M*10 + 2000*2.5/1M + 1000*4/1M + 20000*0.1/1M = 0.2 + 0.1 + 0.005 + 0.004 + 0.002
Check(builtIn.TokenCost(ue) == 0.311m, "token cost " + builtIn.TokenCost(ue));
Check(builtIn.SearchCost(3) == 0.03m, "web search fee");
ue.Batch = true;
Check(builtIn.TokenCost(ue) == 0.1555m, "batch half price");
var haikuLong = new UsageEntry { Model = "claude-haiku-5-5", Input = 150000, Output = 1000 };
var haikuShort = new UsageEntry { Model = "claude-haiku-5-5", Input = 50000, Output = 1000 };
Check(builtIn.TokenCost(haikuLong) == 0.0775m && builtIn.TokenCost(haikuShort) == 0.0055m, "long prompt prices");
Check(builtIn.TokenCost(new UsageEntry { Model = "claude-example-9", Input = 1000 }) is null, "price unknown, not guessed");
var over = PriceFile.Parse("""{"models":{"claude-example-9":{"input":1,"output":2}, "claude-sonnet-5-5":{"output":12}}, "futureField":{"x":1}}""");
var merged = builtIn.With(over);
Check(merged.Find("claude-example-9")?.Input == 1m && merged.Find("claude-sonnet-5-5") is { Input: 2m, Output: 12m }, "overrides laid over, unknown fields ignored");
var usageLog = new UsageLog(new PriceTable());
var run1 = usageLog.BeginRun("generate");
var titleId = Guid.NewGuid();
using (UsageLog.ForItem(titleId, "Example Film (2001)"))
{
    usageLog.Record(usageMsg, "extract");
    usageLog.Record(usageMsg, "write");
}

usageLog.Record(usageMsg, "translate", batch: true, item: Guid.NewGuid(), title: "Example Show (2010)");
run1.Dispose();
usageLog.Record(usageMsg, "write");
var costCfg = new PluginConfiguration { MonthlyCostCapUsd = 1m };
var report = CostReport.Build(usageLog.Entries(), builtIn, costCfg, DateTime.UtcNow);
var last = report.LastRun.GetValueOrDefault("generate");
Check(last is { Calls: 3, Titles: 2, BatchCalls: 1, Status: "done", WebSearches: 9 } && last.Parts.Extract == 0.311m && last.Parts.Translate == 0.1555m && last.Parts.WebSearch == 0.09m, "run totals by part");
Check(report.Month.Calls == 4 && report.MonthByTask.ContainsKey("manual") && report.TopTitles[0].Title == "Example Film (2001)", "month totals and top titles");
Check(report.Month.Total > 1m && report.CapReached && usageLog.CapReached(costCfg), "monthly cap reached");
var capRun = usageLog.BeginRun("renewal");
var capped = false;
try { usageLog.CheckCap(costCfg); } catch (CostCapReachedException) { capped = true; }
capRun.Dispose();
Check(capped && CostReport.Build(usageLog.Entries(), builtIn, costCfg, DateTime.UtcNow).LastRun["renewal"].Status == "cap", "cap stops a run");
Check(UsageLog.Run is null, "run scope ended");

// Bulk Wikidata lookup, against canned answers
var sparqlSeen = new List<string>();
var fakeHttp = new FakeHttpFactory(req =>
{
    var url = req.RequestUri!.ToString();
    sparqlSeen.Add(url);
    if (url.StartsWith("https://query-next.wikidata.org/sparql", StringComparison.Ordinal))
    {
        return """
        {"results":{"bindings":[
          {"key":{"value":"tt5093026"},"work":{"value":"http://www.wikidata.org/entity/Q27985123"},"article":{"value":"https://en.wikipedia.org/wiki/Papillon_(2017_film)"}},
          {"key":{"value":"tt5093026"},"work":{"value":"http://www.wikidata.org/entity/Q27985123"},"label":{"value":"Papillon"},"lang":{"value":"sv"}},
          {"key":{"value":"tt0120587"},"work":{"value":"http://www.wikidata.org/entity/Q1"},"label":{"value":"Tillsammans"},"lang":{"value":"sv"}},
          {"key":{"value":"tt0120587"},"work":{"value":"http://www.wikidata.org/entity/Q1"},"original":{"value":"sv"}},
          {"key":{"value":"tt5093026"},"work":{"value":"http://www.wikidata.org/entity/Q27985123"},"kind":{"value":"nominated"},"award":{"value":"http://www.wikidata.org/entity/Q100"},"year":{"value":"2018"}}
        ]}}
        """;
    }

    if (url.StartsWith("https://www.wikidata.org/w/api.php", StringComparison.Ordinal))
    {
        return """{"entities":{"Q100":{"labels":{"en":{"value":"Some Film Award"}}}}}""";
    }

    return "{}";
});
var bulkSources = new Sources(fakeHttp, NullLogger<Sources>.Instance);
var bulk = await bulkSources.WikidataBulkAsync(
    new[] { new TitleIds { Imdb = "tt5093026", Name = "Papillon" }, new TitleIds { Imdb = "tt0120587", Name = "Together" }, new TitleIds { Imdb = "tt0000001", Name = "Unknown" } },
    new[] { "sv" }, article: true, awards: true, CancellationToken.None);
var bulkQuery = Uri.UnescapeDataString(sparqlSeen[0]);
Check(bulk.Count == 2 && bulk["tt5093026"].ArticleTitle == "Papillon (2017 film)" && bulk["tt5093026"].WikidataId == "Q27985123"
    && !bulk["tt5093026"].Titles.ContainsKey("sv") && bulk["tt0120587"].Titles["sv"] == "Tillsammans" && bulk["tt0120587"].OriginalLanguages.SequenceEqual(new[] { "sv" })
    && bulk["tt5093026"].Awards.Count == 1 && bulk["tt5093026"].Awards[0].Award == "Some Film Award" && bulk["tt5093026"].Awards[0].Year == "2018" && !bulk.ContainsKey("tt0000001"), "bulk Wikidata lookup parsed");
Check(bulkQuery.Contains("VALUES ?key { \"tt5093026\" \"tt0120587\" \"tt0000001\" }") && bulkQuery.Contains("PREFIX wdt:") && !bulkQuery.Contains("wikibase:label") && sparqlSeen.Count == 2, "one query for all titles, one label call");

var gem = new Insights { Label = "A hidden gem", TmdbVotes = 1200, ImdbVotes = 1000, Translations = new() { ["sv"] = new InsightsText { Label = "A hidden gem" } } };
var small = new Insights { Label = "A hidden gem", TmdbVotes = 90, ImdbVotes = 130000 };
var unknown = new Insights { Label = "A hidden gem", ImdbVotes = 130000 };
Check(gem.ApplyHiddenGemLimit(300) && gem.Label is null && gem.Translations["sv"].Label is null && !small.ApplyHiddenGemLimit(300) && small.Label == "A hidden gem"
    && !unknown.ApplyHiddenGemLimit(300), "hidden gem dropped over the TMDb vote limit (IMDb votes no longer count)");
Check(new PluginConfiguration().HiddenGemMaxTmdbVotes == 300, "hidden gem limit defaults to 300 TMDb votes");
// Parts written under an older rule (here the mood line) are rewritten alone.
var oldMood = new Insights { Title = "Example", Consensus = "Long.", Mood = "light escape. Fun.", Generated = new DateTime(2026, 12, 1), Translations = new() { ["sv"] = new InsightsText { Mood = "Lätt." } } };
var newMood = new Insights { Mood = "Wry. A comedy.", Generated = new DateTime(2026, 12, 11) };
Check(oldMood.OutdatedParts().SequenceEqual(new[] { "mood" }) && newMood.OutdatedParts().Count == 0 && new Insights { Mood = "x", PartVersions = new() { ["mood"] = 2 } }.OutdatedParts().Count == 0
    && new Insights { Generated = new DateTime(2026, 12, 1) }.OutdatedParts().Count == 0 && new Insights { Mood = "x", Skip = "unknown" }.OutdatedParts().Count == 0, "outdated parts found for a rewrite");
var moodJob = new FillJob { RewriteParts = new() { "mood" } };
var moodReq = ClaudeWriter.FillRequest(oldMood, moodJob, null, tcfg);
var moodJson = JsonSerializer.Serialize(moodReq.ToBatchParams());
Check(moodJob.NeedsClaude && moodJson.Contains("rewritten_translations") && moodJson.Contains("Swedish") && !moodJson.Contains("web_search") && moodJson.Contains("\"system\"") && !moodJson.Contains("end_tag"), "part-only rewrite: brief, no web search, the part in every language");
var partStats = new KindStats();
partStats.Add(oldMood);
partStats.Add(new Insights { Version = 1, Mood = "x", Generated = new DateTime(2026, 12, 1) });
Check(partStats.OutdatedParts.GetValueOrDefault("mood") == 1 && partStats.OlderFormat == 1, "overview counts parts to update apart from older formats");
var flagNfo = Path.Combine(Path.GetTempPath(), "mi-flags.nfo");
File.WriteAllText(flagNfo, "<?xml version=\"1.0\"?>\n<tvshow>\n  <title>X</title>\n</tvshow>\n");
InsightsStore.WriteNfo(flagNfo, new Insights { Consensus = "Long.", Mood = "Wry. A comedy.", PartVersions = new() { ["mood"] = 2 }, EndTagChecked = true, LostGemChecked = true });
var flagBack = store.ReadNfo(flagNfo)!;
Check(flagBack.PartVersions?["mood"] == 2 && flagBack.EndTagChecked && flagBack.LostGemChecked && store.ReadNfo(nfo)!.PartVersions is null, "one-time check flags kept in the nfo");
// Combined headlines for titles that fit two.
Check(Insights.HeadlineTags(Insights.LostGem).SequenceEqual(new[] { "Overlooked", "Underseen", "Cut-short" })
    && Insights.HeadlineTags(Insights.FlopToCult).SequenceEqual(new[] { "Flop-to-cult", "Reappraised", "Cult" })
    && Insights.HeadlineTags("A cult classic").SequenceEqual(new[] { "Cult" }) && Insights.HeadlineTags(null).Count == 0, "combined headlines tag both component IDs too");
Check(Insights.HeadlineId(Insights.LostGem) == "Overlooked" && Insights.HeadlineId(Insights.FlopToCult) == "Flop-to-cult"
    && Insights.Labels.Contains(Insights.LostGem) && Insights.Labels.Contains(Insights.FlopToCult), "combined headlines have stable IDs");
var lostOver = new Insights { Label = Insights.LostGem, TmdbVotes = 1200, EndTagChecked = true, LostGemChecked = true, Translations = new() { ["sv"] = new InsightsText { Label = "x" } } };
var lostSmall = new Insights { Label = Insights.LostGem, TmdbVotes = 90, EndTagChecked = true };
Check(lostOver.ApplyHiddenGemLimit(300) && lostOver.Label is null && lostOver.Translations["sv"].Label is null && !lostOver.EndTagChecked
    && !lostSmall.ApplyHiddenGemLimit(300) && lostSmall.Label == Insights.LostGem, "combined gem headline over the vote limit dropped and the ending checked again");
var gemShow = new Insights { Title = "Example Show", Label = Insights.HiddenGem, Consensus = "Long." };
var lostJson = JsonSerializer.Serialize(ClaudeWriter.FillRequest(gemShow, new FillJob { CheckEndTag = true, SeriesStatus = "Cancelled." }, null, tcfg).ToBatchParams());
var cutJson = JsonSerializer.Serialize(ClaudeWriter.FillRequest(gemShow, new FillJob { CheckEndTag = true, SeriesStatus = "Cancelled.", LostGemAllowed = false }, null, tcfg).ToBatchParams());
Check(lostJson.Contains("cancelled too soon AND is a hidden gem") && !cutJson.Contains("cancelled too soon AND") && cutJson.Contains("too widely seen to be a hidden gem"), "ending check offers the combined gem headline only under the vote limit");
Check(!JsonSerializer.Serialize(new Insights()).Contains("lostGemChecked") && JsonSerializer.Deserialize<Insights>("{\"lostGemChecked\":true}")!.LostGemChecked, "combined gem check flag stored only when set");
Check(Sources.ParseVotes("1,234,567") == 1234567 && Sources.ParseVotes("N/A") is null, "OMDb votes parsed");


// Renewal check: TMDB step, web rules, estimates, lines
var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
TmdbShow Tmdb(string j) => TmdbShow.Parse(System.Text.Json.Nodes.JsonNode.Parse(j)!);

// Next episode opens a new season -> renewed with the date.
var fyr = Tmdb("""{"status":"Returning Series","type":"Documentary","last_episode_to_air":{"season_number":12,"air_date":"2026-03-10"},"next_episode_to_air":{"season_number":13,"episode_number":1,"air_date":"2027-01-12"},"seasons":[{"season_number":0,"air_date":"2012-01-01","episode_count":3},{"season_number":12,"air_date":"2026-01-06","episode_count":10},{"season_number":13,"air_date":"2027-01-12","episode_count":1}]}""");
var fyrStatus = RenewalRules.FromTmdb(fyr, now);
Check(fyrStatus is { State: "renewed", Season: 13, Premiere: "2027-01-12", PremiereLevel: "exact" }, "TMDB: next episode in a new season is a renewal");
Check(fyrStatus!.BuildLine() == "Season 13 confirmed · Premieres 12 Jan 2027", "line with an exact date: " + fyrStatus.BuildLine());

// Next episode is this season's finale -> TMDB doesn't decide.
var tar = Tmdb("""{"status":"Returning Series","type":"Reality","last_episode_to_air":{"season_number":39,"air_date":"2026-12-02"},"next_episode_to_air":{"season_number":39,"episode_number":12,"air_date":"2026-12-09"},"seasons":[{"season_number":38,"air_date":"2025-09-25","episode_count":12},{"season_number":39,"air_date":"2026-09-30","episode_count":12}]}""");
Check(RenewalRules.FromTmdb(tar, now) is null, "TMDB: a finale in the current season is not a renewal");

// A special in season 0 never counts.
var specialShow = Tmdb("""{"status":"Returning Series","last_episode_to_air":{"season_number":2,"air_date":"2025-05-31"},"next_episode_to_air":{"season_number":0,"episode_number":5,"air_date":"2026-12-25"},"seasons":[{"season_number":0,"episode_count":5},{"season_number":2,"air_date":"2025-04-12","episode_count":8}]}""");
Check(RenewalRules.FromTmdb(specialShow, now) is null, "TMDB: a special is not a renewal");

// A later season listed without a date -> renewed, estimated from the spring slot.
var tm = Tmdb("""{"status":"Returning Series","last_episode_to_air":{"season_number":22,"air_date":"2026-11-05"},"seasons":[{"season_number":19,"air_date":"2025-05-01","episode_count":10},{"season_number":20,"air_date":"2025-09-11","episode_count":10},{"season_number":21,"air_date":"2026-04-09","episode_count":10},{"season_number":22,"air_date":"2026-09-03","episode_count":10},{"season_number":23,"episode_count":10}]}""");
var tmStatus = RenewalRules.FromTmdb(tm, now);
Check(tmStatus is { State: "renewed", Season: 23, Premiere: null }, "TMDB: a listed future season is a renewal");
var tmPremieres = tm.Seasons.Where(x => x.AirDate is not null).Select(x => (x.Number, x.AirDate!.Value)).ToList();
Check(RenewalRules.Estimate(tmPremieres, 23, now) == "2027-04", "estimate, two seasons a year: " + RenewalRules.Estimate(tmPremieres, 23, now));

// A season every two years in June; the web says 2028.
var hotd = new List<(int, DateTime)> { (1, new DateTime(2022, 8, 21)), (2, new DateTime(2024, 6, 16)), (3, new DateTime(2026, 6, 21)) };
Check(RenewalRules.Estimate(hotd, 4, now) == "2028-06", "estimate, every two years: " + RenewalRules.Estimate(hotd, 4, now));
Check(RenewalRules.Estimate(hotd, 4, now, 2028) == "2028-06", "estimate inside an announced year");
Check(RenewalRules.Estimate(hotd.Take(1).ToList(), 2, now) is null, "no estimate from one season");

// Web rules.
RenewalSource Src(string kind, string says, int? season, string? date = "2026-08-11", string? premiere = null, string? production = null, bool special = false) =>
    new() { Url = "https://example.org/" + kind + says + season, Publisher = kind, Kind = kind, Says = says, Season = season, Date = date, Premiere = premiere, ProductionStage = production is null ? null : "filming", ProductionYear = production is null ? null : int.Parse(production.Split(' ')[^1]), Special = special };
var lastAired = new DateTime(2026, 8, 9);
var web = RenewalRules.FromWeb(new[] { Src("trade", "final_season", 4, premiere: "2028", production: "Filming 2027"), Src("other", "renewed", 4) }, 4, now, lastAired);
Check(web is { State: "finalSeason", Season: 4, Production: "Filming 2027", Premiere: "2028", PremiereLevel: "window" }, "web: final season with production status and a year");
Check(web.SourceName == "trade" && web.Source!.Contains("trade"), "web: source kept");
Check(RenewalRules.TmdbSeasonUrl("https://www.themoviedb.org/tv/1", 5) == "https://www.themoviedb.org/tv/1/season/5" && RenewalRules.TmdbSeasonUrl("https://www.themoviedb.org/tv/1", null) == "https://www.themoviedb.org/tv/1", "TMDB renewals link to the season page");
// Web details for a season TMDB confirmed.
var tmdbS5 = new RenewalStatus { State = "renewed", Season = 5, SourceKind = "tmdb", SourceName = "TMDB", Source = "https://www.themoviedb.org/tv/1/season/5" };
Check(RenewalRules.DetailsDue(tmdbS5, null, false, now) && !RenewalRules.DetailsDue(new RenewalStatus { State = "renewed", Season = 5, Premiere = "2027-06-01" }, null, false, now), "details: due without an exact date, never with one");
var detailSources = new List<RenewalSource>
{
    new() { Url = "https://trade.example/2025/12/final-season", Publisher = "Trade", Kind = "trade", Says = "final_season", Season = 5, Date = "2025-12-20", ProductionStage = "wrapped", ProductionDate = "2025-12" },
    new() { Url = "https://network.example/news", Publisher = "Network", Kind = "network", Says = "final_season", Season = 5, Date = "2025-09-18", ProductionStage = "filming", ProductionDate = "2025-09", Premiere = "2027" },
};
var webS5 = RenewalRules.FromWeb(detailSources, 5, now, new DateTime(2025, 8, 1));
webS5.WebSources = detailSources;
var enriched = RenewalRules.AddWebDetails(new RenewalStatus { State = "renewed", Season = 5, SourceKind = "tmdb", Source = tmdbS5.Source }, webS5, now);
Check(enriched.State == "finalSeason" && enriched.SourceKind == "tmdb" && enriched.FilmingStart == "2025-09" && enriched.FilmingEnd == "2025-12" && enriched.DetailsSource is not null && enriched.DetailsChecked == now,
    "details: final season and filming added, TMDB stays the source: " + enriched.State + " " + enriched.DetailsSourceName);
enriched.Premiere = "2027-06"; enriched.PremiereLevel = "estimated";
Check(enriched.BuildLine() == "Season 5 confirmed as final · Filmed late 2025 · Estimated mid 2027", "details: line: " + enriched.BuildLine());
Check(enriched.WithLines("en", Array.Empty<string>()).SourcesLabel == "Sources", "details: two sources get the plural label");
var notThere = RenewalRules.AddWebDetails(new RenewalStatus { State = "renewed", Season = 5, SourceKind = "tmdb" }, new RenewalStatus { State = "notConfirmed", Season = 5 }, now);
Check(notThere.State == "renewed" && notThere.DetailsSource is null && notThere.DetailsChecked == now, "details: a web search that confirms nothing changes nothing, but counts as searched");
var keptLater = RenewalRules.KeepWebDetails(new RenewalStatus { State = "renewed", Season = 5, SourceKind = "tmdb" }, enriched);
Check(keptLater.State == "finalSeason" && keptLater.FilmingEnd == "2025-12" && keptLater.DetailsSource == enriched.DetailsSource && keptLater.Premiere is null, "details: kept on later runs, the estimate made again");
Check(!RenewalRules.DetailsDue(tmdbS5, keptLater, false, now.AddDays(40)) && RenewalRules.DetailsDue(tmdbS5, keptLater, false, now.AddDays(57)) && RenewalRules.DetailsDue(tmdbS5, keptLater, true, now.AddDays(1)), "details: searched again after 56 days or a TMDB change");
// TMDB behind the library: seasons 1 and 2 on TMDB (2 undated), the library has aired 1 to 3.
var lagging = new TmdbShow { Status = "Returning Series", LastSeason = 1, LastAirDate = new DateTime(2019, 9, 25), Seasons = new() { (1, new DateTime(2019, 8, 1), 8), (2, null, 0) } };
var lib = new List<(int Number, DateTime? Premiere, DateTime? LastEpisode)> { (1, new DateTime(2019, 8, 1), new DateTime(2019, 9, 25)), (2, new DateTime(2022, 3, 1), new DateTime(2022, 4, 5)), (3, new DateTime(2025, 3, 1), new DateTime(2025, 4, 5)) };
Check(RenewalRules.LastAired(lagging, lib, now) == (3, new DateTime(2025, 4, 5)), "last aired: the library is ahead of TMDB");
Check(RenewalRules.FromTmdb(lagging, now, RenewalRules.LibraryLastSeason(lib, now)) is null, "TMDB: a season the library already has is not upcoming");
Check(RenewalRules.FromTmdb(lagging, now) is { Season: 2 }, "TMDB alone still reads its own seasons");
Check(RenewalRules.FromWeb(new[] { Src("other", "renewed", 40, "2026-01-22") }, 40, now, now).State == "notConfirmed", "web: aggregator alone doesn't count");
Check(RenewalRules.FromWeb(new[] { Src("trade", "renewed", 39, "2026-01-22") }, 40, now, now).State == "notConfirmed", "web: must name the next season");
Check(RenewalRules.FromWeb(new[] { Src("trade", "renewed", 40, null) }, 40, now, now).State == "notConfirmed", "web: undated source doesn't count");
RenewalSource Site(string host, string kind, string says, int season, string? date) =>
    new() { Url = $"https://{host}/news/{says}-{season}", Publisher = host, Kind = kind, Says = says, Season = season, Date = date };
Check(RenewalRules.FromWeb(new[] { Site("studio.example", "production", "final_season", 3, "2026-07-13") }, 3, now, now).State == "finalSeason", "web: the studio's own announcement counts");
Check(RenewalRules.FromWeb(new[] { Site("news-a.example", "other", "final_season", 3, "2026-06-26"), Site("news-b.example", "other", "final_season", 3, "2026-07-02") }, 3, now, now).State == "finalSeason", "web: two other sites agreeing count");
Check(RenewalRules.FromWeb(new[] { Site("news-a.example", "other", "renewed", 3, "2026-06-26"), new RenewalSource { Url = "https://news-a.example/other", Kind = "other", Says = "renewed", Season = 3, Date = "2026-07-01" } }, 3, now, now).State == "notConfirmed", "web: two pages of one site are one source");
Check(RenewalRules.FromWeb(new[] { Site("trade.example", "trade", "renewed", 3, null), Site("news-a.example", "other", "renewed", 3, "2026-06-26") }, 3, now, now).State == "renewed", "web: an undated trade report backed by a dated one counts");
Check(RenewalRules.FromWeb(new[] { Site("news-a.example", "other", "final_season", 3, "2026-06-26"), Site("news-b.example", "other", "final_season", 3, "2026-07-02"), Site("old.example", "other", "not_confirmed", 3, "2025-03-12") }, 3, now, now).State == "finalSeason", "web: an older not-confirmed report doesn't block a confirmation");
Check(RenewalRules.FromWeb(new[] { Site("news-a.example", "other", "renewed", 4, "2026-06-26"), Site("news-b.example", "other", "renewed", 4, "2026-07-02"), Site("trade.example", "trade", "cancelled", 3, "2026-06-28") }, 4, now, now).State == "notConfirmed", "web: corroborated renewal against a trade cancellation is a conflict");
var multi = Site("trade.example", "trade", "renewed", 16, "2025-04-02"); multi.SeasonTo = 19;
Check(RenewalRules.FromWeb(new[] { multi }, 17, now, new DateTime(2026, 5, 17)) is { State: "renewed", Season: 17 }, "web: a multi-season order covers the next season");
var oldMulti = Site("trade.example", "trade", "renewed", 12, "2022-01-10"); oldMulti.SeasonTo = 18;
Check(RenewalRules.FromWeb(new[] { oldMulti }, 17, now, new DateTime(2026, 5, 17)).State == "renewed", "web: an older multi-season order still counts");
var shortMulti = Site("trade.example", "trade", "renewed", 14, "2025-04-02"); shortMulti.SeasonTo = 16;
Check(RenewalRules.FromWeb(new[] { shortMulti }, 17, now, new DateTime(2026, 5, 17)).State == "notConfirmed", "web: an order that ends before the next season doesn't cover it");
var finalMulti = Site("trade.example", "trade", "final_season", 16, "2025-04-02"); finalMulti.SeasonTo = 19;
Check(RenewalRules.FromWeb(new[] { finalMulti }, 17, now, new DateTime(2026, 5, 17)).State == "renewed", "web: a multi-season order ending later makes the next season renewed, not final");
// An order only the URLs date: trades without a date field, one site that names only the last season.
var urlDated = new List<RenewalSource>
{
    new() { Url = "https://trade.example/2025/tv/news/example-show-renewed-four-seasons", Publisher = "Trade A", Kind = "trade", Says = "renewed", Season = 16, SeasonTo = 19 },
    new() { Url = "https://other-trade.example/2025/04/example-show-renewed-1234/", Publisher = "Trade B", Kind = "trade", Says = "renewed", Season = 16, SeasonTo = 19 },
    new() { Url = "https://fans.example/article/2025-04-02/example-show-renewed-through-season-19/", Publisher = "Fan site", Date = "2025-04-02", Kind = "other", Says = "renewed", SeasonTo = 19 },
};
var urlDatedStatus = RenewalRules.FromWeb(urlDated, 17, now, new DateTime(2026, 5, 17));
Check(urlDatedStatus is { State: "renewed", Season: 17, SeasonTo: 19 } && urlDatedStatus.SourceDate == "2025-04-01", "web: a trade dated by its URL confirms a multi-season order: " + urlDatedStatus.State + " " + urlDatedStatus.SourceDate);
Check(RenewalRules.FromWeb(new[] { urlDated[2], new RenewalSource { Url = "https://fans2.example/2025/04/03/x", Publisher = "Fans 2", Kind = "other", Says = "renewed", SeasonTo = 19 } }, 17, now, new DateTime(2026, 5, 17)).State == "renewed", "web: \"renewed through season 19\" without a first season covers the next one");
Check(RenewalPrompts.DateFromUrl("https://x.example/2025/04/02/y") == new DateTime(2025, 4, 2) && RenewalPrompts.DateFromUrl("https://x.example/a/2025-04-02/") == new DateTime(2025, 4, 2)
    && RenewalPrompts.DateFromUrl("https://x.example/2025/04/y-1236356360/") == new DateTime(2025, 4, 1) && RenewalPrompts.DateFromUrl("https://x.example/2025/tv/news/y") is null
    && RenewalPrompts.DateFromUrl("https://x.example/news/y-1236907508/") is null, "dates from URLs");
var multiStatus = RenewalRules.FromWeb(new[] { multi }, 17, now, new DateTime(2026, 5, 17));
Check(multiStatus.SeasonTo == 19 && multiStatus.BuildLine() == "Seasons 17–19 confirmed", "line: multi-season order: " + multiStatus.BuildLine());
var finalMultiStatus = RenewalRules.FromWeb(new[] { finalMulti }, 17, now, new DateTime(2026, 5, 17));
Check(finalMultiStatus.FinalOrder && finalMultiStatus.BuildLine() == "Seasons 17–19 confirmed as final", "line: final multi-season order: " + finalMultiStatus.BuildLine());
Check(new RenewalStatus { State = "renewed", Season = 17, SeasonTo = 19, Premiere = "2027-10", PremiereLevel = "estimated" }.BuildLine() == "Seasons 17–19 confirmed · Season 17 estimated late 2027", "line: multi-season details name their season");
Check(new RenewalStatus { State = "renewed", Season = 17, SeasonTo = 19, Premiere = "2027-early", PremiereLevel = "window" }.BuildLine() == "Seasons 17–19 confirmed · Season 17 premieres early 2027", "line: announced part of the year");
Check(new RenewalStatus { State = "renewed", Season = 5, Premiere = "2027-mid", PremiereLevel = "window" }.BuildLine() == "Season 5 confirmed · Premieres mid 2027", "line: announced part of the year, one season");
Check(RenewalRules.NormalizePremiere("Midseason 2027") == "2027-early" && RenewalRules.NormalizePremiere("fall 2026") == "2026-late" && RenewalRules.NormalizePremiere("2027-mid") == "2027-mid"
    && RenewalRules.NormalizePremiere("2027") == "2027" && RenewalRules.NormalizePremiere("2027-03") == "2027-03" && RenewalRules.NormalizePremiere("TBA") is null, "premiere slots map to early, mid or late");
var slotSources = new[] { Src("trade", "renewed", 9, premiere: "2027"), Src("network", "renewed", 9, premiere: "2027-early") };
Check(RenewalRules.FromWeb(slotSources, 9, now, now) is { Premiere: "2027-early", PremiereLevel: "window" }, "web: an announced part of the year beats a bare year");
Check(new RenewalStatus { State = "renewed", SourceKind = "web", Rules = 7, WebSources = new() { Src("trade", "renewed", 9, premiere: "2027") } }.NeedsPremiereResearch
    && !new RenewalStatus { State = "renewed", SourceKind = "web", Rules = 8, WebSources = new() { Src("trade", "renewed", 9, premiere: "2027") } }.NeedsPremiereResearch, "a year-only premiere from older rules is searched again once");
var carried = RenewalRules.CarryOver(new RenewalStatus { State = "renewed", Season = 17, SeasonTo = 19, Premiere = "2026-09-27", PremiereLevel = "exact" }, 18)!;
Check(carried.Season == 18 && carried.SeasonTo == 19 && carried.Premiere is null && carried.BuildLine() == "Seasons 18–19 confirmed", "carry-over: the order covers the next season: " + carried.BuildLine());
var carriedLast = RenewalRules.CarryOver(carried, 19)!;
Check(carriedLast.SeasonTo is null && carriedLast.BuildLine() == "Season 19 confirmed", "carry-over: one season left: " + carriedLast.BuildLine());
var carriedFinal = RenewalRules.CarryOver(RenewalRules.CarryOver(finalMultiStatus, 18), 19)!;
Check(carriedFinal.State == "finalSeason" && carriedFinal.BuildLine() == "Season 19 confirmed as final", "carry-over: last season of a final order: " + carriedFinal.BuildLine());
Check(RenewalRules.CarryOver(carriedLast, 20) == carriedLast && RenewalRules.CarryOver(carried, 18) == carried, "carry-over: nothing to carry");
Check(UiTextStore.RestorePlaceholders(UiTextStore.ProtectPlaceholders("Seasons {0}–{1} confirmed")) == "Seasons {0}–{1} confirmed", "DeepL placeholders: two seasons");
var noRange = System.Text.Json.JsonSerializer.Deserialize<UiText>(System.Text.Json.JsonSerializer.Serialize(UiText.English))!;
Check(noRange.Problem() is null, "wording: English passes the check");
noRange.SeasonsConfirmed = "Seasons {0} confirmed";
Check(noRange.Problem() == "seasonsConfirmed needs exactly the placeholders {0} and {1}", "wording: a range needs {1}: " + noRange.Problem());
Check(RenewalRules.FromWeb(new[] { Src("network", "renewed", 16, special: true) }, 16, now, now).State == "notConfirmed", "web: a special is not a season");
Check(RenewalRules.FromWeb(new[] { Src("trade", "renewed", 3), Src("trade", "cancelled", 2) }, 3, now, now).State == "notConfirmed", "web: conflict means not yet confirmed");
Check(RenewalRules.FromWeb(new[] { Src("trade", "cancelled", 5, "2014-05-09"), Src("trade", "renewed", 6, "2014-06-30") }, 6, new DateTime(2014, 7, 5), new DateTime(2014, 4, 17)).State == "renewed", "web: a pickup after a cancellation is a renewal");
Check(RenewalRules.FromWeb(new[] { Src("trade", "renewed", 3, "2025-08-26"), Src("trade", "cancelled", 3, "2026-08-14") }, 3, now, now).State == "cancelled", "web: a cancellation after a renewal wins");
var cancelledWeb = RenewalRules.FromWeb(new[] { Src("network", "cancelled", 2) }, 3, now, now);
Check(cancelledWeb.State == "cancelled" && cancelledWeb.BuildLine() == "Cancelled after season 2", "web: cancelled line");
Check(RenewalRules.FromWeb(new[] { Src("trade", "renewed", 9, premiere: "2027-05"), Src("network", "renewed", 9, premiere: "2027-05-21") }, 9, now, now).Premiere == "2027-05-21", "web: most precise premiere wins");

// Lines and visibility.
var est = new RenewalStatus { State = "finalSeason", Season = 4, Production = "Filming 2027", Premiere = "2028-06", PremiereLevel = "estimated" };
Check(est.BuildLine() == "Season 4 confirmed as final · Filming 2027 · Estimated mid 2028", "line: " + est.BuildLine());
Check(new RenewalStatus { State = "renewed", Season = 4, Production = "Filming 2027", Premiere = "2028-06", PremiereLevel = "estimated" }.BuildLine() == "Season 4 confirmed · Filming 2027 · Estimated mid 2028", "line: renewed with estimate");
Check(new RenewalStatus { State = "revival", RevivalTitle = "Example Show", RevivalYear = 2027, Premiere = "2027-10-12", PremiereLevel = "exact" }.BuildLine() == "Revival confirmed · Example Show (2027) · Premieres 12 Oct 2027", "line: revival");
var nc = new RenewalStatus { State = "notConfirmed", Season = 9, LastAired = new DateTime(2026, 6, 25) };
Check(nc.BuildLine() == "Season 9 not yet confirmed" && nc.IsVisible(now, 6), "not yet confirmed shown within 6 months");
Check(!nc.IsVisible(new DateTime(2027, 1, 1), 6) && nc.IsVisible(new DateTime(2027, 1, 1), 0), "hidden after 6 months; 0 never hides");
Check(!new RenewalStatus { State = "notConfirmed", Season = 40, LastAired = now, Airing = true }.IsVisible(now, 6), "hidden while a season airs");
Check(est.SameNews(new RenewalStatus { State = "finalSeason", Season = 4, Production = "Filming 2027", Premiere = "2028-06", PremiereLevel = "estimated", Checked = now })
    && !est.SameNews(new RenewalStatus { State = "finalSeason", Season = 4, Production = "Filming 2027", Premiere = "2028-06-18", PremiereLevel = "exact" }), "changed only on news");

// Qualification: clearly ended shows are not checked.
Check(!RenewalRules.Qualifies(false, true, Tmdb("""{"status":"Ended"}"""), now, now, 12), "TMDB Ended skipped");
Check(!RenewalRules.Qualifies(false, true, Tmdb("""{"status":"Returning Series","type":"Miniseries"}"""), now, now, 12), "miniseries skipped");
Check(!RenewalRules.Qualifies(true, false, null, now, now, 12), "Jellyfin Ended skipped");
Check(RenewalRules.Qualifies(false, false, null, new DateTime(2026, 6, 25), now, 12) && !RenewalRules.Qualifies(false, false, null, new DateTime(2025, 6, 25), now, 12), "recent last episode qualifies");
Check(RenewalRules.Qualifies(false, false, Tmdb("""{"status":"Returning Series"}"""), now.AddMonths(-21), now, 12)
    && !RenewalRules.Qualifies(false, false, Tmdb("""{"status":"Returning Series"}"""), now.AddMonths(-40), now, 12)
    && !RenewalRules.Qualifies(false, false, null, now.AddMonths(-21), now, 12), "TMDB returning series stays active through a long gap");

// Backoff between web searches for "not yet confirmed".
var waitOld = new RenewalStatus { State = RenewalStatus.NotConfirmed, Season = 3, WebChecked = now.AddDays(-20), TmdbState = "Returning Series|2|2||" };
var waitNew = new RenewalStatus { State = RenewalStatus.NotConfirmed, Season = 3 };
Check(RenewalRules.NextWait(waitOld, waitNew, false, 14) == 28, "backoff: nothing new doubles 14 to 28");
waitOld.WebWaitDays = 28;
Check(RenewalRules.NextWait(waitOld, waitNew, false, 14) == 56, "backoff: 28 to 56");
waitOld.WebWaitDays = 56;
Check(RenewalRules.NextWait(waitOld, waitNew, false, 14) == 56, "backoff: capped at 56");
Check(RenewalRules.NextWait(waitOld, waitNew, true, 14) == 14, "backoff: reset starts at 14");
Check(RenewalRules.NextWait(null, waitNew, false, 14) == 14, "backoff: first search starts at 14");
var dec8 = new DateTime(2026, 12, 8);
Check(RenewalRules.NextWait(waitOld, new RenewalStatus { State = RenewalStatus.Renewed, Season = 3 }, false, 14, dec8) == 56, "backoff: confirmed season without a premiere waits 56");
Check(RenewalRules.NextWait(waitOld, new RenewalStatus { State = RenewalStatus.Renewed, Season = 3, Premiere = "2027-03", PremiereLevel = "estimated" }, false, 14, dec8) == 56, "backoff: premiere within 4 months waits 56");
Check(RenewalRules.NextWait(waitOld, new RenewalStatus { State = RenewalStatus.Renewed, Season = 3, Premiere = "2027-late", PremiereLevel = "window" }, false, 14, dec8) == 90, "backoff: premiere far off waits 90");
Check(RenewalRules.NextWait(waitOld, new RenewalStatus { State = RenewalStatus.Renewed, Season = 3, Premiere = "2027-01-12", PremiereLevel = "exact" }, false, 14, dec8) == 90, "backoff: exact premiere waits 90");
Check(RenewalRules.CurrentWait(new RenewalStatus { State = RenewalStatus.Renewed, Season = 3, Premiere = "2028-06", PremiereLevel = "estimated" }, true, 14, dec8) == 14, "backoff: a TMDB change brings a confirmed season forward");
Check(RenewalRules.CurrentWait(waitOld, false, 14) == 56 && RenewalRules.CurrentWait(waitOld, true, 14) == 14, "backoff: current wait and reset");
Check(RenewalRules.ResetsWait(waitOld, "Returning Series|3|2|3|2027-01-10", now.AddDays(-60), false), "backoff: TMDB change resets");
Check(!RenewalRules.ResetsWait(waitOld, "Returning Series|2|2||", now.AddDays(-60), false), "backoff: no TMDB change, no reset");
Check(RenewalRules.ResetsWait(waitOld, "Returning Series|2|2||", now.AddDays(-2), false), "backoff: a season ending after the last search resets");
Check(!RenewalRules.ResetsWait(waitOld, "Returning Series|2|2||", now.AddDays(-2), true), "backoff: still airing, no reset");
Check(RenewalRules.TmdbState(Tmdb("""{"status":"Returning Series"}""")) is { Length: > 0 }, "TMDB state string");

// Parsing Claude's reply.
var parsed = RenewalPrompts.ParseCheck("""{"sources":[{"url":"https://deadline.com/x","publisher":"Deadline","date":"2026-05-12","kind":"trade","says":"renewed","season":4,"special":false,"premiere":"","production_stage":"filming","production_year":2027}]}""");
Check(parsed.Count == 1 && parsed[0].Season == 4 && parsed[0].Premiere is null && parsed[0].Production == "Filming 2027", "renewal reply parsed");
var undated = new List<RenewalSource> { new() { Url = "https://www.deadline.com/2026/05/show-series-3/?utm=x", Kind = "trade", Says = "final_season", Season = 3 } };
RenewalPrompts.FillDates(undated, new Dictionary<string, string> { [RenewalPrompts.NormalizeUrl("https://deadline.com/2026/05/show-series-3")] = "May 12, 2026" });
Check(undated[0].Date == "2026-05-12", "missing date filled from the search result's page_age: " + undated[0].Date);
Check(RenewalPrompts.ParsePageAge("3 days ago") is null && RenewalPrompts.ParsePageAge("2026-05-12T08:00:00Z") == new DateTime(2026, 5, 12), "page_age parsing");
var ages = new Dictionary<string, string>();
RenewalPrompts.Walk(System.Text.Json.Nodes.JsonNode.Parse("""[{"type":"web_search_tool_result","content":[{"type":"web_search_result","url":"https://bbc.co.uk/x","page_age":"May 12, 2026"}]}]"""), ages);
Check(ages.TryGetValue("https://bbc.co.uk/x", out var age1) && age1 == "May 12, 2026", "page_age found in the reply");

// The search plan fits the cap: the season, cancellation and multi-season order are covered first.
var plan3 = RenewalPrompts.SearchPlan("Example Show", 5, 3);
Check(plan3.Contains("up to 3 searches") && plan3.IndexOf("season 5 renewed or cancelled") < plan3.IndexOf("renewed through season"), "search plan: season first, then multi-season order");
Check(RenewalPrompts.SearchPlan("Example Show", 5, 2).Contains("then \"Example Show renewed through season\""), "search plan with two searches keeps the multi-season search");
Check(RenewalPrompts.SearchPlan("Example Show", 5, 1).Contains("renewed cancelled renewed through"), "search plan with one search combines all three");

Check(ClaudeWriter.RemainingSearches(3, 3) == 1 && ClaudeWriter.RemainingSearches(3, 1) == 2 && ClaudeWriter.RemainingSearches(5, 0) == 5, "a resumed turn gets only the searches left");

// Search log: which search found each source, and after which one the outcome was settled.
var traceSteps = SearchTrace.Steps(System.Text.Json.Nodes.JsonNode.Parse("""
[{"type":"server_tool_use","id":"s1","name":"web_search","input":{"query":"Example Show season 3"}},
 {"type":"web_search_tool_result","tool_use_id":"s1","content":[{"type":"web_search_result","url":"https://deadline.com/2026/05/example-show-renewed/"},{"type":"web_search_result","url":"https://example.com/a"}]},
 {"type":"server_tool_use","id":"s2","name":"web_search","input":{"query":"Example Show cancelled"}},
 {"type":"web_search_tool_result","tool_use_id":"s2","content":[{"type":"web_search_result","url":"https://example.com/b"}]}]
"""));
Check(traceSteps.Count == 2 && traceSteps[0].Query == "Example Show season 3" && traceSteps[0].Results == 2 && traceSteps[1].Results == 1, "search steps read from the reply");
var traceSources = new List<RenewalSource>
{
    new() { Url = "https://deadline.com/2026/05/example-show-renewed/", Kind = "trade", Says = "renewed", Season = 3, Date = "2026-05-12" },
    new() { Url = "https://example.com/b", Kind = "other", Says = "not_confirmed", Season = 3 },
};
var trace = SearchTrace.Build(traceSteps, traceSources, f => RenewalRules.Outcome(RenewalRules.FromWeb(f, 3, now, new DateTime(2026, 3, 1))));
Check(trace.Used == 2 && trace.DecidedAt == 1 && trace.Searches[0].NewSources == 1 && trace.Searches[1].NewSources == 1 && trace.Outcome.StartsWith("renewed 3"), "outcome settled after the first search: " + trace.DecidedAt + " " + trace.Outcome);
var none = SearchTrace.Build(traceSteps, new List<RenewalSource>(), f => RenewalRules.Outcome(RenewalRules.FromWeb(f, 3, now, null)));
Check(none.DecidedAt == 0, "nothing found is settled at 0");
Check(RenewalRules.FromWeb(undated, 3, now, new DateTime(2025, 11, 1)).State == "finalSeason", "dated by page_age counts");
var labelled = new List<RenewalSource> { new() { Url = "https://www.bbc.co.uk/mediacentre/2026/show", Kind = "other" }, new() { Url = "https://deadline.com/x", Kind = "other" }, new() { Url = "https://en.wikipedia.org/wiki/X", Kind = "other" }, new() { Url = "https://notdeadline.com/x", Kind = "other" } };
RenewalPrompts.Classify(labelled);
Check(labelled.Select(l => l.Kind).SequenceEqual(new[] { "network", "trade", "other", "other" }), "sources classified by site");
var sv = new RenewalStatus { State = "finalSeason", Season = 4, ProductionStage = "filming", ProductionYear = 2027, Premiere = "2028-06", PremiereLevel = "estimated" };
Check(sv.BuildLine("sv-SE") == "Säsong 4 bekräftad som sista · Inspelning 2027 · Beräknad premiär mitten av 2028", "Swedish line: " + sv.BuildLine("sv-SE"));
Check(sv.BuildLine("en") == "Season 4 confirmed as final · Filming 2027 · Estimated mid 2028", "English line from structured production");
// Series status written into Jellyfin.
Check(RenewalRules.SeriesStatusFor(new RenewalStatus { State = "renewed" }, false) == MediaBrowser.Model.Entities.SeriesStatus.Continuing
    && RenewalRules.SeriesStatusFor(new RenewalStatus { State = "finalSeason" }, false) == MediaBrowser.Model.Entities.SeriesStatus.Continuing, "series status: confirmed season → Continuing");
Check(RenewalRules.SeriesStatusFor(new RenewalStatus { State = "cancelled" }, false) == MediaBrowser.Model.Entities.SeriesStatus.Ended, "series status: cancelled → Ended");
Check(RenewalRules.SeriesStatusFor(null, true) == MediaBrowser.Model.Entities.SeriesStatus.Ended, "series status: ended on TMDB → Ended");
Check(RenewalRules.SeriesStatusFor(new RenewalStatus { State = "revival" }, true) == MediaBrowser.Model.Entities.SeriesStatus.Continuing, "series status: revival of an ended series → Continuing");
Check(RenewalRules.SeriesStatusFor(new RenewalStatus { State = "notConfirmed" }, false) is null && RenewalRules.SeriesStatusFor(null, false) is null, "series status: not yet confirmed leaves Jellyfin's own");

// Filming start: estimate and wording.
var filmingSources = new[]
{
    new RenewalSource { Url = "https://studio.example/a", Kind = "production", Says = "final_season", Season = 3, Date = "2026-07-13", ProductionStage = "filming", ProductionYear = 2026 },
    new RenewalSource { Url = "https://news.example/b", Kind = "trade", Says = "final_season", Season = 3, Date = "2026-06-26", ProductionStage = "filming" },
};
Check(RenewalRules.FilmingStart(filmingSources) == "2026-06", "filming start from the earliest filming report: " + RenewalRules.FilmingStart(filmingSources));
Check(RenewalRules.FilmingStart(new[] { new RenewalSource { Url = "https://x.example", ProductionStage = "filming", ProductionDate = "2026-05-18", Date = "2026-07-01" } }) == "2026-05", "a stated filming date wins over the report date");
Check(RenewalRules.EstimateFromFilming("2026-06", new DateTime(2026, 12, 8)) == "2027-02", "premiere about 8 months after filming starts");
Check(RenewalRules.EstimateFromFilming("2025-01", new DateTime(2026, 12, 8)) is null, "a filming estimate that has passed gives way to the season rhythm");
Check(RenewalRules.EstimateFromFilming("2026-06", new DateTime(2026, 12, 8), 2028) is null, "a filming estimate outside the announced year is dropped");
var filmedDone = new RenewalStatus { State = "finalSeason", Season = 3, ProductionStage = "filming", ProductionYear = 2026, FilmingStart = "2026-06", Premiere = "2027-02", PremiereLevel = "estimated" };
Check(filmedDone.BuildLine() == "Season 3 confirmed as final · Filmed mid 2026 · Estimated early 2027", "line after filming: " + filmedDone.BuildLine());
Check(filmedDone.BuildLine("sv") == "Säsong 3 bekräftad som sista · Inspelad mitten av 2026 · Beräknad premiär början av 2027", "Swedish line after filming: " + filmedDone.BuildLine("sv"));
var filmingNow = new RenewalStatus { State = "renewed", Season = 5, ProductionStage = "filming", ProductionYear = DateTime.UtcNow.Year, FilmingStart = DateTime.UtcNow.ToString("yyyy-MM"), Premiere = "2027-03", PremiereLevel = "window" };
Check(filmingNow.BuildLine() == $"Season 5 confirmed · Filming {DateTime.UtcNow.Year} · Premieres March 2027", "line while filming, announced month: " + filmingNow.BuildLine());
// Filming that is over.
var dec = new DateTime(2026, 12, 8);
Check(RenewalText.Production("filming", 2025, "en", null, dec) == "Filmed 2025", "a filming year that is over reads Filmed: " + RenewalText.Production("filming", 2025, "en", null, dec));
Check(RenewalText.Production("filming", 2026, "en", null, dec) == "Filming 2026", "filming this year still reads Filming");
Check(RenewalText.Production("wrapped", 2026, "en", null, dec) == "Filmed 2026", "a wrap with a year reads Filmed");
Check(RenewalText.Production("wrapped", null, "en", null, dec, "2026-09") == "Filmed late 2026", "a wrap date gives the part of the year");
Check(RenewalText.Production("wrapped", null, "en", null, dec) == "Filming wrapped", "a wrap without any date");
var wrapSources = new[]
{
    new RenewalSource { Url = "https://trade.example/a", Kind = "trade", Says = "renewed", Season = 3, Date = "2025-03-02", ProductionStage = "filming", ProductionYear = 2025 },
    new RenewalSource { Url = "https://studio.example/b", Kind = "production", Says = "renewed", Season = 3, Date = "2025-10-20", ProductionStage = "wrapped", ProductionDate = "2025-10" },
};
Check(RenewalRules.FilmingEnd(wrapSources) == "2025-10" && RenewalRules.FilmingStart(wrapSources) == "2025-03", "filming start and end kept apart");
Check(RenewalRules.EstimateFromFilming("2025-03", new DateTime(2025, 11, 1), null, "2025-10") == "2026-03", "premiere about 5 months after the wrap");
var wrapped = RenewalRules.FromWeb(wrapSources, 3, new DateTime(2025, 11, 1), new DateTime(2024, 5, 1));
Check(wrapped.ProductionStage == "wrapped" && wrapped.FilmingEnd == "2025-10", "the furthest stage wins: " + wrapped.ProductionStage);
Check(new RenewalStatus { State = "finalSeason" }.BuildLine() == "Final season confirmed", "final season without a number");
Check(new RenewalStatus { State = "renewed", Season = 5, Premiere = "2027-11", PremiereLevel = "estimated" }.BuildLine() == "Season 5 confirmed · Estimated late 2027", "late in the year");
Check(new RenewalStatus { State = "renewed", Season = 13, Premiere = "2027-03-04", PremiereLevel = "exact" }.BuildLine("de") == "Staffel 13 bestätigt · Start am 4. März 2027", "German line");
Check(new RenewalStatus { State = "cancelled", Season = 2 }.BuildLine("nb") == "Kansellert etter sesong 2" && new RenewalStatus { State = "cancelled", Season = 2 }.BuildLine("no") == "Kansellert etter sesong 2", "Norwegian line");
Check(new RenewalStatus { State = "renewed", Season = 2 }.BuildLine("ja") == "Season 2 confirmed", "unknown language falls back to English");
Check(new RenewalStatus { State = "renewed", Season = 2, Production = "Filming 2027" }.BuildLine("sv") == "Säsong 2 bekräftad", "old free-text production only in English");
var withLines = new RenewalStatus { State = "renewed", Season = 2 }.WithLines("sv-SE", new[] { "sv", "de" });
Check(withLines.LineLanguage == "sv" && withLines.Line == "Säsong 2 bekräftad" && withLines.Lines!.Keys.SequenceEqual(new[] { "en", "sv", "de" }), "lines for every configured language");
var renewalDir = Directory.CreateTempSubdirectory();
var renewalStore = new RenewalStore(renewalDir.FullName, NullLogger<RenewalStore>.Instance);
var someId = Guid.NewGuid();
renewalStore.Write(someId, est);
Check(renewalStore.Read(someId)?.BuildLine() == est.BuildLine(), "renewal store round trip");
var renewalJson = JsonSerializer.Serialize(new Insights { Renewal = est });
Check(renewalJson.Contains("\"renewal\":{") && renewalJson.Contains("\"premiereLevel\":\"estimated\""), "renewal in the API answer");

// Series type: recorded by the renewal pass, looked up once on demand, cached on disk.
var typeDir = Directory.CreateTempSubdirectory();
var typeCalls = 0;
var typeSources = new Sources(new FakeHttpFactory(req => { typeCalls++; return req.RequestUri!.AbsolutePath.EndsWith("/tv/101") ? "{\"id\":101,\"type\":\"Miniseries\",\"status\":\"Ended\"}" : "{\"id\":102,\"type\":\"\"}"; }), NullLogger<Sources>.Instance);
var typePath = Path.Combine(typeDir.FullName, "series-type.json");
var types = new SeriesTypes(typePath, typeSources, NullLogger<SeriesTypes>.Instance);
var mini = new MediaBrowser.Controller.Entities.TV.Series { Id = Guid.NewGuid(), Name = "Example Mini" };
MediaBrowser.Model.Entities.ProviderIdsExtensions.SetProviderId(mini, MediaBrowser.Model.Entities.MetadataProvider.Tmdb, "101");
var untyped = new MediaBrowser.Controller.Entities.TV.Series { Id = Guid.NewGuid(), Name = "Example Show" };
MediaBrowser.Model.Entities.ProviderIdsExtensions.SetProviderId(untyped, MediaBrowser.Model.Entities.MetadataProvider.Tmdb, "102");
var noId = new MediaBrowser.Controller.Entities.TV.Series { Id = Guid.NewGuid(), Name = "Example Other" };
Check(await types.GetAsync(mini, "key", CancellationToken.None) == "Miniseries" && typeCalls == 1, "series type looked up on demand");
Check(await types.GetAsync(mini, "key", CancellationToken.None) == "Miniseries" && typeCalls == 1, "series type cached");
Check(await types.GetAsync(untyped, "key", CancellationToken.None) is null && await types.GetAsync(untyped, "key", CancellationToken.None) is null && typeCalls == 2, "empty TMDB type is unknown, and cached");
Check(await types.GetAsync(noId, "key", CancellationToken.None) is null && await types.GetAsync(mini, null, CancellationToken.None) == "Miniseries" && typeCalls == 2, "no TMDB id or key: no lookup");
var scripted = Guid.NewGuid();
types.Record(scripted, "Scripted", DateTime.UtcNow);
types.KeepOnly(new[] { mini.Id, scripted });
types.Save();
var typesReread = new SeriesTypes(typePath, typeSources, NullLogger<SeriesTypes>.Instance);
Check(typesReread.Known(scripted) == "Scripted" && typesReread.Known(mini.Id) == "Miniseries" && !File.ReadAllText(typePath).Contains(untyped.Id.ToString("N")), "series types saved, gone series dropped");
var typeJson = JsonSerializer.Serialize(new Insights { SeriesType = "Miniseries" });
Check(typeJson.Contains("\"seriesType\":\"Miniseries\"") && !JsonSerializer.Serialize(new Insights()).Contains("seriesType"), "seriesType in the API answer only when known");

// Live task progress: phases map onto the progress bar, the bar never goes back, and the last run is kept.
var progressDir = Directory.CreateTempSubdirectory();
var reported = new List<double>();
var tracker = new TaskProgress(new FakePaths(progressDir.FullName), NullLogger<TaskProgress>.Instance);
var prog = tracker.Begin("generate", new SyncProgress(reported.Add));
prog.Phase("selecting", 0, 5);
prog.At(1);
prog.Phase("gathering", prog.Percent, 40, 4);
prog.Step("Example Film (2001)");
Check(Math.Abs(reported[^1] - 13.75) < 0.001 && tracker.Snapshot()["generate"] is { Phase: "gathering", Done: 1, Total: 4, Current: "Example Film (2001)", Running: true }, "gathering 1 of 4 is at 13.75 %");
prog.Phase("batch", 40, 40);
prog.Batch("write", DateTime.UtcNow, 27, 18);
Check(tracker.Snapshot()["generate"] is { Phase: "batch", BatchRequests: 27, BatchDone: 18, Percent: 40 }, "batch waits at 40 %");
prog.Report(20);
Check(reported[^1] == 40, "the bar never moves back");
prog.Count(c => { c.Written = 22; c.Skipped = 3; });
var progUsage = new UsageLog(new PriceTable());
prog.Finish("done", null, progUsage);
Check(reported[^1] == 100 && tracker.Snapshot()["generate"] is { Running: false, LastRun: { Written: 22, Skipped: 3, Status: "done" } }, "finished run summarised");
var reread = new TaskProgress(new FakePaths(progressDir.FullName), NullLogger<TaskProgress>.Instance);
Check(reread.Snapshot()["generate"].LastRun?.Written == 22, "last run kept across restarts");

// Headline IDs and the nfo <tag> written for collection plugins.
Check(Insights.HeadlineId("A cult classic") == "Cult" && Insights.HeadlineId("cult favourite") == "Cult" && Insights.HeadlineId(null) is null, "headline IDs, old wording mapped");
var tagCfg = new Jellyfin.Plugin.MediaInsights.Configuration.PluginConfiguration { DisabledTags = "A mind-bender, Cult" };
Check(!tagCfg.TagAllowed("A mind-bender") && !tagCfg.TagAllowed("A cult classic") && tagCfg.TagAllowed("A modern classic"), "headlines turned off by wording or by ID");
var tagNfo = "<?xml version=\"1.0\"?>\n<movie>\n  <title>Example</title>\n  <tag>Cult</tag>\n</movie>\n";
var withTag = InsightsStore.SetTag(tagNfo, "Classic", "Cult");
Check(withTag.Contains("<tag>Classic</tag>") && !withTag.Contains("<tag>Cult</tag>") && withTag.TrimEnd().EndsWith("</movie>"), "nfo tag swapped: " + withTag);
Check(InsightsStore.SetTag(withTag, "Classic", null) == withTag, "nfo tag not added twice");
Check(!InsightsStore.SetTag(withTag, null, "Classic").Contains("<tag>"), "nfo tag removed");

// Connections from TMDb filmographies: the same rules, films outside the library included.
{
    var self = Guid.NewGuid();
    var owned = Guid.NewGuid();
    var credits = System.Text.Json.Nodes.JsonNode.Parse("""
        {"cast":[{"id":1,"vote_count":50,"release_date":"2001-01-01"},{"id":2,"vote_count":40,"release_date":"2002-01-01"},
          {"id":3,"vote_count":99,"release_date":"2003-01-01","character":"Self"},{"id":4,"vote_count":2,"release_date":"2004-01-01"},
          {"id":5,"vote_count":99,"release_date":"2999-01-01"}],
         "crew":[{"id":6,"vote_count":30,"release_date":"2005-01-01","job":"Director"},{"id":7,"vote_count":30,"release_date":"2005-01-01","job":"Writer"}]}
        """)!;
    var filmography = TmdbConnections.ParseFilmography(credits);
    Check(filmography.Acted.SequenceEqual(new[] { 1, 2 }) && filmography.Directed.SequenceEqual(new[] { 6 }), "tmdb connections: released acted and directed films with votes, no appearances as oneself");
    TmdbFilm Film(int id) => TmdbConnections.ParseFilm(System.Text.Json.Nodes.JsonNode.Parse($$$"""
        {"id":{{{id}}},"title":"Film {{{id}}}","release_date":"200{{{id}}}-01-01","belongs_to_collection":{"id":9},
         "credits":{"crew":[{"id":20,"name":"Dee Director","job":"Director"}],"cast":[{"id":100,"name":"Other Spelling"},{"id":21,"name":"Pat Pal","profile_path":"/p.jpg"}]}}
        """)!);
    var answer = TmdbConnections.Build("Lead", self, 100, new TmdbFilmography(new() { 1, 2 }, new()), new() { Film(1), Film(2) },
        new() { new TmdbSeries(9, "Example Collection", 3, "/b.jpg") }, id => id == 1 ? owned : null, _ => null, _ => null, _ => true);
    var outside = TmdbConnections.StandIn(2);
    Check(answer.Source == "tmdb" && answer.DirectedBy.Single().Name == "Dee Director" && answer.DirectedBy.Single().Items!.OrderBy(i => i).SequenceEqual(new[] { owned, outside }.OrderBy(i => i)),
        "tmdb connections: directors over library and outside films");
    Check(answer.FrequentCoStars.Single().Name == "Pat Pal" && answer.FrequentCoStars.Single().Id == TmdbConnections.StandIn(21) && answer.FrequentCoStars.Single().LibraryCount == 0,
        "tmdb connections: co-stars by TMDb ID, the person themselves left out");
    Check(answer.OutsideFilms!.Single().Id == outside && answer.OutsideFilms!.Single().Tmdb == 2, "tmdb connections: only films the library lacks are described");
    Check(answer.Themes.Single() is { Films: 2, CollectionSize: 3 } && answer.OutsidePictures!.Any(p => p.Path == "/b.jpg") && answer.OutsidePictures!.Any(p => p.Path == "/p.jpg"),
        "tmdb connections: film series as themes, with pictures");
    var library = new ConnectionsIndex
    {
        Titles = new()
        {
            new() { Id = Guid.NewGuid(), Actors = new() { "Once", "Twice", "Both" }, Directors = new() { "Both" } },
            new() { Id = Guid.NewGuid(), Actors = new() { "Twice" }, Directors = new() { "Both" } },
            new() { Id = Guid.NewGuid(), Show = true, Actors = new() { "Once" } },
        },
    };
    Check(LibraryConnections.PeopleWithFilms(library, 2).SequenceEqual(new[] { "Both", "Twice" }), "tmdb connections: fetched ahead for people with two or more films, shows not counted");
}

// Library connections: a small made-up library.
{
    Guid G(int n) => new Guid(n, 0, 0, new byte[8]);
    ConnectionTitle Film(int n, int year, string[] actors, params string[] directors) =>
        new() { Id = G(n), Name = "Film " + n, Year = year, Actors = actors.ToList(), Directors = directors.Length > 0 ? directors.ToList() : null };
    var index = new ConnectionsIndex
    {
        Built = DateTime.UtcNow,
        Titles = new()
        {
            Film(1, 2001, new[] { "Lead", "Pal", "Once" }, "Dir A"),
            Film(2, 2005, new[] { "Lead", "Pal", "Other" }, "Dir A"),
            Film(3, 2010, new[] { "Lead", "Other", "Pal" }, "Dir B", "Lead"),
            Film(4, 2012, new[] { "Lead" }, "Dir C"),
            Film(5, 2015, new[] { "Other", "Pal" }, "Dir A"),
            Film(6, 2016, new[] { "Stranger" }, "Lead"), // directed, not acted: doesn't count
            new() { Id = G(7), Name = "Show 7", Show = true, Actors = new() { "Lead", "Other", "Guest" } },
        },
        Collections = new()
        {
            new() { Id = G(100), Name = "Themes", Children = new() { G(101), G(102) } },
            new() { Id = G(101), Name = "Theme one", Films = new() { G(1), G(2), G(5) } },
            new() { Id = G(102), Name = "Theme two", Films = new() { G(3), G(4) } },
            new() { Id = G(200), Name = "Formats", Children = new() { G(201) } },
            new() { Id = G(201), Name = "Wide", Films = new() { G(1), G(2), G(3) } },
            new() { Id = G(300), Name = "Loose", Films = new() { G(2), G(4) } },
        },
    };
    LibraryConnections.AddAncestors(index.Collections);
    var c = LibraryConnections.Compute(index, "Lead", null, _ => true, _ => null);
    Check(c.Films == 4 && c.Shows == 1 && c.Person.LibraryCount == 5, "connections: films and shows counted from acting credits only");
    Check(c.DirectedBy.Select(d => d.Name + d.FilmsTogether).SequenceEqual(new[] { "Dir A2" }), "connections: directors with 2+ films together, the person themselves left out");
    Check(c.Reunions.Select(r => r.Name).SequenceEqual(new[] { "Film 3", "Film 2", "Film 1", "Film 4" }) && c.Reunions[2].RecurringCoStars.Single().Name == "Pal",
        "connections: reunions by recurring co-stars, newest first on ties; one-off actors left out");
    Check(c.FrequentCoStars.Select(p => p.Name + p.FilmsTogether + "/" + p.LibraryCount).SequenceEqual(new[] { "Pal3/4", "Other2/4" }), "connections: frequent co-stars (2+ films together) by films together, then appearances");
    Check(c.Themes.Select(t => t.Name + t.Films).SequenceEqual(new[] { "Wide3", "Loose2", "Theme two2", "Theme one2" }), "connections: leaf collections with 2+ films, parents left out");
    var themed = LibraryConnections.Compute(index, "Lead", G(100).ToString("N"), _ => true, _ => null);
    Check(themed.Themes.Select(t => t.Name).SequenceEqual(new[] { "Theme two", "Theme one" }), "connections: only collections under the chosen parents");
    var withTop = LibraryConnections.Compute(index, "Lead", G(100).ToString() + ", top", _ => true, _ => null);
    Check(withTop.Themes.Select(t => t.Name).SequenceEqual(new[] { "Loose", "Theme two", "Theme one" }), "connections: \"top\" adds collections not inside any other");
    var hidden = LibraryConnections.Compute(index, "Lead", null, id => id != G(3), _ => null);
    Check(hidden.Films == 3 && hidden.Reunions.All(r => r.Id != G(3)) && hidden.Themes.All(t => !t.Items.Contains(G(3))), "connections: titles the user can't see are left out");
    var cstats = LibraryConnections.Stats(index, G(100).ToString("N"));
    Check(cstats.Films == 6 && cstats.Shows == 1 && cstats.RecurringActors == 3 && cstats.Collections == 6 && cstats.ThemeCollections == 2 && cstats.ActorsWithThemes == 3,
        "connections: overview counts");
    Check(c.CoStarGroups.Select(g => g.Members.Count + ":" + g.FilmsTogether + (g.Title is null ? "" : "t")).SequenceEqual(new[] { "1:3", "1:2" }), "connections: co-stars with their own film sets stay single entries");

    // Groups: co-stars sharing exactly the same films are one entry, titled by series, director or films.
    ConnectionTitle F(int n, int year, string? series, string[] actors, params string[] directors) =>
        new() { Id = G(n), Name = "Film " + n, Year = year, TmdbCollection = series, Actors = actors.ToList(), Directors = directors.ToList() };
    var gi = new ConnectionsIndex
    {
        Format = ConnectionsIndex.CurrentFormat,
        Titles = new()
        {
            F(11, 2001, "77", new[] { "Lead", "Ens A", "Ens B" }, "Dir X"),
            F(12, 2003, "77", new[] { "Lead", "Ens A", "Ens B" }, "Dir Y"),
            F(13, 2005, null, new[] { "Lead", "Reg A", "Reg B" }, "Dir Z"),
            F(14, 2009, null, new[] { "Lead", "Reg A", "Reg B", "Duo" }, "Dir Z"),
            F(15, 2011, null, new[] { "Lead", "Duo", "Pair" }, "Dir P"),
            F(16, 2013, null, new[] { "Lead", "Duo", "Pair" }, "Dir Q"),
        },
        Collections = new() { new() { Id = G(500), Name = "Example Saga Collection", Tmdb = "77", Films = new() { G(11), G(12) } } },
    };
    // Person search: whole name, then start of name, then start of a word, then anywhere; more titles first.
    var pi = new ConnectionsIndex
    {
        People = new()
        {
            new() { Name = "Anna Example", Movies = 2 },
            new() { Name = "Ann", Series = 2 },
            new() { Name = "Joanna Sample", Movies = 5 },
            new() { Name = "Lee Ann Test", Movies = 2, Series = 1 },
            new() { Name = "Annabel Test", Movies = 9 },
            new() { Name = "Other Person", Movies = 4 },
        },
    };
    var found = LibraryConnections.MatchPeople(pi, " ann ").Select(p => p.Name).ToList();
    Check(found.SequenceEqual(new[] { "Ann", "Annabel Test", "Anna Example", "Lee Ann Test", "Joanna Sample" }),
        "connections: person search order (" + string.Join("; ", found) + ")");
    Check(!LibraryConnections.MatchPeople(pi, "  ").Any(), "connections: an empty person search finds nobody");
    var gc = LibraryConnections.Compute(gi, "Lead", null, _ => true, _ => null);
    string Describe(CoStarGroup g) => string.Join("+", g.Members.Select(m => m.Name)) + "|" + (g.Title is null ? "-" : g.Title.Kind + ":" + (g.Title.Name ?? string.Join("/", (IEnumerable<string>?)g.Title.Titles ?? g.Title.Surnames!)));
    Check(gc.CoStarGroups.Select(Describe).SequenceEqual(new[] { "Duo|-", "Pair|-", "Reg A+Reg B|members:A/B", "Ens A+Ens B|series:Example Saga" })
        && gc.CoStarGroups.Count == 4, "connections: groups formed (" + string.Join("; ", gc.CoStarGroups.Select(Describe)) + ")");
    var byMembers = gc.CoStarGroups.ToDictionary(g => string.Join("+", g.Members.Select(m => m.Name)));
    Check(byMembers["Ens A+Ens B"].Title!.Kind == "series" && byMembers["Ens A+Ens B"].Title!.Name == "Example Saga" && byMembers["Ens A+Ens B"].Title!.Id == G(500),
        "connections: a film series group is named after the collection, without \"Collection\"");
    Check(byMembers["Reg A+Reg B"].Title!.Kind == "members" && byMembers["Reg A+Reg B"].Title!.Surnames!.SequenceEqual(new[] { "A", "B" }), "connections: a small group is named by its surnames, ahead of the director");
    // Bigger groups: the director; two groups never share one title (the lower takes its next rule).
    string[] Cast(params string[] extra) => new[] { "Lead", "M1", "M2", "M3", "M4" }.Concat(extra).ToArray();
    var di2 = new ConnectionsIndex
    {
        Titles = new()
        {
            F(61, 2001, null, Cast("N1", "N2", "N3", "N4"), "Dir Z"), F(62, 2004, null, Cast("N1", "N2", "N3", "N4"), "Dir Z"),
            F(63, 2008, null, Cast(), "Dir Z"),
            F(64, 2010, null, new[] { "Lead", "N1", "N2", "N3", "N4" }, "Dir Z"),
        },
    };
    var dg = LibraryConnections.Compute(di2, "Lead", null, _ => true, _ => null).CoStarGroups;
    Check(dg.Select(Describe).SequenceEqual(new[] { "N1+N2+N3+N4|director:Dir Z", "M1+M2+M3+M4|films:Film 61/Film 62" }),
        "connections: big groups by director, a second group with the same director falls back to its films (" + string.Join("; ", dg.Select(Describe)) + ")");
    // Someone sharing all of a group's films and more joins that group and keeps their own entry;
    // the group's own members don't join smaller groups.
    var ji = new ConnectionsIndex
    {
        Titles = new()
        {
            F(81, 2001, null, new[] { "Lead", "J1", "J2", "Extra", "Part", "P2" }, "D1"), F(82, 2004, null, new[] { "Lead", "J1", "J2", "Extra", "Part", "P2" }, "D2"),
            F(83, 2007, null, new[] { "Lead", "J1", "J2", "Extra" }, "D3"), F(84, 2010, null, new[] { "Lead", "Extra" }, "D4"),
        },
    };
    var jg = LibraryConnections.Compute(ji, "Lead", null, _ => true, _ => null).CoStarGroups;
    Check(jg.Select(g => string.Join("+", g.Members.Select(m => m.Name)) + ":" + g.FilmsTogether).SequenceEqual(new[] { "Extra:4", "Extra+J1+J2:3", "P2+Part:2" }),
        "connections: co-stars sharing more films join the group (" + string.Join("; ", jg.Select(g => string.Join("+", g.Members.Select(m => m.Name)) + ":" + g.FilmsTogether)) + ")");
    // Director teams: co-directors of 2+ films are one entry; one with other films keeps their own.
    var ti2 = new ConnectionsIndex
    {
        Titles = new()
        {
            F(91, 1990, null, new[] { "Lead" }, "Joel Example"), F(92, 2000, null, new[] { "Lead" }, "Joel Example", "Ethan Example"),
            F(93, 2004, null, new[] { "Lead" }, "Joel Example", "Ethan Example"), F(94, 2010, null, new[] { "Lead" }, "Ann Lord", "Bo Miller"),
            F(95, 2012, null, new[] { "Lead" }, "Ann Lord", "Bo Miller"), F(96, 2014, null, new[] { "Lead" }, "Solo Dir"),
        },
    };
    var tg = LibraryConnections.Compute(ti2, "Lead", null, _ => true, _ => null).DirectorGroups;
    string DescribeD(CoStarGroup g) => string.Join("+", g.Members.Select(m => m.Name)) + ":" + g.FilmsTogether + (g.Title is null ? "" : "|" + g.Title.Name);
    Check(tg.Select(DescribeD).SequenceEqual(new[] { "Joel Example:3", "Joel Example+Ethan Example:2|Joel & Ethan Example", "Ann Lord+Bo Miller:2|Lord & Miller" }),
        "connections: director teams (" + string.Join("; ", tg.Select(DescribeD)) + ")");
    Check(LibraryConnections.TeamName(new[] { "Lana Example", "Lilly Example" }) == "Lana & Lilly Example" && LibraryConnections.TeamName(new[] { "A One", "B Two", "C Three" }) == "One, Two & Three",
        "connections: team names");
    // Directs often: actors the person directed in 2+ films, grouped like co-stars.
    var dd = new ConnectionsIndex
    {
        Titles = new()
        {
            F(101, 2001, null, new[] { "Boss", "R1", "R2", "R3", "R4", "One" }, "Boss"), F(102, 2005, null, new[] { "R1", "R2", "R3", "R4", "Muse" }, "Boss"),
            F(103, 2009, null, new[] { "Muse" }, "Boss"), F(104, 2010, null, new[] { "R1" }, "Other"),
        },
    };
    dd.Collections = new() { new() { Id = G(700), Name = "Example Theme", Films = new() { G(101), G(103), G(104) } } };
    var dc = LibraryConnections.Compute(dd, "Boss", null, _ => true, _ => null);
    Check(dc.DirectedThemes.Single().Films == 2 && dc.Themes.Count == 0, "connections: themes for directed films");
    Check(dc.DirectedFilms == 3 && dc.FrequentlyDirected.Select(c => c.Name + c.FilmsTogether).SequenceEqual(new[] { "R12", "Muse2", "R22", "R32", "R42" })
        && dc.DirectedGroups.Select(DescribeD).SequenceEqual(new[] { "R1+R2+R3+R4:2|", "Muse:2" }) && dc.DirectedGroups[0].Title!.Kind == "films",
        "connections: directs often (" + string.Join("; ", dc.DirectedGroups.Select(DescribeD)) + ")");
    // Film series: the TMDb name when the library has no collection for it; else a "... Collection" holding the films.
    var ti = new ConnectionsIndex
    {
        Titles = new() { F(71, 2001, "88", new[] { "Lead", "S1", "S2", "S3", "S4" }, "D1"), F(72, 2004, "88", new[] { "Lead", "S1", "S2", "S3", "S4" }, "D1"), F(73, 2007, null, new[] { "Lead", "S1", "S2", "S3", "S4" }, "D2"), F(74, 2009, null, new[] { "Lead", "S1", "S2", "S3", "S4" }, "D2") },
        TmdbCollectionNames = new() { ["88"] = "Example Heist Collection" },
        Collections = new() { new() { Id = G(600), Name = "Other Example Collection", Films = new() { G(73), G(74) } } },
    };
    var series1 = LibraryConnections.GroupTitle(ti, ti.Titles.Take(2).ToList(), new() { new() { Name = "S1" }, new() { Name = "S2" }, new() { Name = "S3" }, new() { Name = "S4" } }, "Lead");
    var series2 = LibraryConnections.GroupTitle(ti, ti.Titles.Skip(2).ToList(), new() { new() { Name = "S1" }, new() { Name = "S2" } }, "Lead");
    Check(series1.Kind == "series" && series1.Name == "Example Heist" && series1.Id is null && series2.Kind == "series" && series2.Name == "Other Example" && series2.Id == G(600),
        "connections: series named from TMDb, or from a library collection called \"... Collection\"");
    Check(LibraryConnections.Surname("Robert De Niro") == "De Niro" && LibraryConnections.Surname("Example Person Jr.") == "Person" && LibraryConnections.Surname("Cher") == "Cher"
        && LibraryConnections.Surname("Anna van der Berg") == "van der Berg", "connections: surnames");
    Check(byMembers["Duo"].Title is null && byMembers["Duo"].FilmsTogether == 3 && byMembers["Pair"].Title is null, "connections: different film sets stay apart");
    // Sort: films together, then most library appearances, then the most recent shared film.
    var si = new ConnectionsIndex
    {
        Titles = new()
        {
            F(31, 2001, null, new[] { "Lead", "Old", "Big" }, "D"),
            F(32, 2002, null, new[] { "Lead", "Old", "Big" }, "E"),
            F(33, 2010, null, new[] { "Lead", "New" }, "F"),
            F(34, 2012, null, new[] { "Lead", "New" }, "G"),
            F(35, 2015, null, new[] { "Big", "X" }, "H"),
        },
    };
    var sc = LibraryConnections.Compute(si, "Lead", null, _ => true, _ => null);
    Check(sc.FrequentCoStars.Select(c => c.Name).SequenceEqual(new[] { "Big", "New", "Old" })
        && sc.CoStarGroups.Select(g => g.Members[0].Name).SequenceEqual(new[] { "Big", "New" }), "connections: co-stars sorted by films together, appearances, then latest film");
    var di = new ConnectionsIndex
    {
        Titles = new()
        {
            F(41, 2001, null, new[] { "Lead" }, "Dir Old"), F(42, 2002, null, new[] { "Lead" }, "Dir Old"),
            F(43, 2010, null, new[] { "Lead" }, "Dir New"), F(44, 2012, null, new[] { "Lead" }, "Dir New"),
            F(45, 2003, null, new[] { "Lead" }, "Dir Busy"), F(46, 2004, null, new[] { "Lead" }, "Dir Busy"), F(47, 2020, null, new[] { "X" }, "Dir Busy"),
        },
    };
    Check(LibraryConnections.Compute(di, "Lead", null, _ => true, _ => null).DirectedBy.Select(d => d.Name + d.LibraryCount).SequenceEqual(new[] { "Dir Busy3", "Dir New2", "Dir Old2" }),
        "connections: directors sorted by films together, films directed, then latest film");
    var gi2 = new ConnectionsIndex { Titles = new() { F(21, 2000, null, new[] { "Lead", "W", "X", "Y", "Z" }, "D1"), F(22, 2002, null, new[] { "Lead", "W", "X", "Y", "Z" }, "D2") } };
    var t2 = LibraryConnections.Compute(gi2, "Lead", null, _ => true, _ => null).CoStarGroups.Single().Title!;
    Check(t2.Kind == "films" && t2.Titles!.SequenceEqual(new[] { "Film 21", "Film 22" }), "connections: otherwise the first two films, oldest first");
    Check(LibraryConnections.SeriesName("Exempelsagan-samlingen") == "Exempelsagan" && LibraryConnections.SeriesName("Collection") == "Collection", "connections: series names trimmed");

    var json = System.Text.Json.JsonSerializer.Serialize(index);
    var loaded = System.Text.Json.JsonSerializer.Deserialize<ConnectionsIndex>(json)!;
    Check(loaded.Collections.Single(x => x.Id == G(101)).Ancestors!.Single() == G(100) && loaded.Titles.Single(t => t.Id == G(7)).Show, "connections: index survives a save and load");
}


// Genres and tags for search: whole words only, in the asked language or English.
{
    var li = new LabelIndex { Labels = new() };
    void L(string kind, string name, Dictionary<string, List<string>> terms) => li.Labels[kind + ":" + name] = new LabelEntry { Kind = kind, Name = name, Terms = terms };
    L("genre", "Science Fiction", new() { ["sv"] = new() { "Science fiction", "Sci-fi" }, ["en"] = new() { "sci-fi" } });
    L("genre", "Western", new() { ["sv"] = new() { "Västern" }, ["en"] = new() });
    L("tag", "holiday season", new() { ["sv"] = new() { "Helger" }, ["de"] = new() { "Feiertage" }, ["en"] = new() { "holidays" } });
    L("tag", "4k", new() { ["sv"] = new(), ["en"] = new() });
    var m1 = LabelTranslations.Match(li, " västern ", "sv-SE");
    Check(m1.Genres.SequenceEqual(new[] { "Western" }) && m1.Tags.Count == 0, "labels: a translation finds the genre, case ignored");
    Check(LabelTranslations.Match(li, "väst", "sv").Genres.Count == 0, "labels: a partly typed word finds nothing");
    Check(LabelTranslations.Match(li, "sci-fi", "sv").Genres.SequenceEqual(new[] { "Science Fiction" }), "labels: other common words count");
    Check(LabelTranslations.Match(li, "holidays", "sv").Tags.SequenceEqual(new[] { "holiday season" }), "labels: English words count in every language");
    Check(LabelTranslations.Match(li, "feiertage", "sv").Tags.Count == 0 && LabelTranslations.Match(li, "feiertage", null).Tags.Count == 1, "labels: other languages only count without a language");
    Check(LabelTranslations.Match(li, "season", "sv").Tags.Count == 1, "labels: a whole word of the name counts");
    Check(LabelTranslations.Words("västern, helger  sci-fi").SequenceEqual(new[] { "västern", "helger", "sci-fi" }) && LabelTranslations.Words(" västern ").Count == 0,
        "labels: a search splits into words at spaces and commas");
    var batch = new[] { new LabelEntry { Kind = "genre", Name = "Western" }, new LabelEntry { Kind = "tag", Name = "4k" } };
    var lparsed = LabelTranslations.ParseJson("{\"labels\":[{\"name\":\"western\",\"terms\":{\"sv\":[\"Västern\",\"Western\",\" \"],\"en\":[\"cowboy film\"]}},{\"name\":\"Unknown\",\"terms\":{\"sv\":[\"X\"],\"en\":[]}}]}", batch, new[] { "sv", "en" });
    Check(lparsed is not null && lparsed.Count == 1 && lparsed["Western"]["sv"].SequenceEqual(new[] { "Västern" }) && lparsed["Western"]["en"].Single() == "cowboy film",
        "labels: reply read, the name itself and unknown labels left out");
    var ldir = Directory.CreateTempSubdirectory();
    var lstore = new LabelTranslations(Path.Combine(ldir.FullName, "labels.json"), NullLogger.Instance);
    lstore.Save(li);
    var lreread = new LabelTranslations(Path.Combine(ldir.FullName, "labels.json"), NullLogger.Instance);
    Check(lreread.Search("helger", "sv").Tags.SequenceEqual(new[] { "holiday season" }), "labels: translations survive a save and load");
    li.Labels["genre:Western"].Titles = 12;
    li.Labels["tag:holiday season"].Titles = 30;
    li.Labels["genre:Science Fiction"].Titles = 40;
    var sug = LabelTranslations.SuggestLabels(li, "hel", "sv");
    Check(sug.Single().Text == "Helger" && sug.Single().Titles == 30, "labels: suggestions in the user's language");
    Check(LabelTranslations.SuggestLabels(li, "se", "sv").Single().Text == "holiday season", "labels: a later word of the name is suggested");
    Check(sug.Single().Language == "sv" && LabelTranslations.SuggestLabels(li, "se", "sv").Single().Language == string.Empty,
        "labels: suggestions say which language their text is in");
    Check(LabelTranslations.WordStartRank("Science fiction", "fic") == 1 && LabelTranslations.WordStartRank("Science fiction", "sci") == 0 && LabelTranslations.WordStartRank("Science fiction", "ien") == -1,
        "labels: word starts only");
    var people = new ConnectionsIndex { People = new() { new() { Name = "Sam Example", Movies = 3 }, new() { Name = "Example Sample", Movies = 50 } } };
    var lmerged = LabelTranslations.Merge(LabelTranslations.SuggestLabels(li, "s", "sv").Concat(LibraryConnections.SuggestPeople(people, "s")), 5);
    Check(lmerged.Select(x => x.Text).SequenceEqual(new[] { "Science fiction", "holiday season", "Sam Example", "Example Sample" }),
        "labels: suggestions merged, genres and tags first, word start first, then most titles (" + string.Join("; ", lmerged.Select(x => x.Text)) + ")");
    var many = new ConnectionsIndex { People = Enumerable.Range(1, 9).Select(n => new IndexedPerson { Name = "Sam Person" + n, Movies = n }).ToList() };
    var withLabel = LabelTranslations.Merge(LabelTranslations.SuggestLabels(li, "s", "sv").Concat(LibraryConnections.SuggestPeople(many, "s")), 5);
    var onlyPeople = LabelTranslations.Merge(LibraryConnections.SuggestPeople(many, "s"), 5);
    Check(withLabel.Count(x => x.Kind == "person") == 2 && withLabel.Count == 4 && onlyPeople.Count == 5,
        "labels: at most two people while a genre or tag matches, else people fill every place");
    var req = LabelTranslations.Request(batch, new[] { "sv", "en" }, new PluginConfiguration());
    Check(req.Model == "claude-haiku-5-5" && req.Part == "translate", "labels: Haiku by default, counted as translation");
}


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

class FakeHttpFactory : IHttpClientFactory
{
    private readonly Func<HttpRequestMessage, string> _answer;

    public FakeHttpFactory(Func<HttpRequestMessage, string> answer) => _answer = answer;

    public HttpClient CreateClient(string name) => new(new Handler(_answer));

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string> _answer;

        public Handler(Func<HttpRequestMessage, string> answer) => _answer = answer;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(_answer(request)) });
    }
}

/// <summary>Reports right away (Progress&lt;T&gt; posts to a thread pool).</summary>
class SyncProgress : IProgress<double>
{
    private readonly Action<double> _report;

    public SyncProgress(Action<double> report) => _report = report;

    public void Report(double value) => _report(value);
}
