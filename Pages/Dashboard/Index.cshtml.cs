using ProjectManagement.Models.Activities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ProjectManagement.Areas.Dashboard.Components.FfcSimulatorMap;
using ProjectManagement.Areas.Dashboard.Components.OpsSignals;
using ProjectManagement.Areas.Dashboard.Components.ProjectPulse;
using ProjectManagement.Areas.ProjectOfficeReports.Pages.FFC;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models;
using ProjectManagement.Services;
using ProjectManagement.Services.Notebook;
using ProjectManagement.Services.Dashboard;
using ProjectManagement.Models.ItProjects;
using ProjectManagement.Services.ItProjects;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Configuration;
using ProjectManagement.Models.Stages;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.ProjectIdeas;
using ProjectManagement.ViewModels.Dashboard;
using ProjectManagement.ViewModels.Notebook;
using Microsoft.Extensions.Logging;

namespace ProjectManagement.Pages.Dashboard
{
    [Authorize]
    public class IndexModel : PageModel
    {
        private readonly INotebookService _notebook;
        private readonly UserManager<ApplicationUser> _users;
        private readonly ProjectManagement.Services.Celebrations.ICelebrationWishService? _celebrationWishes;
        private readonly Data.ApplicationDbContext _db;
        private readonly IProjectPulseService _projectPulse;
        private readonly IOpsSignalsService _opsSignalsService;
        private readonly ISearchHealthService _searchHealthService;
        private readonly ILogger<IndexModel> _logger;
        private readonly IDashboardAnalyticsService? _dashboardAnalytics;
        private readonly IAuthorizationService? _authorization;
        private readonly IItProjectReadService? _itProjects;
        private static readonly TimeZoneInfo IST = IstClock.TimeZone;

        public IndexModel(
            INotebookService notebook,
            UserManager<ApplicationUser> users,
            Data.ApplicationDbContext db,
            IProjectPulseService projectPulse,
            IOpsSignalsService opsSignalsService,
            ISearchHealthService searchHealthService,
            ILogger<IndexModel> logger,
            IDashboardAnalyticsService? dashboardAnalytics = null,
            IAuthorizationService? authorization = null,
            IItProjectReadService? itProjects = null,
            ProjectManagement.Services.Celebrations.ICelebrationWishService? celebrationWishes = null)
        {
            _celebrationWishes = celebrationWishes;
            _itProjects = itProjects;
            _dashboardAnalytics = dashboardAnalytics;
            _authorization = authorization;
            _notebook = notebook;
            _users = users;
            _db = db;
            _projectPulse = projectPulse;
            _opsSignalsService = opsSignalsService;
            _searchHealthService = searchHealthService;
            _logger = logger;
        }

        public NotebookWidgetVm? NotebookWidget { get; set; }
        public List<MyProjectsSection> MyProjectSections { get; private set; } = new();
        public bool HasMyProjects => MyProjectSections.Any(section => section.Items.Count > 0);
        // SECTION: Dashboard KPI widgets
        public ProjectPulseVm? ProjectPulse { get; private set; }

        /// <summary>The Analytics card; null when it could not be read. Its ARPP part is already removed for a caller the ARPP view policy does not admit.</summary>
        public DashboardAnalyticsVm? Analytics { get; private set; }
        public OpsSignalsVm OpsSignals { get; private set; } = new() { Tiles = Array.Empty<OpsTileVm>() };
        public FfcSimulatorMapVm FfcSimulatorMap { get; private set; } = new();
        public SearchHealthVm SearchHealth { get; private set; } = new();
        public DashboardActivitySummaryVm ActivitySummary { get; private set; } = new();
        public DashboardIdeaSummaryVm IdeaSummary { get; private set; } = new();

        /// <summary>One card each for IT, MOLTI and SRE projects; empty when the caller may not view them, and without a module whose figures could not be read.</summary>
        public IReadOnlyList<DashboardModuleProjectsVm> ModuleProjects { get; private set; } = Array.Empty<DashboardModuleProjectsVm>();
        public DateTimeOffset DashboardLoadedAtIst { get; private set; }

        /// <summary>The next seven days, beside the page title; empty shows nothing.</summary>
        public DashboardComingUpVm ComingUp { get; private set; } = DashboardComingUpVm.Empty;

        /// <summary>
        /// "Happy Birthday, Lt Col A Kumar": shown beside the date all day on the viewer's
        /// birthday or anniversary (docs/ux/celebration-wish.md). Null on every other day.
        /// </summary>
        public string? WishGreeting { get; private set; }

