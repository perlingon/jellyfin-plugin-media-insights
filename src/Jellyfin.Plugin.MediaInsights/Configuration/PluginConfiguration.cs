using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.MediaInsights.Configuration;

/// <summary>
/// Values that used to be settings and are now part of the plugin's logic. Their old keys stay in
/// <see cref="PluginConfiguration"/> so saved configs still load, but they are no longer read.
/// </summary>
public static class FixedSettings
{
    /// <summary>Titles Claude didn't know are retried after this many days (or now, from the Overview tab).</summary>
    public const int RetryUnknownDays = 30;

    /// <summary>Model for the renewal check's web step: it only reports what sources say; fixed rules decide.</summary>
    public const string RenewalModel = "claude-haiku-5-5";

    /// <summary>Shows whose last episode aired within this many months are checked.</summary>
    public const int RenewalQualifyMonths = 12;

    /// <summary>Base wait in days between web checks of a show not yet confirmed (doubles when nothing new is found).</summary>
    public const int RenewalRecheckDays = 14;

    /// <summary>
    /// Share of the monthly cost cap that rewrites (older formats, outdated parts, fills that need
    /// Claude) may use. The rest is kept for titles that have no insights yet.
    /// </summary>
    public const decimal RewriteCapShare = 0.8m;
}

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Claude API key. Falls back to the ANTHROPIC_API_KEY environment variable.</summary>
    public string ApiKey { get; set; } = string.Empty;

    public string Model { get; set; } = "claude-sonnet-5-5";

    /// <summary>low, medium, high or max.</summary>
    public string Effort { get; set; } = "medium";

    /// <summary>Show the insights on detail pages in the Jellyfin web client (needs the File Transformation plugin).</summary>
    public bool ShowInWebUi { get; set; } = true;

    /// <summary>
    /// Headings, labels and the renewal line in the languages used on the server (written once
    /// per language by Claude). Off: English everywhere.
    /// </summary>
    public bool TranslateUi { get; set; }

    /// <summary>DeepL API key (the free tier is enough), used for interface words when there is no Anthropic key.</summary>
    public string DeepLApiKey { get; set; } = string.Empty;

    /// <summary>Add short and long plot summaries.</summary>
    public bool FetchPlots { get; set; } = true;

    /// <summary>Whether plots are added: they are on and an OMDb key is set (Claude only fills in titles OMDb has no plot for).</summary>
    public bool PlotsOn() => FetchPlots && !string.IsNullOrWhiteSpace(OmdbApiKey);

    /// <summary>OMDb API key (omdbapi.com). Without one, Claude writes the plots.</summary>
    public string OmdbApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Titles made in one of the Languages (e.g. a Swedish film when "sv" is set) get
    /// their original title as the main title, with the library's title as "aka".
    /// </summary>
    public bool OriginalTitleForOwnLanguages { get; set; } = true;

    /// <summary>The title in the asked language (from Wikidata) is the main title, the English one the "aka".</summary>
    public bool LocalizedTitleAsMain { get; set; }

    /// <summary>TMDb API key or read access token (themoviedb.org), for localized taglines.</summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>Put a plot into Jellyfin's own overview: "off", "short" or "long".</summary>
    public string OverviewMode { get; set; } = "off";

    /// <summary>Languages to translate the texts into besides English, e.g. "sv, de".</summary>
    public string Languages { get; set; } = string.Empty;

    /// <summary>
    /// Translate the library's genres and tags into the Languages, so apps can find titles by a genre
    /// or tag in the user's language (GET /MediaInsights/Labels/Search). Genres use TMDb's names when
    /// a TMDb key is set; the rest is written by <see cref="LabelModel"/>.
    /// </summary>
    public bool TranslateLabels { get; set; } = true;

    /// <summary>Model that translates genres and tags.</summary>
    public string LabelModel { get; set; } = "claude-haiku-5-5";

    /// <summary>
    /// Master switch for everything translated (texts and interface words). Off keeps the
    /// language list but translates nothing. Null (saved before this setting existed) = on.
    /// </summary>
    public bool? UseTranslations { get; set; }

    /// <summary>The languages to translate into, or none when translations are off.</summary>
    public string TranslationLanguages() => UseTranslations == false ? string.Empty : Languages;

    /// <summary>Whether interface words are translated (needs translations on).</summary>
    public bool TranslateUiOn() => TranslateUi && UseTranslations != false;

    /// <summary>
    /// Run the "Generate media insights" task through the Message Batches API:
    /// about half the price, results within 24 hours (usually much sooner).
    /// </summary>
    public bool UseBatchApi { get; set; }

    /// <summary>No longer read (now fixed, see <see cref="FixedSettings"/>); kept so saved configs load.</summary>
    public bool UpgradeOldTexts { get; set; } = true;

    /// <summary>Generate for films.</summary>
    public bool EnableMovies { get; set; } = true;

    /// <summary>Generate for series.</summary>
    public bool EnableSeries { get; set; } = true;

    /// <summary>Most titles generated per run of the scheduled task.</summary>
    public int TitlesPerRun { get; set; } = 20;

    /// <summary>Also write the texts into the title's .nfo file (kept when Jellyfin rewrites it). Off by default: it writes into the media folders.</summary>
    public bool WriteToNfo { get; set; }

    /// <summary>
    /// Serve the consensus (short and long) and its headline. Off still writes them in the same
    /// Claude call, so turning it back on brings them back at once; they are only hidden from the
    /// API and the web UI (the .nfo keeps everything, as the plugin's backup).
    /// </summary>
    public bool WriteConsensus { get; set; } = true;

    /// <summary>
    /// Heading above the consensus. The default "Consensus" is shown in each language's own
    /// word; any other text is shown as written. Empty means the default.
    /// </summary>
    public string ConsensusHeading { get; set; } = string.Empty;

    /// <summary>Own title for the mood line (apps); empty = "Mood", translated.</summary>
    public string MoodTitle { get; set; } = string.Empty;

    /// <summary>Own title before the heads-up; empty = "Heads-up", translated.</summary>
    public string HeadsUpTitle { get; set; } = string.Empty;

    /// <summary>Own title above the trivia; empty = "Trivia", translated.</summary>
    public string TriviaTitle { get; set; } = string.Empty;

    /// <summary>Own title before the awards line; empty = "Awards", translated.</summary>
    public string AwardsTitle { get; set; } = string.Empty;

    /// <summary>An own title as written, or null for the translated default.</summary>
    public static string? OwnTitle(string? value, string english)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) || string.Equals(v, english, StringComparison.Ordinal) ? null : v;
    }

    /// <summary>"replace": a headline replaces the heading; "prefix": "Consensus – A cult classic".</summary>
    public string HeadlineFormat { get; set; } = "replace";

    /// <summary>Serve the mood line; written either way (see <see cref="WriteConsensus"/>).</summary>
    public bool WriteMood { get; set; } = true;

    /// <summary>Serve the heads-up; written either way (see <see cref="WriteConsensus"/>).</summary>
    public bool WriteHeadsUp { get; set; } = true;

    /// <summary>Draw trivia from the title's English Wikipedia article.</summary>
    public bool FetchWikipediaTrivia { get; set; } = true;

    /// <summary>Fetch won and nominated awards from Wikidata.</summary>
    public bool FetchWikidataAwards { get; set; } = true;

    /// <summary>No longer read (the limit now uses TMDb votes, see <see cref="HiddenGemMaxTmdbVotes"/>); kept so saved configs load.</summary>
    public int HiddenGemMaxVotes { get; set; } = 25000;

    /// <summary>"A hidden gem" only for titles with fewer TMDb votes than this (needs a TMDb key); 0 = no limit.</summary>
    public int HiddenGemMaxTmdbVotes { get; set; } = 300;

    /// <summary>Check whether series are renewed, cancelled or ending (own scheduled task).</summary>
    public bool EnableRenewalCheck { get; set; } = true;

    /// <summary>Whether the renewal check runs: it is on and a TMDb key is set (without one it would search the web for every show).</summary>
    public bool RenewalCheckOn() => EnableRenewalCheck && !string.IsNullOrWhiteSpace(TmdbApiKey);

    /// <summary>No longer read (now fixed, see <see cref="FixedSettings"/>); kept so saved configs load.</summary>
    public string RenewalModel { get; set; } = "claude-haiku-5-5";

    /// <summary>No longer read (now fixed, see <see cref="FixedSettings"/>); kept so saved configs load.</summary>
    public int RenewalQualifyMonths { get; set; } = 12;

    /// <summary>Hide "not yet confirmed" this many months after the finale (checks keep running); 0 never hides.</summary>
    public int HideNotConfirmedMonths { get; set; } = 6;

    /// <summary>No longer read (now fixed, see <see cref="FixedSettings"/>); kept so saved configs load.</summary>
    public int RenewalRecheckDays { get; set; } = 14;

    /// <summary>Check the renewal status of a series about 10 minutes after it is added to the library.</summary>
    public bool CheckNewSeries { get; set; } = true;

    /// <summary>Write insights for new titles about 10 minutes after they are added (not with the Batch API, which waits for the nightly batch).</summary>
    public bool WriteNewTitles { get; set; } = true;

    /// <summary>Most web searches in one series' renewal check (1 to 5).</summary>
    public int RenewalMaxSearches { get; set; } = 3;

    /// <summary>Most series checked on the web per run of the renewal task (one Claude call each, up to <see cref="RenewalMaxSearches"/> searches).</summary>
    public int RenewalWebChecksPerRun { get; set; } = 25;

    /// <summary>Watch ended series for revivals (TMDB changes daily, a news search weekly).</summary>
    public bool RevivalWatch { get; set; }

    /// <summary>
    /// Write the renewal result into Jellyfin's series status (renewed → Continuing, cancelled or
    /// ended → Ended); the original is kept and put back when this is turned off.
    /// </summary>
    public bool WriteSeriesStatus { get; set; }

    /// <summary>Library connections for person pages: directors, reunions, frequent co-stars and recurring collections (no Claude).</summary>
    public bool EnableLibraryConnections { get; set; } = true;

    /// <summary>
    /// Apps with a Seerr server get connections from whole TMDb filmographies, films outside the
    /// library included (needs a TMDb key). Off: library only.
    /// </summary>
    public bool ConnectionsOutsideLibrary { get; set; }

    /// <summary>
    /// Collections whose collections count as themes, comma-separated collection IDs, plus "top" for
    /// collections not inside any other. Empty: every collection without collections in it counts.
    /// </summary>
    public string ThemeCollectionParents { get; set; } = string.Empty;

    /// <summary>Stop scheduled runs once this month's estimated Claude cost (US dollars) reaches this; 0 turns the cap off. Default 10.</summary>
    public decimal MonthlyCostCapUsd { get; set; } = 10m;

    /// <summary>No longer read (now fixed, see <see cref="FixedSettings"/>); kept so saved configs load.</summary>
    public bool FetchPrices { get; set; } = true;

    /// <summary>Own prices in the prices.json format, laid over the others (e.g. for a model the plugin doesn't know yet).</summary>
    public string PriceOverrides { get; set; } = string.Empty;

    /// <summary>No longer read (fixed at <see cref="FixedSettings.RetryUnknownDays"/>); kept so saved configs load.</summary>
    public int RetryUnknownDays { get; set; } = 30;

    /// <summary>Set by "Retry unknown titles now": unknown titles written before this are retried on the next run.</summary>
    public DateTime? RetryUnknownAfter { get; set; }

    /// <summary>
    /// Consensus headlines not to show, comma-separated: headline IDs (<see cref="Generation.Insights.HeadlineIds"/>),
    /// or the English wording as saved by 1.10.0.0. Stored texts keep them.
    /// </summary>
    public string DisabledTags { get; set; } = string.Empty;

    /// <summary>Whether a consensus headline may be shown (and tagged).</summary>
    public bool TagAllowed(string? label)
    {
        if (label is null)
        {
            return true;
        }

        if (!WriteConsensus)
        {
            return false;
        }

        var name = Generation.Insights.CurrentLabel(label);
        var id = Generation.Insights.HeadlineId(label);
        return !DisabledTags.Split(',').Select(t => t.Trim()).Any(t =>
            string.Equals(t, name, StringComparison.OrdinalIgnoreCase) || (id is not null && string.Equals(t, id, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Add the consensus headline's ID (e.g. "Cult") as a Jellyfin tag, and as a &lt;tag&gt; in the .nfo, for collection plugins.</summary>
    public bool HeadlineAsTag { get; set; }

    /// <summary>Web UI: show the mood line.</summary>
    public bool WebShowMood { get; set; } = true;

    /// <summary>Web UI: show the heads-up line.</summary>
    public bool WebShowHeadsUp { get; set; } = true;

    /// <summary>Web UI: show the trivia list.</summary>
    public bool WebShowTrivia { get; set; } = true;

    /// <summary>Web UI: show the awards line.</summary>
    public bool WebShowAwards { get; set; } = true;

    /// <summary>Web UI: show the consensus (and its headline).</summary>
    public bool WebShowConsensus { get; set; } = true;

    /// <summary>Web UI: where awards show: "line" (own line after the heads-up) or "trivia" (last trivia item).</summary>
    public string AwardsPlacement { get; set; } = "line";

    /// <summary>Web UI: show the renewal line on show pages.</summary>
    public bool WebShowRenewal { get; set; } = true;

    /// <summary>Web UI: show library connections on person pages.</summary>
    public bool WebShowConnections { get; set; } = true;

    public int TriviaCandidates { get; set; } = 40;

    public int TriviaMaxWords { get; set; } = 40;

    /// <summary>Most trivia items kept per title (1-10). Fewer pass the quality bar on many titles.</summary>
    public int TriviaMaxItems { get; set; } = 3;

    /// <summary><see cref="TriviaMaxItems"/> kept within 1-10.</summary>
    public int TriviaLimit() => Math.Clamp(TriviaMaxItems, 1, 10);

    public int TriviaMaxSourceWords { get; set; } = 150;

    public int TriviaProminentMin { get; set; } = 3;

    public double TriviaProminentShare { get; set; } = 0.08;

    public double TriviaProminentBoost { get; set; } = 2.5;

    public double BoostHiddenDetail { get; set; } = 4.0;

    public double BoostTheme { get; set; } = 3.0;

    public double BoostOnScreen { get; set; } = 2.5;

    public double BoostCraft { get; set; } = 2.5;

    public double BoostProduction { get; set; } = 1.0;

    public double BoostFranchise { get; set; } = 0.6;

    public double BoostOffScreen { get; set; } = 0.4;

    public double KindBoost(string? kind) => kind switch
    {
        "hidden_detail" => BoostHiddenDetail,
        "theme" => BoostTheme,
        "on_screen" => BoostOnScreen,
        "craft" => BoostCraft,
        "franchise" => BoostFranchise,
        "off_screen" => BoostOffScreen,
        _ => BoostProduction,
    };
}
