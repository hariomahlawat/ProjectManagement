using System;
using System.Collections.Generic;
using System.Linq;

namespace ProjectManagement.Areas.ProjectOfficeReports.Domain;

/// <summary>
/// The category a rank belongs to: the one rule behind the roster's category box
/// (docs/ux/training.md, "Ranks"). A rank that is not listed has no answer, so it is never
/// changed or questioned; the person recording the training chooses.
/// </summary>
public static class TrainingRanks
{
    /// <summary>By <see cref="Key"/>: letters only, lower case ("Nb/Ris" and "NB RIS" are "nbris").</summary>
    public static IReadOnlyDictionary<string, TrainingCategory> Categories { get; } = Build();

    public static TrainingCategory? CategoryOf(string? rank)
        => Categories.TryGetValue(Key(rank), out var category) ? category : null;

    // A trade or arm in brackets is not part of the rank: "Sub (AIG)" is a Sub. manage.js has the same rule.
    public static string Key(string? rank)
    {
        var text = rank ?? string.Empty;
        var bracket = text.IndexOf('(');
        return new string((bracket >= 0 ? text[..bracket] : text).Where(char.IsLetter).ToArray()).ToLowerInvariant();
    }

    private static Dictionary<string, TrainingCategory> Build()
    {
        var categories = new Dictionary<string, TrainingCategory>(StringComparer.Ordinal);
        Add(TrainingCategory.Officer,
            "lt", "lieutenant", "capt", "captain", "maj", "major", "ltcol", "lieutenantcolonel", "col", "colonel",
            "brig", "brigadier", "majgen", "majorgeneral", "ltgen", "lieutenantgeneral", "gen", "general");
        Add(TrainingCategory.JuniorCommissionedOfficer,
            "jco", "nbsub", "naibsubedar", "sub", "subedar", "submaj", "subedarmajor",
            "nbris", "naibrisaldar", "ris", "risaldar", "rismaj", "risaldarmajor");
        Add(TrainingCategory.OtherRank,
            "or", "sep", "sepoy", "lnk", "lancenaik", "nk", "naik", "lhav", "lancehavildar", "hav", "havildar",
            "chm", "cqmh", "bhm", "bqmh", "rhm", "rqmh", "swr", "sowar", "ldfr", "lancedafadar", "dfr", "dafadar",
            "gnr", "gunner", "spr", "sapper", "sigmn", "signalman", "rfn", "rifleman", "gdr", "grenadier",
            "gdsm", "guardsman", "ptr", "paratrooper", "cfn", "craftsman");
        return categories;

        void Add(TrainingCategory category, params string[] ranks)
        {
            foreach (var rank in ranks)
            {
                categories.Add(rank, category);
            }
        }
    }
}
