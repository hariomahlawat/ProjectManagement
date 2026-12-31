using ProjectManagement.Services.Search;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Areas.ProjectOfficeReports.Application.Training.Dtos;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Data;
using ProjectManagement.Models;
using DomainTraining = ProjectManagement.Areas.ProjectOfficeReports.Domain.Training;

namespace ProjectManagement.Areas.ProjectOfficeReports.Application
{
    // ============================================================
    // TRAINING TRACKER READ SERVICE
    // ============================================================
    public sealed class TrainingTrackerReadService
    {
        // ------------------------------------------------------------
        // constants / ctor
        // ------------------------------------------------------------
        private readonly ApplicationDbContext _db;
        private static readonly Guid SimulatorTrainingTypeId = new("f4a9b1c7-0a3c-46da-92ff-39b861fd4c91");
        private static readonly Guid DroneTrainingTypeId = new("39f0d83c-5322-4a6d-bd1c-1b4dfbb5887b");

        public TrainingTrackerReadService(ApplicationDbContext db)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
        }

        // ============================================================
        // LOOKUP / OPTIONS
        // ============================================================
        public async Task<IReadOnlyList<TrainingTypeOption>> GetTrainingTypesAsync(
            CancellationToken cancellationToken,
            Guid? includeTypeId = null)
        {
            var types = await _db.TrainingTypes
                .AsNoTracking()
                .Where(x => x.IsActive || x.Id == includeTypeId)
                .OrderBy(x => x.DisplayOrder)
                .ThenBy(x => x.Name)
                .Select(x => new TrainingTypeOption(x.Id, x.Name, x.Id == SimulatorTrainingTypeId))
                .ToListAsync(cancellationToken);

            return types;
        }

        public async Task<IReadOnlyList<ProjectOption>> GetProjectOptionsAsync(
            IEnumerable<int>? includeProjectIds,
            CancellationToken cancellationToken)
        {
            // ------------------------------------------------------------
            // SECTION: Keep the names of linked projects that can no longer be chosen
            // (build projects, and projects archived or deleted since)
            // ------------------------------------------------------------
            var includeProjectIdSet = includeProjectIds?
                .Distinct()
                .ToHashSet() ?? new HashSet<int>();

            var projects = await _db.Projects
                .AsNoTracking()
                .Where(x => (!x.IsDeleted && !x.IsArchived && !x.IsBuild) || includeProjectIdSet.Contains(x.Id))
                .OrderBy(x => x.Name)
                .Select(x => new ProjectOption(x.Id, x.Name))
                .ToListAsync(cancellationToken);

            return projects;
        }

        public async Task<IReadOnlyList<ProjectTechnicalCategoryOption>> GetProjectTechnicalCategoryOptionsAsync(
            CancellationToken cancellationToken)
        {
            var categories = await _db.TechnicalCategories
                .AsNoTracking()
                .Select(category => new ProjectTechnicalCategoryOption(
                    category.Id,
                    category.Name,
                    category.ParentId,
                    category.IsActive))
                .ToListAsync(cancellationToken);

            return categories;
        }

        // ============================================================
        // EDITOR LOAD
        // ============================================================
        public async Task<TrainingEditorData?> GetEditorAsync(Guid id, CancellationToken cancellationToken)
        {
            var projection = await _db.Trainings
                .AsNoTracking()
                .Where(x => x.Id == id)
                .Select(x => new TrainingEditorData(
                    x.Id,
                    x.TrainingTypeId,
                    x.StartDate,
                    x.EndDate,
                    x.TrainingMonth,
                    x.TrainingYear,
                    x.LegacyOfficerCount,
                    x.LegacyJcoCount,
                    x.LegacyOrCount,
                    x.Notes,
                    x.ProjectLinks.Select(link => link.ProjectId).ToList(),
                    x.Counters != null ? x.Counters.Officers : x.LegacyOfficerCount,
                    x.Counters != null ? x.Counters.JuniorCommissionedOfficers : x.LegacyJcoCount,
                    x.Counters != null ? x.Counters.OtherRanks : x.LegacyOrCount,
                    x.Counters != null ? x.Counters.Total : x.LegacyOfficerCount + x.LegacyJcoCount + x.LegacyOrCount,
                    x.Counters != null ? x.Counters.Source : TrainingCounterSource.Legacy,
                    x.Trainees.Any(),
                    x.Trainees
                        .OrderBy(t => t.Name)
                        .ThenBy(t => t.Id)
                        .Select(t => new TrainingRosterRow
                        {
                            Id = t.Id,
                            ArmyNumber = t.ArmyNumber,
                            Rank = t.Rank,
                            Name = t.Name,
                            UnitName = t.UnitName,
                            Category = t.Category
                        })
                        .ToList(),
                    x.DeleteRequests
                        .Where(request => request.Status == TrainingDeleteRequestStatus.Pending)
                        .OrderByDescending(request => request.RequestedAtUtc)
                        .Select(request => new TrainingDeleteRequestSummary(
                            request.Id,
                            request.TrainingId,
                            request.RequestedByUserId,
                            request.RequestedByUserId,
                            request.RequestedAtUtc,
                            request.Reason,
                            request.Status,
                            request.DecidedByUserId,
                            request.DecidedAtUtc,
                            request.DecisionNotes))
                        .FirstOrDefault(),
                    x.RowVersion))
                .FirstOrDefaultAsync(cancellationToken);

            if (projection is not null)
            {
                projection = projection with { Roster = projection.Roster.Select(TidyRosterRow).ToList() };
            }

            if (projection?.PendingDeleteRequest is { } pending)
            {
                var requestedBy = await _db.Users
                    .AsNoTracking()
                    .Where(user => user.Id == pending.RequestedByUserId)
                    .Select(user => new
                    {
                        user.FullName,
                        user.UserName,
                        user.Email
                    })
                    .FirstOrDefaultAsync(cancellationToken);

                var requestedByDisplayName = requestedBy is not null
                    ? !string.IsNullOrWhiteSpace(requestedBy.FullName)
                        ? requestedBy.FullName
                        : !string.IsNullOrWhiteSpace(requestedBy.UserName)
                            ? requestedBy.UserName!
                            : !string.IsNullOrWhiteSpace(requestedBy.Email)
                                ? requestedBy.Email!
                                : pending.RequestedByUserId
                    : pending.RequestedByUserId;

                projection = projection with
                {
                    PendingDeleteRequest = pending with { RequestedByDisplayName = requestedByDisplayName }
                };
            }

            return projection;
        }

