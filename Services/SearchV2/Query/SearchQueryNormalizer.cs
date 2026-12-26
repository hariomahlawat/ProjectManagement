using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ProjectManagement.Services.SearchV2.Query;

public sealed record NormalizedSearchQuery(
    string Original,
    string Exact,
    string WebSearchQuery,
    IReadOnlyList<string> HighlightTerms,
    IReadOnlyList<string> Expansions)
{
    /// <summary>
    /// Words typed with a leading minus ("simulator -drone"), normalised. They are left out of
    /// the words searched for and highlighted, and records containing them are excluded.
    /// </summary>
    public IReadOnlyList<string> Excluded { get; init; } = Array.Empty<string>();

    /// <summary>The typed text that is searched for: <see cref="Original"/> without its exclusions.</summary>
    public string Searched { get; init; } = Original;

    /// <summary>The exclusions as typed, with their minus ("-drone"), to keep in a did-you-mean.</summary>
    public IReadOnlyList<string> ExcludedTyped { get; init; } = Array.Empty<string>();

    /// <summary>The choices around a typed OR, normalised ("tank OR drone" is two); one when there is no OR.</summary>
    public IReadOnlyList<string> Choices { get; init; } = Array.Empty<string>();

    /// <summary>
    /// The to_tsquery text for what was typed in quotation marks: those words, together and in
    /// that order. Records without it are left out. Empty when nothing is quoted.
    /// </summary>
    public string PhraseTsQuery { get; init; } = string.Empty;
}

public interface ISearchQueryNormalizer
{
    NormalizedSearchQuery Normalize(string query);
    string NormalizeExact(string value);
}

public sealed partial class SearchQueryNormalizer : ISearchQueryNormalizer
{
    /// <summary>
    /// Queries longer than this are truncated (at a word boundary when possible). Real
    /// navigation and topical queries are far shorter; the clamp bounds SQL/tsquery work.
    /// </summary>
    public const int MaxQueryLength = 256;

