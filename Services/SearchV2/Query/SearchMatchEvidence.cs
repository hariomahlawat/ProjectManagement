using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ProjectManagement.Services.SearchV2.Query;

/// <summary>
/// Builds concise, user-facing evidence for why a result matched. Evidence is based on
/// coverage of the complete normalized query, not on the first field containing any one
/// token. Search/ranking channels remain diagnostic-only implementation details.
/// </summary>
public static partial class SearchMatchEvidenceResolver
{
    public static string? Resolve(
        NormalizedSearchQuery query,
        string? title,
        string? structuredText,
        string? narrativeText,
        string? metadataJson,
        string entityType,
        string channels,
        IReadOnlyDictionary<string, string>? stems = null)
    {
        if (string.IsNullOrWhiteSpace(query.Exact)) return null;

        if (ContainsChannel(channels, "exact_identifier") || ContainsChannel(channels, "identifier_prefix") || ContainsChannel(channels, "identifier_number"))
        {
            return "Identifier";
        }

        // A configured title-phrase alias represents the complete query concept even when
        // the literal tokens differ (for example HIGH TECH ↔ HI TECH).
        if (ContainsChannel(channels, "alias_title_phrase") || ContainsChannel(channels, "alias_title_tokens")) return "Title";

        var terms = QueryTerms(query.Exact);
        if (terms.Length == 0) return null;

        var fields = new List<FieldCoverage>();
        AddField(fields, "Title", title, terms,
            allowPrefix: ContainsChannel(channels, "title_token_prefix") || ContainsChannel(channels, "title_prefix"));

        // Details and body text are matched by English stem as well ("accepted" for
        // "acceptance"), so a word counts there when it starts with the typed word's stem.
        AddMetadataFields(fields, metadataJson, terms, stems);
        AddField(fields, "structured details", structuredText, terms, allowPrefix: false, stems);
        AddField(fields, NarrativeLabel(entityType), narrativeText, terms, allowPrefix: false, stems);

        // Prefer one authoritative field that explains the complete query.
        var single = fields.FirstOrDefault(field => field.CoveredTerms.Count == terms.Length);
        if (single is not null) return single.Label;

        var remaining = new HashSet<string>(terms, StringComparer.OrdinalIgnoreCase);
        var selected = new List<string>();
        foreach (var field in fields)
        {
            var contributes = field.CoveredTerms.Any(remaining.Contains);
            if (!contributes) continue;

            selected.Add(field.Label);
            foreach (var term in field.CoveredTerms) remaining.Remove(term);
            if (remaining.Count == 0) break;
        }

        if (remaining.Count == 0 && selected.Count > 0)
        {
            return string.Join(" + ", selected.Distinct(StringComparer.OrdinalIgnoreCase));
        }

        if (ContainsChannel(channels, "alias") || ContainsChannel(channels, "alias_prefix") || ContainsChannel(channels, "alias_fts") || ContainsChannel(channels, "alias_english_fts"))
        {
            return "related terminology";
        }

        if (ContainsChannel(channels, "name")) return "Name";
        if (ContainsChannel(channels, "title_fuzzy")) return "similar title";
        if (ContainsChannel(channels, "fuzzy")) return "similar terminology";
        return fields.FirstOrDefault(field => field.CoveredTerms.Count > 0)?.Label;
    }