        // ============================================================
        // DETAIL LOAD
        // ============================================================
        public async Task<TrainingDetailsVm?> GetDetailsAsync(Guid id, CancellationToken cancellationToken)
        {
            var projection = await _db.Trainings
                .AsNoTracking()
                .Where(training => training.Id == id)
                .Select(training => new TrainingDetailsProjection(
                    training.Id,
                    training.TrainingType != null ? training.TrainingType.Name : string.Empty,
                    training.StartDate,
                    training.EndDate,
                    training.TrainingMonth,
                    training.TrainingYear,
                    training.LegacyOfficerCount,
                    training.LegacyJcoCount,
                    training.LegacyOrCount,
                    training.Counters != null ? training.Counters.Officers : (int?)null,
                    training.Counters != null ? training.Counters.JuniorCommissionedOfficers : (int?)null,
                    training.Counters != null ? training.Counters.OtherRanks : (int?)null,
                    training.Counters != null ? training.Counters.Total : (int?)null,
                    training.Counters != null ? training.Counters.Source : (TrainingCounterSource?)null,
                    training.Notes,
                    training.CreatedByUserId,
                    training.CreatedAtUtc,
                    training.LastModifiedByUserId,
                    training.LastModifiedAtUtc,
                    training.ProjectLinks
                        .OrderBy(link => link.Project != null ? link.Project.Name : string.Empty)
                        .Select(link => new TrainingProjectSnapshot(link.ProjectId, link.Project != null ? link.Project.Name : string.Empty))
                        .ToList(),
                    training.Trainees
                        .OrderBy(trainee => trainee.Category)
                        .ThenBy(trainee => trainee.Rank)
                        .ThenBy(trainee => trainee.Name)
                        .ThenBy(trainee => trainee.Id)
                        .Select(trainee => new TrainingRosterRow
                        {
                            Id = trainee.Id,
                            ArmyNumber = trainee.ArmyNumber,
                            Rank = trainee.Rank,
                            Name = trainee.Name,
                            UnitName = trainee.UnitName,
                            Category = trainee.Category
                        })
                        .ToList()))
                .FirstOrDefaultAsync(cancellationToken);

            if (projection is null)
            {
                return null;
            }

            var officers = projection.CounterOfficers ?? projection.LegacyOfficerCount;
            var jcos = projection.CounterJcos ?? projection.LegacyJcoCount;
            var ors = projection.CounterOrs ?? projection.LegacyOrCount;
            var total = projection.CounterTotal ?? officers + jcos + ors;
            var source = projection.CounterSource ?? TrainingCounterSource.Legacy;

            var rosterRows = projection.Roster ?? Array.Empty<TrainingRosterRow>();
            var rosterOfficers = rosterRows.Count(row => row.Category == 0);
            var rosterJcos = rosterRows.Count(row => row.Category == 1);
            var rosterOrs = rosterRows.Count - rosterOfficers - rosterJcos;

            var (periodDisplay, periodDayCount) = FormatPeriodForDetails(
                projection.StartDate,
                projection.EndDate,
                projection.TrainingMonth,
                projection.TrainingYear);

            var projects = projection.Projects
                .Where(project => !string.IsNullOrWhiteSpace(project.Name))
                .ToList();
            var projectNames = projects.Select(project => project.Name).ToList();

            var userIds = new[] { projection.CreatedByUserId, projection.LastModifiedByUserId }
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct()
                .ToArray();

            var userLookup = userIds.Length == 0
                ? new Dictionary<string, UserDisplayProjection>()
                : await _db.Users
                    .AsNoTracking()
                    .Where(user => userIds.Contains(user.Id))
                    .Select(user => new UserDisplayProjection(user.Id, user.FullName, user.UserName, user.Email))
                    .ToDictionaryAsync(user => user.Id, cancellationToken);

            var createdByDisplayName = ResolveDisplayName(userLookup, projection.CreatedByUserId) ?? "System";
            var lastModifiedByDisplayName = ResolveDisplayName(userLookup, projection.LastModifiedByUserId);

            var rosterSourceDisplay = source == TrainingCounterSource.Roster || rosterRows.Count > 0
                ? "Roster"
                : "Legacy counts";

            var roster = rosterRows
                .Select(row => new TrainingTraineeVm
                {
                    ArmyNumber = TrainingRosterText.ArmyNumber(row.ArmyNumber) ?? string.Empty,
                    Rank = TrainingRosterText.Rank(row.Rank),
                    Name = TrainingRosterText.Name(row.Name),
                    UnitName = TrainingRosterText.Unit(row.UnitName),
                    CategoryLabel = FormatTraineeCategory(row.Category)
                })
                .ToList();

            return new TrainingDetailsVm
            {
                Id = projection.Id,
                TrainingTypeName = projection.TrainingTypeName,
                StartDate = projection.StartDate ?? projection.EndDate ?? default,
                EndDate = projection.EndDate ?? projection.StartDate ?? default,
                PeriodDisplay = periodDisplay,
                PeriodDayCountDisplay = periodDayCount,
                SourceDisplay = source == TrainingCounterSource.Roster ? "Roster" : "Legacy",
                TotalTrainees = total,
                StrengthDisplay = FormatStrength(officers, jcos, ors),
                StrengthOfficers = officers,
                StrengthJcos = jcos,
                StrengthOrs = ors,
                OfficersCount = rosterOfficers,
                JcosCount = rosterJcos,
                OrsCount = rosterOrs,
                RosterSourceDisplay = rosterSourceDisplay,
                Roster = roster,
                ProjectNames = projectNames,
                Projects = projects,
                PeriodStart = projection.StartDate,
                PeriodEnd = projection.EndDate,
                TrainingMonth = projection.TrainingMonth,
                TrainingYear = projection.TrainingYear,
                DurationDays = TrainingDuration.InclusiveDays(projection.StartDate, projection.EndDate),
                IsLegacy = source == TrainingCounterSource.Legacy,
                Notes = projection.Notes ?? string.Empty,
                CreatedByDisplayName = createdByDisplayName,
                CreatedAt = projection.CreatedAtUtc,
                LastModifiedByDisplayName = lastModifiedByDisplayName,
                LastModifiedAt = projection.LastModifiedAtUtc
            };
        }

        // ============================================================
        // MAIN LIST SEARCH
        // ============================================================
        public async Task<IReadOnlyList<TrainingListItem>> SearchAsync(TrainingTrackerQuery? query, CancellationToken cancellationToken)
        {
            var trainings = BuildFilteredQuery(query);

            var projections = await trainings
                .OrderByDescending(x => x.CreatedAtUtc)
                .ThenBy(x => x.TrainingType!.Name)
                .Select(x => new TrainingListProjection(
                    x.Id,
                    x.TrainingTypeId,
                    x.TrainingType!.Name,
                    x.StartDate,
                    x.EndDate,
                    x.TrainingMonth,
                    x.TrainingYear,
                    x.LegacyOfficerCount,
                    x.LegacyJcoCount,
                    x.LegacyOrCount,
                    x.Counters != null ? x.Counters.Officers : (int?)null,
                    x.Counters != null ? x.Counters.JuniorCommissionedOfficers : (int?)null,
                    x.Counters != null ? x.Counters.OtherRanks : (int?)null,
                    x.Counters != null ? x.Counters.Total : (int?)null,
                    x.Counters != null ? x.Counters.Source : (TrainingCounterSource?)null,
                    x.Notes,
                    x.RowVersion,
                    x.ProjectLinks
                        .OrderBy(link => link.Project != null ? link.Project.Name : string.Empty)
                        .Select(link => new TrainingProjectSnapshot(link.ProjectId, link.Project != null ? link.Project.Name : string.Empty))
                        .ToList()))
                .ToListAsync(cancellationToken);

            var searchQuery = query ?? TrainingTrackerQuery.Empty;

            var filtered = projections
                .Where(item => MatchesDate(item, searchQuery.From, searchQuery.To, searchQuery.DateBasis))
                .Where(item => MatchesCategory(item, searchQuery.Category))
                .Select(item => ToListItem(item))
                .ToList();

            return filtered;
        }

        // ============================================================
        // PAGED LIST SEARCH (for the dedicated records page)
        // ============================================================
        public async Task<PagedResult<TrainingListItem>> SearchPagedAsync(
            TrainingTrackerQuery? query,
            int pageNumber,
            int pageSize,
            CancellationToken cancellationToken)
        {
            // ------------------------------------------------------------
            // resolve & page
            // ------------------------------------------------------------
            var all = await SearchAsync(query, cancellationToken);

            return await BuildPagedResultAsync(all, pageNumber, pageSize, cancellationToken);
        }

