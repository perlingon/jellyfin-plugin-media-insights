using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>One film or show in the connections index: who acts in it and who directed it.</summary>
public class ConnectionTitle
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("year")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Year { get; set; }

    /// <summary>True for a show; shows only count towards a person's appearances.</summary>
    [JsonPropertyName("show")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Show { get; set; }

    /// <summary>Credited actors, in cast order.</summary>
    [JsonPropertyName("actors")]
    public List<string> Actors { get; set; } = new();

    [JsonPropertyName("directors")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Directors { get; set; }

    /// <summary>The film's TMDb collection (film series) ID, when the metadata has one.</summary>
    [JsonPropertyName("tmdbCollection")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TmdbCollection { get; set; }

    /// <summary>A film's TMDb ID, to match it against filmographies from TMDb.</summary>
    [JsonPropertyName("tmdb")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tmdb { get; set; }
}

/// <summary>One collection (box set) in the connections index.</summary>
public class ConnectionCollection
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Films directly in the collection.</summary>
    [JsonPropertyName("films")]
    public List<Guid> Films { get; set; } = new();

    /// <summary>Collections directly in the collection; a collection without any is a leaf.</summary>
    [JsonPropertyName("children")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Guid>? Children { get; set; }

    /// <summary>Collections this one is in, nearest first, all the way up.</summary>
    [JsonPropertyName("ancestors")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Guid>? Ancestors { get; set; }

    /// <summary>The collection's TMDb ID, for collections made from a TMDb film series.</summary>
    [JsonPropertyName("tmdb")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tmdb { get; set; }

    [JsonIgnore]
    public bool IsLeaf => Children is not { Count: > 0 };
}

/// <summary>Everything the connections are computed from, built in one pass over the library.</summary>
public class ConnectionsIndex
{
    /// <summary>The index layout; an older one is rebuilt before use.</summary>
    public const int CurrentFormat = 4;

    [JsonPropertyName("format")]
    public int Format { get; set; }

    [JsonPropertyName("built")]
    public DateTime Built { get; set; }

    [JsonPropertyName("titles")]
    public List<ConnectionTitle> Titles { get; set; } = new();

    [JsonPropertyName("collections")]
    public List<ConnectionCollection> Collections { get; set; } = new();

    /// <summary>People credited in two or more titles, in any role, for the person search.</summary>
    [JsonPropertyName("people")]
    public List<IndexedPerson> People { get; set; } = new();

    /// <summary>
    /// Names of TMDb film series that the library has no collection for (TMDb collection ID → name),
    /// looked up on TMDb when a key is set; used for group titles.
    /// </summary>
    [JsonPropertyName("tmdbCollectionNames")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? TmdbCollectionNames { get; set; }
}

/// <summary>A person credited (in any role) in two or more of the library's titles.</summary>
public class IndexedPerson
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("movies")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Movies { get; set; }

    [JsonPropertyName("series")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Series { get; set; }

    [JsonIgnore]
    public int Titles => Movies + Series;
}

/// <summary>A person found by the person search.</summary>
public class FoundPerson
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("movies")]
    public int Movies { get; set; }

    [JsonPropertyName("series")]
    public int Series { get; set; }
}

/// <summary>A person in an answer.</summary>
public class ConnectionPerson
{
    /// <summary>The person's Jellyfin item ID, for /Items/{id} and images; null when Jellyfin has no item for the name.</summary>
    [JsonPropertyName("id")]
    public Guid? Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Acting appearances in the library, films and shows together (for a director: films directed).</summary>
    [JsonPropertyName("libraryCount")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LibraryCount { get; set; }

    /// <summary>Films with the asked person (acting together, or directing the person).</summary>
    [JsonPropertyName("filmsTogether")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FilmsTogether { get; set; }

    /// <summary>Those films' item IDs, newest first.</summary>
    [JsonPropertyName("items")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Guid>? Items { get; set; }
}

/// <summary>A film of the asked person with the recurring co-stars in it.</summary>
public class ConnectionFilm
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("year")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Year { get; set; }

    /// <summary>Co-stars in this film who act in at least one other title in the library, most appearances first.</summary>
    [JsonPropertyName("recurringCoStars")]
    public List<ConnectionPerson> RecurringCoStars { get; set; } = new();
}

/// <summary>Co-stars who share exactly the same films with the asked person.</summary>
public class CoStarGroup
{
    /// <summary>The co-stars, most library appearances first.</summary>
    [JsonPropertyName("members")]
    public List<ConnectionPerson> Members { get; set; } = new();

    [JsonPropertyName("filmsTogether")]
    public int FilmsTogether { get; set; }

    /// <summary>The shared films, oldest first.</summary>
    [JsonPropertyName("items")]
    public List<Guid> Items { get; set; } = new();

    /// <summary>What the shared films have in common, for a group title; null for a single co-star.</summary>
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CoStarGroupTitle? Title { get; set; }
}

/// <summary>
/// The basis for a group's title, chosen by fixed rules (no AI), in this order: "series" when all the
/// films are in one film series (name = the series without a trailing "Collection"; id = the library
/// collection when there is one); else "members" for groups of two or three (surnames = the members'
/// surnames, in member order); else "director" when one director made them all (name = the director,
/// id = the person); else "films" (titles = the first one or two films, oldest first). Two groups of
/// one person never share a title: the lower one takes its next rule. Apps word it, e.g.
/// "The {name} gang", "{surname} &amp; {surname}", "{name}'s regulars", "From {title}".
/// </summary>
public class CoStarGroupTitle
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "films";

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Id { get; set; }

    [JsonPropertyName("titles")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Titles { get; set; }

    [JsonPropertyName("surnames")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Surnames { get; set; }
}

/// <summary>A collection where the asked person acts in several films.</summary>
public class ConnectionTheme
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>The person's films in the collection.</summary>
    [JsonPropertyName("films")]
    public int Films { get; set; }

    /// <summary>Films in the collection altogether.</summary>
    [JsonPropertyName("collectionSize")]
    public int CollectionSize { get; set; }

    [JsonPropertyName("items")]
    public List<Guid> Items { get; set; } = new();
}

/// <summary>The answer for one person.</summary>
public class PersonConnections
{
    [JsonPropertyName("person")]
    public ConnectionPerson Person { get; set; } = new();

    /// <summary>When the library was last read for connections.</summary>
    [JsonPropertyName("built")]
    public DateTime Built { get; set; }

    /// <summary>Films the person acts in.</summary>
    [JsonPropertyName("films")]
    public int Films { get; set; }

    /// <summary>Shows the person acts in.</summary>
    [JsonPropertyName("shows")]
    public int Shows { get; set; }

    /// <summary>Directors of at least 2 of the person's films, most films together first.</summary>
    [JsonPropertyName("directedBy")]
    public List<ConnectionPerson> DirectedBy { get; set; } = new();

    /// <summary>The person's films, most recurring co-stars first.</summary>
    [JsonPropertyName("reunions")]
    public List<ConnectionFilm> Reunions { get; set; } = new();

    /// <summary>
    /// The same directors, with co-directing teams merged: directors credited together on at least 2
    /// of the person's films are one entry (title kind "directors", name e.g. "Joel &amp; Ethan Coen"
    /// or "Lord &amp; Miller"; items = the films they all directed). A director with other films with
    /// the person besides keeps their own one-member entry; one whose films are all the team's doesn't.
    /// Sorted like <see cref="DirectedBy"/>.
    /// </summary>
    [JsonPropertyName("directorGroups")]
    public List<CoStarGroup> DirectorGroups { get; set; } = new();

    /// <summary>How many films in the library the person directed.</summary>
    [JsonPropertyName("directedFilms")]
    public int DirectedFilms { get; set; }

    /// <summary>
    /// Actors the person directed in at least 2 films (the person acting in their own film not
    /// counted), sorted like <see cref="FrequentCoStars"/>; empty for someone who directs nothing.
    /// </summary>
    [JsonPropertyName("frequentlyDirected")]
    public List<ConnectionPerson> FrequentlyDirected { get; set; } = new();

    /// <summary>The same actors grouped like <see cref="CoStarGroups"/> (same rules, titles and sort).</summary>
    [JsonPropertyName("directedGroups")]
    public List<CoStarGroup> DirectedGroups { get; set; } = new();

    /// <summary>"tmdb" when built from whole filmographies on TMDb; absent for the library's connections.</summary>
    [JsonPropertyName("source")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Source { get; set; }

    /// <summary>With source "tmdb": the films in the answer that the library doesn't have.</summary>
    [JsonPropertyName("outsideFilms")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<OutsideFilm>? OutsideFilms { get; set; }

    /// <summary>With source "tmdb": TMDb pictures of people and collections the library has no item for, by ID.</summary>
    [JsonPropertyName("outsidePictures")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<OutsidePicture>? OutsidePictures { get; set; }

    /// <summary>Row headings for the web UI in the asked language; only when ?language is given.</summary>
    [JsonPropertyName("uiText")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? UiText { get; set; }

    /// <summary>Like <see cref="Themes"/>, for the films the person directed (same rules).</summary>
    [JsonPropertyName("directedThemes")]
    public List<ConnectionTheme> DirectedThemes { get; set; } = new();

    /// <summary>Co-stars in at least 2 of the person's films, most films together first, then most appearances.</summary>
    [JsonPropertyName("frequentCoStars")]
    public List<ConnectionPerson> FrequentCoStars { get; set; } = new();

    /// <summary>
    /// The same co-stars, grouped: co-stars who share exactly the same films with the person are one
    /// entry (an ensemble from a film series, or a director's regulars), with a title made by rules.
    /// A co-star with a set of films of their own is an entry with one member.
    /// </summary>
    [JsonPropertyName("coStarGroups")]
    public List<CoStarGroup> CoStarGroups { get; set; } = new();

    /// <summary>Collections the person keeps coming back to (at most <see cref="LibraryConnections.MaxThemes"/>).</summary>
    [JsonPropertyName("themes")]
    public List<ConnectionTheme> Themes { get; set; } = new();
}

/// <summary>A collection that has collections in it, for choosing which ones hold themes.</summary>
public class ParentCollection
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Leaf collections somewhere inside it.</summary>
    [JsonPropertyName("leaves")]
    public int Leaves { get; set; }

    /// <summary>Its own parents' names, outermost first, for telling apart nested parents.</summary>
    [JsonPropertyName("path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Path { get; set; }
}

/// <summary>
/// Library connections: who works with whom, and the collections a person keeps coming back to,
/// computed from the library alone (no Claude, no web). One pass over the library builds an index
/// (connections/index.json); each person's answer is computed from it in memory on request.
/// </summary>
public class LibraryConnections
{
    /// <summary>A collection counts as a theme for a person from this many of their films in it.</summary>
    public const int MinFilmsInTheme = 2;

    /// <summary>Most themes in an answer.</summary>
    public const int MaxThemes = 4;

    /// <summary>Directors and co-stars are listed from this many films together.</summary>
    public const int MinFilmsTogether = 2;

    /// <summary>Groups this small are titled by their members' surnames (unless a film series fits).</summary>
    public const int MaxMembersForSurnames = 3;

    private const int MaxSeriesLookups = 300;

    /// <summary>The library's part of the progress bar, in percent, when TMDb follows.</summary>
    public const int LibraryShare = 10;

    /// <summary>Most recurring co-stars in an answer.</summary>
    public const int MaxCoStars = 50;

    /// <summary>Special value in the theme parents setting: collections not inside any collection.</summary>
    public const string TopLevel = "top";

    private const int PeopleBatch = 400;

    /// <summary>People are kept for the person search from this many titles (in any role).</summary>
    public const int MinTitlesForSearch = 2;

    /// <summary>Most people in a person search answer.</summary>
    public const int MaxSearchResults = 50;

    private static readonly JsonSerializerOptions JsonOptions = new();
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<LibraryConnections> _logger;
    private readonly string _path;
    private readonly SemaphoreSlim _buildLock = new(1, 1);
    private readonly object _personIdLock = new();
    private Dictionary<string, Guid?> _personIds = new(StringComparer.OrdinalIgnoreCase);
    private Prepared? _prepared;

    private readonly IServiceProvider _services;

    private readonly TaskProgress _tracker;
    private readonly Sources _sources;
    private readonly UsageLog _usage;

    public LibraryConnections(ILibraryManager libraryManager, IApplicationPaths paths, IServiceProvider services, TaskProgress tracker, UsageLog usage, Sources sources, ILogger<LibraryConnections> logger)
    {
        _sources = sources;
        _tracker = tracker;
        _usage = usage;
        _services = services;
        _libraryManager = libraryManager;
        _logger = logger;
        _path = Path.Combine(paths.PluginConfigurationsPath, "MediaInsights", "connections", "index.json");
    }

    /// <summary>When the index was last built, or null when it never was.</summary>
    public DateTime? LastBuilt => Current()?.Index.Built;

    /// <summary>
    /// Reads the library and replaces the index. The run shows in the Overview status box and in
    /// Jellyfin's scheduled tasks (progress goes out over the dashboard's web socket like any task's).
    /// </summary>
    /// <param name="progress">Jellyfin's progress bar, when run as a task.</param>
    /// <param name="ct">Cancels the run.</param>
    /// <param name="then">More work shown as part of the run, after the new index is in use.</param>
    public async Task BuildAsync(IProgress<double>? progress, CancellationToken ct, Func<RunProgress, CancellationToken, Task>? then = null)
    {
        await _buildLock.WaitAsync(ct).ConfigureAwait(false);
        var run = _tracker.Begin("connections", progress ?? new Progress<double>());
        var status = "done";
        try
        {
            var started = DateTime.UtcNow;
            // Reading the library is quick beside what may follow it
            var index = ReadLibrary(run, then is null ? 100 : LibraryShare, ct);
            index.TmdbCollectionNames = await SeriesNamesAsync(index, ct).ConfigureAwait(false);
            Save(index);
            _prepared = new Prepared(index);
            lock (_personIdLock)
            {
                _personIds = new Dictionary<string, Guid?>(StringComparer.OrdinalIgnoreCase);
            }

            run.Count(c =>
            {
                c.Checked = index.Titles.Count;
                c.Series = index.Collections.Count;
            });
            _logger.LogInformation(
                "Media Insights: library connections built from {Titles} titles and {Collections} collections in {Seconds:0.0} s",
                index.Titles.Count,
                index.Collections.Count,
                (DateTime.UtcNow - started).TotalSeconds);
            if (then is not null)
            {
                await then(run, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            status = "cancelled";
            throw;
        }
        catch
        {
            status = "failed";
            throw;
        }
        finally
        {
            run.Finish(status, null, _usage);
            _buildLock.Release();
        }
    }

    /// <summary>
    /// TMDb names for film series that have two or more films in the library but no library
    /// collection with their TMDb ID. Names are kept in a cache file, so each series is looked up once;
    /// without a TMDb key only cached names are used.
    /// </summary>
    private async Task<Dictionary<string, string>?> SeriesNamesAsync(ConnectionsIndex index, CancellationToken ct)
    {
        var inLibrary = index.Collections.Select(c => c.Tmdb).Where(t => t is not null).ToHashSet();
        var wanted = index.Titles.Where(t => t.TmdbCollection is not null && !inLibrary.Contains(t.TmdbCollection))
            .GroupBy(t => t.TmdbCollection!).Where(g => g.Count() >= 2).Select(g => g.Key).ToList();
        var cachePath = Path.Combine(Path.GetDirectoryName(_path)!, "tmdb-collections.json");
        var cache = new Dictionary<string, string>();
        try
        {
            if (File.Exists(cachePath))
            {
                cache = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(cachePath)) ?? cache;
            }
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            _logger.LogWarning(e, "Unreadable TMDb collection names file {Path}", cachePath);
        }

        var key = Plugin.Instance?.Configuration.TmdbApiKey;
        var missing = wanted.Where(id => !cache.ContainsKey(id)).Take(MaxSeriesLookups).ToList();
        if (missing.Count > 0 && !string.IsNullOrWhiteSpace(key))
        {
            var found = 0;
            foreach (var id in missing)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (await _sources.TmdbCollectionNameAsync(id, key, ct).ConfigureAwait(false) is { Length: > 0 } name)
                    {
                        cache[id] = name;
                        found++;
                    }
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    _logger.LogWarning("Media Insights: TMDb collection {Id} lookup failed: {Message}", id, e.Message);
                    if (e.Message.Contains("invalid API key", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                }
            }

            File.WriteAllText(cachePath, JsonSerializer.Serialize(cache));
            _logger.LogInformation("Media Insights: looked up {Found} of {Count} film series names on TMDb", found, missing.Count);
        }

        var names = wanted.Where(cache.ContainsKey).ToDictionary(id => id, id => cache[id]);
        return names.Count > 0 ? names : null;
    }

    /// <summary>
    /// People credited in two or more titles whose names contain the query, best match first,
    /// then by number of titles. People without a person item in the library are left out.
    /// </summary>
    public List<FoundPerson> SearchPeople(string query, int limit)
    {
        if (Current() is not { } p)
        {
            return new List<FoundPerson>();
        }

        return MatchPeople(p.Index, query)
            .Select(person => (person, id: PersonId(person.Name)))
            .Where(x => x.id is not null)
            .Take(Math.Clamp(limit, 1, MaxSearchResults))
            .Select(x => new FoundPerson { Id = x.id!.Value, Name = x.person.Name, Movies = x.person.Movies, Series = x.person.Series })
            .ToList();
    }

    /// <summary>People credited in two or more titles with a name word starting with <paramref name="prefix"/>.</summary>
    public List<Suggestion> SuggestPeople(string prefix) =>
        Current() is { } p ? SuggestPeople(p.Index, prefix) : new List<Suggestion>();

    internal static List<Suggestion> SuggestPeople(ConnectionsIndex index, string prefix) =>
        prefix.Trim().Length == 0
            ? new List<Suggestion>()
            : index.People
                .Select(person => (person, rank: LabelTranslations.WordStartRank(person.Name, prefix)))
                .Where(x => x.rank >= 0)
                .Select(x => new Suggestion { Text = x.person.Name, Kind = "person", Titles = x.person.Titles, Rank = x.rank })
                .ToList();

    /// <summary>
    /// The index's people whose names contain the query (any case): the whole name first, then
    /// names starting with it, then a word starting with it, then anywhere; more titles first within each.
    /// </summary>
    internal static IEnumerable<IndexedPerson> MatchPeople(ConnectionsIndex index, string query)
    {
        var q = query.Trim();
        if (q.Length == 0)
        {
            return Enumerable.Empty<IndexedPerson>();
        }

        int Rank(string name) =>
            name.Equals(q, StringComparison.OrdinalIgnoreCase) ? 0
            : name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 1
            : name.Contains(" " + q, StringComparison.OrdinalIgnoreCase) ? 2
            : name.Contains(q, StringComparison.OrdinalIgnoreCase) ? 3
            : -1;

        return index.People
            .Select(person => (person, rank: Rank(person.Name)))
            .Where(x => x.rank >= 0)
            .OrderBy(x => x.rank)
            .ThenByDescending(x => x.person.Titles)
            .ThenBy(x => x.person.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.person);
    }

    /// <summary>Whether a build is running now.</summary>
    public bool Running => _buildLock.CurrentCount == 0;

    /// <summary>The index, building it first when there is none yet.</summary>
    public async Task<bool> EnsureBuiltAsync(CancellationToken ct)
    {
        if (Current() is { Index.Format: >= ConnectionsIndex.CurrentFormat })
        {
            return true;
        }

        await BuildAsync(null, ct).ConfigureAwait(false);
        return Current() is not null;
    }

    private Prepared? Current()
    {
        if (_prepared is { } p)
        {
            return p;
        }

        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<ConnectionsIndex>(File.ReadAllText(_path)) is { } index)
            {
                _prepared = new Prepared(index);
            }
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            _logger.LogWarning(e, "Unreadable library connections file {Path}", _path);
        }

        return _prepared;
    }

    private void Save(ConnectionsIndex index)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(index, JsonOptions));
        File.Move(_path + ".tmp", _path, true);
    }

    private ConnectionsIndex ReadLibrary(RunProgress run, double share, CancellationToken ct)
    {
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series },
            Recursive = true,
            IsVirtualItem = false,
        });
        var titles = new List<ConnectionTitle>(items.Count);
        // Titles per person, any role, for the person search
        var credited = new Dictionary<string, IndexedPerson>(StringComparer.OrdinalIgnoreCase);
        run.Phase("titles", 0, share * .85, items.Count);
        for (var start = 0; start < items.Count; start += PeopleBatch)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = items.Skip(start).Take(PeopleBatch).ToList();
            var people = _libraryManager.GetPeopleByItems(chunk.Select(i => i.Id).ToList());
            foreach (var item in chunk)
            {
                var credits = people.TryGetValue(item.Id, out var found) ? found : null;
                foreach (var name in (credits ?? Enumerable.Empty<PersonInfo>())
                             .Where(p => !string.IsNullOrWhiteSpace(p.Name))
                             .Select(p => p.Name.Trim())
                             .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!credited.TryGetValue(name, out var person))
                    {
                        credited[name] = person = new IndexedPerson { Name = name };
                    }

                    if (item is Series)
                    {
                        person.Series++;
                    }
                    else
                    {
                        person.Movies++;
                    }
                }

                titles.Add(new ConnectionTitle
                {
                    Id = item.Id,
                    Name = item.Name ?? string.Empty,
                    Year = item.ProductionYear,
                    Show = item is Series,
                    Actors = Names(credits, PersonKind.Actor) ?? new List<string>(),
                    Directors = item is Series ? null : Names(credits, PersonKind.Director),
                    TmdbCollection = item is Series ? null : Clean(item.GetProviderId(MetadataProvider.TmdbCollection)),
                    Tmdb = item is Series ? null : Clean(item.GetProviderId(MetadataProvider.Tmdb)),
                });
            }

            run.Count(c => c.Checked = titles.Count);
            run.Update(titles.Count);
        }

        var boxSets = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.BoxSet },
            Recursive = true,
        }).OfType<BoxSet>().ToList();
        // Collection contents: the linked-children table when the server offers it (one small query
        // per collection, no items loaded), else the collection item itself, loaded by ID so its links are read.
        var links = _services.GetService(typeof(ILinkedChildrenService)) as ILinkedChildrenService;
        var movieIds = titles.Where(t => !t.Show).Select(t => t.Id).ToHashSet();
        var boxSetIds = boxSets.Select(b => b.Id).ToHashSet();
        var collections = new List<ConnectionCollection>(boxSets.Count);
        run.Phase("collections", share * .85, share, boxSets.Count);
        foreach (var boxSet in boxSets)
        {
            ct.ThrowIfCancellationRequested();
            run.Step(boxSet.Name);
            List<Guid> children;
            try
            {
                children = ChildIds(boxSet, links);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogWarning(e, "Media Insights: could not read the contents of collection {Name}", boxSet.Name);
                children = new List<Guid>();
            }

            collections.Add(new ConnectionCollection
            {
                Id = boxSet.Id,
                Name = boxSet.Name ?? string.Empty,
                Tmdb = Clean(boxSet.GetProviderId(MetadataProvider.Tmdb)),
                Films = children.Where(movieIds.Contains).Distinct().ToList(),
                Children = children.Where(id => boxSetIds.Contains(id) && id != boxSet.Id).Distinct().ToList() is { Count: > 0 } sub ? sub : null,
            });
        }

        AddAncestors(collections);
        var frequent = credited.Values.Where(p => p.Titles >= MinTitlesForSearch).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new ConnectionsIndex { Format = ConnectionsIndex.CurrentFormat, Built = DateTime.UtcNow, Titles = titles, Collections = collections, People = frequent };
    }

    private List<Guid> ChildIds(BoxSet boxSet, ILinkedChildrenService? links)
    {
        if (links is not null)
        {
            try
            {
                return links.GetLinkedChildrenIds(boxSet.Id, null).ToList();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogDebug(e, "Linked children query failed for {Name}; loading the collection instead", boxSet.Name);
            }
        }

        var loaded = _libraryManager.GetItemById(boxSet.Id) as BoxSet ?? boxSet;
        return loaded.GetLinkedChildren().Select(c => c.Id).ToList();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static List<string>? Names(IEnumerable<PersonInfo>? credits, PersonKind kind)
    {
        if (credits is null)
        {
            return null;
        }

        var names = credits.Where(p => p.Type == kind && !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => p.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return names.Count > 0 ? names : null;
    }

    /// <summary>Notes every collection's parents, nearest first (a collection may sit in several).</summary>
    internal static void AddAncestors(List<ConnectionCollection> collections)
    {
        var parents = new Dictionary<Guid, List<Guid>>();
        foreach (var c in collections)
        {
            foreach (var child in c.Children ?? new List<Guid>())
            {
                if (!parents.TryGetValue(child, out var list))
                {
                    parents[child] = list = new List<Guid>();
                }

                list.Add(c.Id);
            }
        }

        foreach (var c in collections)
        {
            var seen = new List<Guid>();
            var queue = new Queue<Guid>(parents.GetValueOrDefault(c.Id) ?? new List<Guid>());
            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                if (p == c.Id || seen.Contains(p))
                {
                    continue; // a loop or a parent reached twice
                }

                seen.Add(p);
                foreach (var up in parents.GetValueOrDefault(p) ?? new List<Guid>())
                {
                    queue.Enqueue(up);
                }
            }

            c.Ancestors = seen.Count > 0 ? seen : null;
        }
    }

    /// <summary>The library's films and collections by TMDb ID, or empty when the index isn't built.</summary>
    internal (Dictionary<string, Guid> Films, Dictionary<string, Guid> Collections) ByTmdbId()
    {
        var index = Current()?.Index;
        return (
            (index?.Titles ?? new()).Where(t => !t.Show && t.Tmdb is not null).GroupBy(t => t.Tmdb!).ToDictionary(g => g.Key, g => g.First().Id),
            (index?.Collections ?? new()).Where(c => c.Tmdb is not null).GroupBy(c => c.Tmdb!).ToDictionary(g => g.Key, g => g.First().Id));
    }

    /// <summary>Who acts in or directs at least <paramref name="min"/> of the library's films, most films first.</summary>
    internal List<string> PeopleWithFilms(int min) => Current() is { } p ? PeopleWithFilms(p.Index, min) : new();

    internal static List<string> PeopleWithFilms(ConnectionsIndex index, int min) =>
        index.Titles.Where(t => !t.Show)
            .SelectMany(t => t.Actors.Concat(t.Directors ?? new List<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= min)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Key)
            .ToList();

    /// <summary>The Jellyfin person item ID for a name, if the library has that person.</summary>
    internal Guid? LibraryPersonId(string name) => PersonId(name);

    /// <summary>Collections that have collections in them, for the settings page.</summary>
    public List<ParentCollection> ParentCollections()
    {
        if (Current() is not { } p)
        {
            return new List<ParentCollection>();
        }

        var byId = p.Index.Collections.ToDictionary(c => c.Id);
        return p.Index.Collections
            .Where(c => !c.IsLeaf)
            .Select(c => new ParentCollection
            {
                Id = c.Id.ToString("N"),
                Name = c.Name,
                Leaves = p.Index.Collections.Count(l => l.IsLeaf && l.Ancestors is { } a && a.Contains(c.Id)),
                Path = c.Ancestors is { Count: > 0 } a
                    ? string.Join(" › ", a.AsEnumerable().Reverse().Select(id => byId.TryGetValue(id, out var x) ? x.Name : "?"))
                    : null,
            })
            .OrderBy(c => c.Path ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The connections of the person with this name, or null when the index isn't built.
    /// <paramref name="canSee"/> filters the titles in the answer (the counts stay library-wide).
    /// </summary>
    public PersonConnections? ForPerson(string name, Guid? personId, string? themeParents, Func<Guid, bool> canSee)
    {
        if (Current() is not { } p)
        {
            return null;
        }

        return Compute(p, name, themeParents, canSee, n => n.Equals(name, StringComparison.OrdinalIgnoreCase) ? personId : PersonId(n), p.Index.Built);
    }

    /// <summary>The answer, from the index alone (also used by the self-checks).</summary>
    internal static PersonConnections Compute(ConnectionsIndex index, string name, string? themeParents, Func<Guid, bool> canSee, Func<string, Guid?> personId) =>
        Compute(new Prepared(index), name, themeParents, canSee, personId, index.Built);

    private static PersonConnections Compute(Prepared p, string name, string? themeParents, Func<Guid, bool> canSee, Func<string, Guid?> personId, DateTime built)
    {
        var acting = p.ActingIn.GetValueOrDefault(name) ?? new List<ConnectionTitle>();
        var films = acting.Where(t => !t.Show && canSee(t.Id)).OrderByDescending(t => t.Year ?? 0).ToList();
        var answer = new PersonConnections
        {
            Person = new ConnectionPerson { Id = personId(name), Name = name, LibraryCount = acting.Count },
            Built = built,
            Films = films.Count,
            Shows = acting.Count(t => t.Show && canSee(t.Id)),
        };

        // Directed by: the directors of the films the person acts in (not the person directing themselves).
        // Sorted like the co-stars (Per): films together, then the director's films in the library,
        // then the most recent shared film.
        answer.DirectedBy = films
            .SelectMany(f => (f.Directors ?? new List<string>()).Select(d => (Director: d, Film: f)))
            .Where(x => !x.Director.Equals(name, StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.Director, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Person = new ConnectionPerson
                {
                    Name = g.First().Director,
                    FilmsTogether = g.Select(x => x.Film.Id).Distinct().Count(),
                    LibraryCount = p.DirectedIn.GetValueOrDefault(g.Key) ?? 0,
                    Items = g.Select(x => x.Film.Id).Distinct().ToList(),
                },
                Latest = g.Max(x => x.Film.Year ?? 0),
            })
            .Where(d => d.Person.FilmsTogether >= MinFilmsTogether)
            .OrderByDescending(d => d.Person.FilmsTogether)
            .ThenByDescending(d => d.Person.LibraryCount)
            .ThenByDescending(d => d.Latest)
            .ThenBy(d => d.Person.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(d => d.Person)
            .ToList();

        // Co-stars: actors in the person's films who act in at least one other title in the library.
        int Count(string actor) => p.ActingIn.GetValueOrDefault(actor)?.Count ?? 0;
        var together = new Dictionary<string, List<Guid>>(StringComparer.OrdinalIgnoreCase);
        foreach (var film in films)
        {
            var recurring = film.Actors
                .Where(a => !a.Equals(name, StringComparison.OrdinalIgnoreCase) && Count(a) > 1)
                .ToList();
            foreach (var actor in recurring)
            {
                if (!together.TryGetValue(actor, out var list))
                {
                    together[actor] = list = new List<Guid>();
                }

                list.Add(film.Id);
            }

            answer.Reunions.Add(new ConnectionFilm
            {
                Id = film.Id,
                Name = film.Name,
                Year = film.Year,
                RecurringCoStars = recurring
                    .Select(a => new ConnectionPerson { Name = a, LibraryCount = Count(a) })
                    .OrderByDescending(c => c.LibraryCount)
                    .ToList(),
            });
        }

        // Most recurring co-stars first; ties newest first (the film list is already newest first, and the sort is stable).
        answer.Reunions = answer.Reunions.OrderByDescending(r => r.RecurringCoStars.Count).ToList();
        // Sort (Per): most films together, then most library appearances, then the most recent shared film.
        var years = films.ToDictionary(f => f.Id, f => f.Year ?? 0);
        answer.FrequentCoStars = together
            .Select(t => new ConnectionPerson { Name = t.Key, FilmsTogether = t.Value.Count, LibraryCount = Count(t.Key), Items = t.Value })
            .Where(c => c.FilmsTogether >= MinFilmsTogether)
            .OrderByDescending(c => c.FilmsTogether)
            .ThenByDescending(c => c.LibraryCount)
            .ThenByDescending(c => c.Items!.Max(id => years.GetValueOrDefault(id)))
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxCoStars)
            .ToList();

        answer.CoStarGroups = Groups(p, films, answer.FrequentCoStars, name);
        answer.DirectorGroups = DirectorTeams(p, films, answer.DirectedBy, name);

        // Directs often (the reverse): actors in the films the person directed, same rules as co-stars.
        var directed = p.Index.Titles
            .Where(t => !t.Show && canSee(t.Id) && (t.Directors ?? new List<string>()).Contains(name, StringComparer.OrdinalIgnoreCase))
            .ToList();
        answer.DirectedFilms = directed.Count;
        var directedYears = directed.ToDictionary(f => f.Id, f => f.Year ?? 0);
        answer.FrequentlyDirected = directed
            .SelectMany(f => f.Actors.Where(a => !a.Equals(name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Select(a => (Actor: a, Film: f.Id)))
            .GroupBy(x => x.Actor, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ConnectionPerson { Name = g.First().Actor, FilmsTogether = g.Count(), LibraryCount = Count(g.Key), Items = g.Select(x => x.Film).ToList() })
            .Where(c => c.FilmsTogether >= MinFilmsTogether)
            .OrderByDescending(c => c.FilmsTogether)
            .ThenByDescending(c => c.LibraryCount)
            .ThenByDescending(c => c.Items!.Max(id => directedYears.GetValueOrDefault(id)))
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxCoStars)
            .ToList();
        answer.DirectedGroups = Groups(p, directed, answer.FrequentlyDirected, name);

        // Themes: leaf collections (no collections in them) under the chosen parents, with at least
        // MinFilmsInTheme of the person's films; most films first, then the smaller collection.
        var parents = ThemeParents(themeParents);
        answer.Themes = ThemesFor(p, films, parents, canSee);
        answer.DirectedThemes = ThemesFor(p, directed, parents, canSee);

        foreach (var person in answer.DirectedBy.Concat(answer.FrequentCoStars).Concat(answer.Reunions.SelectMany(r => r.RecurringCoStars))
            .Concat(answer.CoStarGroups.SelectMany(g => g.Members)).Concat(answer.DirectorGroups.SelectMany(g => g.Members))
            .Concat(answer.FrequentlyDirected).Concat(answer.DirectedGroups.SelectMany(g => g.Members)))
        {
            person.Id = personId(person.Name);
        }

        foreach (var title in answer.CoStarGroups.Concat(answer.DirectedGroups).Select(g => g.Title).Where(t => t is { Kind: "director" }))
        {
            title!.Id = personId(title.Name!);
        }

        return answer;
    }

    private static List<ConnectionTheme> ThemesFor(Prepared p, List<ConnectionTitle> films, HashSet<string>? parents, Func<Guid, bool> canSee)
    {
        var filmIds = films.Select(f => f.Id).ToHashSet();
        return p.Index.Collections
            .Where(c => c.IsLeaf && CountsAsTheme(c, parents))
            .Select(c => new ConnectionTheme
            {
                Id = c.Id,
                Name = c.Name,
                CollectionSize = c.Films.Count,
                Items = c.Films.Where(filmIds.Contains).ToList(),
            })
            .Where(t => t.Items.Count >= MinFilmsInTheme && canSee(t.Id))
            .Select(t =>
            {
                t.Films = t.Items.Count;
                return t;
            })
            .OrderByDescending(t => t.Films)
            .ThenBy(t => t.CollectionSize)
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxThemes)
            .ToList();
    }

    /// <summary>Directors merged into co-directing teams (see <see cref="PersonConnections.DirectorGroups"/>).</summary>
    private static List<CoStarGroup> DirectorTeams(Prepared p, List<ConnectionTitle> films, List<ConnectionPerson> directors, string name)
    {
        var byId = films.ToDictionary(f => f.Id);
        var known = directors.ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase);
        List<string> Credited(ConnectionTitle f) => (f.Directors ?? new List<string>())
            .Where(d => known.ContainsKey(d) && !d.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(d => known[d].Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();

        // Teams: the same two or more directors credited together on at least 2 of the films.
        var teams = films.Select(Credited).Where(t => t.Count > 1)
            .GroupBy(t => string.Join("\n", t), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(team => (Team: team, Films: films.Where(f => team.All(d => Credited(f).Contains(d, StringComparer.OrdinalIgnoreCase))).ToList()))
            .Where(t => t.Films.Count >= MinFilmsTogether)
            .ToList();
        // A smaller team inside a bigger one with the same films is the bigger team.
        teams = teams.Where(t => !teams.Any(o => o.Team.Count > t.Team.Count && t.Team.All(d => o.Team.Contains(d, StringComparer.OrdinalIgnoreCase))
            && o.Films.Count == t.Films.Count)).ToList();

        var entries = teams.Select(t => new CoStarGroup
        {
            Members = t.Team.Select(d => new ConnectionPerson { Name = d, LibraryCount = known[d].LibraryCount })
                .OrderByDescending(m => m.LibraryCount).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            FilmsTogether = t.Films.Count,
            Items = t.Films.OrderBy(f => f.Year ?? int.MaxValue).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(f => f.Id).ToList(),
        }).ToList();
        foreach (var entry in entries)
        {
            entry.Title = new CoStarGroupTitle { Kind = "directors", Name = TeamName(entry.Members.Select(m => m.Name).ToList()) };
        }

        // Everyone keeps their own entry unless all their films with the person are one team's.
        foreach (var director in directors)
        {
            if (entries.Any(e => e.Members.Any(m => m.Name.Equals(director.Name, StringComparison.OrdinalIgnoreCase)) && e.FilmsTogether == director.FilmsTogether))
            {
                continue;
            }

            entries.Add(new CoStarGroup
            {
                Members = new() { new ConnectionPerson { Name = director.Name, LibraryCount = director.LibraryCount } },
                FilmsTogether = director.FilmsTogether,
                Items = director.Items!.Select(id => byId[id]).OrderBy(f => f.Year ?? int.MaxValue).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(f => f.Id).ToList(),
            });
        }

        return entries
            .OrderByDescending(g => g.FilmsTogether)
            .ThenByDescending(g => g.Members.Max(m => m.LibraryCount))
            .ThenByDescending(g => g.Items.Max(id => byId[id].Year ?? 0))
            .ThenByDescending(g => g.Members.Count)
            .ThenBy(g => g.Members[0].Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>"Joel &amp; Ethan Coen" when the team shares a surname, else "Lord &amp; Miller" (more: "A, B &amp; C").</summary>
    internal static string TeamName(IReadOnlyList<string> names)
    {
        var surnames = names.Select(Surname).ToList();
        static string Join(IReadOnlyList<string> parts) =>
            parts.Count < 2 ? string.Concat(parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " & " + parts[^1];
        if (surnames.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
        {
            var firsts = names.Select(n => n.Trim()).Select(n => n.EndsWith(surnames[0], StringComparison.OrdinalIgnoreCase) ? n[..^surnames[0].Length].Trim() : n).ToList();
            if (firsts.All(f => f.Length > 0))
            {
                return Join(firsts) + " " + surnames[0];
            }
        }

        return Join(surnames);
    }

    /// <summary>Frequent co-stars grouped by the exact set of films they share with the person.</summary>
    private static List<CoStarGroup> Groups(Prepared p, List<ConnectionTitle> films, List<ConnectionPerson> coStars, string name)
    {
        var byId = films.ToDictionary(f => f.Id);
        var groups = coStars
            .GroupBy(c => string.Join(",", c.Items!.OrderBy(i => i)))
            .Select(g =>
            {
                var shared = g.First().Items!.Select(id => byId[id]).OrderBy(f => f.Year ?? int.MaxValue).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                var members = g.Select(c => new ConnectionPerson { Name = c.Name, LibraryCount = c.LibraryCount })
                    .OrderByDescending(c => c.LibraryCount)
                    .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
                return new CoStarGroup
                {
                    Members = members,
                    FilmsTogether = shared.Count,
                    Items = shared.Select(f => f.Id).ToList(),
                };
            })
            .ToList();

        // Someone who shares all of a group's films and more also belongs to that group (and keeps
        // their own entry): they join the largest groups of two or more whose films they all share.
        var multi = groups.Where(g => g.Members.Count > 1).Select(g => (Group: g, Set: g.Items.ToHashSet())).ToList();
        foreach (var coStar in coStars)
        {
            var own = coStar.Items!.ToHashSet();
            var within = multi.Where(m => m.Set.IsSubsetOf(own)).ToList();
            foreach (var target in within.Where(m => m.Set.IsProperSubsetOf(own)
                && !within.Any(o => o.Group != m.Group && m.Set.IsProperSubsetOf(o.Set))))
            {
                target.Group.Members.Add(new ConnectionPerson { Name = coStar.Name, LibraryCount = coStar.LibraryCount });
            }
        }

        foreach (var (group, _) in multi)
        {
            group.Members = group.Members.OrderByDescending(c => c.LibraryCount).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        groups = groups
            // Same order as the co-stars: films together, then the member with the most library
            // appearances, then the most recent shared film.
            .OrderByDescending(g => g.FilmsTogether)
            .ThenByDescending(g => g.Members.Max(m => m.LibraryCount))
            .ThenByDescending(g => g.Items.Max(id => byId[id].Year ?? 0))
            .ThenByDescending(g => g.Members.Count)
            .ToList();

        // Titles in that order, so when two groups would get the same title the higher one keeps it
        // and the lower one takes its next rule.
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups.Where(g => g.Members.Count > 1))
        {
            var shared = group.Items.Select(id => byId[id]).ToList();
            var options = TitleOptions(p, shared, group.Members, name).ToList();
            group.Title = options.FirstOrDefault(o => !used.Contains(TitleKey(o))) ?? options[^1];
            used.Add(TitleKey(group.Title));
        }

        return groups;
    }

    private static string TitleKey(CoStarGroupTitle t) =>
        t.Kind + ":" + (t.Name ?? string.Join("/", (IEnumerable<string>?)t.Titles ?? t.Surnames ?? new List<string>()));

    /// <summary>A group's title by fixed rules: the film series, else the surnames (small groups), else the shared director, else the films.</summary>
    internal static CoStarGroupTitle GroupTitle(ConnectionsIndex index, List<ConnectionTitle> shared, List<ConnectionPerson> members, string person) =>
        TitleOptions(new Prepared(index), shared, members, person).First();

    /// <summary>Every title that fits the group, best first; the last one ("films") always fits.</summary>
    private static IEnumerable<CoStarGroupTitle> TitleOptions(Prepared p, List<ConnectionTitle> shared, List<ConnectionPerson> members, string person)
    {
        if (Series(p.Index, shared) is { } series)
        {
            yield return series;
        }

        if (members.Count <= MaxMembersForSurnames)
        {
            yield return new CoStarGroupTitle { Kind = "members", Surnames = members.Select(m => Surname(m.Name)).ToList() };
        }

        var directors = shared
            .Select(f => (IEnumerable<string>)(f.Directors ?? new List<string>()))
            .Aggregate((a, b) => a.Intersect(b, StringComparer.OrdinalIgnoreCase))
            .Where(d => !d.Equals(person, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (directors.Count == 1)
        {
            yield return new CoStarGroupTitle { Kind = "director", Name = directors[0] };
        }

        yield return new CoStarGroupTitle
        {
            Kind = "films",
            Titles = shared.OrderBy(f => f.Year ?? int.MaxValue).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Take(2).Select(f => f.Name).ToList(),
        };
    }

    /// <summary>
    /// The film series all the shared films belong to: by their TMDb collection ID, named after the
    /// library collection with that ID, else the name looked up on TMDb; else (no or unmatched IDs) a
    /// library collection holding all of them whose name ends in "Collection" (or a translation).
    /// </summary>
    private static CoStarGroupTitle? Series(ConnectionsIndex index, List<ConnectionTitle> shared)
    {
        var ids = shared.Select(f => f.TmdbCollection).Distinct().ToList();
        if (ids.Count == 1 && ids[0] is { } tmdb)
        {
            if (index.Collections.FirstOrDefault(c => c.Tmdb == tmdb) is { } collection)
            {
                return new CoStarGroupTitle { Kind = "series", Name = SeriesName(collection.Name), Id = collection.Id };
            }

            if (index.TmdbCollectionNames?.GetValueOrDefault(tmdb) is { Length: > 0 } name)
            {
                var holder = index.Collections.Where(c => shared.All(f => c.Films.Contains(f.Id))).OrderBy(c => c.Films.Count).FirstOrDefault();
                return new CoStarGroupTitle { Kind = "series", Name = SeriesName(name), Id = holder?.Id };
            }
        }

        var named = index.Collections
            .Where(c => SeriesName(c.Name) != c.Name && shared.All(f => c.Films.Contains(f.Id)))
            .OrderBy(c => c.Films.Count)
            .FirstOrDefault();
        return named is null ? null : new CoStarGroupTitle { Kind = "series", Name = SeriesName(named.Name), Id = named.Id };
    }

    private static readonly HashSet<string> NameParticles = new(StringComparer.OrdinalIgnoreCase)
    {
        "de", "da", "di", "del", "della", "der", "den", "van", "von", "le", "la", "du", "dos", "das", "st.", "mac", "ten", "ter", "af", "av",
    };

    private static readonly HashSet<string> NameSuffixes = new(StringComparer.OrdinalIgnoreCase) { "jr.", "jr", "sr.", "sr", "ii", "iii", "iv" };

    /// <summary>A person's surname: the last word, with particles such as "De" or "van" kept and "Jr." dropped.</summary>
    internal static string Surname(string name)
    {
        var words = name.Replace(",", " ", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && NameSuffixes.Contains(words[^1]))
        {
            words.RemoveAt(words.Count - 1);
        }

        if (words.Count <= 1)
        {
            return words.Count == 1 ? words[0] : name;
        }

        var first = words.Count - 1;
        while (first > 1 && NameParticles.Contains(words[first - 1]))
        {
            first--;
        }

        return string.Join(' ', words.Skip(first));
    }

    /// <summary>A film series collection's name without a trailing "Collection" (TMDb's naming).</summary>
    internal static string SeriesName(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, @"\s*[-–:]?\s*(Collection|samlingen|samling|Sammlung|collectie)$", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim() is { Length: > 0 } trimmed ? trimmed : name;

    /// <summary>The chosen theme parents (collection IDs and/or "top"); null means every leaf collection counts.</summary>
    internal static HashSet<string>? ThemeParents(string? setting)
    {
        var set = (setting ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => Guid.TryParse(s, out var g) ? g.ToString("N") : s.ToLowerInvariant())
            .ToHashSet();
        return set.Count > 0 ? set : null;
    }

    internal static bool CountsAsTheme(ConnectionCollection c, HashSet<string>? parents) =>
        parents is null
        || (c.Ancestors is not { Count: > 0 } ? parents.Contains(TopLevel) : c.Ancestors.Any(a => parents.Contains(a.ToString("N"))));

    /// <summary>Counts for the Overview tab, or null when the index isn't built.</summary>
    public ConnectionsStats? Stats(string? themeParents) => Current() is { } p ? Stats(p.Index, themeParents) : null;

    internal static ConnectionsStats Stats(ConnectionsIndex index, string? themeParents)
    {
        var prepared = new Prepared(index);
        var parents = ThemeParents(themeParents);
        var films = index.Titles.Where(t => !t.Show).ToDictionary(t => t.Id);
        var themes = index.Collections.Where(c => c.IsLeaf && CountsAsTheme(c, parents)).ToList();
        var withThemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var theme in themes)
        {
            var actors = theme.Films.Where(films.ContainsKey)
                .SelectMany(id => films[id].Actors.Distinct(StringComparer.OrdinalIgnoreCase))
                .GroupBy(a => a, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() >= MinFilmsInTheme)
                .Select(g => g.Key);
            withThemes.UnionWith(actors);
        }

        return new ConnectionsStats
        {
            Built = index.Built,
            Films = films.Count,
            Shows = index.Titles.Count - films.Count,
            Actors = prepared.ActingIn.Count,
            RecurringActors = prepared.ActingIn.Count(a => a.Value.Count > 1),
            Collections = index.Collections.Count,
            ThemeCollections = themes.Count,
            ActorsWithThemes = withThemes.Count,
        };
    }

    /// <summary>The Jellyfin person item ID for a name (cached until the next build).</summary>
    private Guid? PersonId(string name)
    {
        lock (_personIdLock)
        {
            if (_personIds.TryGetValue(name, out var known))
            {
                return known;
            }
        }

        Guid? id = null;
        try
        {
            id = _libraryManager.GetPerson(name)?.Id;
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "No person item for {Name}", name);
        }

        lock (_personIdLock)
        {
            _personIds[name] = id;
        }

        return id;
    }

    /// <summary>The index with its lookup by actor.</summary>
    private sealed class Prepared
    {
        public Prepared(ConnectionsIndex index)
        {
            Index = index;
            ActingIn = new Dictionary<string, List<ConnectionTitle>>(StringComparer.OrdinalIgnoreCase);
            foreach (var title in index.Titles)
            {
                foreach (var director in title.Directors ?? new List<string>())
                {
                    DirectedIn[director] = (DirectedIn.GetValueOrDefault(director) ?? 0) + 1;
                }

                foreach (var actor in title.Actors)
                {
                    if (!ActingIn.TryGetValue(actor, out var list))
                    {
                        ActingIn[actor] = list = new List<ConnectionTitle>();
                    }

                    list.Add(title);
                }
            }
        }

        public ConnectionsIndex Index { get; }

        /// <summary>Films each director made, counted.</summary>
        public Dictionary<string, int?> DirectedIn { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, List<ConnectionTitle>> ActingIn { get; }
    }
}
