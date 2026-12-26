namespace ProjectManagement.Services.SearchV2.Query;

/// <summary>
/// The short forms PRISM's records are written with ("Trg Sml", "Arty", "Tk"), so a search
/// finds a record whichever form was typed and whichever form was written.
/// Sources: Staff Duties in the Field, Appendix C; Joint Services Staff Duties 2025, Vol II,
/// Chapter 8; and the office's own use. The list is approved by the owner: add a word only
/// when records use it, because every entry widens a search.
/// </summary>
public static class SearchShortForms
{
    private sealed record Entry(string[] Shorts, string[] Meanings, string[] OtherMeanings, bool Countable);

    private static readonly Entry[] Entries =
    [
        // Training and simulators
        Word("sml", "simulator"),
        Mass("trg", "training"),
        Word("demo", "demonstration"),
        Mass("prac", "practice"),
        Word("instr", "instructor"),
        Mass("dvg", "driving"),
        Mass("fg", "firing"),

        // Arms and people
        Mass("arty", "artillery"),
        Mass("inf", "infantry"),
        Mass("armd", "armoured"),
        Word("engr", "engineer"),
        Mass("mech", "mechanical", "mechanised"),
        Word("offr", "officer"),
        Word("opr", "operator"),
        Mass("pers", "personnel"),
        Word("comdt", "commandant"),
        Word("cdr", "commander"),

        // Weapons and vehicles
        Word("tk", "tank"),
        Word("veh", "vehicle"),
        Word("wpn", "weapon"),
        Word("msl", "missile"),
        Word("mor", "mortar"),
        Word("rif", "rifle"),
        Mass("amn", "ammunition"),
        Word("gren", "grenade"),
        Word("fz", "fuze"),
        Word("mg", "machine gun"),
        Word("mmg", "medium machine gun"),
        Word("atgm", "anti tank guided missile"),
        Word("icv", "infantry combat vehicle"),
        Word("arv", "armoured recovery vehicle"),
        Word("lrv", "light recovery vehicle"),
        Word("hmv", "high mobility vehicle"),
        Word("blt", "bridge laying tank"),
        Word("heptr", "helicopter"),
        Word("uav", "unmanned aerial vehicle"),
        Word("rpa", "remotely piloted aircraft"),
        Word("ied", "improvised explosive device"),

        // Technical
        Word("br", "bridge"),
        Word("tgt", "target"),
        Mass("obsn", "observation"),
        Mass("svl", "surveillance"),
        Mass("recce", "reconnaissance"),
        Word("comn", "communication"),
        Word("rdr", "radar"),
        Word("sys", "system"),
        Mass("eqpt", "equipment"),
        Mass("comb", "combat"),
        Mass("med", "medical"),
        Mass("devp", "development"),
        Mass("maint", "maintenance"),
        Mass("navig", "navigation"),
        Mass("tech", "technical"),
        Mass("mfr", "manufacture"),
        Mass("trn", "terrain"),
        Mass("vr", "virtual reality"),
        Word("nvd", "night vision device"),
        Word("bfsr", "battlefield surveillance radar"),
        Word("lrf", "laser range finder"),
        Word("gis", "geographical information system"),
        Word("haa", "high altitude area"),

        // General
        Word("vis", "visit"),
        Mass("hq", "headquarters", "headquarter"),
        Word("wksp", "workshop"),
        Word("bde", "brigade"),
        Word("div", "division"),
        Word("regt", "regiment"),
        Word("sop", "standard operating procedure"),
        Mass("mou", "memorandum of understanding"),
        Mass("high tech", "hi tech"),

        // Procurement
        Mass("arpp", "annual revenue procurement plan"),
        Mass("aon", "acceptance of necessity", "approval of necessity"),
        Mass("tec", "technical evaluation committee", "tender evaluation committee"),
        Mass("pnc", "price negotiation committee"),
        Mass("atp", "acceptance test procedure"),
        Mass("rfp", "request for proposal"),
        Mass("rfi", "request for information"),
        Word("qr", "qualitative requirement"),
        Word("oem", "original equipment manufacturer"),

        // Two meanings: the office's first, then the staff-duties one. The short form searches
        // both; a full meaning searches only itself (see ToRules).
        TwoMeanings("ar", ["augmented reality"], ["army rules"]),
        TwoMeanings("sow", ["scope of work"], ["standing orders for war"]),
        TwoMeanings("tot", ["transfer of technology"], ["time on target", "time over target"]),
        TwoMeanings("soc", ["statement of case"], ["security operation centre", "sector operations centre"]),
        TwoMeanings("ai", ["artificial intelligence"], ["army instruction"]),
        TwoMeanings("cfa", ["competent financial authority"], ["converter field artillery"])
    ];

    public static IReadOnlyList<SearchAliasRule> Rules { get; } = Entries.SelectMany(ToRules).ToArray();

    private static readonly HashSet<string> Terms = Rules.Select(rule => rule.NormalizedAlias).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsKnown(string word) => Terms.Contains(word);

    /// <summary>
    /// The full words, for spelling help: titles say "Tk" and "Arty", so "tank" and "artillery"
    /// are often in no title to correct a typing mistake to.
    /// </summary>
    public static IReadOnlyList<string> FullWords { get; } = Entries
        .SelectMany(entry => entry.Meanings)
        .Where(word => word.Length >= 4 && word.All(char.IsLetter))
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    private static Entry Word(string shortForm, params string[] meanings) => new([shortForm], meanings, [], true);

    /// <summary>A word with no plural in use (training, artillery), or a phrase whose last word is not the plural.</summary>
    private static Entry Mass(string shortForm, params string[] meanings) => new([shortForm], meanings, [], false);

    private static Entry TwoMeanings(string shortForm, string[] office, string[] other) => new([shortForm], office, other, false);

    private static IEnumerable<SearchAliasRule> ToRules(Entry entry)
    {
        // Body text is matched word for word here (no stemming), so plurals are listed.
        var shorts = WithPlurals(entry.Shorts, entry.Countable);
        var meanings = WithPlurals(entry.Meanings, entry.Countable);
        var same = shorts.Concat(meanings).ToArray();

        foreach (var from in same)
        {
            foreach (var to in same)
            {
                if (from == to) continue;
                // "augmented reality" also finds "AR", but not where the record says AR is Army Rules.
                yield return new SearchAliasRule(from, from, to)
                {
                    Unless = meanings.Contains(from) && shorts.Contains(to) ? entry.OtherMeanings : []
                };
            }

            if (!shorts.Contains(from)) continue;
            // One way only. In PRISM "AR" and "ToT" nearly always have the office's meaning: were
            // "army rules" to find "AR" as well, it would list every augmented reality project.
            foreach (var other in entry.OtherMeanings) yield return new SearchAliasRule(from, from, other);
        }
    }

    private static string[] WithPlurals(string[] forms, bool countable) => countable
        ? forms.Concat(forms.Select(form => form + "s")).ToArray()
        : forms;
}
