using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ProjectManagement.Data;

namespace ProjectManagement.Services.SearchV2.Query;

public sealed record SearchAliasRule(string Alias, string NormalizedAlias, string Expansion)
{
    /// <summary>The expansion does not count in a record that contains one of these phrases.</summary>
    public IReadOnlyList<string> Unless { get; init; } = Array.Empty<string>();
}

public interface ISearchAliasProvider
{
    Task<IReadOnlyList<SearchAliasRule>> GetActiveAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Runtime source of truth for PRISM search terminology. SearchAliases is deliberately
/// outside EF's authoritative domain model, so this provider reads it with a small,
/// bounded cache and fails open to literal search if the Search V2 schema is unavailable.
/// </summary>
public sealed class SearchAliasProvider : ISearchAliasProvider
{
    private const string CacheKey = "search-v2:active-aliases";

    // Product-owned terminology works even when the catalogue table is unavailable. The
    // table can still add entries at runtime.
    private static readonly IReadOnlyList<SearchAliasRule> BuiltInRules = SearchShortForms.Rules;

    private readonly ApplicationDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly ILogger<SearchAliasProvider> _logger;

    public SearchAliasProvider(ApplicationDbContext db, IMemoryCache cache, ILogger<SearchAliasProvider> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IReadOnlyList<SearchAliasRule>> GetActiveAsync(CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(CacheKey, out IReadOnlyList<SearchAliasRule>? cached) && cached is not null)
        {
            return cached;
        }

        try
        {
            await _db.Database.OpenConnectionAsync(cancellationToken);
            await using var command = _db.Database.GetDbConnection().CreateCommand();
            command.CommandText = """
                SELECT "Alias", "NormalizedAlias", "Expansion"
                FROM "SearchAliases"
                WHERE "IsActive"
                ORDER BY LENGTH("NormalizedAlias") DESC, "NormalizedAlias", "Expansion";
                """;

            var rows = new List<SearchAliasRule>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new SearchAliasRule(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }

            // Built-in rules first: they carry the two-meanings conditions a table row cannot.
            var result = BuiltInRules
                .Concat(rows)
                .Where(rule => !string.IsNullOrWhiteSpace(rule.NormalizedAlias) && !string.IsNullOrWhiteSpace(rule.Expansion))
                .DistinctBy(rule => $"{rule.NormalizedAlias}\u001f{rule.Expansion}", StringComparer.OrdinalIgnoreCase)
                .ToArray();
            _cache.Set(CacheKey, result, TimeSpan.FromMinutes(5));
            return result;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Search alias catalogue unavailable; built-in Search V2 terminology will be used.");
            return BuiltInRules;
        }
        finally
        {
            try { await _db.Database.CloseConnectionAsync(); } catch { }
        }
    }
}

public static class SearchAliasQueryExpander
{
    internal const int MaxTitlePhrases = 24;

