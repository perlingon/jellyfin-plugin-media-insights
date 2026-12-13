using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Anthropic.Models.Messages;
using Jellyfin.Plugin.MediaInsights.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// Which languages this server actually uses: the server's display language and metadata
/// language, each library's metadata language, and every user's preferred audio and
/// subtitle language.
/// </summary>
public class ServerLanguages
{
    // ISO 639-2 bibliographic codes (Jellyfin stores user preferences this way) that the
    // culture data doesn't know, plus the common ones so invariant-mode servers work too.
    private static readonly Dictionary<string, string> ThreeLetter = new()
    {
        ["eng"] = "en", ["swe"] = "sv", ["dan"] = "da", ["nor"] = "nb", ["nob"] = "nb", ["nno"] = "nb", ["fin"] = "fi",
        ["ger"] = "de", ["deu"] = "de", ["dut"] = "nl", ["nld"] = "nl", ["fre"] = "fr", ["fra"] = "fr", ["spa"] = "es",
        ["ita"] = "it", ["por"] = "pt", ["pol"] = "pl", ["cze"] = "cs", ["ces"] = "cs", ["hun"] = "hu", ["gre"] = "el",
        ["ell"] = "el", ["ice"] = "is", ["isl"] = "is", ["rus"] = "ru", ["ukr"] = "uk", ["tur"] = "tr", ["ara"] = "ar",
        ["heb"] = "he", ["hin"] = "hi", ["jpn"] = "ja", ["kor"] = "ko", ["chi"] = "zh", ["zho"] = "zh", ["tha"] = "th",
        ["vie"] = "vi", ["est"] = "et", ["lav"] = "lv", ["lit"] = "lt", ["rum"] = "ro", ["ron"] = "ro", ["slo"] = "sk",
        ["slk"] = "sk", ["slv"] = "sl", ["hrv"] = "hr", ["srp"] = "sr", ["bul"] = "bg", ["cat"] = "ca", ["ind"] = "id",
    };

    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IServerConfigurationManager _serverConfig;

