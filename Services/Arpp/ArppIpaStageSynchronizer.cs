using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Stages;
using ProjectManagement.Services;

namespace ProjectManagement.Services.Arpp;

/// <summary>
/// Applies the lifecycle consequence of a published ARPP position: the IPA stage
/// is completed on the first HQ-issued document date in which the linked project
/// appears. A published ARPP proves completion, but it does not prove when IPA
/// processing began: an unknown ActualStart remains null, and a recorded one later
/// than that date cannot be right and is removed (owner, 30 Dec 2026).
/// </summary>
public sealed class ArppIpaStageSynchronizer : IArppIpaStageSynchronizer
{
    private const int SynchronizationBatchSize = 250;
    internal const string PendingRequestSupersededAction = "Superseded";
    private const string PendingDecisionStatus = "Pending";
    private const string SupersededDecisionStatus = "Superseded";
    private const string SystemUserId = "PRISM system";
    private const string SupersededRequestNote =
        "Superseded because published ARPP records became authoritative for In-Principle Approval.";

    private readonly ApplicationDbContext _db;
    private readonly IArppIpaStageAuthorityService _authority;
    private readonly IClock _clock;

    public ArppIpaStageSynchronizer(
        ApplicationDbContext db,
        IArppIpaStageAuthorityService? authority = null,
        IClock? clock = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _authority = authority ?? new ArppIpaStageAuthorityService(db);
        _clock = clock ?? new SystemClock();
    }

    public async Task<ArppIpaStageSynchronizationResult> SynchronizeAllAsync(
        CancellationToken cancellationToken = default)
    {
        var projectIds = await _db.ArppPublishedEntries
            .AsNoTracking()
            .Where(entry => entry.ProjectId.HasValue)
            .Select(entry => entry.ProjectId!.Value)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        if (projectIds.Length == 0)
        {
            return ArppIpaStageSynchronizationResult.Empty;
        }

        var changes = new List<ArppIpaStageSynchronizationChange>();
        var supersededRequestCount = 0;

        foreach (var batch in projectIds.Chunk(SynchronizationBatchSize))
        {
            var batchResult = await SynchronizeProjectsAsync(batch, cancellationToken);
            changes.AddRange(batchResult.Changes);
            supersededRequestCount += batchResult.SupersededRequestCount;
        }

        return new ArppIpaStageSynchronizationResult(
            projectIds.Length,
            changes,
            supersededRequestCount);
    }

    public async Task<ArppIpaStageSynchronizationResult> SynchronizeProjectsAsync(
        IEnumerable<int> projectIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projectIds);

        var requestedIds = projectIds
            .Where(projectId => projectId > 0)
            .Distinct()
            .ToArray();

        if (requestedIds.Length == 0)
        {
            return ArppIpaStageSynchronizationResult.Empty;
        }

        // One batch is one unit of work: inside an ARPP verify/reconcile
        // transaction this is a savepoint; at startup it is its own transaction.
        await using var transaction = await RelationalTransactionScope.CreateAsync(_db.Database, cancellationToken);

        var authorities = await _authority.ResolveManyAsync(requestedIds, cancellationToken);
        if (authorities.Count == 0)
        {
            return new ArppIpaStageSynchronizationResult(requestedIds.Length, [], 0);
        }

        var authoritativeProjectIds = authorities.Keys.ToArray();
        var projects = await _db.Projects
            .AsNoTracking()
            .Where(project => authoritativeProjectIds.Contains(project.Id) && !project.IsDeleted)
            .Select(project => new
            {
                project.Id,
                project.WorkflowVersion
            })
            .ToListAsync(cancellationToken);

        // Locked before they are read, so every value projected below is the
        // current committed row. EF writes only the columns that differ from the
        // loaded values; projecting from a stale snapshot could leave a stage that
        // a concurrent decision changed half-updated (e.g. InProgress carrying the
        // ARPP CompletedOn).
        var existingStages = (await LoadIpaStagesForUpdateAsync(authoritativeProjectIds, cancellationToken))
            .ToDictionary(stage => stage.ProjectId);

        var pendingRequests = await _db.StageChangeRequests
            .Where(request =>
                authoritativeProjectIds.Contains(request.ProjectId) &&
                request.StageCode == StageCodes.IPA &&
                request.DecisionStatus == PendingDecisionStatus)
            .ToListAsync(cancellationToken);

