using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ProjectManagement.Data;
using ProjectManagement.Utilities;
using ProjectManagement.Services.SearchV2.Indexing;
using ProjectManagement.Services.SearchV2.Models;
using ProjectManagement.Services.SearchV2.Security;

namespace ProjectManagement.Services.SearchV2.Query;

public interface ISearchV2Engine
{
    Task<SearchResponse> SearchAsync(SearchRequest request, ClaimsPrincipal user, CancellationToken cancellationToken);
    Task<IReadOnlyList<SearchSuggestion>> SuggestAsync(string query, ClaimsPrincipal user, int? limit, CancellationToken cancellationToken);
}

public sealed class SearchEngine : ISearchV2Engine
{
    // Index expressions created by AddSearchV2QueryAccelerators use LEFT(column, 160).
    private const int PatternIndexPrefixLength = 160;

    /// <summary>
    /// Records each suggestion branch passes on (one row per record), best first in the final
    /// ranking's order: match priority, projects, closeness, most recently updated. A common two- or three-letter prefix matched thousands of rows, and every one
    /// was scored on each keystroke; six suggestions are shown.
    /// </summary>
    internal const int SuggestionCandidatesPerBranch = 200;

    /// <summary>The tier of near-miss (trigram) matches: the page says so when the best result has it.</summary>
    public const int NearMissTier = 8;

    /// <summary>A longer word that starts with a last word which is itself a known term ("tech", "technologies").</summary>
    internal const int LongerWordTier = 7;

    /// <summary>
    /// Shortest word that takes part in near-miss matching. At the word-similarity threshold a
    /// three-letter word ("drn") shares half its trigrams with every word starting with the same
    /// two letters, so it matched a third of the index.
    /// </summary>
    internal const int MinimumNearMissCharacters = 4;
    // The English vector stores the title with weight A only (search_v2_refresh_vectors).
    private const string TitleWeightFilter = "'{a}'";
    private const int HeadlineWindowCharacters = 6000;
    private const int HeadlineLeadCharacters = 1500;

    private readonly ApplicationDbContext _db;
    private readonly ISearchIndexStore _store;
    private readonly ISearchAccessContextFactory _accessFactory;
    private readonly ISearchQueryNormalizer _normalizer;
    private readonly ISearchAliasProvider _aliases;
    private readonly ISearchCorrectionService _corrections;
    private readonly ISearchHighlightService _highlight;
    private readonly ISearchCursorCodec _cursorCodec;
    private readonly SearchV2Options _options;
    private readonly ILogger<SearchEngine> _logger;

