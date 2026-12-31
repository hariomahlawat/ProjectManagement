using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Services;
using ProjectManagement.Services.Notifications;
using ProjectManagement.Services.ProjectOfficeReports.Training;
using DomainTraining = ProjectManagement.Areas.ProjectOfficeReports.Domain.Training;
using DomainTrainingCounters = ProjectManagement.Areas.ProjectOfficeReports.Domain.TrainingCounters;
using DomainTrainingProject = ProjectManagement.Areas.ProjectOfficeReports.Domain.TrainingProject;
using DomainTrainingTrainee = ProjectManagement.Areas.ProjectOfficeReports.Domain.TrainingTrainee;
using DomainTrainingDeleteRequest = ProjectManagement.Areas.ProjectOfficeReports.Domain.TrainingDeleteRequest;

namespace ProjectManagement.Areas.ProjectOfficeReports.Application;

public sealed partial class TrainingWriteService
{
    private readonly ApplicationDbContext _db;
    private readonly IClock _clock;
    private readonly ITrainingNotificationService _notifications;
    private readonly ILogger<TrainingWriteService> _logger;
    private readonly TransactionalNotificationQueue _notificationQueue;
    private readonly IAuditService? _audit;

    public TrainingWriteService(
        ApplicationDbContext db,
        IClock clock,
        ITrainingNotificationService notifications,
        ILogger<TrainingWriteService> logger,
        TransactionalNotificationQueue? notificationQueue = null,
        IAuditService? audit = null)
    {
        _audit = audit;
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _notificationQueue = notificationQueue ?? new TransactionalNotificationQueue(db);
    }

    /// <summary>
    /// Saves a training and the people who attended as one change: either both are stored or
    /// neither is. <paramref name="roster"/> is null for a totals-only training.
    /// </summary>
    public async Task<TrainingSaveResult> SaveAsync(
        Guid? id,
        TrainingMutationCommand command,
        IReadOnlyCollection<TrainingRosterRow>? roster,
        byte[]? expectedRowVersion,
        string userId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var rows = roster ?? Array.Empty<TrainingRosterRow>();

        // Every mistake in the roster is reported at once, before anything is written.
        var people = NormalizeRosterRows(rows);
        if (!people.Success)
        {
            return TrainingSaveResult.RosterFailure(people.Errors);
        }

        var before = id is { } existingId ? await SnapshotAsync(existingId, cancellationToken) : null;

        await using var transaction = await RelationalTransactionScope.CreateAsync(_db.Database, cancellationToken);
        try
        {
            var saved = id is { } trainingId
                ? await UpdateAsync(trainingId, command, expectedRowVersion, userId, cancellationToken)
                : await CreateAsync(command, userId, cancellationToken);
            if (!saved.IsSuccess)
            {
                return TrainingSaveResult.Failure(saved.FailureCode, saved.ErrorMessage);
            }

            var stored = await UpsertRosterAsync(saved.TrainingId!.Value, rows, saved.RowVersion, userId, cancellationToken);
            if (!stored.IsSuccess)
            {
                // Forget the rolled-back entities, so nothing later in the request saves them.
                _db.ChangeTracker.Clear();
                return TrainingSaveResult.Failure(TrainingMutationFailureCode.NotSaved, stored.ErrorMessage);
            }

            await transaction.CommitAsync(cancellationToken);
            await AuditSaveAsync(saved.TrainingId.Value, before, userId);
            return TrainingSaveResult.Success(saved.TrainingId.Value);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger.LogWarning(ex, "Training {TrainingId} was changed by someone else during a save.", id);
            _db.ChangeTracker.Clear();
            return TrainingSaveResult.Failure(TrainingMutationFailureCode.ConcurrencyConflict, "The training was updated by another user.");
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(ex, "Training {TrainingId} could not be saved.", id);
            _db.ChangeTracker.Clear();
            return TrainingSaveResult.Failure(TrainingMutationFailureCode.NotSaved, "The training could not be saved and nothing was changed. Please try again.");
        }
    }