        var pendingRequestsByProject = pendingRequests
            .GroupBy(request => request.ProjectId)
            .ToDictionary(group => group.Key, group => group.ToArray());

        var changes = new List<ArppIpaStageSynchronizationChange>();
        var supersededRequestCount = 0;
        var supersedeCandidates = new List<(ProjectStage Stage, StageChangeRequest Request)>();

        foreach (var project in projects)
        {
            var authority = authorities[project.Id];
            var completionDate = authority.IssueDate;
            var stageCreated = !existingStages.TryGetValue(project.Id, out var stage);

            if (stageCreated)
            {
                stage = new ProjectStage
                {
                    ProjectId = project.Id,
                    StageCode = StageCodes.IPA,
                    SortOrder = ProcurementWorkflow.OrderOf(project.WorkflowVersion, StageCodes.IPA),
                    Status = StageStatus.NotStarted,
                    ActualStart = null
                };
                _db.ProjectStages.Add(stage);
                existingStages[project.Id] = stage;
            }

            var previousStatus = stage!.Status;
            var previousCompletedOn = stage.CompletedOn;
            var previousActualStart = stage.ActualStart;
            var previousIsAutoCompleted = stage.IsAutoCompleted;
            var previousAutoCompletedFromCode = stage.AutoCompletedFromCode;
            var previousRequiresBackfill = stage.RequiresBackfill;

            stage.Status = StageStatus.Completed;
            stage.CompletedOn = completionDate;
            // The ARPP date wins: a stage never starts after it ends. A start on or before it
            // is kept, and an unknown one is left blank: a published ARPP proves completion only.
            if (stage.ActualStart > completionDate)
            {
                stage.ActualStart = null;
            }

            stage.IsAutoCompleted = false;
            stage.AutoCompletedFromCode = null;
            stage.RequiresBackfill = false;

            if (pendingRequestsByProject.TryGetValue(project.Id, out var projectPendingRequests))
            {
                // Superseded after the stage rows are saved (see below), and only if
                // still pending then: a lifecycle decision may have claimed the
                // request since it was read.
                foreach (var request in projectPendingRequests)
                {
                    supersedeCandidates.Add((stage, request));
                }
            }

            var changed = stageCreated ||
                          previousStatus != stage.Status ||
                          previousCompletedOn != stage.CompletedOn ||
                          previousActualStart != stage.ActualStart ||
                          previousIsAutoCompleted != stage.IsAutoCompleted ||
                          !string.Equals(
                              previousAutoCompletedFromCode,
                              stage.AutoCompletedFromCode,
                              StringComparison.OrdinalIgnoreCase) ||
                          previousRequiresBackfill != stage.RequiresBackfill;

            if (!changed)
            {
                continue;
            }

            changes.Add(new ArppIpaStageSynchronizationChange(
                project.Id,
                completionDate,
                previousStatus,
                previousCompletedOn,
                previousActualStart,
                stageCreated,
                authority.IssueId,
                authority.DocumentLabel));
        }

        // Lock order matches lifecycle decisions: stage rows (locked above), then request rows.
        if (changes.Count > 0 || supersedeCandidates.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }

        foreach (var (stage, request) in supersedeCandidates)
        {
            if (!await SupersedeIfStillPendingAsync(stage, request, cancellationToken))
            {
                continue;
            }

            supersededRequestCount++;
            await _db.StageChangeLogs.AddAsync(
                new StageChangeLog
                {
                    ProjectId = stage.ProjectId,
                    StageCode = StageCodes.IPA,
                    Action = PendingRequestSupersededAction,
                    FromStatus = stage.Status.ToString(),
                    ToStatus = stage.Status.ToString(),
                    FromActualStart = stage.ActualStart,
                    ToActualStart = stage.ActualStart,
                    FromCompletedOn = stage.CompletedOn,
                    ToCompletedOn = stage.CompletedOn,
                    UserId = SystemUserId,
                    At = _clock.UtcNow,
                    Note = SupersededRequestNote
                },
                cancellationToken);
        }

        if (supersededRequestCount > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return new ArppIpaStageSynchronizationResult(
            requestedIds.Length,
            changes,
            supersededRequestCount);
    }