    public ServerLanguages(ILibraryManager libraryManager, IUserManager userManager, IServerConfigurationManager serverConfig)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _serverConfig = serverConfig;
    }

    /// <summary>"sv-SE", "swe" or "sv" → "sv"; null for empty or unknown codes.</summary>
    public static string? ToTwoLetter(string? code)
    {
        var c = (code ?? string.Empty).Trim().ToLowerInvariant().Replace('_', '-').Split('-')[0];
        if (c.Length == 2)
        {
            return UiTexts.Main(c);
        }

        if (c.Length != 3)
        {
            return null;
        }

        if (ThreeLetter.TryGetValue(c, out var two))
        {
            return two;
        }

        try
        {
            return CultureInfo.GetCultures(CultureTypes.NeutralCultures)
                .FirstOrDefault(x => x.ThreeLetterISOLanguageName == c && x.TwoLetterISOLanguageName.Length == 2)?.TwoLetterISOLanguageName;
        }
        catch (Exception e) when (e is CultureNotFoundException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Language code → where it is used on this server ("server display language", "library Movies", "2 users' audio").</summary>
    public Dictionary<string, List<string>> Detect()
    {
        var found = new Dictionary<string, List<string>>();
        void Add(string? code, string why)
        {
            if (ToTwoLetter(code) is { } c)
            {
                if (!found.TryGetValue(c, out var list))
                {
                    found[c] = list = new List<string>();
                }

                if (!list.Contains(why))
                {
                    list.Add(why);
                }
            }
        }

        var server = _serverConfig.Configuration;
        Add(server.UICulture, "server display language");
        Add(server.PreferredMetadataLanguage, "server metadata language");
        foreach (var folder in _libraryManager.GetVirtualFolders())
        {
            Add(folder.LibraryOptions?.PreferredMetadataLanguage, $"library {folder.Name}");
        }

        var audio = new Dictionary<string, int>();
        var subtitles = new Dictionary<string, int>();
        foreach (var user in _userManager.GetUsers())
        {
            if (ToTwoLetter(user.AudioLanguagePreference) is { } a)
            {
                audio[a] = audio.GetValueOrDefault(a) + 1;
            }

            if (ToTwoLetter(user.SubtitleLanguagePreference) is { } s)
            {
                subtitles[s] = subtitles.GetValueOrDefault(s) + 1;
            }
        }

        foreach (var (c, n) in audio)
        {
            Add(c, n == 1 ? "1 user's audio" : $"{n} users' audio");
        }

        foreach (var (c, n) in subtitles)
        {
            Add(c, n == 1 ? "1 user's subtitles" : $"{n} users' subtitles");
        }

        return found;
    }
}

/// <summary>
/// The wording of every language in use (see <see cref="ServerLanguages"/>) and in the Languages
/// setting, written once by Claude and kept in ui-text.json in the plugin's data folder.
/// English is built in. A language without wording gets English.
/// </summary>
public class UiTextStore
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly string _path;
    private readonly ILogger<UiTextStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Rough size of one wording request, for the cost estimate on the settings page.</summary>
    public const long EstimatedInputTokens = 1200;

    public const long EstimatedOutputTokens = 900;

    public UiTextStore(IApplicationPaths paths, UsageLog usage, IHttpClientFactory http, ILogger<UiTextStore> logger)
        : this(Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "ui-text.json"), logger)
    {
        _usage = usage;
        _http = http;
    }

    private readonly IHttpClientFactory? _http;

    /// <summary>Which service writes missing wording: "claude" (Anthropic key), else "deepl" (DeepL key), else "none".</summary>
    public static string Engine(PluginConfiguration cfg) =>
        !string.IsNullOrWhiteSpace(cfg.ApiKey) || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")) ? "claude"
        : !string.IsNullOrWhiteSpace(cfg.DeepLApiKey) ? "deepl"
        : "none";

    /// <summary>Where the wording calls' usage is recorded (not set in tests).</summary>
    private readonly UsageLog? _usage;

    internal UiTextStore(string path, ILogger<UiTextStore> logger)
    {
        _path = path;
        _logger = logger;
        UiTexts.Set(Read());
    }

    private Dictionary<string, UiText> Read()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<Dictionary<string, UiText>>(File.ReadAllText(_path)) ?? new()
                : new();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            _logger.LogWarning(e, "Unreadable {Path}; using English wording until it is written again", _path);
            return new();
        }
    }

    /// <summary>Remove a language's wording so it is written again on the next run.</summary>
    public void Forget(string code)
    {
        var all = Read();
        if (all.Remove(UiTexts.Main(code)))
        {
            Write(all);
        }
    }

    private void Write(Dictionary<string, UiText> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(all, Indented));
        File.Move(_path + ".tmp", _path, true);
        UiTexts.Set(all);
    }

    /// <summary>Write the wording for the languages that lack it. Returns the languages added.</summary>
    public async Task<List<string>> EnsureAsync(IEnumerable<string> languages, PluginConfiguration cfg, CancellationToken ct)
    {
        var wanted = languages.Select(UiTexts.Main).Where(l => l.Length == 2 && l != "en").Distinct().ToList();
        if (wanted.All(l => UiTexts.All.TryGetValue(l, out var t) && t.Problem() is null))
        {
            return new();
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = Read();
            var added = new List<string>();
            // Missing, or stored by an older version that lacked some fields.
            foreach (var lang in wanted.Where(l => !all.TryGetValue(l, out var stored) || stored.Problem() is not null))
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var text = await WriteWordingAsync(lang, cfg, ct).ConfigureAwait(false);
                    if (text?.Problem() is { } problem)
                    {
                        _logger.LogWarning("Media Insights: wording for {Lang} unusable ({Problem}); {Next}", lang, problem, attempt == 0 ? "trying again" : "using English");
                        continue;
                    }

                    if (text is not null)
                    {
                        all[lang] = text;
                        added.Add(lang);
                    }

                    break;
                }
            }

            if (added.Count > 0)
            {
                Write(all);
                _logger.LogInformation("Media Insights: wrote the fixed wording for {Languages}", string.Join(", ", added));
            }

            return added;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string LanguageName(string code)
    {
        try
        {
            var name = CultureInfo.GetCultureInfo(code).EnglishName;
            return string.IsNullOrEmpty(name) || name.StartsWith("Unknown", StringComparison.Ordinal) ? code : $"{name} ({code})";
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }

    /// <summary>The request that writes one language's wording from the English one.</summary>
    public static ClaudeRequest WordingRequest(string lang, PluginConfiguration cfg)
    {
        var names = typeof(UiText).GetProperties()
            .Where(p => p.PropertyType == typeof(string) && p.Name != nameof(UiText.Model))
            .Select(p => p.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false).OfType<JsonPropertyNameAttribute>().First().Name)
            .ToArray();
        var schema = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = names.ToDictionary(n => n, _ => (object)new { type = "string" }),
            ["required"] = names,
            ["additionalProperties"] = false,
        };
        var english = JsonSerializer.Serialize(UiText.English, Indented);
        var prompt =
            $"These are the fixed interface texts of a media server plugin, in English. Write them in {LanguageName(lang)}, "
            + "as short, natural interface wording that a native speaker would expect on a TV app's detail page "
            + "(headings for mood, heads-up, awards and trivia; quickTake, the default heading of a short critics' summary; consensus, a heading meaning a critics' consensus; "
            + "more, a link that expands a text; aiSummary, a small note that a text was written by AI; source, as in "
            + "\"Source: Wikipedia\"; parts of a line about whether a TV series comes back; and row headings on an actor's or director's page: "
            + "oftenActsWith (actors they often act with), directedBy (directors of their films), directsOften (actors they often direct), "
            + "keepsComingBack (collections they keep appearing in), filmCount (\"{0} films\", always 2 or more) and filmsOfCollection "
            + "(\"{0} of {1} films\": their films in a collection of {1} films)). "
            + "Keep every placeholder exactly as it is: {0} is a season number, a date or a year; in seasonsConfirmed and "
            + "seasonsConfirmedFinal, {0} and {1} are the first and last season of an order of several seasons; in seasonDetail, "
            + "{0} is a season number and {1} a detail such as \"estimated late 2027\" (\"Season 17 estimated late 2027\"). "
            + "monthNames: the 12 month names in order, separated by single spaces, in the form used in dates "
            + "(lower case where the language writes them that way). dayFormat and monthFormat: how a full date and a "
            + "month with year are written in that language, using {d} (day), {m} (month number), {month} (month name), "
            + "{mon} (first three letters of the month name) and {y} (year); choose the form that reads correctly after "
            + "premieresDay, premieresMonth and estimated. premieresDay/premieresMonth/premieresYear may differ only in "
            + "prepositions the grammar needs. Reply with the JSON object only.\n\n" + english;
        return new ClaudeRequest
        {
            Model = cfg.Model,
            MaxTokens = 4000,
            Part = "translate",
            Messages = [new UserMessageParam { Content = prompt }],
            Output = new OutputConfig { Format = new JsonOutputFormat { Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(schema))! } },
        };
    }

    private async Task<UiText?> WriteWordingAsync(string lang, PluginConfiguration cfg, CancellationToken ct)
    {
        if (Engine(cfg) == "deepl")
        {
            return await DeepLWordingAsync(lang, cfg, ct).ConfigureAwait(false);
        }

        var request = WordingRequest(lang, cfg);
        _usage?.CheckCap(cfg);
        var resp = await ClaudeWriter.Client(cfg).Messages.Create(request.ToCreateParams(), cancellationToken: ct).ConfigureAwait(false);
        _usage?.Record(resp, request.Part);
        if (resp.StopReason != StopReason.EndTurn
            || resp.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text is not { } json)
        {
            return null;
        }

        var text = JsonSerializer.Deserialize<UiText>(json);
        if (text is not null)
        {
            text.Model = resp.Model.Raw();
        }

        return text;
    }
    // ---- DeepL (free tier), for servers without an Anthropic key ----

    private static readonly string[] FromCulture = { nameof(UiText.MonthNames), nameof(UiText.DayFormat), nameof(UiText.MonthFormat) };

    /// <summary>DeepL's target code for a language, or null when DeepL has none we can use.</summary>
    internal static string? DeepLTarget(string lang) => lang switch
    {
        "en" => null,
        "pt" => "PT-PT",
        "zh" => "ZH-HANS",
        "no" or "nn" => "NB",
        _ => lang.ToUpperInvariant(),
    };

    /// <summary>"Season {0} confirmed" → "Season &lt;x&gt;0&lt;/x&gt; confirmed": DeepL leaves the tag alone.</summary>
    internal static string ProtectPlaceholders(string s) =>
        s.Replace("{0}", "<x>0</x>", StringComparison.Ordinal).Replace("{1}", "<x>1</x>", StringComparison.Ordinal);

    internal static string RestorePlaceholders(string s) =>
        System.Text.RegularExpressions.Regex.Replace(s, @"<x>\s*([01])\s*</x>", "{$1}");

    /// <summary>
    /// The phrases translated by DeepL; month names and date formats from the server's culture data
    /// (no wording without it, since DeepL can't be trusted with formats).
    /// </summary>
    private async Task<UiText?> DeepLWordingAsync(string lang, PluginConfiguration cfg, CancellationToken ct)
    {
        if (_http is null || DeepLTarget(lang) is not { } target || RenewalText.CultureDates(lang) is not { } dates)
        {
            _logger.LogInformation("Media Insights: no DeepL wording for {Lang} (unsupported language or no culture data on the server)", lang);
            return null;
        }

        var props = typeof(UiText).GetProperties()
            .Where(p => p.PropertyType == typeof(string) && p.Name != nameof(UiText.Model) && !FromCulture.Contains(p.Name))
            .ToList();
        var key = cfg.DeepLApiKey.Trim();
        var host = key.EndsWith(":fx", StringComparison.Ordinal) ? "https://api-free.deepl.com" : "https://api.deepl.com";
        var body = new
        {
            text = props.Select(p => ProtectPlaceholders((string)p.GetValue(UiText.English)!)).ToArray(),
            source_lang = "EN",
            target_lang = target,
            tag_handling = "xml",
            ignore_tags = new[] { "x" },
            context = "Short interface texts of a TV and film app: section headings, link labels, and parts of a line saying whether a TV series has been renewed, cancelled or when it premieres. {0} is a season number, a date or a year.",
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, host + "/v2/translate")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + key);
        using var client = _http.CreateClient();
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("Media Insights: DeepL answered {Status} for {Lang}: {Body}", (int)resp.StatusCode, lang, json.Length > 300 ? json[..300] : json);
            return null;
        }

        var translations = JsonDocument.Parse(json).RootElement.GetProperty("translations").EnumerateArray()
            .Select(t => RestorePlaceholders(t.GetProperty("text").GetString() ?? string.Empty)).ToList();
        if (translations.Count != props.Count)
        {
            return null;
        }

        var text = new UiText
        {
            MonthNames = string.Join(' ', dates.MonthNames),
            DayFormat = dates.DayFormat,
            MonthFormat = dates.MonthFormat,
            Model = "deepl",
        };
        for (var i = 0; i < props.Count; i++)
        {
            props[i].SetValue(text, translations[i]);
        }

        return text;
    }
}


