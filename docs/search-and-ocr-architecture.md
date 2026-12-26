# Search and OCR Architecture

## 1. Overview

This document explains how the application performs OCR and full-text search (FTS) for two distinct document types-Document Repository items and Project Documents-and how the global search layer fans out across modules, merges scores, and orders results. All behaviours, limits, and database objects are taken directly from the current codebase.

## 2. DocRepo OCR + FTS Pipeline

### 2.1 Data model
- **Entities**: `Document` stores metadata (including `OcrStatus`, `OcrFailureReason`, `OcrLastTriedUtc`, and optional `SearchVector`), while OCR text lives in `DocumentText` keyed by `DocumentId`.[F:Data/DocRepo/Document.csL9-L63][F:Data/DocRepo/DocumentText.csL6-L17]
- **Status enum**: `DocOcrStatus` values are `None`, `Pending`, `Succeeded`, and `Failed`.[F:Data/DocRepo/Document.csL9-L14]

### 2.2 OCR queueing
- **When set to Pending**: External ingestion seeds new `Document` rows with `OcrStatus = Pending` during save, so every upload is queued immediately.[F:Services/DocRepo/DocRepoIngestionService.csL150-L175]

### 2.2a Trash and retention
- **Lifecycle**: an approved delete request moves a document to the trash (`IsDeleted`, `DeletedAtUtc`); it leaves search and lists but its file stays. Admins restore or purge it from **Admin → Trash**; the page shows each document's automatic purge date. Restoring (`DocRepoTrashService`) makes the document active again, so it is back in lists and search.
- **Automatic purge**: `DocRepoTrashPurgeWorker` runs every 6 hours and purges documents trashed more than `DocRepo:TrashRetentionDays` (default 30) days ago, oldest first, in batches of 100, through the same `DocRepoTrashPurgeService` the Trash page uses. A purge first moves the file to `purge-quarantine` under the storage root, deletes the row only if it is still in the trash, and deletes the file after the commit; if the row stays (restored meanwhile, another run took it, or the save failed) the file is moved back. A file that cannot be moved leaves its row for the next run. Documents outside the trash, including IPR copies kept as an archive, are never touched.[F:Services/DocRepo/DocRepoTrashPurgeService.cs][F:Hosted/DocRepoTrashPurgeWorker.cs]

### 2.3 OCR worker
- **Queue**: The queue is the `Documents` table: a document waits while it is **not deleted** and `OcrStatus == Pending`. `DocRepoOcrQueue` hands the worker the **oldest** one (`CreatedAtUtc`) at a time.[F:Services/DocRepo/DocRepoOcrQueue.cs][F:Hosted/DocRepoOcrWorker.cs]
- **Claiming**: A document is claimed by a conditional update that stamps `OcrLastTriedUtc`, so overlapping app processes (for example during a rolling deploy) never OCR the same file at once. A claim older than `DocRepoOcrQueue.ClaimLease` (**2 hours**) is treated as abandoned by a stopped process and claimed again, so a PDF that crashes OCR is retried at that pace rather than in a loop.[F:Services/DocRepo/DocRepoOcrQueue.cs]
- **Saving**: Each result is saved on its own, in one transaction with its text, and only while the claim still holds. If the document was re-queued, re-uploaded or deleted while OCR ran, the stale result is dropped and logged.[F:Services/DocRepo/DocRepoOcrQueue.cs]
- **Polling**: Sleeps **2 minutes** when no work is found; on unexpected errors it waits **30 seconds** before retrying.[F:Hosted/DocRepoOcrWorker.cs]
- **Retry/failure handling**: Any runner failure or exception sets status to `Failed`, trims the reason to **1000 characters**, clears stored OCR text, and logs the error; success clears the failure reason and marks `Succeeded`.[F:Services/DocRepo/DocRepoOcrQueue.cs]
- **Re-queue**: The Unreadable PDFs page and the reader's Retry only set `Pending` (clearing `OcrLastTriedUtc`) and write an `OcrRequeued` audit row; the worker does the OCR. `IDocumentOcrService.ReprocessAsync`, which runs OCR inline, is kept for the OCR text backfill only.[F:Services/DocRepo/DocumentOcrService.cs][F:Areas/DocumentRepository/Pages/Admin/OCRFailures/OcrFailures.cshtml.cs]

### 2.4 OCR runner
- **Tool**: A shared runner extracts embedded text with PdfPig before invoking `ocrmypdf`; the first pass always uses `--skip-text`, then escalates to `--force-ocr` and `--redo-ocr` only when cleaned sidecar text remains empty.[F:Services/Ocr/PdfPigTextExtractor.csL10-L37][F:Services/Ocr/OcrmypdfSharedRunner.csL65-L145][F:Services/DocRepo/OcrmypdfDocumentOcrRunner.csL12-L85]
- **Logs**: Each run writes to a unique log file and mirrors to a stable `<docId>.log` for review.[F:Services/Ocr/OcrmypdfSharedRunner.csL100-L167]

