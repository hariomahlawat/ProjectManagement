using System;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Areas.DocumentRepository.Pages.Documents;
using Npgsql;
using ProjectManagement.Data;
using ProjectManagement.Data.DocRepo;
using ProjectManagement.Services.Approvals;
using ProjectManagement.Services.DocRepo;
using ProjectManagement.Tests.Fakes;
using ProjectManagement.ViewModels;
using Xunit;
using static ProjectManagement.Tests.DocRepo.DocRepoTestSupport;

namespace ProjectManagement.Tests.DocRepo;

/// <summary>
/// Document Repository behaviour that depends on PostgreSQL itself: conditional updates that
/// claim OCR work and approval requests, and ts_headline search snippets. Each test creates,
/// migrates and drops its own prism_test_docrepo_* database on the PRISM_TEST_POSTGRES_CONNECTION
/// server.
/// </summary>
public sealed class DocRepoPostgresIntegrationTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 9, 30, 0, TimeSpan.Zero);

    [PostgresMigrationFact]
    public async Task OcrQueue_ClaimsEachDocumentOnce_AndDropsAResultWhoseClaimNoLongerHolds()
    {
        await WithDatabaseAsync(async (target, db) =>
        {
            var first = Seed(db, "First", createdDaysAgo: 3);
            var second = Seed(db, "Second", createdDaysAgo: 2);
            var abandoned = Seed(db, "Abandoned", createdDaysAgo: 1);
            abandoned.OcrLastTriedUtc = Now - DocRepoOcrQueue.ClaimLease - TimeSpan.FromMinutes(1);
            var running = Seed(db, "Running elsewhere", createdDaysAgo: 0);
            running.OcrLastTriedUtc = Now - TimeSpan.FromMinutes(10);
            await db.SaveChangesAsync();

            // Two workers (two app processes during a deploy) never claim the same document.
            await using var otherDb = Open(target);
            var workerA = new DocRepoOcrQueue(db, FakeClock.AtUtc(Now));
            var workerB = new DocRepoOcrQueue(otherDb, FakeClock.AtUtc(Now));
            var claimA = await workerA.ClaimNextAsync(CancellationToken.None);
            var claimB = await workerB.ClaimNextAsync(CancellationToken.None);
            var claimC = await workerA.ClaimNextAsync(CancellationToken.None);
            var none = await workerB.ClaimNextAsync(CancellationToken.None);

            Assert.Equal(first.Id, claimA!.Document.Id);
            Assert.Equal(second.Id, claimB!.Document.Id);
            // A claim older than the lease belongs to a stopped worker and is taken over.
            Assert.Equal(abandoned.Id, claimC!.Document.Id);
            // A claim inside the lease is left alone.
            Assert.Null(none);

            // A normal result is saved with its text.
            Assert.True(await workerA.CompleteAsync(claimA, OcrRunResult.Ok("radar trials completed"), CancellationToken.None));
            await using (var check = Open(target))
            {
                var saved = await check.Documents.Include(d => d.DocumentText).SingleAsync(d => d.Id == first.Id);
                Assert.Equal(DocOcrStatus.Succeeded, saved.OcrStatus);
                Assert.Equal("radar trials completed", saved.DocumentText!.OcrText);
                Assert.Equal(DocRepoOcrQueue.WorkerActor, saved.UpdatedByUserId);
            }

            // Someone re-queues the second document while OCR runs: the stale result is dropped.
            await ExecuteAsync(target, $"UPDATE \"Documents\" SET \"OcrLastTriedUtc\" = NULL WHERE \"Id\" = '{second.Id}'");
            Assert.False(await workerB.CompleteAsync(claimB, OcrRunResult.Fail("too slow"), CancellationToken.None));
            await using (var check = Open(target))
            {
                var stillQueued = await check.Documents.SingleAsync(d => d.Id == second.Id);
                Assert.Equal(DocOcrStatus.Pending, stillQueued.OcrStatus);
                Assert.Null(stillQueued.OcrFailureReason);
            }

            // A document deleted while OCR runs keeps no result either.
            await ExecuteAsync(target, $"UPDATE \"Documents\" SET \"IsDeleted\" = TRUE WHERE \"Id\" = '{abandoned.Id}'");
            Assert.False(await workerA.CompleteAsync(claimC, OcrRunResult.Ok("text"), CancellationToken.None));
        });
    }

    [PostgresMigrationFact]
    public async Task DeleteApproval_RefusesTheRequester_AndAppliesOnlyOneDecision()
    {
        await WithDatabaseAsync(async (target, db) =>
        {
            var document = Seed(db, "Wrongly filed letter", createdDaysAgo: 5);
            var request = new DocumentDeleteRequest
            {
                DocumentId = document.Id,
                RequestedByUserId = "requester",
                RequestedAtUtc = Now.AddHours(-1),
                Reason = "Filed under the wrong office"
            };
            db.DocumentDeleteRequests.Add(request);
            await db.SaveChangesAsync();

            ApprovalDecisionResult Decide(ApplicationDbContext context, string actor, ApprovalDecisionAction action)
                => new RepositoryDocumentDeleteApprovalService(context, new DocRepoAuditService(context), FakeClock.AtUtc(Now))
                    .DecideAsync(request.Id, action, actor, null, CancellationToken.None).GetAwaiter().GetResult();

            await using (var own = Open(target))
            {
                var self = Decide(own, "requester", ApprovalDecisionAction.Approve);
                Assert.Equal(ApprovalDecisionOutcome.Forbidden, self.Outcome);
            }

            // Two approvers open the same request; the second decision finds it already decided.
            await using var approverA = Open(target);
            await using var approverB = Open(target);
            var loadedByB = await approverB.DocumentDeleteRequests.Include(r => r.Document).SingleAsync(r => r.Id == request.Id);
            Assert.Null(loadedByB.ApprovedAtUtc);

            var approved = Decide(approverA, "hod", ApprovalDecisionAction.Approve);
            var rejected = Decide(approverB, "admin", ApprovalDecisionAction.Reject);

            Assert.Equal(ApprovalDecisionOutcome.Success, approved.Outcome);
            Assert.Equal(ApprovalDecisionOutcome.AlreadyDecided, rejected.Outcome);
            await using var check = Open(target);
            Assert.True((await check.Documents.SingleAsync(d => d.Id == document.Id)).IsDeleted);
            Assert.Equal("hod", (await check.DocumentDeleteRequests.SingleAsync()).ApprovedByUserId);
            var events = await check.DocRepoAudits.Select(a => a.EventType).ToListAsync();
            Assert.Equal(new[] { "SoftDeleted" }, events);
        });
    }

    [PostgresMigrationFact]
    public async Task SearchSnippet_FromRealTsHeadline_RendersNoMarkupFromThePdf()
    {
        await WithDatabaseAsync(async (_, db) =>
        {
            var document = Seed(db, "Minutes of radar trials", createdDaysAgo: 1);
            db.DocumentTexts.Add(new DocumentText
            {
                DocumentId = document.Id,
                OcrText = "Radar evaluation <img src=x onerror=alert(1)> <div style=position:fixed;inset:0> radar trials",
                UpdatedAtUtc = Now.UtcDateTime
            });
            document.OcrStatus = DocOcrStatus.Succeeded;
            await db.SaveChangesAsync();

            var hit = await new DocumentSearchService()
                .ApplySearchProjected(db.Documents.AsNoTracking(), "radar")
                .SingleAsync();

            // ts_headline really does pass this markup through...
            Assert.Contains("<img", hit.Snippet);
            // ...and the page renders it as text.
            using var writer = new StringWriter();
            DocRepoSnippetHtml.Render(hit.Snippet).WriteTo(writer, HtmlEncoder.Default);
            var html = writer.ToString();
            Assert.DoesNotContain("<img", html);
            Assert.DoesNotContain("<div", html);
            Assert.Contains("<mark>", html);
        });
    }

    [PostgresMigrationFact]
    public async Task Search_FindsThePageOfTheMatch_AndQuickSearchMatchesWhileTyping()
    {
        await WithDatabaseAsync(async (_, db) =>
        {
            var document = Seed(db, "Board proceedings", createdDaysAgo: 1);
            db.OfficeCategories.Local.Single().Name = "Test Range";
            // ocrmypdf separates pages with a form feed.
            db.DocumentTexts.Add(new DocumentText
            {
                DocumentId = document.Id,
                OcrText = "Cover page\fAgenda and attendance\fThe SONAR trial results were reviewed.",
                UpdatedAtUtc = Now.UtcDateTime
            });
            var otherOffice = new OfficeCategory { Name = "Head office", IsActive = true };
            db.OfficeCategories.Add(otherOffice);
            await db.SaveChangesAsync();
            var onePage = new Document
            {
                Id = Guid.NewGuid(), Subject = "Single sheet", OfficeCategoryId = otherOffice.Id, DocumentCategoryId = document.DocumentCategoryId,
                OriginalFileName = "sheet.pdf", FileSizeBytes = 10, Sha256 = Guid.NewGuid().ToString("N"), StoragePath = "2026/10/sheet.pdf",
                CreatedByUserId = "uploader", CreatedAtUtc = Now.UtcDateTime.AddDays(-2)
            };
            db.Documents.Add(onePage);
            db.DocumentTexts.Add(new DocumentText { DocumentId = onePage.Id, OcrText = "sonar note without page breaks", UpdatedAtUtc = Now.UtcDateTime });
            await db.SaveChangesAsync();

            var hits = await new DocumentSearchService()
                .ApplySearchProjected(db.Documents.AsNoTracking(), "sonar")
                .ToListAsync();

            Assert.Equal(3, hits.Single(hit => hit.Id == document.Id).MatchPage);
            // Without page breaks the page is unknown rather than a guessed "page 1".
            Assert.Null(hits.Single(hit => hit.Id == onePage.Id).MatchPage);

            var page = new IndexModel(db, new DocumentSearchService(), Access(), Authorization(), new AotsUnreadService(db), new RecordingDocStorage());
            ConfigurePage(page, Manager);
            var typed = System.Text.Json.JsonSerializer.Serialize(Assert.IsType<JsonResult>(await page.OnGetQuickAsync("son")).Value);
            Assert.Contains("Board proceedings", typed);
            Assert.Contains("Single sheet", typed);

            var narrowed = System.Text.Json.JsonSerializer.Serialize(Assert.IsType<JsonResult>(await page.OnGetQuickAsync("son office:test")).Value);
            Assert.Contains("Board proceedings", narrowed);
            Assert.DoesNotContain("Single sheet", narrowed);

            // Operators typed into the box never reach to_tsquery as syntax.
            Assert.IsType<JsonResult>(await page.OnGetQuickAsync("radar & | ! ( :*"));
        });
    }

    [PostgresMigrationFact]
    public async Task RenamingAnOfficeOrType_IsFoundAtOnce_AndQueuedForTheMainSearch()
    {
        await WithDatabaseAsync(async (target, db) =>
        {
            var document = Seed(db, "Board proceedings", createdDaysAgo: 1);
            var otherOffice = new OfficeCategory { Name = "Head office", IsActive = true };
            db.OfficeCategories.Add(otherOffice);
            await db.SaveChangesAsync();
            await ExecuteAsync(target, $"UPDATE \"Documents\" SET \"OfficeCategoryId\" = \"OfficeCategoryId\" WHERE \"Id\" = '{document.Id}'");
            await ExecuteAsync(target, "DELETE FROM \"SearchIndexWorkItems\"");

            await db.OfficeCategories.Where(o => o.Id == document.OfficeCategoryId)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Name, "Zephyr Wing"));
            await db.DocumentCategories.Where(c => c.Id == document.DocumentCategoryId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, "Memorandum"));

            var search = new DocumentSearchService();
            Task<int> Found(string words) => search.ApplyMatch(db.Documents.AsNoTracking(), words).CountAsync();
            Assert.Equal(1, await Found("zephyr"));
            Assert.Equal(1, await Found("memorandum"));
            Assert.Equal(0, await Found("CPDS"));
            Assert.True(await db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM \"SearchIndexWorkItems\"").SingleAsync() > 0);

            // Tags, title and text still reach the index through their own triggers.
            document.Subject = "Trials board";
            db.DocumentTexts.Add(new DocumentText { DocumentId = document.Id, OcrText = "sonar buoy", UpdatedAtUtc = Now.UtcDateTime });
            await db.SaveChangesAsync();
            Assert.Equal(1, await Found("trials sonar zephyr"));
        });
    }

    [PostgresMigrationFact]
    public async Task LongDocuments_AreFoundToTheEnd_AndOneTooLongToIndexIsStillSaved()
    {
        await WithDatabaseAsync(async (target, db) =>
        {
            var document = Seed(db, "Procurement manual", createdDaysAgo: 2);
            var strange = Seed(db, "Table of serial numbers", createdDaysAgo: 1);
            await db.SaveChangesAsync();
            var queue = new DocRepoOcrQueue(db, FakeClock.AtUtc(Now));

            var body = string.Concat(Enumerable.Repeat("the stores and services are bought by tender\n", 20_000)) + "\fthe quagmire clause applies";
            Assert.True(body.Length > 800_000);
            Assert.True(await queue.CompleteAsync((await queue.ClaimNextAsync(CancellationToken.None))!, OcrRunResult.Ok(body), CancellationToken.None));

            // Every word different: far over PostgreSQL's 1 MB limit for one search vector.
            var serials = string.Join(' ', Enumerable.Range(0, 120_000).Select(i => $"serial{i}number{i * 7919}"));
            Assert.True(await queue.CompleteAsync((await queue.ClaimNextAsync(CancellationToken.None))!, OcrRunResult.Ok(serials), CancellationToken.None));

            var search = new DocumentSearchService();
            var hit = await search.ApplySearchProjected(db.Documents.AsNoTracking(), "quagmire").SingleAsync();
            Assert.Equal(document.Id, hit.Id);
            Assert.True(hit.MatchedInBody);
            Assert.False(hit.MatchedInSubject);
            Assert.Equal(2, hit.MatchPage);
            Assert.Contains("<mark>quagmire</mark>", hit.Snippet);
            // "the" is ignored by search and "tend" is part of "tender": neither may fix the excerpt
            // to the start of the document.
            foreach (var words in new[] { "\"the quagmire\"", "the quagmire", "tend OR quagmire" })
            {
                var again = await search.ApplySearchProjected(db.Documents.AsNoTracking(), words).SingleAsync(d => d.Id == document.Id);
                Assert.Contains("<mark>quagmire</mark>", again.Snippet);
            }

            // Found by its title and by its opening words; not marked as a match inside the title.
            Assert.Equal(strange.Id, (await search.ApplySearchProjected(db.Documents.AsNoTracking(), "serial0number0").SingleAsync()).Id);
            var byTitle = await search.ApplySearchProjected(db.Documents.AsNoTracking(), "manual").SingleAsync();
            Assert.False(byTitle.MatchedInBody);

            // The main search takes the same body.
            await ExecuteAsync(target, $"SELECT search_body_tsvector('english', \"OcrText\") FROM \"DocRepoDocumentTexts\"");
        });
    }

    [PostgresMigrationFact]
    public async Task CatchUp_ReplacesACutTextOnlyWithALongerOne()
    {
        await WithDatabaseAsync(async (_, db) =>
        {
            var cut = new string('x', DocRepoFullTextCatchUp.OldTextLimit - 1) + " ";
            Document Add(string subject, string text)
            {
                var document = Seed(db, subject, createdDaysAgo: 1);
                document.OcrStatus = DocOcrStatus.Succeeded;
                db.DocumentTexts.Add(new DocumentText { DocumentId = document.Id, OcrText = text, UpdatedAtUtc = Now.UtcDateTime });
                return document;
            }

            var readable = Add("Readable", cut);
            // Cut at 200,000 as C# counts; PostgreSQL counts one character fewer.
            var emoji = Add("With an emoji", "\U0001F600" + cut[2..]);
            var missing = Add("File missing", cut);
            var replaced = Add("Replaced meanwhile", cut);
            var shortOne = Add("Short", "radar");
            var trashed = Add("In the trash", cut);
            trashed.IsDeleted = true;
            await db.SaveChangesAsync();

            var runner = new StubRunner(async document =>
            {
                if (document.Id == missing.Id) throw new FileNotFoundException();
                if (document.Id == replaced.Id)
                {
                    await db.Documents.Where(d => d.Id == replaced.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Sha256, "new-file"));
                }
                return OcrRunResult.Ok(cut + "quagmire");
            });
            var catchUp = new DocRepoFullTextCatchUp(db, runner, FakeClock.AtUtc(Now));

            var ids = await catchUp.FindCutShortAsync(CancellationToken.None);
            Assert.Equal(new[] { readable.Id, emoji.Id, missing.Id, replaced.Id }.Order(), ids.Order());

            Assert.True(await catchUp.ReadAgainAsync(readable.Id, CancellationToken.None));
            Assert.True(await catchUp.ReadAgainAsync(emoji.Id, CancellationToken.None));
            Assert.False(await catchUp.ReadAgainAsync(shortOne.Id, CancellationToken.None));
            // The runner throws when the file is gone.
            await Assert.ThrowsAsync<FileNotFoundException>(() => catchUp.ReadAgainAsync(missing.Id, CancellationToken.None));
            Assert.False(await catchUp.ReadAgainAsync(replaced.Id, CancellationToken.None));

            var found = await new DocumentSearchService().ApplyMatch(db.Documents.AsNoTracking(), "quagmire").Select(d => d.Id).ToListAsync();
            Assert.Equal(new[] { readable.Id, emoji.Id }.Order(), found.Order());
            var kept = await db.Documents.AsNoTracking().Include(d => d.DocumentText).SingleAsync(d => d.Id == missing.Id);
            Assert.Equal(DocOcrStatus.Succeeded, kept.OcrStatus);
            Assert.Equal(cut, kept.DocumentText!.OcrText);
            Assert.DoesNotContain(readable.Id, await catchUp.FindCutShortAsync(CancellationToken.None));
        });
    }

    private sealed class StubRunner(Func<Document, Task<OcrRunResult>> run) : IDocumentOcrRunner
    {
        public Task<OcrRunResult> RunAsync(Document document, CancellationToken ct = default) => run(document);
    }

    [PostgresMigrationFact]
    public async Task AotsReadMark_SetByTwoRequestsAtOnce_IsKeptOnce_AndTheNextSaveStillWorks()
    {
        await WithDatabaseAsync(async (target, db) =>
        {
            var document = Seed(db, "Circular", createdDaysAgo: 1);
            document.IsAots = true;
            db.Users.Add(new ProjectManagement.Models.ApplicationUser { Id = ReaderId, UserName = ReaderId });
            await db.SaveChangesAsync();

            // The other request's row lands after this one has looked for it.
            var raced = false;
            db.SavingChanges += (_, _) =>
            {
                if (raced) return;
                raced = true;
                using var other = Open(target);
                other.DocRepoAotsViews.Add(new DocRepoAotsView { DocumentId = document.Id, UserId = ReaderId, FirstViewedAtUtc = DateTime.UtcNow });
                other.SaveChanges();
            };

            Assert.True(await new AotsUnreadService(db).MarkAsReadAsync(document.Id, ReaderId));
            Assert.True(raced);
            document.Subject = "Circular, corrected";
            await db.SaveChangesAsync();
            Assert.Equal(1, await db.DocRepoAotsViews.CountAsync());
        });
    }

    private static async Task WithDatabaseAsync(Func<string, ApplicationDbContext, Task> test)
    {
        var server = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PRISM_TEST_POSTGRES_CONNECTION")!);
        var databaseName = $"prism_test_docrepo_{Guid.NewGuid():N}"[..40];
        var maintenance = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;
        var target = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = databaseName }.ConnectionString;

        await ExecuteAsync(maintenance, $"CREATE DATABASE \"{databaseName}\"");
        try
        {
            await using var db = Open(target);
            await db.Database.MigrateAsync();
            db.OfficeCategories.Add(new OfficeCategory { Name = "CPDS North" });
            db.DocumentCategories.Add(new DocumentCategory { Name = "Letter" });
            await db.SaveChangesAsync();
            await test(target, db);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(maintenance, $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)");
        }
    }

    private static ApplicationDbContext Open(string connectionString)
        => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connectionString).Options);

    private static Document Seed(ApplicationDbContext db, string subject, int createdDaysAgo)
    {
        var id = Guid.NewGuid();
        var document = new Document
        {
            Id = id,
            Subject = subject,
            OfficeCategoryId = db.OfficeCategories.Local.Single().Id,
            DocumentCategoryId = db.DocumentCategories.Local.Single().Id,
            OriginalFileName = $"{subject}.pdf",
            FileSizeBytes = 10,
            Sha256 = id.ToString("N"),
            StoragePath = $"2026/10/{id:N}.pdf",
            OcrStatus = DocOcrStatus.Pending,
            CreatedByUserId = "uploader",
            CreatedAtUtc = Now.UtcDateTime.AddDays(-createdDaysAgo)
        };
        db.Documents.Add(document);
        return document;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
