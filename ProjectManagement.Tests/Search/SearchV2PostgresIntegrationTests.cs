using System.Data.Common;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.IndustryPartners;
using ProjectManagement.Models.ItProjects;
using ProjectManagement.Models.ProjectIdeas;
using ProjectManagement.Services.Navigation;
using ProjectManagement.Services.SearchV2;
using ProjectManagement.Services.SearchV2.Analytics;
using ProjectManagement.Services.SearchV2.Indexing;
using ProjectManagement.Services.SearchV2.Models;
using ProjectManagement.Services.SearchV2.Query;
using ProjectManagement.Services.SearchV2.Security;
using Xunit;

namespace ProjectManagement.Tests.Search;

/// <summary>
/// Real PostgreSQL tests for Search V2. Set PRISM_SEARCHV2_TEST_CONNECTION to a server the
/// tests may create databases on; each run creates a disposable prism_test_searchv2_*
/// database, applies the full migration chain to it and drops it afterwards. They do not
/// use EF InMemory because it cannot validate PostgreSQL FTS, pg_trgm, triggers or locks.
/// Without the variable every test reports as skipped rather than passing vacuously.
/// </summary>
public sealed class SearchV2PostgresIntegrationTests : IClassFixture<SearchV2PostgresDatabase>
{
    private readonly SearchV2PostgresDatabase _database;

    public SearchV2PostgresIntegrationTests(SearchV2PostgresDatabase database)
    {
        _database = database;
    }

    private string ConnectionString => _database.ConnectionString;

