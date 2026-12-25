# Media Insights for Jellyfin

Media Insights writes short texts about every film and show in a Jellyfin
library and finds library connections for person pages (directors, frequent
co-stars, recurring collections), and serves them through the Jellyfin API, so
that third-party clients can show them on their detail pages:

| Field | What it is |
|---|---|
| `consensus` | 3–5 short sentences on how critics received the title |
| `consensusShort` | the consensus in one sentence of about 20–25 words |
| `plotShort`, `plotLong` | the plot in a sentence and in a paragraph, without spoilers (`plotSource`: `omdb` or `ai`) |
| `title`, `akaTitle` | the main title and a second one to show as "aka" (see Plots, titles and taglines) |
| `tagline` | in the asked language when TMDb has one, else English (`taglineLanguage` says which) |
| `consensusLabel` | A consensus headline when it fits: `A modern classic`, `Aged like fine wine`, `A cult classic`, `A mind-bender`, `A hidden gem` (only under 300 TMDb votes by default), `Cancelled too soon` (shows), or one of two combined headlines for titles that fit two: `Cancelled before it was found` (a show that is both a hidden gem and cancelled too soon) and `From flop to cult classic` (aged like fine wine and a cult classic) |
| `headlineId` | The headline's stable one-word ID: `Classic`, `Reappraised`, `Cult`, `Mindbender`, `Underseen`, `Cut-short`, `Overlooked` or `Flop-to-cult`. Stays the same when a headline's wording changes |
| `awardsPlacement` | Where the server's settings place awards: `line` (own line) or `trivia` (last trivia item). A hint; `awards` stays its own field. Only when there are awards |
| `mood` | one line on the headspace it suits ("tense and gripping") |
| `headsup` | one line when the tone or weight could surprise |
| `awards` | one line on the awards it won and was nominated for |
| `trivia` | Up to 3 trivia items (setting **Max trivia items per title**), each of at most 40 words |
| `seriesType` | Shows only: TMDB's type, e.g. `Miniseries`, `Scripted`, `Reality`, `Documentary`, `News`, `Talk Show`. Tells a miniseries from a show with one season so far. Omitted when unknown (see below) |

The texts are written by Claude (Anthropic) from the title's metadata, a web
search on how critics received it, trivia drawn from the production,
background, design and music sections of the title's English Wikipedia
article (found via Wikidata from the IMDb id; CC BY-SA) and awards from
Wikidata. The trivia candidates are ranked before Claude picks the final
ones: hidden details and easter eggs, what the film is about, and things you
see or hear in the film rank high; release, box office and private lives rank
low. Claude may also write none, if no candidate is good enough.

It also finds **library connections** for person pages (who works with whom,
and recurring collections) from the library alone, without AI; see
[`GET /MediaInsights/Persons/{personId}/Connections`](#get-mediainsightspersonspersonidconnections).

## How it works

- A scheduled task, **Generate media insights** (daily at 04:00 by default),
  takes the newest films and shows that have no insights yet, up to *Titles
  per run* each time. **Check renewal status** runs before it (03:00 by default),
  so the writer knows which shows were cancelled. While the renewal check has
  never run, each generate run starts with a quick TMDB-only renewal pass (no web
  searches).
- New titles don't wait for the night: about 10 minutes after films or shows
  are added (a bulk import waits until it is done), new shows get a renewal
  check of their own and a generate run writes the new titles. Both can be
  turned off. With the Batch API on, new titles wait for the nightly batch,
  which costs half. OMDb's plots are fetched for new titles right away in either case
  (free, no Claude), and with *Use as Jellyfin's overview* on they go into the
  overview at once in English libraries.
- The Overview tab has a **Run** button for each task, and on a new install a
  **Run now** button that runs the full renewal check and then writes the first
  titles, with progress in the status box.
- The texts are stored as JSON in the plugin's configuration folder and, if
  you turn on **Write the insights into the .nfo files** (off by default), in a
  `<mediainsights>` block in the title's `.nfo` file (Jellyfin keeps unknown
  elements when it rewrites an nfo).
- If Claude doesn't know a title well enough, it is marked `skip="unknown"`
  and retried after 30 days.

## API

All endpoints need a Jellyfin access token or API key, sent as
`Authorization: MediaBrowser Token="<token>"`. Users only get titles they can see.

### `GET /MediaInsights/Items/{itemId}`

Returns the insights for a film or show. For an episode or season, the
show's insights are returned. `404` when there are none yet.