    private static void AddMetadataFields(List<FieldCoverage> fields, string? metadataJson, IReadOnlyList<string> terms, IReadOnlyDictionary<string, string>? stems)
    {
        if (string.IsNullOrWhiteSpace(metadataJson)) return;
        try
        {
            using var document = JsonDocument.Parse(metadataJson);
            if (!document.RootElement.TryGetProperty("matchFields", out var matchFields)
                || matchFields.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var property in matchFields.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String) continue;
                AddField(fields, Humanize(property.Name), property.Value.GetString(), terms, allowPrefix: false, stems);
            }
        }
        catch (JsonException)
        {
            // Search metadata is display enrichment. Malformed legacy JSON must never make
            // otherwise valid search results fail.
        }
    }

    private static void AddField(
        List<FieldCoverage> fields,
        string label,
        string? value,
        IReadOnlyList<string> terms,
        bool allowPrefix,
        IReadOnlyDictionary<string, string>? stems = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var words = WordRegex().Matches(Normalize(value))
            .Select(match => match.Value)
            .Where(word => word.Length > 0)
            .ToArray();

        string? StemOf(string term) =>
            stems is not null && stems.TryGetValue(term, out var stem) && stem.Length >= 3 ? stem : null;

        var covered = terms
            .Where(term => words.Any(word => string.Equals(word, term, StringComparison.OrdinalIgnoreCase)
                                             || (allowPrefix && word.StartsWith(term, StringComparison.OrdinalIgnoreCase))
                                             || (StemOf(term) is { } stem && IsInflectionOf(word, stem))))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (covered.Length > 0) fields.Add(new FieldCoverage(label, covered));
    }

    private static bool IsInflectionOf(string word, string stem) => SearchInflections.IsInflectionOf(word, stem);

    private static string[] QueryTerms(string exact) => WordRegex().Matches(exact)
        .Select(match => match.Value)
        .Where(term => term.Length >= 2)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static string Normalize(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value.ToLowerInvariant())
        {
            var category = char.GetUnicodeCategory(ch);
            builder.Append(ch == '_' || category == UnicodeCategory.DashPunctuation ? ' ' : ch);
        }
        return builder.ToString();
    }

    private static string NarrativeLabel(string entityType) => entityType is "ProjectDocument" or "DocRepoDocument"
        ? "document text"
        : string.Equals(entityType, "Project", StringComparison.OrdinalIgnoreCase)
            ? "Project Brief"
            : entityType == "ProjectRemarks"
                ? "Remarks"
                : "Description";

    // "projectBrief" reads "project Brief"; short forms (HoD, ToT) stay whole.
    private static string Humanize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Metadata";
        return CamelBoundaryRegex().Replace(value.Trim(), "$1 $2");
    }

    private static bool ContainsChannel(string channels, string channel) => (channels ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Any(value => string.Equals(value, channel, StringComparison.Ordinal));

    private sealed record FieldCoverage(string Label, IReadOnlyList<string> CoveredTerms);

    [GeneratedRegex("[\\p{L}\\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    [GeneratedRegex("([a-z0-9]{2})([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex CamelBoundaryRegex();
}

/// <summary>
/// Endings English stemming removes. A word counts as a stem's match only as the stem plus one
/// of these ("accepted", "reports", "acceptance" for accept, report), never as any word that
/// starts with it ("stationery" is not "stations"). Used by "Found in", the excerpt choice and
/// its highlights, so the three agree.
/// </summary>
internal static class SearchInflections
{
    private static readonly string[] Endings =
    {
        "", "s", "es", "ed", "d", "ing", "er", "ers", "ion", "ions", "ation", "ations",
        "ance", "ances", "ence", "ences", "ment", "ments", "al", "ally", "ly", "e", "ies", "ied", "y",
        "edly", "able", "ably", "ability", "ible", "ibly", "ity", "ities", "ive", "ively", "ness",
        "ize", "ized", "izes", "izing", "ise", "ised", "ises", "ising", "ism", "ist", "ists"
    };

    private static readonly string Alternation = string.Join('|', Endings.Where(ending => ending.Length > 0).OrderByDescending(ending => ending.Length));

    /// <summary>The endings as one regular-expression alternation (letters only), for SQL too.</summary>
    public static string RegexAlternation => Alternation;

    public static bool IsInflectionOf(string word, string stem) =>
        word.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
        && Endings.Contains(word[stem.Length..], StringComparer.OrdinalIgnoreCase);

    /// <summary>A regular expression for the stem and its inflections as whole words.</summary>
    public static string Pattern(string stem) =>
        $@"(?<![\p{{L}}\p{{N}}]){System.Text.RegularExpressions.Regex.Escape(stem)}(?:{Alternation})?(?![\p{{L}}\p{{N}}])";
}
