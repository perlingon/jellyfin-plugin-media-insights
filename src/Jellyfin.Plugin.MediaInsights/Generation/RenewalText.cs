using System.Globalization;

namespace Jellyfin.Plugin.MediaInsights.Generation;

/// <summary>
/// The fixed wording of the renewal line per language, with dates in the language's own
/// format. Nothing here is machine-translated at run time; titles are never translated.
/// </summary>
public static class RenewalText
{
    /// <summary>
    /// One language's phrases. {0} is a season number, a date or a year. Month names are
    /// built in (no dependence on the server's culture data); dates use {d}, {m}, {month},
    /// {mon} (English short month) and {y}.
    /// </summary>
    public sealed record Phrases(
        string MonthNames,
        string DayFormat,
        string MonthFormat,
        string SeasonConfirmed,
        string NewSeasonConfirmed,
        string FinalSeasonConfirmed,
        string CancelledAfter,
        string Cancelled,
        string NotConfirmed,
        string NextNotConfirmed,
        string RevivalConfirmed,
        string PremieresDay,
        string PremieresMonth,
        string PremieresYear,
        string Estimated,
        string InDevelopment,
        string Writing,
        string Filming,
        string FilmingYear,
        string PostProduction,
        string Wrapped);

    public static readonly Dictionary<string, Phrases> Languages = new()
    {
        ["en"] = new("January February March April May June July August September October November December", "{d} {mon} {y}", "{month} {y}",
            "Season {0} confirmed", "New season confirmed", "Final season confirmed", "Cancelled after season {0}", "Cancelled",
            "Season {0} not yet confirmed", "Next season not yet confirmed", "Revival confirmed",
            "Premieres {0}", "Premieres {0}", "Premieres {0}", "Estimated {0}",
            "In development", "Writing", "Filming", "Filming {0}", "In post-production", "Filming wrapped"),
        ["sv"] = new("januari februari mars april maj juni juli augusti september oktober november december", "{d} {month} {y}", "{month} {y}",
            "Säsong {0} bekräftad", "Ny säsong bekräftad", "Sista säsongen bekräftad", "Nedlagd efter säsong {0}", "Nedlagd",
            "Säsong {0} ännu inte bekräftad", "Nästa säsong ännu inte bekräftad", "Återkomst bekräftad",
            "Premiär {0}", "Premiär {0}", "Premiär {0}", "Beräknad premiär {0}",
            "Under utveckling", "Manus skrivs", "Inspelning pågår", "Inspelning {0}", "Efterproduktion", "Inspelningen klar"),
        ["da"] = new("januar februar marts april maj juni juli august september oktober november december", "{d}. {month} {y}", "{month} {y}",
            "Sæson {0} bekræftet", "Ny sæson bekræftet", "Sidste sæson bekræftet", "Aflyst efter sæson {0}", "Aflyst",
            "Sæson {0} endnu ikke bekræftet", "Næste sæson endnu ikke bekræftet", "Comeback bekræftet",
            "Premiere {0}", "Premiere {0}", "Premiere {0}", "Forventet premiere {0}",
            "Under udvikling", "Manuskriptet skrives", "Optagelser i gang", "Optagelser {0}", "Efterproduktion", "Optagelserne er færdige"),
        ["nb"] = new("januar februar mars april mai juni juli august september oktober november desember", "{d}. {month} {y}", "{month} {y}",
            "Sesong {0} bekreftet", "Ny sesong bekreftet", "Siste sesong bekreftet", "Kansellert etter sesong {0}", "Kansellert",
            "Sesong {0} ikke bekreftet ennå", "Neste sesong ikke bekreftet ennå", "Comeback bekreftet",
            "Premiere {0}", "Premiere {0}", "Premiere {0}", "Forventet premiere {0}",
            "Under utvikling", "Manus skrives", "Innspilling pågår", "Innspilling {0}", "Etterarbeid", "Innspillingen er ferdig"),
        ["fi"] = new("", "{d}.{m}.{y}", "{m}/{y}",
            "Kausi {0} vahvistettu", "Uusi kausi vahvistettu", "Viimeinen kausi vahvistettu", "Lopetettu kauden {0} jälkeen", "Lopetettu",
            "Kautta {0} ei ole vielä vahvistettu", "Seuraavaa kautta ei ole vielä vahvistettu", "Paluu vahvistettu",
            "Ensi-ilta {0}", "Ensi-ilta {0}", "Ensi-ilta {0}", "Arvioitu ensi-ilta {0}",
            "Kehitteillä", "Käsikirjoitusvaiheessa", "Kuvaukset käynnissä", "Kuvaukset {0}", "Jälkituotannossa", "Kuvaukset valmiit"),
        ["de"] = new("Januar Februar März April Mai Juni Juli August September Oktober November Dezember", "{d}. {month} {y}", "{month} {y}",
            "Staffel {0} bestätigt", "Neue Staffel bestätigt", "Finale Staffel bestätigt", "Nach Staffel {0} abgesetzt", "Abgesetzt",
            "Staffel {0} noch nicht bestätigt", "Nächste Staffel noch nicht bestätigt", "Rückkehr bestätigt",
            "Start am {0}", "Start im {0}", "Start {0}", "Voraussichtlich {0}",
            "In Entwicklung", "Drehbuch in Arbeit", "Dreharbeiten laufen", "Dreharbeiten {0}", "In der Postproduktion", "Abgedreht"),
        ["nl"] = new("januari februari maart april mei juni juli augustus september oktober november december", "{d} {month} {y}", "{month} {y}",
            "Seizoen {0} bevestigd", "Nieuw seizoen bevestigd", "Laatste seizoen bevestigd", "Geschrapt na seizoen {0}", "Geschrapt",
            "Seizoen {0} nog niet bevestigd", "Volgend seizoen nog niet bevestigd", "Terugkeer bevestigd",
            "Première {0}", "Première {0}", "Première {0}", "Verwacht {0}",
            "In ontwikkeling", "Scenario in de maak", "Opnames bezig", "Opnames {0}", "In postproductie", "Opnames afgerond"),
        ["fr"] = new("janvier février mars avril mai juin juillet août septembre octobre novembre décembre", "{d} {month} {y}", "{month} {y}",
            "Saison {0} confirmée", "Nouvelle saison confirmée", "Dernière saison confirmée", "Annulée après la saison {0}", "Annulée",
            "Saison {0} pas encore confirmée", "Prochaine saison pas encore confirmée", "Retour confirmé",
            "Diffusion le {0}", "Diffusion en {0}", "Diffusion en {0}", "Prévue en {0}",
            "En développement", "En cours d'écriture", "Tournage en cours", "Tournage en {0}", "En postproduction", "Tournage terminé"),
        ["es"] = new("enero febrero marzo abril mayo junio julio agosto septiembre octubre noviembre diciembre", "{d} de {month} de {y}", "{month} de {y}",
            "Temporada {0} confirmada", "Nueva temporada confirmada", "Última temporada confirmada", "Cancelada tras la temporada {0}", "Cancelada",
            "Temporada {0} aún sin confirmar", "Próxima temporada aún sin confirmar", "Regreso confirmado",
            "Estreno el {0}", "Estreno en {0}", "Estreno en {0}", "Prevista para {0}",
            "En desarrollo", "En fase de guion", "En rodaje", "Rodaje en {0}", "En posproducción", "Rodaje terminado"),
        ["it"] = new("gennaio febbraio marzo aprile maggio giugno luglio agosto settembre ottobre novembre dicembre", "{d} {month} {y}", "{month} {y}",
            "Stagione {0} confermata", "Nuova stagione confermata", "Ultima stagione confermata", "Cancellata dopo la stagione {0}", "Cancellata",
            "Stagione {0} non ancora confermata", "Prossima stagione non ancora confermata", "Ritorno confermato",
            "Debutto il {0}", "Debutto a {0}", "Debutto nel {0}", "Prevista per {0}",
            "In sviluppo", "In fase di scrittura", "Riprese in corso", "Riprese nel {0}", "In post-produzione", "Riprese concluse"),
        ["pt"] = new("janeiro fevereiro março abril maio junho julho agosto setembro outubro novembro dezembro", "{d} de {month} de {y}", "{month} de {y}",
            "Temporada {0} confirmada", "Nova temporada confirmada", "Última temporada confirmada", "Cancelada após a temporada {0}", "Cancelada",
            "Temporada {0} ainda não confirmada", "Próxima temporada ainda não confirmada", "Retorno confirmado",
            "Estreia em {0}", "Estreia em {0}", "Estreia em {0}", "Prevista para {0}",
            "Em desenvolvimento", "Em fase de roteiro", "Em gravação", "Gravações em {0}", "Em pós-produção", "Gravações concluídas"),
    };