/// <summary>
/// Writes missing wording shortly after the server starts, and again a few seconds after the
/// plugin settings are saved (an API key or a language just added), a user's language
/// preferences change or the server's languages change, so labels don't wait for a task run.
/// </summary>
public class UiTextStartup : IHostedService
{
    private readonly ServerLanguages _languages;
    private readonly UiTextStore _store;
    private readonly IUserManager _userManager;
    private readonly IServerConfigurationManager _serverConfig;
    private readonly ILogger<UiTextStartup> _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private CancellationTokenSource? _pending;

    public UiTextStartup(ServerLanguages languages, UiTextStore store, IUserManager userManager, IServerConfigurationManager serverConfig, ILogger<UiTextStartup> logger)
    {
        _languages = languages;
        _store = store;
        _userManager = userManager;
        _serverConfig = serverConfig;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged += OnSettingsSaved;
        }

        _userManager.OnUserUpdated += OnChanged;
        _serverConfig.ConfigurationUpdated += OnChanged;
        Schedule(TimeSpan.FromMinutes(1));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnSettingsSaved;
        }

        _userManager.OnUserUpdated -= OnChanged;
        _serverConfig.ConfigurationUpdated -= OnChanged;
        _stop.Cancel();
        return Task.CompletedTask;
    }

    private void OnChanged(object? sender, EventArgs e) => Schedule(TimeSpan.FromSeconds(5));

    private void OnSettingsSaved(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration e) => Schedule(TimeSpan.FromSeconds(5));

    // One check after the last of several quick changes (saving settings can fire more than once).
    private void Schedule(TimeSpan delay)
    {
        CancellationTokenSource next;
        lock (_lock)
        {
            _pending?.Cancel();
            _pending = next = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        }

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await Task.Delay(delay, next.Token).ConfigureAwait(false);
                    await EnsureAllAsync(_languages, _store, _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception e)
                {
                    _logger.LogWarning(e, "Media Insights: could not write the fixed wording for the server's languages");
                }
            },
            CancellationToken.None);
    }

    /// <summary>Wording for every language in use and in the Languages setting; skipped without an API key.</summary>
    public static async Task EnsureAllAsync(ServerLanguages languages, UiTextStore store, CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        if (!cfg.TranslateUiOn() || UiTextStore.Engine(cfg) == "none")
        {
            return;
        }

        var wanted = languages.Detect().Keys.Concat(Insights.ParseLanguages(cfg.TranslationLanguages()));
        await store.EnsureAsync(wanted, cfg, ct).ConfigureAwait(false);
    }
}