### 2.5 Text persistence
- **Storage**: OCR text is saved to `DocumentText.OcrText`; the whole text is kept, up to **5,000,000 characters** (`OcrTextLimiter.MaxDocumentTextLength`, a stop for a runaway file).[F:Services/Ocr/OcrTextLimiter.cs][F:Services/DocRepo/DocRepoOcrQueue.cs]
- **Documents cut at the old limit**: text used to be cut at 200,000 characters. Once per start, when nothing is waiting, the worker reads those documents again (`DocRepoFullTextCatchUp`), one at a time. The status and the present text stay until a longer text has been read, so a missing file loses nothing; it is tried again at the next start and logged as a warning.[F:Services/DocRepo/DocRepoFullTextCatchUp.cs]
- **Failure reasons**: Truncated to **1000 characters** to keep errors bounded.[F:Services/Ocr/OcrTextLimiter.cs]

### 2.6 FTS wiring in DB
- **Search vector builder**: `docrepo_documents_build_search_vector(document_id, subject, received_from, office_category_id, document_category_id)` composes weighted fields-Subject (A), ReceivedFrom (A), Tag names (B), Office+Category names (C), and OCR text (D).[F:Migrations/20270109080027_RefreshDocRepoSearchText.cs]
- **Bodies too long to index**: PostgreSQL refuses a `tsvector` over 1 MB. `search_body_tsvector(config, text)` halves a body until it fits, so saving never fails; only a body with an extraordinary number of different words loses its end. The main search (`search_v2_refresh_vectors`) uses it too. PostgreSQL stops counting word positions at 16,383, so a phrase in quotes is matched only in about the first 16,000 words of a document; single words are matched to the end.[F:Migrations/20270109080027_RefreshDocRepoSearchText.cs]
- **Triggers**:
  - `docrepo_documents_search_vector_before` (BEFORE INSERT, or UPDATE of the subject, sender, office or type, on `Documents`) calls the builder. Status changes do not index the body again.[F:Migrations/20270109080027_RefreshDocRepoSearchText.cs]
  - `docrepo_office_rename_search_vector_after` and `docrepo_type_rename_search_vector_after` (AFTER UPDATE of `Name` on `OfficeCategories` and `DocumentCategories`) rebuild the vectors of the documents that carry the name; the change to `Documents` also queues them for the main search.[F:Migrations/20270109080027_RefreshDocRepoSearchText.cs]
  - `docrepo_document_tags_search_vector_after` (AFTER INSERT/UPDATE/DELETE on `DocumentTags`) rebuilds affected vectors.[F:Migrations/20260115000000_AddDocRepoFullTextSearch.csL129-L163]
  - `docrepo_document_texts_search_vector_after` (AFTER INSERT/UPDATE/DELETE on `DocRepoDocumentTexts`) refreshes vectors when OCR text changes.[F:Migrations/20260115000000_AddDocRepoFullTextSearch.csL165-L199]
- **Index**: `idx_docrepo_documents_search` is a **GIN** index on `Documents.SearchVector`.[F:Migrations/20260115000000_AddDocRepoFullTextSearch.csL212-L217]

### 2.7 Search and ranking
- **Query parser**: `websearch_to_tsquery('english', preparedQuery)` via `SearchVector.Matches` filters results.[F:Services/DocRepo/DocumentSearchService.csL37-L59]
- **Rank function**: `RankCoverDensity` orders results before dates; projected queries surface rank as a `double?`.[F:Services/DocRepo/DocumentSearchService.csL44-L49][F:Services/DocRepo/DocumentSearchService.csL75-L101]
- **Snippet generation**: `ts_headline` uses `<mark>`/`</mark>`, `MaxFragments=2`, `MaxWords=20` against OCR text when present. The snippet quotes text from inside the PDF and `ts_headline` passes through markup it cannot parse as a tag, so pages must render it with `DocRepoSnippetHtml.Render`, which encodes everything except the highlight markers; never `Html.Raw`.[F:Services/DocRepo/DocRepoSnippetHtml.cs][F:Services/DocRepo/DocumentSearchService.csL79-L88]
- **Ordering**: Primary sort by rank, then DocumentDate (when present) and CreatedAtUtc for ApplySearch; projected results sort by rank then DocumentDate.[F:Services/DocRepo/DocumentSearchService.csL44-L49][F:Services/DocRepo/DocumentSearchService.csL99-L101]

## 3. Project Documents OCR + FTS Pipeline

### 3.1 Data model
- **Entities**: `ProjectDocument` carries metadata plus OCR status fields and `SearchVector`; OCR text is stored in `ProjectDocumentText` by `ProjectDocumentId`.[F:Models/ProjectDocument.csL10-L77][F:Data/Projects/ProjectDocumentText.csL6-L17]
- **Enums**: `ProjectDocumentOcrStatus` has `None`, `Pending`, `Succeeded`, `Failed`. Published/SoftDeleted states are represented by `ProjectDocumentStatus`.[F:Models/ProjectDocument.csL10-L22]