    [SearchV2PostgresFact]
    public async Task PostgreSql_SearchPrimitives_AreAvailable()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_trgm'),
                to_tsvector('english', 'filed filing') @@ websearch_to_tsquery('english', 'filing'),
                similarity('hyderbad', 'hyderabad') > similarity('hyderbad', 'secunderabad');
            """;
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
        Assert.True(reader.GetBoolean(2));
    }

    [SearchV2PostgresFact]
    public async Task SearchV2_ActiveGeneration_IsQueryableWhenSchemaIsInstalled()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s."ActiveGeneration", s."IndexVersion", COUNT(e."Id")
            FROM "SearchIndexState" s
            LEFT JOIN "SearchEntries" e ON e."Generation" = s."ActiveGeneration"
            WHERE s."Id" = 1
            GROUP BY s."ActiveGeneration", s."IndexVersion";
            """;
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetInt64(0) >= 0);
        Assert.True(reader.GetInt32(1) >= 0);
        Assert.True(reader.GetInt64(2) >= 0);
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_TitlePhraseAndFinalTokenPrefix_PrimitivesMatchSearchV2Semantics()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                STRPOS(' mockup based pinaka high tech sml ', ' high tech ') > 0,
                to_tsvector('simple', 'Design and Devp of High Technology Transmitter')
                    @@ to_tsquery('simple', 'high & tech:*');
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_DisjunctiveFacetCounting_PreservesOtherFiltersAndCanonicalEntities()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            WITH candidate_scored("CanonicalEntityType", "CanonicalEntityKey", "ResultCategory", "SourceModule", "Status") AS (
                VALUES
                    ('Project','1','Projects','Projects','Active'),
                    ('Project','1','Documents','Project documents','Published'),
                    ('Project','2','Projects','Projects','Completed'),
                    ('Project','3','Documents','Project documents','Published')
            ),
            category_scope AS (
                SELECT * FROM candidate_scored WHERE "SourceModule" = 'Project documents'
            ),
            source_scope AS (
                SELECT * FROM candidate_scored WHERE "ResultCategory" = 'Projects'
            )
            SELECT
                (SELECT COUNT(DISTINCT ("CanonicalEntityType", "CanonicalEntityKey")) FROM category_scope),
                (SELECT COUNT(DISTINCT ("CanonicalEntityType", "CanonicalEntityKey")) FROM source_scope);
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2L, reader.GetInt64(0));
        Assert.Equal(2L, reader.GetInt64(1));
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_SummaryAndPagedRowsShareOneStatementCteScope()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            WITH ranked("GlobalRank", "Title") AS (
                VALUES (1, 'A'), (2, 'B')
            ),
            summary AS (
                SELECT COUNT(*)::bigint AS "TotalHits" FROM ranked
            ),
            paged_results AS (
                SELECT * FROM ranked WHERE "GlobalRank" > 0 ORDER BY "GlobalRank" LIMIT 5
            )
            SELECT s."TotalHits", p."GlobalRank", p."Title"
            FROM summary s
            LEFT JOIN paged_results p ON TRUE
            ORDER BY p."GlobalRank" NULLS LAST;
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2L, reader.GetInt64(0));
        Assert.Equal(1, reader.GetInt32(1));
        Assert.Equal("A", reader.GetString(2));
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2, reader.GetInt32(1));
        Assert.Equal("B", reader.GetString(2));
        Assert.False(await reader.ReadAsync());
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_SummaryRowSurvivesAnEmptyPagedResult()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            WITH ranked("GlobalRank") AS (
                VALUES (1), (2)
            ),
            summary AS (
                SELECT COUNT(*)::bigint AS "TotalHits" FROM ranked
            ),
            paged_results AS (
                SELECT * FROM ranked WHERE "GlobalRank" > 99 ORDER BY "GlobalRank" LIMIT 5
            )
            SELECT s."TotalHits", p."GlobalRank"
            FROM summary s
            LEFT JOIN paged_results p ON TRUE
            ORDER BY p."GlobalRank" NULLS LAST;
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2L, reader.GetInt64(0));
        Assert.True(reader.IsDBNull(1));
        Assert.False(await reader.ReadAsync());
    }

    [SearchV2PostgresFact]
    public async Task SearchV2_RuntimeAliasCatalogue_IsQueryableWhenSchemaIsInstalled()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM "SearchAliases"
            WHERE "IsActive"
              AND NULLIF(BTRIM("NormalizedAlias"), '') IS NOT NULL
              AND NULLIF(BTRIM("Expansion"), '') IS NOT NULL;
            """;

        var count = Convert.ToInt64(await command.ExecuteScalarAsync());
        Assert.True(count >= 1);
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_ExactWholeTitleTokensOutrankFinalTokenPrefixSemantics()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                to_tsvector('simple', 'Mockup High Tech Simulator') @@ to_tsquery('simple', 'high & tech'),
                NOT (to_tsvector('simple', 'High Technology Transmitter') @@ to_tsquery('simple', 'high & tech')),
                to_tsvector('simple', 'High Technology Transmitter') @@ to_tsquery('simple', 'high & tech:*');
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
        Assert.True(reader.GetBoolean(2));
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_FuzzyFallbackGateSkipsTrigramWhenLexicalCandidatesExist()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            WITH simple_fts("Id") AS (
                VALUES (101::bigint), (102::bigint)
            ), strong_candidate_count AS (
                SELECT COUNT(DISTINCT "Id")::int AS value
                FROM simple_fts
            )
            SELECT
                (SELECT value FROM strong_candidate_count) >= 1 AS skip_fuzzy,
                (SELECT value FROM strong_candidate_count) = 2 AS preserves_candidate_count;
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_CorrectionShortlistCanRecoverDeletionHeavyHyderabadTypo()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                GREATEST(similarity('hyderabad', 'hydrbd'), word_similarity('hydrbd', 'hyderabad')) >= 0.18,
                GREATEST(similarity('hyderabad', 'hyderbad'), word_similarity('hyderbad', 'hyderabad'))
                    > GREATEST(similarity('hyderabad', 'hydrbd'), word_similarity('hydrbd', 'hyderabad'));
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_LiteralAndAliasFtsRemainIndependent()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                NOT (to_tsvector('simple', 'Management of Hi Tech Appointments') @@ websearch_to_tsquery('simple', 'high tech')),
                to_tsvector('simple', 'Management of Hi Tech Appointments') @@ websearch_to_tsquery('simple', '"hi tech"');
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
    }

    [SearchV2PostgresFact]
    public async Task Search_ResultsFacetsAndSuggestions_AreFilteredByPolicy()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9001", "Projects", "Projects", "Kestrel radar programme", null),
            host.Entry("IprRecord", "9002", "IPR", "Trackers", "Kestrel radar patent", Policies.Ipr.View),
            host.Entry("Visit", "9003", "Visits", "Trackers", "Kestrel radar visit", ProjectOfficeReportsPolicies.ViewVisits));

        host.Access.Policies = Array.Empty<string>();
        var restricted = await host.SearchAsync("kestrel");
        var restrictedSuggestions = await host.SuggestAsync("kestrel");

        Assert.True(restricted.IsReady);
        Assert.Equal(new[] { "Projects" }, restricted.Results.Select(result => result.SourceModule).Distinct().ToArray());
        Assert.Equal(new[] { "Projects" }, restricted.Facets.Sources.Select(facet => facet.Value).ToArray());
        Assert.DoesNotContain(restricted.Facets.Categories, facet => facet.Value == "Trackers");
        Assert.All(restrictedSuggestions, suggestion => Assert.Equal("Projects", suggestion.SourceModule));
        Assert.NotEmpty(restrictedSuggestions);

        host.Access.Policies = new[] { Policies.Ipr.View };
        var withIpr = await host.SearchAsync("kestrel");
        var withIprSuggestions = await host.SuggestAsync("kestrel");

        Assert.Equal(
            new[] { "IPR", "Projects" },
            withIpr.Facets.Sources.Select(facet => facet.Value).OrderBy(value => value, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(withIpr.Results, result => result.SourceModule == "Visits");
        Assert.Contains(withIprSuggestions, suggestion => suggestion.SourceModule == "IPR");
        Assert.DoesNotContain(withIprSuggestions, suggestion => suggestion.SourceModule == "Visits");
    }

    // Facet counts and the stage filter read the candidate rows, which carry no metadata:
    // a linked record counts once under its project, and stages come from the entry itself.
    [SearchV2PostgresFact]
    public async Task FacetsCountEachRecordOnce_AndTheStageFilterAndFacetReadTheEntryStages()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9501", "Projects", "Projects", "Harrier sonar programme", null)
                with { MetadataJson = """{"currentStage":"Development","projectStages":["Development","Trials"]}""" },
            host.Entry("ProjectTot", "9502", "ToT", "Projects", "Harrier sonar transfer", null)
                with { CanonicalEntityType = "Project", CanonicalEntityKey = "9501", ParentProjectId = 9501 },
            host.Entry("Project", "9503", "Projects", "Projects", "Harrier sonar refit", null)
                with { MetadataJson = """{"currentStage":"Trials"}""" },
            host.Entry("ProjectDocument", "9504", "Documents", "Documents", "Harrier sonar manual", null));

        var all = await host.SearchAsync(new SearchRequest("harrier"));

        Assert.Equal(3, all.TotalHits);
        Assert.Equal(2, all.Facets.Categories.Single(facet => facet.Value == "Projects").Count);
        Assert.Equal(1, all.Facets.Categories.Single(facet => facet.Value == "Documents").Count);
        Assert.Equal(1, all.Facets.Stages.Single(facet => facet.Value == "Development").Count);
        Assert.Equal(2, all.Facets.Stages.Single(facet => facet.Value == "Trials").Count);
        Assert.Contains(all.Results, result => result.EntityKey == "9501" && result.MetadataJson!.Contains("Development"));

        var development = await host.SearchAsync(new SearchRequest("harrier", Stages: new[] { "Development" }));

        Assert.Equal(new[] { "9501" }, development.Results.Select(result => result.CanonicalEntityKey).Distinct().ToArray());
        Assert.Equal(2, development.Facets.Stages.Single(facet => facet.Value == "Trials").Count);
        Assert.Equal(1, development.Facets.Categories.Single(facet => facet.Value == "Projects").Count);
    }

    [SearchV2PostgresFact]
    public async Task SoftDeletedProject_LeavesTheIndex_AfterAWorkerPass()
    {
        await using var host = _database.CreateHost();
        var projectId = await host.SeedProjectAsync("Ospreyfalcon telemetry suite");
        await host.ResetIndexStateAsync();

        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        Assert.Equal(1, await host.CountEntriesAsync("Project", projectId.ToString()));

        await host.ExecuteAsync($"""UPDATE "Projects" SET "IsDeleted" = TRUE WHERE "Id" = {projectId};""");
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        Assert.Equal(0, await host.CountEntriesAsync("Project", projectId.ToString()));
        Assert.Empty((await host.SearchAsync("ospreyfalcon")).Results);
    }

    // Two processes overlap during a rolling deployment. A record changed while one worker is
    // indexing it goes back to the queue, but must not be taken by the other worker until the
    // first finishes: the first would write older data last and the queue item would be gone.
    [SearchV2PostgresFact]
    public async Task ARecordChangedWhileHeld_IsNotTakenByAnotherWorkerUntilTheHolderFinishes()
    {
        await using var host = _database.CreateHost();
        await host.ExecuteAsync("""DELETE FROM "SearchIndexWorkItems";""");
        await host.WithStoreAsync(store => store.EnqueueAsync("Project", "9901", CancellationToken.None));

        SearchIndexWorkItem? held = null;
        await host.WithStoreAsync(async store => held = await store.DequeueAsync(CancellationToken.None, "Project"));
        Assert.NotNull(held);

        // The record changes while it is held (the enqueue trigger does the same).
        await host.WithStoreAsync(store => store.EnqueueAsync("Project", "9901", CancellationToken.None));

        SearchIndexWorkItem? second = null;
        await host.WithStoreAsync(async store => second = await store.DequeueAsync(CancellationToken.None, "Project"));
        Assert.Null(second);

        await host.WithStoreAsync(store => store.CompleteAsync(held!, CancellationToken.None));

        SearchIndexWorkItem? again = null;
        await host.WithStoreAsync(async store => again = await store.DequeueAsync(CancellationToken.None, "Project"));
        Assert.NotNull(again);
        Assert.Equal("9901", again!.EntityKey);
    }

    // A record changed while its failing attempt ran is queued again at once, without counting
    // a failure against the newer change.
    [SearchV2PostgresFact]
    public async Task AFailedAttempt_OnARecordChangedMeanwhile_QueuesTheChangeWithoutCountingAFailure()
    {
        await using var host = _database.CreateHost();
        await host.ExecuteAsync("""DELETE FROM "SearchIndexWorkItems";""");
        await host.WithStoreAsync(store => store.EnqueueAsync("Project", "9903", CancellationToken.None));
        SearchIndexWorkItem? held = null;
        await host.WithStoreAsync(async store => held = await store.DequeueAsync(CancellationToken.None, "Project"));
        await host.WithStoreAsync(store => store.EnqueueAsync("Project", "9903", CancellationToken.None));

        await host.WithStoreAsync(store => store.FailAsync(held!, "boom", CancellationToken.None));

        SearchIndexWorkItem? again = null;
        await host.WithStoreAsync(async store => again = await store.DequeueAsync(CancellationToken.None, "Project"));
        Assert.NotNull(again);
        Assert.Equal(0, again!.RetryCount);
    }

    // A failed attempt is retried after its back-off, not held back as if still being indexed.
    [SearchV2PostgresFact]
    public async Task AFailedAttempt_IsRetriedAfterItsBackOff()
    {
        await using var host = _database.CreateHost();
        await host.ExecuteAsync("""DELETE FROM "SearchIndexWorkItems";""");
        await host.WithStoreAsync(store => store.EnqueueAsync("Project", "9902", CancellationToken.None));
        SearchIndexWorkItem? held = null;
        await host.WithStoreAsync(async store => held = await store.DequeueAsync(CancellationToken.None, "Project"));
        await host.WithStoreAsync(store => store.FailAsync(held!.Id, "boom", CancellationToken.None));
        await host.ExecuteAsync("""UPDATE "SearchIndexWorkItems" SET "NextAttemptAtUtc" = NOW() - INTERVAL '1 second';""");

        SearchIndexWorkItem? retry = null;
        await host.WithStoreAsync(async store => retry = await store.DequeueAsync(CancellationToken.None, "Project"));

        Assert.NotNull(retry);
    }

    // Document rows copy a few project facts. A project edit that changes none of them leaves
    // the document rows alone (re-reading every document's OCR text cost minutes on big
    // projects); one that changes them rewrites them; trashing the project removes them.
    [SearchV2PostgresFact]
    public async Task ProjectEdits_RewriteItsDocumentsOnlyWhenTheFactsTheyCopyChange()
    {
        await using var host = _database.CreateHost();
        var projectId = await host.SeedProjectAsync("Sparrowhawk relay");
        var first = await host.SeedProjectDocumentAsync(projectId, "Relay acceptance report");
        var second = await host.SeedProjectDocumentAsync(projectId, "Relay trial plan");
        await host.ResetIndexStateAsync();
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        var indexed = await DocumentRowIdsAsync(host, projectId);
        Assert.Equal(2, indexed.Count);

        await host.ExecuteAsync($"""UPDATE "Projects" SET "ProjectBrief" = 'Long-range relay for border posts' WHERE "Id" = {projectId};""");
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        Assert.Equal(indexed, await DocumentRowIdsAsync(host, projectId));
        Assert.Contains((await host.SearchAsync("border posts")).Results, result => result.EntityKey == projectId.ToString());

        await host.ExecuteAsync($"""UPDATE "Projects" SET "Name" = 'Kestrelwing relay' WHERE "Id" = {projectId};""");
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        var renamed = await DocumentRowIdsAsync(host, projectId);
        Assert.Equal(2, renamed.Count);
        Assert.Empty(renamed.Intersect(indexed));
        var documents = (await host.SearchAsync("kestrelwing")).Results.Where(result => result.EntityType == "ProjectDocument").Select(result => result.EntityKey).ToArray();
        Assert.Contains(first.ToString(), documents);
        Assert.Contains(second.ToString(), documents);

        await host.ExecuteAsync($"""UPDATE "Projects" SET "IsDeleted" = TRUE WHERE "Id" = {projectId};""");
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        Assert.Empty(await DocumentRowIdsAsync(host, projectId));
    }

    // IT, MOLTI and SRE projects are their own sources: found by title and reference number,
    // opening their module's page, shown only with that module's policy, kept current by the
    // triggers, and gone when trashed.
    [SearchV2PostgresFact]
    public async Task MoltiProjects_AreSearchableUnderTheirOwnModuleAndPolicy()
    {
        await using var host = _database.CreateHost();
        var id = await host.SeedItProjectAsync(ItProjectModules.Molti, "Wrenfield cabling", "MOLTI 07/2026");
        await host.ResetIndexStateAsync();
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        var hit = Assert.Single((await host.SearchAsync("wrenfield")).Results, result => result.EntityType == "ItProject");
        Assert.Equal(id.ToString(), hit.EntityKey);
        Assert.Equal("MOLTI projects", hit.SourceModule);
        Assert.Equal("Projects", hit.Category);
        Assert.Equal($"/MoltiProjects/{id}", hit.Url);
        Assert.Contains((await host.SearchAsync("MOLTI 07/2026")).Results, result => result.EntityKey == id.ToString() && result.EntityType == "ItProject");

        host.Access.Policies = new[] { Policies.ItProjects.View, Policies.SreProjects.View };
        Assert.DoesNotContain((await host.SearchAsync("wrenfield")).Results, result => result.EntityType == "ItProject");
        host.Access.Policies = SearchSourcePolicies.AllPolicies;

        await host.ExecuteAsync($"""UPDATE "ItProjects" SET "Title" = 'Kestrelmoor cabling' WHERE "Id" = {id};""");
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        Assert.Contains((await host.SearchAsync("kestrelmoor")).Results, result => result.EntityKey == id.ToString() && result.EntityType == "ItProject");

        // The basic engine finds it too, by title and by reference number, under the module's label.
        using (var scope = host.Services.CreateScope())
        {
            var legacy = new ProjectManagement.Services.Search.GlobalItProjectSearchService(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
            var legacyHit = Assert.Single(await legacy.SearchAsync("kestrelmoor", 20, CancellationToken.None));
            Assert.Equal("MOLTI projects", legacyHit.Source);
            Assert.Equal($"/MoltiProjects/{id}", legacyHit.Url);
            Assert.Single(await legacy.SearchAsync("07/2026", 20, CancellationToken.None));
        }

        await host.ExecuteAsync($"""UPDATE "ItProjects" SET "IsDeleted" = TRUE WHERE "Id" = {id};""");
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        Assert.Equal(0, await host.CountEntriesAsync("ItProject", id.ToString()));
    }

    // The basic engine's IT projects source applies "-word" in the database, over the whole
    // description: a word past the excerpt still excludes the record (Codex on #3327).
    [SearchV2PostgresFact]
    public async Task LegacyItProjects_ExcludeAWordAnywhereInTheDescription()
    {
        await using var host = _database.CreateHost();
        var id = await host.SeedItProjectAsync(ItProjectModules.It, "Thornwick cabling", "IT PPP 88/2026");
        var description = string.Join(' ', Enumerable.Repeat("structured", 120)) + " with a single-mode fibre spine and T-90 shelters";
        await host.ExecuteAsync($"""UPDATE "ItProjects" SET "Description" = '{description}' WHERE "Id" = {id};""");

        try
        {
            using var scope = host.Services.CreateScope();
            var legacy = new ProjectManagement.Services.Search.GlobalItProjectSearchService(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());

            Assert.Empty(await legacy.SearchAsync("thornwick -fibre", 20, CancellationToken.None));
            Assert.Empty(await legacy.SearchAsync("thornwick -T-90", 20, CancellationToken.None));
            Assert.Single(await legacy.SearchAsync("thornwick -copper", 20, CancellationToken.None));
            Assert.Single(await legacy.SearchAsync("thornwick -fib", 20, CancellationToken.None));
            Assert.Single(await legacy.SearchAsync("Thornwick", 20, CancellationToken.None));
        }
        finally
        {
            await host.ExecuteAsync($"""UPDATE "ItProjects" SET "IsDeleted" = TRUE WHERE "Id" = {id};""");
        }
    }

    private static async Task<List<long>> DocumentRowIdsAsync(SearchV2TestHost host, int projectId)
    {
        await using var connection = await host.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT e."Id" FROM "SearchEntries" e
            WHERE e."EntityType" = 'ProjectDocument' AND e."ParentProjectId" = {projectId}
              AND e."Generation" = (SELECT "ActiveGeneration" FROM "SearchIndexState" WHERE "Id" = 1)
            ORDER BY e."Id";
            """;
        var ids = new List<long>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) ids.Add(reader.GetInt64(0));
        return ids;
    }

    // Triggers stamp a re-queue with NOW(), the start of the user's transaction. A change whose
    // transaction began before the worker leased the record, but committed after the worker read
    // it, used to be stamped earlier than the lease, and completing the item deleted it.
    [SearchV2PostgresFact]
    public async Task AChangeCommittedWhileItsRecordIsBeingIndexed_StaysQueued()
    {
        await using var host = _database.CreateHost();
        var projectId = await host.SeedProjectAsync("Merlinhawk planner");
        var key = projectId.ToString();
        await host.ResetIndexStateAsync();
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        await using var editor = await host.OpenConnectionAsync();
        await using var edit = await editor.BeginTransactionAsync();
        await using (var start = new NpgsqlCommand("SELECT now();", editor, edit))
        {
            await start.ExecuteScalarAsync();
        }

        SearchIndexWorkItem? item = null;
        await host.WithStoreAsync(store => store.EnqueueAsync("Project", key, CancellationToken.None));
        await host.WithStoreAsync(async store => item = await store.DequeueAsync(CancellationToken.None));
        Assert.NotNull(item);

        await using (var rename = new NpgsqlCommand($"""UPDATE "Projects" SET "Name" = 'Merlinhawk planner renamed' WHERE "Id" = {projectId};""", editor, edit))
        {
            await rename.ExecuteNonQueryAsync();
        }

        await edit.CommitAsync();
        await host.WithStoreAsync(store => store.CompleteAsync(item!, CancellationToken.None));

        Assert.Equal(1L, await host.ScalarAsync<long>(
            $"""SELECT COUNT(*) FROM "SearchIndexWorkItems" WHERE "EntityType" = 'Project' AND "EntityKey" = '{key}' AND "Status" = 0;"""));

        // An item nobody touched while it was leased is deleted as before.
        await host.WithStoreAsync(async store => item = await store.DequeueAsync(CancellationToken.None));
        await host.WithStoreAsync(store => store.CompleteAsync(item!, CancellationToken.None));
        Assert.Equal(0L, await host.ScalarAsync<long>(
            $"""SELECT COUNT(*) FROM "SearchIndexWorkItems" WHERE "EntityType" = 'Project' AND "EntityKey" = '{key}';"""));
    }

    [SearchV2PostgresFact]
    public async Task TrashingAProject_TakesItsProliferationRowOutInTheSameWorkerPass()
    {
        await using var host = _database.CreateHost();
        var projectId = await host.SeedProjectAsync("Gyrfalcon trainer");
        var entryId = await host.SeedApprovedProliferationAsync(projectId);
        await host.ResetIndexStateAsync();

        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        Assert.Equal(1, await host.CountEntriesAsync("ProliferationGranular", entryId.ToString()));

        await host.ExecuteAsync($"""UPDATE "Projects" SET "IsDeleted" = TRUE WHERE "Id" = {projectId};""");
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        Assert.Equal(0, await host.CountEntriesAsync("ProliferationGranular", entryId.ToString()));
        Assert.Equal(0L, await host.ScalarAsync<long>("""SELECT COUNT(*) FROM "SearchIndexWorkItems" WHERE "Status" = 3;"""));
    }

    // Regression for 42P08 "could not determine data type of parameter $4": re-indexing any
    // record other than a project passes a null @projectId to "@projectId IS NOT NULL", which
    // PostgreSQL cannot type unless the parameter is. 27 work items failed this way on 23-25 Oct
    // 2026 (fixed in 6822b2dc6) with nothing in CI to catch it.
    [SearchV2PostgresFact]
    public async Task ReindexingARecordThatIsNotAProject_SucceedsOnPostgres()
    {
        await using var host = _database.CreateHost();
        var projectId = await host.SeedProjectAsync("Kestrelwing regression project");
        var documentId = await host.SeedProjectDocumentAsync(projectId, "Kestrelwing regression document");
        await host.ResetIndexStateAsync();
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        Assert.Equal(1, await host.CountEntriesAsync("ProjectDocument", documentId.ToString()));

        // Through the worker, as a queued change would be: the item must not end up failed.
        await host.WithStoreAsync(store => store.EnqueueAsync("ProjectDocument", documentId.ToString(), CancellationToken.None));
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        Assert.Equal(0L, await host.ScalarAsync<long>("""SELECT COUNT(*) FROM "SearchIndexWorkItems" WHERE "Status" = 3 OR "LastError" LIKE '%42P08%';"""));
        Assert.Equal(1, await host.CountEntriesAsync("ProjectDocument", documentId.ToString()));

        // Directly: replacing a non-project entity with nothing removes it without error.
        await host.WithStoreAsync(store => store.ReplaceEntityAsync(
            "ProjectDocument", documentId.ToString(), Array.Empty<SearchProjection>(), host.ProjectionVersion, CancellationToken.None));
        Assert.Equal(0, await host.CountEntriesAsync("ProjectDocument", documentId.ToString()));
    }

    [SearchV2PostgresFact]
    public async Task TrashedAndArchivedProjectDocuments_StayOutAfterAFullRebuild()
    {
        await using var host = _database.CreateHost();
        var liveProject = await host.SeedProjectAsync("Harrierlance live project");
        var trashedProject = await host.SeedProjectAsync("Harrierlance trashed project");
        var archivedProject = await host.SeedProjectAsync("Harrierlance archived project");
        var liveDocument = await host.SeedProjectDocumentAsync(liveProject, "Harrierlance live document");
        var trashedDocument = await host.SeedProjectDocumentAsync(trashedProject, "Harrierlance trashed document");
        var archivedDocument = await host.SeedProjectDocumentAsync(archivedProject, "Harrierlance archived document");
        await host.ExecuteAsync($"""UPDATE "Projects" SET "IsDeleted" = TRUE WHERE "Id" = {trashedProject};""");
        await host.ExecuteAsync($"""UPDATE "Projects" SET "IsArchived" = TRUE WHERE "Id" = {archivedProject};""");
        await host.ResetIndexStateAsync();

        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        Assert.Equal(1, await host.CountEntriesAsync("ProjectDocument", liveDocument.ToString()));
        Assert.Equal(0, await host.CountEntriesAsync("ProjectDocument", trashedDocument.ToString()));
        Assert.Equal(0, await host.CountEntriesAsync("ProjectDocument", archivedDocument.ToString()));
    }

    [SearchV2PostgresFact]
    public async Task TwoLetterSearch_StillFindsATitleThatStartsWithIt_AndAWholeWord()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9301", "Projects", "Projects", "IR seeker upgrade", null),
            host.Entry("Project", "9302", "Projects", "Projects", "Thermal IR camera", null),
            host.Entry("Project", "9303", "Projects", "Projects", "Firing range trainer", null));

        var response = await host.SearchAsync("ir");

        Assert.Equal(SearchV2ExecutionStatus.Success, response.ExecutionStatus);
        var keys = response.Results.Select(result => result.EntityKey).ToArray();
        Assert.Contains("9301", keys);
        Assert.Contains("9302", keys);
        // "Firing" only contains "ir"; two letters are too few for a contains match.
        Assert.DoesNotContain("9303", keys);
    }

    [SearchV2PostgresFact]
    public async Task SearchStatement_RunsUnderTheConfiguredTimeLimit()
    {
        await using var host = _database.CreateHost(services =>
            services.PostConfigure<SearchV2Options>(options => options.QueryTimeoutSeconds = 7));
        await using var connection = await host.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await SearchEngine.SetTrigramThresholdsAsync(connection, transaction, 0.3, 0.5, CancellationToken.None, 7);
        await using var show = new NpgsqlCommand("SHOW statement_timeout;", connection, transaction);
        var inside = (string?)await show.ExecuteScalarAsync();
        await transaction.RollbackAsync();
        await using var after = new NpgsqlCommand("SHOW statement_timeout;", connection);
        var outside = (string?)await after.ExecuteScalarAsync();

        Assert.Equal("7s", inside);
        Assert.NotEqual("7s", outside);
    }

    // After a deployment that bumps ProjectionVersion, the previous index keeps answering
    // until the new one is built, instead of every search falling back to the basic engine.
    [SearchV2PostgresFact]
    public async Task AnIndexOneProjectionVersionOlder_KeepsServingUntilTheNewOneIsBuilt()
    {
        await using var host = _database.CreateHost(services =>
            services.PostConfigure<SearchV2Options>(options => options.MinimumServableProjectionVersion = options.ProjectionVersion - 1));
        var older = host.ProjectionVersion - 1;
        var entry = host.Entry("Project", "9401", "Projects", "Projects", "Lammergeier optics suite", null) with { IndexVersion = older };
        await host.WithStoreAsync(store => store.ReplaceFullGenerationAsync(new[] { entry }, older, CancellationToken.None, allowDowngrade: true));

        var response = await host.SearchAsync("lammergeier");
        var suggestions = await host.SuggestAsync("lammer");

        Assert.Equal(SearchV2ExecutionStatus.Success, response.ExecutionStatus);
        Assert.Contains(response.Results, result => result.EntityKey == "9401");
        Assert.Contains(suggestions, suggestion => suggestion.Title == "Lammergeier optics suite");
    }

    // The readiness probe and the search statement are separate reads. If the worker swaps
    // in the new version between them, the statement must read the new index, not find none.
    [SearchV2PostgresFact]
    public async Task ASwapToTheNewVersionAfterTheReadinessProbe_IsStillServed()
    {
        await using var host = _database.CreateHost(services =>
        {
            services.PostConfigure<SearchV2Options>(options => options.MinimumServableProjectionVersion = options.ProjectionVersion - 1);
            services.AddScoped<ISearchIndexStore>(provider => SwapAfterProbeStore.Create(new SearchIndexStore(provider.GetRequiredService<ApplicationDbContext>())));
        });
        var older = host.ProjectionVersion - 1;
        var oldEntry = host.Entry("Project", "9403", "Projects", "Projects", "Gyrfalcon optics suite", null) with { IndexVersion = older };
        await host.WithStoreAsync(store => store.ReplaceFullGenerationAsync(new[] { oldEntry }, older, CancellationToken.None, allowDowngrade: true));
        SwapAfterProbeStore.NextVersion = host.ProjectionVersion;
        SwapAfterProbeStore.NextGeneration = new[] { host.Entry("Project", "9403", "Projects", "Projects", "Gyrfalcon optics suite", null) };

        var response = await host.SearchAsync("gyrfalcon");

        Assert.Equal(SearchV2ExecutionStatus.Success, response.ExecutionStatus);
        Assert.Contains(response.Results, result => result.EntityKey == "9403");
        Assert.Equal(host.ProjectionVersion, (await host.ReadStateAsync()).IndexVersion);
    }

    [SearchV2PostgresFact]
    public async Task AnIndexOlderThanTheOldestServableVersion_IsNotServed()
    {
        await using var host = _database.CreateHost(services =>
            services.PostConfigure<SearchV2Options>(options => options.MinimumServableProjectionVersion = options.ProjectionVersion));
        var older = host.ProjectionVersion - 1;
        var entry = host.Entry("Project", "9402", "Projects", "Projects", "Bateleur optics suite", null) with { IndexVersion = older };
        await host.WithStoreAsync(store => store.ReplaceFullGenerationAsync(new[] { entry }, older, CancellationToken.None, allowDowngrade: true));

        var response = await host.SearchAsync("bateleur");

        Assert.Equal(SearchV2ExecutionStatus.IndexNotReady, response.ExecutionStatus);
        Assert.Empty(await host.SuggestAsync("batel"));
    }

    [SearchV2PostgresFact]
    public async Task UsageSummary_CountsSearchesAndFallbacks_AndIgnoresSuggestionRows()
    {
        await using var host = _database.CreateHost();
        await host.ExecuteAsync("""
            DELETE FROM "SearchQueryLogs";
            INSERT INTO "SearchQueryLogs" ("Query", "SearchedAtUtc", "UserContextCategory", "ResultCount", "LatencyMs", "Engine", "ZeroResult", "CorrectionOffered") VALUES
                ('radar', NOW(), 'Test', 4, 100, 'V2', FALSE, FALSE),
                ('sonar', NOW(), 'Test', 0, 300, 'V2', TRUE, FALSE),
                ('aura', NOW(), 'Test', 2, 500, 'Legacy-Fallback', FALSE, FALSE),
                ('pin', NOW(), 'Test', 3, 9000, 'V2-Suggest', FALSE, FALSE),
                ('old', NOW() - INTERVAL '3 days', 'Test', 1, 50, 'V2', FALSE, FALSE);
            """);

        using var scope = host.Services.CreateScope();
        var summary = await scope.ServiceProvider.GetRequiredService<ISearchUsageReader>()
            .ReadAsync(TimeSpan.FromHours(24), CancellationToken.None);

        Assert.Equal(3, summary.Searches);
        Assert.Equal(1, summary.FallbackSearches);
        Assert.Equal(300, summary.TypicalMilliseconds);
        Assert.Equal(1d / 3, summary.NoResultShare!.Value, 3);
    }

    // Show more continues after the last row shown. Re-indexing a matching record can move
    // rows across that point (skipped or shown twice), so the next page starts from the top
    // and says so; a change to a record that does not match leaves paging alone.
    [SearchV2PostgresFact]
    public async Task ShowMore_StartsAgainWhenAMatchingRecordChanged_AndContinuesOtherwise()
    {
        await using var host = _database.CreateHost();
        var entries = Enumerable.Range(1, 12)
            .Select(index => host.Entry("Project", (9600 + index).ToString(), "Projects", "Projects", $"Merlin relay {index}", null))
            .Append(host.Entry("Project", "9650", "Projects", "Projects", "Kite antenna", null))
            .ToArray();
        await host.ActivateAsync(entries);

        var first = await host.SearchAsync(new SearchRequest("merlin", PageSize: 5));
        Assert.NotNull(first.NextCursor);

        await host.WithStoreAsync(store => store.ReplaceEntityAsync(
            "Project", "9650", new[] { host.Entry("Project", "9650", "Projects", "Projects", "Kite antenna mast", null) }, host.ProjectionVersion, CancellationToken.None));
        var unaffected = await host.SearchAsync(new SearchRequest("merlin", Cursor: first.NextCursor, PageSize: 5));

        Assert.Equal(SearchV2ExecutionStatus.Success, unaffected.ExecutionStatus);
        Assert.Equal(6, unaffected.Results[0].Rank);
        Assert.Empty(unaffected.Results.Select(result => result.EntityKey).Intersect(first.Results.Select(result => result.EntityKey)));

        await host.WithStoreAsync(store => store.ReplaceEntityAsync(
            "Project", "9612", new[] { host.Entry("Project", "9612", "Projects", "Projects", "Merlin relay 12 refit", null) }, host.ProjectionVersion, CancellationToken.None));
        var changed = await host.SearchAsync(new SearchRequest("merlin", Cursor: unaffected.NextCursor, PageSize: 5));

        Assert.Equal(SearchV2ExecutionStatus.StaleCursor, changed.ExecutionStatus);
        Assert.Equal(1, changed.Results[0].Rank);
        Assert.NotNull(changed.NextCursor);
        var continued = await host.SearchAsync(new SearchRequest("merlin", Cursor: changed.NextCursor, PageSize: 5));
        Assert.Equal(SearchV2ExecutionStatus.Success, continued.ExecutionStatus);
        Assert.Equal(6, continued.Results[0].Rank);
    }

    [SearchV2PostgresFact]
    public async Task DidYouMean_KeepsJoiners_AndAnAcronymAfterAHyphenatedWord()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9111", "Projects", "Projects", "Hyderabad trials", null),
            host.Entry("Project", "9112", "Projects", "Projects", "Atoms laboratory", null),
            host.Entry("Project", "9113", "Projects", "Projects", "Anti tank survey", null));

        var joined = await host.SearchAsync("IR&D hydrbad");
        var acronym = await host.SearchAsync("anti-tank ATOMZ hydrbad");
        var typo = await host.SearchAsync("anti-tank atomz hydrbad");
        var identifier = await host.SearchAsync("atomz-123 hydrbad");
        var capitalised = await host.SearchAsync("Hydrbad Trials");

        // The suggestion is the typed text with the corrected words in place.
        Assert.Equal("IR&D hyderabad", joined.CorrectedQuery);
        // Typed in capitals it is an acronym and stays; typed in lower case it is a typo.
        Assert.Equal("anti-tank ATOMZ hyderabad", acronym.CorrectedQuery);
        Assert.Equal("anti-tank atoms hyderabad", typo.CorrectedQuery);
        // A word with a digit is an identifier: none of its parts is "corrected".
        Assert.Equal("atomz-123 hyderabad", identifier.CorrectedQuery);
        Assert.Equal("Hyderabad Trials", capitalised.CorrectedQuery);
    }

    // Dates are IST days: a record from 15 Nov 02:00 IST (14 Nov 20:30 UTC) is a 15 Nov record.
    [SearchV2PostgresFact]
    public async Task DateFilter_UsesIstDays()
    {
        await using var host = _database.CreateHost();
        var earlyMorningIst = new DateTimeOffset(2026, 11, 14, 20, 30, 0, TimeSpan.Zero);
        var dateOnly = new DateTimeOffset(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
        await host.ActivateAsync(
            host.Entry("Project", "9821", "Projects", "Projects", "Tanager uplink morning", null) with { EventDateUtc = earlyMorningIst },
            host.Entry("Project", "9822", "Projects", "Projects", "Tanager uplink dated", null) with { EventDateUtc = dateOnly });

        var fromFifteenth = await host.SearchAsync(new SearchRequest("tanager", DateFrom: new DateOnly(2026, 11, 15)));
        var toFourteenth = await host.SearchAsync(new SearchRequest("tanager", DateTo: new DateOnly(2026, 11, 14)));

        Assert.Equal(new[] { "9821", "9822" }, fromFifteenth.Results.Select(result => result.EntityKey).OrderBy(key => key).ToArray());
        Assert.Empty(toFourteenth.Results);
    }

    // A three-letter word shares half its trigrams with every word starting with the same two
    // letters; near-miss matching starts at four letters.
    [SearchV2PostgresFact]
    public async Task NearMiss_IgnoresThreeLetterWords_ButStillCatchesALongerTypo()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(host.Entry("Project", "9801", "Projects", "Projects", "Dravidian corridor survey", null));

        var threeLetters = await host.SearchAsync("drv");
        var typo = await host.SearchAsync("dravidain");

        Assert.Empty(threeLetters.Results);
        var hit = Assert.Single(typo.Results);
        Assert.Equal(SearchEngine.NearMissTier, hit.MatchTier);
    }

    // "Zen Technologies" listed every "Transfer of Technology" record: "zen" was too short to
    // compare and was ignored. It must be in the record, in either form.
    [SearchV2PostgresFact]
    public async Task NearMiss_NeedsTheShortWordsInTheRecord()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9803", "Projects", "Projects", "Dravidian corridor training", null),
            host.Entry("Project", "9804", "Projects", "Projects", "Dravidian corridor survey", null));

        Assert.Empty((await host.SearchAsync("zen dravidain")).Results);
        Assert.Equal("9803", Assert.Single((await host.SearchAsync("trg dravidain")).Results).EntityKey);
        Assert.Equal(2, (await host.SearchAsync("the dravidain")).Results.Count);
    }

    [SearchV2PostgresFact]
    public async Task WordsInQuotationMarks_MustAppearTogether()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9701", "Projects", "Projects", "Quellmar fire control unit", null),
            host.Entry("Project", "9702", "Projects", "Projects", "Quellmar control of fire", null),
            host.Entry("Project", "9704", "Projects", "Projects", "Quellmar anti-tank trials", null),
            host.Entry("ProjectDocument", "9703", "Project documents", "Documents", "Quellmar noting", null)
                with { NarrativeText = "The fire control panel was seen." });

        async Task<string[]> Find(string query) =>
            (await host.SearchAsync(query)).Results.Select(result => result.EntityKey).Order().ToArray();
        Assert.Equal(["9701", "9702", "9703"], await Find("quellmar fire control"));
        Assert.Equal(["9701", "9703"], await Find("quellmar \"fire control\""));
        Assert.Equal(["9704"], await Find("\u201Canti tank\u201D quellmar"));
        Assert.Equal(["9704"], await Find("quellmar \"anti-tank trials\""));
        Assert.Equal(["9701", "9703", "9704"], await Find("\"fire control\" OR \"anti-tank\""));
        Assert.Empty(await Find("\"control fire quellmar\""));
        // Words of one side and the phrase of the other do not add up to a match.
        Assert.Equal(["9702"], await Find("\"control of fire\" quellmar OR \"fire control\" trials"));
        // Near-miss matches follow the same rule.
        Assert.Empty(await Find("\"quellmarr control\""));
    }

    [SearchV2PostgresFact]
    public async Task ShortForms_AreFoundOnBothSidesOfAnOr()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9721", "Projects", "Projects", "Quorndon Tk", null),
            host.Entry("Project", "9722", "Projects", "Projects", "Vexmoor Sml", null),
            host.Entry("Project", "9723", "Projects", "Projects", "Vexmoor radar", null));

        Assert.Equal(
            ["9721", "9722"],
            (await host.SearchAsync("quorndon tank OR vexmoor simulator")).Results.Select(result => result.EntityKey).Order());
    }

    // "tech" is a known term, so "zen tech" missed the firm as soon as another record had both words.
    [SearchV2PostgresFact]
    public async Task AKnownTermAfterAnotherWord_AlsoFindsLongerWords_BelowTheRest()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9711", "Projects", "Projects", "Zenquill Technologies", null),
            host.Entry("ProjectDocument", "9712", "Project documents", "Documents", "Minutes", null)
                with { NarrativeText = "Zenquill gave the tech details." });

        Assert.Equal(["9712", "9711"], (await host.SearchAsync("zenquill tech")).Results.Select(result => result.EntityKey));
        Assert.DoesNotContain((await host.SearchAsync("tech")).Results, result => result.EntityKey == "9711" && result.MatchTier == SearchEngine.LongerWordTier);
    }

    // Titles say "Tk" and "Arty": the approved word list supplies the full word to offer.
    [SearchV2PostgresFact]
    public async Task DidYouMean_OffersAnApprovedWord_AlsoForALeftOutLetter()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(Enumerable.Range(1, SearchCorrectionService.RecordsThatShowAWordIsRight)
            .Select(index => host.Entry("Project", $"99{index}1", "Projects", "Projects", $"Tk Arty Sml {index}", null))
            .Append(host.Entry("Project", "9950", "Projects", "Projects", "Zeno study", null))
            .Append(host.Entry("ProjectDocument", "9951", "Project documents", "Documents", "Scanned noting", null)
                with { NarrativeText = "A growing interest in the artilery trainer." })
            .ToArray());

        Assert.Equal("tank simulator", (await host.SearchAsync("tnk simulator")).CorrectedQuery);
        Assert.Equal("tank", (await host.SearchAsync("tnk")).CorrectedQuery);
        // One scanned document has the same mistake: it is found, and the word is still offered.
        var misspelt = await host.SearchAsync("Artilery");
        Assert.Contains(misspelt.Results, result => result.EntityKey == "9951");
        Assert.Equal("Artillery", misspelt.CorrectedQuery);
        // In capitals it is an acronym; "zeno" is in one record only.
        Assert.Null((await host.SearchAsync("TNK simulator")).CorrectedQuery);
        Assert.Null((await host.SearchAsync("zen simulator")).CorrectedQuery);
    }

    // "Holographic Sand Model" offered "Holographic Hand Mode".
    [SearchV2PostgresFact]
    public async Task DidYouMean_LeavesAWordThatSeveralRecordsUse()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(Enumerable.Range(1, SearchCorrectionService.RecordsThatShowAWordIsRight)
            .Select(index => host.Entry("ProjectDocument", $"98{index}0", "Project documents", "Documents", $"Range file {index}", null)
                with { NarrativeText = "Laid out on a sand table." })
            .Append(host.Entry("Project", "9805", "Projects", "Projects", "Hand gesture trials", null))
            .Append(host.Entry("Project", "9806", "Projects", "Projects", "Hyderabad visit", null))
            .ToArray());

        Assert.Null((await host.SearchAsync("sand kaleidoscope")).CorrectedQuery);
        Assert.Equal("sand hyderabad", (await host.SearchAsync("sand hydrbad")).CorrectedQuery);
    }

    // An exact match on another tab must not turn off near-miss matches for this one.
    [SearchV2PostgresFact]
    public async Task NearMiss_OnAFilteredTab_IsNotTurnedOffByAnExactMatchOutsideIt()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9811", "Projects", "Projects", "Quillfeather", null),
            host.Entry("ProjectDocument", "9812", "Project documents", "Documents", "Quilfeather manual", null));

        var all = await host.SearchAsync(new SearchRequest("quillfeather"));
        var documents = await host.SearchAsync(new SearchRequest("quillfeather", Categories: new[] { "Documents" }));

        Assert.Equal(new[] { "9811" }, all.Results.Select(result => result.EntityKey).ToArray());
        var document = Assert.Single(documents.Results);
        Assert.Equal("9812", document.EntityKey);
        Assert.Equal(SearchEngine.NearMissTier, document.MatchTier);
    }

    // Each suggestion branch passes on its best 200 candidates; the exact title still leads
    // when a prefix matches far more rows than that.
    [SearchV2PostgresFact]
    public async Task Suggestions_KeepTheBestMatch_WhenAPrefixMatchesHundredsOfRows()
    {
        await using var host = _database.CreateHost();
        var entries = Enumerable.Range(1, SearchEngine.SuggestionCandidatesPerBranch + 50)
            .Select(index => host.Entry("Training", $"t{index}", "Training tracker", "Trackers", $"Kitewing drill session {index:000}", null))
            .Append(host.Entry("Project", "9831", "Projects", "Projects", "Kitewing", null))
            .ToArray();
        await host.ActivateAsync(entries);

        var suggestions = await host.SuggestAsync("kitewing");

        Assert.Equal("Kitewing", suggestions[0].Title);
        Assert.True(suggestions.Count > 1);
    }

    // More than 200 projects share the prefix; a record of another type titled exactly as typed
    // still ranks first, as it does without the cap (match priority comes before projects).
    [SearchV2PostgresFact]
    public async Task Suggestions_KeepAnExactTitle_WhenMoreProjectsThanTheCapShareThePrefix()
    {
        await using var host = _database.CreateHost();
        var entries = Enumerable.Range(1, SearchEngine.SuggestionCandidatesPerBranch + 1)
            .Select(index => host.Entry("Project", (20000 + index).ToString(), "Projects", "Projects", $"Gannetry {index:000}", null))
            .Append(host.Entry("Training", "gannetry", "Training tracker", "Trackers", "Gannetry", null))
            .ToArray();
        await host.ActivateAsync(entries);

        var suggestions = await host.SuggestAsync("gannetry");

        Assert.Equal("Gannetry", suggestions[0].Title);
    }

    // Hundreds of rows of one record (a row per Proliferation entry under its project's title)
    // must not fill the cap and crowd out other records.
    [SearchV2PostgresFact]
    public async Task Suggestions_CountRecordsNotRows_WhenOneRecordHasHundredsOfRows()
    {
        await using var host = _database.CreateHost();
        var entries = Enumerable.Range(1, SearchEngine.SuggestionCandidatesPerBranch + 50)
            .Select(index => host.Entry("ProliferationGranular", $"p{index}", "Proliferation", "Trackers", "Alpha plover — Proliferation", null)
                with { CanonicalEntityType = "Project", CanonicalEntityKey = "21001", UpdatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(index) })
            .Concat(Enumerable.Range(2, 5).Select(index => host.Entry("ProliferationGranular", $"q{index}", "Proliferation", "Trackers", $"Plover {index} — Proliferation", null)
                with { CanonicalEntityType = "Project", CanonicalEntityKey = (21000 + index).ToString() }))
            .ToArray();
        await host.ActivateAsync(entries);

        var suggestions = await host.SuggestAsync("proliferation");

        Assert.Equal(6, suggestions.Count);
    }

    // A long document matched by English stems ("accepted", "reports" for "acceptance report"),
    // with the two words far apart, shows an excerpt with the match marked and says where it
    // was found, instead of its metadata line.
    [SearchV2PostgresFact]
    public async Task ADocumentMatchedByStems_ShowsTheMatchInItsExcerpt_AndSaysWhereItWasFound()
    {
        await using var host = _database.CreateHost();
        var filler = string.Concat(Enumerable.Repeat("Routine maintenance schedule for the workshop. ", 300));
        var body = "Introduction to the trial. " + filler + "The board accepted the equipment after firing. " + filler + "Two reports were filed.";
        await host.ActivateAsync(
            host.Entry("ProjectDocument", "9851", "Project documents", "Documents", "Wren gearbox file", null)
                with { StructuredText = "Wren programme · Published", NarrativeText = body });

        var response = await host.SearchAsync("acceptance report");

        var hit = Assert.Single(response.Results, result => result.EntityKey == "9851");
        // The excerpt shows one of the matches marked ("reports" or "accepted"), not the opening words.
        Assert.Contains(hit.SnippetSegments, segment => segment.Highlighted
            && (segment.Text.StartsWith("accept", StringComparison.OrdinalIgnoreCase) || segment.Text.StartsWith("report", StringComparison.OrdinalIgnoreCase)));
        Assert.NotNull(hit.MatchedField);
        Assert.Contains("text", hit.MatchedField!, StringComparison.OrdinalIgnoreCase);
    }

    // A stop word in the query ("the") is not an anchor: the excerpt still finds the match far
    // into the text instead of starting at the first "The".
    [SearchV2PostgresFact]
    public async Task AStopWordInTheQuery_DoesNotAnchorTheExcerpt()
    {
        await using var host = _database.CreateHost();
        var filler = string.Concat(Enumerable.Repeat("Routine maintenance schedule for the workshop. ", 300));
        var body = "The introduction. " + filler + "The board accepted the equipment and filed its reports.";
        await host.ActivateAsync(
            host.Entry("ProjectDocument", "9852", "Project documents", "Documents", "Thrush gearbox file", null)
                with { StructuredText = "Thrush programme · Published", NarrativeText = body });

        var response = await host.SearchAsync("the acceptance report");

        var hit = Assert.Single(response.Results, result => result.EntityKey == "9852");
        Assert.Contains(hit.SnippetSegments, segment => segment.Highlighted && segment.Text.StartsWith("accept", StringComparison.OrdinalIgnoreCase));
    }

    // A stem only anchors the excerpt as a word with an inflection ending: "Stationery" at the
    // top does not pull the window away from "stations" far into the text.
    [SearchV2PostgresFact]
    public async Task AWordThatOnlyStartsWithTheStem_DoesNotAnchorTheExcerpt()
    {
        await using var host = _database.CreateHost();
        var filler = string.Concat(Enumerable.Repeat("Routine maintenance schedule for the workshop. ", 300));
        await host.ActivateAsync(
            host.Entry("ProjectDocument", "9854", "Project documents", "Documents", "Linnet gearbox file", null)
                with { StructuredText = "Linnet programme · Published", NarrativeText = "Stationery cupboard list. " + filler + "Radar stations were moved north." });

        var response = await host.SearchAsync("stations");

        var hit = Assert.Single(response.Results, result => result.EntityKey == "9854");
        Assert.Contains(hit.SnippetSegments, segment => segment.Highlighted && string.Equals(segment.Text, "stations", StringComparison.OrdinalIgnoreCase));
    }

    // A typed word anchors the excerpt only where it starts a word: "ir" inside "their" at the
    // top does not pull the window away from "IR sensor" far into the text.
    [SearchV2PostgresFact]
    public async Task AWordInsideALongerWord_DoesNotAnchorTheExcerpt()
    {
        await using var host = _database.CreateHost();
        var filler = string.Concat(Enumerable.Repeat("Routine maintenance schedule for the workshop. ", 300));
        await host.ActivateAsync(
            host.Entry("ProjectDocument", "9855", "Project documents", "Documents", "Bunting gearbox file", null)
                with { StructuredText = "Bunting programme · Published", NarrativeText = "Units and their stores. " + filler + "The IR sensor passed the trial." });

        var response = await host.SearchAsync("ir sensor");

        var hit = Assert.Single(response.Results, result => result.EntityKey == "9855");
        Assert.Contains(hit.SnippetSegments, segment => segment.Highlighted && string.Equals(segment.Text, "IR", StringComparison.Ordinal));
    }

    // "tk" finds a document that says only "tank", far into its text: the excerpt shows it.
    [SearchV2PostgresTheory]
    [InlineData("tk", "tank")]
    [InlineData("atgm", "anti-tank guided missile")]
    public async Task AMatchInTheOtherForm_AnchorsAndMarksTheExcerpt(string typed, string written)
    {
        await using var host = _database.CreateHost();
        var filler = string.Concat(Enumerable.Repeat("Routine maintenance schedule for the workshop. ", 300));
        await host.ActivateAsync(
            host.Entry("ProjectDocument", "9854", "Project documents", "Documents", "Siskin range file", null)
                with { StructuredText = "Siskin programme · Published", NarrativeText = "Opening notes. " + filler + $"The {written} crew signed the batch." });

        var hit = Assert.Single((await host.SearchAsync(typed)).Results, result => result.EntityKey == "9854");

        Assert.Contains(written, string.Concat(hit.SnippetSegments.Select(segment => segment.Text)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(hit.SnippetSegments, segment => segment.Highlighted);
    }

    // A two-letter word ("QA") still anchors the excerpt when it first appears far into the text.
    [SearchV2PostgresFact]
    public async Task ATwoLetterWord_StillAnchorsTheExcerpt()
    {
        await using var host = _database.CreateHost();
        var filler = string.Concat(Enumerable.Repeat("Routine maintenance schedule for the workshop. ", 300));
        await host.ActivateAsync(
            host.Entry("ProjectDocument", "9853", "Project documents", "Documents", "Siskin gearbox file", null)
                with { StructuredText = "Siskin programme · Published", NarrativeText = "Opening notes. " + filler + "The QA team signed the batch." });

        var response = await host.SearchAsync("qa");

        var hit = Assert.Single(response.Results, result => result.EntityKey == "9853");
        Assert.Contains(hit.SnippetSegments, segment => segment.Highlighted && string.Equals(segment.Text, "QA", StringComparison.Ordinal));
    }

    // Titles are written in short forms ("TK T-72 Gunnery Sml"); a search in full words finds
    // them, words apart included, and the other way round. The match is marked in the title.
    [SearchV2PostgresTheory]
    [InlineData("tank simulator")]
    [InlineData("tk sml")]
    [InlineData("gunnery simulators")]
    public async Task ShortForms_FindTheRecordWhicheverFormWasTyped(string typed)
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9871", "Projects", "Projects", "TK T-72 Gunnery Sml", null),
            host.Entry("Project", "9872", "Projects", "Projects", "Tank gunnery simulator", null),
            host.Entry("Project", "9873", "Projects", "Projects", "Bridge laying rig", null));

        var response = await host.SearchAsync(typed);

        Assert.Equal(new[] { "9871", "9872" }, response.Results.Select(result => result.EntityKey).Order().ToArray());
        Assert.All(response.Results, result => Assert.Contains(result.TitleSegments, segment => segment.Highlighted));
        Assert.All(response.Results, result => Assert.Equal("Title", result.MatchedField));
    }

    // "tk" and "tank" list the same records: in body text as well as titles, and neither
    // brings in a longer word ("mor" is mortar, not "more").
    [SearchV2PostgresTheory]
    [InlineData("tk", "tank")]
    [InlineData("mor", "mortar")]
    [InlineData("trg sml", "training simulator")]
    public async Task ShortForms_BothFormsListTheSameRecords(string shortForm, string fullWords)
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("ProjectDocument", "9891", "Project documents", "Documents", "Precis", null)
                with { NarrativeText = "The tank crew and the mortar detachment use the training simulator." },
            host.Entry("ProjectDocument", "9892", "Project documents", "Documents", "Handing note", null)
                with { NarrativeText = "Tk crew and mor det on the trg sml." },
            host.Entry("Project", "9893", "Projects", "Projects", "Tk Mor Trg Sml", null),
            host.Entry("Project", "9894", "Projects", "Projects", "Moral and more: tankers' trgx smlx", null));

        async Task<string[]> Keys(string query) =>
            (await host.SearchAsync(query)).Results.Select(result => result.EntityKey).Order().ToArray();

        Assert.Equal(new[] { "9891", "9892", "9893" }, await Keys(shortForm));
        Assert.Equal(new[] { "9891", "9892", "9893" }, await Keys(fullWords));
    }

    [SearchV2PostgresFact]
    public async Task Suggestions_LeaveOutAShortFormTheRecordUsesInItsOtherMeaning()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9905", "Projects", "Projects", "AR Rifle Trainer", null),
            host.Entry("DocRepoDocument", "9906", "Document repository", "Documents", "Leave policy AR 14", null)
                with { NarrativeText = "Issued under the Army Rules." });

        Assert.Equal("AR Rifle Trainer", Assert.Single(await host.SuggestAsync("augmented reality")).Title);
        Assert.Equal("AR Rifle Trainer", Assert.Single(await host.SuggestAsync("augmented real")).Title);
    }

    // "AR" is a word of its own: records about AR come before those numbered "ARPP …".
    [SearchV2PostgresFact]
    public async Task AKnownShortForm_PutsItsOwnRecordsBeforeLongerWords()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("DocRepoDocument", "9907", "Document repository", "Documents", "ARPP 2026-27", null)
                with { Terms = [new SearchProjectionTerm("ARPP 2026-27", "arpp 2026 27", SearchTermKinds.Identifier)] },
            host.Entry("Project", "9908", "Projects", "Projects", "Mannequin with AR overlay", null));

        Assert.Equal("Mannequin with AR overlay", (await host.SuggestAsync("ar"))[0].Title);
        Assert.Equal("ARPP 2026-27", (await host.SuggestAsync("arp"))[0].Title);
        Assert.Equal("9908", Assert.Single((await host.SearchAsync("ar")).Results).EntityKey);
    }

    // The drop-down knows the short forms too, while the last word is still being typed. Titles
    // with the typed word come first.
    [SearchV2PostgresTheory]
    [InlineData("tank")]
    [InlineData("tank simulator")]
    [InlineData("tank simul")]
    [InlineData("gunnery simulator tank")]
    public async Task Suggestions_IncludeTitlesInTheOtherForm_AfterTheTypedOne(string typed)
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9901", "Projects", "Projects", "TK T-72 Gunnery Sml", null),
            host.Entry("Project", "9902", "Projects", "Projects", "Gunnery simulator for tank crews", null),
            host.Entry("Project", "9903", "Projects", "Projects", "Bridge laying rig", null));

        var suggestions = await host.SuggestAsync(typed);

        Assert.Equal(
            new[] { "Gunnery simulator for tank crews", "TK T-72 Gunnery Sml" },
            suggestions.Select(suggestion => suggestion.Title).ToArray());
    }

    // AR, SoW and ToT have two meanings and both are kept: "AR" finds both, a full meaning
    // finds its own records and none that spell out the other one.
    [SearchV2PostgresFact]
    public async Task AShortFormWithTwoMeanings_FindsBoth_AndTheSearchDecides()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9881", "Projects", "Projects", "Augmented Reality maintenance aid (AR)", null),
            host.Entry("DocRepoDocument", "9882", "Document repository", "Documents", "Army Rules 1954", null),
            host.Entry("DocRepoDocument", "9883", "Document repository", "Documents", "Army Rules summary, AR 13", null),
            // The title says only "AR": its body says which meaning.
            host.Entry("DocRepoDocument", "9884", "Document repository", "Documents", "Leave policy AR 14", null)
                with { NarrativeText = "Issued under the Army Rules." });

        async Task<string[]> Keys(string query) =>
            (await host.SearchAsync(query)).Results.Select(result => result.EntityKey).ToArray();

        Assert.Equal(new[] { "9881", "9882", "9883", "9884" }, (await Keys("AR")).Order().ToArray());
        Assert.Equal(new[] { "9882", "9883", "9884" }, (await Keys("army rules")).Order().ToArray());
        Assert.Equal(new[] { "9881" }, await Keys("augmented reality"));
    }

    // "-word" excludes, as in web search: "simulator -drone" must not return drone simulators
    // (it used to return only them), and the English form drops "drones" too.
    [SearchV2PostgresFact]
    public async Task AMinusWord_ExcludesRecordsContainingIt()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9861", "Projects", "Projects", "Gunnery simulator trainer", null),
            host.Entry("Project", "9862", "Projects", "Projects", "Drone gunnery simulator", null),
            host.Entry("Project", "9863", "Projects", "Projects", "Drones gunnery simulator rig", null));

        var response = await host.SearchAsync("gunnery simulator -drone");

        Assert.Equal(new[] { "9861" }, response.Results.Select(result => result.EntityKey).ToArray());
        Assert.Equal(1, response.TotalHits);
    }

    // Records with an excluded word do not count as exact matches, so near misses still show.
    [SearchV2PostgresFact]
    public async Task ExcludedRecords_DoNotTurnOffNearMissMatches()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9871", "Projects", "Projects", "Quillwren drone", null),
            host.Entry("ProjectDocument", "9872", "Project documents", "Documents", "Quilwren manual", null));

        var response = await host.SearchAsync("quillwren -drone");

        Assert.Equal(new[] { "9872" }, response.Results.Select(result => result.EntityKey).ToArray());
    }

    // Did-you-mean still works with an exclusion, and keeps it in the offered search.
    [SearchV2PostgresFact]
    public async Task DidYouMean_KeepsTheExclusions()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(host.Entry("Project", "9873", "Projects", "Projects", "Hyderabad trials", null));

        var response = await host.SearchAsync("hydrbad -drone");

        Assert.Equal("hyderabad -drone", response.CorrectedQuery);
    }

    // A related chip opens Source + Project; its number is what that list shows. Two trainings
    // clustered under their project are one result there, so the chip says 1, not 2.
    [SearchV2PostgresFact]
    public async Task RelatedChipCount_IsWhatItsLinkLists()
    {
        await using var host = _database.CreateHost();
        SearchProjection UnderProject(SearchProjection entry) => entry with { CanonicalEntityType = "Project", CanonicalEntityKey = "9901", ParentProjectId = 9901 };
        await host.ActivateAsync(
            UnderProject(host.Entry("Project", "9901", "Projects", "Projects", "Gyrfalcon trainer", null)),
            UnderProject(host.Entry("Training", "t-1", "Training tracker", "Trackers", "Gyrfalcon trainer training one", null)),
            UnderProject(host.Entry("Training", "t-2", "Training tracker", "Trackers", "Gyrfalcon trainer training two", null)));

        var project = Assert.Single((await host.SearchAsync("gyrfalcon")).Results);
        var chip = Assert.Single(project.RelatedResults);
        Assert.Equal("Training tracker", chip.SourceModule);

        var linked = await host.SearchAsync(new SearchRequest("gyrfalcon", Sources: new[] { chip.SourceModule }, ProjectIds: new[] { 9901 }));
        Assert.Equal(linked.FilteredHits, chip.Count);
        Assert.Equal(1, chip.Count);
    }

    // When the result has no project, its chip opens the whole source; the count is the whole
    // source's matches too, not one project's (it used to take the cluster's other rows' project).
    [SearchV2PostgresFact]
    public async Task RelatedChipCount_WithoutAProject_CountsTheWholeSource()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Training", "t-41", "Training tracker", "Trackers", "Ospreyhold training", null),
            host.Entry("ProjectTot", "9941", "ToT", "Trackers", "Ospreyhold transfer", null) with { CanonicalEntityType = "Training", CanonicalEntityKey = "t-41", ParentProjectId = 9941 },
            host.Entry("ProjectTot", "9942", "ToT", "Trackers", "Ospreyhold transfer two", null) with { ParentProjectId = 9942 });

        var training = Assert.Single((await host.SearchAsync("ospreyhold")).Results, result => result.EntityType == "Training");
        var chip = Assert.Single(training.RelatedResults);
        Assert.Equal("ToT", chip.SourceModule);

        var linked = await host.SearchAsync(new SearchRequest("ospreyhold", Sources: new[] { "ToT" }));
        Assert.Equal(linked.FilteredHits, chip.Count);
        Assert.Equal(2, chip.Count);
    }

    // A source typed in another case ("training TRACKER" in a hand-edited URL) still filters.
    [SearchV2PostgresFact]
    public async Task SourceFilter_IgnoresCase()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9911", "Projects", "Projects", "Merlinfall radar", null),
            host.Entry("Training", "t-9", "Training tracker", "Trackers", "Merlinfall radar course", null));

        var response = await host.SearchAsync(new SearchRequest("merlinfall", Sources: new[] { "training TRACKER" }));

        Assert.Equal(new[] { "t-9" }, response.Results.Select(result => result.EntityKey).ToArray());
    }

    // A title that starts with the typed word comes before one that only contains it, even
    // when the other is newer ("DRONA - MK-3" before "… SIMULATOR (DRONA) …").
    [SearchV2PostgresFact]
    public async Task Suggestions_TitlesStartingWithTheWordComeFirst()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(
            host.Entry("Project", "9931", "Projects", "Projects", "Small arms trainer (Brannoc) firing", null),
            host.Entry("Project", "9932", "Projects", "Projects", "Brannoc mk 3", null) with { UpdatedAtUtc = DateTimeOffset.UtcNow.AddYears(-1) });

        var suggestions = await host.SuggestAsync("brannoc");

        Assert.Equal(new[] { "Brannoc mk 3", "Small arms trainer (Brannoc) firing" }, suggestions.Select(suggestion => suggestion.Title).Take(2).ToArray());
    }

    [SearchV2PostgresFact]
    public async Task CorrectionFailure_StillServesTheValidV2Response()
    {
        await using var host = _database.CreateHost(services =>
            services.AddScoped<ISearchCorrectionService, ThrowingCorrectionService>());
        await host.ActivateAsync(host.Entry("Project", "9101", "Projects", "Projects", "Peregrine sonar programme", null));

        var response = await host.SearchAsync("zzqqxyzzy");

        Assert.True(response.IsReady);
        Assert.Equal(SearchV2ExecutionStatus.Success, response.ExecutionStatus);
        Assert.Null(response.CorrectedQuery);
    }

    // Re-indexing a project whose documents must be rewritten reads them a page at a time too.
    [SearchV2PostgresFact]
    public async Task ProjectReindex_ReadsItsDocumentsAPageAtATime()
    {
        await using var host = _database.CreateHost();
        var projectId = await host.SeedProjectAsync("Pagewise curlew suite");
        for (var index = 0; index < SearchProjectionBuilder.DocumentPageSize + 1; index++)
        {
            await host.SeedProjectDocumentAsync(projectId, $"Curlew page {index}");
        }

        var batches = new List<IReadOnlyList<SearchProjection>>();
        await host.WithBuilderAsync(async builder =>
        {
            await foreach (var batch in builder.BuildProjectWithDocumentsInBatchesAsync(projectId, CancellationToken.None)) batches.Add(batch);
        });

        Assert.Equal("Project", Assert.Single(batches[0]).EntityType);
        var documentBatches = batches.Skip(1).ToArray();
        Assert.Equal(2, documentBatches.Length);
        Assert.All(documentBatches, batch => Assert.True(batch.Count <= SearchProjectionBuilder.DocumentPageSize));
        Assert.Equal(SearchProjectionBuilder.DocumentPageSize + 1, documentBatches.Sum(batch => batch.Count));
    }

    // A full rebuild reads documents a page at a time, so the OCR text of every document is
    // never in memory at once; every document still reaches the index.
    [SearchV2PostgresFact]
    public async Task FullRebuild_ReadsDocumentsAPageAtATime()
    {
        await using var host = _database.CreateHost();
        var projectId = await host.SeedProjectAsync("Pagewise lantern suite");
        var seeded = new List<int>();
        for (var index = 0; index < SearchProjectionBuilder.DocumentPageSize + 1; index++)
        {
            seeded.Add(await host.SeedProjectDocumentAsync(projectId, $"Lantern page {index}"));
        }

        var documentBatches = new List<string[]>();
        await host.WithBuilderAsync(async builder =>
        {
            await foreach (var batch in builder.BuildAllInBatchesAsync(CancellationToken.None))
            {
                var documents = batch.Where(p => p.EntityType == "ProjectDocument").Select(p => p.EntityKey).ToArray();
                if (documents.Length > 0) documentBatches.Add(documents);
            }
        });

        Assert.All(documentBatches, batch => Assert.True(batch.Length <= SearchProjectionBuilder.DocumentPageSize));
        var built = documentBatches.SelectMany(batch => batch).ToHashSet();
        Assert.All(seeded, id => Assert.Contains(id.ToString(), built));
        Assert.True(documentBatches.Count >= 2);
    }

    // The rebuild is one transaction: a failure part-way leaves the active index as it was.
    [SearchV2PostgresFact]
    public async Task FullRebuild_FailingPartWay_LeavesTheActiveIndexAlone()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(host.Entry("Project", "9701", "Projects", "Projects", "Steadfast beacon", null));
        var before = await host.ReadStateAsync();

        async IAsyncEnumerable<IReadOnlyList<SearchProjection>> FailAfterOneBatch()
        {
            yield return new[] { host.Entry("Project", "9702", "Projects", "Projects", "Half written beacon", null) };
            await Task.Yield();
            throw new InvalidOperationException("Source read failed.");
        }

        await host.WithStoreAsync(async store =>
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.ReplaceFullGenerationAsync(FailAfterOneBatch(), host.ProjectionVersion, CancellationToken.None)));

        Assert.Equal(before, await host.ReadStateAsync());
        Assert.Equal(1, await host.CountEntriesAsync("Project", "9701"));
        Assert.Equal(0, await host.CountEntriesAsync("Project", "9702"));
    }

    // Batched writes keep the old upsert rule: a record written twice keeps only its last
    // version, terms included, whether the copies share a batch or not.
    [SearchV2PostgresFact]
    public async Task FullRebuild_ARecordWrittenTwice_KeepsItsLastVersionAndTerms()
    {
        await using var host = _database.CreateHost();
        async IAsyncEnumerable<IReadOnlyList<SearchProjection>> Batches()
        {
            yield return new[]
            {
                host.Entry("Project", "9711", "Projects", "Projects", "Draft falconet", null),
                host.Entry("Project", "9711", "Projects", "Projects", "Second falconet", null)
            };
            await Task.Yield();
            yield return new[] { host.Entry("Project", "9711", "Projects", "Projects", "Final falconet", null) };
        }

        var written = 0;
        await host.WithStoreAsync(async store => written = await store.ReplaceFullGenerationAsync(Batches(), host.ProjectionVersion, CancellationToken.None));

        Assert.Equal(3, written);
        Assert.Equal(1, await host.CountEntriesAsync("Project", "9711"));
        var final = await host.SearchAsync("final falconet");
        Assert.Contains(final.Results, result => result.EntityKey == "9711" && result.Title == "Final falconet");
        Assert.Empty((await host.SearchAsync("draft")).Results);
        await using var connection = await host.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT string_agg(t."NormalizedTerm", ',' ORDER BY t."NormalizedTerm")
            FROM "SearchEntryTerms" t
            JOIN "SearchEntries" e ON e."Id" = t."SearchEntryId"
            WHERE e."EntityType" = 'Project' AND e."EntityKey" = '9711'
              AND e."Generation" = (SELECT "ActiveGeneration" FROM "SearchIndexState" WHERE "Id" = 1);
            """;
        Assert.Equal("final falconet", await command.ExecuteScalarAsync());
    }

    [SearchV2PostgresFact]
    public async Task FullRebuild_RefusesToReplaceANewerProjectionVersion()
    {
        await using var host = _database.CreateHost();
        await host.ActivateAsync(host.Entry("Project", "9201", "Projects", "Projects", "Newer generation", null));
        var before = await host.ReadStateAsync();

        await host.WithStoreAsync(async store =>
        {
            await Assert.ThrowsAsync<SearchIndexSupersededException>(() =>
                store.ReplaceFullGenerationAsync(Array.Empty<SearchProjection>(), host.ProjectionVersion - 1, CancellationToken.None));
        });

        var after = await host.ReadStateAsync();
        Assert.Equal(before, after);
        Assert.Equal(1, await host.CountEntriesAsync("Project", "9201"));

        await host.WithStoreAsync(store =>
            store.ReplaceFullGenerationAsync(Array.Empty<SearchProjection>(), host.ProjectionVersion - 1, CancellationToken.None, allowDowngrade: true));
        Assert.Equal(host.ProjectionVersion - 1, (await host.ReadStateAsync()).IndexVersion);
    }

    [SearchV2PostgresFact]
    public async Task StaleLeaseRecovery_LeavesARunningFullRebuildRequestAlone()
    {
        await using var host = _database.CreateHost();
        await host.ExecuteAsync("""DELETE FROM "SearchIndexWorkItems";""");
        await host.WithStoreAsync(store => store.RequestFullRebuildAsync("tester", CancellationToken.None));
        await host.WithStoreAsync(store => store.EnqueueAsync("Project", "777", CancellationToken.None));
        await host.ExecuteAsync("""UPDATE "SearchIndexWorkItems" SET "Status" = 1, "StartedAtUtc" = NOW() - INTERVAL '2 hours';""");

        var recovered = 0;
        await host.WithStoreAsync(async store => recovered = await store.RecoverStaleWorkItemsAsync(TimeSpan.FromMinutes(10), CancellationToken.None));
        Assert.Equal(1, recovered);
        Assert.Equal(1, await host.ScalarAsync<long>("""SELECT COUNT(*) FROM "SearchIndexWorkItems" WHERE "Status" = 1 AND "EntityType" = '__FullRebuild__';"""));

        await host.WithStoreAsync(async store => recovered = await store.RecoverStaleWorkItemsAsync(TimeSpan.FromMinutes(10), CancellationToken.None, includeFullRebuildRequests: true));
        Assert.Equal(1, recovered);
        Assert.Equal(0, await host.ScalarAsync<long>("""SELECT COUNT(*) FROM "SearchIndexWorkItems" WHERE "Status" = 1;"""));
    }

    [SearchV2PostgresFact]
    public async Task RebuildLock_IsExclusiveAndBlocksIncrementalPasses()
    {
        await using var host = _database.CreateHost();
        using var firstScope = host.Services.CreateScope();
        using var secondScope = host.Services.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<ISearchIndexCoordinator>();
        var second = secondScope.ServiceProvider.GetRequiredService<ISearchIndexCoordinator>();

        await using (var rebuild = await first.TryAcquireFullRebuildAsync(CancellationToken.None))
        {
            Assert.NotNull(rebuild);
            Assert.Null(await second.TryAcquireFullRebuildAsync(CancellationToken.None));
            Assert.Null(await second.TryAcquireIncrementalAsync(CancellationToken.None));
        }

        await using (var incrementalA = await first.TryAcquireIncrementalAsync(CancellationToken.None))
        await using (var incrementalB = await second.TryAcquireIncrementalAsync(CancellationToken.None))
        {
            Assert.NotNull(incrementalA);
            Assert.NotNull(incrementalB);
            Assert.Null(await second.TryAcquireFullRebuildAsync(CancellationToken.None));
        }

        await using var afterRelease = await second.TryAcquireFullRebuildAsync(CancellationToken.None);
        Assert.NotNull(afterRelease);
    }

    // Two processes rewriting the same record take turns; other records do not wait.
    [SearchV2PostgresFact]
    public async Task RecordLock_MakesASecondProcessWaitForTheSameRecordOnly()
    {
        await using var host = _database.CreateHost();
        using var firstScope = host.Services.CreateScope();
        using var secondScope = host.Services.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<ISearchIndexCoordinator>();
        var second = secondScope.ServiceProvider.GetRequiredService<ISearchIndexCoordinator>();

        var held = await first.LockRecordAsync("ProliferationGranular", "p-1", CancellationToken.None);

        await using (await second.LockRecordAsync("ProliferationGranular", "p-2", CancellationToken.None))
        {
        }

        var waiting = second.LockRecordAsync("ProliferationGranular", "p-1", CancellationToken.None);
        await Task.Delay(500);
        Assert.False(waiting.IsCompleted);

        await held.DisposeAsync();
        await using (await waiting.WaitAsync(TimeSpan.FromSeconds(10)))
        {
        }
    }

    // A lock taken while the pass holds one goes on the same session: the same record (the
    // extreme of a hash collision) does not wait on itself, and other processes still wait
    // for the nested record until the outer lock ends.
    [SearchV2PostgresFact]
    public async Task NestedRecordLock_SharesTheHeldSession()
    {
        await using var host = _database.CreateHost();
        using var firstScope = host.Services.CreateScope();
        using var secondScope = host.Services.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<ISearchIndexCoordinator>();
        var second = secondScope.ServiceProvider.GetRequiredService<ISearchIndexCoordinator>();

        var outer = await first.LockRecordAsync("IprRecord", "n-1", CancellationToken.None);
        var same = first.LockRecordAsync("IprRecord", "n-1", CancellationToken.None);
        await using (await same.WaitAsync(TimeSpan.FromSeconds(5)))
        {
        }
        await using (await first.LockRecordAsync("Project", "n-2", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)))
        {
        }

        var waiting = second.LockRecordAsync("Project", "n-2", CancellationToken.None);
        await Task.Delay(500);
        Assert.False(waiting.IsCompleted);

        await outer.DisposeAsync();
        await using (await waiting.WaitAsync(TimeSpan.FromSeconds(10)))
        {
        }

        // After the outer lock ends, the next lock is a fresh one of its own again.
        Task<IAsyncDisposable> later;
        await using (await first.LockRecordAsync("Project", "n-3", CancellationToken.None))
        {
            later = second.LockRecordAsync("Project", "n-3", CancellationToken.None);
            await Task.Delay(300);
            Assert.False(later.IsCompleted);
        }
        await using (await later.WaitAsync(TimeSpan.FromSeconds(10)))
        {
        }
    }

    // A Project Officer's new name reaches their IT, MOLTI and SRE projects through the
    // AspNetUsers trigger, not only at the nightly rebuild.
    [SearchV2PostgresFact]
    public async Task OfficerRename_ReindexesTheirItProjects()
    {
        await using var host = _database.CreateHost();
        var id = await host.SeedItProjectAsync(ItProjectModules.Sre, "Harrowgate test bench", "SRE/77/2026");
        await host.ExecuteAsync($"""UPDATE "ItProjects" SET "ProjectOfficerUserId" = 'search-v2-test-user' WHERE "Id" = {id};""");
        await host.ResetIndexStateAsync();
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        try
        {
            await host.ExecuteAsync("""UPDATE "AspNetUsers" SET "FullName" = 'Quillbrook Officer' WHERE "Id" = 'search-v2-test-user';""");
            Assert.Equal(1, await host.ScalarAsync<long>($"""SELECT COUNT(*) FROM "SearchIndexWorkItems" WHERE "EntityType" = 'ItProject' AND "EntityKey" = '{id}';"""));
            Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

            Assert.Contains((await host.SearchAsync("quillbrook")).Results, result => result.EntityType == "ItProject" && result.EntityKey == id.ToString());

            // Other changes to the user do not queue anything.
            await host.ExecuteAsync("""UPDATE "AspNetUsers" SET "AccessFailedCount" = "AccessFailedCount" WHERE "Id" = 'search-v2-test-user';""");
            Assert.Equal(0, await host.ScalarAsync<long>($"""SELECT COUNT(*) FROM "SearchIndexWorkItems" WHERE "EntityType" = 'ItProject' AND "EntityKey" = '{id}';"""));
        }
        finally
        {
            await host.ExecuteAsync("""UPDATE "AspNetUsers" SET "FullName" = 'Search V2 Tester' WHERE "Id" = 'search-v2-test-user';""");
            await host.ExecuteAsync($"""UPDATE "ItProjects" SET "IsDeleted" = TRUE WHERE "Id" = {id};""");
        }
    }

    // A project is found by its Project Officer, HoD, key points and remarks, and a change to
    // any of them reaches the index through its own trigger.
    [SearchV2PostgresFact]
    public async Task ProjectDetails_AreFoundAndKeptCurrent()
    {
        await using var host = _database.CreateHost();
        var id = await host.SeedProjectAsync("Wexcombe range trainer");
        var key = id.ToString();
        await host.ResetIndexStateAsync();
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        async Task<SearchResult?> FindAsync(string query) =>
            (await host.SearchAsync(query)).Results.SingleOrDefault(result => result.Url.EndsWith("/" + key, StringComparison.Ordinal));

        try
        {
            // Assigning an officer and a HoD, and adding a key point, re-index the project.
            await host.ExecuteAsync($"""UPDATE "Projects" SET "LeadPoUserId" = 'search-v2-test-user' WHERE "Id" = {id};""");
            await host.ExecuteAsync($"""INSERT INTO "ProjectKeyPoints" ("ProjectId", "Kind", "Text") VALUES ({id}, 1, 'Closes the zephyrine gunnery gap');""");
            Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
            await host.ExecuteAsync("""UPDATE "AspNetUsers" SET "FullName" = 'Thistledown Officer' WHERE "Id" = 'search-v2-test-user';""");
            Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

            var byOfficer = await FindAsync("thistledown");
            Assert.Equal("Project", byOfficer?.EntityType);
            Assert.Equal("Project Officer", byOfficer?.MatchedField);
            Assert.Equal("Key Points", (await FindAsync("zephyrine"))?.MatchedField);

            await host.ExecuteAsync($"""UPDATE "Projects" SET "LeadPoUserId" = NULL, "HodUserId" = 'search-v2-test-user' WHERE "Id" = {id};""");
            Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
            Assert.Equal("HoD", (await FindAsync("thistledown"))?.MatchedField);

            // A remark of any type, without its markup, on the project's own remarks row.
            foreach (var (type, word) in new[] { ("Internal", "quarrington"), ("External", "bellweather"), ("Conference", "sandlewick") })
            {
                await host.ExecuteAsync($"""
                    INSERT INTO "Remarks" ("ProjectId", "AuthorUserId", "AuthorRole", "Type", "Scope", "Body", "EventDate", "CreatedAtUtc", "IsDeleted", "RowVersion")
                    VALUES ({id}, 'search-v2-test-user', 'HeadOfDepartment', '{type}', 'General', '<p>Await the {word} trial report</p>', DATE '2026-12-01', NOW(), FALSE, decode('01', 'hex'));
                    """);
            }

            Assert.Equal(0, await host.ScalarAsync<long>($"""SELECT COUNT(*) FROM "SearchIndexWorkItems" WHERE "EntityType" = 'Project' AND "EntityKey" = '{id}';"""));
            Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
            foreach (var word in new[] { "quarrington", "bellweather", "sandlewick" })
            {
                var byRemark = await FindAsync(word);
                Assert.Equal("ProjectRemarks", byRemark?.EntityType);
                Assert.Equal("Remarks", byRemark?.MatchedField);
                Assert.Equal($"/Projects/Remarks/{id}", byRemark?.Url);
            }

            Assert.Null(await FindAsync("<p>"));
            // The project's own name still opens the project, once.
            Assert.Equal($"/Projects/Overview/{id}", (await FindAsync("Wexcombe range trainer"))?.Url);

            // A deleted remark, and the remarks of a trashed project, are no longer found.
            await host.ExecuteAsync($"""UPDATE "Remarks" SET "IsDeleted" = TRUE WHERE "ProjectId" = {id} AND "Type" = 'Internal';""");
            Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
            Assert.Null(await FindAsync("quarrington"));
            Assert.NotNull(await FindAsync("bellweather"));
            await host.ExecuteAsync($"""UPDATE "Projects" SET "IsDeleted" = TRUE WHERE "Id" = {id};""");
            Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
            Assert.Null(await FindAsync("bellweather"));
            Assert.Null(await FindAsync("thistledown"));
        }
        finally
        {
            await host.ExecuteAsync("""UPDATE "AspNetUsers" SET "FullName" = 'Search V2 Tester' WHERE "Id" = 'search-v2-test-user';""");
            await host.ExecuteAsync($"""UPDATE "Projects" SET "IsDeleted" = TRUE WHERE "Id" = {id};""");
        }
    }

    // A project idea is found by its title, description, officer, remarks, notes and file names,
    // and changes reach the index through the idea triggers.
    [SearchV2PostgresFact]
    public async Task ProjectIdeas_AreFoundAndKeptCurrent()
    {
        await using var host = _database.CreateHost();
        await host.SeedProjectAsync("Idea author seed");
        await host.ResetIndexStateAsync();
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        const string user = "search-v2-test-user";
        int id;
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var idea = new ProjectIdea
            {
                Title = "Marlingford bridge trainer",
                Description = "A pontoon crossing drill for sappers",
                Status = ProjectIdeaStatuses.OnHold,
                AssignedProjectOfficerUserId = user,
                CreatedByUserId = user,
                RowVersion = new byte[] { 1 }
            };
            idea.Comments.Add(new ProjectIdeaComment { CommentText = "Discuss in the corvelline meeting", CreatedByUserId = user, RowVersion = new byte[] { 1 } });
            idea.Notes.Add(new ProjectIdeaNote { Title = "Vendor call", Body = "Needs a hydrofoil estimate", CreatedByUserId = user });
            idea.Documents.Add(new ProjectIdeaDocument { OriginalFileName = "ospringe-layout.pdf", StoredFileName = "a.pdf", FilePath = "ideas/a.pdf", UploadedByUserId = user });
            db.ProjectIdeas.Add(idea);
            await db.SaveChangesAsync();
            id = idea.Id;
        }

        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        async Task<SearchResult?> FindAsync(string query) =>
            (await host.SearchAsync(query)).Results.SingleOrDefault(result => result.EntityType == "ProjectIdea" && result.EntityKey == id.ToString());

        try
        {
            var byTitle = await FindAsync("marlingford");
            Assert.Equal($"/ProjectIdeas/Details/{id}", byTitle?.Url);
            Assert.Equal("Project idea · On Hold", byTitle?.Subtitle);
            Assert.Equal("Description", (await FindAsync("pontoon"))?.MatchedField);
            Assert.Equal("Remarks", (await FindAsync("corvelline"))?.MatchedField);
            Assert.Equal("Notes", (await FindAsync("hydrofoils"))?.MatchedField);
            Assert.Equal("File Names", (await FindAsync("ospringe"))?.MatchedField);

            await host.ExecuteAsync($"""UPDATE "AspNetUsers" SET "FullName" = 'Farnhollow Officer' WHERE "Id" = '{user}';""");
            await host.ExecuteAsync($"""UPDATE "ProjectIdeaComments" SET "IsDeleted" = TRUE WHERE "ProjectIdeaId" = {id};""");
            await host.ExecuteAsync($"""UPDATE "ProjectIdeaDocuments" SET "IsDeleted" = TRUE WHERE "ProjectIdeaId" = {id};""");
            Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
            Assert.Equal("Project Officer", (await FindAsync("farnhollow"))?.MatchedField);
            Assert.Null(await FindAsync("corvelline"));
            Assert.Null(await FindAsync("ospringe"));

            await host.ExecuteAsync($"""UPDATE "ProjectIdeas" SET "IsDeleted" = TRUE WHERE "Id" = {id};""");
            Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
            Assert.Null(await FindAsync("marlingford"));
        }
        finally
        {
            await host.ExecuteAsync($"""UPDATE "AspNetUsers" SET "FullName" = 'Search V2 Tester' WHERE "Id" = '{user}';""");
            await host.ExecuteAsync($"""UPDATE "ProjectIdeas" SET "IsDeleted" = TRUE WHERE "Id" = {id};""");
        }
    }

    // An organisation is found by its name, address, contacts, linked projects, notes and file
    // names, needs the module's own policy, and is kept current by its triggers.
    [SearchV2PostgresFact]
    public async Task IndustryPartners_AreFoundAndKeptCurrent()
    {
        await using var host = _database.CreateHost();
        var projectId = await host.SeedProjectAsync("Osterwick turret trainer");
        await host.ResetIndexStateAsync();
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));

        const string user = "search-v2-test-user";
        int id;
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var partner = new IndustryPartner
            {
                Name = "Tessamere Dynamics",
                NormalizedName = "TESSAMERE DYNAMICS",
                Location = "Plot 4, Calverhay Estate",
                Remarks = "Strong in haptic gloves",
                CreatedByUserId = user,
                RowVersion = new byte[] { 1 }
            };
            partner.Contacts.Add(new IndustryPartnerContact { Name = "Iolanthe Quarmby", Phone = "9000011122", Email = "iq@example.test", RowVersion = new byte[] { 1 } });
            partner.PartnerProjects.Add(new IndustryPartnerProject { ProjectId = projectId, LinkedByUserId = user, RowVersion = new byte[] { 1 } });
            partner.Attachments.Add(new IndustryPartnerAttachment { OriginalFileName = "velloway-brochure.pdf", StorageKey = "k", ContentType = "application/pdf", Sha256 = "0", UploadedByUserId = user, RowVersion = new byte[] { 1 } });
            db.IndustryPartners.Add(partner);
            await db.SaveChangesAsync();
            id = partner.Id;
        }

        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        async Task<SearchResult?> FindAsync(string query) =>
            (await host.SearchAsync(query)).Results.SingleOrDefault(result => result.EntityType == "IndustryPartner" && result.EntityKey == id.ToString());

        host.Access.Policies = Array.Empty<string>();
        Assert.Null(await FindAsync("tessamere"));
        host.Access.Policies = new[] { Policies.IndustryPartners.View };

        Assert.Equal($"/IndustryPartners/{id}", (await FindAsync("tessamere"))?.Url);
        Assert.Equal("Address", (await FindAsync("calverhay"))?.MatchedField);
        Assert.Equal("Contacts", (await FindAsync("quarmby"))?.MatchedField);
        Assert.Equal("Contacts", (await FindAsync("9000011122"))?.MatchedField);
        Assert.Equal("Linked Projects", (await FindAsync("osterwick"))?.MatchedField);
        Assert.Equal("Notes", (await FindAsync("haptic"))?.MatchedField);
        Assert.Equal("File Names", (await FindAsync("velloway"))?.MatchedField);

        // A renamed project, then a trashed one, reaches the organisations linked to it.
        await host.ExecuteAsync($"""UPDATE "Projects" SET "Name" = 'Brackenfell turret trainer' WHERE "Id" = {projectId};""");
        await host.ExecuteAsync($"""DELETE FROM "IndustryPartnerContacts" WHERE "IndustryPartnerId" = {id};""");
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        Assert.Null(await FindAsync("quarmby"));
        Assert.NotNull(await FindAsync("brackenfell"));
        await host.ExecuteAsync($"""UPDATE "Projects" SET "IsDeleted" = TRUE WHERE "Id" = {projectId};""");
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        Assert.Null(await FindAsync("brackenfell"));

        foreach (var table in new[] { "IndustryPartnerProjects", "IndustryPartnerAttachments" })
        {
            await host.ExecuteAsync($"""DELETE FROM "{table}" WHERE "IndustryPartnerId" = {id};""");
        }

        await host.ExecuteAsync($"""DELETE FROM "IndustryPartners" WHERE "Id" = {id};""");
        Assert.True(await host.Worker.RunOnceAsync(CancellationToken.None));
        Assert.Null(await FindAsync("tessamere"));
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_SetLocalTrigramThresholdGovernsIndexedOperatorsForOneTransactionOnly()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();

        // similarity('hydrbd', 'hyderabad') is about 0.21: below pg_trgm's 0.3 default.
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await SearchEngine.SetTrigramThresholdsAsync(connection, transaction, 0.2, 0.2, CancellationToken.None);
            await using var inside = connection.CreateCommand();
            inside.Transaction = transaction;
            inside.CommandText = "SELECT 'hydrbd' % 'hyderabad', 'hydrbd' <% 'iit hyderabad campus';";
            await using (var reader = await inside.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.True(reader.GetBoolean(0));
                Assert.True(reader.GetBoolean(1));
            }

            await transaction.CommitAsync();
        }

        await using var after = connection.CreateCommand();
        after.CommandText = "SELECT 'hydrbd' % 'hyderabad';";
        Assert.False((bool)(await after.ExecuteScalarAsync())!);
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_WordSimilarityReachesLongRecordsWhereWholeTextSimilarityCannot()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            WITH record(text) AS (
                VALUES ('small arms range trainer simulator drona firing sml 30102 sdd other r&d projects driving smls inf tot completed')
            )
            SELECT similarity('simulatr', text) < 0.28, word_similarity('simulatr', text) >= 0.5
            FROM record;
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
    }

    [SearchV2PostgresFact]
    public async Task PostgreSql_QuotedTsQueryOperandsMatchTheIndexedParserTokens()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                to_tsvector('simple', '0.22 Rif Firing Sml') @@ to_tsquery('simple', @decimal),
                to_tsvector('simple', 'Ref 30102/VRMDFS/SDD/24 allotment') @@ to_tsquery('simple', @path),
                to_tsvector('simple', 'रक्षा मंत्रालय की बैठक') @@ to_tsquery('simple', @devanagari),
                to_tsvector('simple', 'O''Neil report') @@ to_tsquery('simple', @apostrophe);
            """;
        command.Parameters.AddWithValue("decimal", SearchQueryNormalizer.BuildPrefixTsQuery("0.22 rif fir"));
        command.Parameters.AddWithValue("path", SearchQueryNormalizer.BuildTokenTsQuery("30102/vrmdfs/sdd/24"));
        command.Parameters.AddWithValue("devanagari", SearchQueryNormalizer.BuildTokenTsQuery(new SearchQueryNormalizer().NormalizeExact("रक्षा मंत्रालय")));
        command.Parameters.AddWithValue("apostrophe", SearchQueryNormalizer.BuildTokenTsQuery("o'neil"));

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        for (var ordinal = 0; ordinal < 4; ordinal++) Assert.True(reader.GetBoolean(ordinal), $"column {ordinal}");
    }

    [SearchV2PostgresFact]
    public async Task SearchV2_VocabularyTriggersFollowTitlesAndAuthoritativeTerms()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH entry AS (
                INSERT INTO "SearchEntries" (
                    "Generation", "EntityType", "EntityKey", "CanonicalEntityType", "CanonicalEntityKey",
                    "SourceModule", "ResultCategory", "Title", "NormalizedTitle", "CanonicalUrl", "FuzzyText",
                    "UpdatedAtUtc", "IndexVersion")
                VALUES (-1, 'TestOnly', 'vocabulary', 'TestOnly', 'vocabulary',
                        'Test', 'Test', 'Tunguska Driving Sml 2024', 'tunguska driving sml 2024', '/', 'x',
                        NOW(), 0)
                RETURNING "Id"
            )
            INSERT INTO "SearchEntryTerms" ("SearchEntryId", "Term", "NormalizedTerm", "TermType")
            SELECT "Id", 'Hyderabad', 'hyderabad', 'Location' FROM entry
            UNION ALL SELECT "Id", 'Person Name', 'person name', 'Person' FROM entry;

            UPDATE "SearchEntries" SET "NormalizedTitle" = 'strela driving sml'
            WHERE "Generation" = -1 AND "EntityKey" = 'vocabulary';

            SELECT string_agg(v."Token" || ':' || v."Authority", ',' ORDER BY v."Token")
            FROM "SearchVocabularyTerms" v
            JOIN "SearchEntries" e ON e."Id" = v."SearchEntryId"
            WHERE e."Generation" = -1 AND e."EntityKey" = 'vocabulary';
            """;
        var tokens = (string?)await command.ExecuteScalarAsync();
        await transaction.RollbackAsync();

        // Title tokens follow the latest title; Location terms are authoritative (5);
        // Person terms and numbers never enter the correction vocabulary.
        Assert.Equal("driving:2,hyderabad:5,sml:2,strela:2", tokens);
    }

    private sealed class ThrowingCorrectionService : ISearchCorrectionService
    {
        public Task<string?> TryCorrectAsync(DbConnection connection, NormalizedSearchQuery query, SearchAccessContext access, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("correction vocabulary unavailable");
    }
}

/// <summary>Skips unless PRISM_SEARCHV2_TEST_CONNECTION names a PostgreSQL server.</summary>
internal sealed class SearchV2PostgresTheoryAttribute : TheoryAttribute
{
    public SearchV2PostgresTheoryAttribute() => Skip = new SearchV2PostgresFactAttribute().Skip;
}

internal sealed class SearchV2PostgresFactAttribute : FactAttribute
{
    public SearchV2PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(SearchV2PostgresDatabase.ServerConnectionString))
        {
            Skip = "Set PRISM_SEARCHV2_TEST_CONNECTION to a PostgreSQL server to run the Search V2 integration tests.";
        }
    }
}

/// <summary>
/// One disposable, fully migrated database per test-class run.
/// </summary>
public sealed class SearchV2PostgresDatabase : IAsyncLifetime
{
    public static string? ServerConnectionString => Environment.GetEnvironmentVariable("PRISM_SEARCHV2_TEST_CONNECTION");

    private string? _databaseName;

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(ServerConnectionString)) return;

        _databaseName = $"prism_test_searchv2_{Guid.NewGuid():N}"[..40];
        await ExecuteOnServerAsync($"CREATE DATABASE \"{_databaseName}\";");
        ConnectionString = new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = _databaseName }.ConnectionString;

        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(ConnectionString).Options);
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_databaseName is null) return;
        NpgsqlConnection.ClearAllPools();
        await ExecuteOnServerAsync($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE);");
    }

    internal SearchV2TestHost CreateHost(Action<IServiceCollection>? configure = null) => new(ConnectionString, configure);

    private static async Task ExecuteOnServerAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ServerConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}

internal sealed class SearchV2TestHost : IAsyncDisposable
{
    private readonly ServiceProvider _services;

    public SearchV2TestHost(string connectionString, Action<IServiceCollection>? configure)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(connectionString));
        services.AddSingleton<IUrlBuilder, UrlBuilder>();
        services.AddSearchV2(configuration);
        services.AddSingleton<ISearchAccessContextFactory>(Access);
        configure?.Invoke(services);
        _services = services.BuildServiceProvider();
        Options = _services.GetRequiredService<IOptions<SearchV2Options>>().Value;
        Worker = new SearchIndexWorker(
            _services.GetRequiredService<IServiceScopeFactory>(),
            _services.GetRequiredService<IOptions<SearchV2Options>>(),
            NullLogger<SearchIndexWorker>.Instance);
    }

    public IServiceProvider Services => _services;
    public SearchV2Options Options { get; }
    public int ProjectionVersion => Options.ProjectionVersion;
    public SearchIndexWorker Worker { get; }
    public TestAccess Access { get; } = new();

    private static ClaimsPrincipal User { get; } =
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "search-tester") }, "Test"));

    public SearchProjection Entry(string entityType, string key, string sourceModule, string category, string title, string? policy) =>
        new(
            entityType,
            key,
            entityType,
            key,
            null,
            sourceModule,
            category,
            title,
            title.ToLowerInvariant(),
            null,
            $"/{entityType}/{key}",
            null,
            null,
            title,
            null,
            title.ToLowerInvariant(),
            null,
            null,
            null,
            DateTimeOffset.UtcNow,
            SearchVisibilityMode.Authenticated,
            policy,
            null,
            ProjectionVersion,
            new[] { new SearchProjectionTerm(title, title.ToLowerInvariant(), SearchTermKinds.Name) },
            Array.Empty<SearchProjectionPrincipal>(),
            "{}");

    public Task ActivateAsync(params SearchProjection[] entries) =>
        WithStoreAsync(store => store.ReplaceFullGenerationAsync(entries, ProjectionVersion, CancellationToken.None, allowDowngrade: true));

    public async Task WithStoreAsync(Func<ISearchIndexStore, Task> action)
    {
        using var scope = _services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<ISearchIndexStore>());
    }

    public async Task WithBuilderAsync(Func<ISearchProjectionBuilder, Task> action)
    {
        using var scope = _services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<ISearchProjectionBuilder>());
    }

    public async Task<SearchIndexActiveState> ReadStateAsync()
    {
        using var scope = _services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISearchIndexStore>().GetActiveStateAsync(CancellationToken.None);
    }

    public Task<SearchResponse> SearchAsync(string query) => SearchAsync(new SearchRequest(query));

    public async Task<SearchResponse> SearchAsync(SearchRequest request)
    {
        using var scope = _services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISearchV2Engine>()
            .SearchAsync(request, User, CancellationToken.None);
    }

    public async Task<IReadOnlyList<SearchSuggestion>> SuggestAsync(string query)
    {
        using var scope = _services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISearchV2Engine>()
            .SuggestAsync(query, User, 10, CancellationToken.None);
    }

    /// <summary>Empties the index so the next worker tick performs a full rebuild.</summary>
    public async Task ResetIndexStateAsync()
    {
        await ExecuteAsync("""
            DELETE FROM "SearchIndexWorkItems";
            DELETE FROM "SearchEntries";
            UPDATE "SearchIndexState" SET "ActiveGeneration" = 0, "IndexVersion" = 0, "LastFullRebuildUtc" = NULL WHERE "Id" = 1;
            """);
    }

    public async Task<int> SeedProjectAsync(string name)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var creatorId = await EnsureUserAsync(db);
        var project = new Project
        {
            Name = name,
            CreatedByUserId = creatorId,
            CaseFileNumber = $"SV2-{Guid.NewGuid():N}"[..20],
            LifecycleStatus = ProjectLifecycleStatus.Active,
            RowVersion = Guid.NewGuid().ToByteArray()
        };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project.Id;
    }

    public async Task<int> SeedItProjectAsync(string module, string title, string reference)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var creatorId = await EnsureUserAsync(db);
        var project = new ItProject
        {
            Module = module,
            Title = title,
            PppReferenceNumber = reference,
            FinancialYearStart = 2026,
            Description = "Structured cabling for the training wing",
            CreatedByUserId = creatorId,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
            RowVersion = Guid.NewGuid().ToByteArray(),
            Stages = ItProjectStages.NewStageRows()
        };
        db.ItProjects.Add(project);
        await db.SaveChangesAsync();
        return project.Id;
    }

    public async Task<int> SeedProjectDocumentAsync(int projectId, string title)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var uploaderId = await EnsureUserAsync(db);
        var document = new ProjectDocument
        {
            ProjectId = projectId,
            Title = title,
            StorageKey = $"search-v2-tests/{Guid.NewGuid():N}.pdf",
            OriginalFileName = "evidence.pdf",
            ContentType = "application/pdf",
            Status = ProjectDocumentStatus.Published,
            UploadedByUserId = uploaderId,
            FileStamp = 1
        };
        db.ProjectDocuments.Add(document);
        await db.SaveChangesAsync();
        return document.Id;
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();
        return connection;
    }

    public async Task<Guid> SeedApprovedProliferationAsync(int projectId)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var submitterId = await EnsureUserAsync(db);
        var now = DateTime.UtcNow;
        var entry = new ProliferationGranular
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            Source = ProliferationSource.Sdd,
            UnitName = "Field unit",
            ProliferationDate = new DateOnly(2026, 6, 1),
            Quantity = 2,
            ApprovalStatus = ApprovalStatus.Approved,
            SubmittedByUserId = submitterId,
            CreatedOnUtc = now,
            LastUpdatedOnUtc = now,
            RowVersion = Guid.NewGuid().ToByteArray()
        };
        db.ProliferationGranularEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry.Id;
    }

    public async Task<long> CountEntriesAsync(string entityType, string entityKey)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM "SearchEntries" e
            JOIN "SearchIndexState" s ON s."Id" = 1 AND s."ActiveGeneration" = e."Generation"
            WHERE e."EntityType" = @type AND e."EntityKey" = @key;
            """;
        command.Parameters.Add(new NpgsqlParameter("type", entityType));
        command.Parameters.Add(new NpgsqlParameter("key", entityKey));
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        return (T)Convert.ChangeType((await command.ExecuteScalarAsync())!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task ExecuteAsync(string sql)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private static async Task<string> EnsureUserAsync(ApplicationDbContext db)
    {
        const string id = "search-v2-test-user";
        if (!await db.Users.AnyAsync(user => user.Id == id))
        {
            db.Users.Add(new ApplicationUser
            {
                Id = id,
                UserName = "search.v2.tester",
                NormalizedUserName = "SEARCH.V2.TESTER",
                FullName = "Search V2 Tester",
                Rank = "Test"
            });
            await db.SaveChangesAsync();
        }

        return id;
    }

    internal sealed class TestAccess : ISearchAccessContextFactory
    {
        public IReadOnlyList<string> Policies { get; set; } = SearchSourcePolicies.AllPolicies;

        public Task<SearchAccessContext> CreateAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
            Task.FromResult(new SearchAccessContext("search-tester", Array.Empty<string>(), Policies));
    }
}

/// <summary>
/// A store that, once armed, swaps in a new generation right after the engine's readiness
/// probe has read the old one, as the indexing worker could between two reads.
/// </summary>
public class SwapAfterProbeStore : System.Reflection.DispatchProxy
{
    public static SearchProjection[]? NextGeneration;
    public static int NextVersion;

    private ISearchIndexStore _inner = null!;

    public static ISearchIndexStore Create(ISearchIndexStore inner)
    {
        var proxy = Create<ISearchIndexStore, SwapAfterProbeStore>();
        ((SwapAfterProbeStore)(object)proxy)._inner = inner;
        return proxy;
    }

    protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
    {
        var result = targetMethod!.Invoke(_inner, args);
        if (targetMethod.Name == nameof(ISearchIndexStore.GetActiveStateAsync) && NextGeneration is { } next)
        {
            NextGeneration = null;
            var probed = ((Task<SearchIndexActiveState>)result!).GetAwaiter().GetResult();
            _inner.ReplaceFullGenerationAsync(next, NextVersion, CancellationToken.None).GetAwaiter().GetResult();
            return Task.FromResult(probed);
        }

        return result;
    }
}