    /// <summary>
    /// Finds the terminology in a query ("training simulator") and gives every way the same
    /// thing is written ("trg sml", "trg simulator", …). The typed query itself is never
    /// changed: its own matches rank first and stay independently explainable.
    /// </summary>
    public static ExpandedSearchQuery Expand(string exact, IReadOnlyList<SearchAliasRule> rules)
    {
        exact = NormalizeAlias(exact);
        var tokens = exact.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (catalogue, longest) = Catalogue(rules);
        var segments = Split(tokens, catalogue, longest, wholeAllowed: true);

        if (segments.All(segment => segment.Rules.Length == 0))
        {
            return new ExpandedSearchQuery(exact, string.Empty, Array.Empty<string>(), Array.Empty<string>());
        }

        var phrases = new List<string> { string.Empty };
        foreach (var segment in segments)
        {
            var options = PhraseOptions(segment);
            // Fewest changes first, so the cap drops the least likely spellings.
            phrases = options.SelectMany(option => phrases.Select(phrase => $"{phrase} {option}".Trim()))
                .Take(MaxTitlePhrases + 1)
                .ToList();
        }

        return new ExpandedSearchQuery(
            exact,
            TsQuery(segments, catalogue, longest),
            phrases
                .Where(phrase => !string.Equals(phrase, exact, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxTitlePhrases)
                .ToArray(),
            segments.SelectMany(segment => Expansions(segment, catalogue, longest)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
        {
            EndsWithKnownTerm = segments[^1].Rules.Length > 0,
            OtherMeaningTsQuery = OtherMeaning(segments, catalogue, longest)
        };
    }

    /// <summary>
    /// The titles to suggest while a query is being typed, as a tsquery with the other forms of
    /// its words. The last word may be unfinished: it also matches as a prefix, and from four
    /// letters it stands for the terms it begins ("artil" also finds "Arty"). Empty when no
    /// word has another form.
    /// </summary>
    public static SearchSuggestionQuery Suggest(string typed, IReadOnlyList<SearchAliasRule> rules)
    {
        var tokens = NormalizeAlias(typed).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return SearchSuggestionQuery.None;

        var (catalogue, longest) = Catalogue(rules);
        var segments = Split(tokens, catalogue, longest, wholeAllowed: true);
        var lastWord = tokens[^1];
        var begun = lastWord.Length < MinimumUnfinishedWordCharacters ? [] : Begun(lastWord, phrases: false);
        // A phrase being typed: "augmented real" is on its way to "augmented reality".
        var begunPhrases = Enumerable.Range(0, tokens.Length - 1)
            .Select(at => (At: at, Rules: Begun(string.Join(' ', tokens[at..]), phrases: true)))
            .Where(item => item.Rules.Length > 0)
            .ToArray();
        if (begun.Length == 0 && begunPhrases.Length == 0 && segments.All(segment => segment.Rules.Length == 0))
        {
            return SearchSuggestionQuery.None;
        }

        // The other forms of the finished words, then the last word: finished, begun or as typed.
        var last = segments[^1];
        var before = TsQuery(segments.Take(segments.Count - 1), catalogue, longest);
        var innerBefore = last.Words.Length == 1 ? string.Empty : Forms(last.Words[..^1]);
        var unfinished = begun
            .Select(RuleQuery)
            .Prepend(SearchQueryNormalizer.BuildPrefixTsQuery(lastWord))
            .Where(option => option.Length > 0)
            .Distinct(StringComparer.Ordinal);
        var options = begunPhrases
            .Select(item => And(Forms(tokens[..item.At]), $"({string.Join(" | ", item.Rules.Select(RuleQuery).Distinct(StringComparer.Ordinal))})"))
            .Prepend(And(before, $"({TsQuery([last], catalogue, longest)} | ({And(innerBefore, $"({string.Join(" | ", unfinished)})")}))"));
        return new SearchSuggestionQuery(
            string.Join(" | ", options.Select(option => $"({option})")),
            OtherMeaning(
                segments.Append(new Segment([lastWord], begun.Concat(begunPhrases.SelectMany(item => item.Rules)).ToArray())),
                catalogue,
                longest))
        {
            IsKnownTerm = segments.Count == 1 && last.Rules.Length > 0
        };

        SearchAliasRule[] Begun(string text, bool phrases) => catalogue
            .Where(item => item.Key.Length > text.Length
                           && item.Key.Contains(' ') == phrases
                           && item.Key.StartsWith(text, StringComparison.OrdinalIgnoreCase))
            .SelectMany(item => item.Value)
            .ToArray();

        string Forms(string[] words) => TsQuery(Split(words, catalogue, longest, wholeAllowed: true), catalogue, longest);

        static string And(string left, string right) => left.Length == 0 ? right : $"{left} & {right}";
    }

    /// <summary>Every word, each as typed or in its other form, as a tsquery.</summary>
    public static string AllWordsTsQuery(string[] words, IReadOnlyList<SearchAliasRule> rules)
    {
        var (catalogue, longest) = Catalogue(rules);
        return TsQuery(words.Select(word => new Segment([word], catalogue.GetValueOrDefault(word) ?? [])), catalogue, longest);
    }

    private const int MinimumUnfinishedWordCharacters = 4;

    private static (IReadOnlyDictionary<string, SearchAliasRule[]> Catalogue, int Longest) Catalogue(IReadOnlyList<SearchAliasRule> rules)
    {
        var catalogue = rules
            .Select(rule => (Key: NormalizeAlias(rule.NormalizedAlias), Rule: rule))
            .Where(item => item.Key.Length > 0 && CleanExpansion(item.Rule.Expansion).Length > 0)
            .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Rule).ToArray(), StringComparer.OrdinalIgnoreCase);
        return (catalogue, catalogue.Count == 0 ? 0 : catalogue.Keys.Max(key => key.Count(ch => ch == ' ') + 1));
    }

    private sealed record Segment(string[] Words, SearchAliasRule[] Rules)
    {
        public string Text => string.Join(' ', Words);
    }

    /// <summary>The words in order, with the longest known term at each position kept together.</summary>
    private static List<Segment> Split(
        string[] tokens,
        IReadOnlyDictionary<string, SearchAliasRule[]> catalogue,
        int longest,
        bool wholeAllowed)
    {
        var segments = new List<Segment>();
        for (var at = 0; at < tokens.Length;)
        {
            var taken = 1;
            var rules = Array.Empty<SearchAliasRule>();
            for (var length = Math.Min(longest, tokens.Length - at); length > 0; length--)
            {
                if (!wholeAllowed && length == tokens.Length) continue;
                if (!catalogue.TryGetValue(string.Join(' ', tokens, at, length), out var found)) continue;
                taken = length;
                rules = found;
                break;
            }

            segments.Add(new Segment(tokens[at..(at + taken)], rules));
            at += taken;
        }

        return segments;
    }

    /// <summary>A term's own words can be short forms too: "anti tank guided missile" is also "anti tk guided msl".</summary>
    private static List<Segment> Inner(Segment segment, IReadOnlyDictionary<string, SearchAliasRule[]> catalogue, int longest) =>
        Split(segment.Words, catalogue, longest, wholeAllowed: false);

    private static IEnumerable<string> PhraseOptions(Segment segment) =>
        new[] { segment.Text }
            // A phrase cannot carry the "unless" condition; the title's words are matched with it.
            .Concat(segment.Rules.Where(rule => rule.Unless.Count == 0).Select(rule => CleanExpansion(rule.Expansion)))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Expansions(
        Segment segment,
        IReadOnlyDictionary<string, SearchAliasRule[]> catalogue,
        int longest)
    {
        var own = segment.Rules.Select(rule => CleanExpansion(rule.Expansion));
        return segment.Words.Length == 1
            ? own
            : own.Concat(Inner(segment, catalogue, longest).SelectMany(inner => Expansions(inner, catalogue, longest)));
    }

    /// <summary>The other meanings of the short forms added, any one of them ("army rules" for "augmented reality").</summary>
    private static string OtherMeaning(
        IEnumerable<Segment> segments,
        IReadOnlyDictionary<string, SearchAliasRule[]> catalogue,
        int longest)
    {
        return string.Join(" | ", segments.SelectMany(Rules).SelectMany(rule => rule.Unless).Select(Phrase).Where(phrase => phrase.Length > 0).Distinct(StringComparer.Ordinal));

        IEnumerable<SearchAliasRule> Rules(Segment segment) => segment.Words.Length == 1
            ? segment.Rules
            : segment.Rules.Concat(Inner(segment, catalogue, longest).SelectMany(Rules));
    }

    private static string RuleQuery(SearchAliasRule rule)
    {
        var wanted = Phrase(CleanExpansion(rule.Expansion));
        if (wanted.Length == 0) return string.Empty;
        var unless = rule.Unless.Select(Phrase).Where(phrase => phrase.Length > 0).Select(phrase => $" & !{phrase}").ToArray();
        return unless.Length == 0 ? wanted : $"({wanted}{string.Concat(unless)})";
    }

    /// <summary>The words of a term next to each other, as a tsquery.</summary>
    internal static string Phrase(string text)
    {
        var words = NormalizeAlias(text).Split(' ').Select(SearchQueryNormalizer.TsOperand).Where(word => word.Length > 0).ToArray();
        return words.Length > 1 ? $"({string.Join(" <-> ", words)})" : words.FirstOrDefault() ?? string.Empty;
    }

    private static string TsQuery(
        IEnumerable<Segment> segments,
        IReadOnlyDictionary<string, SearchAliasRule[]> catalogue,
        int longest)
    {
        return string.Join(" & ", segments.Select(Render).Where(part => part.Length > 0));

        string Render(Segment segment)
        {
            var literal = segment.Words.Length == 1
                ? SearchQueryNormalizer.TsOperand(segment.Words[0])
                : Wrap(TsQuery(Inner(segment, catalogue, longest), catalogue, longest));
            var options = segment.Rules
                .Select(RuleQuery)
                .Prepend(literal)
                .Where(option => option.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            return options.Length > 1 ? $"({string.Join(" | ", options)})" : options.FirstOrDefault() ?? string.Empty;
        }

        static string Wrap(string value) => value.Length == 0 ? value : $"({value})";
    }

    private static string NormalizeAlias(string value) => string.Join(' ', (value ?? string.Empty)
        .Replace('-', ' ')
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static string CleanExpansion(string value) => string.Join(' ', (value ?? string.Empty)
        .Replace('"', ' ')
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

/// <param name="AliasTsQuery">Titles to suggest, as a tsquery with the other forms; empty when there are none.</param>
/// <param name="OtherMeaningTsQuery">As <see cref="ExpandedSearchQuery.OtherMeaningTsQuery"/>.</param>
public sealed record SearchSuggestionQuery(string AliasTsQuery, string OtherMeaningTsQuery)
{
    /// <summary>The whole text typed is one known term ("ar"), though it may also begin a longer word.</summary>
    public bool IsKnownTerm { get; init; }

    public static readonly SearchSuggestionQuery None = new(string.Empty, string.Empty);
}

/// <param name="WebSearchQuery">The typed query, unchanged.</param>
/// <param name="AliasTsQuery">A to_tsquery of every spelling, empty when the query has no known term.</param>
/// <param name="AliasExactQueries">Whole-query spellings to look for as a phrase in titles.</param>
/// <param name="Expansions">The spellings added, to mark in results.</param>
public sealed record ExpandedSearchQuery(
    string WebSearchQuery,
    string AliasTsQuery,
    IReadOnlyList<string> AliasExactQueries,
    IReadOnlyList<string> Expansions)
{
    /// <summary>
    /// The last word is complete, not the start of a longer one: "mor" is mortar, never "more",
    /// so "mor" and "mortar" list the same records.
    /// </summary>
    public bool EndsWithKnownTerm { get; init; }

    /// <summary>
    /// A record that says one of these anywhere uses the short form in its other meaning. The
    /// condition inside <see cref="AliasTsQuery"/> sees only the text being matched, such as the title.
    /// </summary>
    public string OtherMeaningTsQuery { get; init; } = string.Empty;
}