### 3.2 OCR queueing
- **On publish**: New uploads set `OcrStatus = Pending`, clear failure metadata, and start at FileStamp 1 so every published document is enqueued.[F:Services/Documents/DocumentService.csL221-L266]
- **On replacement**: Overwrites reset OCR fields to `Pending` and purge prior OCR text before saving.[F:Services/Documents/DocumentService.csL333-L347]
- **Manual retry**: Admin-driven retries also set status to `Pending` and clear stored OCR text before requeueing.[F:Services/Documents/DocumentService.csL466-L489]

### 3.3 OCR worker
- **Eligibility**: Processes documents that are **Published**, **not archived**, and `OcrStatus == Pending`, loading OCR text if present.[F:Hosted/ProjectDocumentOcrWorker.csL35-L40]
- **Batching & ordering**: Fetches up to **5 documents** ordered by **UploadedAtUtc** (oldest first).[F:Hosted/ProjectDocumentOcrWorker.csL35-L41]
- **Polling**: Sleeps **2 minutes** when idle; unexpected errors pause the loop for **30 seconds**.[F:Hosted/ProjectDocumentOcrWorker.csL43-L46][F:Hosted/ProjectDocumentOcrWorker.csL158-L162]
- **Failure handling**: Any failure trims the reason to **1000 characters**, nulls OCR text if it existed, sets `Failed`, and logs the warning; success stores OCR text and marks `Succeeded`. Skip-text-only banners are treated as failure with a fixed reason and trigger search-vector refresh.[F:Hosted/ProjectDocumentOcrWorker.csL55-L142][F:Hosted/ProjectDocumentOcrWorker.csL166-L184]

### 3.4 OCR runner
- **Tool and passes**: Both project and DocRepo runners rely on the shared OCR pipeline that extracts embedded text first, runs `ocrmypdf` with `--skip-text` as the default pass, and only escalates to `--force-ocr` / `--redo-ocr` if banner-free text is still missing. Logs are mirrored per document id.[F:Services/Ocr/PdfPigTextExtractor.csL10-L37][F:Services/Ocr/OcrmypdfSharedRunner.csL65-L145][F:Services/Projects/OcrmypdfProjectOcrRunner.csL13-L92]
- **Text quality checks**: Banner text such as "OCR skipped" or "Prior OCR" is stripped before evaluating usefulness for storage.[F:Services/Ocr/OcrTextUtilities.csL10-L34]

### 3.5 Text persistence
- **Storage**: OCR text saved into `ProjectDocumentText.OcrText`; insert-or-update path ensures a row exists. Text is capped to **200,000 characters** on save.[F:Hosted/ProjectDocumentOcrWorker.csL86-L105][F:Hosted/ProjectDocumentOcrWorker.csL177-L185]
- **Failure reason limit**: Trimmed to **1000 characters** before storage.[F:Hosted/ProjectDocumentOcrWorker.csL108-L175]

### 3.6 FTS wiring in DB
- **Search vector builder**: `project_documents_build_search_vector(document_id, title, description, stage_id, original_file_name)` weights Title (A), Description (B), OriginalFileName (C), StageCode (C), OCR text (D).[F:Migrations/20260922120000_RestoreProjectDocumentFullTextSearch.csL28-L60]
- **Triggers**:
  - `project_documents_search_vector_trigger` (BEFORE INSERT/UPDATE on `ProjectDocuments`).[F:Migrations/20260922120000_RestoreProjectDocumentFullTextSearch.csL64-L88]
  - `project_document_texts_search_vector_after` (AFTER INSERT/UPDATE/DELETE on `ProjectDocumentTexts`).[F:Migrations/20260922120000_RestoreProjectDocumentFullTextSearch.csL90-L125]
- **Index**: `idx_project_documents_search` GIN index on `ProjectDocuments.SearchVector`.[F:Migrations/20260901093000_AddProjectDocumentOcrPipeline.csL195-L199]
- **Runtime refresh**: Worker refreshes vectors after OCR updates using the same weighted fields and stage/ocr subqueries.[F:Hosted/ProjectDocumentOcrWorker.csL187-L210]

### 3.7 Search and ranking
- **Query parser**: Uses `websearch_to_tsquery('english', query)` with `Matches` filter on `SearchVector`.[F:Services/Search/GlobalProjectDocumentSearchService.csL45-L55]
- **Rank function**: Orders by `ts_rank_cd` (mapped via `ApplicationDbContext.TsRankCd`) then by `UploadedAtUtc`.[F:Services/Search/GlobalProjectDocumentSearchService.csL52-L56][F:Data/ApplicationDbContext.csL136-L153]
- **Snippet generation**: `ts_headline` against OCR text with `<mark>` tags, `MaxWords=25`, `MinWords=10`, `ShortWord=3`, and `FragmentDelimiter=...`.[F:Services/Search/GlobalProjectDocumentSearchService.csL63-L69]
- **Ordering**: Global project document search sorts by rank then upload date before limiting results.[F:Services/Search/GlobalProjectDocumentSearchService.csL52-L75]