    /// <summary>
    /// Loads the projects' IPA stages under a row lock on PostgreSQL, in a fixed
    /// <c>Id</c> order shared with every other multi-row stage writer, so a
    /// lifecycle decision holding a stage row is waited for rather than raced.
    /// A project without an IPA row locks nothing here, which is sufficient:
    /// lifecycle submission (the only writer of requests) refuses a stage row it
    /// cannot see, and a concurrently committed IPA row makes the insert below
    /// fail on the (ProjectId, StageCode) unique index, rolling the batch back.
    /// </summary>
    private async Task<List<ProjectStage>> LoadIpaStagesForUpdateAsync(
        int[] projectIds,
        CancellationToken cancellationToken)
    {
        // Identity resolution keeps the values of an entity this context already
        // tracks (for example one loaded earlier in an enclosing ARPP transaction),
        // so those are refreshed from the row once it is locked.
        var alreadyTracked = _db.ChangeTracker.Entries<ProjectStage>()
            .Where(entry => entry.State == EntityState.Unchanged &&
                            projectIds.Contains(entry.Entity.ProjectId) &&
                            entry.Entity.StageCode == StageCodes.IPA)
            .Select(entry => entry.Entity)
            .ToList();

        var stages = _db.Database.IsNpgsql()
            ? await _db.ProjectStages
                .FromSqlInterpolated(
                    $"SELECT * FROM \"ProjectStages\" WHERE \"ProjectId\" = ANY({projectIds}) AND \"StageCode\" = {StageCodes.IPA} ORDER BY \"Id\" FOR UPDATE")
                .ToListAsync(cancellationToken)
            : await _db.ProjectStages
                .Where(stage => projectIds.Contains(stage.ProjectId) && stage.StageCode == StageCodes.IPA)
                .ToListAsync(cancellationToken);

        foreach (var stage in alreadyTracked)
        {
            await _db.Entry(stage).ReloadAsync(cancellationToken);
        }

        return stages;
    }

    private async Task<bool> SupersedeIfStillPendingAsync(
        ProjectStage stage,
        StageChangeRequest request,
        CancellationToken cancellationToken)
    {
        var decidedOn = _clock.UtcNow;

        if (!_db.Database.IsRelational())
        {
            // EF's in-memory provider has no ExecuteUpdate; it runs no concurrent writers.
            request.DecisionStatus = SupersededDecisionStatus;
            request.DecidedByUserId = SystemUserId;
            request.DecidedOn = decidedOn;
            request.DecisionNote = SupersededRequestNote;
            return true;
        }

        var superseded = await _db.StageChangeRequests
            .Where(item => item.Id == request.Id && item.DecisionStatus == PendingDecisionStatus)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.DecisionStatus, SupersededDecisionStatus)
                    .SetProperty(item => item.DecidedByUserId, SystemUserId)
                    .SetProperty(item => item.DecidedOn, decidedOn)
                    .SetProperty(item => item.DecisionNote, SupersededRequestNote),
                cancellationToken);

        // Keep the tracked request and the history row in line with what is stored.
        await _db.Entry(request).ReloadAsync(cancellationToken);
        if (superseded != 1)
        {
            return false;
        }

        await _db.Entry(stage).ReloadAsync(cancellationToken);
        return true;
    }
}

public sealed record ArppIpaStageSynchronizationResult(
    int EvaluatedProjectCount,
    IReadOnlyList<ArppIpaStageSynchronizationChange> Changes,
    int SupersededRequestCount)
{
    public static ArppIpaStageSynchronizationResult Empty { get; } = new(0, [], 0);

    public int ChangedProjectCount => Changes.Count;

    /// <summary>The projects whose IPA start was removed for being later than the ARPP date.</summary>
    public IEnumerable<ArppIpaStageSynchronizationChange> RemovedStarts =>
        Changes.Where(change => change.PreviousActualStart > change.CompletionDate);

    /// <summary>The starts removed for being later than the ARPP date, by project id ("180: 2025-12-10"), or null.</summary>
    public string? DescribeRemovedStarts()
    {
        var removed = RemovedStarts
            .OrderBy(change => change.ProjectId)
            .Select(change => FormattableString.Invariant($"{change.ProjectId}: {change.PreviousActualStart:yyyy-MM-dd}"))
            .ToList();
        return removed.Count == 0 ? null : string.Join("; ", removed);
    }
}

public sealed record ArppIpaStageSynchronizationChange(
    int ProjectId,
    DateOnly CompletionDate,
    StageStatus PreviousStatus,
    DateOnly? PreviousCompletedOn,
    DateOnly? PreviousActualStart,
    bool StageCreated,
    long SourceIssueId,
    string SourceDocumentLabel);