        // ============================================================
        // PAGED LIST SEARCH (using pre-fetched results)
        // ============================================================
        public Task<PagedResult<TrainingListItem>> SearchPagedAsync(
            IReadOnlyList<TrainingListItem> prefetchedResults,
            int pageNumber,
            int pageSize,
            CancellationToken cancellationToken)
        {
            return BuildPagedResultAsync(prefetchedResults, pageNumber, pageSize, cancellationToken);
        }

        public Task<PagedResult<TrainingListItem>> SearchPagedAsync(
            IReadOnlyList<TrainingListItem> prefetchedResults,
            int pageNumber,
            int pageSize,
            TrainingRegisterSort sort,
            CancellationToken cancellationToken)
        {
            return BuildPagedResultAsync(prefetchedResults, pageNumber, pageSize, cancellationToken, sort);
        }

        // ============================================================
        // PAGED LIST HELPERS
        // ============================================================
        private async Task<PagedResult<TrainingListItem>> BuildPagedResultAsync(
            IReadOnlyList<TrainingListItem> all,
            int pageNumber,
            int pageSize,
            CancellationToken cancellationToken,
            TrainingRegisterSort sort = TrainingRegisterSort.Newest)
        {
            // ------------------------------------------------------------
            // normalize paging inputs
            // ------------------------------------------------------------
            if (pageNumber < 1)
            {
                pageNumber = 1;
            }

            if (pageSize < 1)
            {
                pageSize = 20;
            }

            // ------------------------------------------------------------
            // ordering
            // ------------------------------------------------------------
            var ordered = OrderForRegister(all, sort);

            var total = ordered.Count;
            var skip = (pageNumber - 1) * pageSize;
            var items = ordered
                .Skip(skip)
                .Take(pageSize)
                .ToList();

            // ------------------------------------------------------------
            // units (page slice only)
            // ------------------------------------------------------------
            if (items.Count > 0)
            {
                var unitLookup = await LoadTrainingUnitsAsync(items.Select(item => item.Id).ToArray(), cancellationToken);

                items = items
                    .Select(item =>
                    {
                        var units = unitLookup.TryGetValue(item.Id, out var unitNames)
                            ? unitNames
                            : Array.Empty<string>();

                        return item with
                        {
                            Units = units,
                            UnitDisplay = BuildUnitDisplay(units)
                        };
                    })
                    .ToList();
            }

            return new PagedResult<TrainingListItem>(items, total, pageNumber, pageSize);
        }