## 4. Global Search

### 4.1 Orchestration
- **Fan-out**: The global search service spawns parallel searches for Document Repository, FFC, IPR, Activities, Projects, Project Documents, and Project Reports using separate DI scopes (distinct DbContexts).[F:Services/Search/GlobalSearchService.csL33-L68]
- **Parallelism**: All module tasks run concurrently via `Task.WhenAll`, then results are concatenated.[F:Services/Search/GlobalSearchService.csL59-L77]

### 4.2 Result merging
- **Dedup key**: Results are grouped by **URL** (case-insensitive); within each group the entry with the **highest Score** then **latest Date** is kept.[F:Services/Search/GlobalSearchService.csL84-L93]
- **Score sources**:
  - Document Repository: Postgres FTS rank converted to decimal (`RankCoverDensity`).[F:Services/DocRepo/GlobalDocRepoSearchService.csL55-L99][F:Services/DocRepo/DocumentSearchService.csL75-L101]
  - Project Documents: Postgres `ts_rank_cd` converted to decimal.[F:Services/Search/GlobalProjectDocumentSearchService.csL52-L75]
  - Projects/FFC/IPR/Activities/Reports: fixed heuristic scores (e.g., Projects `0.6m`, FFC records `0.65m`, FFC attachments `0.55m`).[F:Services/Search/GlobalProjectSearchService.csL59-L76][F:Services/Search/GlobalFfcSearchService.csL29-L83][F:Services/Search/GlobalFfcSearchService.csL96-L130]

### 4.3 Final order and tie-breakers
- After deduplication, results are globally sorted by **Score descending** then **Date descending**, preserving module-neutral ranking.[F:Services/Search/GlobalSearchService.csL84-L93]

### 4.4 Search V2 gateway (`Services/SearchV2/Query/SearchGateway.cs`)
- **One engine on the request path.** When V2 serves the user (`ServeV2`, `ServeV2Users`, `ServeV2Roles`), only V2 runs; the Legacy fan-out above runs only as the fallback when V2 is not ready or fails (`Legacy-Fallback`). When Legacy serves, V2 is not awaited.
- **Shadow comparison is sampled and non-blocking.** With `ShadowMode=true`, a sample of first-page searches (no cursor, not facets-only) runs the *other* engine in the background through `SearchShadowDispatcher` and writes a `SearchShadowComparisons` row. The dispatcher uses its own DI scope, a 30 s timeout and at most two concurrent jobs; extra samples are dropped, never queued.
- **Query log.** One `SearchQueryLogs` row per committed search: `V2` (gateway latency), `Legacy` or `Legacy-Fallback`. Suggestions write no row (that would keep fragments of what people type and add a write per keystroke); their time, and engine-only V2 time, are kept in process by `SearchSuggestionLatencyRecorder` and `SearchEngineLatencyRecorder`. Rows logged as `V2-Suggest` or `V2-Engine` by earlier builds age out with retention. A row is one search: Show more pages are not logged, and the same query from the same user within ten minutes (another tab, other filters, a reload) is not logged again (`SearchQueryLogPolicy`, kept in the process memory cache).
- **Answering from the previous index.** While search answers from an index built by an earlier PRISM version (see Serving during an upgrade rebuild), Admin › Diagnostics › Search index says so at the top. If building this version's index keeps failing, the notice turns red and says changes since the last rebuild are not in search, because the previous index takes no updates.
- **Click logging.** Result clicks are logged at most 60 a minute per user in each process (`SearchClickThrottle`); more are dropped quietly.
- **Usage on the admin page.** Admin › Diagnostics › Search index shows the last 24 hours (`ISearchUsageReader`): searches with their typical answer time, how many were answered with basic results (`Legacy-Fallback`), the share that found nothing, and the typical suggestion time. The dashboard no longer computes these figures.
- **Basic engine as fallback.** When V2 fails and the Legacy fan-out answers instead, it gets the same time limit as a V2 statement (`QueryTimeoutSeconds`); past it the page says search is unavailable rather than waiting up to EF's 30 s. Legacy results are filed under the tabs the V2 index uses, by exact source label (Activities → Organisation), and Proliferation entries follow `ProliferationProjectEligibility.CountedProjects` as in the index.
- **Spelling assistance is optional.** A `TryCorrectAsync` failure is logged and the V2 results are served without a correction.