    public SearchEngine(
        ApplicationDbContext db,
        ISearchIndexStore store,
        ISearchAccessContextFactory accessFactory,
        ISearchQueryNormalizer normalizer,
        ISearchAliasProvider aliases,
        ISearchCorrectionService corrections,
        ISearchHighlightService highlight,
        ISearchCursorCodec cursorCodec,
        IOptions<SearchV2Options> options,
        ILogger<SearchEngine> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _accessFactory = accessFactory ?? throw new ArgumentNullException(nameof(accessFactory));
        _normalizer = normalizer ?? throw new ArgumentNullException(nameof(normalizer));
        _aliases = aliases ?? throw new ArgumentNullException(nameof(aliases));
        _corrections = corrections ?? throw new ArgumentNullException(nameof(corrections));
        _highlight = highlight ?? throw new ArgumentNullException(nameof(highlight));
        _cursorCodec = cursorCodec ?? throw new ArgumentNullException(nameof(cursorCodec));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<SearchResponse> SearchAsync(SearchRequest request, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(user);

        var normalized = _normalizer.Normalize(request.Query);
        if (string.IsNullOrWhiteSpace(normalized.Exact))
        {
            return SearchResponse.Empty(normalized.Original);
        }

        if (!_options.Enabled)
        {
            return SearchResponse.NotReady(normalized.Original, SearchV2ExecutionStatus.Disabled);
        }

        var aliasRules = await _aliases.GetActiveAsync(cancellationToken);
        var expanded = SearchAliasQueryExpander.Expand(normalized.Exact, aliasRules);
        normalized = normalized with
        {
            WebSearchQuery = expanded.WebSearchQuery,
            Expansions = expanded.Expansions
        };
        // Letter/digit variants (T90 / T-90) ride on the alias channels and the exact-title test.
        var variants = SearchQueryNormalizer.AlphanumericVariants(normalized.Exact);
        // Around an OR each side has its own: "tank OR drone" finds "Tk" records too.
        var choices = normalized.Choices.Count > 1 ? normalized.Choices : Array.Empty<SearchChoice>();
        var aliasTsQuery = string.Join(
            " | ",
            variants.Concat(choices.SelectMany(choice => SearchQueryNormalizer.AlphanumericVariants(choice.Words)))
                .Select(SearchQueryNormalizer.BuildTokenTsQuery)
                .Concat(choices.Select(choice => SearchAliasQueryExpander.Expand(choice.Words, aliasRules).AliasTsQuery))
                .Prepend(expanded.AliasTsQuery)
                .Where(query => query.Length > 0)
                .Select(query => $"({query})"));

        // Cheap readiness probe (one primary-key row). Entry/work-item counts belong to the
        // administrative health page, not to every committed search.
        // The active index may be one projection version older while this build's own is
        // being built after a deployment; it keeps answering until the new one is swapped in.
        var indexState = await _store.GetActiveStateAsync(cancellationToken);
        var servedVersion = _options.ServableIndexVersion(indexState);
        var activeGeneration = servedVersion.HasValue ? indexState.ActiveGeneration : 0;
        if (activeGeneration <= 0)
        {
            _logger.LogDebug(
                "Search V2 index is not ready for ProjectionVersion {ProjectionVersion} (active {ActiveVersion}).",
                _options.ProjectionVersion,
                indexState.IndexVersion);
            return SearchResponse.NotReady(normalized.Original, SearchV2ExecutionStatus.IndexNotReady);
        }

        var stopwatch = Stopwatch.StartNew();
        var pageSize = Math.Clamp(request.PageSize ?? _options.PageSize, 5, Math.Max(5, _options.MaxPageSize));
        var cursorKey = BuildCursorKey(
            normalized.Original,
            request.Categories,
            request.Sources,
            request.ProjectIds,
            request.Statuses,
            request.FileTypes,
            request.Stages,
            request.DateFrom,
            request.DateTo);
        SearchCursorPosition? after = null;
        var cursorState = request.FacetsOnly
            ? SearchCursorState.None
            : _cursorCodec.DecodeKeyset(cursorKey, request.Cursor, activeGeneration, out after);
        if (cursorState != SearchCursorState.Valid) after = null;
        if (cursorState == SearchCursorState.Stale)
        {
            _logger.LogDebug("Search V2 received a stale or foreign cursor; restarting at the first page.");
        }

        var access = await _accessFactory.CreateAsync(user, cancellationToken);
        var terms = SearchQueryTerms.Create(
            normalized,
            variants.Concat(expanded.AliasExactQueries.Select(_normalizer.NormalizeExact)),
            variants,
            lastWordIsComplete: expanded.EndsWithKnownTerm);

        try
        {
            await _db.Database.OpenConnectionAsync(cancellationToken);
            var connection = _db.Database.GetDbConnection();
            var rows = new List<SearchRow>(pageSize + 1);
            long totalHits = 0;
            long filteredHits = 0;
            string? matchStamp = null;
            IReadOnlyDictionary<string, string> stems = SearchQueryStems.Empty;
            SearchFacets facets = SearchFacets.Empty;

            var databaseStopwatch = Stopwatch.StartNew();
            await using (var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken))
            {
                await SetTrigramThresholdsAsync(
                    connection,
                    transaction,
                    _options.FuzzyThreshold,
                    _options.FuzzyWordSimilarityThreshold,
                    cancellationToken,
                    _options.QueryTimeoutSeconds);

                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var sqlParts = BuildScopeSql(
                    command,
                    access,
                    request.Categories,
                    request.Sources,
                    request.ProjectIds,
                    request.Statuses,
                    request.FileTypes,
                    request.Stages,
                    request.DateFrom,
                    request.DateTo);
                command.CommandText = BuildSearchSql(sqlParts, request.IncludeDetailedFacets);
                Add(command, "indexVersion", _options.ProjectionVersion);
                Add(command, "minIndexVersion", _options.MinimumServableProjectionVersion);
                Add(command, "exact", terms.Exact);
                Add(command, "exactTitles", terms.ExactTitles);
                Add(command, "exactTitlePrefixes", terms.IndexedExactTitles);
                Add(command, "webQuery", normalized.WebSearchQuery);
                Add(command, "aliasTsQuery", aliasTsQuery);
                Add(command, "otherMeaningTsQuery", expanded.OtherMeaningTsQuery);
                Add(command, "expansions", expanded.Expansions.ToArray());
                Add(command, "expansionsTsQuery", string.Join(" | ", expanded.Expansions.Select(SearchAliasQueryExpander.Phrase).Where(phrase => phrase.Length > 0)));
                Add(command, "exactTokenTsQuery", terms.ExactTokenTsQuery);
                Add(command, "prefixTsQuery", terms.PrefixTsQuery);
                Add(command, "prefixTier", expanded.EndsWithKnownTerm ? LongerWordTier : 4);
                Add(command, "prefixLike", terms.PrefixLike);
                Add(command, "prefixLike160", terms.IndexedPrefixLike);
                Add(command, "containsLike", terms.ContainsLike);
                Add(command, "identifierKey", terms.IdentifierKey);
                Add(command, "identifierKeyPrefixLike", terms.IdentifierKeyPrefixLike);
                Add(command, "identifierDigits", terms.IdentifierDigits);
                Add(command, "aliasPhrases", terms.AliasPhrases);
                Add(command, "fuzzyTokens", terms.FuzzyTokens);
                Add(command, "shortWordsTsQuery", SearchAliasQueryExpander.AllWordsTsQuery(
                    normalized.Exact.Split(' ').Where(word => word.Length < MinimumNearMissCharacters).ToArray(),
                    aliasRules));
                Add(command, "fuzzyLead", terms.FuzzyLead);
                Add(command, "fuzzyStrongThreshold", _options.FuzzyFallbackStrongCandidateThreshold);
                Add(command, "canonicalEntityBoost", _options.CanonicalEntityBoost);
                Add(command, "rrfK", _options.ReciprocalRankK);
                Add(command, "hasAfter", after is not null);
                Add(command, "afterTier", after?.Tier ?? 0);
                Add(command, "afterPriority", after?.EntityPriority ?? 0);
                Add(command, "afterScore", after?.Score ?? 0d);
                Add(command, "afterEventIsNull", after?.EventDate is null);
                Add(command, "afterEvent", after?.EventDate ?? DateTimeOffset.UnixEpoch);
                Add(command, "afterUpdated", after?.UpdatedAt ?? DateTimeOffset.UnixEpoch);
                Add(command, "afterId", after?.Id ?? 0L);
                Add(command, "afterStamp", after?.MatchStamp ?? string.Empty);
                Add(command, "take", pageSize + 1);
                Add(command, "facetsOnly", request.FacetsOnly);
                Add(command, "inflectionEndings", SearchInflections.RegexAlternation);
                Add(command, "excludeTsQuery", SearchQueryNormalizer.BuildExclusionTsQuery(normalized.Excluded));
                Add(command, "phraseTsQuery", BuildPhraseRequirement(normalized.Choices, aliasRules));
                // Characters a typed word must have escaped before it goes into anchor_pattern.
                Add(command, "regexSpecials", @"([.^$*+?()\[\]{}|\\])");
                Add(command, "maxSnippetSourceCharacters", Math.Max(_options.MaxSnippetCharacters * 2, 600));
                Add(command, "headlineWindowCharacters", HeadlineWindowCharacters);
                Add(command, "headlineLeadCharacters", HeadlineLeadCharacters);

                await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                {
                    // Summary/facets and paged rows deliberately share one PostgreSQL
                    // statement. PostgreSQL CTEs are statement-scoped, so a second
                    // SELECT cannot safely reference the ranked CTE.
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        totalHits = reader.GetInt64(reader.GetOrdinal("TotalHits"));
                        filteredHits = reader.GetInt64(reader.GetOrdinal("FilteredHits"));
                        matchStamp = NullableString(reader, "MatchStamp");
                        stems = SearchQueryStems.Parse(NullableString(reader, "QueryStems"));
                        facets = new SearchFacets(
                            ParseFacets(reader, "CategoryFacets"),
                            ParseFacets(reader, "SourceFacets"),
                            ParseFacets(reader, "ProjectFacets"),
                            ParseFacets(reader, "StatusFacets"),
                            ParseFacets(reader, "FileTypeFacets"),
                            ParseFacets(reader, "StageFacets"),
                            request.IncludeDetailedFacets);

                        var idOrdinal = reader.GetOrdinal("Id");
                        do
                        {
                            if (!reader.IsDBNull(idOrdinal))
                            {
                                rows.Add(ReadRow(reader));
                            }
                        }
                        while (await reader.ReadAsync(cancellationToken));
                    }
                }

                await transaction.CommitAsync(cancellationToken);
            }
            databaseStopwatch.Stop();

            // The SQL started again from the top because records matching the search were
            // added, removed or re-indexed since the previous page (see match_stamp).
            if (after?.MatchStamp is { Length: > 0 } previousStamp
                && !string.Equals(previousStamp, matchStamp, StringComparison.Ordinal))
            {
                _logger.LogDebug("Search V2 results changed since the previous page; restarting at the first page.");
                cursorState = SearchCursorState.Stale;
                after = null;
            }

            var hasMore = rows.Count > pageSize;
            if (hasMore) rows.RemoveAt(rows.Count - 1);

            var results = rows.Select(row => ToResult(row, normalized, stems)).ToArray();
            var nextCursor = hasMore && rows.Count > 0
                ? _cursorCodec.EncodeKeyset(cursorKey, ToCursorPosition(rows[^1]) with { MatchStamp = matchStamp }, activeGeneration)
                : null;

            string? correctedQuery = null;
            var correctionMilliseconds = 0L;
            if (!request.FacetsOnly && after is null && ShouldOfferCorrectionOnPage(normalized, rows, totalHits))
            {
                var correctionStopwatch = Stopwatch.StartNew();
                // Spelling assistance is optional: its failure must not discard the
                // valid results already read (and push the gateway to Legacy fallback).
                try
                {
                    correctedQuery = await _corrections.TryCorrectAsync(connection, normalized, access, cancellationToken);
                }
                catch (Exception correctionEx) when (!cancellationToken.IsCancellationRequested)
                {
                    correctedQuery = null;
                    _logger.LogWarning(
                        correctionEx,
                        "Search V2 spelling assistance failed; results are served without a correction. QueryFingerprint={QueryFingerprint}.",
                        Fingerprint(normalized.Exact));
                }
                correctionStopwatch.Stop();
                correctionMilliseconds = correctionStopwatch.ElapsedMilliseconds;
                if (string.Equals(correctedQuery, normalized.Exact, StringComparison.OrdinalIgnoreCase)) correctedQuery = null;
            }

            stopwatch.Stop();
            _logger.LogDebug(
                "Search V2 timing. TotalMs={TotalMs}, DatabaseMs={DatabaseMs}, CorrectionMs={CorrectionMs}, DetailedFacets={DetailedFacets}, FacetsOnly={FacetsOnly}, ResultCount={ResultCount}.",
                stopwatch.ElapsedMilliseconds,
                databaseStopwatch.ElapsedMilliseconds,
                correctionMilliseconds,
                request.IncludeDetailedFacets,
                request.FacetsOnly,
                results.Length);
            return new SearchResponse(
                normalized.Original,
                results,
                totalHits,
                filteredHits,
                facets,
                nextCursor,
                stopwatch.ElapsedMilliseconds,
                true,
                false,
                correctedQuery,
                cursorState == SearchCursorState.Stale ? SearchV2ExecutionStatus.StaleCursor : SearchV2ExecutionStatus.Success);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            var diagnosticId = CreateDiagnosticId();
            _logger.LogError(
                ex,
                "Search V2 query failed. DiagnosticId={DiagnosticId}, QueryFingerprint={QueryFingerprint}, QueryLength={QueryLength}, ProjectionVersion={ProjectionVersion}, Categories={CategoryCount}, Sources={SourceCount}, Projects={ProjectCount}, Statuses={StatusCount}, FileTypes={FileTypeCount}, Stages={StageCount}.",
                diagnosticId,
                Fingerprint(normalized.Exact),
                normalized.Exact.Length,
                _options.ProjectionVersion,
                request.Categories?.Count ?? 0,
                request.Sources?.Count ?? 0,
                request.ProjectIds?.Count ?? 0,
                request.Statuses?.Count ?? 0,
                request.FileTypes?.Count ?? 0,
                request.Stages?.Count ?? 0);
            return SearchResponse.NotReady(normalized.Original, SearchV2ExecutionStatus.QueryFailed, diagnosticId);
        }
        finally
        {
            try { await _db.Database.CloseConnectionAsync(); } catch { }
        }
    }

    public async Task<IReadOnlyList<SearchSuggestion>> SuggestAsync(
        string query,
        ClaimsPrincipal user,
        int? limit,
        CancellationToken cancellationToken)
    {
        var normalized = _normalizer.Normalize(query);
        if (!_options.Enabled || normalized.Exact.Length < 2)
        {
            return Array.Empty<SearchSuggestion>();
        }

        if (_options.ServableIndexVersion(await _store.GetActiveStateAsync(cancellationToken)) is null)
        {
            return Array.Empty<SearchSuggestion>();
        }

        var otherForms = SearchAliasQueryExpander.Suggest(normalized.Exact, await _aliases.GetActiveAsync(cancellationToken));
        var access = await _accessFactory.CreateAsync(user, cancellationToken);
        var take = Math.Clamp(limit ?? _options.SuggestionLimit, 3, 20);
        try
        {
            // Autocomplete runs on every keystroke, so it never invokes spelling correction:
            // a bounded trigram title branch inside the single indexed query covers typos.
            await _db.Database.OpenConnectionAsync(cancellationToken);
            return await ReadSuggestionsAsync(_db.Database.GetDbConnection(), normalized, otherForms, access, take, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Search V2 suggestions unavailable.");
            return Array.Empty<SearchSuggestion>();
        }
        finally
        {
            try { await _db.Database.CloseConnectionAsync(); } catch { }
        }
    }

    private const string SuggestionColumns =
        "e.\"Id\", e.\"EntityType\", e.\"NormalizedTitle\", e.\"UpdatedAtUtc\", e.\"CanonicalEntityType\", e.\"CanonicalEntityKey\"";

    /// <summary>
    /// The suggestion ranking after match priority: projects, titles that start with the typed
    /// text, closeness, most recent. It must stay the same as the final ORDER BY of the
    /// suggestion query (priority, entity_priority, title_start, fuzzy_score, "UpdatedAtUtc",
    /// "Id"), or the per-branch cap could drop a better suggestion. Projects stay first, so a
    /// training row titled "Simulator training" does not lead "simulator".
    /// </summary>
    private static string SuggestionOrder(string alias) =>
        $"{alias}.p, CASE WHEN {alias}.\"EntityType\" = 'Project' THEN 0 ELSE 1 END, {TitleStart(alias)}, " +
        $"GREATEST(similarity({alias}.\"NormalizedTitle\", @exact), word_similarity(@exact, {alias}.\"NormalizedTitle\")) DESC, " +
        $"{alias}.\"UpdatedAtUtc\" DESC, {alias}.\"Id\"";

    /// <summary>
    /// 0 when the title starts with the typed text: "DRONA - MK-3" before "… SIMULATOR (DRONA) …",
    /// which matches the word just as well but does not lead with it.
    /// </summary>
    private static string TitleStart(string alias) =>
        $"CASE WHEN {alias}.\"NormalizedTitle\" LIKE @prefixLike THEN 0 ELSE 1 END";

    /// <summary>One row per record (its best by <see cref="SuggestionOrder"/>), then the best @branchLimit records.</summary>
    private static string CappedSuggestionBranch(string branch) =>
        $"(SELECT d.\"Id\" FROM (SELECT DISTINCT ON (b.\"CanonicalEntityType\", b.\"CanonicalEntityKey\") b.* FROM ({branch}) b " +
        $"ORDER BY b.\"CanonicalEntityType\", b.\"CanonicalEntityKey\", {SuggestionOrder("b")}) d " +
        $"ORDER BY {SuggestionOrder("d")} LIMIT @branchLimit)";

    private async Task<IReadOnlyList<SearchSuggestion>> ReadSuggestionsAsync(
        DbConnection connection,
        NormalizedSearchQuery normalized,
        SearchSuggestionQuery otherForms,
        SearchAccessContext access,
        int take,
        CancellationToken cancellationToken)
    {
        var terms = SearchQueryTerms.Create(normalized, Array.Empty<string>(), Array.Empty<string>());
        await using var command = connection.CreateCommand();
        // Runs outside a transaction, so the time limit is the command's own.
        command.CommandTimeout = _options.QueryTimeoutSeconds;
        var scope = BuildScopeSql(command, access, null, null, null, null, null, null, null, null);
        var scopeWhere = ScopeWhere(scope);
        // Every candidate branch is an index-backed predicate (pattern btree on LEFT(title),
        // GIN tsvector, term pattern btree, GIN trigram); the expensive scoring runs only on
        // the union of candidate ids. Each branch gives its own match priority p, as the
        // final ranking computes it.
        var branches = new[]
        {
            $"""
            SELECT {SuggestionColumns}, CASE WHEN e."NormalizedTitle" = @exact THEN 2 ELSE 4 END AS p
            FROM "SearchEntries" e
            WHERE {scopeWhere}
              AND LEFT(e."NormalizedTitle", {PatternIndexPrefixLength}) LIKE @prefixLike160
              AND e."NormalizedTitle" LIKE @prefixLike
            """,
            $"""
            SELECT {SuggestionColumns},
                   CASE
                       WHEN e."NormalizedTitle" = @exact THEN 2
                       WHEN @exactTokenTsQuery <> '' AND to_tsvector('simple', e."Title") @@ to_tsquery('simple', @exactTokenTsQuery) THEN 3
                       WHEN e."NormalizedTitle" LIKE @prefixLike THEN 4
                       ELSE 5
                   END AS p
            FROM "SearchEntries" e
            WHERE @prefixTsQuery <> ''
              AND {scopeWhere}
              AND e."SearchVectorSimple" @@ to_tsquery('simple', @prefixTsQuery)
              AND to_tsvector('simple', e."Title") @@ to_tsquery('simple', @prefixTsQuery)
            """,
            // The title in its other form: "artillery" suggests "Fd Arty …", after titles
            // with the typed word itself.
            $"""
            SELECT {SuggestionColumns}, 6 AS p
            FROM "SearchEntries" e
            WHERE @aliasTsQuery <> ''
              AND {scopeWhere}
              AND e."SearchVectorSimple" @@ to_tsquery('simple', @aliasTsQuery)
              AND to_tsvector('simple', e."Title") @@ to_tsquery('simple', @aliasTsQuery)
              AND (@otherMeaningTsQuery = '' OR NOT e."SearchVectorEnglish" @@ to_tsquery('english', @otherMeaningTsQuery))
            """,
            $"""
            SELECT {SuggestionColumns},
                   MIN(CASE
                       WHEN t."TermType" = 'Identifier' AND t."NormalizedTerm" = @exact THEN 0
                       -- "ar" is a word of its own: titles with it come before "ARPP 2026-27".
                       WHEN t."TermType" = 'Identifier' THEN CASE WHEN @wordIsKnownTerm THEN 5 ELSE 1 END
                       WHEN t."NormalizedTerm" = @exact THEN 7
                       ELSE 8
                   END) AS p
            FROM "SearchEntryTerms" t
            JOIN "SearchEntries" e ON e."Id" = t."SearchEntryId"
            WHERE t."TermType" IN ('Identifier', 'Alias')
              AND LEFT(t."NormalizedTerm", {PatternIndexPrefixLength}) LIKE @prefixLike160
              AND t."NormalizedTerm" LIKE @prefixLike
              AND {scopeWhere}
            GROUP BY {SuggestionColumns}
            """,
            $"""
            SELECT {SuggestionColumns},
                   MIN(CASE WHEN t."NormalizedTerm" = @identifierKey THEN 0 ELSE 1 END) AS p
            FROM "SearchEntryTerms" t
            JOIN "SearchEntries" e ON e."Id" = t."SearchEntryId"
            WHERE LENGTH(@identifierKey) >= 3
              AND t."TermType" = 'IdentifierKey'
              AND LEFT(t."NormalizedTerm", {PatternIndexPrefixLength}) LIKE @identifierKeyPrefixLike
              AND {scopeWhere}
            GROUP BY {SuggestionColumns}
            """,
            $"""
            SELECT {SuggestionColumns}, 9 AS p
            FROM "SearchEntries" e
            WHERE LENGTH(@exact) >= 4
              AND {scopeWhere}
              AND e."NormalizedTitle" % @exact
              AND similarity(e."NormalizedTitle", @exact) >= @suggestionFuzzyThreshold
            """
        };
        command.CommandText = $"""
            WITH state AS MATERIALIZED (
                SELECT "ActiveGeneration" AS generation, "IndexVersion" AS version
                FROM "SearchIndexState"
                WHERE "Id" = 1 AND "IndexVersion" BETWEEN @minIndexVersion AND @indexVersion
            ), candidate_ids AS (
                -- A common prefix can match thousands of rows, and many rows can be one record
                -- (Proliferation has a row per entry under its project's title). Each branch
                -- passes on one row per record and at most @branchLimit records, in the final
                -- ranking's order (CappedSuggestionBranch), so the cap never drops a better one.
                {string.Join("\n                UNION\n                ", branches.Select(CappedSuggestionBranch))}
            ), scored AS (
                SELECT e."Id", e."Title", e."NormalizedTitle", e."Subtitle", e."CanonicalUrl", e."SourceModule",
                       e."ResultCategory", e."IdentifierText", e."CanonicalEntityType", e."CanonicalEntityKey", e."UpdatedAtUtc",
                       CASE
                           WHEN EXISTS (
                               SELECT 1 FROM "SearchEntryTerms" t
                               WHERE t."SearchEntryId" = e."Id"
                                 AND ((t."TermType" = 'Identifier' AND t."NormalizedTerm" = @exact)
                                   OR (@identifierKey <> '' AND t."TermType" = 'IdentifierKey' AND t."NormalizedTerm" = @identifierKey))
                           ) THEN 0
                           WHEN EXISTS (
                               SELECT 1 FROM "SearchEntryTerms" t
                               WHERE t."SearchEntryId" = e."Id"
                                 AND ((t."TermType" = 'Identifier' AND t."NormalizedTerm" LIKE @prefixLike AND NOT @wordIsKnownTerm)
                                   OR (LENGTH(@identifierKey) >= 3 AND t."TermType" = 'IdentifierKey' AND t."NormalizedTerm" LIKE @identifierKeyPrefixLike))
                           ) THEN 1
                           WHEN e."NormalizedTitle" = @exact THEN 2
                           WHEN @exactTokenTsQuery <> '' AND to_tsvector('simple', e."Title") @@ to_tsquery('simple', @exactTokenTsQuery) THEN 3
                           WHEN e."NormalizedTitle" LIKE @prefixLike THEN 4
                           WHEN @prefixTsQuery <> '' AND to_tsvector('simple', e."Title") @@ to_tsquery('simple', @prefixTsQuery) THEN 5
                           WHEN @wordIsKnownTerm AND EXISTS (
                               SELECT 1 FROM "SearchEntryTerms" t
                               WHERE t."SearchEntryId" = e."Id" AND t."TermType" = 'Identifier' AND t."NormalizedTerm" LIKE @prefixLike
                           ) THEN 5
                           WHEN @aliasTsQuery <> '' AND to_tsvector('simple', e."Title") @@ to_tsquery('simple', @aliasTsQuery) THEN 6
                           WHEN EXISTS (
                               SELECT 1 FROM "SearchEntryTerms" t
                               WHERE t."SearchEntryId" = e."Id" AND t."TermType" = 'Alias' AND t."NormalizedTerm" = @exact
                           ) THEN 7
                           WHEN EXISTS (
                               SELECT 1 FROM "SearchEntryTerms" t
                               WHERE t."SearchEntryId" = e."Id" AND t."TermType" = 'Alias' AND t."NormalizedTerm" LIKE @prefixLike
                           ) THEN 8
                           ELSE 9
                       END AS priority,
                       {TitleStart("e")} AS title_start,
                       CASE WHEN e."EntityType" = 'Project' THEN 0 ELSE 1 END AS entity_priority,
                       CASE WHEN e."EntityType" = e."CanonicalEntityType" AND e."EntityKey" = e."CanonicalEntityKey" THEN 0 ELSE 1 END AS canonical_order,
                       GREATEST(similarity(e."NormalizedTitle", @exact), word_similarity(@exact, e."NormalizedTitle")) AS fuzzy_score
                FROM candidate_ids c
                JOIN "SearchEntries" e ON e."Id" = c."Id"
            ), deduplicated AS (
                SELECT s.*,
                       ROW_NUMBER() OVER (
                           PARTITION BY s."CanonicalEntityType", s."CanonicalEntityKey"
                           ORDER BY s.priority, s.canonical_order, s.fuzzy_score DESC, s."UpdatedAtUtc" DESC, s."Id"
                       ) AS canonical_rank
                FROM scored s
            ), distinct_titles AS (
                SELECT d.*,
                       ROW_NUMBER() OVER (
                           PARTITION BY d."NormalizedTitle"
                           ORDER BY d.priority, d.entity_priority, d.title_start, d.fuzzy_score DESC, d."UpdatedAtUtc" DESC, d."Id"
                       ) AS title_rank
                FROM deduplicated d
                WHERE d.canonical_rank = 1
            )
            SELECT "Title", "Subtitle", "CanonicalUrl", "SourceModule", "ResultCategory", NULLIF("IdentifierText", '') AS "IdentifierText"
            FROM distinct_titles
            WHERE title_rank = 1
            ORDER BY priority, entity_priority, title_start, fuzzy_score DESC, "UpdatedAtUtc" DESC, "Id"
            LIMIT @take;
            """;
        Add(command, "indexVersion", _options.ProjectionVersion);
        Add(command, "minIndexVersion", _options.MinimumServableProjectionVersion);
        Add(command, "exact", terms.Exact);
        Add(command, "exactTokenTsQuery", terms.ExactTokenTsQuery);
        Add(command, "prefixTsQuery", terms.PrefixTsQuery);
        Add(command, "prefixLike", terms.PrefixLike);
        Add(command, "prefixLike160", terms.IndexedPrefixLike);
        Add(command, "identifierKey", terms.IdentifierKey);
        Add(command, "identifierKeyPrefixLike", terms.IdentifierKeyPrefixLike);
        // Kept at or above pg_trgm's default 0.3 so the GIN-backed % operator needs no SET LOCAL.
        Add(command, "aliasTsQuery", otherForms.AliasTsQuery);
        Add(command, "otherMeaningTsQuery", otherForms.OtherMeaningTsQuery);
        Add(command, "wordIsKnownTerm", otherForms.IsKnownTerm);
        Add(command, "suggestionFuzzyThreshold", Math.Max(_options.FuzzyThreshold, 0.42));
        Add(command, "branchLimit", SuggestionCandidatesPerBranch);
        Add(command, "take", take);

        var results = new List<SearchSuggestion>(take);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new SearchSuggestion(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return results;
    }

    /// <summary>
    /// pg_trgm's % / &lt;% operators use session thresholds (default 0.3 / 0.6), not the
    /// similarity() filter written next to them. SET LOCAL makes the configured thresholds
    /// govern the GIN-indexed operators for this transaction only (pooled connections
    /// are not affected).
    /// </summary>
    /// <summary>
    /// Sets the pg_trgm thresholds and, when given, the statement time limit for the rest of
    /// this transaction only (set_config(..., true) is SET LOCAL), so a pooled connection is
    /// never left changed.
    /// </summary>
    internal static async Task SetTrigramThresholdsAsync(
        DbConnection connection,
        DbTransaction transaction,
        double similarityThreshold,
        double wordSimilarityThreshold,
        CancellationToken cancellationToken,
        int? statementTimeoutSeconds = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = statementTimeoutSeconds is > 0
            ? """
                SELECT set_config('pg_trgm.similarity_threshold', @similarity, true),
                       set_config('pg_trgm.word_similarity_threshold', @wordSimilarity, true),
                       set_config('statement_timeout', @statementTimeout, true);
                """
            : """
                SELECT set_config('pg_trgm.similarity_threshold', @similarity, true),
                       set_config('pg_trgm.word_similarity_threshold', @wordSimilarity, true);
                """;
        Add(command, "similarity", Math.Clamp(similarityThreshold, 0d, 1d).ToString("0.###", CultureInfo.InvariantCulture));
        Add(command, "wordSimilarity", Math.Clamp(wordSimilarityThreshold, 0d, 1d).ToString("0.###", CultureInfo.InvariantCulture));
        if (statementTimeoutSeconds is > 0)
        {
            Add(command, "statementTimeout", (statementTimeoutSeconds.Value * 1000).ToString(CultureInfo.InvariantCulture));
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private SearchResult ToResult(SearchRow row, NormalizedSearchQuery query, IReadOnlyDictionary<string, string> stems)
    {
        // The body is matched by English stem, so the excerpt also looks for and marks a stem's
        // inflections ("accepted" for accept), and the card says where the match was.
        var stemList = SearchQueryStems.Usable(stems);
        var snippet = _highlight.BuildSnippet(row.StructuredText, row.NarrativeText, query.HighlightTerms, stemList, query.Expansions);
        var matchedField = SearchMatchEvidenceResolver.Resolve(
            query,
            row.Title,
            row.StructuredText,
            row.NarrativeText,
            row.MetadataJson,
            row.EntityType,
            row.Channels,
            stems);
        var related = (row.RelatedSources ?? string.Empty)
            .Split('·', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ParseRelatedResult)
            .Where(item => item is not null && !string.Equals(item.SourceModule, row.SourceModule, StringComparison.OrdinalIgnoreCase))
            .Cast<SearchRelatedResult>()
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.SourceModule, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new SearchResult(
            row.Id,
            row.EntityType,
            row.EntityKey,
            row.CanonicalEntityType,
            row.CanonicalEntityKey,
            row.ParentProjectId,
            row.SourceModule,
            row.ResultCategory,
            row.Title,
            _highlight.Highlight(row.Title, query.HighlightTerms, wholeWords: query.Expansions),
            SearchDisplayValueFormatter.Subtitle(row.Subtitle, row.Status),
            row.CanonicalUrl,
            snippet,
            _highlight.Highlight(snippet, query.HighlightTerms, stemList, query.Expansions),
            matchedField,
            row.EventDateUtc,
            row.FileType,
            SearchDisplayValueFormatter.Status(row.Status),
            row.FusionScore,
            row.GlobalRank,
            related,
            row.MetadataJson,
            row.Tier,
            row.Channels);
    }

    private static SearchCursorPosition ToCursorPosition(SearchRow row) => new(
        row.Tier,
        row.EntityPriority,
        row.FusionScore,
        row.EventDateUtc,
        row.UpdatedAtUtc,
        row.Id,
        row.GlobalRank);

    private static SearchRelatedResult? ParseRelatedResult(string value)
    {
        var separator = value.LastIndexOf(':');
        if (separator <= 0 || separator == value.Length - 1) return null;
        var source = value[..separator].Trim();
        if (!long.TryParse(value[(separator + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)) return null;
        // No chip whose list would be empty (none of the source's matches are in that project).
        return count <= 0 ? null : new SearchRelatedResult(source, source, count);
    }

    internal static bool ShouldOfferCorrection(NormalizedSearchQuery query, IReadOnlyList<SearchResultChannels> rows, long totalHits = long.MaxValue)
    {
        var tokenCount = query.Exact.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
        if (tokenCount == 0 || tokenCount > 6 || query.Exact.Length is < 3 or > 96) return false;

        // Offer "did you mean" whenever nothing on the first page matched lexically: either
        // no results, or only trigram look-alikes (however many there are). Also when a record or
        // two matched: a scanned document can hold the same mistake ("simulater"). The correction
        // itself leaves every word alone that enough records use.
        return totalHits < SearchCorrectionService.RecordsThatShowAWordIsRight || rows.All(row => !HasStrongLexicalChannel(row.Channels));
    }

    private static bool ShouldOfferCorrectionOnPage(NormalizedSearchQuery query, IReadOnlyList<SearchRow> rows, long totalHits) =>
        ShouldOfferCorrectionOnPage(query, rows.Select(row => new SearchResultChannels(row.Channels)).ToArray(), totalHits);

    /// <summary>
    /// Did-you-mean for a first page. Not on an empty tab whose search finds results under All
    /// (<paramref name="totalHits"/> counts every tab): the words are right, the tab is just
    /// empty, and All offers a correction if one is needed.
    /// </summary>
    /// <summary>
    /// What every result must hold when words were typed in quotation marks; empty when none were.
    /// Around an OR each side keeps its own words with its own phrase, so that a record cannot
    /// meet the words of one side and the phrase of the other.
    /// </summary>
    internal static string BuildPhraseRequirement(IReadOnlyList<SearchChoice> choices, IReadOnlyList<SearchAliasRule> aliases)
    {
        if (choices.All(choice => choice.PhraseTsQuery.Length == 0)) return string.Empty;
        if (choices.Count == 1) return choices[0].PhraseTsQuery;

        return string.Join(" | ", choices.Select(choice =>
        {
            var words = string.Join(" | ", SearchQueryNormalizer.AlphanumericVariants(choice.Words)
                .Prepend(choice.Words)
                .Select(SearchQueryNormalizer.BuildTokenTsQuery)
                .Append(SearchAliasQueryExpander.Expand(choice.Words, aliases).AliasTsQuery)
                .Where(query => query.Length > 0)
                .Select(query => $"({query})"));
            return choice.PhraseTsQuery.Length == 0 ? $"({words})" : $"(({words}) & {choice.PhraseTsQuery})";
        }));
    }

    internal static bool ShouldOfferCorrectionOnPage(NormalizedSearchQuery query, IReadOnlyList<SearchResultChannels> rows, long totalHits) =>
        !(rows.Count == 0 && totalHits > 0) && ShouldOfferCorrection(query, rows, totalHits);

    private static bool HasStrongLexicalChannel(string channels) =>
        channels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(channel => channel is not ("title_fuzzy" or "fuzzy"));

    private static string ScopeWhere(SearchSqlScope scope) =>
        $"""e."Generation" = (SELECT generation FROM state) AND e."IndexVersion" = (SELECT version FROM state) {scope.AuthorizationClause}""";

    private static string BuildSearchSql(SearchSqlScope scope, bool includeDetailedFacets)
    {
        var sourceFacetValue = includeDetailedFacets ? "(SELECT value::text FROM source_facets)" : "'{}'::text";
        var projectFacetValue = includeDetailedFacets ? "(SELECT value::text FROM project_facets)" : "'{}'::text";
        var statusFacetValue = includeDetailedFacets ? "(SELECT value::text FROM status_facets)" : "'{}'::text";
        var fileTypeFacetValue = includeDetailedFacets ? "(SELECT value::text FROM file_type_facets)" : "'{}'::text";
        var stageFacetValue = includeDetailedFacets ? "(SELECT value::text FROM stage_facets)" : "'{}'::text";
        var scopeWhere = ScopeWhere(scope);

        // Every channel reads "SearchEntries" directly with the active-generation and
        // authorization predicates inline, so PostgreSQL can drive it from the matching
        // index (btree equality/pattern, GIN tsvector, GIN trigram). No channel scans a
        // materialised copy of the whole authorised index. Wide text columns are read only
        // for the final page.
        //
        // Tiers (lower wins; equal tiers are ordered Project-first, then by fused score):
        //   0 exact identifier            1 exact title, identifier prefix
        //   2 title phrase, exact alias   3 alias title phrase, all title tokens, name, identifier number
        //   4 title token/word prefix, alias prefix, English-stemmed title match, all title tokens in either form
        //   5 any-field simple FTS        6 English body FTS, alias FTS        7 trigram fallback
        return $"""
        WITH state AS MATERIALIZED (
            SELECT "ActiveGeneration" AS generation, "IndexVersion" AS version
            FROM "SearchIndexState"
            WHERE "Id" = 1 AND "IndexVersion" BETWEEN @minIndexVersion AND @indexVersion
        ), query_stems AS MATERIALIZED (
            -- Each typed word with its English stem ("acceptance" → "accept"). Body text is
            -- matched by stem, so the excerpt is found, highlighted and explained by stem too.
            -- Where the excerpt starts: a typed word at the start of a word (as highlighted:
            -- "ir" is not in "their"), or a stem with one of the inflection endings "Found in"
            -- accepts (never "Stationery" for "stations"). anchor_pattern holds both;
            -- ^(.*?)(...) captures the text before the first hit, so its length gives the
            -- position on any PostgreSQL version.
            SELECT COALESCE(string_agg(DISTINCT w.word || '=' || w.stem, ' '), '') AS pairs,
                   '^(.*?)(' || COALESCE(
                       NULLIF(concat_ws('|',
                           string_agg(DISTINCT '\m' || regexp_replace(w.word, @regexSpecials, '\\\1', 'g'), '|'),
                           string_agg(DISTINCT '\m' || regexp_replace(w.stem, @regexSpecials, '\\\1', 'g') || '(?:' || @inflectionEndings || ')?\M', '|')
                               FILTER (WHERE LENGTH(w.stem) >= 3),
                           -- The other forms ("tank" for "tk"), whole words only.
                           (SELECT string_agg('\m' || replace(regexp_replace(LOWER(x.form), @regexSpecials, '\\\1', 'g'), ' ', '[\s-]+') || '\M', '|')
                            FROM unnest(@expansions) AS x(form))), ''),
                       '(?!)') || ')' AS anchor_pattern
            FROM (
                -- English stop words ("the", "of") return no lexeme: the English match ignores
                -- them, so they neither anchor the excerpt nor count as matches.
                SELECT word, (ts_lexize('english_stem', word))[1] AS stem
                FROM unnest(regexp_split_to_array(@exact, '\s+')) AS words(word)
                WHERE LENGTH(word) >= 2
                  AND cardinality(ts_lexize('english_stem', word)) > 0
            ) w
        ), exact_identifier AS (
            SELECT e."Id", 0 AS tier,
                   ROW_NUMBER() OVER (ORDER BY e."EventDateUtc" DESC NULLS LAST, e."UpdatedAtUtc" DESC, e."Id") AS channel_rank,
                   'exact_identifier'::text AS channel, 5.0::double precision AS weight
            FROM "SearchEntries" e
            WHERE {scopeWhere}
              AND e."Id" IN (
                  SELECT t."SearchEntryId"
                  FROM "SearchEntryTerms" t
                  WHERE (t."TermType" = 'Identifier' AND t."NormalizedTerm" = @exact)
                     OR (@identifierKey <> '' AND t."TermType" = 'IdentifierKey' AND t."NormalizedTerm" = @identifierKey))
        ), exact_title AS (
            SELECT e."Id", 1 AS tier,
                   ROW_NUMBER() OVER (ORDER BY e."EventDateUtc" DESC NULLS LAST, e."UpdatedAtUtc" DESC, e."Id") AS channel_rank,
                   'exact_title'::text AS channel, 4.5::double precision AS weight
            FROM "SearchEntries" e
            WHERE {scopeWhere}
              AND LEFT(e."NormalizedTitle", {PatternIndexPrefixLength}) = ANY(@exactTitlePrefixes)
              AND e."NormalizedTitle" = ANY(@exactTitles)
        ), identifier_prefix AS (
            SELECT x."Id", 1 AS tier,
                   ROW_NUMBER() OVER (ORDER BY x.term_length, x."UpdatedAtUtc" DESC, x."Id") AS channel_rank,
                   'identifier_prefix'::text AS channel, 4.0::double precision AS weight
            FROM (
                SELECT e."Id", e."UpdatedAtUtc", MIN(LENGTH(t."NormalizedTerm")) AS term_length
                FROM "SearchEntryTerms" t
                JOIN "SearchEntries" e ON e."Id" = t."SearchEntryId"
                WHERE LENGTH(@exact) >= 2
                  AND (
                      (t."TermType" = 'Identifier'
                       AND LEFT(t."NormalizedTerm", {PatternIndexPrefixLength}) LIKE @prefixLike160
                       AND t."NormalizedTerm" LIKE @prefixLike
                       AND t."NormalizedTerm" <> @exact)
                      OR (LENGTH(@identifierKey) >= 3
                       AND t."TermType" = 'IdentifierKey'
                       AND LEFT(t."NormalizedTerm", {PatternIndexPrefixLength}) LIKE @identifierKeyPrefixLike
                       AND t."NormalizedTerm" <> @identifierKey))
                  AND NOT EXISTS (
                      SELECT 1 FROM "SearchEntryTerms" x
                      WHERE x."SearchEntryId" = e."Id"
                        AND ((x."TermType" = 'Identifier' AND x."NormalizedTerm" = @exact)
                          OR (@identifierKey <> '' AND x."TermType" = 'IdentifierKey' AND x."NormalizedTerm" = @identifierKey)))
                  AND {scopeWhere}
                GROUP BY e."Id", e."UpdatedAtUtc"
            ) x
        ), title_phrase AS (
            SELECT e."Id", 2 AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY STRPOS(' ' || e."NormalizedTitle" || ' ', ' ' || @exact || ' '),
                                LENGTH(e."NormalizedTitle"),
                                e."UpdatedAtUtc" DESC,
                                e."Id") AS channel_rank,
                   'title_phrase'::text AS channel, 3.6::double precision AS weight
            FROM "SearchEntries" e
            WHERE {scopeWhere}
              AND @containsLike <> ''
              AND e."NormalizedTitle" LIKE @containsLike
              AND e."NormalizedTitle" <> @exact
              AND STRPOS(' ' || e."NormalizedTitle" || ' ', ' ' || @exact || ' ') > 0
        ), alias_matches AS (
            SELECT e."Id", 2 AS tier,
                   ROW_NUMBER() OVER (ORDER BY e."UpdatedAtUtc" DESC, e."Id") AS channel_rank,
                   'alias'::text AS channel, 3.0::double precision AS weight
            FROM "SearchEntries" e
            WHERE {scopeWhere}
              AND e."Id" IN (
                  SELECT t."SearchEntryId" FROM "SearchEntryTerms" t
                  WHERE t."TermType" = 'Alias' AND t."NormalizedTerm" = @exact)
        ), alias_title_phrase AS (
            SELECT e."Id", 3 AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY LENGTH(e."NormalizedTitle"), e."UpdatedAtUtc" DESC, e."Id") AS channel_rank,
                   'alias_title_phrase'::text AS channel, 3.15::double precision AS weight
            FROM "SearchEntries" e
            WHERE cardinality(@aliasPhrases) > 0
              AND {scopeWhere}
              AND EXISTS (
                  SELECT 1
                  FROM unnest(@aliasPhrases) AS phrases(phrase)
                  WHERE STRPOS(' ' || e."NormalizedTitle" || ' ', ' ' || phrase || ' ') > 0
              )
        ), alias_title_tokens AS (
            -- All the words are in the title, some in their other form: "tank simulator"
            -- and "TK T-72 Autoloader & Gunnery Sml".
            SELECT e."Id", 4 AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY ts_rank_cd(to_tsvector('simple', e."Title"), to_tsquery('simple', @aliasTsQuery)) DESC,
                                LENGTH(e."NormalizedTitle"), e."UpdatedAtUtc" DESC, e."Id") AS channel_rank,
                   'alias_title_tokens'::text AS channel, 1.8::double precision AS weight
            FROM "SearchEntries" e
            WHERE @aliasTsQuery <> ''
              AND {scopeWhere}
              AND e."SearchVectorSimple" @@ to_tsquery('simple', @aliasTsQuery)
              AND to_tsvector('simple', e."Title") @@ to_tsquery('simple', @aliasTsQuery)
              AND (@otherMeaningTsQuery = '' OR NOT e."SearchVectorEnglish" @@ to_tsquery('english', @otherMeaningTsQuery))
        ), title_tokens_exact AS (
            SELECT e."Id", 3 AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY ts_rank_cd(to_tsvector('simple', e."Title"), to_tsquery('simple', @exactTokenTsQuery)) DESC,
                                LENGTH(e."NormalizedTitle"), e."UpdatedAtUtc" DESC, e."Id") AS channel_rank,
                   'title_tokens_exact'::text AS channel, 2.8::double precision AS weight
            FROM "SearchEntries" e
            WHERE @exactTokenTsQuery <> ''
              AND {scopeWhere}
              AND e."SearchVectorSimple" @@ to_tsquery('simple', @exactTokenTsQuery)
              AND to_tsvector('simple', e."Title") @@ to_tsquery('simple', @exactTokenTsQuery)
              AND e."NormalizedTitle" <> @exact
              AND STRPOS(' ' || e."NormalizedTitle" || ' ', ' ' || @exact || ' ') = 0
        ), name_matches AS (
            SELECT x."Id", 3 AS tier,
                   ROW_NUMBER() OVER (ORDER BY x.exactness, x.term_length, x."UpdatedAtUtc" DESC, x."Id") AS channel_rank,
                   'name'::text AS channel, 1.75::double precision AS weight
            FROM (
                SELECT e."Id", e."UpdatedAtUtc",
                       MIN(CASE WHEN t."NormalizedTerm" = @exact THEN 0 ELSE 1 END) AS exactness,
                       MIN(LENGTH(t."NormalizedTerm")) AS term_length
                FROM "SearchEntryTerms" t
                JOIN "SearchEntries" e ON e."Id" = t."SearchEntryId"
                WHERE t."TermType" = 'Name'
                  AND (t."NormalizedTerm" = @exact
                       OR (LENGTH(@exact) >= 3
                           AND LEFT(t."NormalizedTerm", {PatternIndexPrefixLength}) LIKE @prefixLike160
                           AND t."NormalizedTerm" LIKE @prefixLike))
                  AND {scopeWhere}
                GROUP BY e."Id", e."UpdatedAtUtc"
            ) x
        ), identifier_number AS (
            SELECT x."Id", 3 AS tier,
                   ROW_NUMBER() OVER (ORDER BY x.term_length, x."UpdatedAtUtc" DESC, x."Id") AS channel_rank,
                   'identifier_number'::text AS channel, 1.5::double precision AS weight
            FROM (
                SELECT e."Id", e."UpdatedAtUtc", MIN(LENGTH(t."NormalizedTerm")) AS term_length
                FROM "SearchEntryTerms" t
                JOIN "SearchEntries" e ON e."Id" = t."SearchEntryId"
                WHERE @identifierDigits <> ''
                  AND t."TermType" = 'IdentifierKey'
                  AND t."NormalizedTerm" <> @identifierDigits
                  AND substring(t."NormalizedTerm" from '[0-9]+$') = @identifierDigits
                  AND {scopeWhere}
                GROUP BY e."Id", e."UpdatedAtUtc"
            ) x
        ), alias_prefix AS (
            SELECT x."Id", 4 AS tier,
                   ROW_NUMBER() OVER (ORDER BY x.term_length, x."UpdatedAtUtc" DESC, x."Id") AS channel_rank,
                   'alias_prefix'::text AS channel, 1.6::double precision AS weight
            FROM (
                SELECT e."Id", e."UpdatedAtUtc", MIN(LENGTH(t."NormalizedTerm")) AS term_length
                FROM "SearchEntryTerms" t
                JOIN "SearchEntries" e ON e."Id" = t."SearchEntryId"
                WHERE LENGTH(@exact) >= 2
                  AND t."TermType" = 'Alias'
                  AND LEFT(t."NormalizedTerm", {PatternIndexPrefixLength}) LIKE @prefixLike160
                  AND t."NormalizedTerm" LIKE @prefixLike
                  AND t."NormalizedTerm" <> @exact
                  AND {scopeWhere}
                GROUP BY e."Id", e."UpdatedAtUtc"
            ) x
        ), title_token_prefix AS (
            SELECT e."Id", @prefixTier AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY ts_rank_cd(to_tsvector('simple', e."Title"), to_tsquery('simple', @prefixTsQuery)) DESC,
                                LENGTH(e."NormalizedTitle"),
                                e."UpdatedAtUtc" DESC,
                                e."Id") AS channel_rank,
                   'title_token_prefix'::text AS channel, 2.05::double precision AS weight
            FROM "SearchEntries" e
            WHERE @prefixTsQuery <> ''
              AND {scopeWhere}
              AND e."SearchVectorSimple" @@ to_tsquery('simple', @prefixTsQuery)
              AND to_tsvector('simple', e."Title") @@ to_tsquery('simple', @prefixTsQuery)
        ), title_prefix AS (
            SELECT e."Id", 4 AS tier,
                   ROW_NUMBER() OVER (ORDER BY LENGTH(e."NormalizedTitle"), e."UpdatedAtUtc" DESC, e."Id") AS channel_rank,
                   'title_prefix'::text AS channel, 2.0::double precision AS weight
            FROM "SearchEntries" e
            WHERE {scopeWhere}
              AND LEFT(e."NormalizedTitle", {PatternIndexPrefixLength}) LIKE @prefixLike160
              AND e."NormalizedTitle" LIKE @prefixLike
              AND e."NormalizedTitle" <> @exact
        ), english_title AS (
            SELECT e."Id", 4 AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY ts_rank_cd(ts_filter(e."SearchVectorEnglish", {TitleWeightFilter}), websearch_to_tsquery('english', @webQuery)) DESC,
                                LENGTH(e."NormalizedTitle"),
                                e."UpdatedAtUtc" DESC,
                                e."Id") AS channel_rank,
                   'english_title'::text AS channel, 1.9::double precision AS weight
            FROM "SearchEntries" e
            WHERE {scopeWhere}
              AND e."SearchVectorEnglish" @@ websearch_to_tsquery('english', @webQuery)
              AND ts_filter(e."SearchVectorEnglish", {TitleWeightFilter}) @@ websearch_to_tsquery('english', @webQuery)
        ), simple_fts AS (
            SELECT e."Id", 5 AS tier,
                   ROW_NUMBER() OVER (ORDER BY ts_rank_cd(e."SearchVectorSimple", websearch_to_tsquery('simple', @webQuery)) DESC, e."UpdatedAtUtc" DESC, e."Id") AS channel_rank,
                   'simple_fts'::text AS channel, 1.25::double precision AS weight
            FROM "SearchEntries" e
            WHERE {scopeWhere}
              AND e."SearchVectorSimple" @@ websearch_to_tsquery('simple', @webQuery)
        ), alias_fts AS (
            SELECT e."Id", 6 AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY ts_rank_cd(e."SearchVectorSimple", to_tsquery('simple', @aliasTsQuery)) DESC,
                                e."UpdatedAtUtc" DESC,
                                e."Id") AS channel_rank,
                   'alias_fts'::text AS channel, 0.75::double precision AS weight
            FROM "SearchEntries" e
            WHERE @aliasTsQuery <> ''
              AND {scopeWhere}
              AND e."SearchVectorSimple" @@ to_tsquery('simple', @aliasTsQuery)
              AND (@otherMeaningTsQuery = '' OR NOT e."SearchVectorEnglish" @@ to_tsquery('english', @otherMeaningTsQuery))
        ), alias_english_fts AS (
            -- The other forms in the body text too, which only the English vector holds:
            -- without it "tk" missed the documents that "tank" found.
            SELECT e."Id", 6 AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY ts_rank_cd(e."SearchVectorEnglish", to_tsquery('english', @aliasTsQuery)) DESC,
                                e."UpdatedAtUtc" DESC,
                                e."Id") AS channel_rank,
                   'alias_english_fts'::text AS channel, 0.7::double precision AS weight
            FROM "SearchEntries" e
            WHERE @aliasTsQuery <> ''
              AND {scopeWhere}
              AND e."SearchVectorEnglish" @@ to_tsquery('english', @aliasTsQuery)
        ), english_fts AS (
            SELECT e."Id", 6 AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY (
                           ts_rank_cd(e."SearchVectorEnglish", websearch_to_tsquery('english', @webQuery))
                           * CASE
                               WHEN COALESCE(e."MetadataJson"->>'searchTextQuality', '') ~ '^(0(\.[0-9]+)?|1(\.0+)?)$'
                                   THEN GREATEST(.15::double precision, LEAST(1.0::double precision, (e."MetadataJson"->>'searchTextQuality')::double precision))
                               ELSE 1.0::double precision
                             END
                       ) DESC,
                       e."UpdatedAtUtc" DESC,
                       e."Id") AS channel_rank,
                   'english_fts'::text AS channel, .85::double precision AS weight
            FROM "SearchEntries" e
            WHERE {scopeWhere}
              AND e."SearchVectorEnglish" @@ websearch_to_tsquery('english', @webQuery)
        ), strong_candidate_count AS (
            -- Exact matches inside the active filters: one on another tab must not turn off
            -- near-miss matches for this one. Filters read "SearchEntries" columns as c.
            SELECT COUNT(*)::int AS value
            FROM (SELECT DISTINCT c."Id" FROM "SearchEntries" c JOIN (
                SELECT "Id" FROM exact_identifier
                UNION ALL SELECT "Id" FROM exact_title
                UNION ALL SELECT "Id" FROM identifier_prefix
                UNION ALL SELECT "Id" FROM title_phrase
                UNION ALL SELECT "Id" FROM alias_matches
                UNION ALL SELECT "Id" FROM alias_title_phrase
                UNION ALL SELECT "Id" FROM alias_title_tokens
                UNION ALL SELECT "Id" FROM title_tokens_exact
                UNION ALL SELECT "Id" FROM name_matches
                UNION ALL SELECT "Id" FROM identifier_number
                UNION ALL SELECT "Id" FROM alias_prefix
                UNION ALL SELECT "Id" FROM title_token_prefix
                UNION ALL SELECT "Id" FROM title_prefix
                UNION ALL SELECT "Id" FROM english_title
                UNION ALL SELECT "Id" FROM simple_fts
                UNION ALL SELECT "Id" FROM alias_fts
                UNION ALL SELECT "Id" FROM alias_english_fts
                UNION ALL SELECT "Id" FROM english_fts
            ) strong ON strong."Id" = c."Id" WHERE TRUE {scope.ResultFilterClause}
              -- Excluded records must not turn off near-miss matching either.
              AND (@excludeTsQuery = ''
                   OR NOT (c."SearchVectorSimple" @@ to_tsquery('simple', @excludeTsQuery)
                           OR c."SearchVectorEnglish" @@ to_tsquery('english', @excludeTsQuery)))
              AND (@phraseTsQuery = ''
                   OR c."SearchVectorSimple" @@ to_tsquery('simple', @phraseTsQuery)
                   OR c."SearchVectorEnglish" @@ to_tsquery('english', @phraseTsQuery))) d
        ), title_fuzzy AS (
            -- % and <% honour pg_trgm.similarity_threshold / word_similarity_threshold, which the
            -- engine sets per transaction from FuzzyThreshold / FuzzyWordSimilarityThreshold.
            SELECT e."Id", {NearMissTier} AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY GREATEST(similarity(e."NormalizedTitle", @exact), word_similarity(@exact, e."NormalizedTitle")) DESC,
                                e."UpdatedAtUtc" DESC, e."Id") AS channel_rank,
                   'title_fuzzy'::text AS channel, 0.5::double precision AS weight
            FROM "SearchEntries" e
            WHERE LENGTH(@exact) >= 4
              AND (SELECT value FROM strong_candidate_count) < @fuzzyStrongThreshold
              AND {scopeWhere}
              AND (e."NormalizedTitle" % @exact OR @exact <% e."NormalizedTitle")
              -- Words too short to compare must be in the record as they are, in either form:
              -- "Zen Technologies" listed every "Transfer of Technology" record.
              AND (numnode(to_tsquery('english', @shortWordsTsQuery)) = 0
                   OR e."SearchVectorSimple" @@ to_tsquery('simple', @shortWordsTsQuery)
                   OR e."SearchVectorEnglish" @@ to_tsquery('english', @shortWordsTsQuery))
        ), fuzzy_matches AS (
            -- Every query token must have a close word somewhere in the record. Word
            -- similarity, unlike similarity(), does not decay with the record's length.
            SELECT e."Id", {NearMissTier} AS tier,
                   ROW_NUMBER() OVER (
                       ORDER BY (SELECT SUM(word_similarity(q.token, e."FuzzyText")) FROM unnest(@fuzzyTokens) AS q(token)) DESC,
                                e."UpdatedAtUtc" DESC, e."Id") AS channel_rank,
                   'fuzzy'::text AS channel, 0.45::double precision AS weight
            FROM "SearchEntries" e
            WHERE @fuzzyLead <> ''
              AND (SELECT value FROM strong_candidate_count) < @fuzzyStrongThreshold
              AND {scopeWhere}
              AND @fuzzyLead <% e."FuzzyText"
              AND NOT EXISTS (
                  SELECT 1 FROM unnest(@fuzzyTokens) AS q(token)
                  WHERE NOT (q.token <% e."FuzzyText"))
              AND (numnode(to_tsquery('english', @shortWordsTsQuery)) = 0
                   OR e."SearchVectorSimple" @@ to_tsquery('simple', @shortWordsTsQuery)
                   OR e."SearchVectorEnglish" @@ to_tsquery('english', @shortWordsTsQuery))
        ), channels AS (
            SELECT * FROM exact_identifier
            UNION ALL SELECT * FROM exact_title
            UNION ALL SELECT * FROM identifier_prefix
            UNION ALL SELECT * FROM title_phrase
            UNION ALL SELECT * FROM alias_matches
            UNION ALL SELECT * FROM alias_title_phrase
            UNION ALL SELECT * FROM alias_title_tokens
            UNION ALL SELECT * FROM title_tokens_exact
            UNION ALL SELECT * FROM name_matches
            UNION ALL SELECT * FROM identifier_number
            UNION ALL SELECT * FROM alias_prefix
            UNION ALL SELECT * FROM title_token_prefix
            UNION ALL SELECT * FROM title_prefix
            UNION ALL SELECT * FROM english_title
            UNION ALL SELECT * FROM simple_fts
            UNION ALL SELECT * FROM alias_fts
            UNION ALL SELECT * FROM alias_english_fts
            UNION ALL SELECT * FROM english_fts
            UNION ALL SELECT * FROM title_fuzzy
            UNION ALL SELECT * FROM fuzzy_matches
        ), fused AS (
            SELECT "Id",
                   MIN(tier) AS tier,
                   SUM(weight / (@rrfK + channel_rank)) AS fusion_score,
                   STRING_AGG(DISTINCT channel, ',') AS channels
            FROM channels
            GROUP BY "Id"
        ), candidate_scored AS (
            -- Narrow columns only: clustering, facets and ordering sort every candidate, so
            -- text and metadata are read for the final page (and the stage filter and facet).
            -- The score is rounded so a keyset cursor compares it exactly across executions.
            SELECT e."Id", e."EntityType", e."EntityKey", e."CanonicalEntityType", e."CanonicalEntityKey", e."ParentProjectId",
                   e."SourceModule", e."ResultCategory", e."Status", e."FileType", e."EventDateUtc", e."UpdatedAtUtc",
                   f.tier,
                   CASE WHEN e."EntityType" = 'Project' THEN 0 ELSE 1 END AS entity_priority,
                   CASE WHEN e."EntityType" = e."CanonicalEntityType" AND e."EntityKey" = e."CanonicalEntityKey" THEN 0 ELSE 1 END AS canonical_order,
                   ROUND((f.fusion_score + CASE
                       WHEN e."EntityType" = e."CanonicalEntityType" AND e."EntityKey" = e."CanonicalEntityKey"
                           THEN @canonicalEntityBoost
                       ELSE 0::double precision
                   END)::numeric, 9)::double precision AS fusion_score,
                   f.channels
            FROM fused f
            JOIN "SearchEntries" e ON e."Id" = f."Id"
            -- Records with an excluded word ("-drone") are left out of results, counts and
            -- facets; English as well as exact words, so "-drone" also drops "drones".
            WHERE (@excludeTsQuery = ''
               OR NOT (e."SearchVectorSimple" @@ to_tsquery('simple', @excludeTsQuery)
                       OR e."SearchVectorEnglish" @@ to_tsquery('english', @excludeTsQuery)))
              -- And only records with the words typed in quotation marks, together.
              AND (@phraseTsQuery = ''
                   OR e."SearchVectorSimple" @@ to_tsquery('simple', @phraseTsQuery)
                   OR e."SearchVectorEnglish" @@ to_tsquery('english', @phraseTsQuery))
        ), match_stamp AS (
            -- Every matching record (before filters, which apply after fusion). Re-indexing
            -- deletes and re-inserts an entry under a new id, so this changes exactly when
            -- the ranked order can have changed; a cursor from before must not continue.
            SELECT LEFT(md5(COUNT(*)::text || ':' || COALESCE(SUM("Id"), 0)::text), 16) AS value
            FROM candidate_scored
        ), filtered_candidates AS (
            SELECT c.*
            FROM candidate_scored c
            WHERE TRUE {scope.ResultFilterClause}
        ), clustered AS (
            -- One row per canonical entity. The entity's own record (the Project itself, not
            -- its ToT/Training/Proliferation/IPR row) represents the cluster whenever it
            -- matched, unless another member is a strictly better exact (tier 0/1) hit. The
            -- cluster is ranked by the best evidence of any member.
            SELECT x."Id", x."EntityType", x."EntityKey", x."CanonicalEntityType", x."CanonicalEntityKey", x."ParentProjectId",
                   x."SourceModule", x."ResultCategory", x."Status", x."FileType", x."EventDateUtc", x."UpdatedAtUtc",
                   x.cluster_tier AS tier, x.entity_priority, x.cluster_score AS fusion_score, x.channels
            FROM (
                SELECT c.*,
                       ROW_NUMBER() OVER (
                           PARTITION BY c."CanonicalEntityType", c."CanonicalEntityKey"
                           ORDER BY LEAST(c.tier, 2), c.canonical_order, c.tier, c.fusion_score DESC, c."EventDateUtc" DESC NULLS LAST, c."UpdatedAtUtc" DESC, c."Id"
                       ) AS cluster_rank,
                       MIN(c.tier) OVER (PARTITION BY c."CanonicalEntityType", c."CanonicalEntityKey") AS cluster_tier,
                       MAX(c.fusion_score) OVER (PARTITION BY c."CanonicalEntityType", c."CanonicalEntityKey") AS cluster_score
                FROM filtered_candidates c
            ) x
            WHERE x.cluster_rank = 1
        ), ranked AS (
            SELECT c.*,
                   ROW_NUMBER() OVER (
                       ORDER BY c.tier, c.entity_priority, c.fusion_score DESC, c."EventDateUtc" DESC NULLS LAST, c."UpdatedAtUtc" DESC, c."Id"
                   ) AS global_rank
            FROM clustered c
        ), category_facet_candidates AS (
            SELECT c.* FROM candidate_scored c WHERE TRUE {scope.CategoryFacetFilterClause}
        ), category_facets AS (
            -- Counts use a DISTINCT subquery, not COUNT(DISTINCT ...): PostgreSQL always
            -- sorts for COUNT(DISTINCT), with the text collation, while DISTINCT can hash.
            SELECT COALESCE(jsonb_object_agg("ResultCategory", item_count), jsonb_build_object()) AS value
            FROM (
                SELECT "ResultCategory", COUNT(*) AS item_count
                FROM (
                    SELECT DISTINCT "ResultCategory", "CanonicalEntityType", "CanonicalEntityKey"
                    FROM category_facet_candidates
                ) d
                GROUP BY "ResultCategory"
            ) x
        ), source_facet_candidates AS (
            SELECT c.* FROM candidate_scored c WHERE TRUE {scope.SourceFacetFilterClause}
        ), source_facets AS (
            SELECT COALESCE(jsonb_object_agg("SourceModule", item_count), jsonb_build_object()) AS value
            FROM (
                SELECT "SourceModule", COUNT(*) AS item_count
                FROM (
                    SELECT DISTINCT "SourceModule", "CanonicalEntityType", "CanonicalEntityKey"
                    FROM source_facet_candidates
                ) d
                GROUP BY "SourceModule"
            ) x
        ), status_facet_candidates AS (
            SELECT c.* FROM candidate_scored c WHERE TRUE {scope.StatusFacetFilterClause}
        ), status_facets AS (
            SELECT COALESCE(jsonb_object_agg("Status", item_count), jsonb_build_object()) AS value
            FROM (
                SELECT "Status", COUNT(*) AS item_count
                FROM (
                    SELECT DISTINCT "Status", "CanonicalEntityType", "CanonicalEntityKey"
                    FROM status_facet_candidates
                    WHERE NULLIF("Status", '') IS NOT NULL
                ) d
                GROUP BY "Status"
            ) x
        ), file_type_facet_candidates AS (
            SELECT c.* FROM candidate_scored c WHERE TRUE {scope.FileTypeFacetFilterClause}
        ), file_type_facets AS (
            SELECT COALESCE(jsonb_object_agg("FileType", item_count), jsonb_build_object()) AS value
            FROM (
                SELECT "FileType", COUNT(*) AS item_count
                FROM (
                    SELECT DISTINCT "FileType", "CanonicalEntityType", "CanonicalEntityKey"
                    FROM file_type_facet_candidates
                    WHERE NULLIF("FileType", '') IS NOT NULL
                ) d
                GROUP BY "FileType"
            ) x
        ), stage_facet_candidates AS (
            SELECT c.* FROM candidate_scored c WHERE TRUE {scope.StageFacetFilterClause}
        ), stage_facet_values AS (
            SELECT DISTINCT c."CanonicalEntityType", c."CanonicalEntityKey", s.stage
            FROM stage_facet_candidates c
            JOIN "SearchEntries" m ON m."Id" = c."Id"
            CROSS JOIN LATERAL (
                SELECT NULLIF(m."MetadataJson"->>'currentStage', '') AS stage
                UNION
                SELECT NULLIF(value, '') AS stage
                FROM jsonb_array_elements_text(
                    CASE
                        WHEN jsonb_typeof(m."MetadataJson"->'projectStages') = 'array'
                            THEN m."MetadataJson"->'projectStages'
                        ELSE '[]'::jsonb
                    END) value
            ) s
            WHERE s.stage IS NOT NULL
        ), stage_facets AS (
            SELECT COALESCE(jsonb_object_agg(stage, item_count), jsonb_build_object()) AS value
            FROM (
                SELECT stage, COUNT(*) AS item_count
                FROM stage_facet_values
                GROUP BY stage
            ) x
        ), project_facet_candidates AS (
            SELECT c.* FROM candidate_scored c WHERE TRUE {scope.ProjectFacetFilterClause}
        ), project_facet_counts AS (
            SELECT f."ParentProjectId", COUNT(*) AS item_count
            FROM (
                SELECT DISTINCT "ParentProjectId", "CanonicalEntityType", "CanonicalEntityKey"
                FROM project_facet_candidates
                WHERE "ParentProjectId" IS NOT NULL
            ) f
            GROUP BY f."ParentProjectId"
        ), project_facet_rows AS (
            SELECT f."ParentProjectId"::text AS value,
                   COALESCE(p."Title", 'Project ' || f."ParentProjectId"::text) AS label,
                   f.item_count
            FROM project_facet_counts f
            LEFT JOIN LATERAL (
                SELECT e."Title"
                FROM "SearchEntries" e
                WHERE e."EntityType" = 'Project'
                  AND e."EntityKey" = f."ParentProjectId"::text
                  AND {scopeWhere}
                LIMIT 1
            ) p ON TRUE
        ), project_facets AS (
            SELECT COALESCE(
                jsonb_object_agg(value, jsonb_build_object('label', label, 'count', item_count)),
                jsonb_build_object()) AS value
            FROM project_facet_rows
        ), summary AS (
            SELECT
                (SELECT COUNT(*) FROM (SELECT DISTINCT c."CanonicalEntityType", c."CanonicalEntityKey" FROM category_facet_candidates c) d) AS "TotalHits",
                (SELECT COUNT(*) FROM ranked) AS "FilteredHits",
                (SELECT value FROM match_stamp) AS "MatchStamp",
                (SELECT pairs FROM query_stems) AS "QueryStems",
                (SELECT value::text FROM category_facets) AS "CategoryFacets",
                {sourceFacetValue} AS "SourceFacets",
                {projectFacetValue} AS "ProjectFacets",
                {statusFacetValue} AS "StatusFacets",
                {fileTypeFacetValue} AS "FileTypeFacets",
                {stageFacetValue} AS "StageFacets"
        ), page AS (
            -- Keyset continuation: rows strictly after the previous page's last row in the
            -- ranked order. If the matching records changed since that page, the order may
            -- have moved and continuing could skip or repeat rows: start from the top.
            SELECT r.*
            FROM ranked r
            WHERE @facetsOnly = FALSE
              AND (
                  @hasAfter = FALSE
                  OR (@afterStamp <> '' AND @afterStamp <> (SELECT value FROM match_stamp))
                  OR r.tier > @afterTier
                  OR (r.tier = @afterTier AND (
                      r.entity_priority > @afterPriority
                      OR (r.entity_priority = @afterPriority AND (
                          r.fusion_score < @afterScore
                          OR (r.fusion_score = @afterScore AND (
                              COALESCE(r."EventDateUtc", '-infinity'::timestamptz)
                                  < CASE WHEN @afterEventIsNull THEN '-infinity'::timestamptz ELSE @afterEvent END
                              OR (COALESCE(r."EventDateUtc", '-infinity'::timestamptz)
                                  = CASE WHEN @afterEventIsNull THEN '-infinity'::timestamptz ELSE @afterEvent END
                                  AND (
                                      r."UpdatedAtUtc" < @afterUpdated
                                      OR (r."UpdatedAtUtc" = @afterUpdated AND r."Id" > @afterId))))))))))
            ORDER BY r.global_rank
            LIMIT @take
        ), paged_results AS (
            SELECT p."Id", p."EntityType", p."EntityKey", p."CanonicalEntityType", p."CanonicalEntityKey", p."ParentProjectId",
                   p."SourceModule", p."ResultCategory", e."Title", e."Subtitle", e."CanonicalUrl",
                   LEFT(COALESCE(e."StructuredText", ''), @maxSnippetSourceCharacters) AS "StructuredText",
                   CASE
                       WHEN e."NarrativeText" IS NULL THEN NULL
                       ELSE LEFT(
                               ts_headline('english',
                                   -- A bounded window around the first hit of any typed word or
                                   -- its stem, never the whole OCR body (documents can hold
                                   -- hundreds of KB). English, like the match: a body that
                                   -- says "accepted" for "acceptance" still gets its excerpt.
                                   SUBSTRING(e."NarrativeText"
                                       FROM GREATEST(1, w.first_hit - @headlineLeadCharacters)
                                       FOR @headlineWindowCharacters),
                                   -- Any typed word, not all of them: with an AND query ts_headline
                                   -- only builds fragments around a passage holding every word, and
                                   -- falls back to the opening words when they are far apart.
                                   -- The other forms count too: "tk" may match only as "tank".
                                   replace(websearch_to_tsquery('english', @webQuery)::text, ' & ', ' | ')::tsquery
                                       || to_tsquery('english', @expansionsTsQuery),
                                   -- No markers: highlighting is done in C#, and stripping "<<"/">>"
                                   -- markers afterwards also deleted real ones in the text.
                                   'StartSel="",StopSel="",MaxWords=60,MinWords=15,ShortWord=2,MaxFragments=2,FragmentDelimiter=...'),
                           @maxSnippetSourceCharacters)
                   END AS "NarrativeText",
                   p."Status", p."FileType", p."EventDateUtc", p."UpdatedAtUtc", e."MetadataJson"::text AS "MetadataJson",
                   p.tier, p.entity_priority, p.fusion_score, p.channels, p.global_rank::int AS "GlobalRank", r.related_sources AS "RelatedSources"
            FROM page p
            JOIN "SearchEntries" e ON e."Id" = p."Id"
            -- Related chips, for this page's results only. A chip opens its source within the
            -- result's project (Source + Project, which filters on ParentProjectId), or the
            -- whole source when the result has no project, as the page builds the link; its
            -- count is what that list shows: matching records of the source there, one per
            -- cluster. DISTINCT subqueries, not COUNT(DISTINCT), which always sorts.
            LEFT JOIN LATERAL (
                SELECT STRING_AGG(m."SourceModule" || ':' || n.source_count::text, ' · ' ORDER BY n.source_count DESC, m."SourceModule") AS related_sources
                FROM (
                    SELECT COALESCE(p."ParentProjectId",
                                    CASE WHEN p."CanonicalEntityType" = 'Project' AND p."CanonicalEntityKey" ~ '^[0-9]+$' AND LENGTH(p."CanonicalEntityKey") < 10
                                         THEN p."CanonicalEntityKey"::int END) AS link_project
                ) l
                CROSS JOIN (
                    SELECT DISTINCT c."SourceModule"
                    FROM candidate_scored c
                    WHERE c."CanonicalEntityType" = p."CanonicalEntityType" AND c."CanonicalEntityKey" = p."CanonicalEntityKey"
                ) m
                CROSS JOIN LATERAL (
                    SELECT COUNT(*) AS source_count
                    FROM (
                        SELECT DISTINCT o."CanonicalEntityType", o."CanonicalEntityKey"
                        FROM candidate_scored o
                        WHERE o."SourceModule" = m."SourceModule"
                          AND (l.link_project IS NULL OR o."ParentProjectId" = l.link_project)
                    ) d
                ) n
                WHERE n.source_count > 0
            ) r ON TRUE
            -- Where the excerpt starts: the first word-start hit of a typed word or stem
            -- inflection (anchor_pattern). One regular expression per row over the body,
            -- lower-cased once.
            CROSS JOIN LATERAL (
                SELECT COALESCE(LENGTH(substring(LOWER(e."NarrativeText") FROM (SELECT anchor_pattern FROM query_stems))) + 1, 0) AS first_hit
            ) w
        )
        SELECT s."TotalHits", s."FilteredHits", s."MatchStamp", s."QueryStems", s."CategoryFacets", s."SourceFacets", s."ProjectFacets",
               s."StatusFacets", s."FileTypeFacets", s."StageFacets",
               p."Id", p."EntityType", p."EntityKey", p."CanonicalEntityType", p."CanonicalEntityKey", p."ParentProjectId",
               p."SourceModule", p."ResultCategory", p."Title", p."Subtitle", p."CanonicalUrl",
               p."StructuredText", p."NarrativeText", p."Status", p."FileType", p."EventDateUtc", p."UpdatedAtUtc", p."MetadataJson",
               p.tier, p.entity_priority, p.fusion_score, p.channels, p."GlobalRank", p."RelatedSources"
        FROM summary s
        LEFT JOIN paged_results p ON TRUE
        ORDER BY p."GlobalRank" NULLS LAST;
        """;
    }

    private static SearchRow ReadRow(DbDataReader reader) => new(
        reader.GetInt64(reader.GetOrdinal("Id")),
        reader.GetString(reader.GetOrdinal("EntityType")),
        reader.GetString(reader.GetOrdinal("EntityKey")),
        reader.GetString(reader.GetOrdinal("CanonicalEntityType")),
        reader.GetString(reader.GetOrdinal("CanonicalEntityKey")),
        NullableInt(reader, "ParentProjectId"),
        reader.GetString(reader.GetOrdinal("SourceModule")),
        reader.GetString(reader.GetOrdinal("ResultCategory")),
        reader.GetString(reader.GetOrdinal("Title")),
        NullableString(reader, "Subtitle"),
        reader.GetString(reader.GetOrdinal("CanonicalUrl")),
        NullableString(reader, "StructuredText"),
        NullableString(reader, "NarrativeText"),
        NullableString(reader, "Status"),
        NullableString(reader, "FileType"),
        NullableDateTimeOffset(reader, "EventDateUtc"),
        reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("UpdatedAtUtc")),
        NullableString(reader, "MetadataJson"),
        reader.GetInt32(reader.GetOrdinal("tier")),
        reader.GetInt32(reader.GetOrdinal("entity_priority")),
        reader.GetDouble(reader.GetOrdinal("fusion_score")),
        reader.GetString(reader.GetOrdinal("channels")),
        reader.GetInt32(reader.GetOrdinal("GlobalRank")),
        NullableString(reader, "RelatedSources"));

    private static IReadOnlyList<SearchFacetValue> ParseFacets(DbDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        if (reader.IsDBNull(ordinal)) return Array.Empty<SearchFacetValue>();
        try
        {
            using var document = JsonDocument.Parse(reader.GetString(ordinal));
            return document.RootElement.EnumerateObject()
                .Select(property =>
                {
                    if (property.Value.ValueKind == JsonValueKind.Object)
                    {
                        var count = property.Value.TryGetProperty("count", out var countNode) ? countNode.GetInt64() : 0;
                        var label = property.Value.TryGetProperty("label", out var labelNode) ? labelNode.GetString() : null;
                        return new SearchFacetValue(property.Name, count, label);
                    }

                    return new SearchFacetValue(property.Name, property.Value.GetInt64());
                })
                .OrderByDescending(value => value.Count)
                .ThenBy(value => value.Label ?? value.Value, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (JsonException)
        {
            return Array.Empty<SearchFacetValue>();
        }
    }

    private static SearchSqlScope BuildScopeSql(
        DbCommand command,
        SearchAccessContext access,
        IReadOnlyList<string>? categories,
        IReadOnlyList<string>? sources,
        IReadOnlyList<int>? projectIds,
        IReadOnlyList<string>? statuses,
        IReadOnlyList<string>? fileTypes,
        IReadOnlyList<string>? stages,
        DateOnly? dateFrom,
        DateOnly? dateTo)
    {
        var authorization = SearchAuthorizationSql.Build(command, access);

        var filters = new Dictionary<SearchFilterDimension, string?>
        {
            [SearchFilterDimension.Category] = BuildListFilter(command, "ResultCategory", "category", categories),
            [SearchFilterDimension.Source] = BuildListFilter(command, "SourceModule", "source", sources),
            [SearchFilterDimension.Project] = BuildProjectFilter(command, projectIds),
            [SearchFilterDimension.Status] = BuildListFilter(command, "Status", "status", statuses),
            [SearchFilterDimension.FileType] = BuildListFilter(command, "FileType", "fileType", fileTypes),
            [SearchFilterDimension.Stage] = BuildStageFilter(command, stages),
            [SearchFilterDimension.Date] = BuildDateFilter(command, dateFrom, dateTo)
        };

        string Combine(SearchFilterDimension? exclude = null)
        {
            var parts = filters
                .Where(pair => pair.Key != exclude && !string.IsNullOrWhiteSpace(pair.Value))
                .Select(pair => pair.Value!)
                .ToArray();
            return parts.Length == 0 ? string.Empty : $" AND {string.Join(" AND ", parts)}";
        }

        return new SearchSqlScope(
            authorization,
            Combine(),
            Combine(SearchFilterDimension.Category),
            Combine(SearchFilterDimension.Source),
            Combine(SearchFilterDimension.Project),
            Combine(SearchFilterDimension.Status),
            Combine(SearchFilterDimension.FileType),
            Combine(SearchFilterDimension.Stage));
    }

    private static string? BuildListFilter(
        DbCommand command,
        string column,
        string prefix,
        IReadOnlyList<string>? values)
    {
        var effective = values?
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToArray();
        if (effective is not { Length: > 0 }) return null;

        var names = new List<string>(effective.Length);
        for (var index = 0; index < effective.Length; index++)
        {
            var name = $"{prefix}{index}";
            Add(command, name, effective[index]);
            names.Add($"@{name}");
        }
        // Ignoring case, as the values are de-duplicated: "ipr" in a hand-edited URL is "IPR".
        return $"LOWER(c.\"{column}\") IN ({string.Join(",", names.Select(name => $"LOWER({name})"))})";
    }

    private static string? BuildProjectFilter(DbCommand command, IReadOnlyList<int>? projectIds)
    {
        var effective = projectIds?.Where(value => value > 0).Distinct().Take(20).ToArray();
        if (effective is not { Length: > 0 }) return null;

        var names = new List<string>(effective.Length);
        for (var index = 0; index < effective.Length; index++)
        {
            var name = $"project{index}";
            Add(command, name, effective[index]);
            names.Add($"@{name}");
        }
        return $"c.\"ParentProjectId\" IN ({string.Join(",", names)})";
    }

    private static string? BuildStageFilter(DbCommand command, IReadOnlyList<string>? stages)
    {
        var effective = stages?
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToArray();
        if (effective is not { Length: > 0 }) return null;

        var names = new List<string>(effective.Length);
        for (var index = 0; index < effective.Length; index++)
        {
            var name = $"stage{index}";
            Add(command, name, effective[index]);
            names.Add($"@{name}");
        }
        var inList = string.Join(",", names);
        // Candidate rows carry no metadata (see candidate_scored); read it for this filter only.
        return $"EXISTS (SELECT 1 FROM \"SearchEntries\" m WHERE m.\"Id\" = c.\"Id\" AND (COALESCE(m.\"MetadataJson\"->>'currentStage', '') IN ({inList}) OR EXISTS (SELECT 1 FROM jsonb_array_elements_text(CASE WHEN jsonb_typeof(m.\"MetadataJson\"->'projectStages') = 'array' THEN m.\"MetadataJson\"->'projectStages' ELSE '[]'::jsonb END) stage(value) WHERE stage.value IN ({inList}))))";
    }

    // Dates are days in IST, as everywhere else in PRISM: "from 15 Nov" starts at 15 Nov 00:00
    // IST (14 Nov 18:30 UTC). Date-only values are stored at UTC midnight, which falls inside
    // the same IST day, so they keep filtering by their date.
    private static DateTime IstMidnightUtc(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), TimeZoneHelper.GetIst());

    private static string? BuildDateFilter(DbCommand command, DateOnly? dateFrom, DateOnly? dateTo)
    {
        var parts = new List<string>();
        if (dateFrom.HasValue)
        {
            Add(command, "dateFrom", IstMidnightUtc(dateFrom.Value));
            parts.Add("c.\"EventDateUtc\" >= @dateFrom");
        }
        if (dateTo.HasValue)
        {
            if (dateTo.Value == DateOnly.MaxValue)
            {
                Add(command, "dateToInclusive", DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc));
                parts.Add("c.\"EventDateUtc\" <= @dateToInclusive");
            }
            else
            {
                Add(command, "dateToExclusive", IstMidnightUtc(dateTo.Value.AddDays(1)));
                parts.Add("c.\"EventDateUtc\" < @dateToExclusive");
            }
        }
        return parts.Count == 0 ? null : $"({string.Join(" AND ", parts)})";
    }

    private static string BuildCursorKey(
        string query,
        IReadOnlyList<string>? categories,
        IReadOnlyList<string>? sources,
        IReadOnlyList<int>? projectIds,
        IReadOnlyList<string>? statuses,
        IReadOnlyList<string>? fileTypes,
        IReadOnlyList<string>? stages,
        DateOnly? dateFrom,
        DateOnly? dateTo)
    {
        static string Normalize(IReadOnlyList<string>? values) => string.Join(
            '\u001F',
            (values ?? Array.Empty<string>())
                .Where(static value => !string.IsNullOrWhiteSpace(value))
                .Select(static value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase));
        static string NormalizeIds(IReadOnlyList<int>? values) => string.Join(',', (values ?? Array.Empty<int>()).Where(value => value > 0).Distinct().OrderBy(value => value));

        return $"{query.Trim()}\u001EC:{Normalize(categories)}\u001ES:{Normalize(sources)}\u001EP:{NormalizeIds(projectIds)}\u001EST:{Normalize(statuses)}\u001EFT:{Normalize(fileTypes)}\u001ESG:{Normalize(stages)}\u001EDF:{dateFrom:yyyy-MM-dd}\u001EDT:{dateTo:yyyy-MM-dd}";
    }

    private static string CreateDiagnosticId() => Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();

    private static string Fingerprint(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value ?? string.Empty));
        return Convert.ToHexString(bytes.AsSpan(0, 6));
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = $"@{name}";
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static int? NullableInt(DbDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    private static string? NullableString(DbDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static DateTimeOffset? NullableDateTimeOffset(DbDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);
    }

    private sealed record SearchSqlScope(
        string AuthorizationClause,
        string ResultFilterClause,
        string CategoryFacetFilterClause,
        string SourceFacetFilterClause,
        string ProjectFacetFilterClause,
        string StatusFacetFilterClause,
        string FileTypeFacetFilterClause,
        string StageFacetFilterClause);

    private enum SearchFilterDimension
    {
        Category,
        Source,
        Project,
        Status,
        FileType,
        Stage,
        Date
    }

    private sealed record SearchRow(
        long Id,
        string EntityType,
        string EntityKey,
        string CanonicalEntityType,
        string CanonicalEntityKey,
        int? ParentProjectId,
        string SourceModule,
        string ResultCategory,
        string Title,
        string? Subtitle,
        string CanonicalUrl,
        string? StructuredText,
        string? NarrativeText,
        string? Status,
        string? FileType,
        DateTimeOffset? EventDateUtc,
        DateTimeOffset UpdatedAtUtc,
        string? MetadataJson,
        int Tier,
        int EntityPriority,
        double FusionScore,
        string Channels,
        int GlobalRank,
        string? RelatedSources);
}

/// <summary>Channel list of one returned row, used by the correction-offer rule.</summary>
internal sealed record SearchResultChannels(string Channels);

/// <summary>
/// Query-derived SQL parameter values computed once per request (LIKE patterns are
/// escaped; tsquery operands are quoted; fuzzy tokens are bounded).
/// </summary>
internal sealed record SearchQueryTerms(
    string Exact,
    string ExactTokenTsQuery,
    string PrefixTsQuery,
    string PrefixLike,
    string IndexedPrefixLike,
    string ContainsLike,
    string IdentifierKey,
    string IdentifierKeyPrefixLike,
    string IdentifierDigits,
    string[] ExactTitles,
    string[] IndexedExactTitles,
    string[] AliasPhrases,
    string[] FuzzyTokens,
    string FuzzyLead)
{
    internal const int MinimumPartialMatchCharacters = 3;

    public static SearchQueryTerms Create(
        NormalizedSearchQuery query,
        IEnumerable<string> aliasPhrases,
        IReadOnlyList<string> exactVariants,
        bool lastWordIsComplete = false)
    {
        var exact = query.Exact;
        var tokens = exact.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var identifierKey = SearchQueryNormalizer.IdentifierKey(query.Original);
        var fuzzyTokens = tokens
            .Where(token => token.Length >= SearchEngine.MinimumNearMissCharacters)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(token => token.Length)
            .Take(6)
            .ToArray();
        var indexedPrefix = exact.Length > 160 ? exact[..160] : exact;
        var exactTitles = new[] { exact }.Concat(exactVariants).Distinct(StringComparer.Ordinal).ToArray();
        // Below three characters the trigram index cannot serve '%x%', and 'x':* matches
        // almost every entry; whole-token and title-prefix (btree) channels still run.
        var longEnoughForPartialMatches = exact.Length >= MinimumPartialMatchCharacters;

        var prefixWildcard = lastWordIsComplete ? " %" : "%";

        return new SearchQueryTerms(
            exact,
            SearchQueryNormalizer.BuildTokenTsQuery(exact),
            // A last word that is itself a known term is complete ("tk" is not the start of a word),
            // but after another word it may still be a longer one: "zen tech", "Zen Technologies".
            // Those come below every other match (LongerWordTier).
            longEnoughForPartialMatches && (!lastWordIsComplete || (tokens.Length > 1 && tokens[^1].Length >= MinimumPartialMatchCharacters))
                ? SearchQueryNormalizer.BuildPrefixTsQuery(exact) : string.Empty,
            SearchQueryNormalizer.EscapeLike(exact) + prefixWildcard,
            SearchQueryNormalizer.EscapeLike(indexedPrefix) + prefixWildcard,
            longEnoughForPartialMatches ? "%" + SearchQueryNormalizer.EscapeLike(exact) + "%" : string.Empty,
            identifierKey,
            identifierKey.Length >= 3 ? SearchQueryNormalizer.EscapeLike(identifierKey) + "%" : string.Empty,
            identifierKey.Length >= 2 && identifierKey.All(char.IsDigit) ? identifierKey : string.Empty,
            exactTitles,
            exactTitles.Select(value => value.Length > 160 ? value[..160] : value).Distinct(StringComparer.Ordinal).ToArray(),
            aliasPhrases
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(SearchAliasQueryExpander.MaxTitlePhrases + 2)
                .ToArray(),
            fuzzyTokens,
            fuzzyTokens.FirstOrDefault() ?? string.Empty);
    }
}

/// <summary>Typed words and their English stems, as PostgreSQL's English stemmer gives them.</summary>
internal static class SearchQueryStems
{
    public static IReadOnlyDictionary<string, string> Empty { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Parses "acceptance=accept report=report".</summary>
    public static IReadOnlyDictionary<string, string> Parse(string? pairs)
    {
        if (string.IsNullOrWhiteSpace(pairs)) return Empty;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in pairs.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            if (at <= 0 || at == pair.Length - 1) continue;
            result[pair[..at]] = pair[(at + 1)..];
        }
        return result;
    }

    /// <summary>The stems of three letters or more (shorter ones would mark too much).</summary>
    public static IReadOnlyList<string> Usable(IReadOnlyDictionary<string, string> stems) =>
        stems.Values.Where(stem => stem.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