    public async Task<TrainingMutationResult> CreateAsync(TrainingMutationCommand command, string userId, CancellationToken cancellationToken)
    {
        if (command is null)
        {
            throw new ArgumentNullException(nameof(command));
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            return TrainingMutationResult.Failure(TrainingMutationFailureCode.MissingUserId, "The current user context is not available.");
        }

        if (!TryValidateCommand(command, out var validationFailure))
        {
            return validationFailure!;
        }

        var type = await _db.TrainingTypes
            .FirstOrDefaultAsync(x => x.Id == command.TrainingTypeId, cancellationToken);

        if (type is null)
        {
            return TrainingMutationResult.Failure(TrainingMutationFailureCode.TrainingTypeNotFound, "The selected training type could not be found.");
        }

        if (!type.IsActive)
        {
            return TrainingMutationResult.Failure(TrainingMutationFailureCode.TrainingTypeInactive, "The selected training type is inactive.");
        }

        var validation = await ValidateProjectsAsync(command.ProjectIds, cancellationToken);
        if (!validation.Success)
        {
            return TrainingMutationResult.Failure(TrainingMutationFailureCode.InvalidProjects, validation.ErrorMessage);
        }

        var now = _clock.UtcNow;
        var trainingId = Guid.NewGuid();
        var rowVersion = Guid.NewGuid().ToByteArray();

        var training = new DomainTraining
        {
            Id = trainingId,
            TrainingTypeId = command.TrainingTypeId,
            StartDate = command.StartDate,
            EndDate = command.EndDate,
            TrainingMonth = command.TrainingMonth,
            TrainingYear = command.TrainingYear,
            LegacyOfficerCount = command.LegacyOfficers,
            LegacyJcoCount = command.LegacyJcos,
            LegacyOrCount = command.LegacyOrs,
            Notes = NormalizeNotes(command.Notes),
            CreatedAtUtc = now,
            CreatedByUserId = userId,
            LastModifiedAtUtc = now,
            LastModifiedByUserId = userId,
            RowVersion = rowVersion
        };

        foreach (var projectId in validation.ProjectIds)
        {
            training.ProjectLinks.Add(new DomainTrainingProject
            {
                TrainingId = trainingId,
                ProjectId = projectId,
                AllocationShare = 0,
                RowVersion = Guid.NewGuid().ToByteArray()
            });
        }

        var counters = CreateCounters(trainingId, command.LegacyOfficers, command.LegacyJcos, command.LegacyOrs, now, TrainingCounterSource.Legacy);
        training.Counters = counters;

        _db.Trainings.Add(training);
        _db.TrainingCounters.Add(counters);

        await _db.SaveChangesAsync(cancellationToken);

        return TrainingMutationResult.Success(trainingId, rowVersion);
    }

    public async Task<TrainingMutationResult> UpdateAsync(Guid id, TrainingMutationCommand command, byte[]? expectedRowVersion, string userId, CancellationToken cancellationToken)
    {
        if (command is null)
        {
            throw new ArgumentNullException(nameof(command));
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            return TrainingMutationResult.Failure(TrainingMutationFailureCode.MissingUserId, "The current user context is not available.");
        }

        var training = await _db.Trainings
            .Include(x => x.ProjectLinks)
            .Include(x => x.Counters)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (training is null)
        {
            return TrainingMutationResult.Failure(TrainingMutationFailureCode.TrainingNotFound, "The training could not be found.");
        }

        if (expectedRowVersion is not null && !training.RowVersion.SequenceEqual(expectedRowVersion))
        {
            return TrainingMutationResult.Failure(TrainingMutationFailureCode.ConcurrencyConflict, "The training was updated by another user.");
        }

        if (!TryValidateCommand(command, out var validationFailure))
        {
            return validationFailure!;
        }

        var type = await _db.TrainingTypes
            .FirstOrDefaultAsync(x => x.Id == command.TrainingTypeId, cancellationToken);

        if (type is null)
        {
            return TrainingMutationResult.Failure(TrainingMutationFailureCode.TrainingTypeNotFound, "The selected training type could not be found.");
        }

        // A type or project that was retired after this training was recorded may stay on it.
        if (!type.IsActive && type.Id != training.TrainingTypeId)
        {
            return TrainingMutationResult.Failure(TrainingMutationFailureCode.TrainingTypeInactive, "The selected training type is inactive.");
        }

        var linked = training.ProjectLinks.Select(link => link.ProjectId).ToHashSet();
        var validation = await ValidateProjectsAsync(command.ProjectIds, cancellationToken, linked);
        if (!validation.Success)
        {
            return TrainingMutationResult.Failure(TrainingMutationFailureCode.InvalidProjects, validation.ErrorMessage);
        }

        var now = _clock.UtcNow;

        training.TrainingTypeId = command.TrainingTypeId;
        training.StartDate = command.StartDate;
        training.EndDate = command.EndDate;
        training.TrainingMonth = command.TrainingMonth;
        training.TrainingYear = command.TrainingYear;
        training.LegacyOfficerCount = command.LegacyOfficers;
        training.LegacyJcoCount = command.LegacyJcos;
        training.LegacyOrCount = command.LegacyOrs;
        training.Notes = NormalizeNotes(command.Notes);
        training.LastModifiedAtUtc = now;
        training.LastModifiedByUserId = userId;
        training.RowVersion = Guid.NewGuid().ToByteArray();

        UpdateProjectLinks(training, validation.ProjectIds);
        await RefreshCountersAsync(
            training,
            command.LegacyOfficers,
            command.LegacyJcos,
            command.LegacyOrs,
            now,
            cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);

        return TrainingMutationResult.Success(training.Id, training.RowVersion);
    }

    private static DomainTrainingCounters CreateCounters(Guid trainingId, int officers, int jcos, int ors, DateTimeOffset timestamp, TrainingCounterSource source)
    {
        return new DomainTrainingCounters
        {
            TrainingId = trainingId,
            Officers = officers,
            JuniorCommissionedOfficers = jcos,
            OtherRanks = ors,
            Total = officers + jcos + ors,
            Source = source,
            UpdatedAtUtc = timestamp,
            RowVersion = Guid.NewGuid().ToByteArray()
        };
    }

    private static void UpdateCounters(DomainTraining training, int officers, int jcos, int ors, DateTimeOffset timestamp, TrainingCounterSource source)
    {
        var counters = training.Counters;
        if (counters is null)
        {
            counters = CreateCounters(training.Id, officers, jcos, ors, timestamp, source);
            training.Counters = counters;
        }
        else
        {
            counters.Officers = officers;
            counters.JuniorCommissionedOfficers = jcos;
            counters.OtherRanks = ors;
            counters.Total = officers + jcos + ors;
            counters.Source = source;
            counters.UpdatedAtUtc = timestamp;
            counters.RowVersion = Guid.NewGuid().ToByteArray();
        }
    }