### 4.5 Search V2 indexing worker (`Services/SearchV2/Indexing/SearchIndexWorker.cs`)
- **Failure isolation.** Every tick step (read state, stale-lease recovery, incremental queue, reconciliation) has its own catch-all. A failed tick backs off exponentially from `WorkerIntervalSeconds` up to 5 minutes. The worker never stops the host, whatever the .NET `BackgroundServiceExceptionBehavior`.
- **Rebuild backoff.** A failed automatic full rebuild (missing/older index or scheduled reconciliation) is not retried for `FullRebuildRetryMinutes`, doubling per consecutive failure up to 4×. The previous active generation keeps serving. An administrator's rebuild request (Admin › Diagnostics › Search index) bypasses this backoff.
- **Serving during an upgrade rebuild.** After a deployment that bumps `ProjectionVersion`, the active index (built by the previous version) keeps answering searches, suggestions and did-you-mean until the new generation is built and swapped in, as long as its version is at least `MinimumServableProjectionVersion`. Before this, every search fell back to the basic engine for the length of the rebuild (8 s for 1,708 entries on the development data; not measured on production). The admin Search index page still says the index is not built for this version until the swap.
- **Full rebuild cost.** The rebuild reads one module at a time, and project and repository documents 100 at a time (`SearchProjectionBuilder.DocumentPageSize`; each project document carries up to 200,000 characters of OCR text, a repository document its whole text), writing each batch before reading the next. So memory no longer grows with the number of documents. Rows are written 200 per statement (`SearchIndexStore.WriteBatchSize`) instead of five or more round trips per entry. Everything is still one transaction: searches read the old generation until the commit, and a failure leaves nothing behind. On the development data (1,708 entries, 5 MB of document text) a rebuild went from 6.3 s to 3.1 s, producing an identical index. Not measured on the production server.
- **Rolling deployments.** A process rebuilds only when there is no active generation or the active `IndexVersion` is *older* than its own `ProjectionVersion`. When it is *newer*, the process goes passive: no rebuilds, no incremental work, and its own searches fall back to Legacy until it is replaced. `ReplaceFullGenerationAsync` also refuses, inside its transaction, to replace a newer generation.
- **Cross-process lock.** Full rebuilds hold a PostgreSQL session advisory lock exclusively and incremental passes hold it shared (`SearchIndexCoordinator`, key `PRISMSV2`, dedicated unpooled connection). Only one process rebuilds at a time, and no incremental item is processed while a rebuild is reading its snapshot.
- **No lost updates.** The dequeue returns the work-item row's `xmin` with the lease. Completing the item deletes it only if the row is unchanged since; any later write (a trigger re-queueing the record, a rebuild request, stale-lease recovery) returns it to Pending instead. Timestamps are not used for this, because the triggers stamp `NOW()`, the start of the user's transaction, which can precede the lease even when the change commits after the worker read the old data. Across processes (a rolling deployment) the trigger can put an item back to Pending while a worker elsewhere still holds it; such an item keeps its `StartedAtUtc`, and the dequeue skips Pending items stamped within the lease, so no other worker takes it until the holder completes (clearing the stamp and returning it to Pending) or the lease runs out. No migration: an older build simply ignores the rule. A failed attempt follows the same rule: if the row changed after the lease, the newer change is queued at once and no failure is counted; a released item always loses its start stamp.
- **Record locks.** The lease protects only the dequeued item, but a record is also rewritten as another record's dependent: a project's Training, FFC, ARPP, IPR, ToT and Proliferation rows, or a ToT's or IPR's projects. Incremental passes in different processes run side by side under the shared lock, so each record is read from its source tables and written while holding a PostgreSQL transaction advisory lock on its type and key (`SearchIndexCoordinator.LockRecordAsync`: two-key form, first key `SV2R`, own pooled connection, waits up to 60 s, then the item is retried). A process that reads after another's change also writes after it, so an older read is never written last (for example, a Proliferation entry rejected while its project was being re-indexed). A ToT or IPR holds its lock while its projects take theirs; a project never holds its lock while taking a dependent's, so locks are always taken in that one order. No migration. A lock taken while the pass already holds one goes on the same session (re-entrant), so a record whose hash collides with the held one cannot wait on itself, and PostgreSQL's deadlock detection sees both. The protection needs every process to run a build that takes the locks: during the first rolling deploy that introduced them, an older process could still write without them.
- **Rebuild requests.** `__FullRebuild__` work items are excluded from ordinary stale-lease recovery (a rebuild can legitimately exceed `WorkItemLeaseMinutes`); instead, once per lease timeout (in every mode, including passive), each worker briefly tries the exclusive lock and, if it gets it, recovers abandoned ones. A pending request is honoured even while the initial or upgrade rebuild is backing off. A request that meets a rebuild already running elsewhere is released back to the queue without counting a retry.
- **Rollback to an older build.** A passive process still honours an explicit administrator rebuild request and rebuilds at its own (older) version. After rolling back to a build older than the active index, request a rebuild once from Admin › Diagnostics › Search index. Rolling back to a build that predates this worker needs nothing: those builds rebuild on any version mismatch.
- **Retention.** `SearchTelemetryRetentionWorker` prunes query, click and shadow rows after `QueryLogRetentionDays` even when `Search:V2:Enabled=false`, because the gateway still logs Legacy queries. Shadow rows hold the basic engine's top titles and links for the searching user (already filtered to that user's access); no PRISM page shows them, so only someone with direct database access can read them (checked in the fifth review).