        // Register order. Dates use EffectiveDate, so month-only trainings sort with the rest;
        // trainings with no date at all come last in date order.
        public static List<TrainingListItem> OrderForRegister(IEnumerable<TrainingListItem> items, TrainingRegisterSort sort)
        {
            var newestFirst = items
                .OrderByDescending(r => r.EffectiveDate.HasValue)
                .ThenByDescending(r => r.EffectiveDate)
                .ThenByDescending(r => r.CounterTotal);

            return sort switch
            {
                TrainingRegisterSort.Oldest => items
                    .OrderByDescending(r => r.EffectiveDate.HasValue)
                    .ThenBy(r => r.EffectiveDate)
                    .ThenByDescending(r => r.CounterTotal)
                    .ToList(),
                TrainingRegisterSort.Largest => newestFirst
                    .OrderByDescending(r => r.CounterTotal)
                    .ToList(),
                TrainingRegisterSort.Type => newestFirst
                    .OrderBy(r => r.TrainingTypeName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList(),
                _ => newestFirst.ToList()
            };
        }

        // ============================================================
        // TECHNICAL CATEGORY CARDS (same figures as the KPI build, any query)
        // ============================================================
        public async Task<IReadOnlyList<TrainingKpiByTechnicalCategoryDto>> GetTechnicalCategoryKpisAsync(
            TrainingTrackerQuery? query,
            CancellationToken cancellationToken)
        {
            var filtered = await GetFilteredTrainingsAsync(query, cancellationToken);
            var trainingIds = filtered.Select(item => item.Id).ToArray();

            return trainingIds.Length == 0
                ? Array.Empty<TrainingKpiByTechnicalCategoryDto>()
                : await BuildTechnicalCategoryKpisAsync(trainingIds, cancellationToken);
        }

        /// <summary>The matching trainings that no technical category counts: no linked project, or none with a category.</summary>
        public async Task<TrainingKpiByTechnicalCategoryDto?> GetWithoutTechnicalCategoryAsync(
            TrainingTrackerQuery? query,
            CancellationToken cancellationToken)
            => await BuildWithoutTechnicalCategoryAsync(await GetFilteredTrainingsAsync(query, cancellationToken), cancellationToken);

        private async Task<TrainingKpiByTechnicalCategoryDto?> BuildWithoutTechnicalCategoryAsync(
            IReadOnlyCollection<TrainingListItem> filtered,
            CancellationToken cancellationToken)
        {
            var counted = (await _db.TrainingProjects.AsNoTracking()
                    .Where(link => link.Project != null && link.Project.TechnicalCategoryId.HasValue)
                    .Select(link => link.TrainingId)
                    .Distinct()
                    .ToListAsync(cancellationToken))
                .ToHashSet();
            var rest = filtered.Where(item => !counted.Contains(item.Id)).ToList();
            return rest.Count == 0
                ? null
                : new TrainingKpiByTechnicalCategoryDto(
                    0,
                    "No category",
                    Trainings: rest.Count,
                    Trainees: rest.Sum(item => item.CounterTotal),
                    Officers: rest.Sum(item => item.CounterOfficers),
                    Jcos: rest.Sum(item => item.CounterJcos),
                    Ors: rest.Sum(item => item.CounterOrs));
        }

        // ============================================================
        // KPI BUILD
        // ============================================================
        public async Task<TrainingKpiDto> GetKpisAsync(TrainingTrackerQuery? query, CancellationToken cancellationToken)
        {
            var filtered = await GetFilteredTrainingsAsync(query, cancellationToken);

            // top-level totals
            var totalTrainings = filtered.Count;
            var totalTrainees = filtered.Sum(item => item.CounterTotal);

            // KPI by type (Simulator / Drone / etc.) — we keep using defaults for strength
            var byType = filtered
                .GroupBy(item => new { item.TrainingTypeId, item.TrainingTypeName })
                .Select(group => new TrainingKpiByTypeDto(
                    group.Key.TrainingTypeId,
                    group.Key.TrainingTypeName,
                    group.Count(),
                    group.Sum(item => item.CounterTotal),
                    group.Sum(item => item.CounterOfficers),
                    group.Sum(item => item.CounterJcos),
                    group.Sum(item => item.CounterOrs)))
                .OrderByDescending(entry => entry.Trainees)
                .ThenBy(entry => entry.TypeName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // technical category KPIs (this is what powers the cards you circled)
            var trainingIds = filtered.Select(item => item.Id).ToArray();

            var byTechnicalCategory = trainingIds.Length == 0
                ? Array.Empty<TrainingKpiByTechnicalCategoryDto>()
                : await BuildTechnicalCategoryKpisAsync(trainingIds, cancellationToken);

            // training year buckets for chart — now with trainee counts per simulator/drone
            var byTrainingYear = BuildTrainingYearBuckets(filtered);

            return new TrainingKpiDto
            {
                TotalTrainings = totalTrainings,
                TotalTrainees = totalTrainees,
                ByType = byType,
                ByTechnicalCategory = byTechnicalCategory,
                WithoutTechnicalCategory = await BuildWithoutTechnicalCategoryAsync(filtered, cancellationToken),
                ByTrainingYear = byTrainingYear
            };
        }

        // ============================================================
        // PROJECT BREAKDOWN (TECHNICAL CATEGORY)
        // ============================================================
        public async Task<IReadOnlyList<TechnicalCategoryProjectBreakdownDto>> GetProjectBreakdownForTechnicalCategoryAsync(
            TrainingTrackerQuery? query,
            int technicalCategoryId,
            CancellationToken cancellationToken)
        {
            // --------------------------------------------------------
            // enforce technical category in the filtered query
            // --------------------------------------------------------
            var effectiveQuery = BuildQueryWithTechnicalCategory(query, technicalCategoryId);
            var filtered = await GetFilteredTrainingsAsync(effectiveQuery, cancellationToken);

            var trainingIds = filtered.Select(item => item.Id).ToArray();
            if (trainingIds.Length == 0)
            {
                return Array.Empty<TechnicalCategoryProjectBreakdownDto>();
            }

            // --------------------------------------------------------
            // load project links for the technical category
            // --------------------------------------------------------
            var projectRows = await _db.TrainingProjects
                .AsNoTracking()
                .Where(link => trainingIds.Contains(link.TrainingId))
                .Where(link => link.Project != null && link.Project.TechnicalCategoryId == technicalCategoryId)
                .Select(link => new
                {
                    link.TrainingId,
                    link.ProjectId,
                    ProjectName = link.Project!.Name
                })
                .ToListAsync(cancellationToken);

            if (projectRows.Count == 0)
            {
                return Array.Empty<TechnicalCategoryProjectBreakdownDto>();
            }

            // --------------------------------------------------------
            // aggregate per project (distinct training sessions)
            // --------------------------------------------------------
            var aggregated = projectRows
                .GroupBy(row => new { row.ProjectId, row.ProjectName })
                .Select(group => new TechnicalCategoryProjectBreakdownDto(
                    group.Key.ProjectId,
                    group.Key.ProjectName,
                    group.Select(row => row.TrainingId).Distinct().Count()))
                .OrderByDescending(row => row.TrainingSessions)
                .ThenBy(row => row.ProjectName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return aggregated;
        }

        // ============================================================
        // PENDING DELETE REQUESTS
        // ============================================================
        public async Task<IReadOnlyList<TrainingDeleteRequestDto>> GetPendingDeleteRequestsAsync(
            CancellationToken cancellationToken)
        {
            var requests = await _db.TrainingDeleteRequests
                .AsNoTracking()
                .Where(request => request.Status == TrainingDeleteRequestStatus.Pending)
                .OrderByDescending(request => request.RequestedAtUtc)
                .Select(request => new TrainingDeleteRequestProjection(
                    request.Id,
                    request.TrainingId,
                    request.Training!.TrainingType!.Name,
                    request.Training.StartDate,
                    request.Training.EndDate,
                    request.Training.TrainingMonth,
                    request.Training.TrainingYear,
                    request.Training.Counters != null ? (int?)request.Training.Counters.Total : null,
                    request.Training.LegacyOfficerCount,
                    request.Training.LegacyJcoCount,
                    request.Training.LegacyOrCount,
                    request.RequestedByUserId,
                    request.RequestedAtUtc,
                    request.Reason))
                .ToListAsync(cancellationToken);

            if (requests.Count == 0)
            {
                return Array.Empty<TrainingDeleteRequestDto>();
            }

            var requestedByIds = requests
                .Select(request => request.RequestedByUserId)
                .Where(userId => !string.IsNullOrWhiteSpace(userId))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var userDisplayNames = requestedByIds.Length == 0
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : (await _db.Users
                    .AsNoTracking()
                    .Where(user => requestedByIds.Contains(user.Id))
                    .Select(user => new { user.Id, user.FullName, user.UserName })
                    .ToListAsync(cancellationToken))
                    .ToDictionary(
                        user => user.Id,
                        user => string.IsNullOrWhiteSpace(user.FullName)
                            ? (string.IsNullOrWhiteSpace(user.UserName) ? user.Id : user.UserName!)
                            : user.FullName,
                        StringComparer.OrdinalIgnoreCase);

            var result = requests
                .Select(request =>
                {
                    var total = request.CounterTotal ?? (request.LegacyOfficerCount + request.LegacyJcoCount + request.LegacyOrCount);
                    var period = FormatPeriod(
                        request.StartDate,
                        request.EndDate,
                        request.TrainingMonth,
                        request.TrainingYear);
                    var displayName = userDisplayNames.TryGetValue(request.RequestedByUserId, out var name)
                        ? name
                        : request.RequestedByUserId;

                    return new TrainingDeleteRequestDto
                    {
                        Id = request.Id,
                        TrainingId = request.TrainingId,
                        TrainingTypeName = request.TrainingTypeName,
                        Period = period,
                        TotalTrainees = total,
                        RequestedByUserId = request.RequestedByUserId,
                        RequestedByDisplayName = displayName,
                        RequestedAtUtc = request.RequestedAtUtc,
                        Reason = request.Reason
                    };
                })
                .ToList();

            return result;
        }

        // ============================================================
        // EXPORT
        // ============================================================
        public async Task<TrainingExportDataset> ExportAsync(
            TrainingTrackerQuery? query,
            bool includeRoster,
            TrainingCategory? rosterCategory,
            CancellationToken cancellationToken)
        {
            var rows = (await SearchAsync(query, cancellationToken))
                .OrderByDescending(GetExportSortDate)
                .ThenBy(item => item.TrainingTypeName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Id)
                .ToList();

            var summaries = rows
                .Select(item =>
                {
                    var durationDays = item.DurationDays;

                    var trainingYearLabel = TryGetTrainingYearStart(item, out var startYear)
                        ? FormatTrainingYearLabel(startYear)
                        : string.Empty;

                    return new TrainingExportRow(
                        item.Id,
                        item.TrainingTypeId,
                        item.TrainingTypeName,
                        item.StartDate,
                        item.EndDate,
                        durationDays,
                        trainingYearLabel,
                        FormatPeriod(item),
                        item.CounterOfficers,
                        item.CounterJcos,
                        item.CounterOrs,
                        item.CounterTotal,
                        item.CounterSource,
                        item.ProjectNames,
                        item.Notes);
                })
                .ToList();

            if (summaries.Count == 0)
            {
                return TrainingExportDataset.Empty;
            }

            var trainingIds = summaries.Select(summary => summary.Id).ToArray();
            var projectRows = await LoadExportProjectsAsync(trainingIds, cancellationToken);

            var rosterLookup = includeRoster
                ? await LoadRosterAsync(trainingIds, rosterCategory, cancellationToken)
                : new Dictionary<Guid, IReadOnlyList<TrainingRosterRow>>();

            var details = summaries
                .Select(summary => new TrainingExportDetail(
                    summary,
                    rosterLookup.TryGetValue(summary.Id, out var trainees)
                        ? trainees
                        : Array.Empty<TrainingRosterRow>()))
                .ToList();

            return new TrainingExportDataset(details, projectRows);
        }

        private async Task<IReadOnlyList<TrainingProjectExportRow>> LoadExportProjectsAsync(
            Guid[] trainingIds,
            CancellationToken cancellationToken)
        {
            if (trainingIds.Length == 0)
            {
                return Array.Empty<TrainingProjectExportRow>();
            }

            var rows = await _db.TrainingProjects
                .AsNoTracking()
                .Where(link => trainingIds.Contains(link.TrainingId))
                .Where(link => link.Project != null)
                .OrderBy(link => link.TrainingId)
                .ThenBy(link => link.Project!.Name)
                .Select(link => new
                {
                    link.TrainingId,
                    link.ProjectId,
                    ProjectName = link.Project!.Name,
                    TechnicalCategoryName = link.Project.TechnicalCategory != null
                        ? link.Project.TechnicalCategory.Name
                        : string.Empty,
                    link.Project.LifecycleStatus
                })
                .ToListAsync(cancellationToken);

            return rows
                .Select(row => new TrainingProjectExportRow(
                    row.TrainingId,
                    row.ProjectId,
                    row.ProjectName,
                    row.TechnicalCategoryName,
                    FormatProjectLifecycleStatus(row.LifecycleStatus)))
                .ToList();
        }

        // The workbook uses the same filing date as the register; undated trainings sort last.
        private static DateOnly GetExportSortDate(TrainingListItem item)
            => item.EffectiveDate ?? DateOnly.MinValue;

        private static string FormatProjectLifecycleStatus(ProjectLifecycleStatus status)
            => status switch
            {
                ProjectLifecycleStatus.Active => "Ongoing",
                ProjectLifecycleStatus.Completed => "Completed",
                ProjectLifecycleStatus.Cancelled => "Cancelled",
                _ => status.ToString()
            };

        // ============================================================
        // HELPER: load roster
        // ============================================================
        private async Task<Dictionary<Guid, IReadOnlyList<TrainingRosterRow>>> LoadRosterAsync(
            Guid[] trainingIds,
            TrainingCategory? category,
            CancellationToken cancellationToken)
        {
            if (trainingIds.Length == 0)
            {
                return new Dictionary<Guid, IReadOnlyList<TrainingRosterRow>>();
            }

            var rosterQuery = _db.TrainingTrainees
                .AsNoTracking()
                .Where(trainee => trainingIds.Contains(trainee.TrainingId));

            if (category.HasValue)
            {
                var categoryValue = (byte)category.Value;
                rosterQuery = rosterQuery.Where(trainee => trainee.Category == categoryValue);
            }

            var rosterRows = await rosterQuery
                .OrderBy(trainee => trainee.TrainingId)
                .ThenBy(trainee => trainee.Category)
                .ThenBy(trainee => trainee.Rank)
                .ThenBy(trainee => trainee.Name)
                .ThenBy(trainee => trainee.Id)
                .Select(trainee => new
                {
                    trainee.TrainingId,
                    Row = new TrainingRosterRow
                    {
                        Id = trainee.Id,
                        ArmyNumber = trainee.ArmyNumber,
                        Rank = trainee.Rank,
                        Name = trainee.Name,
                        UnitName = trainee.UnitName,
                        Category = trainee.Category
                    }
                })
                .ToListAsync(cancellationToken);

            return rosterRows
                .GroupBy(entry => entry.TrainingId)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<TrainingRosterRow>)group.Select(entry => TidyRosterRow(entry.Row)).ToList());
        }

        // Roster text as stored after tidying (TrainingRosterText), so older rows read the same as new ones.
        private static TrainingRosterRow TidyRosterRow(TrainingRosterRow row) => new()
        {
            Id = row.Id,
            ArmyNumber = TrainingRosterText.ArmyNumber(row.ArmyNumber),
            Rank = TrainingRosterText.Rank(row.Rank),
            Name = TrainingRosterText.Name(row.Name),
            UnitName = TrainingRosterText.Unit(row.UnitName),
            Category = row.Category
        };

        // ============================================================
        // FIXED: TECHNICAL CATEGORY KPIs WITH STRENGTH
        // ============================================================
        private async Task<IReadOnlyList<TrainingKpiByTechnicalCategoryDto>> BuildTechnicalCategoryKpisAsync(
            Guid[] trainingIds,
            CancellationToken cancellationToken)
        {
            // load links + the strength on the linked training
            var perTrainingCategory = await _db.TrainingProjects
                .AsNoTracking()
                .Where(link => trainingIds.Contains(link.TrainingId))
                .Where(link => link.Project != null && link.Project.TechnicalCategoryId.HasValue)
                .Select(link => new
                {
                    link.TrainingId,
                    CategoryId = link.Project!.TechnicalCategoryId!.Value,
                    CategoryName = link.Project.TechnicalCategory!.Name,
                    // training strength (either counters or legacy)
                    Counters = link.Training!.Counters,
                    link.Training.LegacyOfficerCount,
                    link.Training.LegacyJcoCount,
                    link.Training.LegacyOrCount
                })
                .ToListAsync(cancellationToken);

            if (perTrainingCategory.Count == 0)
            {
                return Array.Empty<TrainingKpiByTechnicalCategoryDto>();
            }

            // first: normalise each row to 1 training+1 category with real strength
            var normalised = perTrainingCategory
                .GroupBy(entry => new { entry.TrainingId, entry.CategoryId, entry.CategoryName })
                .Select(group =>
                {
                    var sample = group.First();

                    var officers = sample.Counters?.Officers ?? sample.LegacyOfficerCount;
                    var jcos = sample.Counters?.JuniorCommissionedOfficers ?? sample.LegacyJcoCount;
                    var ors = sample.Counters?.OtherRanks ?? sample.LegacyOrCount;
                    var total = sample.Counters?.Total ?? (officers + jcos + ors);

                    return new
                    {
                        group.Key.TrainingId,
                        group.Key.CategoryId,
                        group.Key.CategoryName,
                        Officers = officers,
                        Jcos = jcos,
                        Ors = ors,
                        Total = total
                    };
                })
                .ToList();

            // now group by category and aggregate
            var aggregated = normalised
                .GroupBy(x => new { x.CategoryId, x.CategoryName })
                .Select(g => new TrainingKpiByTechnicalCategoryDto(
                    g.Key.CategoryId,
                    g.Key.CategoryName,
                    Trainings: g.Count(),                    // # of trainings in that category
                    Trainees: g.Sum(x => x.Total),          // total people
                    Officers: g.Sum(x => x.Officers),
                    Jcos: g.Sum(x => x.Jcos),
                    Ors: g.Sum(x => x.Ors)
                ))
                .OrderByDescending(x => x.Trainees)
                .ThenBy(x => x.TechnicalCategoryName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return aggregated;
        }

        // ============================================================
        // FIXED: TRAINING YEAR BUCKETS WITH TRAINEE COUNTS PER TYPE
        // ============================================================
        private static IReadOnlyList<TrainingYearBucketDto> BuildTrainingYearBuckets(IEnumerable<TrainingListItem> trainings)
        {
            var candidates = new List<(TrainingListItem Item, int StartYear)>();

            foreach (var training in trainings)
            {
                if (TryGetTrainingYearStart(training, out var startYear))
                {
                    candidates.Add((training, startYear));
                }
            }

            if (candidates.Count == 0)
            {
                return Array.Empty<TrainingYearBucketDto>();
            }

            var buckets = candidates
                .GroupBy(entry => entry.StartYear)
                .OrderBy(group => group.Key)
                .Select(group =>
                {
                    // trainee counts per type (not just count of trainings)
                    var simulatorTrainees = group
                        .Where(entry => entry.Item.TrainingTypeId == SimulatorTrainingTypeId)
                        .Sum(entry => entry.Item.CounterTotal);

                    var droneTrainees = group
                        .Where(entry => entry.Item.TrainingTypeId == DroneTrainingTypeId)
                        .Sum(entry => entry.Item.CounterTotal);

                    var totalTrainings = group.Count();
                    var totalTrainees = group.Sum(entry => entry.Item.CounterTotal);

                    return new TrainingYearBucketDto(
                        TrainingYearLabel: FormatTrainingYearLabel(group.Key),
                        SimulatorTrainings: simulatorTrainees, // JS will read this as trainees now
                        DroneTrainings: droneTrainees,
                        TotalTrainings: totalTrainings,
                        TotalTrainees: totalTrainees);
                })
                .ToList();

            return buckets;
        }

        // ============================================================
        // QUERY BUILD + FILTERS
        // ============================================================
        private IQueryable<DomainTraining> BuildFilteredQuery(TrainingTrackerQuery? query)
        {
            query ??= TrainingTrackerQuery.Empty;

            var trainings = _db.Trainings.AsNoTracking();

            if (query.TrainingTypeIds.Count > 0)
            {
                trainings = trainings.Where(x => query.TrainingTypeIds.Contains(x.TrainingTypeId));
            }

            if (query.ProjectId.HasValue)
            {
                var projectId = query.ProjectId.Value;
                trainings = trainings.Where(x => x.ProjectLinks.Any(link => link.ProjectId == projectId));
            }

            if (query.ProjectTechnicalCategoryId.HasValue)
            {
                var technicalCategoryId = query.ProjectTechnicalCategoryId.Value;
                trainings = trainings.Where(x => x.ProjectLinks.Any(link =>
                    link.Project != null && link.Project.TechnicalCategoryId == technicalCategoryId));
            }

            // One search box: linked project names, units and trainees (name or army number) on the
            // roster, notes, and the training type. Every word must be in the same one of them, in any
            // order and any case, so "12 med regt" finds that unit and not a 12 in someone's number.
            var words = (query.Search ?? string.Empty).Split(
                (char[]?)null, 10, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length > 0 && _db.Database.IsNpgsql())
            {
                var patterns = words.Select(SearchLikePattern.Contains).ToArray();
                trainings = trainings.Where(x =>
                    patterns.All(p => EF.Functions.ILike(x.Notes ?? string.Empty, p)) ||
                    patterns.All(p => EF.Functions.ILike(x.TrainingType!.Name, p)) ||
                    x.ProjectLinks.Any(link => link.Project != null && patterns.All(p => EF.Functions.ILike(link.Project.Name, p))) ||
                    x.Trainees.Any(trainee =>
                        patterns.All(p => EF.Functions.ILike(trainee.UnitName, p)) ||
                        patterns.All(p => EF.Functions.ILike(trainee.Name, p)) ||
                        patterns.All(p => EF.Functions.ILike(trainee.ArmyNumber ?? string.Empty, p))));
            }
            else if (words.Length > 0)
            {
                // Same rule for the in-memory databases of the tests, which cannot translate the query above.
                bool Matches(string? text) => text is not null && words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
                var found = trainings
                    .Select(x => new
                    {
                        x.Id,
                        x.Notes,
                        Type = x.TrainingType!.Name,
                        Projects = x.ProjectLinks.Where(link => link.Project != null).Select(link => link.Project!.Name).ToList(),
                        Trainees = x.Trainees.Select(trainee => new { trainee.UnitName, trainee.Name, trainee.ArmyNumber }).ToList()
                    })
                    .AsEnumerable()
                    .Where(x => Matches(x.Notes) || Matches(x.Type) || x.Projects.Any(Matches)
                        || x.Trainees.Any(trainee => Matches(trainee.UnitName) || Matches(trainee.Name) || Matches(trainee.ArmyNumber)))
                    .Select(x => x.Id)
                    .ToList();
                trainings = trainings.Where(x => found.Contains(x.Id));
            }

            return trainings;
        }

        // ============================================================
        // FILTERED PROJECTIONS (shared for KPI + breakdown)
        // ============================================================
        private async Task<List<TrainingListItem>> GetFilteredTrainingsAsync(
            TrainingTrackerQuery? query,
            CancellationToken cancellationToken)
        {
            var trainings = BuildFilteredQuery(query);

            var projections = await trainings
                .Select(x => new TrainingListProjection(
                    x.Id,
                    x.TrainingTypeId,
                    x.TrainingType!.Name,
                    x.StartDate,
                    x.EndDate,
                    x.TrainingMonth,
                    x.TrainingYear,
                    x.LegacyOfficerCount,
                    x.LegacyJcoCount,
                    x.LegacyOrCount,
                    x.Counters != null ? x.Counters.Officers : (int?)null,
                    x.Counters != null ? x.Counters.JuniorCommissionedOfficers : (int?)null,
                    x.Counters != null ? x.Counters.OtherRanks : (int?)null,
                    x.Counters != null ? x.Counters.Total : (int?)null,
                    x.Counters != null ? x.Counters.Source : (TrainingCounterSource?)null,
                    x.Notes,
                    x.RowVersion,
                    x.ProjectLinks
                        .OrderBy(link => link.Project != null ? link.Project.Name : string.Empty)
                        .Select(link => new TrainingProjectSnapshot(link.ProjectId, link.Project != null ? link.Project.Name : string.Empty))
                        .ToList()))
                .ToListAsync(cancellationToken);

            var filtered = projections
                .Where(item => MatchesDate(item, query?.From, query?.To, query?.DateBasis ?? TrainingDateBasis.Overlap))
                .Where(item => MatchesCategory(item, query?.Category))
                .Select(ToListItem)
                .ToList();

            return filtered;
        }

        private static TrainingTrackerQuery BuildQueryWithTechnicalCategory(
            TrainingTrackerQuery? query,
            int technicalCategoryId)
        {
            var effectiveQuery = new TrainingTrackerQuery
            {
                ProjectTechnicalCategoryId = technicalCategoryId,
                Category = query?.Category,
                From = query?.From,
                To = query?.To,
                DateBasis = query?.DateBasis ?? TrainingDateBasis.Overlap,
                Search = query?.Search
            };

            if (query is not null)
            {
                foreach (var trainingTypeId in query.TrainingTypeIds)
                {
                    effectiveQuery.TrainingTypeIds.Add(trainingTypeId);
                }
            }

            return effectiveQuery;
        }

        // ============================================================
        // MATCH HELPERS
        // ============================================================
        private static bool MatchesDate(TrainingListProjection projection, DateOnly? from, DateOnly? to, TrainingDateBasis basis)
        {
            if (!from.HasValue && !to.HasValue)
            {
                return true;
            }

            if (basis == TrainingDateBasis.Reference)
            {
                // The one date the Dashboard and Command desk count a training on.
                var reference = GetDateRange(projection).Start;
                return reference.HasValue
                    && (!from.HasValue || reference.Value >= from.Value)
                    && (!to.HasValue || reference.Value <= to.Value);
            }

            var range = GetDateRange(projection);

            if (from.HasValue && range.End.HasValue && range.End.Value < from.Value)
            {
                return false;
            }

            if (to.HasValue && range.Start.HasValue && range.Start.Value > to.Value)
            {
                return false;
            }

            if (from.HasValue && !range.End.HasValue)
            {
                return false;
            }

            if (to.HasValue && !range.Start.HasValue)
            {
                return false;
            }

            return true;
        }

        private static bool MatchesCategory(TrainingListProjection projection, TrainingCategory? category)
        {
            if (!category.HasValue)
            {
                return true;
            }

            var officers = projection.CounterOfficers ?? projection.LegacyOfficerCount;
            var jcos = projection.CounterJcos ?? projection.LegacyJcoCount;
            var ors = projection.CounterOrs ?? projection.LegacyOrCount;

            return category.Value switch
            {
                TrainingCategory.Officer => officers > 0,
                TrainingCategory.JuniorCommissionedOfficer => jcos > 0,
                TrainingCategory.OtherRank => ors > 0,
                _ => true
            };
        }

        private static TrainingDateRange GetDateRange(TrainingListProjection projection)
        {
            if (projection.StartDate.HasValue || projection.EndDate.HasValue)
            {
                var start = projection.StartDate ?? projection.EndDate;
                var end = projection.EndDate ?? projection.StartDate ?? start;
                return new TrainingDateRange(start, end);
            }

            if (projection.TrainingYear.HasValue && projection.TrainingMonth.HasValue
                && projection.TrainingMonth.Value is >= 1 and <= 12
                && projection.TrainingYear.Value is >= 1 and <= 9999)
            {
                var start = new DateOnly(projection.TrainingYear.Value, projection.TrainingMonth.Value, 1);
                var end = start.AddMonths(1).AddDays(-1);
                return new TrainingDateRange(start, end);
            }

            return new TrainingDateRange(null, null);
        }

        // ============================================================
        // MAPPERS / FORMATTERS
        // ============================================================
        private static TrainingListItem ToListItem(TrainingListProjection projection)
        {
            var officers = projection.CounterOfficers ?? projection.LegacyOfficerCount;
            var jcos = projection.CounterJcos ?? projection.LegacyJcoCount;
            var ors = projection.CounterOrs ?? projection.LegacyOrCount;
            var total = projection.CounterTotal ?? (officers + jcos + ors);
            var source = projection.CounterSource ?? TrainingCounterSource.Legacy;

            return new TrainingListItem(
                projection.Id,
                projection.TrainingTypeId,
                projection.TrainingTypeName,
                projection.StartDate,
                projection.EndDate,
                projection.TrainingMonth,
                projection.TrainingYear,
                officers,
                jcos,
                ors,
                total,
                source,
                projection.Notes,
                projection.Projects,
                projection.RowVersion,
                Array.Empty<string>(),
                NoUnitsDisplay);
        }

        private static string FormatStrength(int officers, int jcos, int ors)
            => string.Format(CultureInfo.CurrentCulture, "{0:N0} – {1:N0} – {2:N0}", officers, jcos, ors);

        private static string FormatTraineeCategory(byte category)
            => category switch
            {
                0 => "Officer",
                1 => "JCO",
                _ => "OR"
            };

        private static (string Period, string DayCount) FormatPeriodForDetails(
            DateOnly? startDate,
            DateOnly? endDate,
            int? trainingMonth,
            int? trainingYear)
        {
            if (startDate.HasValue || endDate.HasValue)
            {
                var normalizedEnd = endDate ?? startDate;

                var start = startDate?.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture) ?? "(not set)";
                var end = endDate?.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture) ?? start;
                var period = start == end ? start : string.Concat(start, " – ", end);

                if (startDate.HasValue && normalizedEnd.HasValue)
                {
                    var dayCount = normalizedEnd.Value.DayNumber - startDate.Value.DayNumber + 1;
                    var dayCountText = FormatDayCount(dayCount);
                    return (period, string.Concat("(", dayCountText, ")"));
                }

                return (period, string.Empty);
            }

            if (trainingYear.HasValue && trainingMonth.HasValue)
            {
                var monthName = CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(trainingMonth.Value);
                return (string.Concat(monthName, " ", trainingYear.Value), string.Empty);
            }

            return ("(unspecified)", string.Empty);
        }