    // Roster data always takes precedence over legacy counts. When a snapshot is provided (e.g. during
    // roster upserts) it is used directly because the change tracker may not yet reflect pending inserts
    // or deletions. Otherwise the method inspects the persisted roster state to choose the appropriate
    // counter source.
    private async Task RefreshCountersAsync(
        DomainTraining training,
        int legacyOfficers,
        int legacyJcos,
        int legacyOrs,
        DateTimeOffset timestamp,
        CancellationToken cancellationToken,
        RosterCounterSnapshot? rosterSnapshot = null)
    {
        if (training is null)
        {
            throw new ArgumentNullException(nameof(training));
        }

        if (rosterSnapshot.HasValue)
        {
            var snapshot = rosterSnapshot.Value;
            if (snapshot.HasRoster)
            {
                UpdateCounters(training, snapshot.Officers, snapshot.JuniorCommissionedOfficers, snapshot.OtherRanks, timestamp, TrainingCounterSource.Roster);
            }
            else
            {
                UpdateCounters(training, legacyOfficers, legacyJcos, legacyOrs, timestamp, TrainingCounterSource.Legacy);
            }

            return;
        }

        var rosterGroups = await _db.TrainingTrainees
            .AsNoTracking()
            .Where(x => x.TrainingId == training.Id)
            .GroupBy(x => x.Category)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);

        if (rosterGroups.Count > 0)
        {
            var officers = 0;
            var jcos = 0;
            var ors = 0;

            foreach (var group in rosterGroups)
            {
                switch (group.Key)
                {
                    case 0:
                        officers = group.Count;
                        break;
                    case 1:
                        jcos = group.Count;
                        break;
                    case 2:
                        ors = group.Count;
                        break;
                }
            }

            UpdateCounters(training, officers, jcos, ors, timestamp, TrainingCounterSource.Roster);
            return;
        }