```json
{
  "version": 1,
  "title": "Dune",
  "year": 2021,
  "generated": "2026-12-03T20:00:00Z",
  "model": "claude-sonnet-5-5",
  "skip": null,
  "consensusLabel": null,
  "consensus": "…",
  "consensusShort": "…",
  "plotShort": "…",
  "plotLong": "…",
  "plotSource": "omdb",
  "tagline": "Beyond fear, destiny awaits.",
  "taglineLanguage": "en",
  "akaTitle": "Papillon – flykten",
  "mood": "focused and contemplative",
  "moodLabel": "Mood",
  "headsup": null,
  "headsupLabel": "Heads-up",
  "awardsLabel": "Awards",
  "triviaLabel": "Trivia",
  "awards": "Won six Oscars, including …",
  "triviaSource": "https://en.wikipedia.org/wiki/Dune_(2021_film)",
  "trivia": ["…", "…"]
}
```

`moodLabel`, `headsupLabel`, `awardsLabel` and `triviaLabel` are fixed headings in the language
of the texts (see "Fixed wording" below; English when a language has none yet). `uiText` has
small interface words in the same language: `quickTake` (the consensus heading from the
settings, "Consensus" by default), `headlineFormat` (`replace`: a headline replaces the heading;
`prefix`: "Consensus – A cult classic"), `more`, `aiSummary` and `source`. Before 1.4.0.3
`consensusLabel` was called `label`.

`skip` is `"negative"` (critics disliked it: no consensus, tag, mood,
heads-up or awards by design, but the plot and trivia are given) or
`"unknown"` (too little known; all text fields empty).

`seriesType` (shows, and their seasons and episodes) is TMDB's `type` for the
show, exactly as TMDB spells it: `Miniseries`, `Scripted`, `Reality`,
`Documentary`, `News`, `Talk Show` or `Video`. Apps that lay out a miniseries
differently can check for `"Miniseries"` and treat anything else as a regular
show. It needs a TMDb key and the show's TMDB id, and is left out when either is
missing or TMDB gives no type. The renewal check notes it for every show on each
run (`series-type.json` in the renewal folder, no extra TMDB calls); a show it
hasn't reached yet is looked up once when its insights are asked for (at most a
few seconds' wait, then kept for 60 days).

### `GET /MediaInsights/Items/{itemId}/SeriesType`

The same type on its own, for shows that have no insights written yet: answers
`{"seriesType": "Miniseries"}`, 204 No Content when the item isn't a show or the
type is unknown, 404 for an unknown item. An episode or season gives its show.

### `GET /MediaInsights/Items/{itemId}/Renewal`

Whether a show comes back, from the "Check renewal status" scheduled task
(an episode or season gives its show). The same object is also returned as
`renewal` in `GET /MediaInsights/Items/{itemId}` for shows, when there is
something to show. An item without a status (a film, or a show not checked
or not active) answers 204 No Content; an unknown item 404.

```json
{
  "state": "finalSeason",
  "season": 4,
  "premiere": "2028-06",
  "premiereLevel": "estimated",
  "production": "Filming 2027",
  "productionStage": "filming",
  "productionYear": 2027,
  "productionSource": "https://example.com/...",
  "filmingStart": "2027-03",
  "source": "https://example.com/...",
  "sourceName": "Example News",
  "sourceKind": "web",
  "sourceDate": "2026-08-10",
  "lastAired": "2026-08-09T00:00:00",
  "airing": false,
  "changed": "2026-12-08T05:00:12Z",
  "checked": "2026-12-08T05:00:12Z",
  "webChecked": "2026-12-08T05:00:12Z",
  "webWaitDays": 28,
  "nextWebCheck": "2027-01-05T05:00:12Z",
  "line": "Säsong 4 bekräftad som sista · Inspelning 2027 · Beräknad premiär mitten av 2028",
  "lineLanguage": "sv",
  "lines": {
    "en": "Season 4 confirmed as final · Filming 2027 · Estimated mid 2028",
    "sv": "Säsong 4 bekräftad som sista · Inspelning 2027 · Beräknad premiär mitten av 2028"
  }
}
```

- `webChecked`, `webWaitDays`, `nextWebCheck`: the last web search, the days
  between searches right now, and when the next one is due. For `notConfirmed`
  each search that finds nothing new doubles the wait, up to four times the
  recheck setting (14, 28, 56 days by default); it starts over when TMDb
  changes (status, seasons, next episode) or a season ends. A confirmed season
  waits 56 days, or 90 while its (estimated) premiere is more than 4 months off
  or already exact; a TMDB change or a season ending brings it forward. Each
  web check makes at most *Searches per web check* searches (default 3).
- `state`: `renewed`, `finalSeason`, `cancelled`, `notConfirmed` or `revival`.
  There is no "rumored" state: rumours, cast or creator statements and
  conflicting reports are `notConfirmed`.
- `premiereLevel`: `exact` (a day), `window` (an announced month or year),
  `estimated` (from earlier seasons' premieres, e.g. two years after the last
  one in the same month; a year-only announcement gets the usual month), or
  absent.
- `source`, `sourceName`, `sourceDate`, `sourceKind` (`tmdb` or `web`) and,
  for TMDB, `sourceField` (`next_episode_to_air`, `seasons` or `status`) say
  where the status was found; `premiereSource` and `productionSource` where the
  date and production status were found. Show them however suits the app; the
  `line` has no source in it.