        /// <summary>"Good morning, Lt Col A Kumar": the header greeting for the signed-in user.</summary>
        public string Greeting { get; private set; } = "Welcome";

        /// <summary>Morning before 12:00 IST, afternoon before 17:00, evening after.</summary>
        public static string GreetingFor(DateTimeOffset nowIst, string? rank, string? fullName, string? userName)
        {
            var hello = nowIst.Hour < 12 ? "Good morning" : nowIst.Hour < 17 ? "Good afternoon" : "Good evening";
            var name = string.Join(' ', new[] { rank, fullName }
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .Select(part => part!.Trim()));
            if (string.IsNullOrWhiteSpace(name))
            {
                name = userName?.Trim() ?? string.Empty;
            }

            return string.IsNullOrWhiteSpace(name) ? hello : $"{hello}, {name}";
        }
        // END SECTION

        /// <summary>Institutional activities card: the leading activity types over the last twelve months.</summary>
        public sealed class DashboardActivitySummaryVm
        {
            public IReadOnlyList<DashboardActivityTypeVm> TopTypes { get; init; } = Array.Empty<DashboardActivityTypeVm>();
        }

        public sealed class DashboardActivityTypeVm
        {
            public int ActivityTypeId { get; init; }
            public string Name { get; init; } = string.Empty;
            public int Count { get; init; }
        }

        /// <summary>Innovation pipeline card: ideas still in the pipeline.</summary>
        public sealed class DashboardIdeaSummaryVm
        {
            public int ActiveCount { get; init; }
            public int OnHoldCount { get; init; }
        }

        /// <summary>
        /// A project module's card (IT, MOLTI, SRE): the cases that count in the current financial year. Listed is completed
        /// plus ongoing; a dropped case is in none of the three.
        /// </summary>
        public sealed record DashboardModuleProjectsVm(
            string Module,
            string Name,
            string Page,
            int FinancialYearStart,
            string FinancialYearDisplay,
            int Listed,
            int Completed,
            int Ongoing);

        // SECTION: My Projects widget state
        public bool ShowMyProjectsWidget { get; private set; }
        public bool ShowEmptyMyProjectsMessage { get; private set; }
        // END SECTION

        // SECTION: Testable dashboard clock
        internal virtual DateTimeOffset GetNowIst()
        {
            return TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, IST);
        }
        // END SECTION