    /// <summary>The table key for a wanted language ("sv-SE" → "sv", "no"/"nn" → "nb"); "en" when there is none.</summary>
    public static string Resolve(string? wanted)
    {
        var main = (wanted ?? string.Empty).Trim().ToLowerInvariant().Replace('_', '-').Split('-')[0];
        if (main is "no" or "nn")
        {
            main = "nb";
        }

        return Languages.ContainsKey(main) ? main : "en";
    }

    /// <summary>Production status as a short phrase: stage plus year for filming.</summary>
    public static string? Production(string? stage, int? year, string lang)
    {
        var p = Languages[Resolve(lang)];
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

    private static string FormatDate(Phrases p, string format, DateTime date)
    {
        var names = p.MonthNames.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var name = names.Length == 12 ? names[date.Month - 1] : date.Month.ToString(CultureInfo.InvariantCulture);
        return format
            .Replace("{d}", date.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{m}", date.Month.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{month}", name, StringComparison.Ordinal)
            .Replace("{mon}", name.Length > 3 ? name[..3] : name, StringComparison.Ordinal)
            .Replace("{y}", date.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    internal static string? Premiere(string? premiere, string? level, string lang)
    {
        if (string.IsNullOrEmpty(premiere))
        {
            return null;
        }

        var p = Languages[Resolve(lang)];
        var inv = CultureInfo.InvariantCulture;
        string text;
        string template;
        if (DateTime.TryParseExact(premiere, "yyyy-MM-dd", inv, DateTimeStyles.None, out var day))
        {
            text = FormatDate(p, p.DayFormat, day);
            template = p.PremieresDay;
        }
        else if (DateTime.TryParseExact(premiere, "yyyy-MM", inv, DateTimeStyles.None, out var month))
        {
            text = FormatDate(p, p.MonthFormat, month);
            template = p.PremieresMonth;
        }
        else
        {
            text = premiere;
            template = p.PremieresYear;
        }

        return string.Format(inv, level == "estimated" ? p.Estimated : template, text);
    }
}