- `changed` moves only when something a viewer would notice changes (state,
  season, premiere date or its precision, production status, revival title);
  apps can use it to flag news. `checked` is the last check.
- `line` is in the asked language (`?language=`, else Accept-Language, else the
  library's metadata language). `lineLanguage` says which language it is in. `lines` has the line in English and every
  language from the Languages setting. Titles in a revival line are never
  translated. `productionStage` (`in_development`, `writing`, `filming`,
  `post_production`, `wrapped`) and `productionYear` let apps word it themselves.
- `line` is left out when nothing should be shown: "not yet confirmed" is
  hidden while a season is airing and a set number of months after the finale
  (default 6). Lines: "Season 13 confirmed · Premieres 12 Jan 2027", "Season 9
  not yet confirmed", "Cancelled after season 2", "Revival confirmed · Example Show (2027) ·
  Premieres 12 Oct 2027".

The renewal check needs a TMDb key: without one it stays off, since every show
would otherwise need a paid web search.

How it decides: shows still running, or with an episode in the last 12
months, are read on TMDB. Ended shows, cancelled ones
and miniseries are not checked for new seasons. A next episode in a *new*
season, or a regular season listed after the last aired one, means renewed (an
upcoming finale of the current season doesn't count; specials never count).
When TMDB confirms a season but has no exact premiere date, one web search
(within the per-run limit, after the shows TMDB doesn't decide) adds what TMDB
doesn't know: whether it is the final season, filming dates or a wrap, and an
announced premiere date or window. It never changes the renewal itself. It runs
when TMDB first confirms the season, then every 56 days (90 while the premiere is
more than 4 months off) and after any TMDB change,
until an exact date is known. The line then names both sources ("Sources: TMDB,
Publisher"). A filming-based estimate that has already passed gives way to the
estimate from earlier seasons' premieres.
The last aired season is the newer of TMDB's and the library's: when TMDB lags
behind (a season the library already has), it doesn't decide and the web
search does.
Otherwise a web search on a small model (Haiku by default) lists the sources
and what each says, and the plugin decides by fixed rules: only dated network
or trade-press sources count, they must name the next season number, specials
don't count, and renewed against cancelled means not yet confirmed. The
production company's or studio's own announcement counts like the network's.
Dated reports from two or more other sites that agree count together (two pages
of one site are one source), and an undated network, studio or trade report
counts when a dated report from another site backs it. When these rules change,
stored results are decided again from the sources the last search found,
without searching.

An order of several seasons at once ("renewed through season 19") confirms every
season it covers, however long ago it was announced. A source without a date gets the one
in its URL when the URL has one (".../2025/04/..."), and "renewed through
season 19" without a first season covers every season up to 19. Results that were "not yet
confirmed" under older rules are searched again on the next runs (within the
per-run limit), since earlier searches did not look for such orders.
The line names the whole order ("Seasons 17–19 confirmed · Estimated early
2027", or "… confirmed as final" when the order was announced as the last). As
each season airs, the order carries over to the next one without a new search:
"Seasons 18–19 confirmed", then "Season 19 confirmed". Details then name the
season they belong to: "Seasons 17–19 confirmed · Season 17 estimated late 2027".

Estimated premieres and production periods are written as early, mid or late in
a year ("Season 3 confirmed as final · Filmed mid 2026 · Estimated early 2027");
months and days appear only when a source announces them ("Premieres March
2027"). An announced slot becomes a part of the year ("midseason 2027" →
"Premieres early 2027"; winter and spring are early, summer mid, fall late) and
beats an estimate. When a source says when filming started (or reports that filming has
begun), the premiere is estimated about 8 months later; otherwise from earlier
seasons' premieres. "Filming 2026" becomes "Filmed mid 2026" about 3 months after
filming started. Filming that is over reads "Filmed": a filming year that has
passed ("Filming 2025" read in 2026 becomes "Filmed 2025"), or a source saying
filming wrapped, with the wrap date when given ("Filmed late 2025"). A wrap date
also moves the premiere estimate to about 5 months after it. The words come from the same per-language wording as the rest
of the line.

The renewal run also notes which shows TMDB lists as cancelled or ended, however
long ago (`series-end.json` in the renewal folder). The writer gets that as
`series_status` when it picks the `Cancelled too soon` tag. Shows written
earlier without a tag get one tag-only check in the fill pass once such a note
exists (miniseries excluded); shows tagged `A hidden gem` get the same check once,
for `Cancelled before it was found`. Other tags and texts stay as they are. A show
tagged `Cancelled before it was found` that turns out to be over the hidden gem vote
limit loses the tag and gets the check again, so it can still be tagged
`Cancelled too soon`.

With the revival watch on, ended shows are watched too: TMDB changes daily,
and weekly new TMDB entries with the same title plus one news search, matched
to the library in code.

With **Write the result into the show's status in Jellyfin** on (off by default), each
renewal run sets Jellyfin's own show status: a confirmed season or revival →
Continuing, a cancellation or a show TMDB lists as ended → Ended; "not yet
confirmed" leaves it alone. The original status is kept and put back on the
next run after the setting (or the renewal check) is turned off. Jellyfin has no
lock for this field: normal metadata refreshes keep it, "Replace all metadata"
overwrites it until the next run. The last-run summary on the dashboard says how
many statuses a run changed ("3 show statuses changed (2 to Ended, 1 to
Continuing)") or put back, and says nothing when none changed. Each change is
written as soon as that show is decided, logged ("Example Show changed to
Continuing") and shown live in the status box. Each run logs a revival watch line (ended shows, how
many changed on TMDB, how many were looked up by title, revivals found, and when
the weekly search runs next); the status box shows the same.

### `GET /MediaInsights/Persons/{personId}/Connections`

**Library connections** for a person page, in one answer, computed from the library
alone (no Claude, no web, no cost). `personId` is the person's Jellyfin item ID (as in
an item's `People`). Only acting credits count: a person who produced or directed a
film is not "in" it.

| Field | What it is |
|---|---|
| `person` | `id`, `name` and `libraryCount` (acting appearances in films and shows) |
| `films`, `shows` | How many films and shows the person acts in |
| `directedBy` | Directors of at least 2 of the person's films (not the person themselves), most `filmsTogether` first, then most films directed in the library (`libraryCount`), then the most recent shared film; the films as `items`. Empty when none |
| `directorGroups` | The same directors with co-directing teams merged: directors credited together on at least 2 of the person's films are one entry (`members`, `filmsTogether`, `items` = the films they all directed, oldest first; `title` `kind` `directors`, `name` e.g. "Joel & Ethan Example" for a shared surname, else "Lord & Miller"). A director with other films with the person keeps their own one-member entry (no title). Sorted like `directedBy` |
| `directedFilms` | How many films in the library the person directed |
| `frequentlyDirected` | Actors the person directed in at least 2 films (not the person in their own film), same fields and sort as `frequentCoStars`; empty for someone who directs nothing |
| `directedGroups` | Those actors grouped with the same rules, titles and sort as `coStarGroups` |
| `directedThemes` | Like `themes`, for the films the person directed (same rules) |
| `reunions` | The person's films, most `recurringCoStars` first (newest first on ties). A recurring co-star acts in the same film and in at least one other film or show in the library; each has `id`, `name`, `libraryCount` |
| `frequentCoStars` | Co-stars in at least 2 of the person's films, most `filmsTogether` first, then most `libraryCount`, then the most recent shared film; at most 50. Empty when none |
| `coStarGroups` | The frequent co-stars grouped: co-stars who share exactly the same films with the person are one entry (`members`, `filmsTogether`, `items` oldest first); a co-star who shares all of a group's films and more also joins that group (the largest such group) and keeps their own entry, sorted like `frequentCoStars` (for a group, its member with the most appearances counts). A group of two or more has a `title` chosen by fixed rules, in this order: `kind` `series` (all the films are in one film series; `name` is the series without "Collection", from the library collection with its TMDb ID, else looked up on TMDb when a TMDb key is set, else a library collection named "… Collection" holding the films; `id` the library collection when there is one), else `members` for groups of two or three (`surnames`, in member order), else `director` (one director made them all; `name`, `id` of the person), else `films` (`titles`: the first one or two films). Two groups never share a title: the lower one takes its next rule. Apps word it, e.g. "The {name} gang", "{surname} & {surname}", "{name}'s regulars", "From {title}". A co-star with films of their own is an entry with one member and no title |
| `themes` | Collections the person keeps coming back to: collections with no collections in them where the person acts in at least 2 films, at most 4, most films first. Each has `id`, `name`, `films`, `collectionSize` and the person's films as `items` |
| `built` | When the library was last read |

```json
{
  "person": { "id": "…", "name": "Example Actor", "libraryCount": 14 },
  "films": 12, "shows": 2,
  "directedBy": [ { "id": "…", "name": "Example Director", "filmsTogether": 3, "items": ["…"] } ],
  "reunions": [ { "id": "…", "name": "Example Film", "year": 2014,
                  "recurringCoStars": [ { "id": "…", "name": "Example Co-star", "libraryCount": 9 } ] } ],
  "frequentCoStars": [ { "id": "…", "name": "Example Co-star", "filmsTogether": 4, "libraryCount": 9, "items": ["…"] } ],
  "themes": [ { "id": "…", "name": "Example Theme", "films": 3, "collectionSize": 11, "items": ["…"] } ]
}
```

The scheduled task **Find library connections** (daily at 02:00, also in the
Overview tab's status box with a **Run** button and live progress) reads the library
in one pass; each answer is then worked out in memory, so a person page costs no
database-heavy query. The first request after installing reads the library first.
Users only get titles they can see; counts are library-wide. 404 when the person is
unknown or **Find library connections** is off.

Which collections count as themes is set under **Collections that count as themes**:
tick parent collections (collections that hold collections), so only the collections
inside them count, and technical or place collections stay out. "Collections not
inside any other collection" adds the top-level ones. None ticked: every collection
without collections in it counts. `GET /MediaInsights/Connections/ParentCollections`
(administrators) lists the parent collections.

**Films outside the library (Seerr).** With the setting **Connections - Seerr
support - also show films outside the library** on (needs the TMDb key), an app
connected to a Seerr server adds `?seerr=true` and gets connections built from
the person's whole filmography on TMDb, by the same rules (up to 80 films acted
in and 40 directed, the first 20 of each cast). The answer then has
`"source": "tmdb"`, `outsideFilms` (the listed films the library lacks: `id`,
`tmdb`, `title`, `released`, `poster`) and `outsidePictures` (TMDb pictures for
people and film series without a library item); `themes` are TMDb film series.
Each film is fetched once and kept on the server for 90 days. The **Find library
connections** task (nightly, and about 10 minutes after new titles are added) fetches ahead everyone who acts in or directs two or more films
in the library; others are fetched when first asked for. Without a TMDb ID
on the person, or if TMDb can't answer, the library's connections are returned.

### `GET /MediaInsights/Persons/Search?query=…`

Person search for apps: the people credited in **two or more** of the library's movies
and shows, in **any role** (acting, directing, writing and so on), whose names contain
`query` (any case). Best match first (the whole name, then names starting with it, then
a word starting with it, then anywhere), then most titles. At most 50 (`limit` for
fewer). Each has `id` (the person's Jellyfin item ID), `name`, `movies` and `series`
(titles credited in). Built from the same nightly **Find library connections** read, so
a search costs no database query beyond looking up the IDs. An app can put these first
in its person results, so a person who is in much of the library isn't cut off by the
server's own search limit. 404 when **Find library connections** is off.

```json
{ "built": "…", "people": [ { "id": "…", "name": "Example Person", "movies": 7, "series": 1 } ] }
```

### `GET /MediaInsights/Labels/Search?query=…&language=…`

Genre, tag and collection search for apps: the library's genres, tags and collections whose name, or translation
into `language` (or English search words), holds `query` as a **whole word**, any case. A
partly typed word finds nothing. Without `language`, every stored language counts. A
search of several words (spaces or commas) also lists each word's matches in `words`, so
an app can rank titles that match the whole search first, then those that match every
word, then the rest. 404 when **Genres and tags for search** is off. See
[Genres and tags for search](#genres-and-tags-for-search).

```json
{
  "built": "…",
  "genres": [], "tags": [], "collections": [],
  "words": [
    { "word": "example", "genres": [], "tags": ["example tag"], "collections": [] },
    { "word": "western", "genres": ["Western"], "tags": [] }
  ]
}
```

### `GET /MediaInsights/Labels/Collections?language=…`

The library's collection names in `language`, for apps to show: `names` maps each translated
collection's library name to its name in that language (`{ "built": "…", "names": { "Example
Collection": "…" } }`). Empty for English or before the collections are translated. 404 when
**Genres and tags for search** is off.

### `GET /MediaInsights/Suggest?prefix=…&language=…`

Words to offer while the user types the last word of a search: genres and tags (in
`language` when translated, else the library's name) and people credited in two or more
titles, with a word starting with `prefix`, any case. Genres and tags come first; people
only take the places left, at most two while any genre or tag matches (people can be
thousands), and every place when none does. Within each, those whose text starts with it
come first, then the ones on the most titles. Each has `text`, `kind` (`genre`, `tag` or
`person`) and `titles`. At most 5 (`limit`, up to 20). 404 when both **Genres and tags for
search** and **Find library connections** are off.

```json
{ "suggestions": [ { "text": "Western", "kind": "genre", "titles": 12 }, { "text": "Example Person", "kind": "person", "titles": 7 } ] }
```

### `GET /MediaInsights/Items/{itemId}/Renewal/Why` (administrators)

Why a show is or isn't checked: `result` (`active`, `inactive` or `ended`),
plain-language `notes`, Jellyfin's and TMDB's status, TMDB and library seasons,
the last aired episode, when the web is searched next (`nextWebCheck`) and the
stored status. Looks TMDB up fresh and saves nothing.

### `GET /MediaInsights/Stats` (administrators)

Counts of films and shows in the library, written, skipped (poorly reviewed or
too little known), waiting and written by an older version, plus how many titles
carry each tag, and how many shows have each renewal status (with "not yet
confirmed" split into shown and hidden), and `serverLanguages`: each language in use on the
server, where it is used (`usedBy`), whether its fixed wording exists (`wording`) and whether it
is in the Translations setting (`translated`). Shown on the plugin's dashboard page.

### `GET /MediaInsights/Costs` (administrators)

Estimated Claude costs in US dollars (see [Costs](#costs)): this month in total
and by part, task and model, the last run of each scheduled task with its cost
per part and per title, recent runs, and the most expensive titles.
`GET /MediaInsights/Prices` returns the prices in use, in the `prices.json` format.

### `GET /MediaInsights/Status` (administrators)

What the two scheduled tasks are doing now, for the status box on the dashboard page:
`generate` and `renewal`, each with `running`, `phase`, `done` and `total`, the title being
worked on (`current`), `percent`, batch details while a batch is out (`batchStage`,
`batchSent`, `batchRequests`, `batchDone`), the counts so far (`counts`) and the last
run's summary (`lastRun`: finished, status, written, filled, skipped, failed, checked,
web searches and estimated cost). `pendingBatch` describes a batch left with Claude
for the next run.

### `POST /MediaInsights/Run/{task}` and `POST /MediaInsights/RunNow` (administrators)

`Run/generate`, `Run/renewal` or `Run/connections` starts that scheduled task now. `RunNow` runs the full
renewal check and then "Generate media insights", as one generate run. Both answer 204,
or 409 while the task is already running.

### `POST /MediaInsights/Items/{itemId}/Generate`

Administrators only. Writes (or rewrites) the insights for one title now and
returns them.

`triviaSource` is the Wikipedia article the trivia came from. Wikipedia text
is CC BY-SA, so show it as a source line ("Trivia: Wikipedia") with the trivia.

## Install

### From the plugin repository (recommended)

1. Dashboard → Plugins → Repositories (Catalog → ⚙ in Jellyfin 12) → add
   `https://raw.githubusercontent.com/perlingon/jellyfin-plugin-media-insights/main/manifest.json`
2. Catalog → Media Insights → Install, then restart Jellyfin.
3. Dashboard → Plugins → Media Insights: enter a Claude API key.

New versions then show up as updates in Jellyfin.

### By hand

1. Download the zip from Releases.
2. Unzip it into Jellyfin's plugin folder as `MediaInsights_1.0.0.0`
   (on Unraid with the official container usually
   `/mnt/user/appdata/jellyfin/config/plugins/` or `…/data/plugins/`).
3. Restart Jellyfin.
4. Dashboard → Plugins → Media Insights: enter a Claude API key from
   console.anthropic.com.
5. Press **Run now** on the Overview tab, or wait for the nightly runs.

## Translations

Put language codes in **Translations** (e.g. `sv, de`). New titles get every text
in those languages from the same Claude call as the English, at the end of the
reply, so nothing is researched twice. Titles written earlier, or before a
language was added, are translated from their stored English texts in later runs
(a small call without web search), only into the languages they lack.

`GET /MediaInsights/Items/{itemId}` answers in the language asked for with
`?language=sv`, else the first `Accept-Language`, else the library's metadata
language, else English. The answer says which one it used in `language` and
lists the rest in `languages`. The web UI asks for its own interface language.

### Fixed wording

Off by default: everything is in English. Turn on **Interface words in the server's
languages** to have the headings, small labels and the renewal line's phrases ("Season 4
confirmed", month names, date order) in other languages. The setting lists the languages
found on the server. They are written once per language, not per title; each costs one
small Claude request on your key.
Month names and date order come from the server's own language data whenever it has
them, whichever service writes the phrases. The plugin reads which languages
the server uses: its display and metadata language, each library's metadata language
and every user's preferred audio and subtitle language, plus the Translations setting.
A language without wording gets it from Claude (one small call, checked for every
placeholder and twelve month names before use) shortly after the server starts, a few
seconds after the plugin settings are saved or a user's or the server's language settings
change, and at the start of each task run, and keeps it in `MediaInsights/ui-text.json` in the
plugin configuration folder. Edit that file to change a word; delete a language from it
to have it written again. English is built in. `GET /MediaInsights/ServerLanguages`
(administrators) lists the languages in use, with an estimate of what writing one
language costs with the Model setting (from the plugin's price table), shown on the settings page.

### Genres and tags for search

On by default when Translations has languages. Each night's **Generate media insights**
run first reads every genre and tag of the library's films and shows, and every collection name, and gives each one
the words people search for it with, in each Translations language and in English:

- Genres TMDb knows get **TMDb's own genre names** in each language (needs a TMDb key).
- Other genres and all tags are written by **Model for genres and tags** (default
  `claude-haiku-5-5`), 80 per call, the labels on the most titles first, at most 8000 per run. Names, codes and technical
  tags get no words. A collection's first word in a language is its name in that language: only
  ordinary words are translated, names of films, series, franchises and people stay as they are.

Each genre or tag and language is written once and kept in `MediaInsights/labels.json`;
later runs only add new genres and tags and new languages, and drop ones no longer in
the library. Edit that file to change a word; delete an entry to have it written again.
The calls count as translations in the cost statistics and stop at the monthly cap.

## Plots, titles and taglines

With **Add short and long plot summaries** on, every title gets a short (one
sentence) and a long (one paragraph) plot. They come from OMDb, looked up by IMDb
id, which is exact where a title and year search is not. Plots need an OMDb key,
set right under the switch. Get a free key at
[omdbapi.com](https://www.omdbapi.com/apikey.aspx); it allows 1,000 requests a day,
two per title. The short plot is the shorter of OMDb's short plot and TMDb's
overview (from TMDb when a TMDb key is set, else Jellyfin's own overview in an
English library). When OMDb has no plot for a title, Claude writes one in the
same plain style, from the set-up only, without spoilers. Plots are translated
like the other texts. Titles written earlier get their plot in later runs.

**Use as Jellyfin's overview** can put the short or long plot, in the library's
metadata language, into each title's own overview. The field is locked so a
metadata refresh keeps it, and the original is stored so that switching back to
"No" restores it.

Localized titles come from Wikidata labels. Localized taglines come from Jellyfin's
own tagline for the library's metadata language, and from TMDb's translations for
the other languages (needs a free TMDb key). Neither is ever translated by Claude: where
no localized one exists, the English one is used. `title` is the
library's title and `akaTitle` the one in the asked language, or null when
Wikidata has none or it is the same, so an app can show it as an "aka". The
setting **Main title in these languages** picks one of three: the library's title;
the **original title** for a title whose original language (Wikidata) is one of the
Translations languages (`title` is the original, `akaTitle` the library's title); or
the **localized title**, where the title in the asked language wins in that language
(else the original title, as before).
`taglineLanguage` says which language the tagline is in, so an app can hide an
English tagline on a Swedish page. Titles inside the texts are
also left as they are in English.

Wikidata is queried at `query-next.wikidata.org` (the new QLever-based query
service), falling back to `query.wikidata.org` if that fails.

## Batch API

With **Use the Batch API** on, the scheduled task (nightly or started by hand)
sends a run's titles through Anthropic's Message Batches API, which costs about
half. Claude answers within 24 hours, usually much sooner; the task waits and
shows progress. A stopped task or a restart doesn't lose the batch: the next
run collects it.

## Progress

Jellyfin's Scheduled Tasks page shows each run's progress in steps. For
**Generate media insights**: 0-5 % picking titles, 5-40 % gathering facts for the prompt (and
completing finished items: plots, translations and names), 40 % while a batch is out with
Claude, 40-90 % saving or writing titles, 90-100 % translations and fills. A step
with nothing to do hands its share to the next. **Check renewal status** moves
one show at a time. The plugin's dashboard page has a status box at the top that
follows the same steps every few seconds (for example "Step 2 of 2, generating insights and translations:
27 prompts sent to Claude as one batch at 16:30, 18 answered so far") and, between runs, sums up the last run with
its estimated cost. `POST .../Generate` always answers right away.

## Costs

The plugin records the usage of every Claude response (input, output and cache
tokens, web searches, model, batch or not) with the scheduled run, the part of the
work (extract, write, translate, renewal, revival) and the title it was for, in
`usage.jsonl` in the plugin's configuration folder (about 13 months are kept). The
dashboard page turns it into estimates: this month, the last run of each task,
cost per title and the most expensive titles. Calls outside scheduled runs, such as
`POST .../Generate`, count under "Outside scheduled runs". Batch results count in
the run that collects them.

Each renewal web check is also noted in `renewal/searches.jsonl` (the newest few
thousand): the kind of check (`check` for an unconfirmed next season, `details` for
a season TMDB confirmed), each search's query, how many results it returned and how
many of the answer's sources it found first, the outcome, and `decidedAt`, the search
after which the sources found so far already gave that outcome. A check with
`used` 3 and `decidedAt` 1 could have stopped after one search. For a summary:

```
grep -o '"used":[0-9]*,"decidedAt":[0-9]*' searches.jsonl | sort | uniq -c
```

Prices come from [`prices.json`](prices.json) in this repository, which the plugin
fetches about once a day; the copy built into each version is the fallback. Prices
are looked up by the model id Claude reports. A model without a price shows as
"price unknown" and is left out of the totals rather than guessed. `prices.json` only
ever gets new fields, so older plugin versions keep reading it.

To price a model the plugin doesn't know yet, put your own prices in the plugin's XML
config (`plugins/configurations/Jellyfin.Plugin.MediaInsights.xml` in Jellyfin's data
folder), in the `prices.json` format, US dollars per million tokens. Stop Jellyfin
first, or it may write the file back over your edit:

```xml
<PriceOverrides>{"models": {"claude-example-model": {"input": 2, "output": 10}}}</PriceOverrides>
```

Your prices go on top of the others, and the Costs section on the Overview tab says
when they are in use. Invalid JSON is ignored.

**Monthly cost cap** (US$10 by default, 0 turns it off) stops scheduled runs once this month's
estimate reaches the cap. A run can go over by the call that crosses it, and calls
with an unknown price don't count towards it.

Titles without insights always go first in a run. Rewrites (titles from an older format,
parts whose rule changed, translations and plots for written titles) only use the slots
new titles leave, and stop at 80 % of the cap, so the last 20 % is kept for new titles.

## Jellyfin web UI

Under **Where insights are shown**, the **Jellyfin web UI** list has rows for (all on by
default): renewal status for shows, the consensus summary (with the mood line, heads-up and
awards) and trivia. While any of them is on, the plugin adds a small script to the Jellyfin web client that
shows those parts under the overview on film and show pages. Awards show as their
own line after the heads-up, or as the last trivia item (setting **Where awards show**).
On show pages (and their seasons and episodes) the renewal status `line` is
shown after the external links, in the page's language, when there is one.
A fourth row, **Library connections on person pages** (on by default while library connections
are on), adds rows of chips under a person's overview: "Often acts with" (co-star groups),
"Often directs", "Directed by" (director teams) and "Keeps coming back in" (collections). Clicking a chip
shows a line with links to the people, the film series' collection and the shared films. The headings
come in the page's language from `?language=` on the connections request (`uiText`), written with
the other interface words.
This needs the [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation)
plugin. Without it the web UI switches are greyed out. Reload the web page after
changing it.

## Settings

The plugin has one page, in the dashboard menu as **Media Insights**, with two
tabs: **Overview** (status, statistics and costs) and
**Settings**. The Settings button on the plugin's entry under Dashboard >
Plugins opens the Settings tab (as does `&tab=settings` in the page's address).

The Settings tab follows the two scheduled tasks: general settings (Claude and
costs, data source keys, translations), then writing insights, then checking
renewals, then library connections (no Claude), then what the web UI shows. Settings that only matter under another one
are hidden until it is on. Under each task header the page shows when the task
runs, with a link to change that under Dashboard > Scheduled Tasks.

Under **Generate insights for**, each insight type (consensus, mood line, heads-up,
trivia, awards, plot summaries) has its own switch, all on by default. Turning off
the consensus, mood line or heads-up only hides it from the API and the web UI: it is
still written in the same Claude call (and kept in the .nfo), so turning it back on
brings it back at once. Trivia, awards and plots are not fetched while off.

Consensus headlines can be turned off one by one; the stored texts keep them, so
turning one back on brings it back. With **Add the headline as a tag** on
(off by default), each title with a headline gets its ID among its tags
and a `<tag>` in the .nfo (a combined headline also gets the IDs of both headlines
it combines: `Overlooked` adds `Underseen` and `Cut-short`, `Flop-to-cult` adds
`Reappraised` and `Cult`), so collection plugins can build on it; the plugin only
ever removes a tag it added itself (kept in `headline-tags.json`). Each type's **Advanced settings** has an optional title (for the consensus and trivia, the
section title): left empty, the default is shown in each language's own word; your own text is
shown as written in every language. **Max trivia items per title** (default 3) caps the
trivia; lowering it applies at once, raising it to titles written afterwards.

Some values are fixed rather than settings: little-known titles are retried after
30 days (the Overview tab has **Retry unknown titles now**), texts from older
versions are always rewritten in leftover slots (when only one text's rule changes,
such as the mood line in 1.16.0.0, only that text is rewritten, one short call per
title, and the Overview lists it as "mood line to update"), current prices are always fetched,
and the renewal check uses Haiku for its web step, checks shows whose last episode
aired within 12 months and waits 14 days (doubling) between web searches. Their old
keys stay in the saved config but are no longer read. The trivia ranking weights
and a DeepL key can still be set in the plugin's XML config.

## Build

GitHub builds the zip on every push to `main` (Actions → Build → the
`MediaInsights` artifact). Pushing a tag such as `v1.0.1` also publishes a
release with the zip attached.

Locally, with the .NET 10 SDK:

```sh
./package.sh                                   # dist/MediaInsights_<version>_jellyfin-12.zip
dotnet run --project tests/MediaInsights.Tests  # self-checks
```

### Releasing a version

Raise the number in `VERSION` (four parts, e.g. `1.0.1.0`) in the commit that
should ship, with a commit message that says what changed. When it reaches
`main`, GitHub builds the zip, publishes release `v1.0.1.0` and adds it to
`manifest.json`; the commit message becomes the changelog Jellyfin shows.

Prices need no release: edit `prices.json` on `main` (commit message with
`[skip release]`) and plugins pick it up within a day. Check the figures against
Anthropic's [pricing page](https://platform.claude.com/docs/en/about-claude/pricing),
and only add fields, never rename or remove them.

## License

GPLv3, see [LICENSE](LICENSE).
