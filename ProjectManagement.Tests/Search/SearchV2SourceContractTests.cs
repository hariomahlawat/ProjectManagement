using Xunit;

namespace ProjectManagement.Tests.Search;

public sealed class SearchV2SourceContractTests
{
    [Fact]
    public void SearchPage_UsesStructuredHighlightingAndNeverRawResultHtml()
    {
        var view = ReadRepoFile("Areas", "Common", "Pages", "Search", "Index.cshtml");

        Assert.DoesNotContain("Html.Raw(hit.Snippet)", view, StringComparison.Ordinal);
        Assert.DoesNotContain("Html.Raw(hit.Title)", view, StringComparison.Ordinal);
        Assert.Contains("foreach (var segment in hit.TitleSegments)", view, StringComparison.Ordinal);
        Assert.Contains("<mark>@segment.Text</mark>", view, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_UsesDeterministicExactTiersAndRankFusion()
    {
        var engine = ReadRepoFile("Services", "SearchV2", "Query", "SearchEngine.cs");

        Assert.Contains("exact_identifier", engine, StringComparison.Ordinal);
        Assert.Contains("exact_title", engine, StringComparison.Ordinal);
        Assert.Contains("SUM(weight / (@rrfK + channel_rank))", engine, StringComparison.Ordinal);
        Assert.Contains("PARTITION BY c.\"CanonicalEntityType\", c.\"CanonicalEntityKey\"", engine, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_MigrationCreatesFtsTrigramAclAndTelemetryInfrastructure()
    {
        var migration = ReadRepoFile("Migrations", "20261216200000_AddSearchV2Foundation.cs");

        Assert.Contains("CREATE EXTENSION IF NOT EXISTS pg_trgm", migration, StringComparison.Ordinal);
        Assert.Contains("SearchVectorSimple", migration, StringComparison.Ordinal);
        Assert.Contains("SearchVectorEnglish", migration, StringComparison.Ordinal);
        Assert.Contains("SearchEntryPrincipals", migration, StringComparison.Ordinal);
        Assert.Contains("SearchIndexWorkItems", migration, StringComparison.Ordinal);
        Assert.Contains("SearchQueryLogs", migration, StringComparison.Ordinal);
        Assert.Contains("SearchShadowComparisons", migration, StringComparison.Ordinal);
        Assert.Contains("TR_SearchV2_ArppEntries", migration, StringComparison.Ordinal);
        Assert.Contains("search_v2_install_trigger('DocRepoDocumentTexts'", migration, StringComparison.Ordinal);
        Assert.DoesNotContain("search_v2_install_trigger('DocumentTexts'", migration, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_SupportsShadowAndSelectedUserRolloutWithoutForcingAppSettingsState()
    {
        var options = ReadRepoFile("Services", "SearchV2", "SearchV2Options.cs");
        var gateway = ReadRepoFile("Services", "SearchV2", "Query", "SearchGateway.cs");
        var worker = ReadRepoFile("Services", "SearchV2", "Indexing", "SearchIndexWorker.cs");

        Assert.Contains("public bool ServeV2 { get; set; } = false;", options, StringComparison.Ordinal);
        Assert.Contains("ServeV2Users", options, StringComparison.Ordinal);
        Assert.Contains("ServeV2Roles", options, StringComparison.Ordinal);
        Assert.Contains("ShadowSampleRate", options, StringComparison.Ordinal);
        Assert.Contains("if (!_options.Enabled || !_options.ShadowMode || request.FacetsOnly || !string.IsNullOrWhiteSpace(request.Cursor))", gateway, StringComparison.Ordinal);
        Assert.Contains("_shadow.TryDispatch(", gateway, StringComparison.Ordinal);
        Assert.DoesNotContain("V2-Engine", gateway, StringComparison.Ordinal);
        Assert.Contains("!ShouldServeV2(user)", gateway, StringComparison.Ordinal);
        Assert.Contains("WorkItemLeaseMinutes", options, StringComparison.Ordinal);
        Assert.Contains("_options.WorkItemLeaseMinutes", worker, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectReindex_ReplacesDependentProjectDocumentProjections()
    {
        var store = ReadRepoFile("Services", "SearchV2", "Indexing", "SearchIndexStore.cs");
        var builder = ReadRepoFile("Services", "SearchV2", "Indexing", "SearchProjectionBuilder.cs");

        Assert.Contains("includeProjectDocuments: true", builder, StringComparison.Ordinal);
        Assert.Contains("\"EntityType\" = 'ProjectDocument' AND \"ParentProjectId\" = @projectId", store, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyFallback_IsFailureIsolatedAndLiteralLikeSafe()
    {
        var orchestrator = ReadRepoFile("Services", "Search", "GlobalSearchService.cs");
        var pattern = ReadRepoFile("Services", "Search", "SearchLikePattern.cs");

        Assert.Contains("SafeSearchAsync", orchestrator, StringComparison.Ordinal);
        Assert.Contains("Other providers will continue", orchestrator, StringComparison.Ordinal);
        Assert.Contains("Replace(\"%\", \"\\\\%\"", pattern, StringComparison.Ordinal);
        Assert.Contains("Replace(\"_\", \"\\\\_\"", pattern, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyProjectSearch_PreservesPostgreSqlRelevanceOrdering()
    {
        var projectSearch = ReadRepoFile("Services", "Search", "GlobalProjectSearchService.cs");

        Assert.Contains(".RankCoverDensity(searchQuery)", projectSearch, StringComparison.Ordinal);
        Assert.Contains(".OrderByDescending(x => x.Rank)", projectSearch, StringComparison.Ordinal);
    }


    [Fact]
    public void SearchV2_GatewayAndCursorRespectShadowAndFilterSemantics()
    {
        var gateway = ReadRepoFile("Services", "SearchV2", "Query", "SearchGateway.cs");
        var engine = ReadRepoFile("Services", "SearchV2", "Query", "SearchEngine.cs");

        Assert.Contains("v2Response = await RunV2SafelyAsync(request, user, normalized, cancellationToken);", gateway, StringComparison.Ordinal);
        Assert.Contains("ApplyLegacyFilters(legacyResults, request.Categories, legacySources)", gateway, StringComparison.Ordinal);
        Assert.Contains("!ShouldServeV2(user)", gateway, StringComparison.Ordinal);
        Assert.Contains("request.ProjectIds", engine, StringComparison.Ordinal);
        Assert.Contains("request.Statuses", engine, StringComparison.Ordinal);
        Assert.Contains("request.DateFrom", engine, StringComparison.Ordinal);
        Assert.Contains("_cursorCodec.DecodeKeyset(cursorKey, request.Cursor, activeGeneration", engine, StringComparison.Ordinal);
        Assert.DoesNotContain("facet_clustered", engine, StringComparison.Ordinal);
        Assert.Contains("CategoryFacetFilterClause", engine, StringComparison.Ordinal);
        Assert.Contains("SourceFacetFilterClause", engine, StringComparison.Ordinal);
        Assert.Contains("filtered_candidates", engine, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchResultRoutesAndDocRepoHintsAreLiteralAndNavigable()
    {
        var urls = ReadRepoFile("Services", "Navigation", "UrlBuilder.cs");
        var documents = ReadRepoFile("Services", "DocRepo", "DocumentSearchService.cs");

        Assert.Contains("Proliferation/Project/{projectId.ToString(CultureInfo.InvariantCulture)}", urls, StringComparison.Ordinal);
        Assert.DoesNotContain("Proliferation/Project?id=", urls, StringComparison.Ordinal);
        Assert.Contains("SearchLikePattern.Contains(preparedQuery)", documents, StringComparison.Ordinal);
        Assert.Contains("EF.Functions.ILike(d.Subject, literalPattern, SearchLikePattern.EscapeCharacter)", documents, StringComparison.Ordinal);
        // The "in the text" hint comes from the stored vector, never from parsing whole bodies again.
        Assert.Contains("ApplicationDbContext.DocRepoBodyMatches(", documents, StringComparison.Ordinal);
        Assert.DoesNotContain("EF.Functions.ToTsVector(", documents, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_ProjectionVersionAndOperationalControlsPreventStaleIndexServing()
    {
        var options = ReadRepoFile("Services", "SearchV2", "SearchV2Options.cs");
        var worker = ReadRepoFile("Services", "SearchV2", "Indexing", "SearchIndexWorker.cs");
        var store = ReadRepoFile("Services", "SearchV2", "Indexing", "SearchIndexStore.cs");
        var adminPage = ReadRepoFile("Areas", "Admin", "Pages", "Diagnostics", "SearchIndex.cshtml.cs");

        Assert.Contains("ProjectionVersion", options, StringComparison.Ordinal);
        Assert.Contains("state.IndexVersion < _options.ProjectionVersion", worker, StringComparison.Ordinal);
        Assert.Contains("builder.BuildAllInBatchesAsync(cancellationToken),\n                _options.ProjectionVersion,", worker.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.Contains("RequestFullRebuildAsync", store, StringComparison.Ordinal);
        Assert.Contains("GetFailedItemsAsync", store, StringComparison.Ordinal);
        Assert.Contains("RetryFailedAsync", store, StringComparison.Ordinal);
        Assert.Contains("OnPostRebuildAsync", adminPage, StringComparison.Ordinal);
        Assert.Contains("OnPostRetryAllAsync", adminPage, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_TypedTermsAndRuntimeAliasesDoNotPromoteLocationToAlias()
    {
        var projection = ReadRepoFile("Services", "SearchV2", "Models", "SearchProjection.cs");
        var builder = ReadRepoFile("Services", "SearchV2", "Indexing", "SearchProjectionBuilder.cs");
        var aliases = ReadRepoFile("Services", "SearchV2", "Query", "SearchAliasProvider.cs");
        var normalizer = ReadRepoFile("Services", "SearchV2", "Query", "SearchQueryNormalizer.cs");

        Assert.Contains("public const string Location = \"Location\";", projection, StringComparison.Ordinal);
        Assert.Contains("public const string Organisation = \"Organisation\";", projection, StringComparison.Ordinal);
        Assert.Contains("SearchTermKinds.Location", builder, StringComparison.Ordinal);
        Assert.DoesNotContain("aliases: Values(row.Location)", builder, StringComparison.Ordinal);
        Assert.Contains("FROM \"SearchAliases\"", aliases, StringComparison.Ordinal);
        Assert.Contains("SearchAliasQueryExpander", aliases, StringComparison.Ordinal);
        Assert.DoesNotContain("BuildExpansionVariants", normalizer, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_FilterUxSupportsActiveChipsProjectSearchAndStickyActions()
    {
        var view = ReadRepoFile("Areas", "Common", "Pages", "Search", "Index.cshtml");
        var script = ReadRepoFile("wwwroot", "js", "pages", "search.js");
        var css = ReadRepoFile("wwwroot", "css", "pages", "search.css");

        Assert.Contains("pm-gs-active-filters", view, StringComparison.Ordinal);
        Assert.Contains("data-project-facet-search", view, StringComparison.Ordinal);
        Assert.Contains("data-project-facet-more", view, StringComparison.Ordinal);
        Assert.Contains("Relevant date", view, StringComparison.Ordinal);
        Assert.Contains("initProjectFacets", script, StringComparison.Ordinal);
        Assert.Contains("data-project-facet-search", script, StringComparison.Ordinal);
        Assert.Contains("position: sticky", css, StringComparison.Ordinal);
        Assert.Contains("top: var(--pm-header-height, 52px);", css, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_RelevanceHardeningIsTitleFirstAndQualityAware()
    {
        var engine = ReadRepoFile("Services", "SearchV2", "Query", "SearchEngine.cs");
        var projection = ReadRepoFile("Services", "SearchV2", "Indexing", "SearchProjectionBuilder.cs");
        var options = ReadRepoFile("Services", "SearchV2", "SearchV2Options.cs");

        Assert.Contains("title_phrase", engine, StringComparison.Ordinal);
        Assert.Contains("identifier_prefix", engine, StringComparison.Ordinal);
        Assert.Contains("alias_prefix", engine, StringComparison.Ordinal);
        Assert.Contains("title_token_prefix", engine, StringComparison.Ordinal);
        Assert.Contains("title_fuzzy", engine, StringComparison.Ordinal);
        Assert.Contains("@prefixTsQuery", engine, StringComparison.Ordinal);
        Assert.Contains("STRPOS(' ' || e.\"NormalizedTitle\" || ' ', ' ' || @exact || ' ') > 0", engine, StringComparison.Ordinal);
        Assert.Contains("'english_fts'::text AS channel", engine, StringComparison.Ordinal);
        Assert.Contains("5 AS tier", engine, StringComparison.Ordinal);
        Assert.Contains("searchTextQuality", engine, StringComparison.Ordinal);
        Assert.Contains("searchTextQuality", projection, StringComparison.Ordinal);
        Assert.Contains("public int ProjectionVersion { get; set; } = 14;", options, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchPage_UsesRecordsDisplayLabelAllCountAndSixSuggestions()
    {
        var view = ReadRepoFile("Areas", "Common", "Pages", "Search", "Index.cshtml");
        var model = ReadRepoFile("Areas", "Common", "Pages", "Search", "Index.cshtml.cs");
        var options = ReadRepoFile("Services", "SearchV2", "SearchV2Options.cs");

        Assert.Contains("CategoryLabel", view, StringComparison.Ordinal);
        Assert.Contains("Records", view, StringComparison.Ordinal);
        Assert.Contains("@Model.Search.TotalHits", view, StringComparison.Ordinal);
        Assert.Contains("SuggestAsync(q, User, 6", model, StringComparison.Ordinal);
        Assert.Contains("public int SuggestionLimit { get; set; } = 6;", options, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchDiagnostics_ExposeAuthorisedRankingInspectorWithTierAndChannels()
    {
        var model = ReadRepoFile("Areas", "Admin", "Pages", "Diagnostics", "SearchIndex.cshtml.cs");
        var view = ReadRepoFile("Areas", "Admin", "Pages", "Diagnostics", "SearchIndex.cshtml");
        var contracts = ReadRepoFile("Services", "SearchV2", "Models", "SearchContracts.cs");
        var engine = ReadRepoFile("Services", "SearchV2", "Query", "SearchEngine.cs");

        Assert.Contains("ISearchV2Engine", model, StringComparison.Ordinal);
        Assert.Contains("InspectQuery", model, StringComparison.Ordinal);
        Assert.Contains("InspectionResults", model, StringComparison.Ordinal);
        Assert.Contains("why results come in this order", view, StringComparison.Ordinal); // the ranking inspector, behind Technical details
        Assert.Contains("MatchTier", contracts, StringComparison.Ordinal);
        Assert.Contains("MatchChannels", contracts, StringComparison.Ordinal);
        Assert.Contains("row.Tier", engine, StringComparison.Ordinal);
        Assert.Contains("row.Channels", engine, StringComparison.Ordinal);
    }


    [Fact]
    public void SearchV2_CommittedQueryUsesSingleStatementAndExplicitExecutionState()
    {
        var engine = ReadRepoFile("Services", "SearchV2", "Query", "SearchEngine.cs");
        var contracts = ReadRepoFile("Services", "SearchV2", "Models", "SearchContracts.cs");

        Assert.DoesNotContain("reader.NextResultAsync", engine, StringComparison.Ordinal);
        Assert.Contains("paged_results", engine, StringComparison.Ordinal);
        Assert.Contains("LEFT JOIN paged_results", engine, StringComparison.Ordinal);
        Assert.Contains("FilteredHits", contracts, StringComparison.Ordinal);
        Assert.Contains("SearchV2ExecutionStatus", contracts, StringComparison.Ordinal);
        Assert.Contains("FellBackToLegacy", contracts, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchPage_UsesGlobalAllCountCurrentResultCountAndIsolatedSearchCss()
    {
        var view = ReadRepoFile("Areas", "Common", "Pages", "Search", "Index.cshtml");
        var siteCss = ReadRepoFile("wwwroot", "css", "site.css");

        Assert.Contains("@Model.Search.TotalHits", view, StringComparison.Ordinal);
        Assert.Contains("@Model.Search.FilteredHits", view, StringComparison.Ordinal);
        Assert.DoesNotContain("/* ---------- Global Search (Google-style) ---------- */", siteCss, StringComparison.Ordinal);
        Assert.DoesNotContain(".pm-gs-results", siteCss, StringComparison.Ordinal);
        Assert.DoesNotContain(".pm-gs-filter", siteCss, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_FallbackIsObservableAndDevelopmentDiagnosticsDoNotLeakToProduction()
    {
        var gateway = ReadRepoFile("Services", "SearchV2", "Query", "SearchGateway.cs");
        var pageModel = ReadRepoFile("Areas", "Common", "Pages", "Search", "Index.cshtml.cs");
        var view = ReadRepoFile("Areas", "Common", "Pages", "Search", "Index.cshtml");

        Assert.Contains("Search V2 escaped its engine boundary", gateway, StringComparison.Ordinal);
        Assert.Contains("Legacy-Fallback", gateway, StringComparison.Ordinal);
        Assert.Contains("var fellBackToLegacy = serveV2ToUser && v2Response is { IsReady: false };", gateway, StringComparison.Ordinal);
        Assert.Contains("fellBackToLegacy,\n            v2Status,\n            v2Response?.DiagnosticId", gateway.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("_environment.IsDevelopment()", pageModel, StringComparison.Ordinal);
        Assert.Contains("ShowEngineDiagnostics", view, StringComparison.Ordinal);
        Assert.Contains("V2DiagnosticId", view, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_RankingEvidenceAndLazyFacetHardening_IsWiredEndToEnd()
    {
        var engine = ReadRepoFile("Services", "SearchV2", "Query", "SearchEngine.cs");
        var aliases = ReadRepoFile("Services", "SearchV2", "Query", "SearchShortForms.cs");
        var evidence = ReadRepoFile("Services", "SearchV2", "Query", "SearchMatchEvidence.cs");
        var contracts = ReadRepoFile("Services", "SearchV2", "Models", "SearchContracts.cs");
        var page = ReadRepoFile("Areas", "Common", "Pages", "Search", "Index.cshtml.cs");
        var view = ReadRepoFile("Areas", "Common", "Pages", "Search", "Index.cshtml");
        var script = ReadRepoFile("wwwroot", "js", "pages", "search.js");

        Assert.Contains("title_tokens_exact", engine, StringComparison.Ordinal);
        Assert.Contains("alias_title_phrase", engine, StringComparison.Ordinal);
        Assert.Contains("strong_candidate_count", engine, StringComparison.Ordinal);
        Assert.Contains("@canonicalEntityBoost", engine, StringComparison.Ordinal);
        Assert.Contains("high tech", aliases, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hi tech", aliases, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SearchMatchEvidenceResolver", evidence, StringComparison.Ordinal);
        Assert.Contains("IncludeDetailedFacets", contracts, StringComparison.Ordinal);
        Assert.Contains("FacetsOnly", contracts, StringComparison.Ordinal);
        Assert.Contains("DetailedLoaded", contracts, StringComparison.Ordinal);
        Assert.Contains("OnGetFacetsAsync", page, StringComparison.Ordinal);
        Assert.Contains("data-search-dynamic-facets", view, StringComparison.Ordinal);
        Assert.Contains("pm-gs-filter__active-count", view, StringComparison.Ordinal);
        Assert.Contains("initLazyFacets", script, StringComparison.Ordinal);
        Assert.DoesNotContain("bi-check2-circle", view, StringComparison.Ordinal);
    }


    [Fact]
    public void SearchV2_QueryAssistanceSeparatesLiteralAliasesAndUsesAuthorisedCorrectionVocabulary()
    {
        var engine = ReadRepoFile("Services", "SearchV2", "Query", "SearchEngine.cs");
        var correction = ReadRepoFile("Services", "SearchV2", "Query", "SearchCorrectionService.cs");
        var aliases = ReadRepoFile("Services", "SearchV2", "Query", "SearchAliasProvider.cs");
        var di = ReadRepoFile("Services", "SearchV2", "SearchV2ServiceCollectionExtensions.cs");

        var vocabularyMigration = ReadRepoFile("Migrations", "20261219100000_AddSearchV2QueryAccelerators.cs");

        Assert.Contains("ISearchCorrectionService", correction, StringComparison.Ordinal);
        Assert.Contains("FROM \"SearchVocabularyTerms\" v", correction, StringComparison.Ordinal);
        Assert.Contains("NEW.\"TermType\" IN ('Name', 'Location', 'Organisation')", vocabularyMigration, StringComparison.Ordinal);
        Assert.DoesNotContain("'Person'", vocabularyMigration, StringComparison.Ordinal);
        Assert.DoesNotContain("NarrativeText", correction, StringComparison.Ordinal);
        Assert.DoesNotContain("StructuredText", correction, StringComparison.Ordinal);
        Assert.Contains("@aliasTsQuery", engine, StringComparison.Ordinal);
        Assert.Contains("'alias_fts'::text AS channel", engine, StringComparison.Ordinal);
        Assert.Contains("websearch_to_tsquery('simple', @webQuery)", engine, StringComparison.Ordinal);
        Assert.Contains("to_tsquery('simple', @aliasTsQuery)", engine, StringComparison.Ordinal);
        Assert.Contains("AliasTsQuery", aliases, StringComparison.Ordinal);
        Assert.Contains("AddScoped<ISearchCorrectionService, SearchCorrectionService>()", di, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_ChannelsReadIndexedEntriesDirectlyAndAutocompleteSkipsCorrection()
    {
        var engine = ReadRepoFile("Services", "SearchV2", "Query", "SearchEngine.cs");

        // A multiply-referenced "authorised" CTE is materialised by PostgreSQL and hides
        // every GIN/trigram index from the retrieval channels.
        Assert.DoesNotContain("authorised AS (", engine, StringComparison.Ordinal);
        Assert.Contains("FROM \"SearchEntries\" e", engine, StringComparison.Ordinal);
        Assert.Contains("SetTrigramThresholdsAsync", engine, StringComparison.Ordinal);
        Assert.Contains("_store.GetActiveStateAsync(cancellationToken)", engine, StringComparison.Ordinal);
        Assert.DoesNotContain("GetHealthAsync", engine, StringComparison.Ordinal);
        Assert.Contains("SUBSTRING(e.\"NarrativeText\"", engine, StringComparison.Ordinal);
        Assert.Contains("SearchV2ExecutionStatus.StaleCursor", engine, StringComparison.Ordinal);

        var suggest = engine[engine.IndexOf("public async Task<IReadOnlyList<SearchSuggestion>> SuggestAsync", StringComparison.Ordinal)..
                             engine.IndexOf("internal static async Task SetTrigramThresholdsAsync", StringComparison.Ordinal)];
        Assert.DoesNotContain("TryCorrectAsync", suggest, StringComparison.Ordinal);
        Assert.DoesNotContain("LEFT(e.\"NormalizedTitle\", LENGTH(@exact))", suggest, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchV2_QueryAcceleratorMigrationIsAdditiveAndRegistered()
    {
        var migration = ReadRepoFile("Migrations", "20261219100000_AddSearchV2QueryAccelerators.cs");
        var manifest = ReadRepoFile("Migrations", "immutable-migration-ids.txt");

        Assert.Contains("20261219100000_AddSearchV2QueryAccelerators", manifest, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE IF NOT EXISTS \"SearchVocabularyTerms\"", migration, StringComparison.Ordinal);
        Assert.Contains("gin_trgm_ops", migration, StringComparison.Ordinal);
        Assert.Contains("text_pattern_ops", migration, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP TABLE IF EXISTS \"SearchEntries\"", migration, StringComparison.Ordinal);
        Assert.DoesNotContain("ALTER TABLE", migration, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchPage_DoesNotPrintCodeAsText()
    {
        // Straight after a word of plain text Razor reads "@if (" as text, like the @ of an e-mail address.
        var view = ReadRepoFile("Areas", "Common", "Pages", "Search", "Index.cshtml");

        Assert.DoesNotMatch(@"(?<![@.\w])\w+@(if|foreach|for|switch|while)\s*\(", view);
    }

    private static string ReadRepoFile(params string[] parts)
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", Path.Combine(parts)));
        return File.ReadAllText(path);
    }
}