### 4.6 Search visibility rules
- **One source→policy map.** `Services/SearchV2/Security/SearchSourcePolicies.cs` maps each V2 `SourceModule` and each Legacy source label to the policy its pages require (`null` = any signed-in user). The projection builder stamps `RequiredPolicy` from it, the access context evaluates exactly its policies, and the Legacy fallback filters with it. It is deny-by-default: an unmapped Legacy source is hidden and an unmapped V2 source cannot be indexed.
- **Hidden with their parent.** Project documents and approved Proliferation entries of trashed (`IsDeleted`) or archived projects are not indexed; a ToT is indexed only while `ProjectTotApplicabilityPolicy` allows it; IPR, Training, FFC and ARPP rows do not name a trashed project. Legacy search hides project documents of such projects and FFC attachments of deleted FFC records.
- **Rows follow their project.** Database triggers queue only the changed record, so the worker re-indexes what copies it in the same pass: a `Project` work item also re-indexes the project's ToT, IPR, Proliferation, Training, FFC and ARPP rows (`ISearchProjectionBuilder.FindProjectDependentsAsync`), and a ToT or IPR work item re-indexes the Project rows it left and joined (their ToT/IPR summary). Nothing extra is queued, so a project and its dependents never queue each other. Renames of reference lists (categories, units, types) still wait for the scheduled rebuild.
- **Project edits and their documents.** Each project document row carries `projectContextStamp`, a fingerprint of the project facts it copies (name, case number, categories, lifecycle, stage). A `Project` work item rewrites the document rows only when the project's current stamp or its number of indexable documents differs from what the index holds; otherwise it replaces the project row alone. Rows written before the stamp existed have none, so the first edit refreshes them as before; no rebuild is needed. A brief edit on a project with 300 documents of 200,000 characters went from 8.7 s to about 0.1 s in the Postgres test database. A trashed or archived project still takes its documents out.
- **IT, MOLTI and SRE projects.** One table (`ItProjects`), three sources named after the modules ("IT projects", "MOLTI projects", "SRE projects"), each needing its own pages' policy (`ItProjects.View`, `MoltiProjects.View`, `SreProjects.View`) and opening that module's page. They are filed under the Projects tab and found by title, reference numbers (first year and later years), Project Officer and description. Status and stage come from `ItProjectStatus`, in the module's words. Trashed projects are left out; dropped ones stay, marked Dropped. Triggers on `ItProjects`, `ItProjectStages` and `ItProjectFinancialYears` queue an `ItProject` work item (migration `20270105080023_AddSearchV2ItProjectTriggers`). A change to a Project Officer's name or rank queues their projects (trigger on `AspNetUsers`, migration `20270106080024_AddSearchV2OfficerRenameTrigger`). A build older than version 11 that meets an `ItProject` work item builds nothing for it and completes it (it does not fail it); this is harmless, because the version-11 rebuild re-reads the tables. The trigger migration's own comment says otherwise and, being shipped, is not edited. The basic engine has the same source (`GlobalItProjectSearchService`). Never expand MOLTI or SRE (ProjectionVersion 11).
- **Project details and remarks.** A project's own row also carries its Project Officer's and HoD's rank and name and its slide key points ("Found in Project Officer", "HoD", "Key Points"). Its remarks (Internal, External and Conference, both scopes, not deleted, as plain text) are one `ProjectRemarks` row per project, source "Project remarks", which opens `/Projects/Remarks/{id}` and is grouped under the project like the ToT row, so a project never appears twice. Any signed-in user who can open a project can read all of these there, so the source needs no policy; if remark reading is ever restricted, `SearchSourcePolicies` must change with it. The newest 200,000 characters of remarks are indexed per project. Triggers on `ProjectKeyPoints`, `Remarks` and `AspNetUsers` (name or rank) keep them current (migration `20270110080028_AddSearchV2ProjectDetailTriggers`). The basic engine does not search them.
- **Facts from the shared rules.** The current stage indexed on a project and copied to its documents, ToT, IPR, Training, FFC, ARPP and Proliferation rows is the app's (`PresentStageHelper.ComputePresentStageAndAge`, lifecycle-aware): an active project's first in-progress stage, else its first stage not completed or skipped; a completed or cancelled project keeps its latest completed stage. ToT status uses `ProjectTotPresentation.StatusLabel` ("ToT not required"). Search keeps no rule of its own for either (ProjectionVersion 9).
- **Proliferation.** Only `Approved` granular entries are searchable, matching the `ViewProliferationTracker` read paths in `ProliferationController`; pending and rejected entries belong to the submit/approve workflow.