    /// <summary>The words PostgreSQL's English search ignores that people type in a search.</summary>
    private static readonly HashSet<string> SmallWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "about", "after", "all", "an", "and", "any", "are", "as", "at", "be", "been", "before", "between", "both",
        "but", "by", "did", "do", "does", "during", "for", "from", "had", "has", "have", "how", "if", "in", "into", "is",
        "it", "its", "my", "no", "nor", "not", "of", "on", "or", "our", "own", "so", "such", "than", "that", "the",
        "their", "them", "then", "there", "these", "they", "this", "those", "through", "to", "under", "until", "was",
        "we", "were", "what", "when", "where", "which", "while", "who", "why", "will", "with", "you", "your"
    };

    public NormalizedSearchQuery Normalize(string query)
    {
        var original = string.Join(' ', ClampLength(query)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        if (string.IsNullOrWhiteSpace(original))
        {
            return new NormalizedSearchQuery(string.Empty, string.Empty, string.Empty, Array.Empty<string>(), Array.Empty<string>());
        }

        // "-word" excludes, as in web search. Without this the minus was folded away and the
        // word searched for: "simulator -drone" found exactly the drone simulators. A query of
        // nothing but exclusions is searched as typed.
        var excludedWords = ExclusionRegex().Matches(original).Select(match => match.Groups[1].Value).ToArray();
        var positive = string.Join(' ', ExclusionRegex().Replace(original, " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var excluding = excludedWords.Length > 0 && positive.Any(char.IsLetterOrDigit);
        var searched = excluding ? positive : original;
        var excluded = excluding
            ? excludedWords.Select(NormalizeExact).Where(word => word.Any(char.IsLetterOrDigit)).Distinct(StringComparer.Ordinal).Take(8).ToArray()
            : Array.Empty<string>();

        var exact = NormalizeExact(searched);
        // Runtime terminology expansion is owned by SearchAliasProvider/SearchAliasQueryExpander.
        // The normalizer remains deterministic and database-independent.
        var expansions = Array.Empty<string>();
        var webSearch = exact;
        var highlights = HighlightTokenRegex()
            .Matches(searched)
            .Select(match => match.Value.Trim('"', '\'', '(', ')'))
            .Concat(exact.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(value => value.Length >= 2)
            .ToArray();
        // "of" and "on" say nothing about why a record matched, and as word starts they marked
        // "office" and "online". "IT" typed in capitals is a name, not the small word.
        var hasLowerCase = searched.Any(char.IsLower);
        var telling = highlights
            .Where(value => !SmallWords.Contains(value) || (hasLowerCase && value.All(char.IsUpper)))
            .ToArray();
        highlights = (telling.Length > 0 ? telling : highlights)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(value => value.Length)
            .ToArray();

        var choices = SplitChoices(searched);
        return new NormalizedSearchQuery(original, exact, webSearch, highlights, expansions)
        {
            Choices = choices.Select(NormalizeExact).Where(choice => choice.Length > 0).ToArray(),
            PhraseTsQuery = BuildPhraseTsQuery(choices),
            Excluded = excluded,
            Searched = searched,
            ExcludedTyped = excluding ? excludedWords.Select(word => "-" + word).ToArray() : Array.Empty<string>()
        };
    }

    /// <summary>Splits at each OR outside quotation marks, as PostgreSQL's websearch_to_tsquery does.</summary>
    private static IReadOnlyList<string> SplitChoices(string searched)
    {
        var choices = new List<string>();
        var words = new List<string>();
        foreach (var part in ChoicePartRegex().Matches(searched).Select(match => match.Value))
        {
            if (!string.Equals(part, "or", StringComparison.OrdinalIgnoreCase))
            {
                words.Add(part);
                continue;
            }

            if (words.Count > 0) choices.Add(string.Join(' ', words));
            words.Clear();
        }

        if (words.Count > 0) choices.Add(string.Join(' ', words));
        return choices.Count > 0 ? choices : new[] { searched };
    }

    // PostgreSQL reads a quoted operand of several words as those words in a row. The words are
    // given as typed and normalised, because "T-90" and "T 90" are different words to it.
    private string BuildPhraseTsQuery(IReadOnlyList<string> choices)
    {
        var phrases = choices.Select(PhrasesOf).ToArray();
        if (phrases.All(found => found.Length == 0)) return string.Empty;

        // 'tank OR "fire control"': a choice without a phrase is met by its words.
        return string.Join(" | ", choices
            .Select((choice, index) => phrases[index].Length > 0
                ? string.Join(" & ", phrases[index])
                : BuildTokenTsQuery(NormalizeExact(choice)))
            .Where(query => query.Length > 0)
            .Select(query => $"({query})"));

        string[] PhrasesOf(string choice) => QuotedRegex().Matches(choice)
            .Select(match => match.Groups[1].Value.Trim())
            .Select(phrase => new[] { phrase, NormalizeExact(phrase) }
                .Select(TsOperand)
                .Where(operand => operand.Length > 0)
                .Distinct(StringComparer.Ordinal))
            .Select(operands => string.Join(" | ", operands))
            .Where(query => query.Length > 0)
            .Select(query => $"({query})")
            .Take(8)
            .ToArray();
    }

    /// <summary>
    /// The excluded words as a to_tsquery OR: each word's tokens joined with AND ("anti tank"
    /// excludes records with both). Empty when nothing is excluded.
    /// </summary>
    public static string BuildExclusionTsQuery(IReadOnlyList<string> excluded) =>
        string.Join(" | ", (excluded ?? Array.Empty<string>())
            .Select(word => BuildTsQuery(word, prefixLastToken: false))
            .Where(query => query.Length > 0)
            .Select(query => $"({query})"));

    /// <summary>
    /// Canonical comparison form shared by indexed titles/terms and queries: NFKC, lower
    /// case, dashes/underscores and stand-alone punctuation (quotes, brackets, commas…)
    /// folded to single spaces. Joiners that carry meaning inside a token (0.22, 1:4,
    /// IR&amp;D, 30102/SDD) are kept. Combining marks (for example Devanagari matras) are kept.
    /// </summary>
    public string NormalizeExact(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var text = value.Trim();
        try
        {
            text = text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            // Invalid surrogate sequences cannot be normalised; keep the literal text.
        }

        text = text.ToLowerInvariant();
        var builder = new StringBuilder(text.Length);
        var previousWasSpace = false;
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            var keep = IsWordCharacter(ch)
                       || (IsTokenJoiner(ch)
                           && index > 0
                           && index < text.Length - 1
                           && IsWordCharacter(text[index - 1])
                           && IsWordCharacter(text[index + 1]));

            if (!keep || char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }
                continue;
            }

            builder.Append(ch);
            previousWasSpace = false;
        }

        return builder.ToString().Trim();
    }

    /// <summary>
    /// Separator-insensitive identifier key: letters and digits only, with leading zeros
    /// removed from every digit run, so PRJ-0042, PRJ0042 and "prj 42" share the key
    /// "prj42". Returns an empty string when the value has no digits (not identifier-like).
    /// </summary>
    public static string IdentifierKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var builder = new StringBuilder(value.Length);
        var inDigits = false;
        var digitRunHasValue = false;
        var hasDigit = false;
        foreach (var raw in value.ToLowerInvariant())
        {
            if (char.IsDigit(raw))
            {
                hasDigit = true;
                if (!inDigits)
                {
                    inDigits = true;
                    digitRunHasValue = false;
                }

                if (raw == '0' && !digitRunHasValue) continue;
                digitRunHasValue = true;
                builder.Append(raw);
                continue;
            }

            if (inDigits && !digitRunHasValue) builder.Append('0');
            inDigits = false;
            if (char.IsLetter(raw)) builder.Append(raw);
        }

        if (inDigits && !digitRunHasValue) builder.Append('0');
        return hasDigit ? builder.ToString() : string.Empty;
    }

    /// <summary>
    /// Letter/digit spelling variants of a normalized query: "t90" ↔ "t 90" (the indexed
    /// form of "T-90"), "84mm" ↔ "84 mm". General search-language rule, not per-query tuning.
    /// </summary>
    public static IReadOnlyList<string> AlphanumericVariants(string exact)
    {
        if (string.IsNullOrWhiteSpace(exact)) return Array.Empty<string>();
        var tokens = exact.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var split = string.Join(' ', tokens.Select(token =>
            token.All(char.IsLetterOrDigit) ? LetterDigitBoundaryRegex().Replace(token, " ") : token));

        var joined = new List<string>(tokens.Length);
        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index];
            if (index + 1 < tokens.Length && IsJoinablePair(token, tokens[index + 1]))
            {
                joined.Add(token + tokens[index + 1]);
                index++;
                continue;
            }

            joined.Add(token);
        }

        return new[] { split, string.Join(' ', joined) }
            .Where(variant => !string.Equals(variant, exact, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        static bool IsJoinablePair(string left, string right) =>
            (left.Length <= 4 && left.All(char.IsLetter) && right.All(char.IsDigit))
            || (left.All(char.IsDigit) && right.Length <= 3 && right.All(char.IsLetter));
    }

    /// <summary>All query tokens joined with AND, as quoted to_tsquery operands.</summary>
    public static string BuildTokenTsQuery(string exact) => BuildTsQuery(exact, prefixLastToken: false);

    /// <summary>All query tokens joined with AND; the final token is a prefix operand.</summary>
    public static string BuildPrefixTsQuery(string exact) => BuildTsQuery(exact, prefixLastToken: true);

    /// <summary>Escapes LIKE wildcards with the default backslash escape character.</summary>
    public static string EscapeLike(string value) => (value ?? string.Empty)
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    internal static string ClampLength(string? value)
    {
        value ??= string.Empty;
        if (value.Length <= MaxQueryLength) return value;

        var cut = value[..MaxQueryLength];
        if (char.IsHighSurrogate(cut[^1])) cut = cut[..^1];
        var lastSpace = cut.LastIndexOf(' ');
        return lastSpace >= MaxQueryLength / 2 ? cut[..lastSpace] : cut;
    }

    /// <summary>One word as a quoted to_tsquery operand; empty when it has no letter or digit.</summary>
    internal static string TsOperand(string token) => token.Any(char.IsLetterOrDigit)
        ? $"'{token.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal)}'"
        : string.Empty;

    private static string BuildTsQuery(string exact, bool prefixLastToken)
    {
        // Each token is passed to to_tsquery as a quoted operand so PostgreSQL's own
        // parser tokenises it exactly as it tokenised the indexed text (0.22, 30102/sdd,
        // Devanagari with combining marks). Nothing is stripped character-by-character.
        var tokens = (exact ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => token.Any(char.IsLetterOrDigit))
            .Distinct(StringComparer.Ordinal)
            .Take(8)
            .ToArray();
        if (tokens.Length == 0) return string.Empty;

        return string.Join(" & ", tokens.Select((token, index) =>
        {
            var operand = TsOperand(token);
            return prefixLastToken && index == tokens.Length - 1 ? operand + ":*" : operand;
        }));
    }

    private static bool IsWordCharacter(char ch)
    {
        if (char.IsLetterOrDigit(ch)) return true;
        var category = char.GetUnicodeCategory(ch);
        return category is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark
            or UnicodeCategory.Surrogate;
    }

    private static bool IsTokenJoiner(char ch) => ch is '.' or '/' or '&' or ':' or '+' or '#' or '@';

    [GeneratedRegex("[\\p{L}\\p{M}\\p{N}][\\p{L}\\p{M}\\p{N}._/-]*", RegexOptions.CultureInvariant)]
    private static partial Regex HighlightTokenRegex();

    // A minus that starts a word (after a space or at the start), not one inside "anti-tank".
    [GeneratedRegex("(?<!\\S)-([\\p{L}\\p{M}\\p{N}]\\S*)", RegexOptions.CultureInvariant)]
    private static partial Regex ExclusionRegex();

    [GeneratedRegex("[\"\u201C\u201D\u201E][^\"\u201C\u201D\u201E]*[\"\u201C\u201D\u201E]|\\S+", RegexOptions.CultureInvariant)]
    private static partial Regex ChoicePartRegex();

    // A phrase starts and ends at a word's edge, so the inch marks in 5" and 6" are not quotes.
    [GeneratedRegex("(?<![\\p{L}\\p{N}-])[\"\u201C\u201D\u201E]([^\"\u201C\u201D\u201E]+)[\"\u201C\u201D\u201E](?![\\p{L}\\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedRegex();

    [GeneratedRegex("(?<=\\p{L})(?=\\p{Nd})|(?<=\\p{Nd})(?=\\p{L})", RegexOptions.CultureInvariant)]
    private static partial Regex LetterDigitBoundaryRegex();
}