        UpdateCounters(training, legacyOfficers, legacyJcos, legacyOrs, timestamp, TrainingCounterSource.Legacy);
    }

    private readonly record struct RosterCounterSnapshot(
        int Officers,
        int JuniorCommissionedOfficers,
        int OtherRanks,
        bool HasRoster);

    private const string InvalidScheduleErrorMessage = "Provide a start and end date with the end date on or after the start date, or specify a training month and year.";
    private const string InvalidLegacyCountsErrorMessage = "Legacy counts cannot be negative.";

    private static bool TryValidateCommand(TrainingMutationCommand command, out TrainingMutationResult? failure)
    {
        if (command.LegacyOfficers < 0 || command.LegacyJcos < 0 || command.LegacyOrs < 0)
        {
            failure = TrainingMutationResult.Failure(TrainingMutationFailureCode.InvalidLegacyCounts, InvalidLegacyCountsErrorMessage);
            return false;
        }

        var hasStart = command.StartDate.HasValue;
        var hasEnd = command.EndDate.HasValue;
        var hasMonth = command.TrainingMonth.HasValue;
        var hasYear = command.TrainingYear.HasValue;

        if (hasStart != hasEnd)
        {
            failure = TrainingMutationResult.Failure(TrainingMutationFailureCode.InvalidSchedule, InvalidScheduleErrorMessage);
            return false;
        }

        if (hasMonth != hasYear)
        {
            failure = TrainingMutationResult.Failure(TrainingMutationFailureCode.InvalidSchedule, InvalidScheduleErrorMessage);
            return false;
        }

        if (hasStart && hasEnd)
        {
            // A year such as 0202 is a slip of the keyboard.
            if (command.StartDate!.Value.Year < 2000 || command.EndDate!.Value.Year > 2100)
            {
                failure = TrainingMutationResult.Failure(TrainingMutationFailureCode.InvalidSchedule, "The year must be between 2000 and 2100.");
                return false;
            }

            if (command.EndDate!.Value < command.StartDate!.Value)
            {
                failure = TrainingMutationResult.Failure(TrainingMutationFailureCode.InvalidSchedule, InvalidScheduleErrorMessage);
                return false;
            }
        }

        if (hasMonth && hasYear)
        {
            var month = command.TrainingMonth!.Value;
            var year = command.TrainingYear!.Value;

            if (month is < 1 or > 12 || year < 1)
            {
                failure = TrainingMutationResult.Failure(TrainingMutationFailureCode.InvalidSchedule, InvalidScheduleErrorMessage);
                return false;
            }
        }

        if (!(hasStart && hasEnd) && !(hasMonth && hasYear))
        {
            failure = TrainingMutationResult.Failure(TrainingMutationFailureCode.InvalidSchedule, InvalidScheduleErrorMessage);
            return false;
        }

        failure = null;
        return true;
    }

    private static string? NormalizeNotes(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return null;
        }

        return notes.Trim();
    }

    public async Task<TrainingRosterUpdateResult> UpsertRosterAsync(
        Guid trainingId,
        IReadOnlyCollection<TrainingRosterRow> rows,
        byte[]? expectedRowVersion,
        string userId,
        CancellationToken cancellationToken)
    {
        if (trainingId == Guid.Empty)
        {
            return TrainingRosterUpdateResult.Failure(TrainingRosterFailureCode.InvalidRequest, "The training identifier is required.");
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            return TrainingRosterUpdateResult.Failure(TrainingRosterFailureCode.MissingUserId, "The current user context is not available.");
        }

        var training = await _db.Trainings
            .Include(x => x.Counters)
            .FirstOrDefaultAsync(x => x.Id == trainingId, cancellationToken);

        if (training is null)
        {
            return TrainingRosterUpdateResult.Failure(TrainingRosterFailureCode.TrainingNotFound, "The training could not be found.");
        }

        if (expectedRowVersion is not null && expectedRowVersion.Length > 0 && !training.RowVersion.SequenceEqual(expectedRowVersion))
        {
            return TrainingRosterUpdateResult.Failure(TrainingRosterFailureCode.ConcurrencyConflict, "Another user has updated this training. Reload and try again.");
        }

        var normalization = NormalizeRosterRows(rows);
        if (!normalization.Success)
        {
            return TrainingRosterUpdateResult.Failure(
                TrainingRosterFailureCode.InvalidRequest,
                string.Join(" ", normalization.Errors.Select(error => error.Message)));
        }

        var normalizedRows = normalization.Rows;

        var existing = await _db.TrainingTrainees
            .Where(x => x.TrainingId == trainingId)
            .ToListAsync(cancellationToken);

        var existingById = existing.ToDictionary(x => x.Id);
        var idsToKeep = new HashSet<int>();

        foreach (var row in normalizedRows)
        {
            if (row.Id.HasValue && existingById.TryGetValue(row.Id.Value, out var entity))
            {
                entity.ArmyNumber = row.ArmyNumber;
                entity.Rank = row.Rank;
                entity.Name = row.Name;
                entity.UnitName = row.UnitName;
                entity.Category = row.Category;
                entity.RowVersion = Guid.NewGuid().ToByteArray();
                idsToKeep.Add(entity.Id);
            }
            else
            {
                var newTrainee = new DomainTrainingTrainee
                {
                    TrainingId = trainingId,
                    ArmyNumber = row.ArmyNumber,
                    Rank = row.Rank,
                    Name = row.Name,
                    UnitName = row.UnitName,
                    Category = row.Category,
                    RowVersion = Guid.NewGuid().ToByteArray()
                };

                _db.TrainingTrainees.Add(newTrainee);
            }
        }

        foreach (var entity in existing)
        {
            if (!idsToKeep.Contains(entity.Id) && normalizedRows.All(r => r.Id != entity.Id))
            {
                _db.TrainingTrainees.Remove(entity);
            }
        }

        var now = _clock.UtcNow;
        training.LastModifiedAtUtc = now;
        training.LastModifiedByUserId = userId;
        training.RowVersion = Guid.NewGuid().ToByteArray();

        RosterCounterSnapshot? rosterSnapshot;
        if (normalizedRows.Count > 0)
        {
            var officers = normalizedRows.Count(x => x.Category == 0);
            var jcos = normalizedRows.Count(x => x.Category == 1);
            var ors = normalizedRows.Count(x => x.Category == 2);
            rosterSnapshot = new RosterCounterSnapshot(officers, jcos, ors, HasRoster: true);
        }
        else
        {
            rosterSnapshot = new RosterCounterSnapshot(0, 0, 0, HasRoster: false);
        }

        await RefreshCountersAsync(
            training,
            training.LegacyOfficerCount,
            training.LegacyJcoCount,
            training.LegacyOrCount,
            now,
            cancellationToken,
            rosterSnapshot);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsDuplicateArmyNumberViolation(ex))
        {
            return TrainingRosterUpdateResult.Failure(TrainingRosterFailureCode.DuplicateArmyNumber, "Each trainee must have a unique Army number.");
        }

        var roster = await _db.TrainingTrainees
            .AsNoTracking()
            .Where(x => x.TrainingId == trainingId)
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(x => new TrainingRosterRow
            {
                Id = x.Id,
                ArmyNumber = x.ArmyNumber,
                Rank = x.Rank,
                Name = x.Name,
                UnitName = x.UnitName,
                Category = x.Category
            })
            .ToListAsync(cancellationToken);

        var countersEntity = training.Counters ?? CreateCounters(training.Id, training.LegacyOfficerCount, training.LegacyJcoCount, training.LegacyOrCount, now, TrainingCounterSource.Legacy);

        var counters = new TrainingRosterCounters(
            countersEntity.Officers,
            countersEntity.JuniorCommissionedOfficers,
            countersEntity.OtherRanks,
            countersEntity.Total,
            countersEntity.Source);

        return TrainingRosterUpdateResult.Success(training.RowVersion, roster, counters);
    }

    /// <summary>
    /// Gives each of these people the category of their rank and recounts their trainings, all or none.
    /// Anyone whose rank is not known, or who already agrees with it, is left alone. Returns how many changed.
    /// </summary>
    public async Task<int> SetCategoriesFromRankAsync(IReadOnlyDictionary<int, TrainingCategory> confirmed, string userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        // Only the correction the person saw is made: a rank edited since is left to be checked again.
        var ids = confirmed.Keys.ToArray();
        var people = (await _db.TrainingTrainees.Where(x => ids.Contains(x.Id)).ToListAsync(cancellationToken))
            .Where(x => TrainingRecordCheckService.Disagrees(x.Rank, x.Category) && TrainingRanks.CategoryOf(x.Rank) == confirmed[x.Id])
            .ToList();
        if (people.Count == 0)
        {
            return 0;
        }

        var before = new Dictionary<Guid, AuditSnapshot?>();
        foreach (var trainingId in people.Select(x => x.TrainingId).Distinct())
        {
            before[trainingId] = await SnapshotAsync(trainingId, cancellationToken);
        }

        await using var transaction = await RelationalTransactionScope.CreateAsync(_db.Database, cancellationToken);
        foreach (var person in people)
        {
            person.Category = (byte)TrainingRanks.CategoryOf(person.Rank)!.Value;
            person.RowVersion = Guid.NewGuid().ToByteArray();
        }

        var now = _clock.UtcNow;
        foreach (var trainingId in before.Keys)
        {
            var training = await _db.Trainings.Include(x => x.Counters).SingleAsync(x => x.Id == trainingId, cancellationToken);
            training.LastModifiedAtUtc = now;
            training.LastModifiedByUserId = userId;
            training.RowVersion = Guid.NewGuid().ToByteArray();

            // The people read here are the tracked ones, with their new categories.
            var roster = await _db.TrainingTrainees.Where(x => x.TrainingId == trainingId).ToListAsync(cancellationToken);
            await RefreshCountersAsync(
                training, training.LegacyOfficerCount, training.LegacyJcoCount, training.LegacyOrCount, now, cancellationToken,
                new RosterCounterSnapshot(roster.Count(x => x.Category == 0), roster.Count(x => x.Category == 1), roster.Count(x => x.Category == 2), HasRoster: true));
        }

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        foreach (var (trainingId, snapshot) in before)
        {
            // Without the earlier state the entry would read "Training recorded".
            if (snapshot is not null)
            {
                await AuditSaveAsync(trainingId, snapshot, userId);
            }
        }

        return people.Count;
    }

    public async Task<TrainingDeleteRequestResult> RequestDeleteAsync(
        Guid trainingId,
        string reason,
        byte[]? expectedRowVersion,
        string userId,
        CancellationToken cancellationToken)
    {
        if (trainingId == Guid.Empty)
        {
            return TrainingDeleteRequestResult.Failure(
                TrainingDeleteFailureCode.TrainingNotFound,
                "A training identifier is required.");
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            return TrainingDeleteRequestResult.Failure(
                TrainingDeleteFailureCode.MissingUserId,
                "The current user context is not available.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return TrainingDeleteRequestResult.Failure(
                TrainingDeleteFailureCode.InvalidReason,
                "Provide a reason for the deletion request.");
        }

        var normalizedReason = NormalizeDeleteReason(reason);
        var snapshot = await SnapshotAsync(trainingId, cancellationToken);

        var training = await _db.Trainings
            .Include(x => x.Counters)
            .Include(x => x.TrainingType)
            .FirstOrDefaultAsync(x => x.Id == trainingId, cancellationToken);

        if (training is null)
        {
            return TrainingDeleteRequestResult.Failure(
                TrainingDeleteFailureCode.TrainingNotFound,
                "The training could not be found.");
        }

        if (expectedRowVersion is not null
            && expectedRowVersion.Length > 0
            && !training.RowVersion.SequenceEqual(expectedRowVersion))
        {
            return TrainingDeleteRequestResult.Failure(
                TrainingDeleteFailureCode.ConcurrencyConflict,
                "The training was updated by another user. Reload and try again.");
        }

        var hasPendingRequest = await _db.TrainingDeleteRequests
            .AsNoTracking()
            .AnyAsync(
                request => request.TrainingId == trainingId
                    && request.Status == TrainingDeleteRequestStatus.Pending,
                cancellationToken);

        if (hasPendingRequest)
        {
            return TrainingDeleteRequestResult.Failure(
                TrainingDeleteFailureCode.PendingRequestExists,
                "A delete request is already pending for this training.");
        }

        var now = _clock.UtcNow;
        var request = new DomainTrainingDeleteRequest
        {
            Id = Guid.NewGuid(),
            TrainingId = trainingId,
            RequestedByUserId = userId,
            RequestedAtUtc = now,
            Reason = normalizedReason,
            Status = TrainingDeleteRequestStatus.Pending,
            RowVersion = Guid.NewGuid().ToByteArray()
        };

        // The request and its notification commit together (see TransactionalNotificationQueue);
        // a failed save returns its failure result and disposing the scope rolls back.
        await using var transaction = await RelationalTransactionScope.CreateAsync(_db.Database, cancellationToken);
        _db.TrainingDeleteRequests.Add(request);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to submit delete request for training {TrainingId} due to concurrency.",
                trainingId);

            return TrainingDeleteRequestResult.Failure(
                TrainingDeleteFailureCode.ConcurrencyConflict,
                "The training was updated by another user. Reload and try again.");
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(
                ex,
                "Failed to persist delete request for training {TrainingId}.",
                trainingId);

            return TrainingDeleteRequestResult.Failure(
                TrainingDeleteFailureCode.ConcurrencyConflict,
                "The delete request could not be saved. Please try again.");
        }

        var notificationContext = CreateNotificationContext(training, request);
        await _notificationQueue.QueueAfterSaveAsync(
            "training delete request",
            ct => _notifications.NotifyDeleteRequestedAsync(notificationContext, ct),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await TryWriteAuditAsync("Training.DeleteRequested", trainingId, snapshot, userId, ("Reason", normalizedReason));

        return TrainingDeleteRequestResult.Success(request.Id);
    }

    public async Task<TrainingDeleteDecisionResult> ApproveDeleteAsync(
        Guid requestId,
        string approverUserId,
        CancellationToken cancellationToken,
        byte[]? reviewedRowVersion = null)
    {
        if (requestId == Guid.Empty)
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.RequestNotFound,
                "The delete request could not be found.");
        }

        if (string.IsNullOrWhiteSpace(approverUserId))
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.MissingUserId,
                "The current user context is not available.");
        }

        var request = await _db.TrainingDeleteRequests
            .Include(r => r.Training)!
                .ThenInclude(t => t!.Counters)
            .Include(r => r.Training)!
                .ThenInclude(t => t!.TrainingType)
            .FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);

        if (request is null)
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.RequestNotFound,
                "The delete request could not be found.");
        }

        if (request.Status != TrainingDeleteRequestStatus.Pending)
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.RequestNotPending,
                "The delete request is no longer pending.");
        }

        if (request.Training is null)
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.TrainingNotFound,
                "The associated training could not be found.");
        }

        var training = request.Training;
        var trainingId = training.Id;

        // What goes must be what the approver saw.
        if (reviewedRowVersion is { Length: > 0 } && !training.RowVersion.SequenceEqual(reviewedRowVersion))
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.TrainingChanged,
                "The training was edited while you were reviewing it, so it was not deleted. Check it again below, then decide.");
        }

        var notificationContext = CreateNotificationContext(training, request);

        var snapshot = await SnapshotAsync(trainingId, cancellationToken);
        var requestedBy = snapshot is null ? null : await PersonNameAsync(request.RequestedByUserId, cancellationToken);

        var trainees = _db.TrainingTrainees.Where(trainee => trainee.TrainingId == trainingId);
        var projectLinks = _db.TrainingProjects.Where(link => link.TrainingId == trainingId);
        var counters = await _db.TrainingCounters
            .FirstOrDefaultAsync(counter => counter.TrainingId == trainingId, cancellationToken);

        _db.TrainingTrainees.RemoveRange(trainees);
        _db.TrainingProjects.RemoveRange(projectLinks);
        if (counters is not null)
        {
            _db.TrainingCounters.Remove(counters);
        }

        _db.Trainings.Remove(training);

        request.Status = TrainingDeleteRequestStatus.Approved;
        request.DecidedByUserId = approverUserId;
        request.DecidedAtUtc = _clock.UtcNow;
        request.DecisionNotes = null;
        request.RowVersion = Guid.NewGuid().ToByteArray();

        // The deletion, its audit entry and its notification commit together: nothing else of the
        // training or the request remains, so it is not deleted unless the entry can be written.
        await using var transaction = await RelationalTransactionScope.CreateAsync(_db.Database, cancellationToken);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            await WriteAuditAsync("Training.Deleted", trainingId, snapshot, approverUserId,
                ("Reason", request.Reason),
                ("RequestedBy", requestedBy),
                ("RequestedAt", IstClock.ToIst(request.RequestedAtUtc).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to approve delete request {RequestId} for training {TrainingId} due to concurrency.",
                requestId,
                trainingId);

            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.ConcurrencyConflict,
                "The delete request was updated by another user. Refresh the page and try again.");
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(
                ex,
                "Failed to approve delete request {RequestId} for training {TrainingId}.",
                requestId,
                trainingId);

            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.ConcurrencyConflict,
                "The delete request could not be approved. Please try again.");
        }

        await _notificationQueue.QueueAfterSaveAsync(
            "training delete approval",
            ct => _notifications.NotifyDeleteApprovedAsync(notificationContext, approverUserId, ct),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return TrainingDeleteDecisionResult.Success();
    }

    public async Task<TrainingDeleteDecisionResult> RejectDeleteAsync(
        Guid requestId,
        string decisionReason,
        string approverUserId,
        CancellationToken cancellationToken)
    {
        if (requestId == Guid.Empty)
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.RequestNotFound,
                "The delete request could not be found.");
        }

        if (string.IsNullOrWhiteSpace(approverUserId))
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.MissingUserId,
                "The current user context is not available.");
        }

        if (string.IsNullOrWhiteSpace(decisionReason))
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.InvalidReason,
                "Provide a reason for rejecting the delete request.");
        }

        var normalizedReason = NormalizeDeleteReason(decisionReason);

        var request = await _db.TrainingDeleteRequests
            .Include(r => r.Training)!
                .ThenInclude(t => t!.Counters)
            .Include(r => r.Training)!
                .ThenInclude(t => t!.TrainingType)
            .FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);

        if (request is null)
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.RequestNotFound,
                "The delete request could not be found.");
        }

        if (request.Status != TrainingDeleteRequestStatus.Pending)
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.RequestNotPending,
                "The delete request is no longer pending.");
        }

        if (request.Training is null)
        {
            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.TrainingNotFound,
                "The associated training could not be found.");
        }

        var notificationContext = CreateNotificationContext(request.Training, request);
        var snapshot = await SnapshotAsync(request.TrainingId, cancellationToken);

        request.Status = TrainingDeleteRequestStatus.Rejected;
        request.DecidedByUserId = approverUserId;
        request.DecidedAtUtc = _clock.UtcNow;
        request.DecisionNotes = normalizedReason;
        request.RowVersion = Guid.NewGuid().ToByteArray();

        // The decision and its notification commit together.
        await using var transaction = await RelationalTransactionScope.CreateAsync(_db.Database, cancellationToken);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to reject delete request {RequestId} due to concurrency.",
                requestId);

            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.ConcurrencyConflict,
                "The delete request was updated by another user. Refresh the page and try again.");
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(
                ex,
                "Failed to reject delete request {RequestId}.",
                requestId);

            return TrainingDeleteDecisionResult.Failure(
                TrainingDeleteFailureCode.ConcurrencyConflict,
                "The delete request could not be rejected. Please try again.");
        }

        await _notificationQueue.QueueAfterSaveAsync(
            "training delete rejection",
            ct => _notifications.NotifyDeleteRejectedAsync(notificationContext, approverUserId, normalizedReason, ct),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await TryWriteAuditAsync("Training.DeleteRejected", request.TrainingId, snapshot, approverUserId,
            ("Reason", normalizedReason));

        return TrainingDeleteDecisionResult.Success();
    }

    private static RosterNormalizationResult NormalizeRosterRows(IReadOnlyCollection<TrainingRosterRow> rows)
    {
        var normalized = new List<NormalizedRosterRow>();
        if (rows is null)
        {
            return RosterNormalizationResult.CreateSuccess(normalized);
        }

        var errors = new List<TrainingRosterRowError>();
        var seenArmyNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = -1;

        foreach (var row in rows)
        {
            index++;
            if (row is null)
            {
                continue;
            }

            var armyNumber = TrainingRosterText.ArmyNumber(row.ArmyNumber);
            var rank = TrainingRosterText.Rank(row.Rank);
            var name = TrainingRosterText.Name(row.Name);
            var unit = TrainingRosterText.Unit(row.UnitName);

            if (armyNumber is null && rank.Length == 0 && name.Length == 0 && unit.Length == 0 && !row.Id.HasValue)
            {
                continue;
            }

            var before = errors.Count;
            Check("rank", rank, "rank", MaxRankLength);
            Check("name", name, "name", MaxNameLength);
            Check("unitName", unit, "unit", MaxNameLength);

            if (armyNumber is { Length: > MaxArmyNumberLength })
            {
                errors.Add(new(index, "armyNumber", $"Person {index + 1}: the army number is longer than {MaxArmyNumberLength} characters."));
            }
            else if (armyNumber is not null && !seenArmyNumbers.Add(armyNumber))
            {
                errors.Add(new(index, "armyNumber", $"Person {index + 1}: army number {armyNumber} is already in the list."));
            }

            if (errors.Count == before)
            {
                normalized.Add(new NormalizedRosterRow(row.Id, armyNumber, rank, name, unit, ResolveCategory(row.Category, rank)));
            }
        }

        return errors.Count == 0
            ? RosterNormalizationResult.CreateSuccess(normalized)
            : RosterNormalizationResult.Failure(errors);

        void Check(string field, string value, string label, int max)
        {
            if (value.Length == 0)
            {
                errors.Add(new(index, field, $"Person {index + 1}: enter the {label}."));
            }
            else if (value.Length > max)
            {
                errors.Add(new(index, field, $"Person {index + 1}: the {label} is longer than {max} characters."));
            }
        }
    }

    // The widths of the TrainingTrainees columns.
    private const int MaxArmyNumberLength = 32;
    private const int MaxRankLength = 128;
    private const int MaxNameLength = 256;

    private static TrainingDeleteNotificationContext CreateNotificationContext(
        DomainTraining training,
        DomainTrainingDeleteRequest request)
    {
        if (training is null)
        {
            throw new ArgumentNullException(nameof(training));
        }

        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        var counters = training.Counters;
        var officers = counters?.Officers ?? training.LegacyOfficerCount;
        var jcos = counters?.JuniorCommissionedOfficers ?? training.LegacyJcoCount;
        var ors = counters?.OtherRanks ?? training.LegacyOrCount;
        var total = counters?.Total ?? (officers + jcos + ors);

        var trainingTypeName = training.TrainingType?.Name ?? "Training";

        return new TrainingDeleteNotificationContext(
            training.Id,
            request.Id,
            trainingTypeName,
            training.StartDate,
            training.EndDate,
            training.TrainingMonth,
            training.TrainingYear,
            officers,
            jcos,
            ors,
            total,
            request.RequestedByUserId,
            request.RequestedAtUtc,
            request.Reason);
    }

    private static string NormalizeDeleteReason(string reason)
    {
        var trimmed = reason.Trim();
        return trimmed.Length > 1000 ? trimmed[..1000] : trimmed;
    }

    // The category chosen on the page wins; without one it comes from the rank, else OR.
    private static byte ResolveCategory(byte proposedCategory, string rank)
        => proposedCategory <= (byte)TrainingCategory.OtherRank
            ? proposedCategory
            : (byte)(TrainingRanks.CategoryOf(rank) ?? TrainingCategory.OtherRank);

    private static bool IsDuplicateArmyNumberViolation(DbUpdateException exception)
    {
        if (exception is null)
        {
            return false;
        }

        var message = exception.InnerException?.Message ?? exception.Message;
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        return message.Contains("IX_TrainingTrainees_TrainingId_ArmyNumber", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record NormalizedRosterRow(int? Id, string? ArmyNumber, string Rank, string Name, string UnitName, byte Category);

    private sealed record RosterNormalizationResult(
        IReadOnlyList<TrainingRosterRowError> Errors,
        List<NormalizedRosterRow> Rows)
    {
        public bool Success => Errors.Count == 0;

        public static RosterNormalizationResult CreateSuccess(List<NormalizedRosterRow> rows)
            => new(Array.Empty<TrainingRosterRowError>(), rows);

        public static RosterNormalizationResult Failure(IReadOnlyList<TrainingRosterRowError> errors)
            => new(errors, new List<NormalizedRosterRow>());
    }

    private async Task<ProjectValidationResult> ValidateProjectsAsync(
        IEnumerable<int> projectIds,
        CancellationToken cancellationToken,
        IReadOnlySet<int>? alreadyLinked = null)
    {
        var ids = projectIds?.Distinct().ToList() ?? new List<int>();
        if (ids.Count == 0)
        {
            return ProjectValidationResult.Successful(ids);
        }

        var existing = await _db.Projects
            .AsNoTracking()
            .Where(x => ids.Contains(x.Id) && !x.IsDeleted && !x.IsArchived)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        existing.AddRange(ids.Where(id => alreadyLinked?.Contains(id) == true && !existing.Contains(id)).ToList());

        if (existing.Count != ids.Count)
        {
            return ProjectValidationResult.Failure("One or more selected projects are not available.");
        }

        return ProjectValidationResult.Successful(existing);
    }

    private void UpdateProjectLinks(DomainTraining training, IReadOnlyCollection<int> desiredProjectIds)
    {
        var current = training.ProjectLinks.Select(link => link.ProjectId).ToHashSet();
        var desired = desiredProjectIds.ToHashSet();

        foreach (var link in training.ProjectLinks.Where(link => !desired.Contains(link.ProjectId)).ToList())
        {
            training.ProjectLinks.Remove(link);
            _db.TrainingProjects.Remove(link);
        }

        foreach (var projectId in desired.Where(id => !current.Contains(id)))
        {
            training.ProjectLinks.Add(new DomainTrainingProject
            {
                TrainingId = training.Id,
                ProjectId = projectId,
                AllocationShare = 0,
                RowVersion = Guid.NewGuid().ToByteArray()
            });
        }
    }

    private sealed record ProjectValidationResult(bool Success, string? ErrorMessage, IReadOnlyCollection<int> ProjectIds)
    {
        public static ProjectValidationResult Successful(IReadOnlyCollection<int> projectIds) => new(true, null, projectIds);

        public static ProjectValidationResult Failure(string message) => new(false, message, Array.Empty<int>());
    }
}

public sealed record TrainingMutationCommand(
    Guid TrainingTypeId,
    DateOnly? StartDate,
    DateOnly? EndDate,
    int? TrainingMonth,
    int? TrainingYear,
    int LegacyOfficers,
    int LegacyJcos,
    int LegacyOrs,
    string? Notes,
    IReadOnlyCollection<int> ProjectIds);

public sealed record TrainingMutationResult(
    bool IsSuccess,
    TrainingMutationFailureCode FailureCode,
    string? ErrorMessage,
    Guid? TrainingId,
    byte[]? RowVersion)
{
    public static TrainingMutationResult Success(Guid trainingId, byte[] rowVersion) => new(true, TrainingMutationFailureCode.None, null, trainingId, rowVersion);

    public static TrainingMutationResult Failure(TrainingMutationFailureCode code, string? message) => new(false, code, message, null, null);
};

/// <summary>A mistake in one row of the roster. Index counts the rows as they were sent, from 0.</summary>
public sealed record TrainingRosterRowError(int Index, string Field, string Message);

public sealed record TrainingSaveResult(
    Guid? TrainingId,
    TrainingMutationFailureCode FailureCode,
    string? ErrorMessage,
    IReadOnlyList<TrainingRosterRowError> RosterErrors)
{
    public bool IsSuccess => TrainingId.HasValue;

    public static TrainingSaveResult Success(Guid trainingId)
        => new(trainingId, TrainingMutationFailureCode.None, null, Array.Empty<TrainingRosterRowError>());

    public static TrainingSaveResult Failure(TrainingMutationFailureCode code, string? message)
        => new(null, code, message, Array.Empty<TrainingRosterRowError>());

    public static TrainingSaveResult RosterFailure(IReadOnlyList<TrainingRosterRowError> errors)
        => new(null, TrainingMutationFailureCode.InvalidRoster, null, errors);
}

public enum TrainingMutationFailureCode
{
    None = 0,
    TrainingTypeNotFound = 1,
    TrainingTypeInactive = 2,
    InvalidProjects = 3,
    TrainingNotFound = 4,
    ConcurrencyConflict = 5,
    MissingUserId = 6,
    InvalidSchedule = 7,
    InvalidLegacyCounts = 8,
    InvalidRoster = 9,
    NotSaved = 10
}
