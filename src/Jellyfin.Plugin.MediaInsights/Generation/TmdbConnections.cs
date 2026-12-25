using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>A film in a "tmdb" answer that the library doesn't have.</summary>
public class OutsideFilm
{
    /// <summary>The ID the answer's items use for it (made from the TMDb ID).</summary>
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("tmdb")]
    public int Tmdb { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    /// <summary>Release date, yyyy-MM-dd.</summary>
    [JsonPropertyName("released")]
    public string? Released { get; set; }

    /// <summary>TMDb poster path.</summary>
    [JsonPropertyName("poster")]
    public string? Poster { get; set; }
}

/// <summary>A TMDb picture for a person or collection the library has no item for.</summary>
public class OutsidePicture
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("tmdb")]
    public int Tmdb { get; set; }

    /// <summary>TMDb image path: a portrait for a person, a backdrop for a collection.</summary>
    [JsonPropertyName("path")]
    public string? Path { get; set; }
}

/// <summary>A person on a TMDb film.</summary>
public record TmdbCredit(int Id, string Name, string? Photo);

/// <summary>What connections need of one TMDb film; kept on disk.</summary>
public record TmdbFilm(int Id, string Title, string? Released, string? Poster, int? CollectionId, List<TmdbCredit> Directors, List<TmdbCredit> Cast);

/// <summary>A film series: its name, how many of its films are out, and a backdrop.</summary>
public record TmdbSeries(int Id, string Name, int Released, string? Backdrop);

/// <summary>The films one person is counted in; kept on disk.</summary>
public record TmdbFilmography(List<int> Acted, List<int> Directed);

/// <summary>
/// Library connections from whole filmographies on TMDb, films outside the library included, by the
/// same rules as the library's (<see cref="LibraryConnections"/>). Fetched when a person is first
/// asked for, then kept on disk: each film is fetched once, whoever it was for.
/// </summary>
public class TmdbConnections
{
    /// <summary>A film's first this many of the cast count, leaving out extras and bit parts.</summary>
    public const int CastLimit = 20;

    private const int MaxActed = 80;
    private const int MaxDirected = 40;

    /// <summary>Films with fewer TMDb votes are mostly shorts, specials and other minor titles.</summary>
    private const int MinVotes = 10;

    private static readonly TimeSpan FilmAge = TimeSpan.FromDays(30);
    private static readonly TimeSpan FilmographyAge = TimeSpan.FromDays(7);

    private static readonly Regex SelfCharacter = new(@"\b(himself|herself|themselves|themself|self)\b|archive footage", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly Sources _sources;
    private readonly LibraryConnections _library;
    private readonly ILogger<TmdbConnections> _logger;
    private readonly string _folder;

    public TmdbConnections(Sources sources, LibraryConnections library, IApplicationPaths paths, ILogger<TmdbConnections> logger)
    {
        _sources = sources;
        _library = library;
        _logger = logger;
        _folder = Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "connections", "tmdb");
    }

    /// <summary>A stand-in item ID for a TMDb person, film or collection the library doesn't have.</summary>
    public static Guid StandIn(int tmdbId) => new($"5eed7db0-0000-0000-0000-{tmdbId:x12}");

    /// <summary>The connections, or null when TMDb can't answer (the caller then uses the library's).</summary>
    public async Task<PersonConnections?> ForPersonAsync(string name, Guid personId, string tmdbId, string apiKey, Func<Guid, bool> canSee, CancellationToken ct)
    {
        if (!int.TryParse(tmdbId, NumberStyles.None, CultureInfo.InvariantCulture, out var self))
        {
            return null;
        }

        try
        {
            var filmography = await CachedAsync($"person-{self}", FilmographyAge, () => FilmographyAsync(self, apiKey, ct)).ConfigureAwait(false);
            if (filmography is null)
            {
                return null;
            }

            var wanted = filmography.Acted.Concat(filmography.Directed).Distinct().ToList();
            var fetched = await Task.WhenAll(wanted.Select(id => TryAsync(() => CachedAsync($"film-{id}", FilmAge, () => FilmAsync(id, apiKey, ct))))).ConfigureAwait(false);
            var films = fetched.OfType<TmdbFilm>().ToList();
            // Better the library's connections than half a filmography
            if (films.Count * 2 < wanted.Count)
            {
                return null;
            }

            var (libraryFilms, libraryCollections) = _library.ByTmdbId();
            var series = new List<TmdbSeries>();
            foreach (var group in films.Where(f => f.CollectionId is not null).GroupBy(f => f.CollectionId!.Value).Where(g => g.Count() >= LibraryConnections.MinFilmsInTheme))
            {
                if (await TryAsync(() => CachedAsync($"series-{group.Key}", FilmAge, () => SeriesAsync(group.Key, apiKey, ct))).ConfigureAwait(false) is { } found)
                {
                    series.Add(found);
                }
            }

            return Build(
                name,
                personId,
                self,
                filmography,
                films,
                series,
                id => libraryFilms.TryGetValue(id.ToString(CultureInfo.InvariantCulture), out var item) ? item : null,
                id => libraryCollections.TryGetValue(id.ToString(CultureInfo.InvariantCulture), out var item) ? item : null,
                _library.LibraryPersonId,
                canSee);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogWarning("Media Insights: TMDb connections failed: {Message}", e.Message);
            return null;
        }
    }