        private static string? ResolveDisplayName(
            IReadOnlyDictionary<string, UserDisplayProjection> userLookup,
            string? userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                return null;
            }

            if (!userLookup.TryGetValue(userId, out var user))
            {
                return userId;
            }

            if (!string.IsNullOrWhiteSpace(user.FullName))
            {
                return user.FullName;
            }

            if (!string.IsNullOrWhiteSpace(user.UserName))
            {
                return user.UserName;
            }

            if (!string.IsNullOrWhiteSpace(user.Email))
            {
                return user.Email;
            }

            return userId;
        }

        private static bool TryGetTrainingYearStart(TrainingListItem item, out int startYear)
        {
            if (item.StartDate.HasValue)
            {
                startYear = GetTrainingYearStartYear(item.StartDate.Value);
                return true;
            }

            if (item.EndDate.HasValue)
            {
                startYear = GetTrainingYearStartYear(item.EndDate.Value);
                return true;
            }

            if (item.TrainingYear.HasValue && item.TrainingMonth.HasValue
                && item.TrainingMonth.Value is >= 1 and <= 12
                && item.TrainingYear.Value is >= 1 and <= 9999)
            {
                var reference = new DateOnly(item.TrainingYear.Value, item.TrainingMonth.Value, 1);
                startYear = GetTrainingYearStartYear(reference);
                return true;
            }

            startYear = default;
            return false;
        }

        private static int GetTrainingYearStartYear(DateOnly date) => TrainingReach.TrainingYearStartOf(date);

        private static string FormatTrainingYearLabel(int startYear) => TrainingReach.TrainingYearLabel(startYear);

        // ============================================================
        // UNIT HELPERS
        // ============================================================
        private static readonly string NoUnitsDisplay = "—";

        private static string BuildUnitDisplay(IReadOnlyList<string> units)
        {
            if (units.Count == 0)
            {
                return NoUnitsDisplay;
            }

            return units[0];
        }

        private async Task<Dictionary<Guid, IReadOnlyList<string>>> LoadTrainingUnitsAsync(
            Guid[] trainingIds,
            CancellationToken cancellationToken)
        {
            if (trainingIds.Length == 0)
            {
                return new Dictionary<Guid, IReadOnlyList<string>>();
            }

            var rows = await _db.TrainingTrainees
                .AsNoTracking()
                .Where(trainee => trainingIds.Contains(trainee.TrainingId)
                    && trainee.UnitName != null
                    && trainee.UnitName != string.Empty)
                .Select(trainee => new { trainee.TrainingId, UnitName = trainee.UnitName! })
                .ToListAsync(cancellationToken);

            return rows
                .GroupBy(row => row.TrainingId)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<string>)group
                        .Select(row => row.UnitName)
                        .Where(unitName => !string.IsNullOrWhiteSpace(unitName))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(unitName => unitName, StringComparer.OrdinalIgnoreCase)
                        .ToList());
        }

        private static string FormatPeriod(TrainingListItem item)
            => FormatPeriod(item.StartDate, item.EndDate, item.TrainingMonth, item.TrainingYear);

        private static string FormatPeriod(DateOnly? startDate, DateOnly? endDate, int? trainingMonth, int? trainingYear)
        {
            if (startDate.HasValue || endDate.HasValue)
            {
                var normalizedStart = startDate ?? endDate;
                var normalizedEnd = endDate ?? startDate ?? normalizedStart;
                var start = normalizedStart?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "(not set)";
                var end = normalizedEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? start;
                var period = start == end ? start : $"{start} – {end}";

                if (startDate.HasValue && normalizedEnd.HasValue)
                {
                    var dayCount = normalizedEnd.Value.DayNumber - startDate.Value.DayNumber + 1;
                    var dayCountText = FormatDayCount(dayCount);
                    return string.Concat(period, " (", dayCountText, ")");
                }

                return period;
            }

            if (trainingYear.HasValue && trainingMonth.HasValue)
            {
                var monthName = CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(trainingMonth.Value);
                return $"{monthName} {trainingYear.Value}";
            }

            return "(unspecified)";
        }

        private static string FormatDayCount(int dayCount)
        {
            if (dayCount <= 1)
            {
                return "1 day";
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "{0} days",
                dayCount);
        }

        // ============================================================
        // INTERNAL RECORDS
        // ============================================================
        private sealed record TrainingDetailsProjection(
            Guid Id,
            string TrainingTypeName,
            DateOnly? StartDate,
            DateOnly? EndDate,
            int? TrainingMonth,
            int? TrainingYear,
            int LegacyOfficerCount,
            int LegacyJcoCount,
            int LegacyOrCount,
            int? CounterOfficers,
            int? CounterJcos,
            int? CounterOrs,
            int? CounterTotal,
            TrainingCounterSource? CounterSource,
            string? Notes,
            string CreatedByUserId,
            DateTimeOffset CreatedAtUtc,
            string? LastModifiedByUserId,
            DateTimeOffset? LastModifiedAtUtc,
            IReadOnlyList<TrainingProjectSnapshot> Projects,
            IReadOnlyList<TrainingRosterRow> Roster);

        private sealed record TrainingDeleteRequestProjection(
            Guid Id,
            Guid TrainingId,
            string TrainingTypeName,
            DateOnly? StartDate,
            DateOnly? EndDate,
            int? TrainingMonth,
            int? TrainingYear,
            int? CounterTotal,
            int LegacyOfficerCount,
            int LegacyJcoCount,
            int LegacyOrCount,
            string RequestedByUserId,
            DateTimeOffset RequestedAtUtc,
            string Reason);

        private sealed record UserDisplayProjection(
            string Id,
            string? FullName,
            string? UserName,
            string? Email);

        // ============================================================
        // SHARED PAGED RESULT
        // ============================================================
        public sealed record PagedResult<T>(
            IReadOnlyList<T> Items,
            int TotalCount,
            int PageNumber,
            int PageSize);

        private sealed record TrainingListProjection(
            Guid Id,
            Guid TrainingTypeId,
            string TrainingTypeName,
            DateOnly? StartDate,
            DateOnly? EndDate,
            int? TrainingMonth,
            int? TrainingYear,
            int LegacyOfficerCount,
            int LegacyJcoCount,
            int LegacyOrCount,
            int? CounterOfficers,
            int? CounterJcos,
            int? CounterOrs,
            int? CounterTotal,
            TrainingCounterSource? CounterSource,
            string? Notes,
            byte[] RowVersion,
            IReadOnlyList<TrainingProjectSnapshot> Projects);

        private readonly record struct TrainingDateRange(DateOnly? Start, DateOnly? End);
    }

    // ============================================================
    // SUPPORTING RECORDS (same as your file)
    // ============================================================
    public sealed record TrainingTypeOption(Guid Id, string Name, bool RequiresProjectSelection);

    public sealed record ProjectOption(int Id, string Name);

    public sealed record ProjectTechnicalCategoryOption(int Id, string Name, int? ParentId, bool IsActive);

    public sealed record TrainingProjectSnapshot(int ProjectId, string Name);

    public sealed record TrainingEditorData(
        Guid Id,
        Guid TrainingTypeId,
        DateOnly? StartDate,
        DateOnly? EndDate,
        int? TrainingMonth,
        int? TrainingYear,
        int LegacyOfficerCount,
        int LegacyJcoCount,
        int LegacyOrCount,
        string? Notes,
        IReadOnlyList<int> ProjectIds,
        int CounterOfficers,
        int CounterJcos,
        int CounterOrs,
        int CounterTotal,
        TrainingCounterSource CounterSource,
        bool HasRoster,
        IReadOnlyList<TrainingRosterRow> Roster,
        TrainingDeleteRequestSummary? PendingDeleteRequest,
        byte[] RowVersion);

    public sealed record TrainingDeleteRequestSummary(
        Guid Id,
        Guid TrainingId,
        string RequestedByUserId,
        string RequestedByDisplayName,
        DateTimeOffset RequestedAtUtc,
        string Reason,
        TrainingDeleteRequestStatus Status,
        string? DecidedByUserId,
        DateTimeOffset? DecidedAtUtc,
        string? DecisionNotes);

    public sealed record TrainingListItem(
        Guid Id,
        Guid TrainingTypeId,
        string TrainingTypeName,
        DateOnly? StartDate,
        DateOnly? EndDate,
        int? TrainingMonth,
        int? TrainingYear,
        int CounterOfficers,
        int CounterJcos,
        int CounterOrs,
        int CounterTotal,
        TrainingCounterSource CounterSource,
        string? Notes,
        IReadOnlyList<TrainingProjectSnapshot> Projects,
        byte[] RowVersion,
        IReadOnlyList<string> Units,
        string UnitDisplay)
    {
        public IReadOnlyList<string> ProjectNames => Projects.Select(project => project.Name).Where(name => !string.IsNullOrWhiteSpace(name)).ToList();

        // Inclusive length in days (see TrainingDuration); null without a start date.
        public int? DurationDays => TrainingDuration.InclusiveDays(StartDate, EndDate);

        // The date a training is filed under: its start, else its end, else the first of its month.
        public DateOnly? EffectiveDate =>
            StartDate
            ?? EndDate
            ?? (TrainingYear is { } year && TrainingMonth is { } month && month is >= 1 and <= 12 && year is >= 1 and <= 9999
                ? new DateOnly(year, month, 1)
                : null);
    };

    // Orders offered by the training register.
    public enum TrainingRegisterSort
    {
        Newest,
        Oldest,
        Largest,
        Type
    }

    public sealed record TrainingExportRow(
        Guid Id,
        Guid TrainingTypeId,
        string TrainingTypeName,
        DateOnly? StartDate,
        DateOnly? EndDate,
        int? DurationDays,
        string TrainingYearLabel,
        string Period,
        int Officers,
        int JuniorCommissionedOfficers,
        int OtherRanks,
        int Total,
        TrainingCounterSource Source,
        IReadOnlyList<string> Projects,
        string? Notes);

    public sealed record TrainingProjectExportRow(
        Guid TrainingId,
        int ProjectId,
        string ProjectName,
        string TechnicalCategoryName,
        string ProjectStatus);

    public sealed record TrainingExportDetail(TrainingExportRow Summary, IReadOnlyList<TrainingRosterRow> Roster);

    public sealed record TrainingExportDataset(
        IReadOnlyList<TrainingExportDetail> Trainings,
        IReadOnlyList<TrainingProjectExportRow> ProjectLinks)
    {
        public static TrainingExportDataset Empty { get; } = new(
            Array.Empty<TrainingExportDetail>(),
            Array.Empty<TrainingProjectExportRow>());

        public int RosterRowCount => Trainings.Sum(training => training.Roster.Count);
    }

    // ============================================================
    // QUERY DTO
    // ============================================================
    public sealed class TrainingTrackerQuery
    {
        public static TrainingTrackerQuery Empty { get; } = new();

        public IList<Guid> TrainingTypeIds { get; } = new List<Guid>();

        public int? ProjectId { get; set; }

        public int? ProjectTechnicalCategoryId { get; set; }

        public TrainingCategory? Category { get; set; }

        public DateOnly? From { get; set; }

        public DateOnly? To { get; set; }

        /// <summary>How From/To are applied; see <see cref="TrainingDateBasis"/>.</summary>
        public TrainingDateBasis DateBasis { get; set; } = TrainingDateBasis.Overlap;

        public string? Search { get; set; }
    }

    /// <summary>
    /// How a training is placed against a From/To window. <see cref="Overlap"/> (the register's
    /// default) lists any training whose dates overlap the window. <see cref="Reference"/> lists a
    /// training only when its reference date (start, else end, else the first of its recorded
    /// month; <see cref="Domain.TrainingReach.ReferenceDate"/>) falls inside the window, which is
    /// how the Dashboard and the Command desk count people trained.
    /// </summary>
    public enum TrainingDateBasis
    {
        Overlap = 0,
        Reference = 1
    }
}