### 4.7 Search V2 configuration (`Search:V2`)

| Key | Default | Notes |
| --- | --- | --- |
| `Enabled` | `true` | `false` serves Legacy only and stops the indexing worker. Retention still runs. |
| `ServeV2`, `ServeV2Users`, `ServeV2Roles` | `false`, empty | Who V2 serves. Everyone else gets Legacy. |
| `ShadowMode` | `true` | Allows sampled background comparison. |
| `ShadowSampleRate` | unset | 0–1. Unset means `0` while V2 serves the user and `1` while Legacy serves. |
| `ProjectionVersion` | `12` | Bump when indexed fields, categories, metadata or visibility rules change; the index is rebuilt atomically. Version 5 removes trashed/archived project documents and unapproved proliferation entries. Version 6 titles Training rows by project, clusters single-project trainings under their Project, folds punctuation in normalised titles and adds identifier-key terms (see [Search V2 ranking](search-v2-ranking.md)). Version 7 labels FFC records "Friendly Foreign Countries" (was "Foreign Field Cooperation"). Version 8 removes Proliferation entries of trashed/archived projects and trashed project names from IPR and Training rows. Version 11 adds IT, MOLTI and SRE projects. Version 12 adds Project Officer, HoD and key points to projects, and project remarks. |
| `MinimumServableProjectionVersion` | `7` | The oldest projection version still served while a newer one is built (must not exceed `ProjectionVersion`). Raise it in the same change as a `ProjectionVersion` bump only when the engine can no longer read the older rows. |
| `WorkerIntervalSeconds` | `15` | Healthy tick interval. |
| `WorkItemLeaseMinutes` | `10` | Stale-lease timeout for entity work items. |
| `FullReconciliationMinutes` | `1440` | Scheduled full rebuild interval. |
| `FullRebuildRetryMinutes` | `15` | Wait after a failed automatic rebuild (doubles, capped at 4×). |
| `QueryLogRetentionDays` | `90` | Applies to query, click and shadow rows. |
| `QueryTimeoutSeconds` | `10` | PostgreSQL time limit for one search, suggestion or did-you-mean statement (`SET LOCAL statement_timeout`, or the command timeout for suggestions). A search that runs out of time fails like any failed query. |
| `FuzzyThreshold`, `FuzzyWordSimilarityThreshold` | `0.28`, `0.5` | pg_trgm `similarity` / per-token `word_similarity` floors for the trigram fallback, applied with `SET LOCAL` per search. |

- **Integration tests.** `ProjectManagement.Tests/Search/SearchV2PostgresIntegrationTests.cs` runs only when `PRISM_SEARCHV2_TEST_CONNECTION` names a PostgreSQL server; it then creates, migrates and drops a disposable `prism_test_searchv2_*` database. Without the variable the tests are reported as skipped. CI runs them in the `Production Database Migration Gate` workflow.

## 5. Operational Notes
- **Worker cadence**: Both OCR workers poll every **2 minutes** when idle and work through their queues (DocRepo: one claimed document at a time, Project Documents: batches of 5), so latency depends on queue depth and OCR runtime.[F:Hosted/DocRepoOcrWorker.cs][F:Hosted/ProjectDocumentOcrWorker.csL35-L46]
- **Admin visibility**: Failure reasons are capped at **1000 characters**; statuses transition Pending -> Succeeded/Failed with `OcrLastTriedUtc` updated per attempt (for DocRepo it is also the claim token).[F:Services/DocRepo/DocRepoOcrQueue.cs][F:Hosted/ProjectDocumentOcrWorker.csL49-L142]
- **Executable path**: Both OCR runners allow an explicit path to `ocrmypdf` via `ProjectDocuments:Ocr:OcrExecutablePath` and `DocRepo:OcrExecutablePath`; configured paths are validated and replace reliance on the worker process `PATH`. Missing executables throw startup errors with the provided path.[F:Configuration/ProjectDocumentOcrOptions.csL15-L21][F:Services/Projects/OcrmypdfProjectOcrRunner.csL22-L112][F:Services/DocRepo/LocalDocStorageService.csL9-L29][F:Services/DocRepo/OcrmypdfDocumentOcrRunner.csL13-L114]
- **Common failures**: Shared runner flags missing sidecar output or banner-only text and records precise messages pointing to the stored log path.[F:Services/Ocr/OcrmypdfSharedRunner.csL100-L145]

## 6. Limitations and Roadmap
- **PostgreSQL required**: Both OCR/FTS pipelines and global project document search short-circuit if the provider is not PostgreSQL.[F:Migrations/20260115000000_AddDocRepoFullTextSearch.csL13-L19][F:Services/Search/GlobalProjectDocumentSearchService.csL40-L55]
- **OCR text cap**: Project documents keep the first **200,000 characters** of their text, which may drop content from very large PDFs. Document Repository PDFs keep all of it (see 2.5 and 2.6).[F:Services/Ocr/OcrTextLimiter.cs][F:Hosted/ProjectDocumentOcrWorker.csL177-L185]
- **Heuristic scores across modules**: Non-FTS modules use fixed decimal scores, which may not be directly comparable to FTS ranks; a future roadmap item could normalize scores or apply module weights.