    /// <summary>
    /// The answer from fetched films (also used by the self-checks): a small index of this person's
    /// filmography, computed like the library's.
    /// </summary>
    internal static PersonConnections Build(
        string name,
        Guid personId,
        int self,
        TmdbFilmography filmography,
        List<TmdbFilm> films,
        List<TmdbSeries> series,
        Func<int, Guid?> libraryFilm,
        Func<int, Guid?> libraryCollection,
        Func<string, Guid?> libraryPerson,
        Func<Guid, bool> canSee)
    {
        var acted = filmography.Acted.ToHashSet();
        var directed = filmography.Directed.ToHashSet();
        var outside = new Dictionary<Guid, TmdbFilm>();
        var people = new Dictionary<string, TmdbCredit>(StringComparer.OrdinalIgnoreCase);
        var index = new ConnectionsIndex { Format = ConnectionsIndex.CurrentFormat, Built = DateTime.UtcNow };

        // The person goes by the library's name, whatever TMDb calls them
        string Name(TmdbCredit credit)
        {
            if (credit.Id == self)
            {
                return name;
            }

            people.TryAdd(credit.Name, credit);
            return credit.Name;
        }

        foreach (var film in films.OrderBy(f => f.Released, StringComparer.Ordinal))
        {
            var id = libraryFilm(film.Id) is { } item && canSee(item) ? item : StandIn(film.Id);
            if (id == StandIn(film.Id))
            {
                outside[id] = film;
            }

            var actors = film.Cast.Where(c => c.Id != self).Select(Name).ToList();
            if (acted.Contains(film.Id))
            {
                actors.Add(name);
            }

            var directors = film.Directors.Where(c => c.Id != self).Select(Name).ToList();
            if (directed.Contains(film.Id))
            {
                directors.Add(name);
            }

            index.Titles.Add(new ConnectionTitle
            {
                Id = id,
                Name = film.Title,
                Year = DateTime.TryParse(film.Released, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.Year : null,
                Actors = actors.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Directors = directors.Count > 0 ? directors : null,
                TmdbCollection = film.CollectionId?.ToString(CultureInfo.InvariantCulture),
            });
        }

        // Film series stand where the library's collections do
        var collectionIds = new Dictionary<Guid, TmdbSeries>();
        foreach (var s in series)
        {
            var id = libraryCollection(s.Id) is { } item && canSee(item) ? item : StandIn(s.Id);
            collectionIds[id] = s;
            index.Collections.Add(new ConnectionCollection
            {
                Id = id,
                Name = s.Name,
                Tmdb = s.Id.ToString(CultureInfo.InvariantCulture),
                Films = index.Titles.Where(t => t.TmdbCollection == s.Id.ToString(CultureInfo.InvariantCulture)).Select(t => t.Id).ToList(),
            });
        }

        Guid? PersonItem(string who) =>
            who.Equals(name, StringComparison.OrdinalIgnoreCase) ? personId
            : libraryPerson(who) ?? (people.TryGetValue(who, out var c) ? StandIn(c.Id) : null);

        var answer = LibraryConnections.Compute(index, name, null, _ => true, PersonItem);
        answer.Source = "tmdb";
        // Not asked for by apps, and large
        answer.Reunions = new();
        foreach (var theme in answer.Themes.Concat(answer.DirectedThemes))
        {
            theme.CollectionSize = Math.Max(theme.Films, collectionIds[theme.Id].Released);
        }

        var members = answer.DirectedBy.Concat(answer.FrequentCoStars).Concat(answer.FrequentlyDirected)
            .Concat(answer.CoStarGroups.Concat(answer.DirectorGroups).Concat(answer.DirectedGroups).SelectMany(g => g.Members))
            .ToList();
        // Counts of the library mean nothing here
        foreach (var member in members)
        {
            member.LibraryCount = 0;
        }

        var used = answer.DirectedBy.Concat(answer.FrequentCoStars).Concat(answer.FrequentlyDirected).SelectMany(p => p.Items ?? new())
            .Concat(answer.CoStarGroups.Concat(answer.DirectorGroups).Concat(answer.DirectedGroups).SelectMany(g => g.Items))
            .Concat(answer.Themes.Concat(answer.DirectedThemes).SelectMany(t => t.Items))
            .ToHashSet();
        answer.OutsideFilms = outside.Where(o => used.Contains(o.Key))
            .Select(o => new OutsideFilm { Id = o.Key, Tmdb = o.Value.Id, Title = o.Value.Title, Released = o.Value.Released, Poster = o.Value.Poster })
            .ToList();

        var pictures = members.Where(m => m.Id is { } id && people.TryGetValue(m.Name, out var c) && id == StandIn(c.Id))
            .Select(m => people[m.Name])
            .Select(c => new OutsidePicture { Id = StandIn(c.Id), Tmdb = c.Id, Path = c.Photo });
        var backdrops = answer.Themes.Concat(answer.DirectedThemes)
            .Select(t => (t.Id, Series: collectionIds[t.Id]))
            .Select(t => new OutsidePicture { Id = t.Id, Tmdb = t.Series.Id, Path = t.Series.Backdrop });
        answer.OutsidePictures = pictures.Concat(backdrops).DistinctBy(p => p.Id).ToList();
        return answer;
    }

    private async Task<T?> TryAsync<T>(Func<Task<T?>> fetch)
        where T : class
    {
        try
        {
            return await fetch().ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException or TaskCanceledException)
        {
            _logger.LogDebug("Media Insights: a TMDb lookup failed: {Message}", e.Message);
            return null;
        }
    }

    private async Task<T?> CachedAsync<T>(string key, TimeSpan age, Func<Task<T?>> fetch)
        where T : class
    {
        var path = Path.Combine(_folder, key + ".json");
        T? stored = null;
        try
        {
            if (File.Exists(path))
            {
                stored = JsonSerializer.Deserialize<T>(await File.ReadAllTextAsync(path).ConfigureAwait(false));
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < age)
                {
                    return stored;
                }
            }
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            _logger.LogDebug(e, "Unreadable TMDb cache file {Path}", path);
        }

        T? value;
        try
        {
            value = await fetch().ConfigureAwait(false);
        }
        catch (Exception e) when (stored is not null && e is HttpRequestException or JsonException or TaskCanceledException)
        {
            return stored;
        }

        if (value is not null)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                // Two requests may write the same film at once
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(value)).ConfigureAwait(false);
                File.Move(temp, path, true);
            }
            catch (IOException e)
            {
                _logger.LogDebug(e, "Could not keep {Path}", path);
            }
        }

        return value ?? stored;
    }

    private static bool Released(JsonNode? date) =>
        DateTime.TryParse(date?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d <= DateTime.UtcNow;

    private static int Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;

    private static IEnumerable<JsonNode> Items(JsonNode? node) => (node as JsonArray)?.OfType<JsonNode>() ?? Enumerable.Empty<JsonNode>();

    private static string? Text(JsonNode? node) => node?.ToString() is { Length: > 0 } s ? s : null;

    private async Task<TmdbFilmography?> FilmographyAsync(int person, string apiKey, CancellationToken ct)
    {
        var data = await _sources.TmdbNowAsync($"person/{person}/movie_credits", apiKey, ct).ConfigureAwait(false);
        return data?["cast"] is null ? null : ParseFilmography(data);
    }

    /// <summary>The films that count: released, with some votes, not adult; acted parts, not appearances as oneself.</summary>
    internal static TmdbFilmography ParseFilmography(JsonNode data)
    {
        static bool Counts(JsonNode c) => Number(c["vote_count"]) >= MinVotes && c["adult"]?.ToString() != "true" && Released(c["release_date"]);
        static List<int> Top(IEnumerable<JsonNode> credits, int max) =>
            credits.OrderByDescending(c => Number(c["vote_count"])).Select(c => Number(c["id"])).Where(id => id > 0).Distinct().Take(max).ToList();
        return new TmdbFilmography(
            Top(Items(data["cast"]).Where(c => Counts(c) && !SelfCharacter.IsMatch(c["character"]?.ToString() ?? string.Empty)), MaxActed),
            Top(Items(data["crew"]).Where(c => Counts(c) && c["job"]?.ToString() == "Director"), MaxDirected));
    }

    private async Task<TmdbFilm?> FilmAsync(int id, string apiKey, CancellationToken ct)
    {
        var data = await _sources.TmdbNowAsync($"movie/{id}?append_to_response=credits", apiKey, ct).ConfigureAwait(false);
        return data?["id"] is null ? null : ParseFilm(data);
    }

    internal static TmdbFilm ParseFilm(JsonNode data)
    {
        static TmdbCredit Credit(JsonNode c) => new(Number(c["id"]), c["name"]?.ToString().Trim() ?? string.Empty, Text(c["profile_path"]));
        static bool Known(TmdbCredit c) => c.Id > 0 && c.Name.Length > 0;
        return new TmdbFilm(
            Number(data["id"]),
            data["title"]?.ToString() ?? string.Empty,
            Text(data["release_date"]),
            Text(data["poster_path"]),
            data["belongs_to_collection"] is JsonObject series ? Number(series["id"]) : null,
            Items(data["credits"]?["crew"]).Where(c => c["job"]?.ToString() == "Director").Select(Credit).Where(Known).ToList(),
            Items(data["credits"]?["cast"]).Where(c => !SelfCharacter.IsMatch(c["character"]?.ToString() ?? string.Empty))
                .Select(Credit).Where(Known).Take(CastLimit).ToList());
    }

    private async Task<TmdbSeries?> SeriesAsync(int id, string apiKey, CancellationToken ct)
    {
        var data = await _sources.TmdbNowAsync($"collection/{id}", apiKey, ct).ConfigureAwait(false);
        return data?["id"] is null
            ? null
            : new TmdbSeries(id, data["name"]?.ToString() ?? string.Empty, Items(data["parts"]).Count(p => Released(p["release_date"])), Text(data["backdrop_path"]));
    }
}
