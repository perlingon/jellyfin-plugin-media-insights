using System.Text.RegularExpressions;
using Jellyfin.Plugin.MediaInsights.Configuration;

namespace Jellyfin.Plugin.MediaInsights.Generation;

public class TriviaItem
{
    public string Text { get; set; } = string.Empty;

    /// <summary>What the trivia is about; one of <see cref="Trivia.Kinds"/>.</summary>
    public string? Kind { get; set; }

    public double Score { get; set; }

    public bool AboutDirector { get; set; }

    public bool DirectorAlsoActs { get; set; }

    public string? ProminentPerson { get; set; }
}

/// <summary>Ranking trivia candidates before Claude picks the final ones.</summary>
public static partial class Trivia
{
    /// <summary>
    /// What a trivia is about. Every candidate is sorted into one of these;
    /// the configured boost says how much that kind is worth.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>
    {
        ["hidden_detail"] = "a hidden detail or easter egg you can look for yourself on the next watch (like the hidden drawings in Disney films)",
        ["theme"] = "says something about what the film is about, its themes or its world",
        ["on_screen"] = "something you see or hear in the film: a line, a costume, a design, a location, music",
        ["craft"] = "how something in the film was made: effects, sound, makeup, sets, camera, stunts",
        ["production"] = "a behind-the-scenes story from making the film",
        ["franchise"] = "lore or links to other films or episodes in the same franchise",
        ["off_screen"] = "outside the film: release, box office, marketing, awards, casting rumours, private lives",
    };

    [GeneratedRegex(@"[.!?](?=\s+[A-Z""'(]|\s*$)")]
    private static partial Regex SentenceEndRegex();

    [GeneratedRegex(@"(^|[\s.])[A-Z]\.$")]
    private static partial Regex InitialRegex();

    public static int WordCount(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>Up to the first . ! or ? that ends a sentence (not initials like "J.J.").</summary>
    public static string FirstSentence(string text)
    {
        foreach (Match m in SentenceEndRegex().Matches(text))
        {
            var before = text[..(m.Index + 1)];
            if (InitialRegex().IsMatch(before))
            {
                continue;
            }

            return before;
        }

        return text;
    }

    public static bool Mentions(string text, string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var parts = words.Length > 1 ? new[] { name, words[^1] } : new[] { name };
        return parts.Any(p => Regex.IsMatch(text, $@"\b{Regex.Escape(p)}\b"));
    }

    /// <summary>Rule: refer to cast members by surname only ("Austin Butler" -> "Butler").</summary>
    public static string ShortenCastNames(string text, IEnumerable<string> cast)
    {
        foreach (var name in cast.OrderByDescending(n => n.Length))
        {
            var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 1)
            {
                text = Regex.Replace(text, $@"\b{Regex.Escape(name)}\b", words[^1]);
            }
        }

        return text;
    }

    /// <summary>
    /// People who come up again and again in the trivia (the composer on Dune).
    /// Their story is part of the film's story, so trivia about them gets a boost.
    /// </summary>
    public static List<string> ProminentPeople(IReadOnlyList<TriviaItem> items, IEnumerable<string> names, PluginConfiguration cfg)
    {
        if (items.Count == 0)
        {
            return new();
        }

        var need = Math.Max(cfg.TriviaProminentMin, cfg.TriviaProminentShare * items.Count);
        return names.Distinct()
            .Select(n => (Name: n, Count: items.Count(it => Mentions(it.Text, n))))
            .Where(x => x.Count >= need)
            .OrderByDescending(x => x.Count)
            .Take(3)
            .Select(x => x.Name)
            .ToList();
    }

    /// <summary>
    /// Code-side selection rules; Claude picks the final few (TriviaMaxItems) from these.
    /// Scored by kind; director trivia is flagged for Claude to judge; cast by
    /// surname; long items dropped; the article order breaks ties.
    /// </summary>
    public static List<TriviaItem> Select(
        IReadOnlyList<TriviaItem> items,
        PluginConfiguration cfg,
        IReadOnlyCollection<string> directors,
        IReadOnlyCollection<string> cast,
        IReadOnlyCollection<string> crew)
    {
        var prominent = ProminentPeople(items, cast.Concat(crew), cfg).Where(p => !directors.Contains(p)).ToList();
        var output = new List<TriviaItem>();
        foreach (var it in items)
        {
            var first = FirstSentence(it.Text);
            var aboutDirector = directors.Any(d => Mentions(first, d));
            var text = ShortenCastNames(it.Text, cast);
            if (WordCount(text) > cfg.TriviaMaxSourceWords)
            {
                continue;
            }

            var score = cfg.KindBoost(it.Kind);
            var about = prominent.FirstOrDefault(p => Mentions(first, p));
            if (about is not null)
            {
                score *= cfg.TriviaProminentBoost;
            }

            output.Add(new TriviaItem
            {
                Text = text,
                Kind = it.Kind,
                Score = score,
                AboutDirector = aboutDirector,
                DirectorAlsoActs = aboutDirector && directors.Any(cast.Contains),
                ProminentPerson = about,
            });
        }

        // OrderByDescending is stable, so equal scores keep the article's order.
        return output.OrderByDescending(t => t.Score).Take(cfg.TriviaCandidates).ToList();
    }

    /// <summary>Hard rules on Claude's rewritten trivia.</summary>
    public static List<string> CheckFinal(IEnumerable<string> trivia, PluginConfiguration cfg) =>
        trivia.Select(t => t.Trim())
            .Where(t => t.Length > 0 && WordCount(t) <= cfg.TriviaMaxWords)
            .Take(cfg.TriviaLimit())
            .ToList();
}