## 7. Developer Reference Appendix

| Area | File/Path | Key elements |
| --- | --- | --- |
| DocRepo data model | `Data/DocRepo/Document.cs` | `DocOcrStatus`, `SearchVector`, metadata columns.[F:Data/DocRepo/Document.csL9-L63] |
| DocRepo OCR text | `Data/DocRepo/DocumentText.cs` | `OcrText`, `UpdatedAtUtc`.[F:Data/DocRepo/DocumentText.csL6-L17] |
| DocRepo queueing | `Services/DocRepo/DocRepoIngestionService.cs` | Sets `OcrStatus = Pending` on ingest.[F:Services/DocRepo/DocRepoIngestionService.csL150-L175] |
| DocRepo worker | `Hosted/DocRepoOcrWorker.cs`, `Services/DocRepo/DocRepoOcrQueue.cs` | One claimed document at a time, 2-hour claim lease, 2-minute poll, cap 5,000,000 chars, 1000-char failure trim.[F:Hosted/DocRepoOcrWorker.cs][F:Services/DocRepo/DocRepoOcrQueue.cs] |
| DocRepo runner | `Services/DocRepo/OcrmypdfDocumentOcrRunner.cs` | `ocrmypdf` multi-pass logic, log mirroring.[F:Services/DocRepo/OcrmypdfDocumentOcrRunner.csL57-L223] |
| DocRepo FTS | `Migrations/20260115000000_AddDocRepoFullTextSearch.cs` | Builder function, triggers, GIN index `idx_docrepo_documents_search`.[F:Migrations/20260115000000_AddDocRepoFullTextSearch.csL63-L217] |
| Project doc model | `Models/ProjectDocument.cs`, `Data/Projects/ProjectDocumentText.cs` | OCR status enums, search vector, OCR text store.[F:Models/ProjectDocument.csL10-L77][F:Data/Projects/ProjectDocumentText.csL6-L17] |
| Project doc queueing | `Services/Documents/DocumentService.cs` | Pending on publish/replace, retry helper clears OCR text.[F:Services/Documents/DocumentService.csL221-L347][F:Services/Documents/DocumentService.csL466-L489] |
| Project doc worker | `Hosted/ProjectDocumentOcrWorker.cs` | Batch size 5, 2-minute poll, banner detection, caps, vector refresh.[F:Hosted/ProjectDocumentOcrWorker.csL35-L215] |
| Project doc runner | `Services/Projects/OcrmypdfProjectOcrRunner.cs` | `ocrmypdf` multi-pass with sidecar checks and log mirroring.[F:Services/Projects/OcrmypdfProjectOcrRunner.csL57-L240][F:Services/Projects/OcrmypdfProjectOcrRunner.csL292-L340] |
| Project doc FTS | `Migrations/20260922120000_RestoreProjectDocumentFullTextSearch.cs`; `Migrations/20260901093000_AddProjectDocumentOcrPipeline.cs`; worker refresh helper | Builder weights, triggers, `idx_project_documents_search`, runtime refresh SQL.[F:Migrations/20260922120000_RestoreProjectDocumentFullTextSearch.csL28-L136][F:Migrations/20260901093000_AddProjectDocumentOcrPipeline.csL126-L200][F:Hosted/ProjectDocumentOcrWorker.csL187-L210] |
| DocRepo search logic | `Services/DocRepo/DocumentSearchService.cs` | `websearch_to_tsquery`, `RankCoverDensity`, `ts_headline` options.[F:Services/DocRepo/DocumentSearchService.csL37-L101] |
| Project doc search | `Services/Search/GlobalProjectDocumentSearchService.cs` | `ts_rank_cd`, snippet options, ordering.[F:Services/Search/GlobalProjectDocumentSearchService.csL45-L105] |
| Global search orchestrator | `Services/Search/GlobalSearchService.cs` | Parallel fan-out, dedup by URL, order by Score then Date.[F:Services/Search/GlobalSearchService.csL33-L95] |
| Global score sources | `Services/DocRepo/GlobalDocRepoSearchService.cs`; `Services/Search/GlobalProjectDocumentSearchService.cs`; `Services/Search/GlobalProjectSearchService.cs`; `Services/Search/GlobalFfcSearchService.cs` | Rank vs fixed decimal scores across modules.[F:Services/DocRepo/GlobalDocRepoSearchService.csL55-L99][F:Services/Search/GlobalProjectDocumentSearchService.csL52-L105][F:Services/Search/GlobalProjectSearchService.csL59-L76][F:Services/Search/GlobalFfcSearchService.csL29-L130] |