        public async Task OnGetAsync(CancellationToken cancellationToken)
        {
            DashboardLoadedAtIst = GetNowIst();
            var uid = _users.GetUserId(User);
            var viewer = await _users.GetUserAsync(User);
            Greeting = GreetingFor(DashboardLoadedAtIst, viewer?.Rank, viewer?.FullName, User.Identity?.Name);
            WishGreeting = _celebrationWishes is null ? null : (await _celebrationWishes.GetTodayAsync(uid, cancellationToken))?.Greeting;
            // SECTION: Notebook widget load with fault isolation
            if (uid != null)
            {
                try
                {
                    NotebookWidget = await _notebook.GetWidgetAsync(uid, take: 5, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Dashboard widget failed: Notebook");
                    NotebookWidget = null;
                }
            }
            // END SECTION

            if (uid != null)
            {
                try
                {
                    ComingUp = await DashboardComingUp.LoadAsync(_db, uid, DashboardLoadedAtIst, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Dashboard widget failed: Coming up");
                    ComingUp = DashboardComingUpVm.Empty;
                }
            }

            var isProjectOfficer = User.IsInRole(RoleNames.ProjectOfficer);
            var isHod = User.IsInRole(RoleNames.HoD);
            var isComdt = User.IsInRole(RoleNames.Comdt);
            var isMco = User.IsInRole(RoleNames.Mco);

            ShowMyProjectsWidget = isProjectOfficer || isHod || isComdt || isMco;
            ShowEmptyMyProjectsMessage = isProjectOfficer || isHod;

            if (uid != null && ShowMyProjectsWidget)
            {
                try
                {
                    await LoadMyProjectsAsync(uid, isProjectOfficer, isHod, isComdt || isMco, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Dashboard widget failed: My Projects");
                    MyProjectSections = new List<MyProjectsSection>();
                }
            }

            // SECTION: KPI widgets load with fault isolation
            try
            {
                ProjectPulse = await _projectPulse.GetAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard widget failed: ProjectPulse");
                ProjectPulse = null;
            }

            if (_dashboardAnalytics is not null)
            {
                try
                {
                    var analytics = await _dashboardAnalytics.GetAsync(cancellationToken);
                    // The summary is shared by every user; the ARPP figures keep the ARPP view policy (fail closed).
                    Analytics = analytics.Arpp is not null && !await CanViewArppAsync()
                        ? analytics with { Arpp = null }
                        : analytics;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Dashboard widget failed: Analytics");
                    Analytics = null;
                }
            }

            try
            {
                OpsSignals = await _opsSignalsService.GetAsync(
                    from: null,
                    to: null,
                    userId: uid ?? string.Empty,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard widget failed: OpsSignals");
                OpsSignals = new OpsSignalsVm { Tiles = Array.Empty<OpsTileVm>() };
            }

            try
            {
                SearchHealth = await _searchHealthService.GetAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard widget failed: SearchHealth");
                SearchHealth = new SearchHealthVm();
            }

            try
            {
                var now = DateTimeOffset.UtcNow;
                var since = now.AddMonths(-12);

                // Activities that have occurred in the last twelve months; future scheduled records are excluded.
                var topTypes = await _db.Activities
                    .AsNoTracking()
                    .Where(ActivityOccurrence.Between(null, now))
                    .Where(a => (a.ScheduledStartUtc ?? a.CreatedAtUtc) >= since)
                    .GroupBy(a => new { a.ActivityTypeId, a.ActivityType.Name })
                    .Select(g => new DashboardActivityTypeVm
                    {
                        ActivityTypeId = g.Key.ActivityTypeId,
                        Name = g.Key.Name,
                        Count = g.Count()
                    })
                    .OrderByDescending(x => x.Count)
                    .ThenBy(x => x.Name)
                    .Take(3)
                    .ToListAsync(cancellationToken);

                ActivitySummary = new DashboardActivitySummaryVm { TopTypes = topTypes };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard widget failed: Activities summary");
                ActivitySummary = new DashboardActivitySummaryVm();
            }

            try
            {
                var ideaCounts = await _db.ProjectIdeas.AsNoTracking()
                    .Where(i => !i.IsDeleted
                        && (i.Status == ProjectIdeaStatuses.Active || i.Status == ProjectIdeaStatuses.OnHold))
                    .GroupBy(i => i.Status)
                    .Select(g => new { Status = g.Key, Count = g.Count() })
                    .ToListAsync(cancellationToken);

                IdeaSummary = new DashboardIdeaSummaryVm
                {
                    ActiveCount = ideaCounts.Where(x => x.Status == ProjectIdeaStatuses.Active).Sum(x => x.Count),
                    OnHoldCount = ideaCounts.Where(x => x.Status == ProjectIdeaStatuses.OnHold).Sum(x => x.Count)
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard widget failed: Project ideas summary");
                IdeaSummary = new DashboardIdeaSummaryVm();
            }

            // IT, MOLTI and SRE projects: for each module, the board counts its own page shows for the
            // current financial year. A module that fails is left out; the others still show.
            if (_itProjects is not null && ItProjectAccess.CanView(User))
            {
                var financialYear = ItProjectYearTypes.CurrentFinancialYear(DateTimeOffset.UtcNow);
                var cards = new List<DashboardModuleProjectsVm>();
                foreach (var module in ItProjectModules.All)
                {
                    try
                    {
                        var board = await _itProjects.GetBoardAsync(
                            new ItProjectBoardQuery(ItProjectBoardScope.All, financialYear, Module: module.Code),
                            cancellationToken);
                        cards.Add(new DashboardModuleProjectsVm(
                            module.Code,
                            module.Name,
                            module.PageFolder + "/Index",
                            financialYear,
                            ProjectManagement.Utilities.FinancialYearHelper.Format(financialYear),
                            board.ActiveCount + board.CompletedCount,
                            board.CompletedCount,
                            board.ActiveCount));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Dashboard widget failed: {Module} projects", module.Code);
                    }
                }

                ModuleProjects = cards;
            }

            try
            {
                var ffcRows = await FfcCountryRollupDataSource.LoadAsync(_db, cancellationToken);
                // SECTION: FFC simulator map footprint and totals
                var ffcFootprintCountries = ffcRows
                    .Where(row => row.Total > 0)
                    .Select(row => new FfcSimulatorCountryVm
                    {
                        CountryId = row.CountryId,
                        Iso3 = row.Iso3,
                        Name = row.Name,
                        Installed = row.Installed,
                        Delivered = row.Delivered,
                        Planned = row.Planned,
                        TotalUnits = row.Total
                    })
                    .ToList();

                var totalInstalled = ffcRows.Sum(row => row.Installed);
                var totalDelivered = ffcRows.Sum(row => row.Delivered);
                var totalPlanned = ffcRows.Sum(row => row.Planned);

                FfcSimulatorMap = new FfcSimulatorMapVm
                {
                    Countries = ffcFootprintCountries,
                    TotalInstalled = totalInstalled,
                    TotalDelivered = totalDelivered,
                    TotalPlanned = totalPlanned
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dashboard widget failed: FFC rollup");
                FfcSimulatorMap = new FfcSimulatorMapVm();
            }
            // END SECTION
        }

        private async Task<bool> CanViewArppAsync()
        {
            if (_authorization is null || User?.Identity?.IsAuthenticated != true)
            {
                return false;
            }

            var result = await _authorization.AuthorizeAsync(
                User,
                ProjectManagement.Areas.ProjectOfficeReports.Application.ProjectOfficeReportsPolicies.ViewArpp);
            return result.Succeeded;
        }

        private async Task LoadMyProjectsAsync(
            string userId,
            bool includeOfficerSection,
            bool includeHodSection,
            bool includeAllOngoingSection,
            CancellationToken cancellationToken)
        {
            // SECTION: Aggregate accessible projects by category for My Projects widget
            var projectSummaries = new List<ProjectAssignmentSummary>();

            if (includeAllOngoingSection)
            {
                projectSummaries = await OnlyOngoing(_db.Projects.AsNoTracking())
                    .OrderBy(p => p.Name)
                    .Select(ProjectSummarySelector)
                    .ToListAsync(cancellationToken);
            }
            else
            {
                if (includeOfficerSection)
                {
                    var officerProjects = await OnlyOngoing(_db.Projects.AsNoTracking())
                        .Where(p => p.LeadPoUserId == userId)
                        .OrderBy(p => p.Name)
                        .Select(ProjectSummarySelector)
                        .ToListAsync(cancellationToken);

                    projectSummaries.AddRange(officerProjects);
                }

                if (includeHodSection)
                {
                    var hodProjects = await OnlyOngoing(_db.Projects.AsNoTracking())
                        .Where(p => p.HodUserId == userId)
                        .OrderBy(p => p.Name)
                        .Select(ProjectSummarySelector)
                        .ToListAsync(cancellationToken);

                    projectSummaries.AddRange(hodProjects);
                }
            }

            var distinctSummaries = projectSummaries
                .GroupBy(project => project.Id)
                .Select(group => group.First())
                .ToList();

            var groupedSections = distinctSummaries
                .GroupBy(summary => NormalizeCategory(summary.Category))
                .OrderBy(group => CategoryOrderKey(group.Key))
                .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => new MyProjectsSection
                {
                    Title = group.Key,
                    Items = group
                        .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(CreateProjectItem)
                        .ToList()
                })
                .ToList();

            MyProjectSections = groupedSections;
            await AttachStageSummariesAsync(MyProjectSections, cancellationToken);
            // END SECTION

            // SECTION: Local helpers
            string NormalizeCategory(string? category) => string.IsNullOrWhiteSpace(category)
                ? "Other R&D Projects"
                : category;

            int CategoryOrderKey(string category) => category switch
            {
                "CoE" => 0,
                "DCD Projects" => 1,
                "Other R&D Projects" => 2,
                _ => 5
            };

            MyProjectItem CreateProjectItem(ProjectAssignmentSummary summary)
            {
                string? coverImageUrl = summary.CoverPhotoId.HasValue
                    ? Url.Page("/Projects/Photos/View", new
                    {
                        id = summary.Id,
                        photoId = summary.CoverPhotoId.Value,
                        size = "xs",
                        v = summary.CoverPhotoVersion
                    })
                    : null;

                return new MyProjectItem
                {
                    ProjectId = summary.Id,
                    Name = summary.Name,
                    Category = string.IsNullOrWhiteSpace(summary.Category) ? null : summary.Category,
                    CoverImageUrl = coverImageUrl
                };
            }
            // END SECTION

        }

        private async Task AttachStageSummariesAsync(List<MyProjectsSection> sections, CancellationToken cancellationToken)
        {
            var projectIds = sections
                .SelectMany(section => section.Items)
                .Select(item => item.ProjectId)
                .Distinct()
                .ToArray();

            if (projectIds.Length == 0)
            {
                return;
            }

            var stageRows = await _db.ProjectStages
                .AsNoTracking()
                .Where(stage => projectIds.Contains(stage.ProjectId))
                .ToListAsync(cancellationToken);

            var today = DateOnly.FromDateTime(DateTime.UtcNow.Date);

            foreach (var item in sections.SelectMany(section => section.Items))
            {
                var summary = BuildStageSummary(item.ProjectId, stageRows, today);
                if (summary is not null)
                {
                    item.StageSummary = summary;
                }
            }
        }

        private static MyProjectStageSummary? BuildStageSummary(int projectId, List<ProjectStage> allStages, DateOnly today)
        {
            if (StageCodes.All.Length == 0)
            {
                return null;
            }

            var stagesForProject = allStages
                .Where(stage => stage.ProjectId == projectId)
                .ToDictionary(stage => stage.StageCode, stage => stage, StringComparer.OrdinalIgnoreCase);

            // SECTION: Determine current stage
            var orderedStages = StageCodes.All
                .Select(code =>
                {
                    stagesForProject.TryGetValue(code, out var stageRow);
                    return new
                    {
                        Code = code,
                        Row = stageRow,
                        Status = stageRow?.Status ?? StageStatus.NotStarted,
                        stageRow?.PlannedDue
                    };
                })
                .ToList();

            var currentStage = orderedStages.FirstOrDefault(stage => stage.Status == StageStatus.InProgress)
                               ?? orderedStages.FirstOrDefault(stage => stage.Status == StageStatus.NotStarted && stage.PlannedDue is not null);

            if (currentStage is null)
            {
                return null;
            }
            // END SECTION

            // SECTION: PDC calculations
            var plannedDue = currentStage.PlannedDue;
            var currentStatus = currentStage.Status;

            int? daysToPdc = null;
            var isOverdue = false;

            if (plannedDue.HasValue)
            {
                var diffDays = (plannedDue.Value.ToDateTime(TimeOnly.MinValue) - today.ToDateTime(TimeOnly.MinValue)).Days;
                if (diffDays < 0)
                {
                    isOverdue = currentStatus != StageStatus.Completed;
                    daysToPdc = Math.Abs(diffDays);
                }
                else
                {
                    daysToPdc = diffDays;
                }
            }
            // END SECTION

            // SECTION: Build summary
            return new MyProjectStageSummary
            {
                StageCode = currentStage.Code,
                StageName = StageCodes.DisplayNameOf(currentStage.Code),
                PlannedDue = plannedDue,
                Status = currentStatus,
                IsOverdue = isOverdue,
                DaysToPdc = daysToPdc
            };
            // END SECTION
        }

        // SECTION: My Projects helpers
        private static readonly Expression<Func<Project, ProjectAssignmentSummary>> ProjectSummarySelector = project => new ProjectAssignmentSummary
        {
            Id = project.Id,
            Name = project.Name,
            Category = project.Category != null ? project.Category.Name : null,
            CoverPhotoId = project.CoverPhotoId,
            CoverPhotoVersion = project.CoverPhotoVersion
        };

        private static IQueryable<Project> OnlyOngoing(IQueryable<Project> query)
        {
            return query.Where(p => !p.IsDeleted
                && !p.IsArchived
                && p.LifecycleStatus != ProjectLifecycleStatus.Completed
                && p.LifecycleStatus != ProjectLifecycleStatus.Cancelled);
        }
        // END SECTION

        public sealed class MyProjectsSection
        {
            public string Title { get; init; } = string.Empty;
            public List<MyProjectItem> Items { get; init; } = new();
        }

        public sealed class MyProjectItem
        {
            public int ProjectId { get; init; }
            public string Name { get; init; } = string.Empty;
            public string? Category { get; init; }
            public string? CoverImageUrl { get; init; }
            public MyProjectStageSummary? StageSummary { get; set; }
        }

        public sealed class MyProjectStageSummary
        {
            public string StageCode { get; init; } = string.Empty;
            public string StageName { get; init; } = string.Empty;
            public DateOnly? PlannedDue { get; init; }
            public StageStatus Status { get; init; }
            public bool IsOverdue { get; init; }
            public int? DaysToPdc { get; init; }
        }

        private sealed class ProjectAssignmentSummary
        {
            public int Id { get; init; }
            public string Name { get; init; } = string.Empty;
            public string? Category { get; init; }
            public int? CoverPhotoId { get; init; }
            public int CoverPhotoVersion { get; init; }
        }

    }
}
